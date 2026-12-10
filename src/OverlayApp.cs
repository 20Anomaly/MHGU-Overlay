// MHGU Overlay como app próprio (10/12/2026, pedido do autor): um programa de verdade, com pasta própria, atalho no
// Menu Iniciar, ícone na bandeja e "Aplicativos instalados" do Windows, que espera o jogo abrir em qualquer emulador da
// família do Eden e mostra o mesmo overlay (vida, partes, dano da equipe, relógios) e o Discord, num programa só.
// Fala português e inglês (idioma do Windows, ou --idioma pt|en).
//
// Ele não "liga" no Eden: só procura a janela do jogo (título com MONSTER HUNTER GENERATIONS ULTIMATE) entre os
// emuladores conhecidos e LÊ a memória desse processo, como o Indicador e o programa do Discord já faziam.
//
// Opções (as de teste usam pastas e chaves de registro de teste):
//   (nada) ou --app              abre na bandeja (na primeira vez fora da pasta instalada, pergunta se instala)
//   --portatil                   abre sem perguntar sobre instalar
//   --instalar | --desinstalar   [--sem-perguntas] [--destino <pasta>] [--menu-iniciar <pasta>] [--chave-registro <chave>]
//   --abrir-com-windows sim|nao  [--destino <pasta>] [--chave-registro <chave>]
//   --criar-config <pasta>       cria overlay.ini e discord.ini se faltarem
//   --testar-emulador <nome>     sim/nao: o nome do processo conta como emulador
//   --textos pt|en               os textos do menu em JSON
//   --uma-vez / --desenhar-png   os mesmos testes do Indicador (lê um arquivo no lugar da memória)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using MhguDiscord;
using MhguIndicador;

namespace MhguOverlay
{
    static class Textos
    {
        public const string Versao = "1.0.0";
        public const string Nome = "MHGU Overlay";

        static readonly Dictionary<string, string[]> tabela = new Dictionary<string, string[]>
        {
            // chave: { português, inglês }
            { "nome", new[] { Nome, Nome } },
            { "ajustar", new[] { "Ajustar lugar e tamanho", "Adjust position and size" } },
            { "cacadorPadrao", new[] { "Caçador", "Hunter" } },
            { "discord", new[] { "Mostrar no Discord", "Show on Discord" } },
            { "arma", new[] { "Arma no Discord", "Weapon on Discord" } },
            { "nenhuma", new[] { "Nenhuma", "None" } },
            { "comWindows", new[] { "Abrir com o Windows", "Start with Windows" } },
            { "pasta", new[] { "Abrir pasta de ajustes", "Open settings folder" } },
            { "desinstalar", new[] { "Desinstalar", "Uninstall" } },
            { "fechar", new[] { "Fechar", "Quit" } },
            { "balao", new[] { "Aparece quando houver monstro grande na tela. Ctrl+Alt+I no jogo: ajustar lugar e tamanho.",
                               "Shows up when a large monster is on screen. Ctrl+Alt+I in game: adjust position and size." } },
            { "instalarPergunta", new[] { "Instalar o MHGU Overlay neste PC?\n\nSim: fica no Menu Iniciar e em Aplicativos instalados.\nNão: abrir só desta vez, sem instalar.",
                                          "Install MHGU Overlay on this PC?\n\nYes: adds it to the Start menu and Installed apps.\nNo: just run it this time, without installing." } },
            { "comWindowsPergunta", new[] { "Abrir o MHGU Overlay junto com o Windows? (Ele fica quieto perto do relógio até o jogo abrir.)",
                                            "Start MHGU Overlay with Windows? (It waits quietly in the tray until the game opens.)" } },
            { "instalado", new[] { "Instalado. Ele está no Menu Iniciar e no ícone perto do relógio.",
                                   "Installed. It is in the Start menu and in the tray icon." } },
            { "desinstalarPergunta", new[] { "Desinstalar o MHGU Overlay?", "Uninstall MHGU Overlay?" } },
            { "desinstalado", new[] { "Desinstalado. Seus ajustes ficaram em:\n", "Uninstalled. Your settings were kept in:\n" } },
            { "jaAberto", new[] { "O MHGU Overlay já está aberto (ícone perto do relógio).", "MHGU Overlay is already running (tray icon)." } },
            { "pastaOcupada", new[] { "Essa pasta já tem outras coisas; escolha uma pasta vazia: ", "That folder already has other things in it; choose an empty folder: " } },
            { "naoInstalado", new[] { "Esta pasta não é uma instalação do MHGU Overlay; nada foi apagado.", "This folder is not an MHGU Overlay installation; nothing was deleted." } },
        };

        public static string T(string chave) { return tabela[chave][Idioma.Ingles ? 1 : 0]; }

        public static string Json(bool ingles)
        {
            var sb = new StringBuilder("{");
            bool primeiro = true;
            foreach (var kv in tabela)
            {
                if (!primeiro) sb.Append(',');
                sb.Append(Texto.Json(kv.Key)).Append(':').Append(Texto.Json(kv.Value[ingles ? 1 : 0]));
                primeiro = false;
            }
            return sb.Append('}').ToString();
        }
    }

    // Arquivos de ajuste criados na primeira abertura (na pasta do usuário, %APPDATA%\MHGU Overlay). As chaves ficam
    // em português (as mesmas do Indicador); os comentários seguem o idioma.
    static class Ajustes
    {
        public const string AppIdDiscord = "1578813829398143107"; // aplicativo "MHGU" no Discord Developer Portal (número público)

        static string Overlay(bool en)
        {
            var l = new List<string>();
            if (en)
            {
                l.Add("[Overlay]");
                l.Add("# MHGU Overlay: large monster HP on top of the game.");
                l.Add("# Most options are in the tray icon menu. Keys are in Portuguese: sim = yes, nao = no.");
                l.Add("ligado = sim");
                l.Add("");
                l.Add("# ADJUST IN GAME: Ctrl+Alt+I (or the tray menu). Arrows move, Shift + arrows move fast, + and - change the size,");
                l.Add("# Enter saves here, Esc undoes.");
                l.Add("# POSITION of the block: x and y go from 0 to 100 (% of the game screen). x = 100, y = 0 is the top right corner.");
                l.Add("# Fine tuning in pixels (can be negative): ajuste_x moves sideways, ajuste_y up (-) or down (+).");
            }
            else
            {
                l.Add("[Overlay]");
                l.Add("# MHGU Overlay: a vida dos monstros grandes por cima do jogo.");
                l.Add("# Quase tudo também muda pelo menu do ícone perto do relógio. sim = ligado, nao = desligado.");
                l.Add("ligado = sim");
                l.Add("");
                l.Add("# AJUSTE NO JOGO: Ctrl+Alt+I (ou o menu do ícone). Setas movem, Shift + setas movem rápido, + e - mudam o tamanho,");
                l.Add("# Enter salva aqui, Esc desfaz.");
                l.Add("# POSIÇÃO do bloco: x e y vão de 0 a 100 (% da tela do jogo). x = 100, y = 0 é o canto de cima, à direita.");
                l.Add("# Ajuste fino em pixels (pode ser negativo): ajuste_x move para os lados, ajuste_y para cima (-) ou para baixo (+).");
            }
            l.Add("x = 100"); l.Add("y = 0"); l.Add("ajuste_x = 0"); l.Add("ajuste_y = 0"); l.Add("");
            l.Add(en ? "# SIZE of the block in % (up to 300)." : "# TAMANHO do bloco em % (até 300).");
            l.Add("tamanho = 100"); l.Add("");
            l.Add(en ? "# COLORS: CSS color name (dodgerblue, royalblue...) or #RRGGBB." : "# CORES: nome de cor em inglês (dodgerblue, royalblue...) ou #RRGGBB.");
            l.Add("cor_vida = dodgerblue"); l.Add("cor_fundo = #1E2328"); l.Add("cor_texto = whitesmoke"); l.Add("cor_partes = #64B4FF");
            l.Add(en ? "# Background opacity: 0 = invisible, 100 = solid." : "# Transparência do fundo: 0 = invisível, 100 = sólido.");
            l.Add("opacidade_fundo = 88"); l.Add("");
            // 10/12 (pedido dele): partes e quebras ficam fora do app (não funcionam direito); a chave fica desligada
            l.Add(en ? "# Monster parts: experimental, off." : "# Partes do monstro: experimental, desligado.");
            l.Add("mostrar_partes = nao");
            l.Add(en ? "# Damage line (hunter name and damage the monster took): experimental, off." : "# Linha de dano (nome do caçador e dano que o monstro levou): experimental, desligada.");
            l.Add("mostrar_dano = nao"); // 10/12 (decisão dele): o app publicado mostra só a vida
            l.Add(en ? "# Clocks below the block (PC time and hunt time): off." : "# Relógios embaixo do bloco (hora do PC e tempo da caçada): desligados.");
            l.Add("mostrar_relogios = nao");
            return string.Join("\r\n", l.ToArray()) + "\r\n";
        }

        static string Discord(bool en)
        {
            var l = new List<string>();
            l.Add("[Discord]");
            l.Add(en ? "# Shows on your Discord profile what you are hunting (the Discord app must be open). ligado = nao turns it off."
                     : "# Mostra no seu perfil do Discord o que você está caçando (com o Discord aberto). ligado = nao desliga.");
            l.Add("ligado = sim");
            l.Add("application_id = " + AppIdDiscord);
            l.Add(en ? "# Weapon shown (easier in the tray menu): nenhuma, great_sword, long_sword, sword_and_shield, dual_blades, hammer,"
                     : "# Arma mostrada (mais fácil pelo menu do ícone): nenhuma, great_sword, long_sword, sword_and_shield, dual_blades, hammer,");
            l.Add("# hunting_horn, lance, gunlance, switch_axe, charge_blade, insect_glaive, light_bowgun, heavy_bowgun, bow.");
            l.Add("arma = nenhuma");
            l.Add(en ? "# The hunting STYLE is read from the game. nenhum = hide it; any style name (Guild...) = show it."
                     : "# O ESTILO de caça é lido do jogo. nenhum = esconde; qualquer nome de estilo (Guild...) = mostra.");
            l.Add("estilo = Guild");
            l.Add(en ? "# How often to update Discord, in seconds (minimum 15, Discord's limit)." : "# De quantos em quantos segundos atualizar o Discord (mínimo 15, limite do Discord).");
            l.Add("intervalo_segundos = 15");
            return string.Join("\r\n", l.ToArray()) + "\r\n";
        }

        public static void Criar(string pasta, bool en)
        {
            Directory.CreateDirectory(pasta);
            var utf8 = new UTF8Encoding(false);
            string ov = Path.Combine(pasta, "overlay.ini"), dc = Path.Combine(pasta, "discord.ini");
            if (!File.Exists(ov)) File.WriteAllText(ov, Overlay(en), utf8);
            if (!File.Exists(dc)) File.WriteAllText(dc, Discord(en), utf8);
        }
    }

    // Instalação só para o usuário (sem pedir administrador): %LOCALAPPDATA%\Programs\MHGU Overlay, atalho no Menu
    // Iniciar e a entrada em "Aplicativos instalados" (HKCU). Nada fora disso.
    static class Instalacao
    {
        public const string Exe = "MHGU-Overlay.exe", Marca = "mhgu-overlay.instalado", MarcaPortatil = "mhgu-overlay.portatil";
        public const string ChavePadrao = @"Software\Microsoft\Windows\CurrentVersion";

        public static string DestinoPadrao { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Textos.Nome); } }
        public static string MenuPadrao { get { return Environment.GetFolderPath(Environment.SpecialFolder.Programs); } }
        public static string PastaDoExe { get { return Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location); } }
        public static bool Instalado { get { return File.Exists(Path.Combine(PastaDoExe, Marca)); } }

        static void CopiarPasta(string de, string para)
        {
            Directory.CreateDirectory(para);
            foreach (string f in Directory.GetFiles(de)) File.Copy(f, Path.Combine(para, Path.GetFileName(f)), true);
            foreach (string d in Directory.GetDirectories(de)) CopiarPasta(d, Path.Combine(para, Path.GetFileName(d)));
        }

        // Atalho .lnk pelo WScript.Shell do próprio Windows (sem biblioteca de fora).
        static void CriarAtalho(string lnk, string alvo, string argumentos, string icone)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lnk));
            Type tipo = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(tipo);
            object at = tipo.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            Type ta = at.GetType();
            ta.InvokeMember("TargetPath", BindingFlags.SetProperty, null, at, new object[] { alvo });
            ta.InvokeMember("Arguments", BindingFlags.SetProperty, null, at, new object[] { argumentos });
            ta.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, at, new object[] { Path.GetDirectoryName(alvo) });
            ta.InvokeMember("IconLocation", BindingFlags.SetProperty, null, at, new object[] { icone + ",0" });
            ta.InvokeMember("Description", BindingFlags.SetProperty, null, at, new object[] { "Monster Hunter Generations Ultimate overlay" });
            ta.InvokeMember("Save", BindingFlags.InvokeMethod, null, at, null);
        }

        // Refutador 10/12: a pasta do app só pode ter os arquivos do app. Instalar não marca pasta com outras coisas, e
        // desinstalar não apaga pasta que ganhou arquivo de outra pessoa (o rmdir apagaria tudo).
        static readonly string[] DoApp = { Exe, "indicador.ico", "icones", Marca, MarcaPortatil };
        public static bool SoDoApp(string pasta)
        {
            if (!Directory.Exists(pasta)) return true;
            foreach (string e in Directory.GetFileSystemEntries(pasta))
                if (Array.IndexOf(DoApp, Path.GetFileName(e)) < 0) return false;
            string icones = Path.Combine(pasta, "icones");
            if (Directory.Exists(icones))
            {
                if ((new DirectoryInfo(icones).Attributes & FileAttributes.ReparsePoint) != 0 || Directory.GetDirectories(icones).Length > 0) return false;
                foreach (string png in Directory.GetFiles(icones)) if (!png.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return false;
            }
            return (new DirectoryInfo(pasta).Attributes & FileAttributes.ReparsePoint) == 0; // pasta-atalho (junção): não
        }

        public static string Instalar(string destino, string menu, string chave)
        {
            string origem = PastaDoExe, exe = Path.Combine(destino, Exe);
            if (!SoDoApp(destino)) throw new InvalidOperationException(Textos.T("pastaOcupada") + destino);
            if (!string.Equals(Path.GetFullPath(origem).TrimEnd('\\'), Path.GetFullPath(destino).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(destino);
                File.Copy(Assembly.GetExecutingAssembly().Location, exe, true);
                string ico = Path.Combine(origem, "indicador.ico");
                if (File.Exists(ico)) File.Copy(ico, Path.Combine(destino, "indicador.ico"), true);
                string icones = Path.Combine(origem, "icones");
                if (Directory.Exists(icones)) CopiarPasta(icones, Path.Combine(destino, "icones"));
            }
            File.WriteAllText(Path.Combine(destino, Marca), Textos.Versao + "\r\n", new UTF8Encoding(false));
            CriarAtalho(Path.Combine(menu, Textos.Nome + ".lnk"), exe, "--app", Path.Combine(destino, "indicador.ico"));
            using (var k = Registry.CurrentUser.CreateSubKey(chave + @"\Uninstall\" + Textos.Nome))
            {
                k.SetValue("DisplayName", Textos.Nome);
                k.SetValue("DisplayVersion", Textos.Versao);
                k.SetValue("Publisher", "20Anomaly");
                k.SetValue("DisplayIcon", Path.Combine(destino, "indicador.ico"));
                k.SetValue("InstallLocation", destino);
                k.SetValue("UninstallString", "\"" + exe + "\" --desinstalar");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            return exe;
        }

        public static bool AbreComWindows(string chave)
        {
            using (var k = Registry.CurrentUser.OpenSubKey(chave + @"\Run")) return k != null && k.GetValue(Textos.Nome) != null;
        }

        public static void AbrirComWindows(bool sim, string exe, string chave)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(chave + @"\Run"))
            {
                if (sim) k.SetValue(Textos.Nome, "\"" + exe + "\" --app");
                else if (k.GetValue(Textos.Nome) != null) k.DeleteValue(Textos.Nome);
            }
        }

        // Só apaga uma pasta que tem a marca da instalação (nunca outra pasta qualquer).
        public static bool Desinstalar(string destino, string menu, string chave)
        {
            if (!File.Exists(Path.Combine(destino, Marca)) || !SoDoApp(destino) || Path.GetPathRoot(Path.GetFullPath(destino)).TrimEnd('\\') == Path.GetFullPath(destino).TrimEnd('\\'))
                return false;
            AbrirComWindows(false, "", chave);
            Registry.CurrentUser.DeleteSubKeyTree(chave + @"\Uninstall\" + Textos.Nome, false);
            string lnk = Path.Combine(menu, Textos.Nome + ".lnk");
            if (File.Exists(lnk)) File.Delete(lnk);
            // fecha outras cópias abertas desta mesma pasta (senão o exe não sai)
            int eu = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Exe)))
                using (p)
                {
                    try
                    {
                        if (p.Id != eu && p.MainModule.FileName.StartsWith(Path.GetFullPath(destino).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(3000); }
                    }
                    catch (System.ComponentModel.Win32Exception) { continue; }
                    catch (InvalidOperationException) { continue; }
                }
            return true;
        }

        // O exe que está rodando não pode se apagar: um cmd escondido apaga a pasta 2 s depois. Chamar por ÚLTIMO, logo
        // antes de sair (refutador 10/12: com o aviso "desinstalado" aberto, o exe ainda rodava e a pasta sobrava).
        // O caminho vai numa variável: o cmd não expande um % que esteja dentro dela (num nome de pasta com %); /v:off
        // desliga a troca de !...! e /d ignora o AutoRun do registro (refutador 10/12, 2ª rodada).
        public static void ApagarPastaDepois(string destino)
        {
            if (!File.Exists(Path.Combine(destino, Marca)) || !SoDoApp(destino)) return; // confere de novo: pode ter mudado com o aviso aberto
            var psi = new ProcessStartInfo("cmd.exe", "/d /v:off /c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"%MHGU_OVERLAY_PASTA%\"")
            { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() };
            psi.EnvironmentVariables["MHGU_OVERLAY_PASTA"] = Path.GetFullPath(destino).TrimEnd('\\');
            Process.Start(psi).Dispose();
        }
    }

    // Discord dentro do app: a mesma leitura do overlay (sem ler o jogo duas vezes), mandada a cada 15 s.
    static class Presenca
    {
        static string ini;
        static volatile bool recarregar;
        public static Config Cfg = new Config();

        public static void Iniciar(string caminho)
        {
            ini = caminho;
            Cfg = Config.Ler(ini, ProgramaIndicador.Anota);
            new Thread(Laco) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
        }

        public static void Recarregar()
        {
            try { Cfg = Config.Ler(ini, ProgramaIndicador.Anota); recarregar = true; }
            catch (IOException e) { ProgramaIndicador.Anota("Discord: não reli o discord.ini (" + e.Message + ")"); }
        }

        static long Agora() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        // Rede de proteção igual à do programa do Discord antigo: um erro inesperado aqui anota e para só o Discord (o
        // overlay continua). Sem ela, o erro derrubava o app inteiro (refutador 10/12).
        static void Laco()
        {
            try { LacoDiscord(); }
            catch (Exception e) { ProgramaIndicador.Anota("Discord: ERRO inesperado, o Discord parou (o overlay continua): " + e); }
        }

        static void LacoDiscord()
        {
            const string Apagado = "(apagado)";
            Discord d = null; string ultimo = null; long inicio = 0; var alvo = new Alvo();
            Mutex trava = null; bool temTrava = false, avisouOutro = false;
            while (true)
            {
                var cfg = Cfg;
                if (recarregar) { recarregar = false; ultimo = null; }
                bool jogo = ProgramaIndicador.pidAtual != 0;
                if (!cfg.Ligado || cfg.AppId.Length == 0)
                {
                    if (d != null) { if (d.Conectado) d.DefinirAtividade(null); d.Dispose(); d = null; ultimo = null; ProgramaIndicador.Anota("Discord: desligado"); }
                    if (temTrava) { trava.ReleaseMutex(); temTrava = false; } // desligado no app: o programa antigo pode usar
                    Thread.Sleep(1000); continue;
                }
                // o programa do Discord antigo (MHGU-Discord.exe) aberto: não manda duas atividades ao mesmo tempo
                if (!temTrava)
                {
                    if (trava == null) trava = new Mutex(false, "Local\\MHGU-Discord-discord-ipc-");
                    try { temTrava = trava.WaitOne(0); }
                    catch (AbandonedMutexException) { temTrava = true; }
                    if (!temTrava)
                    {
                        if (!avisouOutro) { ProgramaIndicador.Anota("Discord: o MHGU-Discord.exe já está mandando; o app não manda"); avisouOutro = true; }
                        Thread.Sleep(15000); continue;
                    }
                }
                if (d == null) d = new Discord("discord-ipc-", cfg.AppId, ProgramaIndicador.Anota);
                if (!jogo)
                {
                    inicio = 0; alvo = new Alvo();
                    if (d.Conectado && ultimo != null && ultimo != Apagado && d.DefinirAtividade(null)) { ultimo = Apagado; ProgramaIndicador.Anota("Discord: atividade apagada"); }
                    Thread.Sleep(2000); continue;
                }
                if (inicio == 0) inicio = Agora();
                var ms = new List<Monstro>();
                foreach (var mt in ProgramaIndicador.ultimo) ms.Add(mt.M);
                var a = Montagem.Montar(alvo.Escolher(ms), cfg, inicio, ProgramaIndicador.estiloAtual);
                if (!d.Conectado && d.Conectar()) ultimo = null;
                string j = a.Json();
                if (d.Conectado && j != ultimo && d.DefinirAtividade(a)) { ultimo = j; ProgramaIndicador.Anota("Discord: " + (a.Detalhes ?? "-") + " | " + (a.Estado ?? "-")); }
                for (int espera = 0; espera < cfg.IntervaloSeg * 1000 && !recarregar && ProgramaIndicador.pidAtual != 0; espera += 500) Thread.Sleep(500);
            }
        }
    }

    static class App
    {
        static string ajustes, iniOverlay, iniDiscord;
        static readonly string[] Emuladores = { "eden", "citron", "sudachi", "suyu", "yuzu", "torzu" };

        static string Opcao(string[] a, string n) { for (int i = 0; i < a.Length - 1; i++) if (a[i] == n) return a[i + 1]; return null; }
        static bool Tem(string[] a, string n) { return Array.IndexOf(a, n) >= 0; }
        static bool Sim(string v) { return v != null && (v == "sim" || v == "yes" || v == "1" || v == "true"); }

        [STAThread]
        static int Main(string[] args)
        {
            Idioma.Definir(Opcao(args, "--idioma") ?? CultureInfo.CurrentUICulture.Name);
            string idioma = Idioma.Ingles ? "en" : "pt";
            if (Tem(args, "--testar-emulador"))
            {
                string nome = Opcao(args, "--testar-emulador");
                Console.WriteLine(Array.Exists(Emuladores, e => string.Equals(e, nome, StringComparison.OrdinalIgnoreCase)) ? "sim" : "nao");
                return 0;
            }
            if (Tem(args, "--textos")) // em UTF-8 (o console do Windows trocava o ç)
            {
                using (var w = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))) w.Write(Textos.Json(!(Opcao(args, "--textos") ?? "pt").StartsWith("pt")));
                return 0;
            }
            if (Tem(args, "--criar-config")) { Ajustes.Criar(Opcao(args, "--criar-config"), Idioma.Ingles); return 0; }

            bool perguntas = !Tem(args, "--sem-perguntas");
            string destino = Opcao(args, "--destino") ?? (Instalacao.Instalado ? Instalacao.PastaDoExe : Instalacao.DestinoPadrao);
            string menu = Opcao(args, "--menu-iniciar") ?? Instalacao.MenuPadrao;
            string chave = Opcao(args, "--chave-registro") ?? Instalacao.ChavePadrao;
            if (Tem(args, "--instalar"))
            {
                try { Instalacao.Instalar(destino, menu, chave); return 0; }
                catch (InvalidOperationException e) { Console.Error.WriteLine(e.Message); return 3; }
                catch (IOException e) { Console.Error.WriteLine(e.Message); return 4; } // ex.: a versão instalada está aberta
            }
            if (Tem(args, "--desinstalar"))
            {
                if (perguntas && MessageBox.Show(Textos.T("desinstalarPergunta"), Textos.Nome, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;
                if (!Instalacao.Desinstalar(destino, menu, chave))
                {
                    if (perguntas) MessageBox.Show(Textos.T("naoInstalado"), Textos.Nome); else Console.Error.WriteLine(Textos.T("naoInstalado"));
                    return 3;
                }
                if (perguntas) MessageBox.Show(Textos.T("desinstalado") + PastaAjustes(args), Textos.Nome);
                Instalacao.ApagarPastaDepois(destino);
                return 0;
            }
            if (Tem(args, "--abrir-com-windows"))
            {
                Instalacao.AbrirComWindows(Sim(Opcao(args, "--abrir-com-windows")), Path.Combine(destino, Instalacao.Exe), chave);
                return 0;
            }
            // testes de leitura e desenho: os mesmos do Indicador, no idioma escolhido
            if (Tem(args, "--uma-vez") || Tem(args, "--desenhar-png"))
            {
                var l = new List<string>(args);
                if (!Tem(args, "--idioma")) { l.Add("--idioma"); l.Add(idioma); }
                return ProgramaIndicador.Main(l.ToArray());
            }

            // ---- o app de verdade
            Mutex aberto;
            if (Mutex.TryOpenExisting(@"Local\MHGU-Indicador-Novo", out aberto))
            {
                aberto.Dispose();
                if (perguntas) MessageBox.Show(Textos.T("jaAberto"), Textos.Nome);
                return 0;
            }
            string marcaPortatil = Path.Combine(Instalacao.PastaDoExe, Instalacao.MarcaPortatil);
            if (!Instalacao.Instalado && !Tem(args, "--portatil") && !Tem(args, "--app") && !File.Exists(marcaPortatil) && perguntas)
            {
                var r = MessageBox.Show(Textos.T("instalarPergunta"), Textos.Nome, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) return 0;
                if (r == DialogResult.Yes)
                {
                    string exe;
                    try { exe = Instalacao.Instalar(Instalacao.DestinoPadrao, menu, chave); }
                    catch (InvalidOperationException e) { MessageBox.Show(e.Message, Textos.Nome); return 3; }
                    catch (IOException e) { MessageBox.Show(e.Message, Textos.Nome); return 4; }
                    if (MessageBox.Show(Textos.T("comWindowsPergunta"), Textos.Nome, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        Instalacao.AbrirComWindows(true, exe, chave);
                    MessageBox.Show(Textos.T("instalado"), Textos.Nome);
                    Process.Start(new ProcessStartInfo(exe, "--app") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) }).Dispose();
                    return 0;
                }
                // "Não": usa daqui sem perguntar de novo (se der para escrever na pasta)
                try { File.WriteAllText(marcaPortatil, Textos.Versao); }
                catch (IOException) { ProgramaIndicador.Anota("não consegui marcar a pasta como portátil (vai perguntar de novo)"); }
                catch (UnauthorizedAccessException) { ProgramaIndicador.Anota("não consegui marcar a pasta como portátil (vai perguntar de novo)"); }
            }

            ajustes = PastaAjustes(args);
            Ajustes.Criar(ajustes, Idioma.Ingles);
            iniOverlay = Path.Combine(ajustes, "overlay.ini");
            iniDiscord = Path.Combine(ajustes, "discord.ini");
            ProgramaIndicador.ModoApp = true;
            ProgramaIndicador.Emuladores = Emuladores;
            ProgramaIndicador.arquivoLog = Path.Combine(ajustes, "overlay.log"); // já antes do Discord ligar (senão os avisos dele se perdiam)
            ProgramaIndicador.CriarIconeApp = delegate(ConfigIndicador cfg, string ini, EventHandler ajustar, EventHandler fechar) { return Bandeja(cfg, ajustar, fechar, chave); };
            Presenca.Iniciar(iniDiscord);
            return ProgramaIndicador.Main(new[] { "--config", iniOverlay, "--log", Path.Combine(ajustes, "overlay.log"), "--idioma", idioma });
        }

        static string PastaAjustes(string[] args)
        {
            return Opcao(args, "--pasta-ajustes") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Textos.Nome);
        }

        static void Gravar(string ini, string chaveIni, string valor)
        {
            try { ConfigIndicador.Gravar(ini, new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(chaveIni, valor) }); }
            catch (IOException e) { ProgramaIndicador.Anota("não salvei " + chaveIni + " (" + e.Message + ")"); }
            catch (UnauthorizedAccessException e) { ProgramaIndicador.Anota("não salvei " + chaveIni + " (" + e.Message + ")"); }
        }

        static ToolStripMenuItem Marcavel(string texto, bool marcado, Action<bool> mudou)
        {
            var it = new ToolStripMenuItem(texto) { Checked = marcado, CheckOnClick = true };
            it.CheckedChanged += delegate { mudou(it.Checked); };
            return it;
        }

        static NotifyIcon Bandeja(ConfigIndicador cfg, EventHandler ajustar, EventHandler fechar, string chave)
        {
            string ico = Path.Combine(Instalacao.PastaDoExe, "indicador.ico");
            var icone = new NotifyIcon { Text = Textos.Nome, Icon = File.Exists(ico) ? new Icon(ico, SystemInformation.SmallIconSize) : SystemIcons.Application };
            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem(Textos.Nome + " " + Textos.Versao) { Enabled = false });
            menu.Items.Add(Textos.T("ajustar") + "  (Ctrl+Alt+I)", null, ajustar);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Marcavel(Textos.T("discord"), Presenca.Cfg.Ligado, v => { Gravar(iniDiscord, "ligado", v ? "sim" : "nao"); Presenca.Recarregar(); }));
            var armas = new ToolStripMenuItem(Textos.T("arma"));
            var opcoes = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("nenhuma", Textos.T("nenhuma")) };
            foreach (var kv in Armas.Nomes) opcoes.Add(kv);
            foreach (var kv in opcoes)
            {
                string id = kv.Key;
                var it = new ToolStripMenuItem(kv.Value) { Checked = (Presenca.Cfg.Arma ?? "nenhuma") == id };
                it.Click += delegate
                {
                    Gravar(iniDiscord, "arma", id); Presenca.Recarregar();
                    foreach (ToolStripMenuItem o in armas.DropDownItems) o.Checked = o == it;
                };
                armas.DropDownItems.Add(it);
            }
            menu.Items.Add(armas);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Marcavel(Textos.T("comWindows"), Instalacao.AbreComWindows(chave),
                                    v => Instalacao.AbrirComWindows(v, Assembly.GetExecutingAssembly().Location, chave)));
            menu.Items.Add(Textos.T("pasta"), null, delegate { Process.Start("explorer.exe", "\"" + ajustes + "\"").Dispose(); });
            if (Instalacao.Instalado)
                menu.Items.Add(Textos.T("desinstalar"), null, delegate
                {
                    Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--desinstalar") { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() }).Dispose();
                });
            menu.Items.Add(Textos.T("fechar"), null, fechar);
            icone.ContextMenuStrip = menu;
            icone.DoubleClick += ajustar;
            icone.Visible = true;
            icone.ShowBalloonTip(4000, Textos.Nome, Textos.T("balao"), ToolTipIcon.None);
            ProgramaIndicador.Anota("app: ícone na bandeja ligado (versão " + Textos.Versao + ")");
            return icone;
        }
    }
}
