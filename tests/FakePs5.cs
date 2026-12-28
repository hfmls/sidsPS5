using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SidsPS5.Tests
{
    /// <summary>Aceita ligações em 127.0.0.1 e trata cada uma na sua thread. Dispose fecha tudo o que estiver aberto.</summary>
    abstract class LocalServer : IDisposable
    {
        readonly TcpListener _listener;
        readonly List<TcpClient> _clients = new List<TcpClient>();
        volatile bool _closed;
        int _active;

        protected int ListeningPort => ((IPEndPoint)_listener.LocalEndpoint).Port;
        /// <summary>Total de ligações aceites, incluindo as que só testam se a porta está aberta.</summary>
        public int Connections { get { lock (_clients) return _clients.Count; } }
        /// <summary>Ligações ainda abertas.</summary>
        public int Active => _active;

        protected LocalServer(int port)
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
        }

        /// <summary>Chamado no fim do construtor de cada servidor, quando já está pronto a atender.</summary>
        protected void Start() => new Thread(Accept) { IsBackground = true }.Start();

        /// <summary>Atende uma ligação; quando devolve, a ligação é fechada.</summary>
        protected abstract void Serve(TcpClient client);

        void Accept()
        {
            while (!_closed)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch (Exception e) when (IsClosed(e)) { return; }
                lock (_clients) _clients.Add(client);
                if (_closed) client.Close();
                Interlocked.Increment(ref _active);
                new Thread(() =>
                {
                    using (client)
                        try { Serve(client); }
                        catch (Exception e) when (IsClosed(e)) { }
                    Interlocked.Decrement(ref _active);
                }) { IsBackground = true }.Start();
            }
        }

        static bool IsClosed(Exception e) => e is IOException || e is SocketException || e is InvalidOperationException;

        public virtual void Dispose()
        {
            _closed = true;
            _listener.Stop();
            lock (_clients) _clients.ForEach(c => c.Close());
        }
    }

    /// <summary>
    /// PS5 simulada: um FTP que serve os ficheiros da pasta Root. Cada ligação é independente e nada sai de 127.0.0.1.
    /// </summary>
    sealed class FakePs5 : LocalServer
    {
        readonly List<string> _commands = new List<string>();

        public string Root { get; }
        public int FtpPort => ListeningPort;
        public bool RefuseAnonymousPassword { get; set; }
        public bool MlsdUnsupported { get; set; }

        /// <summary>
        /// Recebe a linha do comando; devolver true corta a ligação. Num RETR, STOR, MLSD ou LIST o corte acontece
        /// a meio da transferência: o STOR deixa na consola um ficheiro incompleto, como numa queda verdadeira.
        /// </summary>
        public Func<string, bool> FailCommand { get; set; }

        /// <summary>O comando cortado chega a ser executado: só a resposta é que se perde.</summary>
        public bool CutAfter { get; set; }

        /// <summary>Como o FTP do nexHEN: o que começa por «SELF» sai convertido, com outro tamanho, até alguém o desligar. null: não tem este modo.</summary>
        public bool? ConvertsSelf { get; set; }
        /// <summary>Como o ftpsrv original: o comando troca sempre de modo, sem ligar ao que se pede.</summary>
        public bool SelfOnlyToggles { get; set; }

        byte[] Read(string path)
        {
            var bytes = File.ReadAllBytes(path);
            return ConvertsSelf == true && Encoding.ASCII.GetString(bytes).StartsWith("SELF") ? Encoding.ASCII.GetBytes("ELF") : bytes;
        }

        /// <summary>Resposta a dar em vez de executar o comando (ex.: "550 Permission denied"); null executa-o.</summary>
        public Func<string, string> ReplyInstead { get; set; }

        /// <summary>Um STOR maior do que isto é interrompido com «552 Disk full».</summary>
        public long FreeSpace { get; set; } = long.MaxValue;

        /// <summary>Ligações para outras pastas (caminho, destino). Como na consola, as listagens mostram-nas como pastas normais.</summary>
        public Dictionary<string, string> Links { get; } = new Dictionary<string, string>();

        /// <summary>Cópia dos comandos recebidos até agora, em todas as ligações.</summary>
        public List<string> Commands { get { lock (_commands) return _commands.ToList(); } }

        public FakePs5(string rootFolder) : base(0)
        {
            Root = rootFolder;
            Directory.CreateDirectory(rootFolder);
            Start();
        }

        public void Put(string remotePath, byte[] content)
        {
            var path = Local(remotePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, content);
        }

        public void Put(string remotePath, string content) => Put(remotePath, Encoding.UTF8.GetBytes(content));

        /// <summary>Conteúdo do ficheiro na consola, ou null se não existir.</summary>
        public byte[] Get(string remotePath) => File.Exists(Local(remotePath)) ? File.ReadAllBytes(Local(remotePath)) : null;

        public string Text(string remotePath) => Get(remotePath) is byte[] content ? Encoding.UTF8.GetString(content) : null;

        public bool HasFolder(string remotePath) => Directory.Exists(Local(remotePath));

        string Local(string remotePath)
        {
            while (Links.Keys.FirstOrDefault(l => (remotePath + "/").StartsWith(l + "/")) is string link) remotePath = Links[link] + remotePath.Substring(link.Length);
            return Path.Combine(Root, remotePath.Trim('/').Replace('/', '\\'));
        }

        protected override void Serve(TcpClient client)
        {
            var utf8 = new UTF8Encoding(false);
            using (var reader = new StreamReader(client.GetStream(), utf8))
            using (var writer = new StreamWriter(client.GetStream(), utf8) { NewLine = "\r\n", AutoFlush = true })
            using (var session = new Session(this, writer))
            {
                writer.WriteLine("220-PS5 simulada\r\n220 Pronta");
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    lock (_commands) _commands.Add(line);
                    if (!session.Handle(line)) return;
                }
            }
        }

        sealed class Session : IDisposable
        {
            readonly FakePs5 _ps5;
            readonly StreamWriter _writer;
            TcpListener _data;
            string _renameFrom;
            int _offset;

            public Session(FakePs5 ps5, StreamWriter writer) { _ps5 = ps5; _writer = writer; }

            public void Dispose() => _data?.Stop();

            /// <summary>false termina a ligação.</summary>
            public bool Handle(string line)
            {
                var parts = line.Split(new[] { ' ' }, 2);
                var argument = parts.Length > 1 ? parts[1] : "";
                var path = _ps5.Local(argument); // A app só usa caminhos completos.
                var cut = _ps5.FailCommand?.Invoke(line) == true;
                var reply = _ps5.ReplyInstead?.Invoke(line);
                if (reply != null) return Reply(reply);

                switch (parts[0].ToUpperInvariant())
                {
                    case "RETR": return File.Exists(path) ? Send(_ps5.Read(path), cut) : NotFound();
                    case "MLSD" when _ps5.MlsdUnsupported: return Reply("502 Command not implemented");
                    case "MLSD": return Directory.Exists(path) ? Send(Listing(argument, MlsdLine), cut) : NotFound();
                    case "LIST": return Directory.Exists(path) ? Send(Listing(argument, ListLine), cut) : NotFound();
                    case "STOR": return Directory.Exists(Path.GetDirectoryName(path)) ? Receive(path, cut) : NotFound();
                }
                if (cut && !_ps5.CutAfter) return false;
                if (cut) _writer.BaseStream.Close(); // O comando ainda corre, mas a resposta já não chega.
                switch (parts[0].ToUpperInvariant())
                {
                    case "USER": return Reply("331 Password required");
                    case "PASS": return Reply(_ps5.RefuseAnonymousPassword && argument != "" ? "530 Login incorrect" : "230 Logged in");
                    case "TYPE": return Reply("200 OK");
                    case "REST": _offset = int.Parse(argument); return Reply("350 Restart position accepted");
                    case "PASV": return OpenPassive();
                    case "SIZE": return File.Exists(path) ? Reply("213 " + _ps5.Read(path).Length) : NotFound();
                    case "CWD": return Directory.Exists(path) ? Reply("250 OK") : NotFound();
                    case "MKD":
                        if (Directory.Exists(path)) return Reply("550 File exists");
                        if (!Directory.Exists(Path.GetDirectoryName(path))) return NotFound();
                        Directory.CreateDirectory(path);
                        return Reply("257 Created");
                    case "DELE":
                        if (_ps5.Links.Remove(argument)) return Reply("250 OK");
                        if (Directory.Exists(path)) return Reply("550 Operation not permitted");
                        if (!File.Exists(path)) return NotFound();
                        File.Delete(path);
                        return Reply("250 OK");
                    case "SELF" when _ps5.ConvertsSelf != null:
                        _ps5.ConvertsSelf = _ps5.SelfOnlyToggles || argument == "" ? !_ps5.ConvertsSelf : argument == "ON";
                        return Reply("200 SELF transfer mode " + (_ps5.ConvertsSelf == true ? "enabled" : "disabled"));
                    case "RMD":
                        if (_ps5.Links.ContainsKey(argument)) return Reply("550 Not a directory");
                        if (!Directory.Exists(path)) return NotFound();
                        if (Directory.EnumerateFileSystemEntries(path).Any()) return Reply("550 Directory not empty");
                        Directory.Delete(path);
                        return Reply("250 OK");
                    case "RNFR":
                        if (!File.Exists(path) && !Directory.Exists(path)) return NotFound();
                        _renameFrom = path;
                        return Reply("350 Ready");
                    case "RNTO": return Rename(path);
                    default: return Reply("502 Command not implemented");
                }
            }

            /// <summary>Como o rename() da consola: passa por cima de um ficheiro sem avisar.</summary>
            bool Rename(string path)
            {
                var from = _renameFrom;
                _renameFrom = null;
                if (from == null) return Reply("503 RNFR first");
                if (!Directory.Exists(Path.GetDirectoryName(path))) return NotFound();
                if (Directory.Exists(from))
                {
                    if (File.Exists(path) || Directory.Exists(path)) return Reply("550 Directory not empty");
                    Directory.Move(from, path);
                    return Reply("250 OK");
                }
                if (Directory.Exists(path)) return Reply("550 Is a directory");
                if (!path.Equals(from, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
                File.Move(from, path);
                return Reply("250 OK");
            }

            bool Reply(string text) { _writer.WriteLine(text); return true; }

            bool NotFound() => Reply("550 No such file or directory");

            bool OpenPassive()
            {
                _data?.Stop();
                _data = new TcpListener(IPAddress.Loopback, 0);
                _data.Start();
                var port = ((IPEndPoint)_data.LocalEndpoint).Port;
                // Anuncia de propósito um endereço errado, como fazem alguns servidores.
                return Reply($"227 Entering Passive Mode (127,0,0,2,{port / 256},{port % 256})");
            }

            bool Send(byte[] content, bool cut)
            {
                Reply("150 Opening data connection");
                var start = _offset;
                _offset = 0;
                using (var data = _data.AcceptTcpClient())
                    data.GetStream().Write(content, start, (content.Length - start) / (cut ? 2 : 1));
                return !cut && Reply("226 Transfer complete");
            }

            bool Receive(string path, bool cut)
            {
                using (var file = _offset == 0 ? File.Create(path) : File.OpenWrite(path))
                {
                    file.Position = _offset;
                    _offset = 0;
                    Reply("150 Opening data connection");
                    using (var data = _data.AcceptTcpClient())
                    {
                        var buffer = new byte[1000];
                        int read;
                        while (file.Length < _ps5.FreeSpace && (read = data.GetStream().Read(buffer, 0, buffer.Length)) > 0)
                        {
                            file.Write(buffer, 0, read);
                            if (cut) return false;
                        }
                    }
                    return Reply(file.Length < _ps5.FreeSpace ? "226 Transfer complete" : "552 Disk full");
                }
            }

            byte[] Listing(string folder, Func<FileSystemInfo, string> format)
            {
                var links = _ps5.Links.Keys.Where(l => _ps5.Local(l.Substring(0, l.LastIndexOf('/'))) == _ps5.Local(folder)).Select(l => new DirectoryInfo(l));
                return Encoding.UTF8.GetBytes(string.Concat(new DirectoryInfo(_ps5.Local(folder)).GetFileSystemInfos().Concat(links).Select(i => format(i) + "\r\n")));
            }

            static string MlsdLine(FileSystemInfo item) =>
                item is FileInfo file ? $"type=file;size={file.Length};modify=20261227120000; {item.Name}" : $"type=dir;modify=20261227120000; {item.Name}";

            static string ListLine(FileSystemInfo item) =>
                item is FileInfo file ? $"-rw-r--r--   1 root  wheel  {file.Length,10} Dec 27 12:00 {item.Name}" : $"drwxr-xr-x   2 root  wheel         512 Dec 27 12:00 {item.Name}";
        }
    }

    /// <summary>Recetor mudo (faz de elfldr): guarda o que recebe e nunca responde.</summary>
    sealed class FakeListener : LocalServer
    {
        readonly TaskCompletionSource<byte[]> _received = new TaskCompletionSource<byte[]>();

        public FakeListener(int port = 0) : base(port) { Start(); }

        public int Port => ListeningPort;

        /// <summary>
        /// Bytes da primeira ligação que enviou alguma coisa (espera até 5 s que termine); vazio se nada chegou.
        /// As ligações vazias são testes de porta aberta e não contam aqui, só em Connections.
        /// </summary>
        public byte[] Received => _received.Task.Wait(5000) ? _received.Task.Result : new byte[0];

        protected override void Serve(TcpClient client)
        {
            using (var buffer = new MemoryStream())
            {
                client.GetStream().CopyTo(buffer);
                if (buffer.Length > 0) _received.TrySetResult(buffer.ToArray());
            }
        }
    }

    /// <summary>Servidor web mínimo: cada pedido vai ao handler (método, caminho, corpo) e a resposta sai em JSON.</summary>
    sealed class FakeWeb : LocalServer
    {
        readonly Func<string, string, string, (int status, string json)> _handler;

        public FakeWeb(Func<string, string, string, (int status, string json)> handler, int port = 0) : base(port)
        {
            _handler = handler;
            Start();
        }

        public int Port => ListeningPort;

        protected override void Serve(TcpClient client)
        {
            var stream = client.GetStream();
            var head = ReadHead(stream);
            if (head == "") return;
            var request = head.Split(' ');
            var length = head.Split('\n').Where(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                .Select(l => int.Parse(l.Substring(15).Trim())).FirstOrDefault();
            var body = new byte[length];
            for (int done = 0, read; done < length; done += read)
                if ((read = stream.Read(body, done, length - done)) == 0) return;

            var (status, json) = Answer(request[0], request[1], Encoding.UTF8.GetString(body));
            var content = Encoding.UTF8.GetBytes(json);
            var header = $"HTTP/1.1 {status} {(HttpStatusCode)status}\r\nContent-Type: application/json\r\nContent-Length: {content.Length}\r\nConnection: close\r\n\r\n";
            var response = Encoding.ASCII.GetBytes(header).Concat(request[0] == "HEAD" ? new byte[0] : content).ToArray();
            stream.Write(response, 0, response.Length);
        }

        /// <summary>Uma falha no handler do teste aparece como erro 500 em vez de derrubar o processo.</summary>
        (int status, string json) Answer(string method, string path, string body)
        {
            try { return _handler(method, path, body); }
            catch (Exception e) { return (500, $"{{\"error\":{Core.Json.Write(e.Message)}}}"); }
        }

        static string ReadHead(Stream stream)
        {
            var head = new StringBuilder();
            while (!head.ToString().EndsWith("\r\n\r\n"))
            {
                var next = stream.ReadByte();
                if (next < 0) return "";
                head.Append((char)next);
            }
            return head.ToString();
        }
    }
}
