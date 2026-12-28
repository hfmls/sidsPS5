using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    class ConvenienceTests
    {
        readonly Session _session = new Session(Program.TempFolder);
        Store Store => _session.Store;

        public void FavoritesPersistAndFoldersStayWithTheirConsole()
        {
            _session.ToggleTool("orion");
            Store.UpdateConfig(c => c.Ps5Ip = "127.0.0.1");
            _session.ToggleFolder("/data/one [2]");
            _session.ToggleFolder("/data/One [2]");
            var next = new Session(Store.Folder);
            Check.True(next.IsFavorite("orion"), "favorito guardado");
            Check.Equal(2, next.FolderFavorites.Count);
            next.Store.UpdateConfig(c => c.Ps5Ip = "127.0.0.2");
            Check.Equal(0, next.FolderFavorites.Count);
            next.ToggleFolder("/data");
            next.Store.UpdateConfig(c => c.Ps5Ip = "127.0.0.1");
            next.ToggleFolder("/data/One [2]");
            Check.Equal("/data/one [2]", next.FolderFavorites.Single());
            Check.Fails("pasta", () => next.ToggleFolder("/data/../else"));
            Check.Fails("pasta", () => next.ToggleFolder("/data/\nother"));
            next.StartDemo();
            Check.Equal(0, next.FolderFavorites.Count);
        }

        public void ComparesOnlySuccessiveCompleteScansOfOneConsole()
        {
            Scan Sample(string host) => new Scan { Host = host };
            Store.SaveScan(Sample("one"));
            Check.Equal(null, Store.LastScan.Changes);
            Store.SaveScan(Sample("two"));
            Check.Equal(null, Store.LastScan.Changes);
            var incomplete = Sample("two");
            incomplete.Warnings.Add("partial");
            Store.SaveScan(incomplete);
            Check.Equal(null, Store.LastScan.Changes);
            Store.SaveScan(Sample("two"));
            Check.Equal(null, Store.LastScan.Changes);
            Store.SaveScan(Sample("two"));
            Check.Equal(0, Store.LastScan.Changes.Count);
            Store.SaveScan(null);
            Store.SaveScan(Sample("two"));
            Check.Equal(null, Store.LastScan.Changes);
        }

        public void DetectsAdditionsMissingItemsAndChangedVersionsAfterRestart()
        {
            var before = new Scan { Host = "one", FirmwareAuto = "12.00" };
            before.Apps.Add(new InstalledApp { Tid = "A", Name = "App", Version = "1" });
            before.Apps.Add(new InstalledApp { Tid = "B", Version = "2" });
            before.Homebrew.Add(new HomebrewFolder { Location = "/data", Name = "Demo", Version = "1.0" });
            before.Data.PayloadFiles.Add(new PayloadFile { Path = "/data/test.bin", Size = 10 });
            Store.SaveScan(before);
            var after = new Scan { Host = "one", FirmwareAuto = "12.50" };
            after.Apps.Add(new InstalledApp { Tid = "B" }); // Versão desconhecida não é uma alteração.
            after.Apps.Add(new InstalledApp { Tid = "C", Name = "New" });
            after.Homebrew.Add(new HomebrewFolder { Location = "/data", Name = "Demo", Version = "1.1" });
            after.Data.PayloadFiles.Add(new PayloadFile { Path = "/data/test.bin", Size = 12 });
            Store.SaveScan(after);
            var changes = new Store(Store.Folder).LastScan.Changes;
            Check.Equal("App", changes.Missing.Single());
            Check.Equal("New", changes.Added.Single());
            Check.Equal(3, changes.Changed.Count);
            Check.True(changes.Summary().Contains("1.0 → 1.1"), "mudança de versão");
            Check.True(changes.Summary().Contains("10 B → 12 B"), "mudança de tamanho");
        }

        string PrepareDownloads()
        {
            var tool = _session.Overview.Find("orion").Tool;
            var folder = Path.Combine(Store.Downloads, tool.Id);
            Directory.CreateDirectory(Path.Combine(folder, "previous"));
            Store.UpdateReleases(cache => cache.Repos[tool.ReleaseKey] = new Release {
                Tag = "v2.0", Assets = { new Asset { Name = "other.zip" }, new Asset { Name = "current.zip" } }
            });
            var versions = new Dictionary<string, string> {
                ["old.zip"] = "v1.0", ["current.zip"] = "v2.0", ["other.zip"] = "v1.0", ["future.zip"] = "v3.0",
                ["previous/copy.zip"] = "v1.0", ["../outside.zip"] = "v1.0", ["unknown.zip"] = "unknown"
            };
            foreach (var name in versions.Keys.Append("mine.zip")) File.WriteAllText(Path.Combine(folder, name), "abc");
            File.WriteAllText(Downloads.VersionsFile(folder), Json.Write(versions));
            return folder;
        }

        public void CleanupOnlyDeletesApprovedOldDownloads()
        {
            var folder = PrepareDownloads();
            var review = DownloadCleanup.Preview(_session);
            Check.Equal(1, review.Count);
            Check.Equal(3L, review.Bytes);
            Check.True(review.Summary.Contains("old.zip") && File.Exists(Path.Combine(folder, "old.zip")), "pré-visualização sem apagar");
            review.Apply(_session);
            Check.True(!File.Exists(Path.Combine(folder, "old.zip")), "apagado");
            var index = Downloads.ReadVersions(folder);
            Check.True(!index.ContainsKey("old.zip"), "índice atualizado");
            foreach (var name in index.Keys.Append("mine.zip")) Check.True(File.Exists(Path.Combine(folder, name)), name);
            Check.Equal(0, DownloadCleanup.Preview(_session).Count);
        }

        public void CleanupSkipsChangedOrUnreviewedFiles()
        {
            var folder = PrepareDownloads();
            var review = DownloadCleanup.Preview(_session);
            File.WriteAllText(Path.Combine(folder, "old.zip"), "changed");
            File.WriteAllText(Path.Combine(folder, "second.zip"), "other");
            var index = Downloads.ReadVersions(folder);
            index["second.zip"] = "1.0";
            File.WriteAllText(Downloads.VersionsFile(folder), Json.Write(index));
            review.Apply(_session);
            Check.Equal("changed", File.ReadAllText(Path.Combine(folder, "old.zip")));
            Check.True(File.Exists(Path.Combine(folder, "second.zip")), "não estava na lista");
        }

        public void CleanupSkipsBadMetadataAndFailedChecks()
        {
            var folder = PrepareDownloads();
            var tool = _session.Overview.Find("orion").Tool;
            Store.Release(tool).Error = "offline";
            Check.Equal(0, DownloadCleanup.Preview(_session).Count);
            Store.Release(tool).Error = null;
            File.WriteAllText(Downloads.VersionsFile(folder), "{");
            Check.Equal(0, DownloadCleanup.Preview(_session).Count);
        }
    }
}
