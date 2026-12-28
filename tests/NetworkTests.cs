using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    /// <summary>Envia bytes fixos; com waitForRequest só responde depois de ler o pedido, e fecha a seguir.</summary>
    sealed class RawServer : LocalServer
    {
        readonly byte[] _reply;
        readonly bool _waitForRequest;

        public RawServer(byte[] reply, bool waitForRequest) : base(0)
        {
            _reply = reply;
            _waitForRequest = waitForRequest;
            Start();
        }

        public int Port => ListeningPort;

        protected override void Serve(TcpClient client)
        {
            var stream = client.GetStream();
            var buffer = new byte[4096];
            if (_waitForRequest) stream.Read(buffer, 0, buffer.Length);
            stream.Write(_reply, 0, _reply.Length);
            while (!_waitForRequest && stream.Read(buffer, 0, buffer.Length) > 0) { }
        }
    }

    class FtpTests
    {
        static FakePs5 NewPs5() => new FakePs5(Path.Combine(Program.TempFolder, "ps5"));
        static FtpClient Connect(FakePs5 ps5) => new FtpClient("127.0.0.1", ps5.FtpPort, timeout: 2000);
        static string LocalFile(string name, byte[] content)
        {
            var path = Path.Combine(Program.TempFolder, name);
            File.WriteAllBytes(path, content);
            return path;
        }
        static byte[] RandomBytes(int count)
        {
            var bytes = new byte[count];
            new Random(5).NextBytes(bytes);
            return bytes;
        }
        static int Count(FakePs5 ps5, string verb) => ps5.Commands.Count(c => c.StartsWith(verb));
        /// <summary>Corta a ligação só na primeira vez que o comando aparece.</summary>
        static Func<string, bool> Once(string command)
        {
            var left = 1;
            return line => line.StartsWith(command) && Interlocked.Decrement(ref left) == 0;
        }
        static void AllClosed(LocalServer server) => Check.True(SpinWait.SpinUntil(() => server.Active == 0, 2000), "todas as ligações fechadas");

        public void LoginFallsBackToEmptyPassword()
        {
            using (var ps5 = NewPs5())
            {
                ps5.RefuseAnonymousPassword = true;
                ps5.Put("/data/a.txt", "olá");
                using (var ftp = Connect(ps5)) Check.Equal("olá", ftp.ReadText("/data/a.txt", 100));
                Check.True(ps5.Commands.Contains("PASS anonymous@") && ps5.Commands.Contains("PASS "), "tentou as duas palavras-passe");
                AllClosed(ps5);
            }
        }

        public void RefusedLoginIsClearAndLeavesNothingOpen()
        {
            using (var ps5 = NewPs5())
            {
                ps5.ReplyInstead = line => line.StartsWith("PASS") ? "530 Login incorrect" : null;
                Check.Fails("recusou o início de sessão", () => Connect(ps5));
                Check.Fails("caracteres", () => new FtpClient("127.0.0.1", ps5.FtpPort, "eu", "a\r\nDELE /x"));
                AllClosed(ps5);
            }
        }

        /// <summary>Se a religação for recusada, não se pode concluir que o ficheiro não existe.</summary>
        public void RefusedReconnectIsNotAMissingFile()
        {
            using (var ps5 = NewPs5())
            {
                ps5.Put("/data/a.txt", "x");
                using (var ftp = Connect(ps5))
                {
                    ps5.FailCommand = Once("RETR");
                    ps5.ReplyInstead = line => line.StartsWith("PASS") ? "530 Too many users" : null;
                    Check.Fails("recusou o início de sessão", () => ftp.ReadHead("/data/a.txt", 10));
                    Check.Fails("recusou o início de sessão", () => ftp.ReadHead("/data/a.txt", 10));
                    Check.Fails("recusou o início de sessão", () => ftp.ListOrEmpty("/data"));
                }
            }
        }

        public void ListsWithMlsdAndWithList()
        {
            using (var ps5 = NewPs5())
            {
                ps5.Put("/data/Tradução final.txt", "12345");
                ps5.Put("/data/Ação e Água/x.bin", "x");
                foreach (var unsupported in new[] { false, true })
                {
                    ps5.MlsdUnsupported = unsupported;
                    using (var ftp = Connect(ps5))
                    {
                        var items = ftp.List("/data");
                        Check.Equal("Ação e Água|Tradução final.txt", string.Join("|", items.Select(i => i.Name)));
                        Check.True(items[0].IsFolder && !items[1].IsFolder, "pastas primeiro");
                        Check.Equal(5L, items[1].Size);
                        Check.Equal("12345", ftp.ReadText("/data/Tradução final.txt", 100));
                        Check.Equal("x", ftp.ListOrEmpty("/data/Ação e Água").Single().Name.Substring(0, 1));
                    }
                }
            }
        }

        public void EmptyFolderIsNotAMissingFolder()
        {
            using (var ps5 = NewPs5())
            using (var ftp = Connect(ps5))
            {
                Directory.CreateDirectory(Path.Combine(ps5.Root, "vazia"));
                Check.Equal(0, ftp.List("/vazia").Count);
                Check.Fails("/nada não existe na PS5", () => ftp.List("/nada"));
                Check.Equal(0, ftp.ListOrEmpty("/nada").Count);
            }
        }

        public void MissingFile()
        {
            using (var ps5 = NewPs5())
            using (var ftp = Connect(ps5))
            {
                Check.True(ftp.ReadHead("/data/x", 10) == null, "ReadHead null");
                Check.True(ftp.ReadText("/data/x", 10) == null, "ReadText null");
                Check.Equal(null, ftp.Size("/data/x"));
                var destination = Path.Combine(Program.TempFolder, "x");
                Check.Fails("/data/x não existe na PS5", () => ftp.Download("/data/x", destination));
                Check.Equal(0, Directory.GetFiles(Program.TempFolder).Length, "ficheiros deixados no PC");
                Check.Equal(1, ps5.Connections, "uma recusa não obriga a religar;");
            }
        }

        public void SizeWithoutServerSupport()
        {
            using (var ps5 = NewPs5())
            using (var ftp = Connect(ps5))
            {
                ps5.ReplyInstead = line => line.StartsWith("SIZE") ? "502 Command not implemented" : null;
                ps5.Put("/data/a.bin", new byte[77]);
                ps5.Put("/raiz.bin", new byte[7]);
                Check.Equal(77L, ftp.Size("/data/a.bin"));
                Check.Equal(7L, ftp.Size("/raiz.bin"));
                Check.Equal(null, ftp.Size("/data/b.bin"));
                Check.Equal(null, ftp.Size("/nada/b.bin"));
                ftp.Upload(LocalFile("c.bin", new byte[9]), "/data/c.bin");
            }
        }

        public void ReadsOnlyTheHeadOfABigFile()
        {
            using (var ps5 = NewPs5())
            {
                var content = RandomBytes(5000000);
                ps5.Put("/data/grande.log", content);
                using (var ftp = Connect(ps5))
                {
                    Check.True(ftp.ReadHead("/data/grande.log", 65536).SequenceEqual(content.Take(65536)), "início do ficheiro");
                    Check.Equal(5000000L, ftp.Size("/data/grande.log"));
                    Check.Equal(1, ftp.List("/data").Count);
                }
                AllClosed(ps5);
            }
        }

        public void ReadReconnectsOnceWhenCut()
        {
            using (var ps5 = NewPs5())
            using (var ftp = Connect(ps5))
            {
                var content = RandomBytes(300000);
                var destination = Path.Combine(Program.TempFolder, "copia.bin");
                ps5.Put("/data/a.bin", content);

                ps5.FailCommand = Once("RETR");
                Check.True(ftp.ReadHead("/data/a.bin", 1000000).SequenceEqual(content), "leitura completa depois de religar");
                ps5.FailCommand = Once("RETR");
                ftp.Download("/data/a.bin", destination);
                Check.True(File.ReadAllBytes(destination).SequenceEqual(content), "descarga completa depois de religar");
                    Check.True(ps5.Commands.Contains("REST 150000"), "retoma na posição em que a descarga foi interrompida");
                ps5.FailCommand = Once("MLSD");
                Check.Equal(1, ftp.List("/data").Count);
                ps5.FailCommand = Once("SIZE");
                Check.Equal(300000L, ftp.Size("/data/a.bin"));
                Check.Equal(5, ps5.Connections);

                ps5.FailCommand = line => line.StartsWith("RETR");
                Check.Fails("ligação à PS5 falhou em /data/a.bin", () => ftp.ReadHead("/data/a.bin", 1000000));
                Check.Fails("ligação à PS5 falhou em", () => ftp.Download("/data/a.bin", destination));
                Check.True(File.ReadAllBytes(destination).SequenceEqual(content), "uma descarga falhada não estraga a anterior");
                Check.True(!File.Exists(destination + ".sids.part"), "sem restos");
            }
        }

        /// <summary>426: o servidor avisa que a transferência abortou, mas mantém a ligação.</summary>
        public void AbortedTransferIsNotAMissingFile()
        {
            using (var ps5 = NewPs5())
            using (var ftp = Connect(ps5))
            {
                ps5.ReplyInstead = line => line.StartsWith("RETR") ? "426 Transfer aborted" : null;
                Check.Fails("426", () => ftp.ReadHead("/data/a.txt", 10));
            }
        }

        public void UploadConfirmsTheSize()
        {
            using (var ps5 = NewPs5())
            using (var ftp = Connect(ps5))
            {
                var content = RandomBytes(700000);
                var file = LocalFile("a.bin", content);
                ftp.EnsureFolder("/data/nova pasta/ação");
                var steps = new List<long>();
                ftp.Upload(file, "/data/nova pasta/ação/a.bin", (done, total) => { Check.Equal(700000L, total); steps.Add(done); });
                Check.True(ps5.Get("/data/nova pasta/ação/a.bin").SequenceEqual(content), "conteúdo igual");
                Check.Equal(700000L, steps.Last());
                ftp.EnsureFolder("/data/nova pasta/ação");
                Check.Equal(3, Count(ps5, "MKD"), "só cria as pastas que faltam;");

                ps5.ReplyInstead = line => line.StartsWith("SIZE") ? "213 5" : null;
                Check.Fails("chegaram 5 de 700000 bytes", () => ftp.Upload(file, "/data/b.bin"));
                ps5.ReplyInstead = null;
                Check.Fails("Não consegui abrir", () => ftp.Upload(file + ".nada", "/data/b.bin"));
                Check.Equal("nova pasta", string.Join(" ", ftp.List("/data").Select(i => i.Name)), "um envio incompleto não deixa nada;");
            }
        }

        /// <summary>O ficheiro que já está na consola só é trocado quando o novo lá está inteiro.</summary>
        public void AFailedUploadKeepsTheOldFile()
        {
            using (var ps5 = NewPs5())
            using (var ftp = Connect(ps5))
            {
                var file = LocalFile("a.bin", RandomBytes(3000000));
                ps5.Put("/data/a.bin", "antigo");
                void KeepsTheOldOne(string what)
                {
                    ps5.FailCommand = null;
                    ps5.ReplyInstead = null;
                    ps5.FreeSpace = long.MaxValue;
                    Check.Equal("antigo", ftp.ReadText("/data/a.bin", 100), what);
                    Check.Equal("a.bin", string.Join(" ", ftp.List("/data").Select(i => i.Name)), what + ": sem restos;");
                }

                ps5.FailCommand = Once("STOR");
                Check.Fails("ligação à PS5 falhou em /data/a.bin", () => ftp.Upload(file, "/data/a.bin"));
                KeepsTheOldOne("ligação cortada");
                ps5.FreeSpace = 50000;
                Check.Fails("552 Disk full", () => ftp.Upload(file, "/data/a.bin"));
                KeepsTheOldOne("disco cheio");
                try { ftp.Upload(file, "/data/a.bin", (done, total) => throw new OperationCanceledException()); }
                catch (OperationCanceledException) { }
                KeepsTheOldOne("cancelado");
                ps5.ReplyInstead = line => line.StartsWith("RNTO") ? "550 Permission denied" : null;
                Check.Fails("recusou o pedido para /data/a.bin (550 Permission denied)", () => ftp.Upload(file, "/data/a.bin"));
                KeepsTheOldOne("sem permissão para trocar");

                ftp.Upload(file, "/data/a.bin");
                Check.True(ps5.Get("/data/a.bin").SequenceEqual(File.ReadAllBytes(file)), "o novo substitui o antigo");
            }
        }

        /// <summary>Num disco exFAT, por exemplo, o nome tem de estar livre antes de se mudar o nome do ficheiro novo.</summary>
        public void SwapsTheFileWhenTheNameHasToBeFree()
        {
            using (var ps5 = NewPs5())
            using (var ftp = Connect(ps5))
            {
                ps5.Put("/mnt/usb0/a.bin", "antigo");
                ps5.ReplyInstead = line => line == "RNTO /mnt/usb0/a.bin" && ps5.Get("/mnt/usb0/a.bin") != null ? "550 File exists" : null;
                ftp.Upload(LocalFile("a.bin", RandomBytes(5000)), "/mnt/usb0/a.bin");
                Check.Equal(5000, ps5.Get("/mnt/usb0/a.bin").Length, "ficheiro novo;");
                Check.Equal(1, ftp.List("/mnt/usb0").Count, "sem restos;");
            }
        }

        public void ManagedTransfersResumeWithRest()
        {
            using (var ps5 = NewPs5())
            using (var ftp = Connect(ps5))
            {
                var content = RandomBytes(400000);
                var file = LocalFile("a.bin", content);
                ps5.Put("/data/a.bin", "antes");
                ps5.FailCommand = Once("STOR");
                ftp.Upload(file, "/data/a.bin", resume: true);
                Check.True(ps5.Commands.Any(c => c.StartsWith("REST ")), "retoma o temporário");
                Check.True(ps5.Get("/data/a.bin").SequenceEqual(content), "envio integral");
                ps5.ReplyInstead = line => line.StartsWith("REST ") ? "502 Not implemented" : null;
                ps5.FailCommand = Once("RETR");
                var copy = Path.Combine(Program.TempFolder, "copy.bin");
                ftp.Download("/data/a.bin", copy);
                Check.True(File.ReadAllBytes(copy).SequenceEqual(content), "sem REST volta ao início");
                ps5.Put("/data/a.bin", "antes");
                ps5.FailCommand = Once("STOR");
                Check.Fails("502", () => ftp.Upload(file, "/data/a.bin", resume: true));
                Check.Equal("antes", ps5.Text("/data/a.bin"));
            }
        }

        public void UploadIsNeverRepeated()
        {
            using (var ps5 = NewPs5())
            using (var ftp = Connect(ps5))
            {
                ps5.Put("/data/x.txt", "x");
                ps5.FailCommand = Once("STOR");
                Check.Fails("ligação à PS5 falhou em /data/a.bin", () => ftp.Upload(LocalFile("a.bin", new byte[3000000]), "/data/a.bin"));
                Check.Equal("STOR /data/a.bin.sids.part", ps5.Commands.Single(c => c.StartsWith("STOR")));
                Check.Equal("x", ftp.ReadText("/data/x.txt", 10), "a ligação recupera na operação seguinte;");
            }
        }

        public void UploadExplainsAFullDisk()
        {
            using (var ps5 = NewPs5())
            using (var ftp = Connect(ps5))
            {
                Directory.CreateDirectory(Path.Combine(ps5.Root, "data"));
                ps5.FreeSpace = 50000;
                Check.Fails("recusou o pedido para /data/a.bin (552 Disk full)", () => ftp.Upload(LocalFile("a.bin", new byte[20000000]), "/data/a.bin"));
            }
        }

        public void RefusesLineBreaksInPaths()
        {
            using (var ps5 = NewPs5())
            using (var ftp = Connect(ps5))
            {
                Check.Fails("caracteres", () => ftp.List("/data\r\nDELE /data/x"));
                Check.Fails("caracteres", () => ftp.ReadHead("/data\nx", 5));
                Check.Fails("caracteres", () => ftp.Upload(LocalFile("a", new byte[1]), "/data/\ra"));
                Check.Fails("caracteres", () => ftp.EnsureFolder("/da\nta"));
                Check.Equal("", string.Join(", ", ps5.Commands.Where(c => !Regex.IsMatch(c, "^(USER|PASS|TYPE|PASV)"))), "nenhum destes pedidos chega à consola;");
            }
        }

        public void PermissionDenied()
        {
            using (var ps5 = NewPs5())
            using (var ftp = Connect(ps5))
            {
                ps5.Put("/system/x", "x");
                ps5.ReplyInstead = line => line.Contains("/system") ? "550 Permission denied" : null;
                Check.Fails("recusou o pedido para /system (550 Permission denied)", () => ftp.List("/system"));
                Check.Fails("recusou o pedido para /system", () => ftp.EnsureFolder("/system/nova"));
                Check.Equal(0, ftp.ListOrEmpty("/system").Count);
                Check.Equal(1, ps5.Connections);
                Check.Fails("recusou o pedido para /system/x", () => ftp.Upload(LocalFile("x", new byte[1]), "/system/x"));
            }
        }

        public void ServerThatIsNotFtp()
        {
            using (var ssh = new RawServer(Encoding.ASCII.GetBytes("SSH-2.0-OpenSSH_9.6\r\n"), false))
            {
                var clock = Stopwatch.StartNew();
                Check.Fails("não respondeu como FTP", () => new FtpClient("127.0.0.1", ssh.Port));
                Check.True(clock.ElapsedMilliseconds < 2000, "reconhece logo");
                AllClosed(ssh);
            }
        }

        public void SilentServerAndClosedPort()
        {
            using (var silent = new FakeListener())
            {
                var clock = Stopwatch.StartNew();
                Check.Fails("não houve resposta a tempo", () => new FtpClient("127.0.0.1", silent.Port, timeout: 300));
                Check.True(clock.ElapsedMilliseconds < 2000, "respeita o tempo limite");
                AllClosed(silent);
            }
            Check.Fails("a porta está fechada", () => new FtpClient("127.0.0.1", NetworkTests.ClosedPort()));
        }
    }

    class NetworkTests
    {
        public static int ClosedPort()
        {
            using (var listener = new FakeListener()) return listener.Port;
        }

        public void OpenPortsAnswersAtOnce()
        {
            using (var a = new FakeListener())
            using (var b = new FakeListener())
            {
                Network.OpenPorts("127.0.0.1", new[] { a.Port });
                var closed = ClosedPort();
                var clock = Stopwatch.StartNew();
                var open = Network.OpenPorts("127.0.0.1", new[] { a.Port, closed, b.Port });
                Check.True(open.SequenceEqual(new[] { a.Port, b.Port }.OrderBy(p => p)), "portas abertas certas");
                Check.Equal(0, Network.OpenPorts("127.0.0.1", new[] { closed }).Count, "porta fechada;");
                Check.True(clock.ElapsedMilliseconds < 1000, $"sem esperas quando tudo responde ({clock.ElapsedMilliseconds} ms)");
            }
        }
    }

    class PayloadTests
    {
        static readonly byte[] Elf = { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1 };

        static string LocalFile(string name, byte[] content)
        {
            var path = Path.Combine(Program.TempFolder, name);
            File.WriteAllBytes(path, content);
            return path;
        }

        /// <summary>Tabela completa: porta escolhida ou texto do erro, por extensão, conteúdo e portas abertas.</summary>
        public void ChoosesThePort()
        {
            var both = new[] { 9020, 9021 };
            int[] loader = { 9020 }, elfldr = { 9021 }, none = { 2121 };
            void Row(string name, bool? isElf, object withBoth, object withElfldr, object withLoader)
            {
                Expect(name, isElf, both, withBoth);
                Expect(name, isElf, elfldr, withElfldr);
                Expect(name, isElf, loader, withLoader);
                Expect(name, isElf, none, "não está a receber payloads");
            }
            Row("kstuff.elf", null, 9021, 9021, 9020);
            Row("kstuff.elf", true, 9021, 9021, 9020);
            Row("kstuff.elf", false, "não é um ficheiro ELF", "não é um ficheiro ELF", "não é um ficheiro ELF");
            Row("etaHEN.BIN", null, 9020, 9021, 9020);
            Row("etaHEN.bin", true, 9020, 9021, 9020);
            Row("etaHEN.bin", false, 9020, "não é um ficheiro ELF", 9020);
            foreach (var name in new[] { "pacote.zip", "pacote.elf.zip", "sem-extensao" })
                foreach (var isElf in new bool?[] { null, true, false })
                    Expect(name, isElf, both, "não é um payload");
        }

        static void Expect(string name, bool? isElf, int[] open, object expected)
        {
            if (expected is string error) Check.Fails(error, () => Payload.ChoosePort(name, isElf, open));
            else Check.Equal((int)expected, Payload.ChoosePort(name, isElf, open), $"{name}, ELF={isElf}, abertas {string.Join("+", open)}");
        }

        public void SendsTheExactBytes()
        {
            var body = Elf.Concat(Enumerable.Range(0, 400000).Select(i => (byte)(i * 7))).ToArray();
            using (var console = new FakeListener())
            {
                Check.Equal(1, Network.OpenPorts("127.0.0.1", new[] { console.Port }).Count, "porta aberta;");
                Payload.Send("127.0.0.1", console.Port, LocalFile("p.elf", body));
                Check.True(console.Received.SequenceEqual(body), "bytes iguais");
                Check.Equal(2, console.Connections, "teste da porta + um só envio;");
            }
        }

        public void RefusesWrongFilesBeforeConnecting()
        {
            using (var console = new FakeListener())
            {
                Check.Fails("não é um ficheiro ELF", () => Payload.Send("127.0.0.1", 9021, LocalFile("falso.elf", new byte[50])));
                Check.Fails("não é um ficheiro ELF", () => Payload.Send("127.0.0.1", 9021, LocalFile("cru.bin", new byte[50])));
                Check.Fails("não é um ficheiro ELF", () => Payload.Send("127.0.0.1", 9021, LocalFile("curto.elf", new byte[2])));
                Check.Fails("não é um ficheiro ELF", () => Payload.Send("127.0.0.1", console.Port, LocalFile("falso.elf", new byte[50])));
                foreach (var wrong in new[] { "<!DOCTYPE html><html>", "\uFEFF\r\n <html>", "PK\u0003\u0004resto" })
                    Check.Fails("página web ou um ZIP", () => Payload.Send("127.0.0.1", console.Port, LocalFile("pagina.bin", Encoding.UTF8.GetBytes(wrong))));
                foreach (var port in new[] { 9020, 9021, console.Port })
                    Check.Fails("não é um payload", () => Payload.Send("127.0.0.1", port, LocalFile("p.zip", Elf)));
                Check.Fails("vazio", () => Payload.Send("127.0.0.1", console.Port, LocalFile("nada.bin", new byte[0])));
                Check.Fails("Não consegui abrir", () => Payload.Send("127.0.0.1", console.Port, Path.Combine(Program.TempFolder, "nada.elf")));
                Check.Equal(0, console.Connections);
            }
        }

        public void ClosedPortIsClear() =>
            Check.Fails("a porta está fechada", () => Payload.Send("127.0.0.1", NetworkTests.ClosedPort(), LocalFile("p.elf", Elf)));

        public void SendsAUri()
        {
            foreach (var uri in new[] { "file:/data/ftpsrv.elf", "https://exemplo.pt/a.elf", "HTTP://exemplo.pt/a.ELF?v=2" })
                using (var console = new FakeListener())
                {
                    Payload.SendUri("127.0.0.1", console.Port, $"  {uri} ");
                    Check.Equal(uri + "\n", Encoding.UTF8.GetString(console.Received));
                }
            foreach (var wrong in new[] { null, "", "ftp://x/a.elf", "/data/a.elf", "file:/data/a.elf\nfile:/data/b.elf", "https://exemplo.pt/a.bin", "https://exemplo.pt/", "file:/data/a b.elf" })
                Check.Fails("Indica o endereço", () => Payload.SendUri("127.0.0.1", 1, wrong));
        }
    }

    class HttpTests
    {
        static byte[] Response(string headers, byte[] body) =>
            Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\n{headers}\r\nConnection: close\r\n\r\n").Concat(body).ToArray();

        static string Url(int port, string path = "/") => $"http://127.0.0.1:{port}{path}";

        public void GetsAndPosts()
        {
            using (var web = new FakeWeb((method, path, body) => (200, $"{method} {path} {body}")))
            {
                Check.Equal("GET /versão ", Uri.UnescapeDataString(Http.GetText(Url(web.Port, "/versão"))));
                Check.Equal("POST /api {\"a\":\"ç\"}", Http.PostJson(Url(web.Port, "/api"), "{\"a\":\"ç\"}", 3000));
            }
        }

        /// <summary>Os erros têm de libertar a ligação: o Windows só permite duas por servidor.</summary>
        public void ErrorsAreExplainedAndDoNotBlock()
        {
            using (var web = new FakeWeb((method, path, body) => path == "/ok" ? (200, "ok") : (409, "{\"error\":\"já existe\"}")))
            {
                for (var i = 0; i < 6; i++)
                    try
                    {
                        Http.PostJson(Url(web.Port, "/mau"), "{}", 3000);
                        throw new Exception("Devia ter falhado.");
                    }
                    catch (WebException e)
                    {
                        Check.Equal("HTTP 409: já existe", Http.Explain(e));
                        Check.Equal(HttpStatusCode.Conflict, ((HttpWebResponse)e.Response).StatusCode);
                    }
                Http.Head(Url(web.Port, "/mau"), out _, out var size);
                Check.Equal(null, size);
                Check.Equal("ok", Http.GetText(Url(web.Port, "/ok"), timeout: 3000));
            }
            using (var web = new FakeWeb((method, path, body) => throw new Exception("falha \"do\" teste")))
                try { Http.GetText(Url(web.Port)); throw new Exception("Devia ter falhado."); }
                catch (WebException e) { Check.Equal("HTTP 500: falha \"do\" teste", Http.Explain(e)); }
            using (var silent = new FakeListener())
                try { Http.GetText(Url(silent.Port), timeout: 300); throw new Exception("Devia ter falhado."); }
                catch (WebException e) { Check.Equal("o servidor não respondeu a tempo", Http.Explain(e)); }
        }

        public void DownloadOnlyReplacesWhenComplete()
        {
            var destination = Path.Combine(Program.TempFolder, "a.elf");
            var body = Enumerable.Range(0, 300000).Select(i => (byte)i).ToArray();
            using (var server = new RawServer(Response("Content-Length: 300000", body), true)) Http.Download(Url(server.Port), destination, null);
            Check.True(File.ReadAllBytes(destination).SequenceEqual(body), "conteúdo igual");

            using (var server = new RawServer(Response("Content-Length: 300000", new byte[1000]), true))
                try { Http.Download(Url(server.Port), destination, null); throw new Exception("Devia ter falhado."); }
                catch (Exception e) when (Http.IsNetworkError(e)) { }
            using (var server = new RawServer(Response("Content-Type: text/html; charset=utf-8", Encoding.UTF8.GetBytes("<html>Inicia sessão no Wi-Fi</html>")), true))
                try { Http.Download(Url(server.Port), destination, null); throw new Exception("Devia ter falhado."); }
                catch (IOException e) { Check.Equal("o servidor enviou uma página em vez do ficheiro", Http.Explain(e)); }
            Check.True(File.ReadAllBytes(destination).SequenceEqual(body), "o ficheiro anterior fica intacto");
            Check.Equal(1, Directory.GetFiles(Program.TempFolder).Length, "sem restos;");
        }

        /// <summary>Um ficheiro preso por outro programa não é uma falha da ligação.</summary>
        public void ALockedFileIsNotANetworkError()
        {
            var destination = Path.Combine(Program.TempFolder, "a.elf");
            File.WriteAllText(destination, "x");
            using (File.OpenRead(destination))
            using (var server = new RawServer(Response("Content-Length: 5", new byte[5]), true))
                try { Http.Download(Url(server.Port), destination, null); throw new Exception("Devia ter falhado."); }
                catch (IOException e) { Check.True(Streams.IsLocalError(e) && !Http.IsNetworkError(e), "é um erro do PC: " + e.Message); }
        }

        /// <summary>O tempo limite do Windows recomeça a cada byte: um servidor a pingar prendia a app.</summary>
        public void ASlowDripIsCutOff()
        {
            using (var server = new DripServer())
            {
                var clock = Stopwatch.StartNew();
                try { Http.GetText(Url(server.Port), timeout: 400); throw new Exception("Devia ter falhado."); }
                catch (Exception e) when (Http.IsNetworkError(e)) { }
                Check.True(clock.ElapsedMilliseconds < 4000, $"desiste ({clock.ElapsedMilliseconds} ms)");
            }
        }

        sealed class DripServer : LocalServer
        {
            public DripServer() : base(0) { Start(); }
            public int Port => ListeningPort;

            protected override void Serve(TcpClient client)
            {
                var stream = client.GetStream();
                stream.Read(new byte[4096], 0, 4096);
                var head = Response("Content-Length: 1000", new byte[0]);
                stream.Write(head, 0, head.Length);
                for (var i = 0; i < 1000; i++) { stream.WriteByte((byte)'x'); Thread.Sleep(50); }
            }
        }

        public void DownloadsCompressedContent()
        {
            var destination = Path.Combine(Program.TempFolder, "a.txt");
            var packed = new MemoryStream();
            using (var gzip = new GZipStream(packed, CompressionMode.Compress)) gzip.Write(new byte[50000], 0, 50000);
            using (var server = new RawServer(Response($"Content-Encoding: gzip\r\nContent-Length: {packed.ToArray().Length}", packed.ToArray()), true))
                Http.Download(Url(server.Port), destination, null);
            Check.Equal(50000L, new FileInfo(destination).Length);
        }

        public void HeadReadsNameAndSize()
        {
            using (var server = new RawServer(Response("Content-Length: 1234\r\nContent-Disposition: attachment; filename=\"PS5_ITEM00001_v1.14.pkg\"", new byte[0]), true))
            {
                Http.Head(Url(server.Port), out var name, out var size);
                Check.Equal("PS5_ITEM00001_v1.14.pkg", name);
                Check.Equal(1234L, size);
            }
        }
    }
}
