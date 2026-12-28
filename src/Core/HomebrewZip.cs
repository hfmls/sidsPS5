using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>Uma app por ZIP. O destino vem do ID da app, nunca do nome do ficheiro descarregado.</summary>
    static class HomebrewZip
    {
        const string Param = "sce_sys/param.json";
        const long MaxBytes = 2L * 1024 * 1024 * 1024;
        const int MaxEntries = 20000;
        static readonly Regex TitleId = new Regex(@"\APPSA[0-9]{5}\z");
        static readonly Regex Device = new Regex(@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])\s*(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Os ZIP comuns continuam a poder ser enviados como ficheiros.</summary>
        public static InstalledApp Inspect(string path) => Read(path, null, null, null);

        /// <summary>Volta a verificar o ID confirmado, inclusive se o ZIP tiver mudado desde a pergunta.</summary>
        public static string Extract(string path, string expected, string temp, Report report)
        {
            Read(path, expected, temp, report);
            return Path.Combine(temp, expected);
        }

        static InstalledApp Read(string path, string expected, string temp, Report report)
        {
            try
            {
                using (var file = File.OpenRead(path))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
                {
                    if (zip.Entries.Count > MaxEntries) throw TooLarge();
                    var metadata = zip.Entries.Where(e => e.FullName == Param || e.FullName.EndsWith("/" + Param, StringComparison.Ordinal)).ToList();
                    if (metadata.Count == 0 && expected == null) return null;
                    if (metadata.Count != 1 || metadata[0].Length > 65536) throw Invalid();
                    var entry = metadata[0];
                    var prefix = entry.FullName.Substring(0, entry.FullName.Length - Param.Length);
                    var app = Metadata(entry);
                    if (!TitleId.IsMatch(app.Tid ?? "") || expected != null && app.Tid != expected ||
                        prefix != "" && RemotePath.Name(prefix.TrimEnd('/')) != app.Tid ||
                        !(zip.GetEntry(prefix + "eboot.bin")?.Length > 0)) throw Invalid();

                    // Alguns projetos põem a pasta PPSA dentro de outra com o nome da versão.
                    var entries = Validate(zip, prefix);
                    if (temp != null) Unpack(entries, prefix, Path.Combine(temp, app.Tid), report);
                    return app;
                }
            }
            catch (InvalidDataException e) { throw Invalid(e); }
            catch (FormatException e) { throw Invalid(e); }
        }

        static InstalledApp Metadata(ZipArchiveEntry entry)
        {
            using (var bytes = new MemoryStream())
            {
                Copy(entry, bytes, new byte[8192], null);
                var text = Encoding.UTF8.GetString(bytes.ToArray());
                var drm = Json.Text(Json.Parse(text), "applicationDrmType");
                if (drm != null && !string.Equals(drm, "free", StringComparison.OrdinalIgnoreCase)) throw Invalid();
                return AppMetadata.FromJson(text);
            }
        }

        static List<ZipArchiveEntry> Validate(ZipArchive zip, string prefix)
        {
            var entries = new List<ZipArchiveEntry>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName;
                var folder = name.EndsWith("/", StringComparison.Ordinal);
                var path = folder ? name.Substring(0, name.Length - 1) : name;
                var parts = path.Split('/');
                var type = (entry.ExternalAttributes >> 16) & 0xf000;
                if (type != 0 && type != (folder ? 0x4000 : 0x8000) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                    !names.Add(path) || parts.Length > 40 || parts.Any(p => RemotePath.NameProblem(p) != null ||
                        p.TrimEnd('.', ' ') != p || Device.IsMatch(p)) || folder && entry.Length != 0) throw Invalid();
                if (folder && prefix.StartsWith(name, StringComparison.Ordinal)) continue;
                if (!name.StartsWith(prefix, StringComparison.Ordinal)) throw Invalid();
                if (entry.Length < 0 || entry.Length > MaxBytes - total) throw TooLarge();
                total += entry.Length;
                entries.Add(entry);
            }
            return entries;
        }

        static void Unpack(List<ZipArchiveEntry> entries, string prefix, string target, Report report)
        {
            var root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
            var buffer = new byte[81920];
            var total = entries.Sum(e => e.Length);
            var drive = DriveInfo.GetDrives().Where(d => root.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.Name.Length).FirstOrDefault();
            if (drive != null && drive.IsReady && drive.AvailableFreeSpace < total)
                throw new Ps5Exception(T("O disco {0} não tem espaço suficiente: são precisos {1} e só há {2} livres.", drive.Name, total + " B", drive.AvailableFreeSpace + " B"));
            long done = 0;
            foreach (var entry in entries)
            {
                var path = Path.GetFullPath(Path.Combine(root, entry.FullName.Substring(prefix.Length)));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw Invalid();
                if (entry.Name == "") { Directory.CreateDirectory(path); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var message = T("A extrair {0}…", entry.Name);
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    Copy(entry, output, buffer, n => { done += n; report(55 + (int)(10 * done / total), message); });
            }
        }

        // Não confiar apenas no tamanho anunciado no índice do ZIP.
        static void Copy(ZipArchiveEntry entry, Stream output, byte[] buffer, Action<int> progress)
        {
            using (var input = entry.Open())
            {
                long remaining = entry.Length;
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if ((remaining -= n) < 0) throw Invalid();
                    output.Write(buffer, 0, n);
                    progress?.Invoke(n);
                }
                if (remaining != 0) throw Invalid();
            }
        }

        internal static Ps5Exception Invalid(Exception inner = null) =>
            new Ps5Exception(T("O ZIP tem de conter uma única app homebrew com eboot.bin e sce_sys/param.json. Confirma o ID da app e se o ZIP está completo."), inner);

        static Ps5Exception TooLarge() => new Ps5Exception(T("O ZIP ultrapassa o limite de 20 000 entradas ou 2 GB depois de extraído."));
    }

    /// <summary>Pasta exclusiva desta operação. Também sai ao cancelar ou em caso de erro.</summary>
    sealed class ZipWorkspace : IDisposable
    {
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), "sidsPS5-" + Guid.NewGuid().ToString("N"));
        public ZipWorkspace() => Directory.CreateDirectory(Folder);
        public void Dispose()
        {
            try { Directory.Delete(Folder, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
