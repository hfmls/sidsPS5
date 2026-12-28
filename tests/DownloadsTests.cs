using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    class DownloadsTests
    {
        static readonly Tool Kstuff = new Tool { Id = "kstuff-ng" };

        public void ZipUpdateKeepsThePreviousDownload()
        {
            var store = new Store(Program.TempFolder);
            var tool = new Session(store).Overview.Find("orion").Tool;
            using (var server = new FileServer(InstallerTests.AppZip()))
            {
                var asset = new Asset { Name = "PPSA99062.zip", Url = server.Url };
                var path = Downloads.Get(store, tool, new Release { Tag = "v1", Assets = { asset } }, asset, null);
                Check.Equal(null, Downloads.PreviousZip(store, tool));
                var first = Convert.ToBase64String(File.ReadAllBytes(path));
                Downloads.Get(store, tool, new Release { Tag = "v2", Assets = { asset } }, asset, null);
                Check.Equal(first, Convert.ToBase64String(File.ReadAllBytes(Downloads.PreviousZip(store, tool))));
                using (var bad = new FileServer("x"))
                {
                    asset.Url = bad.Url;
                    Check.Fails("ZIP", () => Downloads.Get(store, tool, new Release { Tag = "v3", Assets = { asset } }, asset, null));
                    Check.Equal(path, Downloads.Find(store, tool, new Release { Tag = "v2" }, asset));
                }
            }
        }

        public void DownloadsOnceForEachVersion()
        {
            var store = new Store(Program.TempFolder);
            using (var server = new FileServer("conteudo"))
            {
                var asset = new Asset { Name = "kstuff.elf", Url = server.Url };
                var v1 = new Release { Tag = "v1", Assets = { asset } };
                var v2 = new Release { Tag = "v2", Assets = { asset } };
                Check.Equal(null, Downloads.Find(store, Kstuff, v1, asset));

                var path = Downloads.Get(store, Kstuff, v1, asset, null);
                Check.Equal("conteudo", File.ReadAllText(path));
                Check.Equal(path, Downloads.Find(store, Kstuff, v1, asset));
                Check.Equal(path, Downloads.Get(store, Kstuff, v1, asset, null));
                Check.Equal(1, server.Requests);

                // O nome é o mesmo em todas as versões: o ficheiro antigo não pode passar pelo novo.
                Check.Equal(null, Downloads.Find(store, Kstuff, v2, asset));
                Downloads.Get(store, Kstuff, v2, asset, null);
                Check.Equal(2, server.Requests);
                Check.Equal(null, Downloads.Find(store, Kstuff, v1, asset));
            }
        }

        public void EachFileKeepsItsOwnVersion()
        {
            var store = new Store(Program.TempFolder);
            using (var server = new FileServer("x"))
            {
                var elf = new Asset { Name = "a.elf", Url = server.Url };
                var zip = new Asset { Name = "a.zip", Url = server.Url };
                var v2 = new Release { Tag = "v2" };
                Downloads.Get(store, Kstuff, new Release { Tag = "v1" }, elf, null);
                Downloads.Get(store, Kstuff, v2, zip, null);
                Check.Equal(null, Downloads.Find(store, Kstuff, v2, elf));
                Check.True(Downloads.Find(store, Kstuff, v2, zip) != null, "o zip é da v2");
            }
        }

        public void IgnoresFilesThatCannotBeTrusted()
        {
            var store = new Store(Program.TempFolder);
            var folder = Path.Combine(store.Downloads, Kstuff.Id);
            var file = Path.Combine(folder, "a.elf");
            var versions = Path.Combine(folder, ".versions.json");
            var asset = new Asset { Name = "a.elf" };
            var v1 = new Release { Tag = "v1" };
            Directory.CreateDirectory(folder);
            File.WriteAllText(file, "1234");
            Check.Equal(null, Downloads.Find(store, Kstuff, v1, asset), "versão desconhecida");
            File.WriteAllText(versions, "{\"a.elf\": \"v1\"}");
            Check.Equal(file, Downloads.Find(store, Kstuff, v1, asset));
            Check.Equal(null, Downloads.Find(store, Kstuff, v1, new Asset { Name = "a.elf", Size = 5 }), "outro tamanho");
            Check.Equal(null, Downloads.Find(store, Kstuff, null, asset));
            Check.Equal(null, Downloads.Find(store, Kstuff, v1, null));
            Check.Equal(null, Downloads.Find(store, Kstuff, new Release { Error = "sem ligação" }, asset));
            File.WriteAllText(versions, "{estragado");
            Check.Equal(null, Downloads.Find(store, Kstuff, v1, asset), "registo danificado");
            File.WriteAllText(versions, "{\"a.elf\": \"v1\"}");
            File.WriteAllText(file, "");
            Check.Equal(null, Downloads.Find(store, Kstuff, v1, asset), "ficheiro vazio");
        }

        public void ARollingTagIsToldApartByItsDate()
        {
            var store = new Store(Program.TempFolder);
            using (var server = new FileServer("x"))
            {
                var asset = new Asset { Name = "app.exe", Url = server.Url };
                Downloads.Get(store, Kstuff, new Release { Tag = "latest", Date = "2026-12-01" }, asset, null);
                Check.True(Downloads.Find(store, Kstuff, new Release { Tag = "latest", Date = "2026-12-01" }, asset) != null, "mesma publicação");
                Check.Equal(null, Downloads.Find(store, Kstuff, new Release { Tag = "latest", Date = "2026-12-02" }, asset));
            }
        }

        public void AnInterruptedDownloadLeavesNothingBehind()
        {
            var store = new Store(Program.TempFolder);
            var release = new Release { Tag = "v1" };
            using (var server = new FileServer("meio", announced: 100))
            {
                var asset = new Asset { Name = "a.elf", Url = server.Url };
                Check.Fails("Não consegui descarregar a.elf", () => Downloads.Get(store, Kstuff, release, asset, null));
                Check.Equal(null, Downloads.Find(store, Kstuff, release, asset));
                Check.Equal(0, Directory.GetFiles(Path.Combine(store.Downloads, Kstuff.Id)).Length);
            }
        }

        public void AFileOfAnotherSizeIsNotAccepted()
        {
            var store = new Store(Program.TempFolder);
            using (var server = new FileServer("cortado"))
                Check.Fails("tamanho diferente", () => Downloads.Get(store, Kstuff, new Release { Tag = "v1" }, new Asset { Name = "a.elf", Url = server.Url, Size = 5000 }, null));
        }

        public void NamesFromTheInternetStayInsideTheFolder()
        {
            Check.Equal("a_b_c_d.txt", Downloads.SafeName("a/b\\c:*d.txt"));
            Check.Equal("ficheiro", Downloads.SafeName(".."));
            Check.Equal("ficheiro", Downloads.SafeName(null));
            Check.Equal("_CON.zip", Downloads.SafeName("CON.zip"));
            Check.Equal("_nul", Downloads.SafeName("nul"));
            Check.Equal("console.elf", Downloads.SafeName("console.elf"));
            Check.Equal("versions.json", Downloads.SafeName(".versions.json"));
            var longName = Downloads.SafeName(new string('a', 300) + ".elf");
            Check.True(longName.Length == 120 && longName.EndsWith(".elf"), "encurtado sem perder a extensão");
            foreach (var name in new[] { @"..\..\fora.exe", "../../fora.exe", @"C:\Windows\fora.exe", "...", "a\0b", "AUX .txt" })
                Check.Equal(@"C:\base", Path.GetDirectoryName(Path.GetFullPath(Path.Combine(@"C:\base", Downloads.SafeName(name)))), name);
        }

        /// <summary>Servidor HTTP mínimo em 127.0.0.1 que devolve sempre o mesmo texto.</summary>
        sealed class FileServer : IDisposable
        {
            readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);

            public int Requests { get; private set; }
            public string Url => $"http://{_listener.LocalEndpoint}/ficheiro";

            public FileServer(string content, int? announced = null) : this(Encoding.ASCII.GetBytes(content), announced) { }

            public FileServer(byte[] content, int? announced = null)
            {
                _listener.Start();
                Task.Run(() =>
                {
                    try { while (true) Answer(content, announced ?? content.Length); }
                    catch (SocketException) { } // O teste acabou e fechou o servidor.
                });
            }

            void Answer(byte[] content, int length)
            {
                using (var client = _listener.AcceptTcpClient())
                using (var reader = new StreamReader(client.GetStream()))
                {
                    while (!string.IsNullOrEmpty(reader.ReadLine())) { }
                    Requests++;
                    var bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {length}\r\nConnection: close\r\n\r\n");
                    client.GetStream().Write(bytes, 0, bytes.Length);
                    client.GetStream().Write(content, 0, content.Length);
                }
            }

            public void Dispose() => _listener.Stop();
        }
    }

    class PcProgramsTests
    {
        public void MatchesNamesAndPrefersTheExactOne()
        {
            var tools = new[]
            {
                new Tool { Id = "ps5-suite", PcMatch = { "PS5 Suite" } },
                new Tool { Id = "pcsx2", PcMatch = { "PCSX2" } },
                new Tool { Id = "rpcsx", PcMatch = { "RPCSX" } },
                new Tool { Id = "sem-regra" },
            };
            var found = PcPrograms.Match(tools, new List<PcProgram>
            {
                new PcProgram { Name = "Temas para PCSX2", Version = "9.0" },
                new PcProgram { Name = "pcsx2", Version = "2.4" },
                new PcProgram { Name = "PS5-Suite (cópia)", Version = "" },
                new PcProgram { Name = "PS5Suite 1.3", Version = "1.3" },
            });
            Check.Equal("2.4", found["pcsx2"].Version);
            Check.Equal("PS5Suite 1.3", found["ps5-suite"].Name);
            Check.Equal(2, found.Count);
        }

        public void ReadsTheRealRegistry()
        {
            var found = PcPrograms.Find(new[] { new Tool { Id = "tudo", PcMatch = { "a", "e", "i", "o" } } });
            Check.True(!string.IsNullOrEmpty(found["tudo"].Name), "encontra pelo menos um programa");
        }
    }
}
