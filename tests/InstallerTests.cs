using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    class InstallerTests
    {
        const string PkgName = "PS5_ITEM00001_v1.14.pkg", PkgPath = "/data/homebrew/" + PkgName, ManualPath = "/data/pkgs/" + PkgName;
        const string UsbPkg = "/mnt/usb0/jogos/Meu jogo.pkg";
        static readonly Report Silent = (percent, message) => { };
        static readonly byte[] Elf = Encoding.ASCII.GetBytes("\u007fELF").Concat(Enumerable.Range(0, 300000).Select(i => (byte)(i * 7))).ToArray();
        static readonly byte[] NotElf = Enumerable.Repeat((byte)0x42, 5000).ToArray();

        readonly Session _session = new Session(Path.Combine(Program.TempFolder, "dados"));

        public InstallerTests() => _session.Store.UpdateConfig(c => c.Ps5Ip = "127.0.0.1");

        // ---- payloads -----------------------------------------------------------

        public void ClosedPortFailsBeforeDownloading() => WithPorts(new Dictionary<int, int>(), () =>
        {
            // Sem ficheiro no PC e com um endereço inválido: se tentasse descarregar, o erro seria outro.
            var tool = Release("nexhen", "2.0", "nexHEN-PS5.elf");
            Check.Fails("não está a receber payloads", () => Installer.Plan(_session, tool));
            Check.Equal(0, History.Count, "um plano não conta como tentativa;");
        });

        public void PayloadArrivesIntact()
        {
            using (var elfldr = new FakeListener())
                WithPorts(new Dictionary<int, int> { [9021] = elfldr.Port }, () =>
                {
                    var plan = Installer.Plan(_session, Release("nexhen", "2.0", "nexHEN-PS5.elf", Elf));
                    Check.Equal(9021, plan.Port, "porta");
                    var result = Installer.Run(_session, plan, Silent);
                    Check.True(result.Confirmed, "envio confirmado");
                    Check.True(elfldr.Received.SequenceEqual(Elf), "bytes recebidos iguais aos enviados");
                    CheckHistory("nexHEN 2.0", "127.0.0.1:9021", ok: true, pending: false);
                    Check.Equal("v2.0", Seen("nexhen"), "versão vista");
                });
        }

        /// <summary>O envio não toca no que está guardado na consola: quem confirma tem de o saber antes.</summary>
        public void ThePlanSaysTheStoredCopyStaysOld()
        {
            using (var elfldr = new FakeListener())
                WithPorts(new Dictionary<int, int> { [9021] = elfldr.Port }, () =>
                {
                    var tool = Release("ps5debug-ng", "1.3.5", "ps5debug-NG_1.3.5.elf", Elf);
                    string Summary(string stored)
                    {
                        var path = "/data/pldmgr/payloads/repo/ps5debug-ng@0a1b2c3d/" + stored;
                        _session.Store.SaveScan(new Scan { Data = { PayloadFiles = { new PayloadFile { Name = stored, Path = path } } } });
                        _session.Refresh();
                        return Installer.Plan(_session, tool).Summary;
                    }
                    Check.True(Summary("ps5debug-NG_1.3.4.elf").Contains("\n\nO Payload Manager tem guardada a versão 1.3.4."), "avisa que a cópia guardada fica antiga");
                    Check.True(!Summary("ps5debug-NG_1.3.5.elf").Contains("tem guardada"), "com a cópia em dia não há nada a dizer");
                });
        }

        public void RecompStoreSendsTheInstallerAndNeverTheZip()
        {
            using (var elfldr = new FakeListener())
                WithPorts(new Dictionary<int, int> { [9021] = elfldr.Port }, () =>
                {
                    var tool = Release("recompstore", "1.5", "RecompStore-Installer.elf", Elf);
                    var release = _session.Store.Release(tool);
                    release.Assets.Insert(0, new Asset { Name = "PPSA92000.zip", Url = "http://127.0.0.1:1/x" });
                    Check.Equal("RecompStore-Installer.elf", Installer.Plan(_session, tool).Asset.Name, "ficheiro");
                    Check.Fails("não é um payload", () => Installer.Plan(_session, tool, release.Assets[0]));
                    release.Assets.RemoveAt(1);
                    Check.Fails("não traz um ficheiro", () => Installer.Plan(_session, tool));
                });
        }

        public void BinThatIsNotElfNeverReachesElfldr()
        {
            using (var elfldr = new FakeListener())
                WithPorts(new Dictionary<int, int> { [9021] = elfldr.Port }, () =>
                {
                    // Só depois do download se sabe que não é um ELF.
                    var plan = Installer.Plan(_session, Release("etahen", "2.5", "etaHEN-2.5B.bin", NotElf));
                    Check.Fails("não é um ficheiro ELF", () => Installer.Run(_session, plan, Silent));
                    CheckHistory("etaHEN 2.5", "127.0.0.1:9021", ok: false, pending: false);
                    Check.Equal(null, Seen("etahen"), "versão vista");
                    Check.Fails("não é um ficheiro ELF", () => Installer.SendFile(_session, FileOnPc("solto.bin", NotElf), 9021, Silent));
                    Check.Equal(0, elfldr.Received.Length, "bytes no elfldr");
                });
        }

        public void BinGoesToTheExploitLoader()
        {
            using (var elfldr = new FakeListener())
            using (var loader = new FakeListener())
                WithPorts(new Dictionary<int, int> { [9021] = elfldr.Port, [9020] = loader.Port }, () =>
                {
                    Installer.Run(_session, Installer.Plan(_session, Release("etahen", "2.5", "etaHEN-2.5B.bin", NotElf)), Silent);
                    Check.True(loader.Received.SequenceEqual(NotElf), "o .bin chegou à 9020");
                    CheckHistory("etaHEN 2.5", "127.0.0.1:9020", ok: true, pending: false);
                });
        }

        // ---- pacotes ------------------------------------------------------------

        internal static byte[] AppZip(string id = "PPSA99062", string prefix = "PPSA99062/", params string[] extra)
        {
            using (var buffer = new MemoryStream())
            {
                using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
                {
                    void Write(string name, string text)
                    {
                        using (var file = new StreamWriter(zip.CreateEntry(name).Open())) file.Write(text);
                    }
                    Write(prefix + "eboot.bin", "SELF");
                    Write(prefix + "sce_sys/param.json", "{\"titleId\":\"" + id + "\",\"contentVersion\":\"01.400.000\"}");
                    Write(prefix + "assets/test.txt", "texto");
                    foreach (var name in extra) Write(name, "outro");
                }
                return buffer.ToArray();
            }
        }

        public void OrionInstallsTheWholeFolder()
        {
            using (var ps5 = Console())
            {
                ps5.Put("/data/outro", "x");
                var tool = Release("orion", "01.400.000", "PPSA99062.zip", AppZip());
                var plan = Installer.Plan(_session, tool);
                Check.Equal("XeN-Made/Orion-Media-Center", tool.Repo);
                Check.Equal("/data/homebrew/PPSA99062", plan.RemotePath);
                Check.True(!ps5.Commands.Any(c => c.StartsWith("STOR") || c.StartsWith("MKD")), "só lê");
                Check.True(Installer.Run(_session, plan, Silent).Confirmed, "copiado");
                Check.Equal("SELF", ps5.Text(plan.RemotePath + "/eboot.bin"));
                Check.Equal("texto", ps5.Text(plan.RemotePath + "/assets/test.txt"));
                Check.True(ps5.Commands.Last(c => c.StartsWith("STOR")).Contains("param.json"), "versão no fim");
                _session.ScanPs5(Silent);
                _session.Refresh();
                Check.Equal(ToolStatus.Current, _session.Overview.Find("orion").Status);
                Check.Equal("01.400.000", _session.Overview.Find("orion").Version);
                CheckHistory("ORION Media Center 01.400.000", "127.0.0.1 (FTP)", ok: true, pending: false);
            }
        }

        public void ZipStopsWhenThereIsNotEnoughSpace()
        {
            using (var ps5 = Console())
            {
                ps5.Put("/data/homebrew/readme", "x");
                ps5.ReplyInstead = command => command == "AVBL /data/homebrew" ? "213 3" : null;
                var plan = Installer.PlanZip(_session, FileOnPc("local.zip", AppZip()), "local.zip");
                Check.Fails("espaço", () => Installer.Run(_session, plan, Silent));
                Check.True(!ps5.Commands.Any(c => c.StartsWith("STOR")), "sem espaço não envia");
                var transfer = new TransferPlan { Files = { new Transfer { Size = 200, Existing = 220 }, new Transfer { Size = 300 } } };
                Check.Equal(280L, transfer.RequiredSpace());
            }
        }

        public void BadZipCannotWriteToTheConsole()
        {
            using (var ps5 = Console())
            {
                var tool = Release("orion", "1.4", "PPSA99062.zip", AppZip("PPSA99000", "PPSA99000/"));
                var plan = Installer.Plan(_session, tool);
                Check.Fails("ZIP", () => Installer.Run(_session, plan, Silent));
                foreach (var bad in new[] { "../a", "C:/x", "/data/x", "PPSA99062/../x", "PPSA99062/EBoot.bin", "PPSA99062/x\\..\\x", "PPSA99062/NUL.txt", "PPSA99063/sce_sys/param.json" })
                    Check.Fails("ZIP", () => HomebrewZip.Inspect(FileOnPc("x.zip", AppZip("PPSA99062", "PPSA99062/", bad))));
                Check.Fails("ZIP", () => HomebrewZip.Inspect(FileOnPc("x.zip", NotElf)));
                Check.Fails("ZIP", () => HomebrewZip.Inspect(FileOnPc("x.zip", AppZip("PPSA99063"))));
                Check.True(!ps5.Commands.Any(c => c.StartsWith("STOR") || c.StartsWith("MKD")), "não escreveu");
            }
        }

        public void LocalZipChecksOverwritesAndConflicts()
        {
            using (var ps5 = Console())
            {
                const string dest = "/data/homebrew/PPSA99062";
                var file = FileOnPc("local.zip", AppZip("PPSA99062", "Version/PPSA99062/"));
                var plan = Installer.PlanZip(_session, file, "local.zip");
                ps5.Put(dest + "/save", "guardar");
                Check.Fails("Já existe", () => Installer.Run(_session, plan, Silent));
                plan = Installer.PlanZip(_session, file, "local.zip");
                Check.True(plan.Summary.Contains("substituídos"), "aviso antes de confirmar");
                Installer.Run(_session, plan, Silent);
                Check.Equal("guardar", ps5.Text(dest + "/save"));
                Check.Equal("SELF", ps5.Text(dest + "/eboot.bin"));
                ps5.Put(dest + ".ffpkg", "imagem");
                Check.Fails(".ffpkg", () => Installer.PlanZip(_session, file, "local.zip"));
                Check.Equal("imagem", ps5.Text(dest + ".ffpkg"));
                _session.StartDemo();
                Check.Fails("demonstração", () => Installer.Run(_session, plan, Silent));
            }
        }

        public void UpdateQueueInstallsOnlyOutdatedTools()
        {
            using (var ps5 = Console())
            {
                ps5.Put("/data/homebrew/readme", "x");
                Release("orion", "01.400.000", "PPSA99062.zip", AppZip());
                Release("blackbox", "2.0", "BlackBox-2.0.exfat", NotElf);
                _session.Store.SaveScan(new Scan { Host = "127.0.0.1", Homebrew = {
                    new HomebrewFolder { Name = "PPSA99062", Version = "01.300.000" },
                    new HomebrewFolder { Name = "BlackBox", Version = "1.0" },
                } });
                _session.Refresh();
                var queue = UpdateQueue.Prepare(_session, Silent);
                Check.True(queue.Summary.Contains("ORION") && queue.Summary.Contains("BlackBox"), "ambos antes de confirmar");
                Check.Equal(0, History.Count);
                queue.Run(_session, Silent);
                Check.Equal(2, History.Count);
                Check.True(History.All(h => h.Ok), "as duas atualizações");
            }
        }

        public void HomebrewIsCopiedAndAsksForRestart()
        {
            using (var ps5 = Console())
            {
                var plan = Installer.Plan(_session, Release("blackbox", "1.3", "BlackBox-1.3.exfat", NotElf));
                Check.Equal(null, ps5.Get("/data/homebrew/BlackBox-1.3.exfat"), "o plano não escreve;");
                Check.True(!ps5.Commands.Any(c => c.StartsWith("STOR") || c.StartsWith("MKD")), "o plano só lê");
                var result = Installer.Run(_session, plan, Silent);
                Check.True(ps5.Get("/data/homebrew/BlackBox-1.3.exfat").SequenceEqual(NotElf), "ficheiro intacto na consola");
                Check.True(result.Confirmed && result.NextStep.Contains("Reinicia a PS5") && result.NextStep.Contains("Payload Manager"), "próximo passo");
                CheckHistory("BlackBox 1.3", "127.0.0.1 (FTP)", ok: true, pending: false);
            }
        }

        /// <summary>O nome do ficheiro traz a versão: com o antigo lá, ficavam duas da mesma app e o ShadowMount+ não aceita.</summary>
        public void AnUpdateRemovesTheOldVersion()
        {
            using (var ps5 = Console())
            {
                foreach (var name in new[] { "BlackBox-1.2.exfat", "BlackBox-1.2.exfat.bak", "Overdrive.exfat", "Jogo.exfat" }) ps5.Put("/data/homebrew/" + name, "x");
                ps5.Put("/mnt/usb0/homebrew/BlackBox-1.1.exfat", "x");
                var plan = Installer.Plan(_session, Release("blackbox", "1.3", "BlackBox-1.3.exfat", NotElf));
                Check.True(plan.Summary.Contains("/data/homebrew/BlackBox-1.2.exfat, /mnt/usb0/homebrew/BlackBox-1.1.exfat"), "diz o que vai sair: " + plan.Summary);
                Check.True(ps5.Get("/data/homebrew/BlackBox-1.2.exfat") != null, "antes de confirmar não se apaga nada");
                Installer.Run(_session, plan, Silent);
                Check.Equal("BlackBox-1.2.exfat.bak BlackBox-1.3.exfat Jogo.exfat Overdrive.exfat", string.Join(" ",
                    Directory.GetFiles(Path.Combine(ps5.Root, "data", "homebrew")).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal)), "só sai a versão antiga;");
                Check.Equal(null, ps5.Get("/mnt/usb0/homebrew/BlackBox-1.1.exfat"));

                ps5.ReplyInstead = line => line.StartsWith("DELE") ? "550 Permission denied" : null;
                var result = Installer.Run(_session, Installer.Plan(_session, Release("blackbox", "1.4", "BlackBox-1.4.exfat", NotElf)), Silent);
                Check.True(result.Confirmed && result.NextStep.StartsWith("Apaga primeiro a versão antiga") && result.NextStep.Contains("BlackBox-1.3.exfat"), "o que ficou por apagar: " + result.NextStep);
            }
        }

        /// <summary>A mesma ferramenta pode lá estar com ou sem versão no nome, ou só com o identificador.</summary>
        public void EveryOldVersionIsFound()
        {
            using (var ps5 = Console())
            {
                var old = new[] { "/data/homebrew/BlackBox.exfat", "/data/homebrew/BlackBox-2.1.9.exfat", "/mnt/ext1/homebrew/blackbox_v2.1.2.exfat", "/mnt/usb0/homebrew/PPSA11453.exfat" };
                var others = new[] { "/data/homebrew/Black Box Stories.exfat", "/data/homebrew/BlackBox-2.1.9.exfat.bak", "/data/homebrew/BlackBox-2.1.9.pkg" };
                foreach (var path in old.Concat(others)) ps5.Put(path, "x");
                Installer.Run(_session, Installer.Plan(_session, Release("blackbox", "2.2.0", "BlackBox-2.2.0.exfat", NotElf)), Silent);
                Check.Equal("", string.Join(", ", old.Where(p => ps5.Get(p) != null)), "versões antigas por apagar;");
                Check.Equal("", string.Join(", ", others.Where(p => ps5.Get(p) == null)), "apagados sem dever;");
            }
        }

        /// <summary>Um jogo com o nome da ferramenta lá dentro não é uma versão antiga dela.</summary>
        public void InstallingNeverDeletesAGame()
        {
            using (var ps5 = Console())
            {
                var games = new[] { "/data/homebrew/Overdriven Reloaded.exfat", "/mnt/ext1/homebrew/Burnout Overdrive.exfat", "/mnt/usb0/homebrew/PPSA04321-Overdrive 2.exfat" };
                foreach (var path in games.Concat(new[] { "/mnt/usb0/homebrew/Overdrive.exfat" })) ps5.Put(path, "x");
                Installer.Run(_session, Installer.Plan(_session, Release("overdrive", "1.1.10", "Overdrive.exfat", NotElf)), Silent);
                Check.Equal("", string.Join(", ", games.Where(p => ps5.Get(p) == null)), "jogos apagados;");
                Check.Equal(null, ps5.Get("/mnt/usb0/homebrew/Overdrive.exfat"), "a outra cópia da ferramenta sai;");
            }
        }

        public void OnlyAPkgAlreadyOnTheConsoleIsNotSentAgain()
        {
            using (var ps5 = Console())
            {
                Reinstall(ps5, "itemzflow", "PS5_ITEM00001_v1.3.pkg", NotElf, "/data/pkgs/");
                Check.True(!ps5.Commands.Any(c => c.StartsWith("STOR")), "o nome do PKG traz a versão: não se repete o envio");
                Reinstall(ps5, "itemzflow", "PS5_ITEM00001_v1.3.pkg", new byte[10], "/data/pkgs/");
                // Um .exfat com nome fixo pode ter outro conteúdo com o mesmo tamanho.
                Reinstall(ps5, "overdrive", "Overdrive.exfat", new byte[NotElf.Length]);
            }
        }

        /// <summary>Instala por cima do que já está na consola e confirma que fica o ficheiro novo.</summary>
        void Reinstall(FakePs5 ps5, string id, string name, byte[] onConsole, string folder = "/data/homebrew/")
        {
            ps5.Put(folder + name, onConsole);
            Installer.Run(_session, Installer.Plan(_session, Release(id, "1.3", name, NotElf)), Silent);
            Check.True(ps5.Get(folder + name).SequenceEqual(NotElf), name + " atualizado na consola");
        }

        public void InterruptedUploadIsAFailure()
        {
            using (var ps5 = Console())
            {
                ps5.FailCommand = line => line.StartsWith("STOR");
                var plan = Installer.Plan(_session, Release("blackbox", "1.3", "BlackBox-1.3.exfat", NotElf));
                Check.Fails("falhou em /data/homebrew", () => Installer.Run(_session, plan, Silent));
                CheckHistory("BlackBox 1.3", "127.0.0.1 (FTP)", ok: false, pending: false);
                Check.Equal(null, Seen("blackbox"), "versão vista");
            }
        }

        // ---- ShadowMount+ -------------------------------------------------------

        public void ShadowMountConfirmsTheInstall()
        {
            var requests = new List<string>();
            var polls = 0;
            var result = InstallPkg((path, body) =>
            {
                if (path == "/packages/install") lock (requests) requests.Add(Json.Text(Json.Parse(body), "path"));
                if (path == "/games/storage/status") return (200, ++polls < 8 ? "{\"active\": true}" : "{\"active\": false}");
                if (path == "/packages") return (200, Listing(body, installed: polls >= 8));
                return (200, "{\"capabilities\": [\"list_images\", \"pkg_install\"]}");
            });
            Check.True(result.Confirmed && result.NextStep == null, "instalação confirmada");
            Check.Equal(PkgPath, requests.Single(), "pacote pedido");
            Check.True(polls >= 8, "esperou enquanto o trabalho decorria");
            CheckHistory("Itemzflow 1.14", "127.0.0.1 (FTP)", ok: true, pending: false);
            Check.Equal("v1.14", Seen("itemzflow"), "versão vista");
        }

        public void UpdateWaitsEvenIfThePackageWasAlreadyInstalled()
        {
            var polls = 0;
            var result = InstallPkg((path, body) => path == "/packages" ? (200, Listing(body, installed: true))
                : path == "/games/storage/status" ? (200, ++polls < 8 ? "{\"active\": true}" : "{\"active\": false}")
                : (200, "{\"capabilities\": [\"pkg_install\"]}"));
            Check.True(result.Confirmed && polls >= 8, "só confirma depois de o trabalho acabar");
        }

        public void ShadowMountRefusalIsNotAnInstall()
        {
            var result = InstallPkg((path, body) => path == "/packages/install" ? (409, "{\"error\": \"busy\"}")
                : path == "/packages" ? (200, Listing(body, installed: false)) : (200, "{\"capabilities\": {\"pkg_install\": true}}"));
            Check.True(result.Message.Contains("409") && result.Message.Contains("busy"), "a razão aparece: " + result.Message);
            CheckPending(result);
        }

        /// <summary>O ShadowMount+ não atualiza uma app já instalada: tentar de novo dava sempre o mesmo.</summary>
        public void AnUpdateRefusedByShadowMountGoesToThePackageInstaller()
        {
            var result = InstallPkg((path, body) => path == "/packages/install" ? (409, "{\"error\": \"the base game is already installed\"}")
                : path == "/packages" ? (200, Listing(body, installed: true)) : (200, "{\"capabilities\": {\"pkg_install\": true}}"));
            Check.True(result.NextStep.Contains("Package Installer") && result.NextStep.Contains(PkgPath), result.NextStep);
        }

        public void ShadowMountThatNeverConfirmsStaysPending() => CheckPending(InstallPkg((path, body) =>
            path == "/packages" ? (200, Listing(body, installed: false))
            : path == "/games/storage/status" ? (200, "{\"active\": false}") : (200, "{\"capabilities\": [\"pkg_install\"]}")));

        public void InstallStillRunningIsReportedAsSuch()
        {
            var result = InstallPkg((path, body) => path == "/packages" ? (200, Listing(body, installed: false))
                : (200, "{\"active\": true, \"capabilities\": [\"pkg_install\"]}"), secondMs: 1);
            Check.True(result.Message.Contains("ainda não acabou"), result.Message);
            Check.True(!result.Confirmed, "por confirmar");
        }

        /// <summary>Quem cancela só desiste de esperar: a PS5 continua a instalar, e nada falhou.</summary>
        public void CancellingTheWaitIsNotAFailure()
        {
            var result = InstallPkg((path, body) => path == "/packages" ? (200, Listing(body, installed: false))
                : (200, "{\"active\": true, \"capabilities\": [\"pkg_install\"]}"), report: (percent, message) => { if (percent == 95) throw new OperationCanceledException(); });
            Check.True(!result.Confirmed && result.Message.Contains("ainda não acabou"), result.Message);
            CheckHistory("Itemzflow 1.14", "127.0.0.1 (FTP)", ok: true, pending: true);
        }

        public void ShadowMountWithoutPackageSupportIsNotAsked()
        {
            var asked = false;
            CheckPending(InstallPkg((path, body) =>
            {
                asked |= path == "/packages/install";
                return (200, "{\"capabilities\": {\"pkg_install\": false}}");
            }), manual: true);
            Check.True(!asked, "nenhum pedido de instalação");
        }

        public void WithoutShadowMountTheManualStepIsShown() => CheckPending(InstallPkg(null), manual: true);

        // ---- ficheiros que já estão na consola ----------------------------------------

        public void RunsAnElfThatIsOnTheConsole()
        {
            using (var ps5 = Console())
            using (var elfldr = new FakeListener())
                WithPorts(new Dictionary<int, int> { [9021] = elfldr.Port }, () =>
                {
                    ps5.Put("/data/meus payloads/100% é#1.elf", Elf);
                    Installer.RunOnConsole(_session, "/data/meus payloads/100% é#1.elf", Silent);
                    Check.Equal("file:/data/meus%20payloads/100%25%20%C3%A9%231.elf\n", Encoding.UTF8.GetString(elfldr.Received), "pedido ao elfldr");
                    CheckHistory("100% é#1.elf", "127.0.0.1:9021", ok: true, pending: false);
                });
        }

        public void OnlyAnElfThatIsStillThereReachesElfldr()
        {
            using (var ps5 = Console())
            using (var elfldr = new FakeListener())
                WithPorts(new Dictionary<int, int> { [9021] = elfldr.Port }, () =>
                {
                    ps5.Put("/data/falso.elf", NotElf);
                    ps5.Put("/data/vazio.elf", "");
                    RunFails("não é um ficheiro ELF", "falso.elf");
                    RunFails("não é um ficheiro ELF", "vazio.elf");
                    RunFails("Não consegui abrir /data/apagado.elf", "apagado.elf");
                    Check.Equal(0, elfldr.Received.Length, "bytes no elfldr");
                });
        }

        public void AClosedOrFailingElfldrIsAnError()
        {
            using (var ps5 = Console())
            using (var elfldr = new FailingElfldr())
            {
                ps5.Put("/data/x.elf", Elf);
                WithPorts(new Dictionary<int, int>(), () => RunFails("porta 9021", "x.elf"));
                WithPorts(new Dictionary<int, int> { [9021] = elfldr.Port }, () =>
                {
                    RunFails("Error spawning payload", "x.elf");
                    Check.Fails("Error spawning payload", () => Installer.SendUri(_session, "file:/data/x.elf", Silent));
                });
            }
        }

        void RunFails(string expected, string name)
        {
            Check.Fails(expected, () => Installer.RunOnConsole(_session, "/data/" + name, Silent));
            CheckHistory(name, "127.0.0.1:9021", ok: false, pending: false);
        }

        /// <summary>Uma atualização ou um DLC nunca aparece na lista como instalado: é o trabalho que o confirma.</summary>
        public void TheJobConfirmsAPkgOnTheConsole()
        {
            var (requests, percents, polls) = (new List<string>(), new List<int>(), 0);
            var job = Job(() => ++polls < 8 ? "\"job_id\": 7, \"active\": true, \"progress_percent\": 50.5" : "\"job_id\": 7, \"active\": false, \"state\": \"completed\"");
            var result = InstallUsbPkg((path, body) =>
            {
                if (path == "/packages/install") lock (requests) requests.Add(Json.Text(Json.Parse(body), "path"));
                return job(path, body);
            }, (percent, message) => percents.Add(percent));
            Check.True(result.Confirmed && result.NextStep == null, "instalação confirmada");
            Check.Equal(UsbPkg, requests.Single(), "pacote pedido");
            Check.True(polls == 8 && percents.Contains(50), "esperou pelo trabalho e mostrou o progresso: " + string.Join(" ", percents));
            CheckHistory("Meu jogo.pkg", "127.0.0.1:10101", ok: true, pending: false);
        }

        /// <summary>Se a resposta ao pedido se perder, vale a lista da pasta onde o ficheiro está.</summary>
        public void TheListOfItsFolderConfirmsAPkgWithoutAJob()
        {
            var asked = false;
            var result = InstallUsbPkg((path, body) =>
            {
                asked |= path == "/packages/install";
                return (200, path == "/packages" ? Listing(body, asked, UsbPkg) : "{\"active\": false, \"capabilities\": [\"pkg_install\"]}");
            });
            Check.True(result.Confirmed, "instalação confirmada");
        }

        public void APkgOnTheConsoleThatIsNotInstalledSaysWhy()
        {
            InstallFails("HTTP 409: the base game is already installed", (path, body) => path == "/packages/install" ? (409, "{\"error\": \"the base game is already installed\"}") : Job(null)(path, body));
            InstallFails("Põe o ficheiro em /data/pkgs", (path, body) => path == "/packages/install" ? (403, "{\"error\": \"Operation not permitted\"}") : Job(null)(path, body));
            InstallFails("No space left on device", Job(() => "\"job_id\": 7, \"active\": false, \"state\": \"failed\", \"result_error\": \"No space left on device\""));
        }

        public void WithoutShadowMountAPkgOnTheConsoleIsInstalledByHand()
        {
            const string ByHand = "Package Installer, nas Definições, e instala " + UsbPkg;
            InstallFails(ByHand, null);
            InstallFails(ByHand, (path, body) => (200, "{\"capabilities\": {\"pkg_install\": false}}"));
        }

        public void APkgOnTheConsoleWithoutConfirmationStaysPending()
        {
            // O último trabalho que acabou é de outro pedido.
            CheckUsbPending("não confirmou", InstallUsbPkg(Job(() => "\"job_id\": 6, \"active\": false, \"state\": \"completed\"")));
            CheckUsbPending("ainda não acabou", InstallUsbPkg(Job(() => "\"job_id\": 7, \"active\": true"), secondMs: 1));
        }

        void CheckUsbPending(string expected, InstallResult result)
        {
            Check.True(!result.Confirmed && result.Message.Contains(expected) && result.NextStep != null, "por confirmar: " + result.Message);
            CheckHistory("Meu jogo.pkg", "127.0.0.1:10101", ok: true, pending: true);
        }

        void InstallFails(string expected, Func<string, string, (int, string)> answer)
        {
            Check.Fails(expected, () => InstallUsbPkg(answer));
            CheckHistory("Meu jogo.pkg", "127.0.0.1:10101", ok: false, pending: false);
        }

        InstallResult InstallUsbPkg(Func<string, string, (int, string)> answer, Report report = null, int secondMs = 10)
        {
            InstallResult result = null;
            WithShadowMount(answer, () => result = Installer.InstallOnConsole(_session, UsbPkg, report ?? Silent), secondMs);
            return result;
        }

        /// <summary>ShadowMount+ que aceita o pedido como trabalho 7. status: o que diz a seguir do último trabalho.</summary>
        static Func<string, string, (int, string)> Job(Func<string> status) => (path, body) =>
            path == "/packages/install" ? (202, "{\"job_id\": 7, \"active\": true, \"state\": \"preparing\"}")
            : path == "/games/storage/status" ? (200, "{" + status() + "}")
            : path == "/packages" ? (200, Listing(body, installed: false, UsbPkg)) : (200, "{\"capabilities\": [\"pkg_install\"]}");

        // ---- envio manual e demonstração ----------------------------------------------

        public void ManualSendsAreRecorded()
        {
            using (var elfldr = new FakeListener())
            {
                WithPorts(new Dictionary<int, int> { [9021] = elfldr.Port }, () => Installer.SendUri(_session, "file:/data/ftpsrv.elf", Silent));
                Check.Equal("file:/data/ftpsrv.elf\n", Encoding.UTF8.GetString(elfldr.Received), "endereço recebido");
                CheckHistory("file:/data/ftpsrv.elf", "127.0.0.1:9021", ok: true, pending: false);
            }
            using (var elfldr = new FakeListener())
            {
                WithPorts(new Dictionary<int, int> { [9021] = elfldr.Port }, () => Installer.SendFile(_session, FileOnPc("meu.elf", Elf), 9021, Silent));
                Check.True(elfldr.Received.SequenceEqual(Elf), "ficheiro intacto");
                CheckHistory("meu.elf", "127.0.0.1:9021", ok: true, pending: false);
            }
            WithPorts(new Dictionary<int, int>(), () =>
            {
                Check.Fails("porta 9021", () => Installer.SendFile(_session, FileOnPc("meu.elf", Elf), 9021, Silent));
                Check.Fails("porta 9021", () => Installer.SendUri(_session, "file:/data/x.elf", Silent));
            });
            CheckHistory("file:/data/x.elf", "127.0.0.1:9021", ok: false, pending: false);
            Check.Equal(4, History.Count, "uma entrada por tentativa;");
        }

        /// <summary>O loader do exploit corre o que tiver recebido: cancelar nunca lhe pode deixar só uma parte.</summary>
        public void ACancelledPayloadStillArrivesWhole()
        {
            using (var loader = new FakeListener())
                WithPorts(new Dictionary<int, int> { [9020] = loader.Port }, () =>
                {
                    // Grande, para ainda não ter saído todo do PC quando se cancela.
                    var big = Elf.Concat(new byte[3000000]).ToArray();
                    var steps = 0;
                    Installer.SendFile(_session, FileOnPc("grande.elf", big), 9020, (percent, message) => { if (++steps > 1) throw new OperationCanceledException(); });
                    Check.True(loader.Received.SequenceEqual(big), "chegou inteiro");
                    CheckHistory("grande.elf", "127.0.0.1:9020", ok: true, pending: false);
                });
        }

        public void DemoRefusesEverything()
        {
            var tool = Release("nexhen", "2.0", "nexHEN-PS5.elf", Elf);
            _session.StartDemo();
            Check.Fails("demonstração", () => Installer.Plan(_session, tool));
            Check.Fails("demonstração", () => Installer.Run(_session, new InstallPlan { Tool = tool }, Silent));
            Check.Fails("demonstração", () => Installer.SendFile(_session, FileOnPc("x.elf", Elf), 9021, Silent));
            Check.Fails("demonstração", () => Installer.SendUri(_session, "file:/data/x.elf", Silent));
            Check.Fails("demonstração", () => Installer.RunOnConsole(_session, "/data/x.elf", Silent));
            Check.Fails("demonstração", () => Installer.InstallOnConsole(_session, UsbPkg, Silent));
            Check.Equal(0, History.Count, "a demonstração não guarda nada;");
        }

        // ---- apoio ----------------------------------------------------------------------

        List<HistoryEntry> History => _session.Store.State.SendHistory;

        string Seen(string toolId) => _session.Store.State.SeenVersions.TryGetValue(toolId, out var tag) ? tag : null;

        void CheckHistory(string label, string target, bool ok, bool pending)
        {
            var last = History.Last();
            Check.Equal($"{label} | {target} | {ok} | {pending}", $"{last.Label} | {last.Target} | {last.Ok} | {last.Pending}", "histórico");
            Check.True(!string.IsNullOrEmpty(last.Detail), "o histórico explica o resultado");
        }

        /// <summary>manual: sem um ShadowMount+ que instale pacotes, é o utilizador que o instala na PS5.</summary>
        void CheckPending(InstallResult result, bool manual = false)
        {
            Check.True(!result.Confirmed, "instalação por confirmar");
            Check.True(result.NextStep.Contains(manual ? "Package Installer, nas Definições, e instala " + ManualPath : "de novo"), "passo seguinte: " + result.NextStep);
            CheckHistory("Itemzflow 1.14", "127.0.0.1 (FTP)", ok: true, pending: true);
            Check.Equal(null, Seen("itemzflow"), "versão vista");
        }

        /// <summary>Põe a release na Store e, com conteúdo, o ficheiro já descarregado: nada vai à Internet.</summary>
        Tool Release(string toolId, string version, string assetName, byte[] content = null)
        {
            var tool = _session.Catalog.Tools.First(t => t.Id == toolId);
            var release = new Release { Kind = "release", Tag = "v" + version, Version = version, FetchedAt = Store.Now() };
            release.Assets.Add(new Asset { Name = assetName, Url = "http://127.0.0.1:1/" + assetName, Size = content?.Length });
            _session.Store.UpdateReleases(c => c.Repos[tool.ReleaseKey] = release);
            if (content == null) return tool;
            var folder = Path.Combine(_session.Store.Downloads, toolId);
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, assetName), content);
            File.WriteAllText(Path.Combine(folder, ".versions.json"), $"{{\"{assetName}\": \"{release.Tag}\"}}");
            return tool;
        }

        static string FileOnPc(string name, byte[] content)
        {
            var path = Path.Combine(Program.TempFolder, name);
            File.WriteAllBytes(path, content);
            return path;
        }

        FakePs5 Console()
        {
            var ps5 = new FakePs5(Path.Combine(Program.TempFolder, "ps5"));
            _session.Store.UpdateConfig(c => c.Ps5FtpPort = ps5.FtpPort);
            return ps5;
        }

        /// <summary>Instala o Itemzflow com um ShadowMount+ simulado; answer null = ShadowMount+ desligado.</summary>
        InstallResult InstallPkg(Func<string, string, (int, string)> answer, int secondMs = 10, Report report = null)
        {
            InstallResult result = null;
            using (var ps5 = Console())
            {
                WithShadowMount(answer, () => result = Installer.Run(_session, Installer.Plan(_session, Release("itemzflow", "1.14", PkgName, NotElf)), report ?? Silent), secondMs);
                // O Package Installer do nexHEN não procura em /data/homebrew.
                Check.True((ps5.Get(PkgPath) ?? ps5.Get(ManualPath)).SequenceEqual(NotElf), "pacote na consola");
            }
            return result;
        }

        static void WithShadowMount(Func<string, string, (int, string)> answer, Action test, int secondMs)
        {
            const string Api = "/api/v1";
            using (var web = answer == null ? null : new FakeWeb((method, path, body) =>
                method == "POST" && path.StartsWith(Api) ? answer(path.Substring(Api.Length), body) : (404, "{}")))
            {
                var ports = new Dictionary<int, int>();
                if (web != null) ports[Ports.ShadowMount] = web.Port;
                WithPorts(ports, test, secondMs);
            }
        }

        /// <summary>Resposta real do ShadowMount+: só traz o pacote se o pedido indicar a pasta dele.</summary>
        static string Listing(string body, bool installed, string pkg = PkgPath) => Json.Text(Json.Parse(body), "path") + "/" + pkg.Split('/').Last() != pkg ? "{\"entries\": []}"
            : $"{{\"status\": 0, \"entries\": [{{\"name\": \"{pkg.Split('/').Last()}\", \"path\": \"{pkg}\", \"installed\": {(installed ? "true" : "false")}}}]}}";

        /// <summary>Desvia as portas da PS5 para os servidores do teste; as que faltam ficam fechadas (porta 1).</summary>
        static void WithPorts(Dictionary<int, int> ports, Action test, int secondMs = 10)
        {
            var (map, second) = (Installer.MapPort, Installer.SecondMs);
            Installer.MapPort = port => ports.TryGetValue(port, out var real) ? real : 1;
            Installer.SecondMs = secondMs;
            try { test(); }
            finally { (Installer.MapPort, Installer.SecondMs) = (map, second); }
        }

        /// <summary>elfldr que lê o endereço e não consegue correr o payload.</summary>
        sealed class FailingElfldr : LocalServer
        {
            public FailingElfldr() : base(0) { Start(); }

            public int Port => ListeningPort;

            protected override void Serve(TcpClient client)
            {
                var reader = new StreamReader(client.GetStream());
                if (reader.ReadLine() == null) return;
                var answer = Encoding.ASCII.GetBytes("[elfldr.elf] Error spawning payload\n\r\0");
                client.GetStream().Write(answer, 0, answer.Length);
            }
        }
    }
}
