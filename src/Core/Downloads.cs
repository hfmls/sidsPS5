using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>Ficheiros descarregados em userdata/downloads/&lt;ferramenta&gt;.</summary>
    static class Downloads
    {
        const int MaxNameLength = 120;

        /// <summary>Caminho do ficheiro já descarregado desta versão, ou null.</summary>
        public static string Find(Store store, Tool tool, Release release, Asset asset)
        {
            if (release?.Available != true || asset == null) return null;
            var file = new FileInfo(PathFor(store, tool, asset));
            if (!file.Exists || file.Length == 0) return null;
            var size = asset.Size ?? (release.AssetSizes.TryGetValue(asset.Name, out var known) ? known : file.Length);
            if (file.Length != size) return null;
            return ReadVersions(file.DirectoryName).TryGetValue(file.Name, out var version) && version == VersionOf(release) ? file.FullName : null;
        }

        /// <summary>Descarrega o ficheiro, ou reutiliza o que já existe desta versão.</summary>
        public static string Get(Store store, Tool tool, Release release, Asset asset, Action<long, long> progress)
        {
            var ready = Find(store, tool, release, asset);
            if (ready != null) return ready;
            store.Config.RequireOnline();
            var path = PathFor(store, tool, asset);
            var folder = Path.GetDirectoryName(path);
            try
            {
                Directory.CreateDirectory(folder);
                if (tool.ZipTitleId != null && asset.Name == Releases.PickAsset(tool, release)?.Name)
                    DownloadZip(tool, release, asset, path, progress);
                else Http.Download(asset.Url, path, progress);
                // A fotografia do estado lê estes ficheiros com o mesmo lock.
                lock (store.Lock)
                {
                    var versions = ReadVersions(folder);
                    versions[Path.GetFileName(path)] = VersionOf(release);
                    File.WriteAllText(VersionsFile(folder), Json.Write(versions));
                }
                return Find(store, tool, release, asset)
                    ?? throw new Ps5Exception(T("O ficheiro {0} chegou com um tamanho diferente do anunciado. Carrega em «Verificar agora», no Início, e tenta de novo.", asset.Name));
            }
            catch (WebException e) when ((e.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.NotFound)
            {
                throw new Ps5Exception(T("{0} já não está na página do projeto: foi retirado ou saiu outra versão. Carrega em «Verificar agora», no Início, e tenta de novo.", asset.Name), e);
            }
            catch (Exception e) when (Http.IsNetworkError(e))
            {
                throw new Ps5Exception(T("Não consegui descarregar {0}: {1}. Tenta de novo; se continuar, confirma a ligação à Internet.", asset.Name, Http.Explain(e)), e);
            }
        }

        static string Backup(string folder, Tool tool) => Path.Combine(folder, "previous", tool.ZipTitleId + ".zip");

        public static string PreviousZip(Store store, Tool tool)
        {
            if (tool.ZipTitleId == null) return null;
            var path = Backup(Path.Combine(store.Downloads, tool.Id), tool);
            return File.Exists(path) ? path : null;
        }

        // Só guardamos a versão anterior descarregada pela app, nunca dados lidos da consola.
        static void DownloadZip(Tool tool, Release release, Asset asset, string path, Action<long, long> progress)
        {
            var folder = Path.GetDirectoryName(path);
            var next = path + ".new";
            try
            {
                Http.Download(asset.Url, next, progress);
                if (asset.Size != null && new FileInfo(next).Length != asset.Size || HomebrewZip.Inspect(next)?.Tid != tool.ZipTitleId)
                    throw HomebrewZip.Invalid();
                var versions = ReadVersions(folder);
                var old = new DirectoryInfo(folder).EnumerateFiles("*.zip")
                    .Where(f => versions.TryGetValue(f.Name, out var version) && version != VersionOf(release) &&
                        Regex.IsMatch(f.Name, tool.Asset[tool.MainRole], RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                if (old != null)
                {
                    var backup = Backup(folder, tool);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup));
                    try
                    {
                        File.Copy(old.FullName, backup + ".new", true);
                        Store.Swap(backup + ".new", backup);
                    }
                    finally { File.Delete(backup + ".new"); }
                }
                Store.Swap(next, path);
            }
            finally { File.Delete(next); }
        }

        /// <summary>O nome vem da Internet: fica só um nome simples, válido no Windows e com a extensão original.</summary>
        internal static string SafeName(string name)
        {
            name = Regex.Replace(name ?? "", @"[\\/:*?""<>|\x00-\x1F]+", "_");
            name = name.Substring(Math.Max(0, name.Length - MaxNameLength)).Trim(' ', '.');
            if (Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM\d|LPT\d)\s*(\.|$)", RegexOptions.IgnoreCase)) name = "_" + name;
            return name == "" ? "ficheiro" : name;
        }

        static string PathFor(Store store, Tool tool, Asset asset) => Path.Combine(store.Downloads, tool.Id, SafeName(asset.Name));

        internal static string VersionsFile(string folder) => Path.Combine(folder, ".versions.json");

        /// <summary>Uma tag sem número («latest», «preview») é reutilizada em cada publicação: só a data as distingue.</summary>
        internal static string VersionOf(Release release) =>
            release.Tag.Any(char.IsDigit) ? release.Tag : $"{release.Tag} {release.Date}".Trim();

        /// <summary>Versão de cada ficheiro da pasta. Se não for legível, os ficheiros voltam a ser descarregados.</summary>
        internal static Dictionary<string, string> ReadVersions(string folder)
        {
            try
            {
                if (File.Exists(VersionsFile(folder)) && Json.Read<Dictionary<string, string>>(File.ReadAllText(VersionsFile(folder))) is Dictionary<string, string> versions)
                    return versions;
            }
            catch (Exception e) when (e is FormatException || e is IOException || e is UnauthorizedAccessException) { }
            return new Dictionary<string, string>();
        }
    }
}
