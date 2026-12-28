using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    class RemoteItem
    {
        public string Name { get; set; }
        public bool IsFolder { get; set; }
        public long Size { get; set; }
        /// <summary>Última alteração; null se o servidor não a disser.</summary>
        public DateTime? Modified { get; set; }
    }

    /// <summary>
    /// Cliente FTP pequeno, feito para os servidores da PS5 (nexHEN, ftpsrv, etaHEN).
    /// Uma leitura pode religar uma vez. Nos envios só se retoma o temporário da própria transferência.
    /// </summary>
    sealed class FtpClient : IDisposable
    {
        /// <summary>O servidor recusou o pedido (ficheiro inexistente, sem permissão…); a ligação continua utilizável.</summary>
        sealed class Refused : Exception
        {
            public Refused(string reply) : base(reply) { }
            /// <summary>O servidor não conhece o comando (500, 502…).</summary>
            public bool Unsupported => Message.StartsWith("50", StringComparison.Ordinal);
        }

        /// <summary>O nome de um ficheiro enquanto não está completo. Só «.part» podia ser de outro programa, e perdia-se.</summary>
        const string Unfinished = ".sids.part";

        /// <summary>Num ficheiro grande a consola pode demorar a gravar antes de responder.</summary>
        const int SlowTimeout = 60000;

        readonly string _host, _user, _password;
        readonly int _port, _timeout;
        TcpClient _control;
        StreamReader _reader;
        bool _originals;

        public FtpClient(string host, int port, string user = "anonymous", string password = "", int timeout = 10000)
        {
            _host = host;
            _port = port;
            _user = string.IsNullOrWhiteSpace(user) ? "anonymous" : user.Trim();
            _password = password ?? "";
            _timeout = timeout;
            Connect();
        }

        public void Dispose()
        {
            if (_originals)
                // Numa ligação nova: a transferência pode ter ficado a meio. Se a consola se desligou, já está como era.
                try { _originals = false; Connect(); Convert(true); }
                catch (Exception) { }
            Disconnect();
        }

        /// <summary>
        /// Os servidores do nexHEN e do ftpsrv entregam os SELF (eboot.bin, .sprx) convertidos em ELF, e dizem o tamanho já convertido:
        /// uma cópia dessas não serve para repor o jogo. Desliga a conversão até ao fim desta ligação.
        /// </summary>
        public void KeepOriginals()
        {
            if (!_originals) _originals = Guard("SELF", () => Retry(() => Convert(false)));
        }

        /// <summary>false se o servidor não converte. No ftpsrv original o comando só troca de modo, peça-se o que se pedir: a resposta diz em qual ficou.</summary>
        bool Convert(bool on)
        {
            try
            {
                if (Command(on ? "SELF ON" : "SELF OFF").Contains(on ? "disabled" : "enabled")) Command("SELF");
                return true;
            }
            catch (Refused) { return false; }
        }

        // ---- leitura --------------------------------------------------------

        /// <summary>Conteúdo de uma pasta, com as pastas primeiro.</summary>
        public List<RemoteItem> List(string path) => Guard(path, () => Retry(() =>
        {
            List<RemoteItem> items;
            try { items = ReadLines("MLSD " + path).Select(ParseMlsd).ToList(); }
            catch (Refused) { items = new List<RemoteItem>(); }
            if (items.Count == 0) items = ReadLines("LIST " + path).Select(ParseList).ToList();
            // O MLSD pode incluir a própria pasta, com o caminho completo no lugar do nome.
            return items.Where(i => i != null && i.Name != "." && i.Name != ".." && !i.Name.Contains("/"))
                .OrderByDescending(i => i.IsFolder).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }));

        /// <summary>Como List, mas uma pasta que não existe conta como vazia.</summary>
        public List<RemoteItem> ListOrEmpty(string path)
        {
            try { return List(path); }
            catch (Ps5Exception e) when (e.InnerException is Refused) { return new List<RemoteItem>(); }
        }

        /// <summary>Tamanho do ficheiro, ou null se não existir.</summary>
        public long? Size(string path) => Guard(path, () => Retry(() =>
        {
            try { if (long.TryParse(Command("SIZE " + path).Substring(3), NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out var size)) return size; }
            catch (Refused e) when (!e.Unsupported) { return null; }
            catch (Refused) { }
            return SizeFromListing(path);
        }));

        long? SizeFromListing(string path)
        {
            var slash = path.LastIndexOf('/');
            return ListOrEmpty(path.Substring(0, Math.Max(slash, 1))).FirstOrDefault(i => !i.IsFolder && i.Name == path.Substring(slash + 1))?.Size;
        }

        /// <summary>true se já houver um ficheiro ou uma pasta com este caminho.</summary>
        public bool Exists(string path) => Size(path) != null || Guard(path, () => Retry(() => FolderExists(path)));

        /// <summary>Nem todos os servidores FTP indicam o espaço livre. Só aceitar um valor explícito em bytes.</summary>
        public long? FreeBytes(string folder) => Guard(folder, () => Retry<long?>(() =>
        {
            try
            {
                var match = Regex.Match(Command("AVBL " + folder), @"^(?:213|250) ([0-9]+)(?: bytes)?$", RegexOptions.IgnoreCase);
                if (match.Success && long.TryParse(match.Groups[1].Value, out var bytes)) return bytes;
            }
            catch (Refused) { }
            return null;
        }));

        /// <summary>Lê no máximo maxBytes do início do ficheiro; null se não existir.</summary>
        public byte[] ReadHead(string path, int maxBytes) => Guard(path, () => Retry(() =>
        {
            using (var buffer = new MemoryStream())
            {
                try { Receive("RETR " + path, buffer, maxBytes, null); }
                catch (Refused) { return null; }
                return buffer.ToArray();
            }
        }));

        public string ReadText(string path, int maxBytes)
        {
            var bytes = ReadHead(path, maxBytes);
            return bytes == null || bytes.Length == 0 ? null : Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        }

        public void Download(string remotePath, string localPath, Action<long> progress = null)
        {
            var temp = localPath + Unfinished;
            var size = Size(remotePath);
            try
            {
                using (var file = Streams.CreateLocal(temp))
                    Guard(remotePath, () => Retry(() =>
                    {
                        var offset = file.Length;
                        if (offset > 0 && offset < size && Size(remotePath) == size)
                        {
                            try
                            {
                                Receive("RETR " + remotePath, file, long.MaxValue, n => progress?.Invoke(offset + n), offset);
                                if (file.Length == size) return 0;
                            }
                            catch (Refused) { } // Sem REST: volta ao início.
                        }
                        file.SetLength(0);
                        Receive("RETR " + remotePath, file, long.MaxValue, progress);
                        if (size != null && file.Length != size) throw new IOException(T("transferência incompleta ({0} de {1} bytes)", file.Length, size));
                        return 0;
                    }));
                Store.Swap(temp, localPath);
            }
            finally { File.Delete(temp); }
        }

        // ---- escrita ----------------------------------------------------------

        /// <summary>
        /// Envia um ficheiro e confirma que chegou com o tamanho certo. Só no fim fica com o nome definitivo:
        /// um envio interrompido não estraga o que já lá está nem passa por um ficheiro completo.
        /// </summary>
        public void Upload(string localPath, string remotePath, Action<long, long> progress = null, bool resume = false)
        {
            var temp = remotePath + Unfinished;
            try
            {
                Send(localPath, temp, remotePath, progress, resume);
                Replace(temp, remotePath);
            }
            catch
            {
                // Cancelado, disco cheio ou ligação perdida: o que lá ficou só ocupava espaço.
                Disconnect();
                try { Delete(temp); }
                catch (Ps5Exception) { }
                throw;
            }
        }

        void Send(string localPath, string temp, string remotePath, Action<long, long> progress, bool resume)
        {
            long length;
            using (var file = Streams.OpenLocal(localPath))
            {
                length = file.Length;
                void SendFrom(long offset) => Guard(remotePath, () =>
                {
                    using (var data = OpenData("STOR " + temp, offset))
                    {
                        file.Position = offset;
                        data.SendTimeout = SlowTimeout;
                        try
                        {
                            Streams.Copy(file, data.GetStream(), done => progress?.Invoke(offset + done, length));
                            data.Client.Shutdown(SocketShutdown.Send);
                        }
                        catch (Exception e) when (IsConnectionError(e))
                        {
                            // Se foi o servidor a parar o envio, a resposta diz porquê (ex.: disco cheio).
                            data.Close();
                            ReadReply();
                            throw;
                        }
                    }
                    FinishTransfer();
                    return 0;
                });
                try { SendFrom(0); }
                catch (Ps5Exception e) when (resume && file.Position > 0 && IsConnectionError(e.InnerException))
                {
                    // Nunca retomar uma parte de uma sessão anterior nem repetir a troca do ficheiro final.
                    var offset = Size(temp);
                    if (offset == null || offset <= 0 || offset > file.Position || offset >= length) throw;
                    progress?.Invoke(offset.Value, length);
                    SendFrom(offset.Value);
                }
            }
            var arrived = Size(temp);
            if (arrived != length)
                throw new Ps5Exception(T("O envio de {0} não ficou completo: chegaram {1} de {2} bytes.", remotePath, arrived ?? 0, length));
        }

        /// <summary>Põe o ficheiro acabado de enviar no lugar do antigo, se houver.</summary>
        void Replace(string from, string to) => Guard(to, () =>
        {
            try { return Rename(from, to); }
            catch (Refused reason)
            {
                // Há discos que não deixam pôr um ficheiro por cima de outro: o antigo muda de nome e só é apagado com o novo no lugar dele.
                var old = $"{to}.{DateTime.Now.Ticks}.old";
                try
                {
                    try { Rename(to, old); }
                    catch (Refused) { throw reason; }
                    Rename(from, to);
                    return Command("DELE " + old);
                }
                catch (Exception e) when (e != reason && (e is Refused || IsConnectionError(e)))
                {
                    if (!(e is Refused)) Disconnect();
                    if (PutBack(old, to)) throw;
                    throw new Ps5Exception(T("A troca de {0} ficou a meio. O ficheiro antigo não se perdeu, mas pode ter ficado com o nome «{1}».", to, RemotePath.Name(old)), e);
                }
            }
        });

        /// <summary>Depois de uma troca interrompida: o antigo volta ao lugar ou, se o novo já lá estiver, sai. false se não foi possível.</summary>
        bool PutBack(string old, string to)
        {
            try
            {
                if (Exists(to)) return TryDelete(old) || Size(old) == null;
                Guard(to, () => Rename(old, to));
                return true;
            }
            catch (Ps5Exception) { return false; }
        }

        string Rename(string from, string to)
        {
            Command("RNFR " + from);
            return Command("RNTO " + to);
        }

        /// <summary>Muda o nome ou a pasta. Nunca passa por cima do que já lá está: a consola fá-lo-ia sem avisar.</summary>
        public void Move(string from, string to)
        {
            RemotePath.RequireFree(from);
            // Num USB, «a.pkg» e «A.pkg» são o mesmo ficheiro: para mudar só as maiúsculas, o que conta é o nome exato.
            var sameName = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
            if (sameName ? List(RemotePath.Parent(to)).Any(i => i.Name == RemotePath.Name(to)) : Exists(to)) throw AlreadyThere(to);
            Guard(from, () =>
            {
                try { return Rename(from, to); }
                catch (Refused e) when (RemotePath.Disk(from) != RemotePath.Disk(to))
                {
                    throw new Ps5Exception(T("A PS5 não consegue mover «{0}» para outro disco. Descarrega-o para o PC e depois envia-o para esse disco.", RemotePath.Name(from)), e);
                }
            });
        }

        static Ps5Exception AlreadyThere(string path) => new Ps5Exception(T("Já existe «{0}» em {1}.", RemotePath.Name(path), RemotePath.Parent(path)));

        /// <summary>Cria uma pasta nova; falha se o nome já estiver ocupado.</summary>
        public void CreateFolder(string path)
        {
            if (Exists(path)) throw AlreadyThere(path);
            MakeFolder(path);
        }

        /// <summary>Cria a pasta; se já existir, serve na mesma.</summary>
        public void MakeFolder(string path) => Guard(path, () =>
        {
            try { return Command("MKD " + path); }
            catch (Refused) when (FolderExists(path)) { return ""; }
        });

        public void EnsureFolder(string path)
        {
            var current = "";
            foreach (var part in path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var folder = current += "/" + part;
                if (!Guard(folder, () => FolderExists(folder))) MakeFolder(folder);
            }
        }

        public void Delete(string path) => Guard(path, () => Command("DELE " + path));

        /// <summary>false se a consola recusar, como faz com uma pasta que tenha alguma coisa dentro.</summary>
        public bool TryDelete(string path) => Guard(path, () =>
        {
            try { Command("DELE " + path); return true; }
            catch (Refused) { return false; }
        });

        /// <summary>
        /// Apaga uma pasta vazia ou uma ligação; false se for mesmo uma pasta com alguma coisa dentro. Uma ligação ou uma montagem parece
        /// uma pasta normal, mas o que se vê lá dentro é o original: se a consola não a deixar apagar, não se toca em mais nada.
        /// </summary>
        public bool TryDeleteFolder(string path) => Guard(path, () =>
        {
            try { Command("RMD " + path); return true; }
            catch (Refused e) when (e.Message.IndexOf("not empty", StringComparison.OrdinalIgnoreCase) >= 0) { return false; }
            catch (Refused) { Command("DELE " + path); return true; }
        });

        /// <summary>Só apaga uma pasta vazia.</summary>
        public void DeleteFolder(string path) => Guard(path, () => Command("RMD " + path));

        bool FolderExists(string path)
        {
            try { Command("CWD " + path); return true; }
            catch (Refused) { return false; }
        }

        // ---- protocolo ----------------------------------------------------------

        void Connect()
        {
            Disconnect();
            try
            {
                _control = OpenSocket(_host, _port, _timeout);
                _reader = new StreamReader(_control.GetStream(), new UTF8Encoding(false));
                ReadReply();
                // Alguns servidores recusam «anonymous@» e só aceitam palavra-passe vazia.
                var anonymous = _password == "" && _user.Equals("anonymous", StringComparison.OrdinalIgnoreCase);
                try { Login(anonymous ? "anonymous@" : _password); }
                catch (Refused) when (anonymous) { Login(""); }
                Command("TYPE I");
                if (_originals) Convert(false);
            }
            catch (Exception e)
            {
                Disconnect();
                // Ps5Exception logo aqui: uma recusa do login nunca pode passar por «o ficheiro não existe».
                if (e is Refused) throw new Ps5Exception(T("O FTP recusou o início de sessão ({0}). Confirma o utilizador e a palavra-passe.", e.Message));
                if (IsConnectionError(e)) throw new Ps5Exception(T("Não foi possível ligar por FTP a {0}:{1}: {2}.", _host, _port, Http.Explain(e)), e);
                throw;
            }
        }

        void Login(string password)
        {
            if (Command("USER " + _user).StartsWith("3")) Command("PASS " + password);
        }

        void Disconnect()
        {
            _reader?.Dispose();
            _control?.Dispose();
            _reader = null;
            _control = null;
        }

        string Command(string line)
        {
            if (line.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0) throw new Ps5Exception(T("O texto tem caracteres que o FTP não aceita."));
            if (_control == null) Connect();
            var bytes = Encoding.UTF8.GetBytes(line + "\r\n");
            _control.GetStream().Write(bytes, 0, bytes.Length);
            return ReadReply();
        }

        string ReadReply()
        {
            var line = ReadLine();
            if (!Regex.IsMatch(line, @"^[1-5]\d\d")) throw new IOException(T("o servidor não respondeu como FTP"));
            if (line.Length > 3 && line[3] == '-')
            {
                var end = line.Substring(0, 3) + " ";
                while (!line.StartsWith(end, StringComparison.Ordinal)) line = ReadLine();
            }
            // 421, 425 e 426 são falhas da ligação, não uma resposta sobre o ficheiro.
            if (Regex.IsMatch(line, "^42[156]")) throw new IOException(line);
            if (line[0] >= '4') throw new Refused(line);
            return line;
        }

        string ReadLine() => _reader.ReadLine() ?? throw new IOException(T("a consola fechou a ligação"));

        TcpClient OpenData(string command, long offset = 0)
        {
            var match = Regex.Match(Command("PASV"), "(?:[0-9]{1,3},){4}([0-9]{1,3}),([0-9]{1,3})");
            var port = match.Success ? int.Parse(match.Groups[1].Value) * 256 + int.Parse(match.Groups[2].Value) : 0;
            if (port < 1 || port > 65535) throw new IOException(T("resposta PASV inválida"));
            // Usa sempre o IP da ligação principal: o endereço anunciado pode estar errado.
            var data = OpenSocket(_host, port, _timeout);
            try
            {
                if (offset > 0 && !Command("REST " + offset.ToString(CultureInfo.InvariantCulture)).StartsWith("350", StringComparison.Ordinal))
                    throw new Refused("502 REST");
                Command(command);
            }
            catch { data.Dispose(); throw; }
            return data;
        }

        void Receive(string command, Stream output, long limit, Action<long> progress, long offset = 0)
        {
            var complete = false;
            using (var data = OpenData(command, offset))
            {
                var stream = data.GetStream();
                var buffer = new byte[128 * 1024];
                long total = 0;
                while (total < limit)
                {
                    var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, limit - total));
                    if (read == 0) { complete = true; break; }
                    output.Write(buffer, 0, read);
                    total += read;
                    progress?.Invoke(total);
                }
            }
            if (complete) FinishTransfer();
            else Disconnect(); // Parou a meio de propósito; a próxima operação volta a ligar.
        }

        void FinishTransfer()
        {
            _control.ReceiveTimeout = SlowTimeout;
            try { ReadReply(); }
            finally { _control.ReceiveTimeout = _timeout; }
        }

        List<string> ReadLines(string command)
        {
            using (var buffer = new MemoryStream())
            {
                Receive(command, buffer, long.MaxValue, null);
                return Encoding.UTF8.GetString(buffer.ToArray()).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            }
        }

        internal static TcpClient OpenSocket(string host, int port, int timeout)
        {
            var client = new TcpClient { ReceiveTimeout = timeout, SendTimeout = timeout };
            try
            {
                if (!client.ConnectAsync(host, port).Wait(timeout)) throw new IOException(T("não houve resposta a tempo"));
                return client;
            }
            catch (AggregateException e) { client.Dispose(); throw new IOException(T("não foi possível ligar"), e.InnerException); }
            catch { client.Dispose(); throw; }
        }

        T Retry<T>(Func<T> read)
        {
            try { return read(); }
            catch (Exception e) when (IsConnectionError(e)) { Connect(); return read(); }
        }

        /// <summary>InvalidOperationException: o TcpClient usa-a quando o outro lado já fechou.</summary>
        static bool IsConnectionError(Exception e) => Http.IsNetworkError(e) || e is InvalidOperationException;

        /// <summary>Troca as falhas técnicas por uma mensagem compreensível. path: o ficheiro ou a pasta do pedido.</summary>
        T Guard<T>(string path, Func<T> operation)
        {
            try { return operation(); }
            catch (Refused e)
            {
                throw new Ps5Exception(e.Message.IndexOf("No such file", StringComparison.OrdinalIgnoreCase) >= 0
                    ? Lang.T("{0} não existe na PS5.", path) : Lang.T("A PS5 recusou o pedido para {0} ({1}).", path, e.Message), e);
            }
            catch (Exception e) when (IsConnectionError(e))
            {
                Disconnect();
                throw new Ps5Exception(Lang.T("A ligação à PS5 falhou em {0}: {1}.", path, Http.Explain(e)), e);
            }
        }

        // ---- listagens ------------------------------------------------------------

        static RemoteItem ParseMlsd(string line)
        {
            var split = line.IndexOf(' ');
            if (split < 0) return null;
            var facts = line.Substring(0, split).ToLowerInvariant();
            var size = Regex.Match(facts, @"size=(\d+)");
            var modified = DateTime.TryParseExact(Regex.Match(facts, @"modify=(\d{14})").Groups[1].Value, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when);
            return new RemoteItem
            {
                Name = line.Substring(split + 1),
                IsFolder = Regex.IsMatch(facts, @"type=[cp]?dir"),
                Size = size.Success && long.TryParse(size.Groups[1].Value, out var bytes) ? bytes : 0,
                Modified = modified ? when : (DateTime?)null,
            };
        }

        static RemoteItem ParseList(string line)
        {
            var m = Regex.Match(line, @"^([\-dlbcps]\S{9,})\s+\S+\s+\S+\s+\S+\s+([0-9]{1,18})\s+(\S+\s+\S+\s+\S+) (.+)$");
            if (!m.Success) return null;
            var name = m.Groups[4].Value;
            if (line[0] == 'l' && name.Contains(" -> ")) name = name.Substring(0, name.IndexOf(" -> ", StringComparison.Ordinal));
            return new RemoteItem { Name = name, IsFolder = line[0] == 'd', Size = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), Modified = ListDate(m.Groups[3].Value) };
        }

        /// <summary>«Dec 27 12:00» ou «Dec 27 2025». Sem ano, é a última vez que essa data passou.</summary>
        static DateTime? ListDate(string text)
        {
            if (!DateTime.TryParseExact(Regex.Replace(text, @"\s+", " "), new[] { "MMM d HH:mm", "MMM d yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)) return null;
            return when > DateTime.Now.AddDays(1) ? when.AddYears(-1) : when;
        }
    }
}
