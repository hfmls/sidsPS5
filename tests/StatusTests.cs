using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    class StatusTests
    {
        static readonly Catalog Catalog = Json.Read<Catalog>(Store.Resource("catalog.json"));

        static ToolState Evaluate(string id, Scan scan, Release latest = null, State state = null) =>
            Status.Evaluate(Catalog.Tools.Single(t => t.Id == id), latest, scan, state ?? new State(), null);

        static Release Latest(string tag, string asset = null, long size = 0) => new Release
        {
            Kind = "release",
            Tag = tag,
            Title = tag,
            Assets = asset == null ? new List<Asset>() : new List<Asset> { new Asset { Name = asset, Url = "https://example.invalid/" + asset } },
            AssetSizes = asset == null ? new Dictionary<string, long>() : new Dictionary<string, long> { [asset] = size },
        };

        static Scan WithApp(string tid, string name, string version = null, string package = null) =>
            new Scan { Apps = { new InstalledApp { Tid = tid, Name = name, Version = version, PkgName = package } } };

        static Scan WithFolder(string name, string tid = null, string version = null) =>
            new Scan { Homebrew = { new HomebrewFolder { Name = name, Location = "/data/homebrew", Tid = tid, Version = version } } };

        static Scan WithFile(string name, long size = 1000) =>
            new Scan { HomebrewFiles = { new RemoteFile { Name = name, Location = "/data/homebrew", Size = size } } };

        static Scan WithPayloads(params string[] paths) =>
            new Scan { Data = { PayloadFiles = paths.Select(p => new PayloadFile { Path = p, Name = p.Split('/').Last() }).ToList() } };

        static void Is(ToolStatus status, string version, ToolState actual)
        {
            Check.Equal(status, actual.Status, actual.Tool.Id);
            Check.Equal(version, actual.Version, actual.Tool.Id);
        }

        // ---- sem análise ------------------------------------------------------

        public void Ps5AndPcScansAreIndependent()
        {
            var pcScanned = new State { PcScanAt = "2026-01-01T00:00:00Z" };
            Is(ToolStatus.Unknown, null, Evaluate("nexhen", null, state: pcScanned));
            Is(ToolStatus.NotInstalled, null, Evaluate("pcsx2", null, state: pcScanned));
            Is(ToolStatus.NotInstalled, null, Evaluate("nexhen", new Scan()));
            Is(ToolStatus.Unknown, null, Evaluate("pcsx2", new Scan()));
        }

        // ---- prioridade das provas ---------------------------------------------

        public void FresherEvidenceBeatsStaleApp()
        {
            var scan = WithApp("PPSA99000", "ProsperoStore", "01.000.122");
            Is(ToolStatus.Outdated, "01.000.122", Evaluate("prosperostore", scan, Latest("v1.000.124")));

            scan.Homebrew.Add(new HomebrewFolder { Name = "PPSA99000-1.000.121.zip-app", Location = "/data/homebrew", Tid = "PPSA99000", Version = "01.000.124" });
            var updated = Evaluate("prosperostore", scan, Latest("v1.000.124"));
            Is(ToolStatus.Current, "01.000.124", updated);
            Check.Equal("/data/homebrew/PPSA99000-1.000.121.zip-app", updated.Source);

            scan.VersionHints["prosperostore"] = "1.000.123";
            scan.VersionHintPaths["prosperostore"] = "/data/recompstore/installed/PPSA99000.txt";
            var marked = Evaluate("prosperostore", scan, Latest("v1.000.124"));
            Is(ToolStatus.Outdated, "1.000.123", marked);
            Check.Equal("/data/recompstore/installed/PPSA99000.txt", marked.Source);
        }

        public void PresenceWithoutVersionDoesNotHideKnownVersion()
        {
            var scan = WithApp("PTDL00001", "PatchDL");
            scan.Data = WithPayloads("/data/payloads/patchdl_0.3.18.elf").Data;
            Is(ToolStatus.Outdated, "0.3.18", Evaluate("patchdl", scan, Latest("v0.3.19")));

            scan = WithFile("BlackBox.exfat");
            scan.Apps = WithApp("PPSA11453", "BlackBox", "02.000.000").Apps;
            var blackbox = Evaluate("blackbox", scan, Latest("2.1.9"));
            Is(ToolStatus.Outdated, "02.000.000", blackbox);
            Check.Equal("/data/homebrew/BlackBox.exfat", blackbox.Source);
        }

        public void NewestOfTheSameKindOfEvidenceWins()
        {
            var scan = WithPayloads("/data/elfldr_v0.27.elf", "/data/payloads/elfldr_v0.28.elf", "/data/pldmgr/payloads/local/elfldr/elfldr.elf");
            var state = Evaluate("elfldr", scan, Latest("v0.28"));
            Is(ToolStatus.Current, "0.28", state);
            Check.Equal("/data/payloads/elfldr_v0.28.elf", state.Source);
        }

        public void VersionInFolderNameCountsWithoutMetadata() =>
            Is(ToolStatus.Outdated, "1.0.2", Evaluate("eglantine", WithFolder("EglantinePS5-1.0.2.zip-app"), Latest("v1.0.4")));

        public void InstalledWithoutVersionIsNeverCompared()
        {
            Is(ToolStatus.Installed, null, Evaluate("patchdl", WithApp("PTDL00001", "PatchDL"), Latest("v0.3.19")));
            Is(ToolStatus.Installed, "0.28", Evaluate("elfldr", WithPayloads("/data/elfldr_v0.28.elf")));
        }

        public void BackupsProveNothing()
        {
            var scan = WithFile("Overdrive-PPSA99058-v0.2.5.bak");
            scan.Homebrew.Add(new HomebrewFolder { Name = "PPSA99058.old", Location = "/data/homebrew", Tid = "PPSA99058" });
            Is(ToolStatus.NotInstalled, null, Evaluate("overdrive", scan));
        }

        // ---- nomes -------------------------------------------------------------

        public void ReadsVersionsFromFileNames()
        {
            void Payload(string id, string file, string version) => Is(ToolStatus.Installed, version, Evaluate(id, WithPayloads("/data/payloads/" + file)));
            Payload("ps5debug-ng", "ps5debug-NG_v1.3.3.elf", "1.3.3");
            Payload("ftpsrv", "ftpsrv_v0.23.elf", "0.23");
            Payload("ps5-payload-manager", "pldmgr_v0.6.6.elf", "0.6.6");
            Payload("nexhen", "nexHEN-PS5.elf", null);
            Is(ToolStatus.Installed, "2.1.9", Evaluate("blackbox", WithFile("BlackBox-2.1.9.exfat")));
        }

        /// <summary>Num Windows em turco, a minúscula de «I» não é «i», e ITEM00001 deixava de se reconhecer.</summary>
        public void ReadsVersionsInATurkishWindows()
        {
            var before = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
                Is(ToolStatus.Outdated, "1.13", Evaluate("itemzflow", WithApp("ITEM00001", null, package: "PS5_ITEM00001_v1.13.pkg"), Latest("v1.14")));
            }
            finally { Thread.CurrentThread.CurrentCulture = before; }
        }

        public void FirmwareAndOtherVariantsAreNotVersions()
        {
            Is(ToolStatus.Installed, null, Evaluate("etahen", WithPayloads("/data/payloads/etaHEN-13.60.elf"), Latest("2.5B")));
            var kstuff = Evaluate("kstuff-ng", WithPayloads("/data/payloads/kstuff-1.15-dr-test6-stable.elf"), Latest("v1.05"));
            Is(ToolStatus.Installed, null, kstuff);
            Check.Equal(kstuff.Tool.VersionNote, kstuff.Note);
            Is(ToolStatus.NotInstalled, null, Evaluate("kstuff-ng-14xx", WithPayloads("/data/payloads/kstuff.elf")));
        }

        public void FoldersOfOtherToolsProveNothing()
        {
            Is(ToolStatus.NotInstalled, null, Evaluate("etahen", WithPayloads("/data/etaHEN/plugins/exemplo.elf")));
            Is(ToolStatus.NotInstalled, null, Evaluate("elfldr", WithPayloads("/data/elfldr/exemplo.elf")));
            Is(ToolStatus.NotInstalled, null, Evaluate("ps5-payload-manager", WithPayloads("/data/pldmgr/payloads/local/exemplo.elf")));
            Is(ToolStatus.NotInstalled, null, Evaluate("playtendoh", WithFile("Heroes-Deluxe.exfat")));
        }

        public void PayloadManagerFolderNamesThePayload()
        {
            Is(ToolStatus.Installed, null, Evaluate("etahen", WithPayloads("/data/pldmgr/payloads/local/etahen/loader.elf")));
            Is(ToolStatus.Installed, null, Evaluate("websrv", WithPayloads("/data/pldmgr/payloads/repo/websrv@0a1b2c3d/payload.elf")));
        }

        /// <summary>Um payload enviado corre em memória: sem esta explicação, a app dizia para atualizar o que já se tinha atualizado.</summary>
        public void AnOldStoredPayloadSaysWhereToUpdateIt()
        {
            const string managed = "/data/pldmgr/payloads/repo/ps5debug-ng@0a1b2c3d/ps5debug-NG_1.3.4.elf", loose = "/data/payloads/elfldr_v0.27.elf";
            var state = Evaluate("ps5debug-ng", WithPayloads(managed), Latest("v1.3.5"));
            Is(ToolStatus.Outdated, "1.3.4", state);
            Check.Equal(managed, state.OldCopy);
            Check.True(state.Note.StartsWith("O Payload Manager tem guardada a versão 1.3.4."), state.Note);

            state = Evaluate("elfldr", WithPayloads(loose), Latest("v0.28"));
            Is(ToolStatus.Outdated, "0.27", state);
            Check.True(state.OldCopy == loose && state.Note.StartsWith("A versão 0.27 está guardada na PS5, em " + loose), state.Note);

            // A versão vem do serviço que está a correr, mas a cópia guardada também é antiga.
            var running = WithPayloads("/data/pldmgr/payloads/repo/patchdl@0a1b2c3d/patchdl_0.3.17.elf");
            running.VersionHints["patchdl"] = "0.3.18";
            state = Evaluate("patchdl", running, Latest("v0.3.19"));
            Is(ToolStatus.Outdated, "0.3.18", state);
            Check.True(state.Note?.StartsWith("O Payload Manager tem guardada a versão 0.3.17.") == true, state.Note);

            var updated = WithPayloads("/data/pldmgr/payloads/repo/patchdl@0a1b2c3d/patchdl_0.3.19.elf");
            updated.VersionHints["patchdl"] = "0.3.18";

            foreach (var fine in new[]
            {
                Evaluate("patchdl", updated, Latest("v0.3.19")),
                Evaluate("elfldr", WithPayloads(loose), Latest("v0.27")),
                Evaluate("elfldr", WithPayloads(loose, "/data/pldmgr/payloads/repo/elfldr@0a1b2c3d/elfldr_v0.28.elf"), Latest("v0.28")),
                Evaluate("nexhen", new Scan { Nexhen = new Enabler { Present = true, VersionHint = "1.40" } }, Latest("v1.50")),
                Evaluate("blackbox", WithPayloads("/data/pldmgr/payloads/local/blackbox/BlackBox-2.0.0.elf"), Latest("v2.2.0")),
            }) Check.True(fine.OldCopy == null && fine.Note == null, $"{fine.Tool.Id}: {fine.Note}");
        }

        // ---- serviços e nexHEN ----------------------------------------------------

        public void Port2121BelongsToNexhenWhenPresent()
        {
            var scan = new Scan { ServicesOpen = { 2121 } };
            Is(ToolStatus.NotInstalled, null, Evaluate("nexhen", scan));
            var alone = Evaluate("ftpsrv", scan);
            Check.True(alone.Running && !alone.Covered && alone.Installed, "sem nexHEN, a 2121 é do ftpsrv");
            Check.Equal("Serviço na porta 2121", alone.Source);

            scan.Nexhen = new Enabler { Present = true, VersionHint = "1.40" };
            var nexhen = Evaluate("nexhen", scan, Latest("v1.50"));
            Is(ToolStatus.Outdated, "1.40", nexhen);
            Check.True(nexhen.Running, "nexHEN ativo");
            var covered = Evaluate("ftpsrv", scan, Latest("v0.23"));
            Is(ToolStatus.Installed, null, covered);
            Check.True(covered.Covered && !covered.Running, "o ftpsrv está incluído no nexHEN");
            Check.Equal("O nexHEN já inclui FTP.", covered.Note);
        }

        public void CoveredToolIsNeverOutdated()
        {
            var scan = WithPayloads("/data/payloads/ftpsrv_v0.20.elf");
            Is(ToolStatus.Outdated, "0.20", Evaluate("ftpsrv", scan, Latest("v0.23")));
            scan.Nexhen.Present = true;
            Is(ToolStatus.Installed, "0.20", Evaluate("ftpsrv", scan, Latest("v0.23")));
        }

        public void ServiceVersionShowsThePort()
        {
            var scan = new Scan
            {
                ServicesOpen = { 8084 },
                VersionHints = { ["ps5-payload-manager"] = "0.6.6" },
                VersionHintPaths = { ["ps5-payload-manager"] = "http://10.0.0.5:8084/" },
            };
            var state = Evaluate("ps5-payload-manager", scan, Latest("v0.6.6"));
            Is(ToolStatus.Current, "0.6.6", state);
            Check.Equal("Serviço na porta 8084", state.Source);
        }

        public void AutoloaderFolderProvesOnlyTheAutoloader()
        {
            var scan = new Scan { Autoloader = { Present = true } };
            Is(ToolStatus.Installed, null, Evaluate("webkit-autoloader", scan));
            Is(ToolStatus.NotInstalled, null, Evaluate("kstuff-ng", scan));
        }

        // ---- versões que não se podem ler ---------------------------------------------

        public void OverdriveIsConfirmedByFileSize()
        {
            var scan = WithFile("Overdrive.exfat", 2000);
            scan.HomebrewFiles.Insert(0, new RemoteFile { Name = "Overdrive-v0.2.5.bak", Location = "/data/homebrew", Size = 3000 });
            scan.Apps = WithApp("PPSA99058", "Overdrive", "01.000.000").Apps;

            var different = Evaluate("overdrive", scan, Latest("v1.1.10", "Overdrive.exfat", 3000));
            Is(ToolStatus.Outdated, null, different);
            Check.Equal(different.Tool.VersionNote, different.Note);
            Check.Equal("/data/homebrew/Overdrive.exfat", different.Source);

            var same = Evaluate("overdrive", scan, Latest("v1.1.10", "Overdrive.exfat", 2000));
            Is(ToolStatus.Current, null, same);
            Check.Equal("Mesmo ficheiro da última versão.", same.Note);

            Is(ToolStatus.Installed, null, Evaluate("overdrive", scan, Latest("v1.1.10")));
        }

        public void IgnoredVersionsOnlyCountFromTheMarker()
        {
            var scan = WithFolder("PPSA92000-3.0.0.zip-app", "PPSA92000", "04.010.000");
            var state = Evaluate("recompstore", scan, Latest("v4.0.2"));
            Is(ToolStatus.Installed, null, state);
            Check.Equal(state.Tool.VersionNote, state.Note);

            scan.VersionHints["recompstore"] = "4.0.1";
            state = Evaluate("recompstore", scan, Latest("v4.0.2"));
            Is(ToolStatus.Outdated, "4.0.1", state);
            Check.Equal(null, state.Note);
        }

        /// <summary>O número do param.json destas apps não segue o da release: comparados, ficavam desatualizadas para sempre.</summary>
        public void AppsWithTheirOwnNumberingAreNotCompared()
        {
            foreach (var (id, tid, version, latest) in new[]
            {
                ("psxs5", "PPSA97510", "01.000.000", "v2.2.0"), ("xpsemu", "PPSA97358", "01.000.000", "v3.6"), ("ps5x360", "PPSA50011", "00.001.000", "v1.0.2"),
                ("porpoise", "PPSA99764", "05.100.000", "v5.5"), ("orbit-store", "PPSA99177", "01.013.007", "v1.9.7"),
            })
                Is(ToolStatus.Installed, null, Evaluate(id, WithFolder(tid, tid, version), Latest(latest)));
        }

        // ---- pacotes -----------------------------------------------------------------

        public void PackageFileIsPendingUntilTheAppExists()
        {
            var scan = WithFile("PS5_ITEM00001_v1.13.pkg");
            scan.HomebrewFiles.Add(new RemoteFile { Name = "PS5_ITEM00001_v1.14.pkg", Location = "/data/homebrew" });
            var pending = Evaluate("itemzflow", scan, Latest("v1.14"));
            Is(ToolStatus.NotInstalled, null, pending);
            Check.Equal("/data/homebrew/PS5_ITEM00001_v1.14.pkg", pending.PendingPackage);

            scan.Apps = WithApp("ITEM00001", null, package: "PS5_ITEM00001_v1.13.pkg").Apps;
            var installed = Evaluate("itemzflow", scan, Latest("v1.14"));
            Is(ToolStatus.Outdated, "1.13", installed);
            Check.Equal("Aplicação ITEM00001", installed.Source);
            Check.Equal(null, installed.PendingPackage);
        }

        // ---- PC ------------------------------------------------------------------------

        public void PcProgramsComeFromThePcScan()
        {
            var state = new State { PcScanAt = "2026-01-01T00:00:00Z", PcMatches = { ["pcsx2"] = new PcProgram { Name = "PCSX2 2.0.0", Version = "2.0.0" } } };
            var pcsx2 = Evaluate("pcsx2", null, Latest("v2.1.0"), state);
            Is(ToolStatus.Outdated, "2.0.0", pcsx2);
            Check.Equal("PCSX2 2.0.0", pcsx2.Source);

            Is(ToolStatus.NotInstalled, null, Evaluate("retroarch", WithApp("PPSA00001", "RetroArch", "01.000.000"), state: state));
            Is(ToolStatus.Installed, null, Evaluate("ps5upload", WithApp("PSUP00001", "PS5Upload Minion")));
        }

        // ---- novidades --------------------------------------------------------------------

        public void OnlyReleasesNotSeenYetAreNew()
        {
            var state = new State { SeenVersions = { ["elfldr"] = "v0.27", ["umtx2"] = "aaaaaaa" } };
            Check.True(Evaluate("elfldr", null, Latest("v0.28"), state).IsNew, "saiu uma release");
            Check.True(!Evaluate("elfldr", null, Latest("v0.27"), state).IsNew, "já vista");
            Check.True(!Evaluate("websrv", null, Latest("v0.35"), state).IsNew, "primeira vez que se vê");
            Check.True(!Evaluate("umtx2", null, new Release { Kind = "commit", Tag = "bbbbbbb" }, state).IsNew, "um commit não é novidade");
        }

        public void CommitsNeverMakeAnythingOutdated()
        {
            var commit = new Release { Kind = "commit", Tag = "9f00000", Title = "Update to 9.9.9" };
            Is(ToolStatus.Installed, "0.28", Evaluate("elfldr", WithPayloads("/data/elfldr_v0.28.elf"), commit));
        }
    }
}
