using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    class ScannerTests
    {
        static readonly string[] ReadOnlyCommands = { "USER", "PASS", "TYPE", "PASV", "MLSD", "LIST", "RETR" };

        static FakePs5 NewPs5()
        {
            var ps5 = new FakePs5(Path.Combine(Program.TempFolder, "ps5"));
            Directory.CreateDirectory(Path.Combine(ps5.Root, "user"));
            Directory.CreateDirectory(Path.Combine(ps5.Root, "data"));
            return ps5;
        }

        static Scan Run(FakePs5 ps5, Report report = null) =>
            Scanner.Run("127.0.0.1", ps5.FtpPort, "anonymous", "", Json.Read<Catalog>(Store.Resource("catalog.json")).Tools, report ?? ((_, __) => { }));

        static InstalledApp App(Scan scan, string tid) => scan.Apps.Single(a => a.Tid == tid);

        static string Param(string tid, string version, string title) =>
            $"{{\"titleId\":\"{tid}\",\"contentVersion\":\"{version}\",\"localizedParameters\":{{\"defaultLanguage\":\"en-US\",\"en-US\":{{\"titleName\":\"{title}\"}}}}}}";

        /// <summary>Constrói um param.sfo: cabeçalho, índice, chaves e dados. Um int vira 0x0404, o resto texto 0x0204.</summary>
        static byte[] Sfo(params (string key, object value)[] entries)
        {
            var index = new MemoryStream();
            var keys = new MemoryStream();
            var data = new MemoryStream();
            foreach (var (key, value) in entries)
            {
                var bytes = value is int number ? BitConverter.GetBytes(number) : Encoding.UTF8.GetBytes((string)value + "\0");
                foreach (var part in new[] { BitConverter.GetBytes((ushort)keys.Length), BitConverter.GetBytes((ushort)(value is int ? 0x0404 : 0x0204)),
                    BitConverter.GetBytes(bytes.Length), BitConverter.GetBytes(bytes.Length + 8), BitConverter.GetBytes((int)data.Length) })
                    index.Write(part, 0, part.Length);
                var name = Encoding.ASCII.GetBytes(key + "\0");
                keys.Write(name, 0, name.Length);
                data.Write(bytes, 0, bytes.Length);
                data.Write(new byte[8], 0, 8);
            }
            var keyStart = 20 + (int)index.Length;
            return Encoding.ASCII.GetBytes("\0PSF").Concat(BitConverter.GetBytes(0x101)).Concat(BitConverter.GetBytes(keyStart))
                .Concat(BitConverter.GetBytes(keyStart + (int)keys.Length)).Concat(BitConverter.GetBytes(entries.Length))
                .Concat(index.ToArray()).Concat(keys.ToArray()).Concat(data.ToArray()).ToArray();
        }

        static void FillConsole(FakePs5 ps5)
        {
            ps5.Put("/system_data/priv/mms/version.txt", "Firmware 13.60 (release)\n");

            ps5.Put("/user/appmeta/PPSA98515/param.json", Param("PPSA98515", "01.000.004", "EglantinePS5"));
            ps5.Put("/user/app/PTDL00001/sce_sys/param.json", "{\"titleId\":\"PTDL00001\",\"localizedParameters\":{\"defaultLanguage\":\"en-US\",\"en-US\":{\"titleName\":\"PatchDL\"}}}");
            ps5.Put("/user/appmeta/CUSA00001/param.sfo", Sfo(("APP_VER", "01.52"), ("ATTRIBUTE", 7), ("CATEGORY", "gd"), ("TITLE", "Jogo de Acção"), ("TITLE_ID", "CUSA00001")));
            ps5.Put("/user/appmeta/ITEM00001/icon0.png", "PNG");
            ps5.Put("/user/app/ITEM00001/app.json", "{\"numberOfSplitFiles\":1,\"originalFileSize\":62849024,\"pieces\":[{\"url\":\"/user/data/homebrew/PS5_ITEM00001_v1.14.pkg\"}]}");
            ps5.Put("/user/appmeta/NPXS40000-lixo/param.json", "{}");
            ps5.Put("/user/appmeta/BADX00001/param.json", "{ isto não é JSON");

            ps5.Put("/data/homebrew/PPSA99000-1.000.121.zip-app/sce_sys/param.json", Param("PPSA99000", "01.000.123", "ProsperoStore"));
            ps5.Put("/data/homebrew/Sem param/eboot.elf", "x");
            ps5.Put("/data/homebrew/Overdrive.exfat", new byte[2048]);
            ps5.Put("/data/recompstore/selfupdate/autoupdate", "version=4.0.1\n");

            ps5.Put("/data/solto.elf", "123");
            ps5.Put("/data/payloads/kstuff.elf", "x");
            ps5.Put("/data/pldmgr/payloads/local/etahen/etaHEN-13.60.14/etaHEN-13.60.elf", "x");
            ps5.Put("/data/ps5_autoloader/autoload.txt", "x");

            ps5.Put("/data/nexHEN/config.ini", "; comentário\n[geral]\nftp=1\r\nnome = a=b\n");
            ps5.Put("/data/nexHEN/config-antigo.ini", "ftp=0\n");
            ps5.Put("/data/nexHEN/logs/2026-12-01.log", "nexHEN v1.40\n");
            ps5.Put("/data/nexHEN/logs/2026-12-26.log", "=== starting nexHEN ... ===\nnexHEN v1.50\n" + new string('x', 200000));
            ps5.Put("/data/nexHEN/plugins/a.prx", "x");
            ps5.Put("/data/nexHEN/payloads/ftpsrv.elf", "x");
            ps5.Put("/data/etaHEN/etaHEN.log", "=========== starting etaHEN (0x0E0000) ... ===========\netaHEN 2.5B\n");
            ps5.Put("/data/etaHEN/etaHEN_crash.log", "etaHEN 9.9\n");
        }

        public void ReadsTheWholeConsole()
        {
            using (var ps5 = NewPs5())
            {
                FillConsole(ps5);
                foreach (var mlsdUnsupported in new[] { false, true })
                {
                    ps5.MlsdUnsupported = mlsdUnsupported;
                    CheckConsole(Run(ps5));
                }
                var others = ps5.Commands.Where(c => !ReadOnlyCommands.Contains(c.Split(' ')[0])).ToList();
                Check.Equal("", string.Join(", ", others), "comandos que não são de leitura;");
                Check.True(SpinWait.SpinUntil(() => ps5.Active == 0, 2000), "todas as ligações fechadas");
            }
        }

        static void CheckConsole(Scan scan)
        {
            Check.Equal("13.60", scan.FirmwareAuto);
            Check.Equal(0, scan.Warnings.Count);

            Check.Equal("BADX00001,CUSA00001,ITEM00001,PPSA98515,PTDL00001", string.Join(",", scan.Apps.Select(a => a.Tid).OrderBy(t => t)));
            Check.Equal("EglantinePS5 01.000.004", App(scan, "PPSA98515").Name + " " + App(scan, "PPSA98515").Version);
            Check.Equal("PatchDL", App(scan, "PTDL00001").Name, "app só em /user/app;");
            Check.Equal(null, App(scan, "PTDL00001").Version);
            Check.Equal("Jogo de Acção 01.52", $"{App(scan, "CUSA00001").Name} {App(scan, "CUSA00001").Version}");
            Check.Equal("PS5_ITEM00001_v1.14.pkg", App(scan, "ITEM00001").PkgName);

            var homebrew = scan.Homebrew.Single(h => h.Name == "PPSA99000-1.000.121.zip-app");
            Check.Equal("PPSA99000 ProsperoStore 01.000.123", $"{homebrew.Tid} {homebrew.AppName} {homebrew.Version}");
            Check.True(scan.Homebrew.Any(h => h.Name == "Sem param" && h.Tid == null), "pasta sem param.json aparece na mesma");
            Check.Equal(2048L, scan.HomebrewFiles.Single(f => f.Path == "/data/homebrew/Overdrive.exfat").Size);
            Check.Equal("4.0.1", scan.VersionHints["recompstore"]);
            Check.Equal("/data/recompstore/selfupdate/autoupdate", scan.VersionHintPaths["recompstore"]);

            Check.Equal(string.Join("\n", "/data/nexHEN/payloads/ftpsrv.elf", "/data/payloads/kstuff.elf",
                "/data/pldmgr/payloads/local/etahen/etaHEN-13.60.14/etaHEN-13.60.elf", "/data/solto.elf"),
                string.Join("\n", scan.Data.PayloadFiles.Select(p => p.Path).OrderBy(p => p, StringComparer.Ordinal)));
            Check.Equal(3L, scan.Data.PayloadFiles.Single(p => p.Name == "solto.elf").Size);

            Check.True(scan.Nexhen.Present && scan.Etahen.Present && scan.Autoloader.Present, "nexHEN, etaHEN e autoloader");
            Check.Equal("1.50", scan.Nexhen.VersionHint, "registo mais recente, mesmo com mais de 64 KB;");
            Check.Equal("/data/nexHEN/config.ini", scan.Nexhen.ConfigFile);
            Check.Equal("ftp=1;nome=a=b", string.Join(";", scan.Nexhen.Config.Select(c => c.Key + "=" + c.Value)));
            Check.Equal("a.prx", scan.Nexhen.Plugins.Single());
            Check.Equal("ftpsrv.elf", scan.Nexhen.Payloads.Single());
            Check.True(!scan.Nexhen.CrashLog && scan.Etahen.CrashLog, "registo de falha só no etaHEN");
            Check.Equal("2.5B", scan.Etahen.VersionHint);
            Check.Equal(null, scan.Etahen.ConfigFile, "não inventa um config.ini;");
            Check.Equal("autoload.txt", scan.Autoloader.Files.Single());
        }

        public void EmptyConsoleHasNoErrors()
        {
            using (var ps5 = NewPs5())
            {
                var last = 0;
                var scan = Run(ps5, (percent, _) => last = percent);
                Check.Equal(100, last);
                Check.Equal(0, scan.Apps.Count + scan.Homebrew.Count + scan.Data.PayloadFiles.Count + scan.Warnings.Count);
                Check.True(!scan.Nexhen.Present && !scan.Etahen.Present && !scan.Autoloader.Present && scan.FirmwareAuto == null, "nada instalado");
            }
        }

        public void OtherFtpServerIsRefused()
        {
            using (var ps5 = new FakePs5(Path.Combine(Program.TempFolder, "nas")))
            {
                ps5.Put("/musica/a.mp3", "x");
                Check.Fails("não parece ser uma PS5", () => Run(ps5));
            }
        }

        static void PutManyApps(FakePs5 ps5)
        {
            for (var i = 0; i < 40; i++) ps5.Put($"/user/appmeta/PPSA{i:00000}/param.json", Param($"PPSA{i:00000}", "01.000.000", $"App {i}"));
        }

        static void AllAppsRead(Scan scan)
        {
            Check.Equal(40, scan.Apps.Count(a => a.Name != null && a.Version == "01.000.000"));
            Check.Equal(0, scan.Warnings.Count);
        }

        public void ReadsManyAppsQuickly()
        {
            using (var ps5 = NewPs5())
            {
                PutManyApps(ps5);
                var percents = new ConcurrentQueue<int>();
                var clock = Stopwatch.StartNew();
                AllAppsRead(Run(ps5, (percent, _) => percents.Enqueue(percent)));
                Check.True(percents.All(p => p >= 0 && p <= 100), "percentagens válidas");
                Check.True(clock.ElapsedMilliseconds < 5000, $"rápido ({clock.ElapsedMilliseconds} ms)");
            }
        }

        public void SurvivesDroppedAndRefusedConnections()
        {
            using (var ps5 = NewPs5())
            {
                PutManyApps(ps5);
                // Uma em cada sete leituras de apps corta a ligação.
                var reads = 0;
                ps5.FailCommand = line => line.StartsWith("RETR /user/app") && Interlocked.Increment(ref reads) % 7 == 0;
                AllAppsRead(Run(ps5));

                // Servidor que só aceita uma sessão de cada vez.
                var logins = 0;
                ps5.FailCommand = null;
                ps5.ReplyInstead = line => line.StartsWith("USER") && Interlocked.Increment(ref logins) > 1 ? "530 Too many users" : null;
                AllAppsRead(Run(ps5));
            }
        }

        public void ListsAppsEvenWhenDetailsAreUnreadable()
        {
            using (var ps5 = NewPs5())
            {
                PutManyApps(ps5);
                ps5.FailCommand = line => line.StartsWith("RETR /user/app");
                var scan = Run(ps5);
                Check.Equal(40, scan.Apps.Count);
                Check.True(scan.Apps.All(a => a.Name == null), "sem nomes inventados");
                Check.Equal(1, scan.Warnings.Count);
            }
        }

        public void ReadsVersionsFromWebServices()
        {
            FakeWeb patchDl;
            try { patchDl = new FakeWeb((method, path, body) => path == "/api/status" ? (200, "{\"version\":\"0.3.19\"}") : (404, "{}"), Ports.PatchDl); }
            catch (SocketException) { Console.WriteLine($"       (porta {Ports.PatchDl} ocupada neste PC: teste saltado)"); return; }
            using (patchDl)
            using (var ps5 = NewPs5())
            {
                var scan = Run(ps5);
                Check.True(scan.ServicesOpen.Contains(Ports.PatchDl), "serviço detetado");
                Check.Equal("0.3.19", scan.VersionHints["patchdl"]);
            }
        }

        public void DamagedMetadataIsIgnored()
        {
            var sfo = Sfo(("TITLE", "Nome"), ("VERSION", "01.00"));
            Check.Equal("Nome 01.00", AppMetadata.FromSfo(sfo).Name + " " + AppMetadata.FromSfo(sfo).Version);
            for (var length = 0; length < sfo.Length; length++) AppMetadata.FromSfo(sfo.Take(length).ToArray());
            for (var i = 4; i < sfo.Length; i++)
            {
                var damaged = (byte[])sfo.Clone();
                damaged[i] = 0xFF;
                AppMetadata.FromSfo(damaged);
            }
            Check.Equal(null, AppMetadata.FromSfo(null).Name);
            foreach (var text in new[] { "", "[]", "3", "{\"localizedParameters\":[1]}", "{\"localizedParameters\":{\"en-US\":\"x\"}}" })
                Check.Equal(null, AppMetadata.FromJson(text).Name);
            foreach (var text in new[] { "", "[]", "{\"pieces\":3}", "{\"pieces\":[null,{\"url\":null},{\"url\":\"/a/b.txt\"}]}" })
                Check.Equal(null, AppMetadata.SourcePackage(text));
        }

        public void TitlesFollowTheLanguageOfTheApp()
        {
            string Title(params string[] languages) => AppMetadata.FromJson("{\"localizedParameters\":{\"defaultLanguage\":\"ja-JP\","
                + string.Join(",", languages.Select(l => $"\"{l}\":{{\"titleName\":\"{l}\"}}")) + "}}").Name;
            Check.Equal("pt-PT", Title("ja-JP", "en-US", "pt-BR", "pt-PT", "de-DE"));
            Check.Equal("pt-BR", Title("ja-JP", "en-US", "pt-BR", "de-DE"));
            Check.Equal("ja-JP", Title("de-DE", "ja-JP"), "nem português nem inglês: o idioma original;");
            try
            {
                Lang.Use("de");
                Check.Equal("de-DE", Title("ja-JP", "en-US", "pt-PT", "de-DE"));
                Check.Equal("en-US", Title("ja-JP", "en-US", "pt-PT"));
            }
            finally { Lang.Use("pt"); }
        }
    }
}
