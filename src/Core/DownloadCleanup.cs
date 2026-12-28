using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>Pré-visualização local. Nunca percorre subpastas nem segue atalhos.</summary>
    sealed class DownloadCleanup
    {
        sealed class Entry
        {
            public string Path, Tool, Version;
            public long Size;
            public DateTime Modified;
        }

        readonly List<Entry> _files = new List<Entry>();
        public int Count => _files.Count;
        public long Bytes => _files.Sum(f => f.Size);
        public string Summary => Count == 0 ? T("Não há downloads antigos para limpar.") :
            T("Apagar {0} ficheiros antigos deste computador ({1})? As versões atuais e as cópias de segurança ficam guardadas.", Count, Size(Bytes))
            + "\n\n" + string.Join("\n", _files.Select(f => $"{f.Tool}  ·  {f.Version}  ·  {Path.GetFileName(f.Path)}  ·  {Size(f.Size)}"));

        static string Size(long bytes) => bytes < 1024 ? bytes + " B" : bytes < 1024 * 1024
            ? $"{bytes / 1024d:0.#} KB" : $"{bytes / 1048576d:0.#} MB";

        static bool Regular(FileSystemInfo item) => item.Exists && (item.Attributes & FileAttributes.ReparsePoint) == 0;

        public static DownloadCleanup Preview(Session session)
        {
            var result = new DownloadCleanup();
            var store = session.Store;
            lock (store.Lock)
            {
                if (!Regular(new DirectoryInfo(store.Downloads))) return result;
                foreach (var tool in session.Catalog.Tools)
                {
                    var latest = store.Release(tool);
                    if (latest?.Available != true || latest.IsCommit || !string.IsNullOrEmpty(latest.Error)) continue;
                    if (string.IsNullOrEmpty(tool.Id) || tool.Id != Downloads.SafeName(tool.Id)) continue;
                    var folder = Path.Combine(store.Downloads, tool.Id);
                    var index = new FileInfo(Downloads.VersionsFile(folder));
                    if (!Regular(new DirectoryInfo(folder)) || !Regular(index)) continue;
                    foreach (var pair in Downloads.ReadVersions(folder))
                    {
                        var name = pair.Key;
                        if (name != Downloads.SafeName(name) || name.StartsWith(".", StringComparison.Ordinal)
                            || Versions.Compare(pair.Value, latest.Tag) != -1
                            || latest.Assets.Any(a => string.Equals(name, Downloads.SafeName(a.Name), StringComparison.OrdinalIgnoreCase))) continue;
                        var file = new FileInfo(Path.Combine(folder, name));
                        if (!Regular(file) || file.IsReadOnly || file.LastWriteTimeUtc > index.LastWriteTimeUtc) continue;
                        result._files.Add(new Entry { Path = file.FullName, Tool = tool.Name, Version = pair.Value,
                            Size = file.Length, Modified = file.LastWriteTimeUtc });
                    }
                }
            }
            return result;
        }

        // A lista pode mudar enquanto a confirmação está aberta. Nunca alargar a seleção já apresentada.
        public string Apply(Session session)
        {
            long bytes = 0;
            int deleted = 0;
            lock (session.Store.Lock)
            {
                var approved = _files.ToDictionary(f => f.Path);
                var removed = new List<string>();
                foreach (var file in Preview(session)._files)
                {
                    if (!approved.TryGetValue(file.Path, out var old) || old.Version != file.Version ||
                        old.Size != file.Size || old.Modified != file.Modified) continue;
                    try
                    {
                        File.Delete(file.Path);
                        removed.Add(file.Path);
                        bytes += file.Size;
                        deleted++;
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
                }
                foreach (var group in removed.GroupBy(path => Path.GetDirectoryName(path)))
                {
                    var folder = group.Key;
                    var index = Downloads.VersionsFile(folder);
                    if (!Regular(new DirectoryInfo(folder)) || !Regular(new FileInfo(index))) continue;
                    var versions = Downloads.ReadVersions(folder);
                    if (versions.Count == 0) continue;
                    foreach (var path in group) versions.Remove(Path.GetFileName(path));
                    var temp = index + "." + Guid.NewGuid().ToString("N");
                    try
                    {
                        File.WriteAllText(temp, Json.Write(versions));
                        Store.Swap(temp, index);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is Ps5Exception)
                    { Store.Log(session.Store.Folder, e); }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
            }
            return T("Libertaste {0}.", Size(bytes)) + (Count == deleted ? "" : " " + T("Alguns ficheiros mudaram ou estão em uso e foram mantidos."));
        }
    }
}
