using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    class DesktopFeaturesTests
    {
        const string Host = "127.0.0.1";
        const string Folder = "/data/demo";
        static string Backup => Path.Combine(Program.TempFolder, "config.zip");
        static string Settings => Path.Combine(Program.TempFolder, "prefs.json");

        public void UpdateRetryOverridesRecentSuccessAndRespectsSwitches()
        {
            var store = new Store(Program.TempFolder);
            store.UpdateReleases(cache => cache.AppCheckedAt = Store.Now());
            var u = store.Updates;
            Check.True(!u.Due(store), "intervalo normal");
            foreach (var delay in new[] { 5, 15, 60, 60 })
            {
                u.RetryLater(true);
                Check.True(Math.Abs((u.RetryAt - DateTime.UtcNow).TotalMinutes - delay) < 0.1, "intervalo de recuperação");
                Check.True(!u.Due(store) && u.Due(store, u.RetryAt), "nova tentativa no prazo");
                Check.True(u.Status(store).Contains("Nova tentativa") && u.Status(store).Contains("Última verificação"), "estado");
            }
            store.UpdateConfig(c => c.AutoUpdateApp = false);
            Check.True(!u.Due(store, u.RetryAt), "desativado durante a espera");
            Check.True(!u.Status(store).Contains("Nova tentativa"), "sem promessa de nova tentativa");
            store.UpdateConfig(c => c.AutoUpdateApp = true);
            u.Stop();
            Check.True(!u.Due(store, u.RetryAt), "fechado");
        }

        public void OfflineKeepsLastScanWithoutNetwork()
        {
            var store = new Store(Program.TempFolder);
            store.UpdateConfig(c => { c.Ps5Ip = Host; c.OfflineMode = true; });
            store.SaveScan(new Scan { Host = Host, Apps = { new InstalledApp { Name = "Teste", Tid = "TEST" } } });
            var session = new Session(Program.TempFolder);
            Check.Equal("Teste", session.Overview.Scan.Apps.Single().Name);
            Check.True(!session.CheckIsDue && !store.Updates.Due(store), "sem verificações");
            store.Updates.Check(store, true, (_, __) => throw new Exception());
            Check.Fails("offline", () => store.Updates.Check(store, false, (_, __) => throw new Exception()));
            Check.Fails("offline", () => session.OpenFtp());
            Check.Fails("offline", () => session.CheckReleases(true, (_, __) => throw new Exception()));
            Check.Equal(DateTime.MinValue, store.Updates.RetryAt);
        }

        public void UpgradeNewsOncePerVersion()
        {
            var store = new Store(Program.TempFolder);
            Check.True(!store.FirstLaunchAfterUpdate(), "instalação nova");
            store.UpdateState(s => s.AppVersion = "0.0.5");
            Check.True(new Store(Program.TempFolder).FirstLaunchAfterUpdate(), "atualizada");
            Check.True(!new Store(Program.TempFolder).FirstLaunchAfterUpdate(), "não repetir");
            store.UpdateState(s => s.AppVersion = null);
            Check.True(new Store(Program.TempFolder).FirstLaunchAfterUpdate(), "dados antigos");
        }

        public void RecentFoldersPerConsoleAndBounded()
        {
            var session = new Session(Program.TempFolder);
            session.Store.UpdateConfig(c => c.Ps5Ip = Host);
            for (int i = 0; i < 7; i++) session.RememberFolder("/data/" + i);
            session.RememberFolder("/data/3");
            session.RememberFolder("/data/../bad");
            Check.Equal("/data/3,/data/6,/data/5,/data/4,/data/2", string.Join(",", new Session(Program.TempFolder).RecentFolders));
            session.Store.UpdateConfig(c => c.Ps5Ip = "127.0.0.2");
            Check.Equal(0, session.RecentFolders.Count);
        }

        public void PreferenceExportExcludesCredentialsAndMerges()
        {
            var src = new Session(Program.TempFolder);
            src.Store.UpdateConfig(c =>
            {
                c.Ps5Ip = Host; c.Ps5User = "private-user"; c.Ps5Pass = "private-pass"; c.GithubToken = "private-token";
                c.Profiles.Add(new ConsoleProfile { Name = "A", Ps5Ip = Host, Ps5User = "private-name", Ps5Pass = "private-secret" });
                c.Profiles.Add(new ConsoleProfile { Name = "B", Ps5Ip = Host });
                c.CheckHours = 9; c.AutoUpdateApp = false; c.NotifyTransfers = false;
                c.IgnoredVersions["orion"] = "v2";
            });
            src.ToggleTool("orion");
            src.ToggleFolder(Folder);
            Preferences.Export(src.Store, Settings);
            var json = File.ReadAllText(Settings);
            foreach (var key in new[] { "private-", "ps5_pass", "ps5_user", "github_token" }) Check.True(!json.Contains(key), key);
            var dest = new Store(Path.Combine(Program.TempFolder, "other"));
            dest.UpdateConfig(c =>
            {
                c.GithubToken = "existing";
                c.Profiles.Add(new ConsoleProfile { Name = "b", Ps5Ip = "127.0.0.2", Ps5Pass = "existing" });
            });
            dest.Import(Preferences.Read(Settings));
            var copy = new Store(dest.Folder).Config;
            Check.Equal(9, copy.CheckHours);
            Check.True(!copy.AutoUpdateApp && !copy.NotifyTransfers && copy.AnonymousReport, "preferências");
            Check.Equal("existing", copy.GithubToken);
            Check.Equal(2, copy.Profiles.Count);
            Check.Equal("existing", copy.Profiles.First().Ps5Pass);
            Check.Equal("", copy.Profiles.Last().Ps5Pass);
            Check.Equal("orion", copy.FavoriteTools.Single());
            Check.Equal(Folder, copy.FavoriteFolders[Host].Single());
            Check.Equal("v2", copy.IgnoredVersions["orion"]);
            Check.Equal("", copy.Ps5Ip);
        }

        public void PreferenceImportRejectsInvalidInput()
        {
            var session = new Session(Program.TempFolder);
            session.Store.UpdateConfig(c => c.Ps5Ip = Host);
            session.ToggleFolder(Folder);
            Preferences.Export(session.Store, Settings);
            var json = File.ReadAllText(Settings);
            foreach (var bad in new[] { "{}", json.Replace("auto_update_app", "unknown"), json.Replace(Folder, "/../bad"), new string(' ', 1048577) })
            {
                File.WriteAllText(Settings, bad);
                Check.Fails("inválido", () => Preferences.Read(Settings));
            }
        }

        public void ReportOmitsUserDataByDefaultInSettings()
        {
            var session = new Session(Program.TempFolder);
            session.Store.SaveScan(new Scan { Host = Host, Apps = { new InstalledApp { Name = "Private", Tid = "PRIVATE01" } } });
            session.Refresh();
            var text = TextReport.Build(session.Overview, session.Catalog, session.Store.Config.AnonymousReport);
            Check.True(text.Contains("nexHEN") && !text.Contains(Host) && !text.Contains("Private") && !text.Contains("PRIVATE01"), "relatório anónimo");
        }

        public void BackupRoundTripAndValidation()
        {
            using (var ps5 = new FakePs5(Path.Combine(Program.TempFolder, "ps5")))
            using (var ftp = new FtpClient(Host, ps5.FtpPort))
            {
                ps5.Put(Folder + "/settings.ini", "original");
                ps5.Put(Folder + "/á.JSON", "{}");
                ps5.Put(Folder + "/test.bin", "omit");
                ps5.Put(Folder + "/param.json", "omit");
                ps5.Put(Folder + "/sub/other.ini", "omit");
                var backup = ConfigBackup.Capture(ftp, Folder, (_, __) => { });
                backup.Save(Backup);
                Check.Fails("outra pasta", () => ConfigBackup.Open(Backup, "/data/other"));
                var verified = ConfigBackup.Open(Backup, Folder);
                Check.True(verified.Summary.Contains("á.JSON") && !verified.Summary.Contains("test.bin") &&
                    !verified.Summary.Contains("param.json") && !verified.Summary.Contains("other.ini"), "âmbito da cópia");
                ps5.Put(Folder + "/settings.ini", "changed");
                using (var stream = File.Open(Backup, FileMode.Open))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Update))
                using (var data = zip.GetEntry("settings/settings.ini").Open()) data.WriteByte(0);
                Check.Fails("danificada", () => ConfigBackup.Open(Backup, Folder));
                Check.Equal("changed", ps5.Text(Folder + "/settings.ini"));
                verified.Restore(ftp, (_, __) => { });
                Check.Equal("original", ps5.Text(Folder + "/settings.ini"));
                Check.Equal("omit", ps5.Text(Folder + "/test.bin"));
            }
        }

        public void BackupOnlyInsideDataDirectories()
        {
            foreach (var path in new[] { "/", "/user/data", "/data", "/mnt/usb0", "/system/app", "/data/app/../bad", "/data/a\\b" })
                Check.True(!ConfigBackup.Allowed(path), path);
            foreach (var path in new[] { Folder, "/user/data/demo", "/mnt/usb0/demo" }) Check.True(ConfigBackup.Allowed(path), path);
        }

        public void StorageIsOptionalPerFolder()
        {
            using (var ps5 = new FakePs5(Path.Combine(Program.TempFolder, "ps5")))
            using (var ftp = new FtpClient(Host, ps5.FtpPort))
            {
                ps5.ReplyInstead = command => command == "AVBL /data" ? "213 1073741824" :
                    command == "AVBL /mnt/usb0" ? "250 2048 bytes" : command.StartsWith("AVBL ") ? "502 unsupported" : null;
                Check.Equal("1 GB livres", Session.FreeSpace(ftp, "/data"));
                Check.Equal("2 KB livres", Session.FreeSpace(ftp, "/mnt/usb0"));
                Check.Equal("", Session.FreeSpace(ftp, Folder));
            }
        }
    }
}
