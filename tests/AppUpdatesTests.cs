using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    class AppUpdatesTests
    {
        static readonly Version Baseline = new Version(0, 0, 3, 0);
        const string Name = "sidsPS5.exe";
        const string Url = "https://github.com/hfmls/sidsPS5/releases/download/v0.0.4/";
        static string Target => Path.Combine(Program.TempFolder, Name);
        static string Binary => typeof(AppUpdates).Assembly.Location;

        static string Release()
        {
            return "{\"tag_name\":\"v0.0.4\",\"draft\":false,\"prerelease\":false,\"assets\":[" +
                "{\"name\":\"sidsPS5-linux-x64.tar.gz\"}," +
                "{\"name\":\"sidsPS5.exe\",\"size\":148,\"state\":\"uploaded\",\"browser_download_url\":\"" +
                Url + Name + "\",\"digest\":\"sha256:" + new string('b', 64) + "\"}]}";
        }

        public void UsesTheWindowsDownloadFromTheOfficialRepo()
        {
            var package = AppUpdates.Parse(Release(), Baseline, AppUpdates.FileName);
            Check.Equal(Url + Name, package.Url);
            Check.Equal(148L, package.Size);
            Check.Equal(new string('b', 64), package.Hash);
            Check.Equal(new Version(0, 0, 4), package.Version);
        }

        public void NeverDowngradesOrReinstalls()
        {
            Check.Equal(null, AppUpdates.Parse(Release(), new Version(0, 0, 4, 0), Name));
            Check.Equal(null, AppUpdates.Parse(Release(), new Version(0, 0, 10, 0), Name));
            Check.Equal(new Version(0, 0, 10), AppUpdates.Parse(Release().Replace("0.0.4", "0.0.10"), Baseline, Name).Version);
        }

        public void RequiresStableMatchingVerifiedAssets()
        {
            var valid = Release();
            foreach (var json in new[] {
                valid.Replace("draft\":false", "draft\":true"),
                valid.Replace("prerelease\":false", "prerelease\":true"),
                valid.Replace("0.0.4", "0.0.4-beta"),
                valid.Replace("hfmls", "someone"),
                valid.Replace(Url, Url.Replace("0.0.4", "0.0.3")),
                valid.Replace(Name, "another.exe"),
                valid.Replace("uploaded", "open"),
                valid.Replace("148", "0"),
                valid.Replace("148", "199999999"),
                valid.Replace("sha256:", "sha256:f"),
                valid.Replace("digest", "missing"),
                valid.Replace("sidsPS5-linux-x64.tar.gz", Name)
            }) Check.Fails("verificação", () => AppUpdates.Parse(json, Baseline, Name));
        }

        public void RespectsPreferencesAndHasAnIndependentClock()
        {
            File.WriteAllText(Path.Combine(Program.TempFolder, "config.json"), "{\"check_hours\":6}");
            var store = new Store(Program.TempFolder);
            store.UpdateReleases(c => c.CheckedAt = Store.Now());
            Check.True(store.Updates.Due(store), "configuração antiga");
            store.UpdateReleases(c => c.AppCheckedAt = Store.Now());
            store = new Store(Program.TempFolder);
            Check.True(!store.Updates.Due(store), "intervalo após reinício");
            store.UpdateReleases(c => c.AppCheckedAt = DateTime.UtcNow.AddHours(-7).ToString("O"));
            Check.True(store.Updates.Due(store), "intervalo decorrido");
            store.UpdateConfig(c => c.AutoUpdateApp = false);
            store = new Store(Program.TempFolder);
            Check.True(!store.Updates.Due(store), "desativado");
            store.Updates.Check(store, true, (_, __) => throw new Exception());
            Check.Equal(null, store.Updates.Message);
            store.Updates.Stop();
            store.Updates.Check(store, false, (_, __) => throw new Exception());
            Check.Equal(null, store.Updates.Message);
        }

        static AppUpdates.Package Sample()
        {
            using (var file = File.OpenRead(Binary))
            using (var sha = SHA256.Create())
                return new AppUpdates.Package { Version = new Version(AppUpdates.Current.ToString(3)), Size = file.Length,
                    Hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant() };
        }

        public void BadDigestSizeOrAssemblyVersionNeverChangesTarget()
        {
            File.WriteAllText(Target, "original");
            var wrongHash = Sample();
            wrongHash.Hash = new string('0', 64);
            var truncated = Sample();
            truncated.Size++;
            var wrongVersion = Sample();
            wrongVersion.Version = new Version(999, 0, 0);
            using (var input = File.OpenRead(Binary))
                foreach (var package in new[] { wrongHash, truncated, wrongVersion })
                    Check.Fails("verificação", () => AppUpdates.Prepare(package, input, Target, _ => throw new Exception()));
            Check.Equal("original", File.ReadAllText(Target));
            Check.Equal(1, Directory.GetFiles(Program.TempFolder).Length);
        }

        public void InstallsCheckedCopyAndKeepsOneBackup()
        {
            File.WriteAllText(Target, "original");
            using (var input = File.OpenRead(Binary))
                AppUpdates.Prepare(Sample(), input, Target, path => AppUpdates.Replace(path, Target));
            Check.Equal(AppUpdates.Current, AssemblyName.GetAssemblyName(Target).Version);
            Check.Equal("original", File.ReadAllText(Target + ".sids.old"));
            Check.Equal(2, Directory.GetFiles(Program.TempFolder).Length);
        }

        public void FailedSwapRestoresOriginal()
        {
            File.WriteAllText(Target, "original");
            try { AppUpdates.Replace(Target + ".absent", Target); throw new Exception(); }
            catch (FileNotFoundException) { }
            Check.Equal("original", File.ReadAllText(Target));
            Check.Equal(1, Directory.GetFiles(Program.TempFolder).Length);
        }
    }
}
