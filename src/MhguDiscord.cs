// MHGU no Discord — mostra no perfil do Discord o que o autor está fazendo no MHGU (Eden).
//
// Lê a memória do Eden do mesmo jeito que o Indicador de Vida (MHGU-MHXX-HP-Overlay v1.1.8, de
// Alexander-Lancellott, GPL-3.0): padrão de bytes, deslocamentos, regras de "monstro grande" e a
// tabela de IDs (Monstros.cs) vêm do código dele. O Indicador continua intocado; este programa é
// separado, olha o jogo só a cada 15 s e, se falhar, não atinge o Indicador nem o jogo.
//
// Fala com o Discord pelo canal local do próprio Discord (pipe discord-ipc-N), sem biblioteca,
// sem token e sem servidor. Compila com o csc.exe do .NET Framework 4 que vem no Windows 10 e 11
// (C# 5): ver compilar.ps1.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace MhguDiscord
{
    // ---------------------------------------------------------------- memória

    interface IMemoria
    {
        bool Ler(long endereco, byte[] destino, int tamanho);
    }

    // Faixas de memória legíveis (para procurar o código do jogo). Separado de IMemoria para não obrigar o Gravador.
    interface IFaixas
    {
        List<KeyValuePair<long, long>> FaixasLegiveis(); // (início, tamanho)
    }

    sealed class MemoriaProcesso : IMemoria, IFaixas, IDisposable
    {
        const uint PROCESS_QUERY_INFORMATION = 0x0400;
        const uint PROCESS_VM_READ = 0x0010;
        const uint MEM_COMMIT = 0x1000;
        const uint PAGE_NOACCESS = 0x01;
        const uint PAGE_GUARD = 0x100;

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORY_BASIC_INFORMATION64
        {
            public ulong BaseAddress;
            public ulong AllocationBase;
            public uint AllocationProtect;
            public uint __alinhamento1;
            public ulong RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
            public uint __alinhamento2;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint acesso, bool herdar, int pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadProcessMemory(IntPtr h, IntPtr endereco, byte[] destino, IntPtr tamanho, out IntPtr lidos);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr endereco, out MEMORY_BASIC_INFORMATION64 info, IntPtr tamanho);

        readonly IntPtr handle;
        public readonly int Pid;

        public MemoriaProcesso(int pid)
        {
            Pid = pid;
            handle = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, pid);
            if (handle == IntPtr.Zero)
                throw new InvalidOperationException("não consegui abrir o processo " + pid + " (erro " + Marshal.GetLastWin32Error() + ")");
        }

        public bool Ler(long endereco, byte[] destino, int tamanho)
        {
            IntPtr lidos;
            bool ok = ReadProcessMemory(handle, new IntPtr(endereco), destino, new IntPtr(tamanho), out lidos);
            return ok && lidos.ToInt64() == tamanho;
        }

        // Mesmo critério do Indicador: a "base" é o início da primeira região com exatamente esse
        // tamanho, já reservada e legível.
        public long AcharRegiao(long tamanhoProcurado)
        {
            long endereco = 0;
            int tam = Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION64));
            MEMORY_BASIC_INFORMATION64 info;
            while (VirtualQueryEx(handle, new IntPtr(endereco), out info, new IntPtr(tam)) != IntPtr.Zero)
            {
                if (info.State == MEM_COMMIT && (info.Protect & PAGE_NOACCESS) == 0 && (info.Protect & PAGE_GUARD) == 0
                    && (long)info.RegionSize == tamanhoProcurado)
                    return (long)info.BaseAddress;
                long proximo = (long)(info.BaseAddress + info.RegionSize);
                if (proximo <= endereco) break;
                endereco = proximo;
            }
            return 0;
        }

        // Tudo o que está reservado e legível, menos os próprios .exe/.dll (MEM_IMAGE): mesmo critério do Gravador.
        public List<KeyValuePair<long, long>> FaixasLegiveis()
        {
            var r = new List<KeyValuePair<long, long>>();
            long endereco = 0;
            int tam = Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION64));
            MEMORY_BASIC_INFORMATION64 info;
            while (VirtualQueryEx(handle, new IntPtr(endereco), out info, new IntPtr(tam)) != IntPtr.Zero)
            {
                if (info.State == MEM_COMMIT && (info.Protect & PAGE_NOACCESS) == 0 && (info.Protect & PAGE_GUARD) == 0 && info.Type != 0x1000000)
                    r.Add(new KeyValuePair<long, long>((long)info.BaseAddress, (long)info.RegionSize));
                long proximo = (long)(info.BaseAddress + info.RegionSize);
                if (proximo <= endereco) break;
                endereco = proximo;
            }
            return r;
        }

        // A região achada antes continua lá, com um dos tamanhos esperados?
        public bool RegiaoContinua(long baseEnd, long[] tamanhos)
        {
            MEMORY_BASIC_INFORMATION64 info;
            if (VirtualQueryEx(handle, new IntPtr(baseEnd), out info, new IntPtr(Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION64)))) == IntPtr.Zero) return false;
            if ((long)info.BaseAddress != baseEnd || info.State != MEM_COMMIT || (info.Protect & PAGE_NOACCESS) != 0) return false;
            return Array.IndexOf(tamanhos, (long)info.RegionSize) >= 0;
        }

        public void Dispose() { CloseHandle(handle); }
    }

    // Para os testes: um arquivo faz o papel da memória do jogo, começando no endereço "baseArquivo".
    sealed class MemoriaArquivo : IMemoria, IFaixas
    {
        readonly byte[] dados;
        readonly long baseArquivo;
        public MemoriaArquivo(byte[] dados, long baseArquivo) { this.dados = dados; this.baseArquivo = baseArquivo; }
        public List<KeyValuePair<long, long>> FaixasLegiveis()
        {
            return new List<KeyValuePair<long, long>> { new KeyValuePair<long, long>(baseArquivo, dados.Length) };
        }
        public bool Ler(long endereco, byte[] destino, int tamanho)
        {
            long ini = endereco - baseArquivo;
            if (ini < 0 || ini + tamanho > dados.Length) return false;
            Buffer.BlockCopy(dados, (int)ini, destino, 0, tamanho);
            return true;
        }
    }

    // ---------------------------------------------------------------- monstros

    sealed class Monstro
    {
        public long Inicio;     // M: onde o padrão foi achado
        public int Id;
        public string Nome;
        public int Hp;
        public int HpInicial;
        public int Ordem;

        // Mesma conta do Indicador: math.ceil((hp / initial_hp) * 100)
        public int Porcentagem { get { return (int)Math.Ceiling(((double)Hp / (double)HpInicial) * 100.0); } }
    }

    static class Leitor
    {
        // Do Indicador (mhgu_xx.py / scanmodule.c, v1.1.8)
        public static readonly long[] TamanhosDaRegiao = { 0x9BBF000, 0x9BAE000, 0xDC11000 };
        public const long TamanhoVarredura = 0xB000000;
        const int TamanhoPadrao = 28; // ?? ?? 01 ?? ?? 18 00 00 ??x12 20 00 00 00 00 00 00 00
        const int Pedaco = 4 * 1024 * 1024;
        public const int DeslHp = 0x17A4, DeslHpInicial = 0x17A8, DeslId = 0x17A4 + 0x5EA0;
        public const int DeslVisivel = 0x4, DeslOrdem = 0x17A4 - 0x450;
        public const int DeslCopiaA = 0x179C, DeslCopiaB = 0x1664; // marcas da cópia da cena de encontro (07/12)

        // Varre [base, base+tamanho) procurando o padrão. Ao contrário do Indicador, pega também o padrão
        // que cai na divisa entre dois pedaços.
        static readonly byte[] Buf = new byte[Pedaco + TamanhoPadrao]; // reaproveitado a cada ciclo (uma thread só)

        // Devolve null se nada pôde ser lido (aí não se afirma nada sobre o jogo).
        public static List<long> Procurar(IMemoria mem, long baseEnd, long tamanho)
        {
            var achados = new List<long>();
            long lidos = ProcurarFaixa(mem, baseEnd, tamanho, Pedaco, achados);
            return lidos == 0 ? null : achados;
        }

        const int MenorPedaco = 4096; // uma página

        // Lê de "pedaco" em "pedaco"; se um pedaço não puder ser lido inteiro (fim da memória legível),
        // tenta de novo em pedaços menores, até uma página, e pula só o que for ilegível de verdade.
        // Devolve quantos bytes foram lidos.
        static long ProcurarFaixa(IMemoria mem, long inicio, long tamanho, int pedaco, List<long> achados)
        {
            long total = 0;
            for (long desl = 0; desl < tamanho; desl += pedaco)
            {
                int inicios = (int)Math.Min(pedaco, tamanho - desl);
                int lido = inicios + TamanhoPadrao - 1;
                if (!mem.Ler(inicio + desl, Buf, lido))
                {
                    lido = inicios;
                    if (!mem.Ler(inicio + desl, Buf, lido))
                    {
                        if (pedaco > MenorPedaco) total += ProcurarFaixa(mem, inicio + desl, inicios, Math.Max(MenorPedaco, pedaco / 4), achados);
                        continue;
                    }
                }
                total += inicios;
                ProcurarNoPedaco(Buf, lido, Math.Min(inicios, lido - TamanhoPadrao + 1), inicio + desl, achados);
            }
            return total;
        }

        static unsafe void ProcurarNoPedaco(byte[] buf, int lido, int limite, long enderecoDoPedaco, List<long> achados)
        {
            if (limite <= 0) return;
            fixed (byte* p0 = buf)
            {
                for (int i = 0; i < limite; i++)
                {
                    byte* p = p0 + i;
                    if (p[20] != 0x20 || p[5] != 0x18 || p[2] != 0x01 || p[6] != 0 || p[7] != 0) continue;
                    if (p[21] != 0 || p[22] != 0 || p[23] != 0 || p[24] != 0 || p[25] != 0 || p[26] != 0 || p[27] != 0) continue;
                    achados.Add(enderecoDoPedaco + i);
                }
            }
        }

        static int LerU16(IMemoria mem, long endereco, byte[] tmp)
        {
            if (!mem.Ler(endereco, tmp, 2)) return -1;
            return tmp[0] | (tmp[1] << 8);
        }

        // Monstros grandes visíveis, com as mesmas regras do Indicador, na ordem dele.
        public static List<Monstro> MonstrosGrandes(IMemoria mem, IEnumerable<long> achados)
        {
            var lista = new List<Monstro>();
            var copias = new HashSet<long>();
            var tmp = new byte[2];
            foreach (long m in achados)
            {
                int id = LerU16(mem, m + DeslId, tmp);
                string nome;
                if (id < 0 || !Monstros.Grandes.TryGetValue(id, out nome)) continue;
                int hp = LerU16(mem, m + DeslHp, tmp);
                int hpIni = LerU16(mem, m + DeslHpInicial, tmp);
                if (hp < 0 || hpIni < 0) continue;
                if (!mem.Ler(m + DeslVisivel, tmp, 1)) continue;
                bool visivel = tmp[0] != 0x7 || hp != 0;
                if (!visivel || hpIni <= 5 || hp >= 45000) continue;
                // Cópia da cena de encontro (07/12, gravações de 06 e 07/12: Kut-Ku, Nibelsnarf, Glavenus, Royal Ludroth):
                // por 4 a 10 s o jogo mantém um segundo monstro igual, com outra vida, que o Indicador mostrava como
                // "barras gêmeas". Nas 16 leituras das cópias, M+0x179C = 0 e M+0x1664 = 0xFF; nas 1645 de monstros de
                // verdade, M+0x179C sempre 0xFF e M+0x1664 de 1 a 6. Só as duas marcas juntas, e só se houver outro monstro
                // igual sem elas (refutador 07/12: um monstro de verdade sozinho nunca some, mesmo que passe por esse estado).
                var marca = new byte[1];
                bool copia = mem.Ler(m + DeslCopiaA, marca, 1) && marca[0] == 0x00 && mem.Ler(m + DeslCopiaB, marca, 1) && marca[0] == 0xFF;
                int ordem = LerU16(mem, m + DeslOrdem, tmp);
                lista.Add(new Monstro { Inicio = m, Id = id, Nome = nome, Hp = hp, HpInicial = hpIni, Ordem = ordem });
                if (copia) copias.Add(m);
            }
            if (copias.Count > 0)
            {
                var idsDeVerdade = new HashSet<int>();
                foreach (var x in lista) if (!copias.Contains(x.Inicio)) idsDeVerdade.Add(x.Id);
                lista.RemoveAll(delegate(Monstro x) { return copias.Contains(x.Inicio) && idsDeVerdade.Contains(x.Id); });
            }
            lista.Sort(delegate(Monstro a, Monstro b)
            {
                int c = a.Ordem.CompareTo(b.Ordem);
                return c != 0 ? c : a.Inicio.CompareTo(b.Inicio);
            });
            return lista;
        }
    }

    // ---------------------------------------------------------------- estilo de caça (Etapa B)
    //
    // Medido na sessão de 06/12/2026 (gravação 20261206-073534, MHGU 1.4.0): o ponteiro main+0x1885B58 leva à ficha
    // do personagem; ali +0x555 é o estilo (0 Guild, 1 Striker, 2 Aerial, 3 Adept, 4 Valor, 5 Alchemy) e +0x590 o
    // nome. O estilo fez 3 → 0 → 1 → 3 exatamente quando o autor testou Guild e Striker e voltou ao Adept.
    // Para chegar lá: achar o código do jogo (main) na memória do Eden pelos 5 trechos do main original e a "base"
    // dos endereços do jogo pela vida do caçador (main+0x2126F48 → +0x58 → +0x13D6/8/A, 3 números de 1 a 150) — o
    // mesmo método do Gravador, que achou a base certa no jogo de verdade em 06/12. Na dúvida, devolve -1 e o
    // programa usa o estilo do discord.ini: nada de estilo inventado.
    sealed class LeitorEstilo
    {
        // Trechos de 32 B do main 1.4.0 original (deslocamento no main → bytes); vale com 3 de 5 (mods mexem em algum).
        static readonly KeyValuePair<long, string>[] Trechos =
        {
            new KeyValuePair<long, string>(0x1000, "03019ee7000050e30900000a0440d0e5010054e10540d005020054010400001a"),
            new KeyValuePair<long, string>(0x400000, "440a9ded451a9ded462a9ded4c5084e5280601e304a0a0e10c9a2dee0daa28ee"),
            new KeyValuePair<long, string>(0x800000, "480ab0ee0c70a0e173bf2feb07c0a0e14c709de5e80ab4ee0c20a0e10610a0e1"),
            new KeyValuePair<long, string>(0xC00000, "7300000a000051e3e900001a048094e5030058e3e600008a0c2094e5243f0ee3"),
            new KeyValuePair<long, string>(0x1000000, "4e0ab0ee0400a0e118c2c2eb680ab0ee0400a0e185c2c2eb010050e30200001a"),
        };
        const long PtrCacador = 0x2126F48, PtrFicha = 0x1885B58;
        const int DeslEstilo = 0x555, DeslNome = 0x590, TamNome = 32;
        const int MaxBuscas = 3;            // por abertura do jogo: na hora, +1×espera, +5×espera; depois desiste
        const int CiclosSemBase = 40;       // ~10 min (ciclo de 15 s) com o código achado mas sem base: procura de novo,
                                            // UMA vez (se achar as mesmas cópias, o código está certo: só falta o caçador)
        const int FalhasParaReler = 8;      // ~2 min lendo errado depois de achar: refaz a base (o jogo pode ter reiniciado)

        readonly Action<string> anota;
        readonly bool sincrono;             // --uma-vez: procura na hora (um ciclo só)
        readonly int esperaMs;              // espera entre buscas (padrão 60 s; os testes encurtam)
        readonly int atrasoBuscaMs;         // só para teste: faz a busca demorar (prova que o Discord não trava)
        List<long> mains;                   // cópias do código do jogo achadas (o Eden pode ter mais de uma)
        long main0, baseJogo;               // a cópia viva e a base dos endereços do jogo (0 = ainda não)
        int buscas, semBase, falhas;
        Stopwatch desdeBusca;
        Thread busca;                       // a busca varre GBs (~25 s no jogo real): roda à parte, sem travar o Discord
        volatile List<long> achadoNaBusca;
        volatile string erroNaBusca;
        List<long> anteriores;              // cópias da busca anterior (para ver se a nova achou as mesmas)
        bool copiasConfirmadas;             // duas buscas acharam as mesmas cópias: não procura mais por falta de base
        int ultimo = -2;

        public LeitorEstilo(Action<string> anota, bool sincrono, int esperaMs, int atrasoBuscaMs)
        {
            this.anota = anota; this.sincrono = sincrono; this.esperaMs = esperaMs; this.atrasoBuscaMs = atrasoBuscaMs;
        }

        // O Indicador novo usa a mesma busca para ler o tempo da missão (07/12). 0 = ainda não achado.
        public long CodigoDoJogo { get { return baseJogo == 0 ? 0 : main0; } }
        public long BaseJogo { get { return baseJogo; } }

        static byte[] Bytes(string hex)
        {
            var b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(2 * i, 2), 16);
            return b;
        }

        static uint U32(IMemoria m, long e) { var b = new byte[4]; return m.Ler(e, b, 4) ? BitConverter.ToUInt32(b, 0) : 0; }
        static int U16(IMemoria m, long e) { var b = new byte[2]; return m.Ler(e, b, 2) ? BitConverter.ToUInt16(b, 0) : -1; }

        // 0..5 = estilo lido; -1 = não deu para ler com certeza.
        public int Ler(IMemoria mem)
        {
            int e = LerSemAnotar(mem);
            if (e != ultimo) { anota(e >= 0 ? "estilo lido do jogo: " + Armas.Estilos[e] : "estilo: sem leitura (fica o do discord.ini)"); ultimo = e; }
            return e;
        }

        int LerSemAnotar(IMemoria mem)
        {
            if (mains == null && !TerCodigo(mem)) return -1;
            if (baseJogo == 0)
            {
                foreach (long c in mains)
                {
                    long b = AcharBaseJogo(mem, c);
                    if (b != 0) { main0 = c; baseJogo = b; semBase = 0; falhas = 0; anota(string.Format("base do jogo 0x{0:X} (código em 0x{1:X})", b, c)); break; }
                }
                if (baseJogo == 0)
                {
                    // caçador ainda não carregado (menu), ou só a cópia parada do código foi achada: depois de muito tempo, procura de novo
                    if (!copiasConfirmadas && buscas < MaxBuscas && ++semBase >= CiclosSemBase)
                    {
                        anota("sem base do jogo há " + semBase + " ciclos; procurando o código de novo");
                        anteriores = mains; mains = null; semBase = 0;
                    }
                    return -1;
                }
            }
            int e = LerFicha(mem);
            if (e >= 0) { falhas = 0; return e; }
            if (++falhas >= FalhasParaReler) { anota("estilo sem leitura há " + falhas + " ciclos; refazendo a base"); baseJogo = 0; falhas = 0; }
            return -1;
        }

        // Garante a lista de cópias do código; false = ainda não há (buscando, esperando a próxima busca, ou desistiu).
        bool TerCodigo(IMemoria mem)
        {
            if (busca != null)
            {
                if (busca.IsAlive) return false;
                busca = null;
                return Concluir();
            }
            if (buscas >= MaxBuscas) return false;
            if (desdeBusca != null && desdeBusca.ElapsedMilliseconds < (long)esperaMs * (buscas == 1 ? 1 : 5)) return false;
            var faixas = mem as IFaixas;
            if (faixas == null) return false;
            buscas++;
            desdeBusca = Stopwatch.StartNew();
            if (sincrono) { achadoNaBusca = AcharMains(mem, faixas); return Concluir(); }
            busca = new Thread(() => Buscar(mem, faixas)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "busca do código do jogo" };
            busca.Start();
            return false;
        }

        // Roda na linha à parte. Um erro aqui não pode derrubar o programa do Discord: vira "nada achado" e vai para o log.
        void Buscar(IMemoria mem, IFaixas faixas)
        {
            try
            {
                if (atrasoBuscaMs > 0) Thread.Sleep(atrasoBuscaMs);
                achadoNaBusca = AcharMains(mem, faixas);
            }
            catch (Exception e)
            {
                erroNaBusca = e.GetType().Name + ": " + e.Message;
                achadoNaBusca = new List<long>();
            }
        }

        bool Concluir()
        {
            mains = achadoNaBusca;
            if (erroNaBusca != null) { anota("ERRO na busca do código do jogo: " + erroNaBusca); erroNaBusca = null; }
            anota("código do jogo: " + mains.Count + " cópia(s) em " + desdeBusca.ElapsedMilliseconds + " ms (busca " + buscas + " de " + MaxBuscas + ")");
            if (anteriores != null && mains.Count > 0 && new HashSet<long>(mains).SetEquals(anteriores))
            {
                copiasConfirmadas = true;
                anota("mesmas cópias de antes: o código está certo; espero o caçador carregar (sem novas buscas)");
            }
            anteriores = null;
            if (mains.Count > 0) return true;
            mains = null;
            if (buscas >= MaxBuscas) anota("código do jogo não encontrado; desisto do estilo até o jogo ser reaberto");
            return false;
        }

        // 10/12: o nome do caçador (o overlay põe na frente do dano). null = ainda não lido com certeza.
        public string Nome { get; private set; }

        int LerFicha(IMemoria mem)
        {
            uint ficha = U32(mem, main0 + PtrFicha);
            if (ficha == 0) return -1;
            var nome = new byte[TamNome];
            if (!mem.Ler(baseJogo + ficha + DeslNome, nome, TamNome) || !NomeValido(nome)) return -1;
            var est = new byte[1];
            if (!mem.Ler(baseJogo + ficha + DeslEstilo, est, 1) || est[0] >= Armas.Estilos.Length) return -1;
            int fim = Array.IndexOf(nome, (byte)0);
            Nome = Encoding.UTF8.GetString(nome, 0, fim < 0 ? nome.Length : fim).Trim();
            return est[0];
        }

        static readonly UTF8Encoding Utf8Estrito = new UTF8Encoding(false, true);

        // Nome do personagem: 1 a 31 bytes de UTF-8 válido, sem caractere de controle, com pelo menos uma letra, e só
        // zeros depois do fim (é assim que o jogo guarda; lixo de memória quase nunca passa).
        static bool NomeValido(byte[] n)
        {
            int fim = Array.IndexOf(n, (byte)0);
            if (fim <= 0) return false;
            for (int i = fim; i < n.Length; i++) if (n[i] != 0) return false;
            string s;
            try { s = Utf8Estrito.GetString(n, 0, fim); }
            catch (DecoderFallbackException) { return false; } // não é texto: não é a ficha
            bool letra = false;
            foreach (char c in s) { if (char.IsControl(c)) return false; if (char.IsLetter(c)) letra = true; }
            return letra;
        }

        static List<long> AcharMains(IMemoria mem, IFaixas faixas)
        {
            var achados = new List<long>();
            var vistos = new HashSet<long>();
            for (int ancora = 0; ancora < 2 && achados.Count == 0; ancora++) // trecho 1, ou 2 se um mod mexeu no 1
            {
                var alvo = Bytes(Trechos[ancora].Value);
                foreach (long a in Procurar(mem, faixas, alvo, 16))
                {
                    long cand = a - Trechos[ancora].Key;
                    if (!vistos.Add(cand)) continue;
                    int iguais = 0;
                    foreach (var t in Trechos)
                    {
                        var b = new byte[32];
                        if (mem.Ler(cand + t.Key, b, 32) && Iguais(b, Bytes(t.Value))) iguais++;
                    }
                    if (iguais >= 3) achados.Add(cand);
                }
            }
            return achados;
        }

        static bool Iguais(byte[] a, byte[] b) { for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }

        static List<long> Procurar(IMemoria mem, IFaixas faixas, byte[] alvo, int maxAchados)
        {
            var achados = new List<long>();
            const int Pedaco = 16 * 1024 * 1024;
            var buf = new byte[Pedaco + alvo.Length];
            uint primeiro = BitConverter.ToUInt32(alvo, 0);
            foreach (var f in faixas.FaixasLegiveis())
            {
                for (long d = 0; d < f.Value; d += Pedaco)
                {
                    int n = (int)Math.Min(Pedaco + alvo.Length - 1, f.Value - d);
                    if (n < alvo.Length || !mem.Ler(f.Key + d, buf, n)) continue;
                    for (int i = 0; i + alvo.Length <= n; i += 4) // o código fica alinhado em 4
                    {
                        if (BitConverter.ToUInt32(buf, i) != primeiro) continue;
                        bool ok = true;
                        for (int k = 4; k < alvo.Length && ok; k++) ok = buf[i + k] == alvo[k];
                        if (ok) { achados.Add(f.Key + d + i); if (achados.Count >= maxAchados) return achados; }
                    }
                }
            }
            return achados;
        }

        // Base B = main0 - G (G = endereço do main no jogo). Medido: G = 0x26E000 no Eden normal e 0x890000 no Eden de
        // teste (06/12) — varia com o Eden; procura de 1 MB a 64 MB. B sempre alinhada em 64 KB (o Eden reserva a memória
        // do jogo de uma vez, e o Windows reserva em blocos de 64 KB; as duas medidas batem). Vale a ÚNICA B que dá 3
        // números de vida do caçador entre 1 e 150 E uma ficha com nome válido. No jogo real apareceu, fixo, um lixo
        // 268/178/269 noutra B.
        const long GMin = 0x100000, GMax = 0x4000000, Alinhamento = 0x10000;
        internal static long AcharBaseJogo(IMemoria mem, long main0) // o Gravador usa esta mesma
        {
            uint pCac = U32(mem, main0 + PtrCacador), ficha = U32(mem, main0 + PtrFicha);
            if (pCac == 0 || ficha == 0) return 0;
            long achada = 0; int quantas = 0;
            var nome = new byte[TamNome];
            for (long b = (main0 - GMin) / Alinhamento * Alinhamento; b >= main0 - GMax; b -= Alinhamento)
            {
                uint pArma = U32(mem, b + pCac + 0x58);
                if (pArma == 0) continue;
                int v1 = U16(mem, b + pArma + 0x13D6), v2 = U16(mem, b + pArma + 0x13D8), v3 = U16(mem, b + pArma + 0x13DA);
                if (!(v1 >= 1 && v1 <= 150 && v2 >= 1 && v2 <= 150 && v3 >= 1 && v3 <= 150)) continue;
                if (!mem.Ler(b + ficha + DeslNome, nome, TamNome) || !NomeValido(nome)) continue;
                achada = b; quantas++;
            }
            return quantas == 1 ? achada : 0;
        }
    }

    // Escolhe qual monstro mostrar quando há mais de um: o que levou dano por último; sem isso, o vivo
    // com menos vida; empate, o primeiro na ordem do jogo.
    sealed class Alvo
    {
        readonly Dictionary<long, int> hpAnterior = new Dictionary<long, int>();
        long atual = -1;

        public Monstro Escolher(List<Monstro> monstros)
        {
            Monstro maisAtingido = null;
            int maiorQueda = 0;
            foreach (var m in monstros)
            {
                int antes;
                if (hpAnterior.TryGetValue(m.Inicio, out antes) && antes - m.Hp > maiorQueda)
                {
                    maiorQueda = antes - m.Hp;
                    maisAtingido = m;
                }
            }
            hpAnterior.Clear();
            foreach (var m in monstros) hpAnterior[m.Inicio] = m.Hp;

            if (maisAtingido != null) { atual = maisAtingido.Inicio; return maisAtingido; }
            foreach (var m in monstros)
                if (m.Inicio == atual) return m; // o alvo de antes continua (mesmo caído, mostra 0%)
            Monstro escolhido = null;
            foreach (var m in monstros)
                if (m.Hp > 0 && (escolhido == null || m.Porcentagem < escolhido.Porcentagem)) escolhido = m;
            if (escolhido == null && monstros.Count > 0) escolhido = monstros[0];
            atual = escolhido == null ? -1 : escolhido.Inicio;
            return escolhido;
        }
    }

    // ---------------------------------------------------------------- atividade

    sealed class Atividade
    {
        public string Detalhes, Estado, ImagemGrande, TextoGrande, ImagemPequena, TextoPequeno;
        public long Inicio;

        public string Json()
        {
            var sb = new StringBuilder("{\"type\":0");
            if (Detalhes != null) sb.Append(",\"details\":").Append(Texto.Json(Detalhes));
            if (Estado != null) sb.Append(",\"state\":").Append(Texto.Json(Estado));
            if (Inicio > 0) sb.Append(",\"timestamps\":{\"start\":").Append(Inicio.ToString(CultureInfo.InvariantCulture)).Append('}');
            sb.Append(",\"assets\":{");
            bool primeiro = true;
            Campo(sb, ref primeiro, "large_image", ImagemGrande);
            Campo(sb, ref primeiro, "large_text", TextoGrande);
            Campo(sb, ref primeiro, "small_image", ImagemPequena);
            Campo(sb, ref primeiro, "small_text", TextoPequeno);
            sb.Append("}}");
            return sb.ToString();
        }

        static void Campo(StringBuilder sb, ref bool primeiro, string nome, string valor)
        {
            if (valor == null) return;
            if (!primeiro) sb.Append(',');
            sb.Append('"').Append(nome).Append("\":").Append(Texto.Json(valor));
            primeiro = false;
        }
    }

    static class Texto
    {
        public static string Json(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }
    }

    static class Armas
    {
        public static readonly Dictionary<string, string> Nomes = new Dictionary<string, string>
        {
            { "great_sword", "Great Sword" }, { "long_sword", "Long Sword" }, { "sword_and_shield", "Sword & Shield" },
            { "dual_blades", "Dual Blades" }, { "hammer", "Hammer" }, { "hunting_horn", "Hunting Horn" },
            { "lance", "Lance" }, { "gunlance", "Gunlance" }, { "switch_axe", "Switch Axe" },
            { "charge_blade", "Charge Blade" }, { "insect_glaive", "Insect Glaive" }, { "light_bowgun", "Light Bowgun" },
            { "heavy_bowgun", "Heavy Bowgun" }, { "bow", "Bow" },
        };
        public static readonly string[] Estilos = { "Guild", "Striker", "Aerial", "Adept", "Valor", "Alchemy" };
    }

    static class Montagem
    {
        public const string NomeDoJogo = "Monster Hunter Generations Ultimate";

        // Sem monstro grande à vista (ou sem conseguir ler o jogo): o Palico de capacete (ícone do jogo, escolha do
        // o autor em 06/12, no lugar do logotipo) e a arma do discord.ini. Não se afirma "na vila" nem "entre
        // caçadas": isso só a Etapa B vai saber.
        // Arma e estilo só aparecem com o jogo IDENTIFICADO (estiloLido 0..5, lido da ficha do personagem). Antes disso
        // (menu, carregando, leitura falhou) mostra só o jogo — pedido do autor em 06/12: nada de "Adept Gunlance"
        // inventado no menu. A arma ainda vem do discord.ini; "estilo = nenhum" no ini esconde o estilo.
        public static Atividade Montar(Monstro alvo, Config cfg, long inicio, int estiloLido)
        {
            var a = new Atividade { Inicio = inicio, ImagemGrande = "palico", TextoGrande = NomeDoJogo };
            string arma = cfg.ArmaNome();
            bool identificado = estiloLido >= 0 && estiloLido < Armas.Estilos.Length;
            string equip = !identificado || arma == null ? null : (cfg.Estilo == null ? arma : Armas.Estilos[estiloLido] + " " + arma);
            if (equip != null) { a.ImagemPequena = "arma_" + cfg.Arma; a.TextoPequeno = equip; }
            a.Estado = equip;
            if (alvo == null) return a;
            a.Detalhes = "Hunting " + alvo.Nome;
            a.Estado = "HP: " + alvo.Porcentagem.ToString(CultureInfo.InvariantCulture) + "%" + (equip == null ? "" : " · " + equip);
            // Fatalis e Alatreon não têm ícone no jogo: "DANGER ?", também do jogo.
            if (Monstros.SemIcone.Contains(alvo.Id)) a.ImagemGrande = "danger";
            else a.ImagemGrande = "mon_" + alvo.Id.ToString(CultureInfo.InvariantCulture);
            a.TextoGrande = alvo.Nome;
            return a;
        }
    }

    // ---------------------------------------------------------------- configuração

    sealed class Config
    {
        public bool Ligado = true;
        public string AppId = "";
        public int IntervaloSeg = 15;
        public string Arma = "gunlance";
        public string Estilo = "Adept";

        public string ArmaNome()
        {
            string n;
            return Arma != null && Armas.Nomes.TryGetValue(Arma, out n) ? n : null;
        }

        public static Config Ler(string caminho, Action<string> anota)
        {
            var c = new Config();
            if (!File.Exists(caminho)) { anota("sem " + caminho + "; usando o padrão"); return c; }
            foreach (string bruta in File.ReadAllLines(caminho, Encoding.UTF8))
            {
                string linha = bruta.Trim();
                if (linha.Length == 0 || linha.StartsWith("#") || linha.StartsWith(";") || linha.StartsWith("[")) continue;
                int igual = linha.IndexOf('=');
                if (igual < 0) continue;
                string chave = linha.Substring(0, igual).Trim().ToLowerInvariant();
                string valor = linha.Substring(igual + 1).Trim();
                switch (chave)
                {
                    case "ligado":
                        c.Ligado = !(valor.Equals("nao", StringComparison.OrdinalIgnoreCase) || valor.Equals("não", StringComparison.OrdinalIgnoreCase)
                                     || valor == "0" || valor.Equals("false", StringComparison.OrdinalIgnoreCase));
                        break;
                    case "application_id": c.AppId = valor; break;
                    case "intervalo_segundos":
                        int s;
                        if (int.TryParse(valor, out s)) c.IntervaloSeg = Math.Max(15, s);
                        else anota("intervalo_segundos inválido: " + valor);
                        break;
                    case "arma":
                        string arma = valor.ToLowerInvariant().Replace(' ', '_');
                        if (Armas.Nomes.ContainsKey(arma)) c.Arma = arma;
                        else
                        {
                            c.Arma = null;
                            if (arma.Length > 0 && arma != "nenhuma") anota("arma desconhecida: " + valor + " (sem ícone de arma)");
                        }
                        break;
                    case "estilo":
                        c.Estilo = null;
                        foreach (string e in Armas.Estilos)
                            if (e.Equals(valor, StringComparison.OrdinalIgnoreCase)) c.Estilo = e;
                        if (c.Estilo == null && valor.Length > 0 && valor != "nenhum") anota("estilo desconhecido: " + valor);
                        break;
                    default: anota("opção desconhecida ignorada: " + chave); break;
                }
            }
            return c;
        }
    }

    // ---------------------------------------------------------------- Discord

    sealed class Discord : IDisposable
    {
        const int HANDSHAKE = 0, FRAME = 1, CLOSE = 2, PING = 3, PONG = 4;
        const int EsperaEscritaMs = 5000;
        static readonly Regex EvtReady = new Regex("\"evt\"\\s*:\\s*\"READY\"");
        static readonly Regex EvtErro = new Regex("\"evt\"\\s*:\\s*\"ERROR\"");
        readonly string prefixo, appId;
        readonly Action<string> anota;
        readonly object travaEscrita = new object();
        readonly int meuPid;
        NamedPipeClientStream pipe;
        Thread leitor;
        readonly ManualResetEvent pronto = new ManualResetEvent(false);
        readonly ManualResetEvent recusado = new ManualResetEvent(false);
        volatile bool conectado;
        volatile string motivoRecusa;
        DateTime proximaTentativa = DateTime.MinValue;
        int nonce;

        public Discord(string prefixo, string appId, Action<string> anota)
        {
            this.prefixo = prefixo; this.appId = appId; this.anota = anota;
            using (var eu = Process.GetCurrentProcess()) meuPid = eu.Id;
        }

        public bool Conectado { get { return conectado; } }

        // Nomes de pipe existentes, sem abrir nenhum (File.Exists num pipe abre e fecha uma conexão).
        // null = não deu para listar (algum programa criou um pipe com nome que o .NET não aceita, por exemplo).
        HashSet<string> PipesExistentes()
        {
            try
            {
                var existentes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string caminho in Directory.GetFiles(@"\\.\pipe\"))
                    existentes.Add(caminho.Substring(caminho.LastIndexOf('\\') + 1));
                return existentes;
            }
            catch (ArgumentException e) { anota("lista de pipes ilegível (" + e.Message + "); tentando direto"); }
            catch (IOException e) { anota("lista de pipes ilegível (" + e.Message + "); tentando direto"); }
            catch (UnauthorizedAccessException e) { anota("lista de pipes ilegível (" + e.Message + "); tentando direto"); }
            return null;
        }

        public bool Conectar()
        {
            Fechar();
            if (DateTime.UtcNow < proximaTentativa) return false;
            var existentes = PipesExistentes();
            for (int n = 0; n < 10; n++)
            {
                string nome = prefixo + n;
                if (existentes != null && !existentes.Contains(nome)) continue;
                NamedPipeClientStream p = null;
                try
                {
                    p = new NamedPipeClientStream(".", nome, PipeDirection.InOut, PipeOptions.Asynchronous);
                    p.Connect(existentes == null ? 100 : 1000);
                    pipe = p;
                    pronto.Reset(); recusado.Reset(); motivoRecusa = null;
                    leitor = new Thread(Ler) { IsBackground = true, Name = "leitor-discord" };
                    leitor.Start(p);
                    Escrever(p, HANDSHAKE, "{\"v\":1,\"client_id\":" + Texto.Json(appId) + "}");
                    int r = WaitHandle.WaitAny(new WaitHandle[] { pronto, recusado }, 5000);
                    if (r == 0 && pipe == p)
                    {
                        conectado = true;
                        anota("conectado ao Discord (" + nome + ")");
                        return true;
                    }
                    if (r == 1)
                    {
                        // Ex.: application_id errado. Tentar de novo a cada ciclo não adianta: espera 2 min.
                        anota("o Discord recusou a conexão: " + motivoRecusa + " (confira o application_id; nova tentativa em 2 min)");
                        proximaTentativa = DateTime.UtcNow.AddMinutes(2);
                        Fechar();
                        p.Dispose();
                        return false;
                    }
                    anota("o Discord não respondeu em " + nome);
                }
                catch (TimeoutException) { if (existentes != null) anota("o Discord não aceitou a conexão em " + nome); }
                catch (IOException e) { anota("falha ao conectar em " + nome + ": " + e.Message); }
                catch (UnauthorizedAccessException e) { anota("sem permissão em " + nome + ": " + e.Message); }
                Fechar();
                if (p != null) p.Dispose();
            }
            return false;
        }

        public bool DefinirAtividade(Atividade a)
        {
            var p = pipe;
            if (!conectado || p == null) return false;
            nonce++;
            string args = "{\"pid\":" + meuPid.ToString(CultureInfo.InvariantCulture)
                          + (a == null ? "" : ",\"activity\":" + a.Json()) + "}";
            try
            {
                Escrever(p, FRAME, "{\"cmd\":\"SET_ACTIVITY\",\"args\":" + args + ",\"nonce\":\"" + nonce + "\"}");
                return true;
            }
            catch (IOException e)
            {
                anota("perdi o Discord ao enviar: " + e.Message);
                Fechar();
                return false;
            }
            catch (ObjectDisposedException e)
            {
                anota("perdi o Discord ao enviar: " + e.Message);
                Fechar();
                return false;
            }
        }

        // Escreve um quadro inteiro numa escrita só, com limite de tempo (Discord travado não trava o programa).
        void Escrever(NamedPipeClientStream p, int opcode, string json)
        {
            byte[] corpo = Encoding.UTF8.GetBytes(json);
            byte[] quadro = new byte[8 + corpo.Length];
            BitConverter.GetBytes(opcode).CopyTo(quadro, 0);
            BitConverter.GetBytes(corpo.Length).CopyTo(quadro, 4);
            corpo.CopyTo(quadro, 8);
            lock (travaEscrita)
            {
                IAsyncResult ar = p.BeginWrite(quadro, 0, quadro.Length, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(EsperaEscritaMs))
                    throw new IOException("o Discord não leu em " + (EsperaEscritaMs / 1000) + " s");
                p.EndWrite(ar);
            }
        }

        static bool LerExato(Stream s, byte[] buf, int n)
        {
            int total = 0;
            while (total < n)
            {
                int r = s.Read(buf, total, n - total);
                if (r <= 0) return false;
                total += r;
            }
            return true;
        }

        void Ler(object estado)
        {
            var p = (NamedPipeClientStream)estado;
            try
            {
                var cab = new byte[8];
                while (LerExato(p, cab, 8))
                {
                    int op = BitConverter.ToInt32(cab, 0), tam = BitConverter.ToInt32(cab, 4);
                    if (tam < 0 || tam > 1 << 20) { anota("quadro inválido do Discord"); break; }
                    var corpo = new byte[tam];
                    if (!LerExato(p, corpo, tam)) break;
                    string json = Encoding.UTF8.GetString(corpo);
                    if (op == PING) { Escrever(p, PONG, json); continue; }
                    if (op == CLOSE)
                    {
                        motivoRecusa = json;
                        recusado.Set();
                        if (pipe == p && conectado) anota("o Discord fechou a conexão: " + json);
                        break;
                    }
                    if (op == FRAME)
                    {
                        if (EvtReady.IsMatch(json)) pronto.Set();
                        else if (EvtErro.IsMatch(json)) anota("o Discord recusou: " + json);
                    }
                }
                if (pipe == p && conectado) anota("o Discord encerrou a conexão");
            }
            catch (IOException e) { if (pipe == p) anota("conexão com o Discord caiu: " + e.Message); }
            catch (ObjectDisposedException) { if (pipe == p) anota("conexão com o Discord fechada"); }
            catch (InvalidOperationException e) { if (pipe == p) anota("conexão com o Discord caiu: " + e.Message); }
            if (pipe == p) conectado = false;
        }

        void Fechar()
        {
            conectado = false;
            var p = pipe;
            pipe = null;
            if (p != null)
            {
                try { p.Dispose(); }
                catch (IOException e) { anota("ao fechar a conexão: " + e.Message); }
            }
        }

        public void Dispose()
        {
            var p = pipe;
            if (conectado && p != null)
            {
                try { Escrever(p, CLOSE, "{}"); }
                catch (IOException e) { anota("ao despedir do Discord: " + e.Message); }
                catch (ObjectDisposedException e) { anota("ao despedir do Discord: " + e.Message); }
            }
            Fechar();
        }
    }

    // ---------------------------------------------------------------- programa

    static class Programa
    {
        static readonly Regex TituloDoJogo = new Regex(@"MONSTER HUNTER GENERATIONS ULTIMATE|\(0100770008DD8000\)");
        static string arquivoLog;
        static TextWriter Saida = TextWriter.Null; // só o --uma-vez escreve aqui (JSON em UTF-8)
        static readonly object travaLog = new object();

        static void Anota(string texto)
        {
            string linha = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + texto;
            if (arquivoLog == null) { Console.Error.WriteLine(linha); return; } // --uma-vez: a saída normal é só o JSON
            lock (travaLog)
            {
                try
                {
                    var fi = new FileInfo(arquivoLog);
                    if (fi.Exists && fi.Length > 512 * 1024)
                    {
                        string velho = arquivoLog + ".1";
                        if (File.Exists(velho)) File.Delete(velho);
                        File.Move(arquivoLog, velho);
                    }
                    File.AppendAllText(arquivoLog, linha + Environment.NewLine, Encoding.UTF8);
                }
                catch (IOException e) { Console.Error.WriteLine("não consegui gravar o registro: " + e.Message + " | " + linha); }
                catch (UnauthorizedAccessException e) { Console.Error.WriteLine("sem permissão para gravar o registro: " + e.Message + " | " + linha); }
            }
        }

        static string Opcao(string[] args, string nome)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == nome) return args[i + 1];
            return null;
        }

        static bool Tem(string[] args, string nome) { return Array.IndexOf(args, nome) >= 0; }

        // Fonte dos dados: o Eden com o MHGU na janela (ou, nos testes, um arquivo de memória).
        sealed class Fonte : IDisposable
        {
            public IMemoria Mem;
            public long Base;
            public int Pid;
            public void Dispose() { var d = Mem as IDisposable; if (d != null) d.Dispose(); }
        }

        // O que há aberto agora: pid do Eden com o jogo na janela (0 = nenhum) e se há algum Eden com janela.
        // Eden "escondido" (sobra sem janela depois de fechar) não conta.
        static void OlharEden(out int pidDoJogo, out bool edenComJanela)
        {
            pidDoJogo = 0; edenComJanela = false;
            foreach (var p in Process.GetProcessesByName("eden"))
            {
                try
                {
                    if (p.MainWindowHandle == IntPtr.Zero) continue;
                    edenComJanela = true;
                    if (pidDoJogo == 0 && TituloDoJogo.IsMatch(p.MainWindowTitle)) pidDoJogo = p.Id;
                }
                catch (InvalidOperationException) { continue; } // terminou entre a lista e a leitura
                finally { p.Dispose(); }
            }
        }

        static int Main(string[] args)
        {
            string pasta = AppDomain.CurrentDomain.BaseDirectory;
            bool umaVez = Tem(args, "--uma-vez");
            if (umaVez) Saida = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            arquivoLog = umaVez ? null : (Opcao(args, "--log") ?? Path.Combine(pasta, "mhgu-discord.log"));
            string prefixo = Opcao(args, "--pipe") ?? "discord-ipc-";
            var cfg = Config.Ler(Opcao(args, "--config") ?? Path.Combine(pasta, "discord.ini"), Anota);

            if (!cfg.Ligado) { Anota("desligado em discord.ini (ligado = nao)"); return 0; }
            if (!umaVez && cfg.AppId.Length == 0) { Anota("falta o application_id em discord.ini; nada a fazer"); return 2; }

            bool novo;
            using (var unico = new Mutex(true, "Local\\MHGU-Discord-" + prefixo, out novo))
            {
                if (!novo) { Anota("já há um MHGU-Discord rodando; saindo"); return 0; }
                try
                {
                    using (var eu = Process.GetCurrentProcess()) eu.PriorityClass = ProcessPriorityClass.BelowNormal;
                }
                catch (System.ComponentModel.Win32Exception e) { Anota("não baixei a prioridade: " + e.Message); }
                try { return Rodar(args, cfg, prefixo, umaVez); }
                catch (Exception e) { Anota("ERRO inesperado, saindo: " + e); return 1; }
            }
        }

        static long AcharBase(MemoriaProcesso mem)
        {
            foreach (long t in Leitor.TamanhosDaRegiao)
            {
                long b = mem.AcharRegiao(t);
                if (b != 0) return b;
            }
            return 0;
        }

        static int Rodar(string[] args, Config cfg, string prefixo, bool umaVez)
        {
            string memArquivo = Opcao(args, "--memoria-arquivo");
            string sinalEden = Opcao(args, "--sinal-eden"); // testes: o "Eden" está aberto enquanto este arquivo existir
            long memBase = Convert.ToInt64(Opcao(args, "--memoria-base") ?? "10000000", 16);
            string ms = Opcao(args, "--intervalo-ms");
            int intervalo = ms != null ? int.Parse(ms, CultureInfo.InvariantCulture) : cfg.IntervaloSeg * 1000;
            int semEdenMax = int.Parse(Opcao(args, "--sem-eden-segundos") ?? "20", CultureInfo.InvariantCulture);
            int esperaMax = int.Parse(Opcao(args, "--espera-eden-segundos") ?? "120", CultureInfo.InvariantCulture);
            long inicioSessao = 0;
            LeitorEstilo leitorEstilo = null; int pidEstilo = 0;
            int esperaEstiloMs = int.Parse(Opcao(args, "--estilo-espera-ms") ?? "60000", CultureInfo.InvariantCulture);
            int atrasoBuscaMs = int.Parse(Opcao(args, "--estilo-atraso-busca-ms") ?? "0", CultureInfo.InvariantCulture); // só testes
            var alvo = new Alvo();
            Fonte fonte = null;
            Discord discord = umaVez ? null : new Discord(prefixo, cfg.AppId, Anota);
            string ultimoEnviado = null;
            const string Apagado = "(apagado)";
            var desde = Stopwatch.StartNew();
            Stopwatch semEden = null;
            bool jaViuEden = false, jogoAberto = false;
            Anota("começando (intervalo " + intervalo + " ms)");
            try
            {
                while (true)
                {
                    // ---- o que está aberto
                    int pid; bool edenAberto;
                    byte[] dadosArquivo = null;
                    if (memArquivo != null)
                    {
                        if (File.Exists(memArquivo))
                        {
                            try { dadosArquivo = File.ReadAllBytes(memArquivo); }
                            catch (IOException) { dadosArquivo = null; } // o teste está trocando o arquivo: vale como fechado
                        }
                        pid = dadosArquivo != null ? -1 : 0;
                        edenAberto = sinalEden != null ? File.Exists(sinalEden) : pid != 0;
                    }
                    else OlharEden(out pid, out edenAberto);

                    if (pid != 0 && fonte != null && fonte.Pid != pid) { fonte.Dispose(); fonte = null; }
                    if (pid == 0 && fonte != null) { fonte.Dispose(); fonte = null; }
                    if (pid != 0)
                    {
                        try
                        {
                            if (dadosArquivo != null) fonte = new Fonte { Mem = new MemoriaArquivo(dadosArquivo, memBase), Base = memBase, Pid = -1 };
                            else if (fonte == null)
                            {
                                var mem = new MemoriaProcesso(pid);
                                fonte = new Fonte { Mem = mem, Base = AcharBase(mem), Pid = pid };
                                Anota("jogo aberto (eden.exe " + pid + "); " + (fonte.Base == 0 ? "região dos monstros ainda não encontrada" : "região em 0x" + fonte.Base.ToString("X")));
                            }
                            else
                            {
                                // a região pode mudar se o jogo for reiniciado dentro do mesmo Eden: reconferir a cada ciclo
                                var mem = (MemoriaProcesso)fonte.Mem;
                                if (fonte.Base != 0 && !mem.RegiaoContinua(fonte.Base, Leitor.TamanhosDaRegiao))
                                {
                                    Anota("a região dos monstros mudou; procurando de novo");
                                    fonte.Base = 0;
                                }
                                if (fonte.Base == 0)
                                {
                                    fonte.Base = AcharBase(mem);
                                    if (fonte.Base != 0) Anota("região dos monstros em 0x" + fonte.Base.ToString("X"));
                                }
                            }
                        }
                        catch (InvalidOperationException e) { Anota(e.Message); pid = 0; }
                    }

                    if (umaVez && pid == 0) { Saida.WriteLine("{\"jogo\":false}"); return 3; }

                    // ---- Eden: espera abrir; sai quando não houver mais Eden com janela
                    if (edenAberto) { jaViuEden = true; semEden = null; }
                    else if (!umaVez)
                    {
                        if (jaViuEden)
                        {
                            if (semEden == null) semEden = Stopwatch.StartNew();
                            if (semEden.Elapsed.TotalSeconds >= semEdenMax) { Anota("Eden fechado; apagando a atividade e saindo"); return 0; }
                        }
                        else if (desde.Elapsed.TotalSeconds >= esperaMax) { Anota("o Eden não abriu; saindo"); return 0; }
                    }

                    // ---- jogo fechado (Eden na lista de jogos, ou fechando): apaga na hora e espera
                    if (pid == 0)
                    {
                        if (jogoAberto) { Anota("o jogo fechou"); jogoAberto = false; inicioSessao = 0; alvo = new Alvo(); }
                        leitorEstilo = null;
                        if (discord.Conectado && ultimoEnviado != null && ultimoEnviado != Apagado && discord.DefinirAtividade(null))
                        {
                            ultimoEnviado = Apagado;
                            Anota("atividade apagada");
                        }
                        Thread.Sleep(Math.Min(intervalo, 2000));
                        continue;
                    }

                    jogoAberto = true;
                    if (inicioSessao == 0) inicioSessao = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

                    // ---- leitura
                    List<Monstro> monstros = null;
                    var relogio = Stopwatch.StartNew();
                    if (fonte.Base != 0)
                    {
                        List<long> achados = Leitor.Procurar(fonte.Mem, fonte.Base, Leitor.TamanhoVarredura);
                        if (achados == null) Anota("não consegui ler nada da região dos monstros");
                        else monstros = Leitor.MonstrosGrandes(fonte.Mem, achados);
                    }
                    long msLeitura = relogio.ElapsedMilliseconds;
                    Monstro escolhido = monstros == null ? null : alvo.Escolher(monstros);
                    // estilo: um leitor por abertura do jogo (guarda o que achou entre os ciclos). Lê sempre: o estilo lido é
                    // também o sinal de "jogo identificado" (só então aparece a arma), mesmo com "estilo = nenhum".
                    if (leitorEstilo == null || pidEstilo != pid) { leitorEstilo = new LeitorEstilo(Anota, umaVez, esperaEstiloMs, atrasoBuscaMs); pidEstilo = pid; }
                    int estiloLido = leitorEstilo.Ler(fonte.Mem);
                    var atividade = Montagem.Montar(escolhido, cfg, inicioSessao, estiloLido);

                    if (umaVez)
                    {
                        var sb = new StringBuilder("{\"jogo\":true,\"leu\":" + (monstros != null ? "true" : "false") + ",\"ms\":" + msLeitura + ",\"monstros\":[");
                        if (monstros != null)
                            for (int i = 0; i < monstros.Count; i++)
                            {
                                var m = monstros[i];
                                if (i > 0) sb.Append(',');
                                sb.Append("{\"id\":" + m.Id + ",\"nome\":" + Texto.Json(m.Nome) + ",\"hp\":" + m.Hp + ",\"hp_inicial\":" + m.HpInicial
                                          + ",\"porcentagem\":" + m.Porcentagem + ",\"ordem\":" + m.Ordem + ",\"endereco\":\"0x" + m.Inicio.ToString("X") + "\"}");
                            }
                        sb.Append("],\"estilo\":" + estiloLido + ",\"atividade\":").Append(atividade.Json()).Append('}');
                        Saida.WriteLine(sb.ToString());
                        return 0;
                    }

                    // ---- Discord
                    if (!discord.Conectado && discord.Conectar()) ultimoEnviado = null;
                    string json = atividade.Json();
                    if (discord.Conectado && json != ultimoEnviado && discord.DefinirAtividade(atividade))
                    {
                        ultimoEnviado = json;
                        Anota("enviado (" + msLeitura + " ms de leitura): " + (atividade.Detalhes ?? "-") + " | " + (atividade.Estado ?? "-"));
                    }
                    Thread.Sleep(intervalo);
                }
            }
            finally
            {
                if (discord != null)
                {
                    if (discord.Conectado) discord.DefinirAtividade(null);
                    discord.Dispose();
                }
                if (fonte != null) fonte.Dispose();
            }
        }
    }
}
