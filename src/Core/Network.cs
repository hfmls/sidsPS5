using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>Portas conhecidas dos serviços da PS5.</summary>
    static class Ports
    {
        public const int NexhenFtp = 2121, EtahenFtp = 1337, ExploitLoader = 9020, Elfldr = 9021;
        public const int PayloadManager = 8084, ShadowMount = 10101, PatchDl = 12880;

        /// <summary>A 2121 vem primeiro: dá acesso a /data e /user.</summary>
        public static readonly int[] Ftp = { NexhenFtp, EtahenFtp };
        public static readonly int[] Payload = { Elfldr, ExploitLoader };

        /// <summary>Criado a cada uso, para seguir o idioma da app.</summary>
        public static Dictionary<int, string> Names => new Dictionary<int, string>
        {
            [NexhenFtp] = T("FTP (nexHEN ou ftpsrv)"),
            [EtahenFtp] = T("FTP do etaHEN"),
            [ExploitLoader] = T("Loader do exploit"),
            [Elfldr] = "elfldr",
            [8080] = "websrv",
            [PayloadManager] = "Payload Manager",
            [9081] = "klog",
            [9090] = T("Instalador de pacotes do etaHEN"),
            [9113] = "PS5 Suite",
            [ShadowMount] = "ShadowMount+",
            [12800] = T("Instalador de pacotes (web)"),
            [PatchDl] = "PatchDL",
            [17382] = "PS5 Suite (web)",
        };

        public static string Name(int port) => Names.TryGetValue(port, out var name) ? name : T("Porta {0}", port);
    }

    class FoundConsole
    {
        public string Ip { get; set; }
        /// <summary>0 quando só recebe payloads: logo a seguir ao jailbreak ainda não há FTP.</summary>
        public int FtpPort { get; set; }
        /// <summary>A raiz do FTP tem as pastas de uma PS5.</summary>
        public bool Confirmed { get; set; }
    }

    static class Network
    {
        // Por omissão, o Windows insiste 2 s numa porta fechada mesmo depois de a consola a recusar.
        // SIO_TCP_INITIAL_RTO com TCP_INITIAL_RTO_NO_SYN_RETRANSMISSIONS dá a resposta na hora.
        const int SetInitialRto = unchecked((int)0x98000011);
        static readonly byte[] NoSynRetries = { 0xFF, 0xFF, 0xFE, 0 };

        /// <summary>Portas abertas. Repete uma vez: a consola em repouso pode falhar a primeira ligação.</summary>
        public static List<int> OpenPorts(string host, IEnumerable<int> ports)
        {
            var pending = ports.ToList();
            var open = Probe(host, pending);
            if (open.Count == 0) open = Probe(host, pending);
            return open;
        }

        static List<int> Probe(string host, List<int> ports)
        {
            var results = Task.Run(() => Task.WhenAll(ports.Select(p => IsOpenAsync(host, p, 1200)))).Result;
            return ports.Where((_, i) => results[i]).OrderBy(p => p).ToList();
        }

        static async Task<bool> IsOpenAsync(string host, int port, int timeout)
        {
            // Duas tentativas curtas: se a primeira se perder no Wi-Fi, a segunda ainda responde dentro do prazo.
            for (var attempt = 0; attempt < 2; attempt++)
                using (var client = new TcpClient())
                {
                    AnswerAtOnce(client.Client);
                    var connect = ConnectAsync(client, host, port);
                    _ = connect.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    await Task.WhenAny(connect, Task.Delay(timeout / 2)).ConfigureAwait(false);
                    if (connect.Status == TaskStatus.RanToCompletion) return true;
                    if ((connect.Exception?.GetBaseException() as SocketException)?.SocketErrorCode == SocketError.ConnectionRefused) return false;
                }
            return false;
        }

        static void AnswerAtOnce(Socket socket)
        {
#if NETFRAMEWORK
            try { socket.IOControl(SetInitialRto, NoSynRetries, null); }
            catch (SocketException) { } // Um Windows sem esta opção só demora mais a responder.
#endif
        }

        /// <summary>Uma recusa imediata sai do TcpClient como exceção síncrona; aqui fica sempre dentro da Task.</summary>
        static async Task ConnectAsync(TcpClient client, string host, int port) => await client.ConnectAsync(host, port).ConfigureAwait(false);

        /// <summary>Procura consolas com FTP, ou já a receber payloads, nas redes locais a que o PC está ligado.</summary>
        public static List<FoundConsole> Discover(Report report)
        {
            var prefixes = LocalPrefixes();
            if (prefixes.Count == 0) throw new Ps5Exception(T("O PC não está ligado a nenhuma rede local. Liga o Wi-Fi ou o cabo e tenta de novo."));
            report(5, T("A procurar a PS5 na rede…"));
            var targets = prefixes.SelectMany(prefix => Enumerable.Range(1, 254).Select(n => prefix + n)).ToList();
            var ports = Ports.Ftp.Concat(Ports.Payload).ToList();
            var done = 0;
            var found = Task.Run(async () =>
            {
                using (var gate = new SemaphoreSlim(200))
                    return await Task.WhenAll(targets.Select(async ip =>
                    {
                        await gate.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            var hits = await Task.WhenAll(ports.Select(p => IsOpenAsync(ip, p, 900))).ConfigureAwait(false);
                            report(5 + 80 * Interlocked.Increment(ref done) / targets.Count, T("A procurar a PS5 na rede…"));
                            return hits.Contains(true) ? new FoundConsole { Ip = ip, FtpPort = Ports.Ftp.Where((_, i) => hits[i]).FirstOrDefault() } : null;
                        }
                        finally { gate.Release(); }
                    })).ConfigureAwait(false);
            }).Result.Where(c => c != null).ToList();

            report(90, T("A confirmar…"));
            foreach (var console in found.Where(c => c.FtpPort != 0)) console.Confirmed = LooksLikePs5(console);
            return found.OrderByDescending(c => c.Confirmed).ToList();
        }

        static bool LooksLikePs5(FoundConsole console)
        {
            try
            {
                using (var ftp = new FtpClient(console.Ip, console.FtpPort, timeout: 4000))
                    return Scanner.IsPs5Root(ftp.List("/"));
            }
            catch (Ps5Exception) { return false; }
        }

        static List<string> LocalPrefixes() =>
            NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => n.GetIPProperties())
                .Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                .SelectMany(p => p.UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(a.Address))
                .Select(a => a.Address.ToString())
                .Select(ip => ip.Substring(0, ip.LastIndexOf('.') + 1))
                .Distinct().ToList();

        static bool IsPrivate(IPAddress address)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] >= 16 && b[1] < 32;
        }
    }

    /// <summary>Envio direto de payloads por TCP. Quem chama confirma primeiro com o utilizador.</summary>
    static class Payload
    {
        public static bool IsElf(string path)
        {
            var head = new byte[4];
            using (var file = Streams.OpenLocal(path))
                return file.Read(head, 0, 4) == 4 && IsElf(head);
        }

        /// <summary>head: o início do ficheiro.</summary>
        public static bool IsElf(byte[] head) => head.Length >= 4 && head[0] == 0x7F && head[1] == 'E' && head[2] == 'L' && head[3] == 'F';

        /// <summary>
        /// Porta de destino: .elf vai para o elfldr (9021) ou, no arranque, para o loader do exploit (9020);
        /// .bin prefere a 9020 e só vai para a 9021 se for mesmo um ELF. isElf é null antes do download.
        /// </summary>
        public static int ChoosePort(string fileName, bool? isElf, ICollection<int> open)
        {
            var isBin = CheckExtension(fileName);
            var order = isBin ? new[] { Ports.ExploitLoader, Ports.Elfldr } : new[] { Ports.Elfldr, Ports.ExploitLoader };
            foreach (var port in order)
                if (open.Contains(port) && !(isElf == false && (port == Ports.Elfldr || !isBin))) return port;
            if (order.Any(open.Contains)) throw NotElf(fileName, isBin);
            throw new Ps5Exception(T("A PS5 não está a receber payloads: as portas 9021 (elfldr) e 9020 (loader do exploit) estão fechadas. Corre o jailbreak e inicia o elfldr."));
        }

        /// <summary>Não se cancela a meio: o loader do exploit (9020) corre o que tiver recebido, mesmo que seja só uma parte.</summary>
        public static void Send(string host, int port, string path)
        {
            var isBin = CheckExtension(path);
            // Regra absoluta: o elfldr só recebe ficheiros ELF. Um .elf que não é ELF não segue para porta nenhuma.
            if ((port == Ports.Elfldr || !isBin) && !IsElf(path)) throw NotElf(Path.GetFileName(path), isBin);
            if (IsPageOrZip(path)) throw new Ps5Exception(T("{0} não é um payload: lá dentro está uma página web ou um ZIP. Descarrega-o de novo.", Path.GetFileName(path)));
            using (var file = Streams.OpenLocal(path))
            {
                if (file.Length == 0) throw new Ps5Exception(T("O ficheiro está vazio."));
                Transmit(host, port, file.CopyTo);
            }
        }

        /// <summary>Endereço de um ficheiro .elf, na Internet ou na consola: o elfldr não carrega outros.</summary>
        public static bool IsAddress(string uri) => Regex.IsMatch(uri, @"^(https?://|file:/)\S+\.elf(\?\S*)?$", RegexOptions.IgnoreCase);

        /// <summary>Endereço de um ficheiro da consola. O elfldr corta-o em «?» e «#» e descodifica as percentagens: o nome segue codificado.</summary>
        public static string FileAddress(string path) => "file:" + string.Join("/", path.Split('/').Select(Uri.EscapeDataString));

        /// <summary>Pede ao elfldr que carregue um payload por endereço (https://… ou file:/data/…).</summary>
        public static void SendUri(string host, int port, string uri)
        {
            uri = (uri ?? "").Trim();
            if (!IsAddress(uri)) throw new Ps5Exception(T("Indica o endereço de um ficheiro .elf: https://… ou um caminho da consola, por exemplo file:/data/ftpsrv.elf."));
            var line = Encoding.UTF8.GetBytes(uri + "\n");
            var answer = Transmit(host, port, stream => stream.Write(line, 0, line.Length));
            // Só responde assim quando falha; o resto é o que o payload escreve. Antes da versão 0.22, o elfldr não conhecia endereços.
            var error = Regex.Match(answer, @"^\[elfldr\.elf\] (Error [^\r\n]+)");
            if (error.Success) throw new Ps5Exception(T("O elfldr não conseguiu correr o payload ({0}). Vê se o ficheiro existe e é para a PS5, e se tens o nexHEN ou o elfldr atualizado.", error.Groups[1].Value));
        }

        /// <summary>Devolve o início da resposta; vazio se a consola não disser nada.</summary>
        static string Transmit(string host, int port, Action<Stream> write)
        {
            try
            {
                using (var client = FtpClient.OpenSocket(host, port, 5000))
                {
                    client.SendTimeout = 20000;
                    client.ReceiveTimeout = 2500;
                    var stream = client.GetStream();
                    write(stream);
                    client.Client.Shutdown(SocketShutdown.Send);
                    // Espera um pouco para não cortar a ligação antes de a consola ler tudo.
                    var answer = new byte[1024];
                    try { return Encoding.UTF8.GetString(answer, 0, stream.Read(answer, 0, answer.Length)); } catch (IOException) { return ""; }
                }
            }
            catch (Exception e) when (e is IOException || e is SocketException)
            {
                throw new Ps5Exception(T("O envio para {0}:{1} falhou: {2}.", host, port, Http.Explain(e)), e);
            }
        }

        /// <summary>Aceita só .elf e .bin; devolve true se for .bin.</summary>
        static bool CheckExtension(string fileName)
        {
            var extension = Path.GetExtension(fileName).ToLowerInvariant();
            if (extension != ".elf" && extension != ".bin")
                throw new Ps5Exception(T("{0} não é um payload: só se enviam ficheiros .elf ou .bin.", Path.GetFileName(fileName)));
            return extension == ".bin";
        }

        /// <summary>O que mais vezes se guarda por engano com o nome de um payload.</summary>
        static bool IsPageOrZip(string path)
        {
            var head = new byte[64];
            using (var file = Streams.OpenLocal(path))
            {
                var text = Encoding.UTF8.GetString(head, 0, file.Read(head, 0, head.Length)).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                return text.StartsWith("<", StringComparison.Ordinal) || text.StartsWith("PK\u0003\u0004", StringComparison.Ordinal);
            }
        }

        public static Ps5Exception NotElf(string fileName, bool isBin) => new Ps5Exception(isBin
            ? T("{0} não é um ficheiro ELF, por isso não pode ir para o elfldr (9021). Precisa do loader do exploit (9020).", fileName)
            : T("{0} não é um ficheiro ELF, apesar do nome. Pode ser uma página web guardada por engano: descarrega-o de novo.", fileName));
    }
}
