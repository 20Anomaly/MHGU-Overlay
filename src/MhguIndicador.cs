// MHGU Overlay (o "Indicador novo"): vida, ícone e partes dos monstros grandes por cima do jogo (Eden).
// pedido do autor em 06/12/2026: partes do monstro abaixo da vida (como o HunterPie), posição ajustável por X e Y,
// ícone do monstro ao lado da vida e um azul mais escuro. Feito para substituir o "Indicador de Vida" de terceiros
// (MHGU-MHXX-HP-Overlay v1.1.8), que não tem partes nem ícones e gasta ~51% de um núcleo.
//
// Só LÊ a memória do Eden (mesmo leitor do programa do Discord: ../discord/MhguDiscord.cs). Partes: 8 blocos de 12
// bytes a partir de vida+0x46 (medido em 05/12 na caçada de teste do Arzuros: +6 vacilos, +8 "vida de vacilo" que
// desce e volta ao cheio); nomes e ordem das partes: Kiranico (Partes.cs, gerado). Quebras: ainda NÃO confirmadas
// (o byte +7 é só hipótese), por isso não aparecem.
// 07/12: número do que falta dentro da barra de cada parte, barras em azul claro (cor_partes) e, embaixo do bloco, a hora
// do PC e o tempo da caçada lido do jogo (mostrar_relogios) — para ele printar a tela na hora em que quebrar uma parte.
//
// Opções: --config <ini>  --log <arquivo>  --desenhar-png <arquivo> (desenha uma vez num arquivo, sem janela)
//         --uma-vez (só JSON)  --memoria-arquivo <arq> --memoria-base <hex> (testes)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using MhguDiscord;

namespace MhguIndicador
{
    // 10/12/2026: idioma dos textos da tela (o app público fala português e inglês). O Indicador de sempre fica em
    // português; o app segue o idioma do Windows (ou --idioma pt|en).
    static class Idioma
    {
        public static bool Ingles;
        public static void Definir(string id) { Ingles = id != null && !id.StartsWith("pt", StringComparison.OrdinalIgnoreCase); }
        public static string T(string pt, string en) { return Ingles ? en : pt; }
    }

    // ---------------------------------------------------------------- dados

    sealed class Parte
    {
        public string Nome;
        public int Vacilo;       // "vida de vacilo" que falta (desce a cada golpe na parte)
        public int VaciloCheio;  // o maior valor visto (o jogo volta a ele depois de cada vacilo)
        public int Vacilos;      // quantas vezes a parte já fez o monstro vacilar
    }

    sealed class MonstroNaTela
    {
        public Monstro M;
        public List<Parte> Partes = new List<Parte>();
        public int Quebras; // experimental (07/12): quantas quebras desde que o Indicador viu o monstro
        // 10/12 (pedido dele, para um amigo): dano da EQUIPE = vida inicial − vida atual (o jogo guarda a inicial, então
        // vale mesmo abrindo no meio da caçada). Por segundo: só o que caiu desde que o overlay viu o monstro, depois de 5 s
        // (-1 = ainda não dá para dizer). Dano de CADA jogador não: ninguém achou isso na memória do MHGU ainda.
        public int Dano { get { return Math.Max(0, M.HpInicial - M.Hp); } }
        public double DanoPorSeg = -1;
    }

    // Contador experimental de quebras (pedido dele em 07/12 ~16:45). Medido nas gravações: quando uma parte quebra,
    // acende em M+0x17E8 (2 bytes antes das partes) um bit que fica aceso até o fim (Gypceros: bit 1 às 16:08:05;
    // Tetsucabra: bits 15 e 14 nas duas presas, 16:31:48 e 16:32:44). Outros bits dali piscam (estado do monstro: no
    // Nibelsnarf, no Tetsucabra o 13). Regra: conta o bit que nunca tinha acendido nessa caçada, fica aceso 6 s e veio
    // junto com um vacilo de alguma parte (±3 s); desconta se apagar com o monstro vivo. Não diz qual parte (o lugar do
    // bit muda de monstro para monstro). Refutador 07/12, em todas as gravações e começando a ler em cada ponto delas:
    // 0 quebras falsas, as 3 printadas contam. Só 3 quebras reais nos dados: pode estar justa demais (cauda cortada e
    // monstro preso não medidos).
    static class ContadorQuebras
    {
        public const int Desl = 0x17E8;
        public const long FicaMs = 6000, JanelaVaciloMs = 3000, EsquecerMs = 60000;
        sealed class Estado
        {
            public int Vistos, Quebras, Contados, UltimoVacilos;
            public long VistoEm;
            public readonly Dictionary<int, long> Novos = new Dictionary<int, long>();
            public readonly List<long> Vacilos = new List<long>();
        }
        static readonly Dictionary<string, Estado> estados = new Dictionary<string, Estado>();

        // bits: u16 de M+0x17E8; vacilos: soma dos vacilos das partes (+6 de cada bloco); vivo: vida > 0
        public static int Atualizar(string chave, int bits, int vacilos, bool vivo, long agoraMs)
        {
            Estado e;
            if (!estados.TryGetValue(chave, out e))
            {
                // o que já estava aceso não conta (Indicador aberto no meio da caçada)
                estados[chave] = new Estado { Vistos = bits, UltimoVacilos = vacilos, VistoEm = agoraMs };
                return 0;
            }
            e.VistoEm = agoraMs;
            if (vacilos > e.UltimoVacilos) e.Vacilos.Add(agoraMs);
            e.UltimoVacilos = vacilos;
            e.Vacilos.RemoveAll(delegate(long t) { return agoraMs - t > FicaMs + JanelaVaciloMs * 2; });
            int novos = bits & ~e.Vistos;
            for (int b = 0; b < 16; b++) if (((novos >> b) & 1) != 0) e.Novos[b] = agoraMs;
            e.Vistos |= bits;
            var resolvidos = new List<int>();
            foreach (var kv in e.Novos)
            {
                if (((bits >> kv.Key) & 1) == 0) { resolvidos.Add(kv.Key); continue; }   // apagou antes: não era quebra
                if (agoraMs - kv.Value < FicaMs) continue;
                long t0 = kv.Value;
                // refutador 07/12: só com vacilo de alguma parte junto (±3 s). Sem isso, o Royal Ludroth fraco (bit 15
                // sem vacilo, apagou ao morrer) e o Indicador aberto no meio da caçada davam quebras falsas.
                if (e.Vacilos.Exists(delegate(long v) { return Math.Abs(v - t0) <= JanelaVaciloMs; })) { e.Quebras++; e.Contados |= 1 << kv.Key; }
                resolvidos.Add(kv.Key);
            }
            foreach (int b in resolvidos) e.Novos.Remove(b);
            // quebra contada cujo bit apaga com o monstro vivo não era quebra (estado): desconta
            int apagados = e.Contados & ~bits;
            if (vivo && apagados != 0)
                for (int b = 0; b < 16; b++) if (((apagados >> b) & 1) != 0) { e.Quebras--; e.Contados &= ~(1 << b); }
            return e.Quebras;
        }

        // Monstro que sumiu há mais de 60 s: esquece (outra missão pode pôr o mesmo monstro no mesmo lugar).
        public static void Esquecer(long agoraMs)
        {
            var velhos = new List<string>();
            foreach (var kv in estados) if (agoraMs - kv.Value.VistoEm > EsquecerMs) velhos.Add(kv.Key);
            foreach (string k in velhos) estados.Remove(k);
        }
    }

    static class LeitorPartes
    {
        public const int Desl = 0x17A4 + 0x46, TamParte = 12, Max = 8;
        static readonly Dictionary<string, int[]> cheios = new Dictionary<string, int[]>();

        public static List<Parte> Ler(IMemoria mem, Monstro m)
        {
            var lista = new List<Parte>();
            var info = Partes.De(m.Id);
            var b = new byte[TamParte * Max];
            if (info == null || !mem.Ler(m.Inicio + Desl, b, b.Length)) return lista;
            string[] nomes = info.NoIdioma;
            // Valor cheio de cada parte = valor do Kiranico × fator da missão. O fator sai da parte menos golpeada
            // (a de maior razão atual/Kiranico; parte intacta dá o fator exato). Junto com o maior valor já visto,
            // a barra fica certa mesmo se o Indicador abrir no meio da caçada.
            // O jogo arredonda para baixo (05/12, Arzuros ×0,95: 130→123, 180→171, 80→76, 150→142, 220→209). Cada
            // parte intacta diz que o fator está entre v/base e (v+1)/base. Limite de baixo L = maior v/base; as partes
            // cuja faixa alcança L são as intactas; limite de cima U = menor (v+1)/base entre elas; fator = meio.
            int n = Math.Min(nomes.Length, Max);
            double baixo = 0, cima = double.MaxValue;
            for (int i = 0; i < n; i++)
                if (info.Base[i] > 0) baixo = Math.Max(baixo, BitConverter.ToUInt16(b, i * TamParte + 8) / (double)info.Base[i]);
            for (int i = 0; i < n; i++)
            {
                if (info.Base[i] <= 0) continue;
                double topo = (BitConverter.ToUInt16(b, i * TamParte + 8) + 1) / (double)info.Base[i];
                if (topo > baixo) cima = Math.Min(cima, topo);
            }
            double fator = cima == double.MaxValue ? baixo : (baixo + cima) / 2;
            // mesmo lugar da memória pode ter outro monstro na missão seguinte: a chave inclui ID e vida inicial
            string chave = m.Inicio.ToString("X") + ":" + m.Id + ":" + m.HpInicial;
            int[] cheio;
            if (!cheios.TryGetValue(chave, out cheio)) { cheio = new int[Max]; cheios[chave] = cheio; }
            for (int i = 0; i < nomes.Length && i < Max; i++)
            {
                int o = i * TamParte;
                int vac = BitConverter.ToUInt16(b, o + 8);
                if (vac > cheio[i]) cheio[i] = vac;
                int pelaTabela = (int)Math.Floor(info.Base[i] * fator);
                if (pelaTabela > cheio[i]) cheio[i] = pelaTabela;
                if (nomes[i] == null) continue; // parte sem nome no Kiranico ("NO DATA"): conta para o fator, não aparece
                lista.Add(new Parte { Nome = nomes[i], Vacilo = vac, VaciloCheio = cheio[i], Vacilos = b[o + 6] });
            }
            return lista;
        }

        static readonly Stopwatch relogioQuebras = Stopwatch.StartNew();
        static readonly Dictionary<string, int> ultimasQuebras = new Dictionary<string, int>();
        static readonly Dictionary<string, long[]> primeiraVista = new Dictionary<string, long[]>(); // chave → {ms, dano} na 1ª vez, ms da última vez
        public static List<MonstroNaTela> LerTudo(IMemoria mem, List<Monstro> monstros)
        {
            var r = new List<MonstroNaTela>();
            var b2 = new byte[2];
            foreach (var m in monstros)
            {
                var mt = new MonstroNaTela { M = m, Partes = Ler(mem, m) };
                string chave = m.Inicio.ToString("X") + ":" + m.Id + ":" + m.HpInicial;
                int vac = 0; foreach (var p in mt.Partes) vac += p.Vacilos;
                int q;
                if (mem.Ler(m.Inicio + ContadorQuebras.Desl, b2, 2))
                    ultimasQuebras[chave] = ContadorQuebras.Atualizar(chave, BitConverter.ToUInt16(b2, 0), vac, m.Hp > 0, relogioQuebras.ElapsedMilliseconds);
                mt.Quebras = ultimasQuebras.TryGetValue(chave, out q) ? q : 0; // leitura falhou: fica o último número
                long agoraMs = relogioQuebras.ElapsedMilliseconds;
                long[] ini;
                if (!primeiraVista.TryGetValue(chave, out ini)) { ini = new long[] { agoraMs, mt.Dano, agoraMs }; primeiraVista[chave] = ini; }
                ini[2] = agoraMs;
                if (mt.Dano < ini[1]) { ini[0] = agoraMs; ini[1] = mt.Dano; } // a vida subiu (outra missão no mesmo lugar): recomeça
                if (agoraMs - ini[0] >= 5000 && mt.Dano > ini[1]) mt.DanoPorSeg = (mt.Dano - ini[1]) * 1000.0 / (agoraMs - ini[0]);
                r.Add(mt);
            }
            ContadorQuebras.Esquecer(relogioQuebras.ElapsedMilliseconds);
            // monstro sumido há 10 min sai da lista (refutador 10/12: ela só crescia)
            var velhos = new List<string>();
            foreach (var kv in primeiraVista) if (relogioQuebras.ElapsedMilliseconds - kv.Value[2] > 600000) velhos.Add(kv.Key);
            foreach (string k in velhos) primeiraVista.Remove(k);
            return r;
        }
    }

    // Tempo da caçada, o mesmo relógio do jogo (pedido dele em 07/12: hora + tempo da caçada na tela, para printar na
    // hora em que quebrar uma parte). Medido em 07/12 na gravação das caçadas do Kut-Ku e do Nibelsnarf: a missão fica
    // em base + U32(main+0x188AD90); +0x20 = limite em quadros (180000 = 50 min a 60 por segundo), +0x1C = quanto falta
    // (desce ~57 por segundo de relógio de parede, com o jogo um pouco abaixo de 60), +0xEC = 0x09 em missão, 0x29
    // concluída, 0 fora. A base e o código do jogo vêm da mesma busca do programa do Discord (LeitorEstilo).
    static class LeitorMissao
    {
        const long PtrMissao = 0x188AD90;
        const uint LimiteMax = 90 * 60 * 60; // 90 min em quadros: as missões do jogo vão até 50 min

        // segundos de caçada; -1 = sem missão ou sem leitura confiável
        public static int Segundos(IMemoria mem, long main0, long baseJogo)
        {
            if (main0 == 0 || baseJogo == 0) return -1;
            var b = new byte[4];
            if (!mem.Ler(main0 + PtrMissao, b, 4)) return -1;
            uint ptr = BitConverter.ToUInt32(b, 0);
            if (ptr == 0) return -1;
            var m = new byte[0xF0];
            if (!mem.Ler(baseJogo + ptr, m, m.Length)) return -1;
            uint falta = BitConverter.ToUInt32(m, 0x1C), limite = BitConverter.ToUInt32(m, 0x20);
            // só os estados medidos (refutador 07/12: aceitar qualquer byte ≠ 0 deixava lixo virar "00:00")
            if ((m[0xEC] != 0x09 && m[0xEC] != 0x29) || limite == 0 || limite > LimiteMax || falta > limite) return -1;
            return (int)((limite - falta) / 60);
        }
    }

    // O que vai nos relógios embaixo do bloco.
    sealed class Relogios
    {
        public string Hora;        // hora do PC, HH:mm:ss
        public int CacadaSegundos = -1;

        public string Cacada()
        {
            if (CacadaSegundos < 0) return "--:--";
            return (CacadaSegundos / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (CacadaSegundos % 60).ToString("00", CultureInfo.InvariantCulture);
        }
    }

    // ---------------------------------------------------------------- configuração

    sealed class ConfigIndicador
    {
        public bool Ligado = true;
        public int X = 100, Y = 0, AjusteX = 0, AjusteY = 0, Tamanho = 100, OpacidadeFundo = 88; // 07/12: 75 → 88, o cenário claro lavava as letras
        public Color CorVida = Color.DodgerBlue, CorFundo = Color.FromArgb(0x1E, 0x23, 0x28), CorTexto = Color.WhiteSmoke;
        // 07/12: as barras das partes eram laranja; ele pediu azul, um pouco mais claro que o da vida (dodgerblue).
        public Color CorPartes = Color.FromArgb(0x64, 0xB4, 0xFF);
        public bool MostrarPartes = true, MostrarRelogios = true;
        public bool MostrarDano = false; // 10/12: dano da equipe (o app liga no ini dele; o Indicador de sempre fica sem)
        public bool AbrirComEden = true; // 08/12: "nao" = o atalho do Eden não liga o Indicador; ele abre pelo atalho próprio

        static bool Sim(string v)
        {
            return !(v.Equals("nao", StringComparison.OrdinalIgnoreCase) || v.Equals("não", StringComparison.OrdinalIgnoreCase)
                     || v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase));
        }

        public static bool LerCor(string v, out Color c)
        {
            c = Color.Empty;
            v = v.Trim();
            if (Regex.IsMatch(v, "^#[0-9A-Fa-f]{6}$"))
            {
                c = Color.FromArgb(int.Parse(v.Substring(1, 2), NumberStyles.HexNumber), int.Parse(v.Substring(3, 2), NumberStyles.HexNumber),
                                   int.Parse(v.Substring(5, 2), NumberStyles.HexNumber));
                return true;
            }
            var k = Color.FromName(v); // nomes de cor do CSS (dodgerblue, royalblue...), os mesmos do Indicador antigo
            if (k.IsKnownColor) { c = Color.FromArgb(k.R, k.G, k.B); return true; }
            return false;
        }

        public static ConfigIndicador Ler(string caminho, Action<string> anota)
        {
            var c = new ConfigIndicador();
            if (caminho == null || !File.Exists(caminho)) { anota("sem " + caminho + "; usando o padrão"); return c; }
            foreach (string bruta in File.ReadAllLines(caminho, Encoding.UTF8))
            {
                string linha = bruta.Trim();
                int com = linha.IndexOf('#');
                if (com == 0 || linha.Length == 0 || linha.StartsWith(";") || linha.StartsWith("[")) continue;
                int igual = linha.IndexOf('=');
                if (igual < 0) continue;
                string chave = linha.Substring(0, igual).Trim().ToLowerInvariant();
                string valor = linha.Substring(igual + 1).Trim();
                int n; Color cor;
                switch (chave)
                {
                    case "ligado": c.Ligado = Sim(valor); break;
                    case "mostrar_partes": c.MostrarPartes = Sim(valor); break;
                    case "abrir_com_eden": c.AbrirComEden = Sim(valor); break;
                    case "mostrar_relogios": c.MostrarRelogios = Sim(valor); break;
                    case "mostrar_dano": c.MostrarDano = Sim(valor); break;
                    case "cor_partes": if (LerCor(valor, out cor)) c.CorPartes = cor; else anota("cor_partes inválida: " + valor); break;
                    case "x": if (int.TryParse(valor, out n) && n >= 0 && n <= 100) c.X = n; else anota("x inválido (0 a 100): " + valor); break;
                    case "y": if (int.TryParse(valor, out n) && n >= 0 && n <= 100) c.Y = n; else anota("y inválido (0 a 100): " + valor); break;
                    case "ajuste_x": if (int.TryParse(valor, out n)) c.AjusteX = n; else anota("ajuste_x inválido: " + valor); break;
                    case "ajuste_y": if (int.TryParse(valor, out n)) c.AjusteY = n; else anota("ajuste_y inválido: " + valor); break;
                    // 25: o menor que o ajuste no jogo salva (tela de 300%); o desenho ainda não passa do mínimo legível
                    case "tamanho": if (int.TryParse(valor, out n) && n >= 25 && n <= Ajuste.TamanhoMax) c.Tamanho = n; else anota("tamanho inválido (25 a 300): " + valor); break;
                    case "opacidade_fundo": if (int.TryParse(valor, out n) && n >= 0 && n <= 100) c.OpacidadeFundo = n; else anota("opacidade_fundo inválida (0 a 100): " + valor); break;
                    case "cor_vida": if (LerCor(valor, out cor)) c.CorVida = cor; else anota("cor_vida inválida: " + valor); break;
                    case "cor_fundo": if (LerCor(valor, out cor)) c.CorFundo = cor; else anota("cor_fundo inválida: " + valor); break;
                    case "cor_texto": if (LerCor(valor, out cor)) c.CorTexto = cor; else anota("cor_texto inválida: " + valor); break;
                    default: anota("opção desconhecida ignorada: " + chave); break;
                }
            }
            return c;
        }

        // Salva chaves no ini sem mexer no resto: comentários, acentos, BOM e o fim de cada linha ficam como estavam
        // (o ini instalado tem linhas com CRLF e com LF misturadas). Chave que não existe entra no fim. Grava num
        // arquivo ao lado e troca de uma vez: se o PC desligar no meio, fica o ini antigo inteiro.
        public static void Gravar(string caminho, IList<KeyValuePair<string, string>> valores)
        {
            byte[] bruto = File.Exists(caminho) ? File.ReadAllBytes(caminho) : new byte[0];
            bool bom = bruto.Length >= 3 && bruto[0] == 0xEF && bruto[1] == 0xBB && bruto[2] == 0xBF;
            var utf8 = new UTF8Encoding(false);
            string texto = utf8.GetString(bruto, bom ? 3 : 0, bruto.Length - (bom ? 3 : 0));
            string nl = texto.Contains("\r\n") || texto.Length == 0 ? "\r\n" : "\n";
            foreach (var kv in valores)
            {
                var re = new Regex(@"(?im)^([ \t]*" + Regex.Escape(kv.Key) + @"[ \t]*=)[^\r\n]*");
                if (re.IsMatch(texto)) texto = re.Replace(texto, m => m.Groups[1].Value + " " + kv.Value);
                else
                {
                    if (texto.Length > 0 && !texto.EndsWith("\n")) texto += nl;
                    texto += kv.Key + " = " + kv.Value + nl;
                }
            }
            string temp = caminho + ".novo";
            var saida = new List<byte>();
            if (bom) saida.AddRange(new byte[] { 0xEF, 0xBB, 0xBF });
            saida.AddRange(utf8.GetBytes(texto));
            try
            {
                File.WriteAllBytes(temp, saida.ToArray());
                if (File.Exists(caminho)) File.Replace(temp, caminho, null); else File.Move(temp, caminho);
            }
            // falhou (ini só de leitura...): não deixa o .novo na pasta — só se o ini continua lá (se a troca falhou no
            // meio e o ini sumiu, o .novo é a cópia boa e fica)
            finally { if (File.Exists(temp) && File.Exists(caminho)) File.Delete(temp); }
        }
    }

    // ---------------------------------------------------------------- ajuste no jogo (Ctrl+Alt+I)
    // Pedido dele em 07/12 (tarde): mudar lugar e tamanho do bloco com o jogo aberto, e o bloco pequeno continuar
    // legível. As contas ficam aqui, sem janela, para dar para testar (--testar-ajuste).

    static class Ajuste
    {
        public const int Passo = 4, PassoRapido = 40, PassoTamanho = 5, TamanhoMax = 300;
        // Menor escala de desenho: a letra das partes fica com 9 px e o número das barras com 8 px. Escolhido olhando
        // imagens do bloco a 50%, 60%, 70% e 80% da tela de 125% dele (anotado em CONTINUIDADE-MODULOS.md, 07/12 tarde).
        public const float EscalaMinima = 0.75f;

        public static int TamanhoMinimo(float escalaTela)
        {
            int t = (int)Math.Ceiling(EscalaMinima / escalaTela * 100f / PassoTamanho - 0.0001f) * PassoTamanho;
            return Math.Max(25, Math.Min(TamanhoMax, t));
        }

        // Um comando: esq, dir, cima, baixo (com "+" no fim = rápido), mais, menos.
        public static void Aplicar(ConfigIndicador c, string cmd, Rectangle area, Size bloco, float escalaTela)
        {
            int passo = cmd.EndsWith("+") ? PassoRapido : Passo, min = TamanhoMinimo(escalaTela);
            // ini com tamanho abaixo do mínimo: o desenho já está no mínimo, então o ajuste parte dele (refutador 07/12:
            // com 50 no ini, apertar − levava a 60 e o número subia)
            c.Tamanho = Math.Max(min, c.Tamanho);
            switch (cmd.TrimEnd('+'))
            {
                case "esq": c.AjusteX -= passo; break;
                case "dir": c.AjusteX += passo; break;
                case "cima": c.AjusteY -= passo; break;
                case "baixo": c.AjusteY += passo; break;
                // de 5 em 5 (63 → 65 ou 60), sem passar do mínimo legível nem de 300
                case "mais": c.Tamanho = Math.Min(TamanhoMax, Math.Max(min, (c.Tamanho / PassoTamanho + 1) * PassoTamanho)); break;
                case "menos": c.Tamanho = Math.Max(min, Math.Min(TamanhoMax, ((c.Tamanho + PassoTamanho - 1) / PassoTamanho - 1) * PassoTamanho)); break;
                default: return;
            }
            Normalizar(c, area, bloco);
        }

        // O bloco não sai da tela do jogo (Desenho.Posicao segura na borda). Aqui o ajuste guardado fica igual ao que
        // aparece: na borda, apertar mais seta não acumula pixels escondidos que depois "prendem" o bloco.
        public static void Normalizar(ConfigIndicador c, Rectangle area, Size bloco)
        {
            Point livre = Desenho.PosicaoSemLimite(area, bloco, c), certa = Desenho.Posicao(area, bloco, c);
            c.AjusteX += certa.X - livre.X;
            c.AjusteY += certa.Y - livre.Y;
        }

        // Monstro de exemplo para posicionar o bloco na vila (sem monstro grande na tela).
        public static List<MonstroNaTela> Exemplo()
        {
            const int id = 32; // Tigrex
            var mt = new MonstroNaTela { M = new Monstro { Id = id, Nome = "Exemplo (" + Monstros.Grandes[id] + ")", Hp = 6200, HpInicial = 10000 } };
            var info = Partes.De(id);
            int[] vac = { 150, 220, 90, 260, 200, 120, 180, 210 };
            for (int i = 0; info != null && i < info.NoIdioma.Length && i < LeitorPartes.Max; i++)
                if (info.NoIdioma[i] != null) mt.Partes.Add(new Parte { Nome = info.NoIdioma[i], Vacilo = vac[i] * 2 / 3, VaciloCheio = vac[i], Vacilos = i % 3 == 0 ? 1 : 0 });
            return new List<MonstroNaTela> { mt };
        }
    }

    // ---------------------------------------------------------------- desenho (sem janela: dá para testar)

    static class Desenho
    {
        // Ícones de 72 px tirados do jogo (pasta "icones": mon_<id>.png e danger.png).
        static readonly Dictionary<string, Image> icones = new Dictionary<string, Image>();
        public static string PastaIcones;
        public static volatile string NomeCacador; // 10/12: lido da ficha do personagem (null = ainda não)

        static Image Icone(int id)
        {
            string nome = Monstros.SemIcone.Contains(id) ? "danger" : "mon_" + id.ToString(CultureInfo.InvariantCulture);
            Image img;
            if (icones.TryGetValue(nome, out img)) return img;
            string arq = PastaIcones == null ? null : Path.Combine(PastaIcones, nome + ".png");
            img = null;
            if (arq != null && File.Exists(arq))
                using (var fs = File.OpenRead(arq)) img = new Bitmap(Image.FromStream(fs));
            icones[nome] = img;
            return img;
        }

        // escalaTela: ampliação do Windows (1,25 = 125%). Até 06/12 era ignorada: na tela dele (125%) as letras das partes
        // saíam com ~9 px, serrilhadas. Agora o bloco acompanha a ampliação, as letras são maiores e o texto é suavizado
        // sem "encaixe na grade" (o encaixe deixava as letras pequenas tortas).
        // 07/12 (tarde), para o bloco pequeno continuar legível (pedido dele: se não ler, que seja por ser pequeno, não
        // por serrilhado ou borrado):
        //  - a escala nunca fica abaixo de Ajuste.EscalaMinima;
        //  - letras em tamanho de pixel inteiro, suavizadas E encaixadas nos pixels (AntiAliasGridFit): o encaixe deixa
        //    as hastes das letras pequenas com 1 px cheio em vez de 2 px meio cinza. Em 06/12 o encaixe tinha deixado
        //    letras "tortas" porque o tamanho da letra era quebrado (11,5 × 1,25 = 14,375 px); inteiro, isso não acontece;
        //  - retângulos (barras, trilhos) com borda em pixel inteiro: antes, num tamanho quebrado, a borda saía meio
        //    azul, meio fundo (borrada);
        //  - texto começa em pixel inteiro e a sombra do número anda 1 px inteiro (antes 0,6 px: o número embolava).
        public static Bitmap Desenhar(List<MonstroNaTela> monstros, ConfigIndicador cfg, float escalaTela, Relogios rel)
        {
            float s = Math.Max(Ajuste.EscalaMinima, cfg.Tamanho / 100f * escalaTela);
            int larg = (int)(380 * s), margem = (int)(8 * s), lado = (int)(52 * s);
            int colunas = 2, alturaParte = (int)(20 * s), alturaRelogio = (int)(18 * s);
            var fonteNome = new Font("Segoe UI", Px(13f * s), FontStyle.Bold, GraphicsUnit.Pixel);
            var fonteNum = new Font("Segoe UI", Px(12f * s), FontStyle.Bold, GraphicsUnit.Pixel);
            var fonteParte = new Font("Segoe UI", Px(11.5f * s), FontStyle.Regular, GraphicsUnit.Pixel);
            var fonteBarra = new Font("Segoe UI", Px(13f * s), FontStyle.Bold, GraphicsUnit.Pixel); // 07/12: 10,5 → 13 (pedido dele: números maiores)
            try
            {
                // altura total
                int alt = margem;
                var alturas = new List<int>();
                foreach (var mt in monstros)
                {
                    int linhasPartes = cfg.MostrarPartes ? (mt.Partes.Count + colunas - 1) / colunas : 0;
                    int h = lado + (cfg.MostrarDano ? alturaParte : 0) + (linhasPartes > 0 ? (int)(4 * s) + linhasPartes * alturaParte : 0);
                    alturas.Add(h);
                    alt += h + margem;
                }
                bool relogios = cfg.MostrarRelogios && rel != null;
                if (relogios) alt += 2 * alturaRelogio + margem / 2;
                if (monstros.Count == 0) alt = 1;
                var bmp = new Bitmap(larg, alt, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.PixelOffsetMode = PixelOffsetMode.Half; // retângulo de coordenada inteira cobre pixels inteiros
                    g.TextContrast = 0; // letra clara no fundo escuro: traço mais cheio (comparei 0, 2, 4 e 8 no tamanho mínimo)
                    g.Clear(Color.Transparent);
                    if (monstros.Count == 0) return bmp;
                    using (var fundo = new SolidBrush(Color.FromArgb(cfg.OpacidadeFundo * 255 / 100, cfg.CorFundo)))
                    using (var caminho = Retangulo(new RectangleF(0, 0, larg, alt), 8 * s))
                        g.FillPath(fundo, caminho);
                    // borda fina e firme: o quadrado tem contorno definido sobre qualquer cenário (07/12)
                    // acompanha o fundo (refutador: com opacidade_fundo = 0 sobrava uma moldura em volta de nada)
                    if (cfg.OpacidadeFundo >= 20)
                        using (var contorno = new Pen(Color.FromArgb(Math.Min(235, cfg.OpacidadeFundo * 255 / 100 + 30), Clarear(cfg.CorFundo, 48)), 1f))
                        using (var caminho = Retangulo(new RectangleF(0.5f, 0.5f, larg - 1, alt - 1), 8 * s))
                            g.DrawPath(contorno, caminho);
                    int y = margem;
                    for (int i = 0; i < monstros.Count; i++)
                    {
                        DesenharMonstro(g, monstros[i], cfg, s, margem, y, larg, lado, colunas, alturaParte, fonteNome, fonteNum, fonteParte, fonteBarra);
                        y += alturas[i] + margem;
                    }
                    // Relógios, um embaixo do outro: hora do PC (para casar o print com a gravação) e tempo da caçada.
                    if (relogios)
                    {
                        using (var rotulo = new SolidBrush(Misturar(cfg.CorTexto, cfg.CorFundo, 0.72f))) // opaco: transparente deixava o cenário passar pela letra
                        using (var valor = new SolidBrush(cfg.CorTexto))
                        {
                            float xv = margem + 62 * s;
                            Escrever(g, Idioma.T("Hora", "Time"), fonteParte, rotulo, margem, y);
                            Escrever(g, rel.Hora ?? "--:--:--", fonteNum, valor, xv, y);
                            Escrever(g, Idioma.T("Caçada", "Hunt"), fonteParte, rotulo, margem, y + alturaRelogio);
                            Escrever(g, rel.Cacada(), fonteNum, valor, xv, y + alturaRelogio);
                        }
                    }
                }
                return bmp;
            }
            finally { fonteNome.Dispose(); fonteNum.Dispose(); fonteParte.Dispose(); fonteBarra.Dispose(); }
        }

        static void DesenharMonstro(Graphics g, MonstroNaTela mt, ConfigIndicador cfg, float s, int margem, int y, int larg, int lado,
                                    int colunas, int alturaParte, Font fonteNome, Font fonteNum, Font fonteParte, Font fonteBarra)
        {
            var m = mt.M;
            var ic = Icone(m.Id);
            if (ic != null)
            {
                var antes = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                // TileFlipXY: sem a franja escura que a redução de alta qualidade põe na borda da imagem
                using (var atr = new ImageAttributes())
                {
                    atr.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(ic, new Rectangle(margem, y, lado, lado), 0, 0, ic.Width, ic.Height, GraphicsUnit.Pixel, atr);
                }
                g.InterpolationMode = antes;
            }
            int x0 = margem + lado + (int)(8 * s), largBarra = larg - x0 - margem;
            using (var texto = new SolidBrush(cfg.CorTexto))
            {
                // 08/12 (pedido dele): vida em números na linha de cima, à direita, antes do %, no mesmo peso; a barra fica
                // limpa (o número dentro da barra azul era difícil de ler). Nome longo encolhe com "…" para não encostar.
                string pct = m.Porcentagem.ToString(CultureInfo.InvariantCulture) + "%";
                var ptBR = CultureInfo.GetCultureInfo(Idioma.Ingles ? "en-US" : "pt-BR");
                string nums = m.Hp.ToString("N0", ptBR) + " / " + m.HpInicial.ToString("N0", ptBR);
                var tam = g.MeasureString(pct, fonteNum);
                var tn = g.MeasureString(nums, fonteNum);
                float xPct = larg - margem - tam.Width + 2 * s, xNums = xPct - tn.Width - 6 * s;
                Escrever(g, Encurtar(g, m.Nome, fonteNome, (int)(xNums - x0 - 4 * s)), fonteNome, texto, x0 - 2 * s, y + 2 * s);
                Escrever(g, nums, fonteNum, texto, xNums, y + 2 * s);
                Escrever(g, pct, fonteNum, texto, xPct, y + 2 * s);
                if (mt.Quebras > 0 && cfg.MostrarPartes) // experimental: contador de quebras em amarelo, depois do nome (vai junto com as partes)
                    using (var amarelo = new SolidBrush(Desenho.CorMoldura))
                        Escrever(g, mt.Quebras == 1 ? Idioma.T("1 quebra", "1 break") : mt.Quebras + Idioma.T(" quebras", " breaks"), fonteParte, amarelo, x0 - 2 * s + g.MeasureString(m.Nome, fonteNome).Width + 4 * s, y + 3 * s);
                // barra de vida
                int by = Arred(y + 24 * s), bh = Arred(14 * s);
                using (var trilho = new SolidBrush(Color.FromArgb(200, 12, 14, 18)))
                    g.FillRectangle(trilho, x0, by, largBarra, bh);
                float frac = m.HpInicial > 0 ? Math.Max(0f, Math.Min(1f, (float)m.Hp / m.HpInicial)) : 0f;
                using (var vida = new SolidBrush(cfg.CorVida))
                    g.FillRectangle(vida, x0, by, Arred(largBarra * frac), bh);
            }
            int yDano = y + lado;
            if (cfg.MostrarDano)
                using (var rotulo = new SolidBrush(Misturar(cfg.CorTexto, cfg.CorFundo, 0.72f)))
                using (var valor = new SolidBrush(cfg.CorTexto))
                {
                    var cult = CultureInfo.GetCultureInfo(Idioma.Ingles ? "en-US" : "pt-BR");
                    // 10/12 (pedido dele): "Astrea — 8.432 de dano". Sozinho é o dano dele com o Palico; em grupo, a soma.
                    string r = (NomeCacador ?? Idioma.T("Caçador", "Hunter")) + "  —";
                    Escrever(g, r, fonteParte, rotulo, margem, yDano);
                    string v = mt.Dano.ToString("N0", cult) + Idioma.T(" de dano", " damage");
                    Escrever(g, v, fonteNum, valor, margem + g.MeasureString(r, fonteParte).Width + 6 * s, yDano);
                    yDano += alturaParte;
                }
            if (!cfg.MostrarPartes || mt.Partes.Count == 0) return;
            int yp = yDano + (int)(4 * s);
            int largCol = (larg - 2 * margem) / colunas;
            // 07/12: barra mais alta, com o número do que falta escrito dentro (pedido dele) e azul claro no lugar do
            // laranja. O número é a "vida de vacilo" que falta até a parte fazer o monstro vacilar de novo; quantos
            // vacilos quebram cada parte ainda não foi medido (os prints dele na hora da quebra vão dizer).
            int sombraPx = Math.Max(1, Arred(s)); // sombra em pixel inteiro: com 0,6 px o número embolava
            using (var texto = new SolidBrush(Misturar(cfg.CorTexto, cfg.CorFundo, 0.9f))) // opaco (antes 88% transparente)
            using (var trilho = new SolidBrush(Color.FromArgb(200, 12, 14, 18)))
            using (var barra = new SolidBrush(cfg.CorPartes))
            using (var sombra = new SolidBrush(CorContorno(cfg.CorTexto)))
            using (var numero = new SolidBrush(cfg.CorTexto))
            {
                // 36 px no fim da coluna para o "×N" (com 26, "×12" encostava no nome da coluna da direita)
                int largBarraParte = Arred(58 * s), altBarraParte = Arred(16 * s); // 14 → 16 para o número maior
                float largNome = largCol - largBarraParte - 36 * s;
                for (int i = 0; i < mt.Partes.Count; i++)
                {
                    var p = mt.Partes[i];
                    int px = margem + (i % colunas) * largCol, py = yp + (i / colunas) * alturaParte;
                    Escrever(g, Encurtar(g, p.Nome, fonteParte, largNome), fonteParte, texto, px, py);
                    int bx = Arred(px + largNome + 2 * s), bpy = py + Arred(2 * s);
                    g.FillRectangle(trilho, bx, bpy, largBarraParte, altBarraParte);
                    float f = p.VaciloCheio > 0 ? (float)p.Vacilo / p.VaciloCheio : 0f;
                    g.FillRectangle(barra, bx, bpy, Arred(largBarraParte * Math.Max(0f, Math.Min(1f, f))), altBarraParte);
                    string n = p.Vacilo.ToString(CultureInfo.InvariantCulture);
                    var tn = g.MeasureString(n, fonteBarra);
                    int nx = Arred(bx + (largBarraParte - tn.Width) / 2), ny = Arred(bpy + (altBarraParte - tn.Height) / 2 + 0.5f * s);
                    EscreverComContorno(g, n, fonteBarra, numero, sombra, nx, ny, sombraPx);
                    if (p.Vacilos > 0) Escrever(g, "×" + p.Vacilos.ToString(CultureInfo.InvariantCulture), fonteParte, texto, bx + largBarraParte + 3 * s, py);
                }
            }
        }

        // Contorno em volta do texto, 8 direções (antes só sombra embaixo/à direita): borda nítida em fundo claro ou escuro.
        static void EscreverComContorno(Graphics g, string t, Font f, Brush texto, Brush contorno, float x, float y, int px)
        {
            for (int ox = -px; ox <= px; ox += px)
                for (int oy = -px; oy <= px; oy += px)
                    if (ox != 0 || oy != 0) Escrever(g, t, f, contorno, x + ox, y + oy);
            Escrever(g, t, f, texto, x, y);
        }
        // texto claro → contorno quase preto; texto escuro (cor_texto do ini) → contorno claro
        static Color CorContorno(Color texto)
        {
            double l = 0.299 * texto.R + 0.587 * texto.G + 0.114 * texto.B;
            return l > 128 ? Color.FromArgb(235, 8, 10, 14) : Color.FromArgb(235, 236, 239, 243);
        }
        static Color Misturar(Color a, Color b, float fa) { return Color.FromArgb((int)(a.R * fa + b.R * (1 - fa)), (int)(a.G * fa + b.G * (1 - fa)), (int)(a.B * fa + b.B * (1 - fa))); }
        static Color Clarear(Color c, int d) { return Color.FromArgb(Math.Min(255, c.R + d), Math.Min(255, c.G + d), Math.Min(255, c.B + d)); }
        static int Arred(float v) { return (int)Math.Round(v, MidpointRounding.AwayFromZero); }
        static float Px(float v) { return Math.Max(1f, (float)Math.Round(v, MidpointRounding.AwayFromZero)); } // letra em pixel inteiro
        // Texto sem o deslocamento de meio pixel: o PixelOffsetMode.Half acerta retângulos e imagens, mas desloca as
        // letras encaixadas nos pixels e as borra (refutador 07/12: traço cheio caía de 41 para 18 pixels numa letra de 9 px).
        static void Escrever(Graphics g, string t, Font f, Brush b, float x, float y)
        {
            var antes = g.PixelOffsetMode;
            g.PixelOffsetMode = PixelOffsetMode.None;
            g.DrawString(t, f, b, Arred(x), Arred(y));
            g.PixelOffsetMode = antes;
        }

        static string Encurtar(Graphics g, string t, Font f, float larg)
        {
            if (g.MeasureString(t, f).Width <= larg) return t;
            while (t.Length > 3 && g.MeasureString(t + "…", f).Width > larg) t = t.Substring(0, t.Length - 1);
            return t + "…";
        }

        static GraphicsPath Retangulo(RectangleF r, float raio)
        {
            var p = new GraphicsPath();
            float d = raio * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // Onde fica o bloco: x e y de 0 a 100 (% da área do jogo, como no Indicador antigo) + ajuste em pixels.
        public static Point PosicaoSemLimite(Rectangle areaDoJogo, Size bloco, ConfigIndicador cfg)
        {
            int x = areaDoJogo.Left + (areaDoJogo.Width - bloco.Width) * cfg.X / 100 + cfg.AjusteX;
            int y = areaDoJogo.Top + (areaDoJogo.Height - bloco.Height) * cfg.Y / 100 + cfg.AjusteY;
            return new Point(x, y);
        }

        // 07/12: segura o bloco dentro da tela do jogo (com o ajuste no jogo dava para empurrá-lo para fora e perdê-lo).
        // Bloco maior que a tela: encosta em cima/à esquerda.
        public static Point Posicao(Rectangle areaDoJogo, Size bloco, ConfigIndicador cfg)
        {
            var p = PosicaoSemLimite(areaDoJogo, bloco, cfg);
            int x = Math.Max(areaDoJogo.Left, Math.Min(p.X, areaDoJogo.Right - bloco.Width));
            int y = Math.Max(areaDoJogo.Top, Math.Min(p.Y, areaDoJogo.Bottom - bloco.Height));
            return new Point(x, y);
        }

        // Modo de ajuste: o bloco com uma moldura amarela e, logo acima ou abaixo dele, as teclas. As instruções têm
        // tamanho fixo (só a ampliação do Windows), para ler mesmo com o bloco no mínimo. O bloco fica no mesmo lugar
        // de sempre; "deslocBloco" diz onde ele está dentro da imagem maior.
        public static readonly Color CorMoldura = Color.FromArgb(0xFF, 0xD2, 0x3C);
        // legendaDireita: bloco encostado na direita da tela; as instruções (mais largas que o bloco no tamanho mínimo)
        // terminam na borda direita do bloco em vez de passar da tela (refutador 07/12).
        public static Bitmap ComMoldura(Bitmap bloco, string titulo, float escalaTela, bool legendaAcima, bool legendaDireita, out Point deslocBloco)
        {
            float e = escalaTela;
            string[] linhas = {
                titulo,
                "Setas: mover   (Shift + setas: rápido)",
                "+ e −: tamanho     Enter: salvar     Esc: desfazer",
            };
            using (var f1 = new Font("Segoe UI", Px(13f * e), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var f2 = new Font("Segoe UI", Px(12f * e), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var medir = Graphics.FromImage(bloco))
            {
                int pad = Arred(6 * e), borda = Math.Max(2, Arred(2 * e)), alturaLinha = Arred(17 * e);
                float largTexto = 0;
                for (int i = 0; i < linhas.Length; i++) largTexto = Math.Max(largTexto, medir.MeasureString(linhas[i], i == 0 ? f1 : f2).Width);
                int largLegenda = (int)Math.Ceiling(largTexto) + 2 * pad, altLegenda = linhas.Length * alturaLinha + 2 * pad;
                int larg = Math.Max(bloco.Width, largLegenda), alt = bloco.Height + altLegenda;
                int yBloco = legendaAcima ? altLegenda : 0, yLegenda = legendaAcima ? 0 : bloco.Height;
                int xBloco = legendaDireita ? larg - bloco.Width : 0, xLegenda = legendaDireita ? larg - largLegenda : 0;
                deslocBloco = new Point(xBloco, yBloco);
                var bmp = new Bitmap(larg, alt, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.TextContrast = 0;
                    g.Clear(Color.Transparent);
                    g.DrawImageUnscaled(bloco, xBloco, yBloco);
                    using (var moldura = new SolidBrush(CorMoldura))
                    {
                        g.FillRectangle(moldura, xBloco, yBloco, bloco.Width, borda);
                        g.FillRectangle(moldura, xBloco, yBloco + bloco.Height - borda, bloco.Width, borda);
                        g.FillRectangle(moldura, xBloco, yBloco, borda, bloco.Height);
                        g.FillRectangle(moldura, xBloco + bloco.Width - borda, yBloco, borda, bloco.Height);
                    }
                    using (var fundo = new SolidBrush(Color.FromArgb(235, 16, 18, 22)))
                        g.FillRectangle(fundo, xLegenda, yLegenda, largLegenda, altLegenda);
                    using (var amarelo = new SolidBrush(CorMoldura))
                    using (var branco = new SolidBrush(Color.WhiteSmoke))
                        for (int i = 0; i < linhas.Length; i++)
                            Escrever(g, linhas[i], i == 0 ? f1 : f2, i == 0 ? (Brush)amarelo : branco, xLegenda + pad, yLegenda + pad + i * alturaLinha);
                }
                return bmp;
            }
        }
    }

    // ---------------------------------------------------------------- janela por cima do jogo (clique passa através)

    sealed class Janela : Form
    {
        [StructLayout(LayoutKind.Sequential)] struct PONTO { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct TAMANHO { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct MISTURA { public byte op, flags, alfa, formato; }
        [DllImport("user32.dll", SetLastError = true)] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dcTela, ref PONTO destino, ref TAMANHO tam, IntPtr dc, ref PONTO origem, int chave, ref MISTURA m, int flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // camadas + clique passa + sem botão na barra de tarefas + não rouba o foco + sempre por cima
                cp.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x8000000 | 0x8;
                return cp;
            }
        }
        protected override bool ShowWithoutActivation { get { return true; } }

        // Teclas de atalho do Windows (valem com o jogo na frente). Chegam como WM_HOTKEY com o número registrado.
        [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
        public const uint Alt = 0x1, Ctrl = 0x2, Shift = 0x4, SemRepetir = 0x4000;
        public event Action<int> Atalho;
        public bool Registrar(int id, uint mods, uint vk) { return RegisterHotKey(Handle, id, mods, vk); }
        public void Soltar(int id) { UnregisterHotKey(Handle, id); }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && Atalho != null) { Atalho(m.WParam.ToInt32()); return; }
            base.WndProc(ref m);
        }

        public Janela()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
        }

        public void Mostrar(Bitmap bmp, Point onde)
        {
            IntPtr tela = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(tela), hb = bmp.GetHbitmap(Color.FromArgb(0)), velho = SelectObject(dc, hb);
            try
            {
                var tam = new TAMANHO { cx = bmp.Width, cy = bmp.Height };
                var origem = new PONTO();
                var destino = new PONTO { x = onde.X, y = onde.Y };
                var mistura = new MISTURA { op = 0, flags = 0, alfa = 255, formato = 1 };
                UpdateLayeredWindow(Handle, tela, ref destino, ref tam, dc, ref origem, 0, ref mistura, 2);
            }
            finally
            {
                SelectObject(dc, velho); DeleteObject(hb); DeleteDC(dc); ReleaseDC(IntPtr.Zero, tela);
            }
            if (!Visible) Show();
        }
    }

    // ---------------------------------------------------------------- programa

    static class ProgramaIndicador
    {
        static readonly Regex TituloDoJogo = new Regex(@"MONSTER HUNTER GENERATIONS ULTIMATE|\(0100770008DD8000\)");
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref Point p);
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

        internal static string arquivoLog;
        static float escalaTela = 1f;
        static long semJogoMaxMs = 600000; // sai se não vir o jogo por 10 min desde que abriu (--sair-sem-jogo-s para testes)
        static long sairDepoisMs = 20000;  // sai 20 s depois de o jogo (ou o Eden, com --com-eden) fechar (--sair-depois-s para testes)
        // 07/12: o atalho do Eden liga o Indicador junto (como o Discord). Com --com-eden ele fica enquanto houver Eden
        // aberto, mesmo no menu sem o jogo (antes saía em 10 min sem ver o jogo), e sai pouco depois de o Eden fechar.
        static bool comEden;
        static string nomeEden = "eden"; // --nome-eden: testes usam um Eden falso de outro nome
        // 10/12: o app próprio (modulos/overlay-app) liga isto: não sai sem o jogo (fica na bandeja esperando), acha o jogo
        // no Eden e nos emuladores irmãos, monta o próprio menu da bandeja e lê o estilo para o Discord.
        internal static bool ModoApp = false;
        internal static string[] Emuladores = { "eden" };
        internal static Func<ConfigIndicador, string, EventHandler, EventHandler, NotifyIcon> CriarIconeApp = null; // (cfg, ini, ajustar, fechar)
        internal static volatile int estiloAtual = -1; // estilo de caça lido do jogo (-1 = ainda não identificado)
        internal static string TituloAjuste(int tamanho, bool minimo)
        {
            return Idioma.T("AJUSTE  ·  tamanho ", "ADJUST  ·  size ") + tamanho + "%" + (minimo ? Idioma.T(" (mínimo)", " (minimum)") : "");
        }
        static readonly object travaLog = new object(); // a linha de leitura e a da janela anotam
        internal static void Anota(string t)
        {
            string l = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + t;
            if (arquivoLog == null) { Console.Error.WriteLine(l); return; }
            lock (travaLog)
            try
            {
                var fi = new FileInfo(arquivoLog);
                if (fi.Exists && fi.Length > 512 * 1024) { string v = arquivoLog + ".1"; if (File.Exists(v)) File.Delete(v); File.Move(arquivoLog, v); }
                File.AppendAllText(arquivoLog, l + Environment.NewLine, Encoding.UTF8);
            }
            catch (IOException e) { Console.Error.WriteLine("registro: " + e.Message + " | " + l); }
            catch (UnauthorizedAccessException e) { Console.Error.WriteLine("registro: " + e.Message + " | " + l); }
        }

        static string Opcao(string[] a, string n) { for (int i = 0; i < a.Length - 1; i++) if (a[i] == n) return a[i + 1]; return null; }
        static bool Tem(string[] a, string n) { return Array.IndexOf(a, n) >= 0; }

        [STAThread]
        internal static int Main(string[] args)
        {
            string pasta = AppDomain.CurrentDomain.BaseDirectory;
            Idioma.Definir(Opcao(args, "--idioma") ?? "pt");
            Desenho.PastaIcones = Path.Combine(pasta, "icones");
            if (Tem(args, "--testar-cor")) // testes: como a cor do ini é entendida
            {
                Color c;
                Console.WriteLine(ConfigIndicador.LerCor(Opcao(args, "--testar-cor"), out c) ? c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2") : "invalida");
                return 0;
            }
            if (Tem(args, "--testar-posicao")) // testes: --testar-posicao <x> <y> <larg> <alt> <bloco larg> <bloco alt>
            {
                int i = Array.IndexOf(args, "--testar-posicao");
                var v = new int[6];
                for (int k = 0; k < 6; k++) v[k] = int.Parse(args[i + 1 + k], CultureInfo.InvariantCulture);
                var c0 = ConfigIndicador.Ler(Opcao(args, "--config"), delegate(string t) { Console.Error.WriteLine(t); });
                var p = Desenho.Posicao(new Rectangle(v[0], v[1], v[2], v[3]), new Size(v[4], v[5]), c0);
                Console.WriteLine(p.X + "," + p.Y);
                return 0;
            }
            if (Tem(args, "--testar-ajuste")) // testes: <área x y larg alt> <bloco larg alt> <escala> <comandos separados por vírgula>
            {
                int i = Array.IndexOf(args, "--testar-ajuste");
                var v = new int[6];
                for (int k = 0; k < 6; k++) v[k] = int.Parse(args[i + 1 + k], CultureInfo.InvariantCulture);
                float esc = float.Parse(args[i + 7], CultureInfo.InvariantCulture);
                var c0 = ConfigIndicador.Ler(Opcao(args, "--config"), delegate(string t) { Console.Error.WriteLine(t); });
                var area = new Rectangle(v[0], v[1], v[2], v[3]); var bloco = new Size(v[4], v[5]);
                foreach (string cmd in args[i + 8].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) Ajuste.Aplicar(c0, cmd, area, bloco, esc);
                var p = Desenho.Posicao(area, bloco, c0);
                Console.WriteLine("ajuste_x=" + c0.AjusteX + " ajuste_y=" + c0.AjusteY + " tamanho=" + c0.Tamanho + " pos=" + p.X + "," + p.Y);
                return 0;
            }
            if (Tem(args, "--testar-quebras")) // testes: "ms:bits_hex:vacilos[:vida],..." e "@ms" (esquecer) → quantas quebras no fim
            {
                int q = 0;
                foreach (string par in Opcao(args, "--testar-quebras").Split(','))
                {
                    if (par.StartsWith("@")) { ContadorQuebras.Esquecer(long.Parse(par.Substring(1), CultureInfo.InvariantCulture)); continue; }
                    string[] tv = par.Split(':'); // ms:bits:vacilos[:vida]
                    q = ContadorQuebras.Atualizar("teste", Convert.ToInt32(tv[1], 16), int.Parse(tv[2], CultureInfo.InvariantCulture),
                                                  tv.Length < 4 || tv[3] != "0", long.Parse(tv[0], CultureInfo.InvariantCulture));
                }
                Console.WriteLine(q);
                return 0;
            }
            if (Tem(args, "--gravar-ini")) // testes: --gravar-ini <arquivo> chave=valor ...
            {
                int i = Array.IndexOf(args, "--gravar-ini");
                var valores = new List<KeyValuePair<string, string>>();
                for (int k = i + 2; k < args.Length; k++) { int ig = args[k].IndexOf('='); valores.Add(new KeyValuePair<string, string>(args[k].Substring(0, ig), args[k].Substring(ig + 1))); }
                ConfigIndicador.Gravar(args[i + 1], valores);
                return 0;
            }
            bool teste = Tem(args, "--uma-vez") || Tem(args, "--desenhar-png");
            arquivoLog = teste ? null : (Opcao(args, "--log") ?? Path.Combine(pasta, "indicador.log"));
            string caminhoIni = Opcao(args, "--config") ?? Path.Combine(pasta, "indicador.ini");
            var cfg = ConfigIndicador.Ler(caminhoIni, Anota);
            if (teste) return UmaVez(args, cfg);
            if (!cfg.Ligado) { Anota("desligado em indicador.ini (ligado = nao)"); return 0; }
            // 08/12 (pedido dele): preferiu um atalho próprio na Área de Trabalho a abrir junto com o Eden. O atalho do Eden
            // continua mandando --com-eden; com abrir_com_eden = nao ele é recusado. O atalho próprio manda --pelo-atalho.
            if (Tem(args, "--com-eden") && !Tem(args, "--pelo-atalho") && !cfg.AbrirComEden)
            { Anota("abrir_com_eden = nao: não abro junto com o Eden (use o atalho do Indicador)"); return 0; }
            bool novo;
            // --trava: testes usam outra trava (não esbarram no Indicador de verdade aberto)
            using (var trava = new Mutex(true, @"Local\MHGU-Indicador-Novo" + (Opcao(args, "--trava") ?? ""), out novo))
            {
                if (!novo) { Anota("já está aberto; saindo"); return 0; }
                SetProcessDPIAware();
                using (var gt = Graphics.FromHwnd(IntPtr.Zero)) escalaTela = gt.DpiX / 96f; // ampliação do Windows
                Anota("ampliação da tela: " + Math.Round(escalaTela * 100) + "%");
                Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
                Anota("começando");
                string sj = Opcao(args, "--sair-sem-jogo-s");
                if (sj != null) semJogoMaxMs = long.Parse(sj, CultureInfo.InvariantCulture) * 1000;
                string sd = Opcao(args, "--sair-depois-s");
                if (sd != null) sairDepoisMs = long.Parse(sd, CultureInfo.InvariantCulture) * 1000;
                comEden = Tem(args, "--com-eden");
                nomeEden = Opcao(args, "--nome-eden") ?? nomeEden;
                if (comEden) Anota("ligado junto com o Eden: fica enquanto ele estiver aberto");
                return Rodar(cfg, caminhoIni, !Tem(args, "--sem-icone"));
            }
        }

        // Testes: lê um arquivo de memória uma vez, escreve o JSON do que leu e, se pedido, desenha num PNG.
        static int UmaVez(string[] args, ConfigIndicador cfg)
        {
            string arq = Opcao(args, "--memoria-arquivo");
            long baseArq = Convert.ToInt64(Opcao(args, "--memoria-base") ?? "10000000", 16);
            if (arq == null || !File.Exists(arq)) { Console.Error.WriteLine("sem --memoria-arquivo"); return 2; }
            var mem = new MemoriaArquivo(File.ReadAllBytes(arq), baseArq);
            var achados = Leitor.Procurar(mem, baseArq, new FileInfo(arq).Length);
            var monstros = LeitorPartes.LerTudo(mem, achados == null ? new List<Monstro>() : Leitor.MonstrosGrandes(mem, achados));
            var est = new LeitorEstilo(delegate(string t) { Console.Error.WriteLine(t); }, true, 60000, 0);
            int estilo = est.Ler(mem);
            Desenho.NomeCacador = est.Nome;
            var rel = new Relogios { Hora = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                                     CacadaSegundos = LeitorMissao.Segundos(mem, est.CodigoDoJogo, est.BaseJogo) };
            var sb = new StringBuilder("{\"cacador\":" + (est.Nome == null ? "null" : Texto.Json(est.Nome)) + ",\"cacadaSegundos\":" + rel.CacadaSegundos.ToString(CultureInfo.InvariantCulture) + ",\"cacada\":" + Texto.Json(rel.Cacada()) + ",\"monstros\":[");
            for (int i = 0; i < monstros.Count; i++)
            {
                var mt = monstros[i];
                if (i > 0) sb.Append(',');
                sb.AppendFormat(CultureInfo.InvariantCulture, "{{\"id\":{0},\"nome\":{1},\"hp\":{2},\"hpInicial\":{3},\"pct\":{4},\"quebras\":{5},\"dano\":{6},\"partes\":[",
                    mt.M.Id, Texto.Json(mt.M.Nome), mt.M.Hp, mt.M.HpInicial, mt.M.Porcentagem, mt.Quebras, mt.Dano);
                for (int k = 0; k < mt.Partes.Count; k++)
                {
                    var p = mt.Partes[k];
                    if (k > 0) sb.Append(',');
                    sb.AppendFormat(CultureInfo.InvariantCulture, "{{\"nome\":{0},\"vacilo\":{1},\"cheio\":{2},\"vacilos\":{3}}}", Texto.Json(p.Nome), p.Vacilo, p.VaciloCheio, p.Vacilos);
                }
                sb.Append("]}");
            }
            sb.Append("]");
            // 10/12: o que iria para o Discord com esta mesma leitura (o app manda o Discord daqui, sem outro programa)
            var lidosM = new List<Monstro>(); foreach (var mt in monstros) lidosM.Add(mt.M);
            sb.Append(",\"discord\":").Append(Montagem.Montar(new Alvo().Escolher(lidosM), new Config(), 0, estilo).Json()).Append('}');
            string png = Opcao(args, "--desenhar-png");
            if (png != null)
            {
                string q = Opcao(args, "--quebras"); // testes: desenhar com N quebras
                if (q != null) foreach (var mt in monstros) mt.Quebras = int.Parse(q, CultureInfo.InvariantCulture);
                float esc = float.Parse(Opcao(args, "--escala-tela") ?? "1", CultureInfo.InvariantCulture);
                bool ajuste = Tem(args, "--ajuste"); // como fica no modo de ajuste (sem monstro: o exemplo)
                using (var bmp = Desenho.Desenhar(ajuste && monstros.Count == 0 ? Ajuste.Exemplo() : monstros, cfg, esc, rel))
                {
                    if (!ajuste) bmp.Save(png, ImageFormat.Png);
                    else { Point d; using (var com = Desenho.ComMoldura(bmp, TituloAjuste(cfg.Tamanho, false), esc, false, Tem(args, "--legenda-direita"), out d)) com.Save(png, ImageFormat.Png); }
                }
            }
            using (var w = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))) w.Write(sb.ToString());
            return 0;
        }

        // ------------------------------------------------ ao vivo
        internal static volatile List<MonstroNaTela> ultimo = new List<MonstroNaTela>();
        internal static volatile int pidAtual;
        static volatile int cacadaAtual = -1; // segundos de caçada lidos do jogo (-1 = sem missão ou sem leitura)

        // Teclas do modo de ajuste: só ficam registradas enquanto ele está ligado (fora dele, o jogo recebe todas).
        struct TeclaAjuste { public int Id; public uint Mods, Vk; public string Cmd; public TeclaAjuste(int id, uint mods, uint vk, string cmd) { Id = id; Mods = mods; Vk = vk; Cmd = cmd; } }
        static readonly TeclaAjuste[] TeclasAjuste = {
            new TeclaAjuste(10, 0, 0x25, "esq"), new TeclaAjuste(11, 0, 0x27, "dir"), new TeclaAjuste(12, 0, 0x26, "cima"), new TeclaAjuste(13, 0, 0x28, "baixo"),
            new TeclaAjuste(14, Janela.Shift, 0x25, "esq+"), new TeclaAjuste(15, Janela.Shift, 0x27, "dir+"), new TeclaAjuste(16, Janela.Shift, 0x26, "cima+"), new TeclaAjuste(17, Janela.Shift, 0x28, "baixo+"),
            new TeclaAjuste(18, 0, 0x6B, "mais"), new TeclaAjuste(19, 0, 0xBB, "mais"), new TeclaAjuste(20, Janela.Shift, 0xBB, "mais"), // + do teclado numérico, tecla "=" e Shift+"=" (o + do teclado ABNT)
            new TeclaAjuste(21, 0, 0x6D, "menos"), new TeclaAjuste(22, 0, 0xBD, "menos"),
            new TeclaAjuste(23, Janela.SemRepetir, 0x0D, "salvar"), new TeclaAjuste(24, Janela.SemRepetir, 0x1B, "desfazer"),
        };
        const int IdLigarAjuste = 1;
        const uint VkI = 0x49;
        const long AjusteForaDoJogoMs = 180000;
        const long AjusteSemTeclaMs = 60000; // esqueceu ligado: sai sozinho (e salva) depois de 1 min sem tecla

        static int Rodar(ConfigIndicador cfg, string caminhoIni, bool comIcone)
        {
            var leitura = new Thread(() => LoopLeitura()) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            leitura.Start();
            var janela = new Janela();
            janela.Handle.ToInt64(); // cria a janela já: as teclas de atalho chegam nela
            var relogio = Stopwatch.StartNew();
            long viuEden = -1, semEdenDesde = -1;
            string desenhoAntes = null;
            var t = new System.Windows.Forms.Timer { Interval = 200 };

            // ---- modo de ajuste (Ctrl+Alt+I no jogo, ou o menu do ícone perto do relógio)
            bool ajustando = false;
            int antesX = 0, antesY = 0, antesT = 0;
            long ultimaTecla = 0, foraDoJogoDesde = -1;
            bool teclasRegistradas = false;
            Rectangle ultimaArea = Rectangle.Empty; Size ultimoBloco = Size.Empty;
            Action atualizar = null;
            // As teclas do ajuste só ficam presas com o jogo na frente (refutador 07/12: com o jogo atrás, um Enter no
            // navegador salvava o ajuste). Fora do jogo por 2 s, soltam; o jogo volta para a frente, prendem de novo.
            Action prenderTeclas = delegate
            {
                if (teclasRegistradas) return;
                var falhas = new List<string>();
                foreach (var k in TeclasAjuste) if (!janela.Registrar(k.Id, k.Mods, k.Vk)) falhas.Add(k.Cmd);
                teclasRegistradas = true;
                ultimaTecla = relogio.ElapsedMilliseconds;
                if (falhas.Count > 0) Anota("ajuste: teclas ocupadas por outro programa: " + string.Join(", ", falhas.ToArray()));
            };
            Action soltarTeclas = delegate
            {
                if (!teclasRegistradas) return;
                foreach (var k in TeclasAjuste) janela.Soltar(k.Id);
                teclasRegistradas = false;
            };
            Action entrar = delegate
            {
                if (ajustando) return;
                if (AcharJanelaDoJogo() == IntPtr.Zero) { Anota("ajuste: o jogo não está aberto"); return; }
                ajustando = true; antesX = cfg.AjusteX; antesY = cfg.AjusteY; antesT = cfg.Tamanho;
                cfg.Tamanho = Math.Max(Ajuste.TamanhoMinimo(escalaTela), cfg.Tamanho); // o que aparece é o mínimo
                foraDoJogoDesde = -1;
                prenderTeclas();
                Anota("ajuste: ligado");
                desenhoAntes = null; atualizar();
            };
            Action<bool> sair = delegate(bool salvar)
            {
                if (!ajustando) return;
                ajustando = false;
                soltarTeclas();
                if (!salvar) { cfg.AjusteX = antesX; cfg.AjusteY = antesY; cfg.Tamanho = antesT; Anota("ajuste: desfeito"); }
                else
                {
                    if (!ultimaArea.IsEmpty) Ajuste.Normalizar(cfg, ultimaArea, ultimoBloco);
                    try
                    {
                        ConfigIndicador.Gravar(caminhoIni, new List<KeyValuePair<string, string>> {
                            new KeyValuePair<string, string>("ajuste_x", cfg.AjusteX.ToString(CultureInfo.InvariantCulture)),
                            new KeyValuePair<string, string>("ajuste_y", cfg.AjusteY.ToString(CultureInfo.InvariantCulture)),
                            new KeyValuePair<string, string>("tamanho", cfg.Tamanho.ToString(CultureInfo.InvariantCulture)) });
                        Anota("ajuste: salvo (ajuste_x " + cfg.AjusteX + ", ajuste_y " + cfg.AjusteY + ", tamanho " + cfg.Tamanho + ")");
                    }
                    // sem salvar no arquivo, o ajuste vale até fechar o Indicador; o registro diz por quê
                    catch (IOException e) { Anota("ajuste: NÃO salvei no indicador.ini (" + e.Message + ")"); }
                    catch (UnauthorizedAccessException e) { Anota("ajuste: NÃO salvei no indicador.ini (" + e.Message + ")"); }
                }
                desenhoAntes = null; atualizar();
            };
            janela.Atalho += delegate(int id)
            {
                if (id == IdLigarAjuste) { if (ajustando) sair(true); else entrar(); return; }
                if (!ajustando) return;
                ultimaTecla = relogio.ElapsedMilliseconds;
                foreach (var k in TeclasAjuste)
                {
                    if (k.Id != id) continue;
                    if (k.Cmd == "salvar") sair(true);
                    else if (k.Cmd == "desfazer") sair(false);
                    else if (!ultimaArea.IsEmpty) { Ajuste.Aplicar(cfg, k.Cmd, ultimaArea, ultimoBloco, escalaTela); atualizar(); }
                    return;
                }
            };
            if (janela.Registrar(IdLigarAjuste, Janela.Ctrl | Janela.Alt | Janela.SemRepetir, VkI)) Anota("ajuste no jogo: Ctrl+Alt+I");
            else Anota("Ctrl+Alt+I está ocupado por outro programa; o ajuste fica só no menu do ícone perto do relógio");

            atualizar = delegate
            {
                IntPtr hEden = AcharJanelaDoJogo();
                long agora = relogio.ElapsedMilliseconds;
                if (hEden == IntPtr.Zero)
                {
                    if (ajustando) sair(true);
                    janela.Hide();
                    if (ModoApp) return; // o app fica na bandeja esperando o jogo (só sai pelo menu)
                    // Com --com-eden, o Eden aberto (mesmo no menu, sem o jogo) segura o Indicador ligado.
                    if (comEden && EdenAberto()) { viuEden = agora; semEdenDesde = -1; return; }
                    if (semEdenDesde < 0) semEdenDesde = agora;
                    // Saída: 20 s depois de o jogo (ou o Eden) fechar; ou 10 min sem ver o jogo desde que abriu.
                    if ((viuEden >= 0 && agora - semEdenDesde > sairDepoisMs) || (viuEden < 0 && agora > semJogoMaxMs))
                    { Anota("jogo fechado; saindo"); t.Stop(); Application.Exit(); }
                    return;
                }
                viuEden = agora; semEdenDesde = -1;
                var monstros = ultimo;
                // No ajuste aparece mesmo com o jogo atrás (veio do menu do ícone) e, sem monstro, com o exemplo.
                bool emFrente = GetForegroundWindow() == hEden && !IsIconic(hEden);
                if (ajustando)
                {
                    if (emFrente) { foraDoJogoDesde = -1; prenderTeclas(); }
                    else if (foraDoJogoDesde < 0) foraDoJogoDesde = agora;
                    else if (agora - foraDoJogoDesde > 2000) soltarTeclas();
                    // ligou pelo ícone e foi para outro programa: a moldura não fica por cima de tudo para sempre
                    if (foraDoJogoDesde >= 0 && agora - foraDoJogoDesde > AjusteForaDoJogoMs) { Anota("ajuste: 3 min com o jogo atrás; salvando e saindo do ajuste"); sair(true); return; }
                    // 1 min sem tecla com elas presas (com o jogo atrás o tempo não corre: ele pode estar no menu do ícone)
                    if (teclasRegistradas && agora - ultimaTecla > AjusteSemTeclaMs) { Anota("ajuste: 1 min sem tecla; salvando e saindo do ajuste"); sair(true); return; }
                }
                if (ajustando) { if (IsIconic(hEden)) { janela.Hide(); desenhoAntes = null; return; } if (monstros.Count == 0) monstros = Ajuste.Exemplo(); }
                else if (!emFrente || monstros.Count == 0) { janela.Hide(); desenhoAntes = null; return; }
                RECT r; GetClientRect(hEden, out r);
                var p0 = new Point(0, 0); ClientToScreen(hEden, ref p0);
                var area = new Rectangle(p0.X, p0.Y, r.Right - r.Left, r.Bottom - r.Top);
                var rel = new Relogios { Hora = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), CacadaSegundos = cacadaAtual };
                // com os relógios ligados, redesenha uma vez por segundo (a hora muda); sem eles, só quando algo muda
                string chave = Resumo(monstros) + "|" + area + "|" + cfg.MostrarPartes + cfg.MostrarRelogios + (cfg.MostrarRelogios ? "|" + rel.Hora + "|" + rel.CacadaSegundos : "")
                               + (ajustando ? "|ajuste|" + cfg.AjusteX + "," + cfg.AjusteY + "," + cfg.Tamanho : "");
                if (chave == desenhoAntes && janela.Visible) return;
                desenhoAntes = chave;
                using (var bmp = Desenho.Desenhar(monstros, cfg, escalaTela, rel))
                {
                    var pos = Desenho.Posicao(area, bmp.Size, cfg);
                    ultimaArea = area; ultimoBloco = bmp.Size;
                    if (!ajustando) { janela.Mostrar(bmp, pos); return; }
                    string titulo = TituloAjuste(cfg.Tamanho, cfg.Tamanho <= Ajuste.TamanhoMinimo(escalaTela));
                    Point d;
                    var com = Desenho.ComMoldura(bmp, titulo, escalaTela, false, false, out d);
                    bool acima = pos.Y + com.Height > area.Bottom, direita = pos.X + com.Width > area.Right; // sem lugar embaixo: em cima; sem lugar à direita: alinhadas pela direita
                    if (acima || direita) { com.Dispose(); com = Desenho.ComMoldura(bmp, titulo, escalaTela, acima, direita, out d); }
                    using (com) janela.Mostrar(com, new Point(pos.X - d.X, pos.Y - d.Y));
                }
            };
            t.Tick += delegate { atualizar(); };
            t.Start();
            // Ícone perto do relógio (pedido dele em 06/12: o atalho "não abria nada" porque o Indicador fica invisível
            // sem monstro grande). Mostra que está ligado, dá para fechar e (07/12) para ligar o ajuste por ele.
            // erro inesperado no timer: anota, solta as teclas e fecha (sem isso o Windows abria a caixa de erro por cima do jogo)
            Application.ThreadException += delegate(object o, ThreadExceptionEventArgs ev)
            {
                Anota("erro: " + ev.Exception);
                soltarTeclas(); t.Stop(); Application.Exit();
            };
            if (!comIcone) { Application.Run(); return 0; } // --sem-icone: testes (sem aviso na tela dele)
            EventHandler fecharPeloIcone = delegate { if (ajustando) sair(true); Anota("fechado pelo ícone perto do relógio"); t.Stop(); Application.Exit(); };
            EventHandler ajustarPeloIcone = delegate { if (ajustando) sair(true); else entrar(); };
            if (CriarIconeApp != null)
                using (var iconeApp = CriarIconeApp(cfg, caminhoIni, ajustarPeloIcone, fecharPeloIcone))
                {
                    Application.Run();
                    iconeApp.Visible = false;
                    return 0;
                }
            using (var icone = CriarIcone(delegate { if (ajustando) sair(true); Anota("fechado pelo ícone perto do relógio"); t.Stop(); Application.Exit(); },
                                          delegate { if (ajustando) sair(true); else entrar(); }))
            {
                Application.Run();
                icone.Visible = false; // senão o ícone fica "fantasma" até passar o mouse
            }
            return 0;
        }

        // 09/12 (pedido dele): nome "MHGU Overlay" (nada de "Indicador novo" na tela) e, no menu da bandeja, só Fechar.
        // O ajuste continua no jogo (Ctrl+Alt+I).
        static NotifyIcon CriarIcone(EventHandler fechar, EventHandler ajustar)
        {
            var icone = new NotifyIcon { Text = "MHGU Overlay", Icon = IconeDoApp() };
            var menu = new ContextMenuStrip();
            menu.Items.Add("Fechar", null, fechar);
            icone.ContextMenuStrip = menu;
            icone.Visible = true;
            icone.ShowBalloonTip(4000, "MHGU Overlay", "Aparece quando houver monstro grande na tela. Ctrl+Alt+I no jogo: ajustar lugar e tamanho.", ToolTipIcon.None);
            Anota("ícone perto do relógio: ligado");
            return icone;
        }

        // 09/12: o ícone do app (gato de capacete com a barra azul, indicador.ico ao lado do exe); sem ele, o Palico de
        // capacete; sem nenhum, o ícone padrão do Windows.
        static Icon IconeDoApp()
        {
            string ico = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "indicador.ico");
            if (File.Exists(ico)) return new Icon(ico, SystemInformation.SmallIconSize);
            string arq = Path.Combine(Desenho.PastaIcones ?? "", "palico.png");
            if (!File.Exists(arq)) return SystemIcons.Application;
            using (var fs = File.OpenRead(arq))
            using (var img = Image.FromStream(fs))
            using (var bmp = new Bitmap(img, new Size(32, 32)))
                return Icon.FromHandle(bmp.GetHicon());
        }

        static string Resumo(List<MonstroNaTela> l)
        {
            var sb = new StringBuilder();
            foreach (var mt in l)
            {
                sb.Append(mt.M.Id).Append(':').Append(mt.M.Hp).Append(':').Append(mt.Quebras).Append(';');
                foreach (var p in mt.Partes) sb.Append(p.Vacilo).Append(',').Append(p.Vacilos).Append(';');
            }
            return sb.ToString();
        }

        static bool EdenAberto()
        {
            var ps = Process.GetProcessesByName(nomeEden);
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0;
        }

        static IntPtr AcharJanelaDoJogo()
        {
            foreach (string nome in ModoApp ? Emuladores : new[] { nomeEden })
            foreach (var p in Process.GetProcessesByName(nome))
            {
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero && TituloDoJogo.IsMatch(p.MainWindowTitle)) { pidAtual = p.Id; return p.MainWindowHandle; }
                }
                catch (InvalidOperationException) { continue; } // saiu entre a lista e a leitura
                finally { p.Dispose(); }
            }
            pidAtual = 0;
            return IntPtr.Zero;
        }

        // Linha de leitura: varre a região dos monstros a cada 3 s e relê vida e partes dos achados a cada 250 ms.
        static void LoopLeitura()
        {
            MemoriaProcesso mem = null; int pidMem = 0; long regiao = 0;
            var relogio = Stopwatch.StartNew(); long ultimaVarredura = -999999, ultimaBase = -999999;
            var enderecos = new List<long>();
            string monstrosAntes = "";
            // Acha o código e a base do jogo (busca à parte, ~25 s, poucas vezes por abertura). Um por processo do jogo:
            // se a janela some e volta com o mesmo eden.exe, fica o mesmo (refutador 07/12: recriar disparava outra busca
            // de GBs a cada oscilação). As frases sobre o estilo de caça são do Discord e não vão para este log.
            LeitorEstilo jogo = null; int pidJogo = 0;
            Action<string> anotaJogo = delegate(string t) { if (!t.StartsWith("estilo", StringComparison.Ordinal)) Anota(t); };
            while (true)
            {
                try
                {
                    int pid = pidAtual;
                    if (pid == 0) { if (mem != null) { mem.Dispose(); mem = null; } ultimo = new List<MonstroNaTela>(); cacadaAtual = -1; estiloAtual = -1; Thread.Sleep(500); continue; }
                    if (mem == null || pidMem != pid)
                    {
                        // zera antes de abrir: se abrir falhar, o catch não fecha o mesmo identificador duas vezes
                        if (mem != null) { mem.Dispose(); mem = null; }
                        mem = new MemoriaProcesso(pid); pidMem = pid; regiao = 0; enderecos.Clear();
                        if (pid != pidJogo) { jogo = new LeitorEstilo(anotaJogo, false, 60000, 0); pidJogo = pid; ultimaBase = -999999; cacadaAtual = -1; estiloAtual = -1; }
                        Anota("jogo aberto (emulador " + pid + ")");
                    }
                    // Mesmo ritmo do programa do Discord (ciclo de 15 s): o LeitorEstilo conta ciclos para decidir
                    // quando procurar de novo, e a busca grande só acontece poucas vezes por abertura do jogo.
                    if (relogio.ElapsedMilliseconds - ultimaBase > 15000) { ultimaBase = relogio.ElapsedMilliseconds; estiloAtual = jogo.Ler(mem); if (jogo.Nome != null) Desenho.NomeCacador = jogo.Nome; }
                    int seg = LeitorMissao.Segundos(mem, jogo.CodigoDoJogo, jogo.BaseJogo);
                    if ((seg >= 0) != (cacadaAtual >= 0)) Anota(seg >= 0 ? "tempo da caçada: lido do jogo (" + seg + " s)" : "tempo da caçada: sem missão");
                    cacadaAtual = seg;
                    if (relogio.ElapsedMilliseconds - ultimaVarredura > 3000)
                    {
                        ultimaVarredura = relogio.ElapsedMilliseconds;
                        if (regiao == 0 || !mem.RegiaoContinua(regiao, Leitor.TamanhosDaRegiao))
                        {
                            regiao = 0;
                            foreach (long tam in Leitor.TamanhosDaRegiao) { regiao = mem.AcharRegiao(tam); if (regiao != 0) break; }
                            if (regiao != 0) Anota("região dos monstros em 0x" + regiao.ToString("X"));
                        }
                        var ach = regiao == 0 ? null : Leitor.Procurar(mem, regiao, Leitor.TamanhoVarredura);
                        enderecos = ach ?? new List<long>();
                    }
                    var lidos = LeitorPartes.LerTudo(mem, Leitor.MonstrosGrandes(mem, enderecos));
                    ultimo = lidos;
                    // anota quando muda quem está na tela (não a cada golpe)
                    var nomes = new List<string>();
                    foreach (var mt in lidos) nomes.Add(mt.M.Nome + " (" + mt.Partes.Count + " partes)");
                    string agora = nomes.Count == 0 ? "nenhum" : string.Join(", ", nomes.ToArray());
                    if (agora != monstrosAntes) { Anota("monstros grandes: " + agora); monstrosAntes = agora; }
                }
                catch (InvalidOperationException e) { Anota("leitura: " + e.Message); if (mem != null) { mem.Dispose(); mem = null; } Thread.Sleep(1000); }
                Thread.Sleep(250);
            }
        }
    }
}
