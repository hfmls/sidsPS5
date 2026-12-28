using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    // Só ficheiros de configuração da pasta que o utilizador abriu. Não extrair caminhos vindos do ZIP.
    sealed class ConfigBackup
    {
        const int MaxCount = 100, MaxFile = 2 * 1024 * 1024, MaxTotal = 16 * 1024 * 1024;
        const string Index = "sidsPS5-settings.json";
        static readonly string[] Extensions = { ".ini", ".cfg", ".conf", ".json", ".toml", ".xml", ".yaml", ".yml", ".properties" };
        readonly Dictionary<string, byte[]> _files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        public string Folder { get; private set; }
        public string Summary => Folder + "\n\n" + string.Join("\n", _files.Select(p => $"{p.Key}  ·  {p.Value.Length:N0} B"));
        public string RestorePrompt(string host) => T("Repor estas configurações em {0}? Os ficheiros com o mesmo nome serão substituídos.", host) + "\n\n" + Summary;

        class Manifest
        {
            public string Folder { get; set; }
            public Dictionary<string, string> Sha256 { get; set; }
        }

        public static bool Allowed(string folder) => Session.ValidFolder(folder) && !RemotePath.IsSystem(folder)
            && !folder.Contains("\\") && folder != "/data" && folder != "/user/data" && !RemotePath.IsFixed(folder);

        static bool Setting(string name) => !string.IsNullOrEmpty(name) && !name.Any(char.IsControl) &&
            RemotePath.NameProblem(name) == null && !name.StartsWith(".", StringComparison.Ordinal) &&
            !new[] { "param.json", "app.json", Index }.Contains(name, StringComparer.OrdinalIgnoreCase) &&
            Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

        static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }

        static Ps5Exception Invalid() => new Ps5Exception(T("A cópia está danificada, é demasiado grande ou pertence a outra pasta."));
        static void CheckFolder(string folder)
        {
            if (!Allowed(folder)) throw new Ps5Exception(T("Abre a pasta de configurações da app em /data, /user/data ou num disco externo."));
        }

        public static ConfigBackup Capture(FtpClient ftp, string folder, Report report)
        {
            CheckFolder(folder);
            var result = new ConfigBackup { Folder = folder };
            var files = ftp.List(folder).Where(f => !f.IsFolder && Setting(f.Name)).ToList();
            if (files.Count == 0) throw new Ps5Exception(T("Não encontrei ficheiros de configuração nesta pasta."));
            if (files.Count > MaxCount || files.Any(f => f.Size < 0 || f.Size > MaxFile) || files.Sum(f => f.Size) > MaxTotal)
                throw Invalid();
            foreach (var file in files)
            {
                report(100 * result._files.Count / files.Count, file.Name);
                var data = ftp.ReadHead(RemotePath.Join(folder, file.Name), (int)file.Size + 1);
                if (data == null || data.Length != file.Size || result._files.ContainsKey(file.Name)) throw Invalid();
                result._files.Add(file.Name, data);
            }
            return result;
        }

        public void Save(string path)
        {
            var temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
                {
                    void Write(string name, byte[] bytes)
                    {
                        using (var output = zip.CreateEntry(name, CompressionLevel.Fastest).Open())
                            output.Write(bytes, 0, bytes.Length);
                    }
                    var info = new Manifest { Folder = Folder, Sha256 = _files.ToDictionary(p => p.Key, p => Hash(p.Value)) };
                    Write(Index, Encoding.UTF8.GetBytes(Json.Write(info)));
                    foreach (var pair in _files) Write("settings/" + pair.Key, pair.Value);
                }
                Store.Swap(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        static byte[] Read(ZipArchiveEntry entry, int limit)
        {
            if (entry == null || entry.Length > limit) throw Invalid();
            using (var input = entry.Open())
            {
                var bytes = new byte[(int)entry.Length];
                for (int i = 0, n; i < bytes.Length; i += n)
                {
                    n = input.Read(bytes, i, bytes.Length - i);
                    if (n <= 0) throw Invalid();
                }
                if (input.ReadByte() != -1) throw Invalid();
                return bytes;
            }
        }

        public static ConfigBackup Open(string path, string folder)
        {
            CheckFolder(folder);
            try
            {
                using (var file = File.OpenRead(path))
                {
                    if (file.Length > MaxTotal + 1024 * 1024) throw Invalid();
                    using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
                    {
                        var manifest = Json.Read<Manifest>(Encoding.UTF8.GetString(Read(zip.GetEntry(Index), 65536)));
                        if (manifest?.Folder != folder || manifest.Sha256 == null || manifest.Sha256.Count == 0 ||
                            manifest.Sha256.Count > MaxCount || zip.Entries.Count != manifest.Sha256.Count + 1) throw Invalid();
                        var result = new ConfigBackup { Folder = folder };
                        int left = MaxTotal;
                        foreach (var pair in manifest.Sha256)
                        {
                            if (!Setting(pair.Key) || result._files.ContainsKey(pair.Key)) throw Invalid();
                            var bytes = Read(zip.GetEntry("settings/" + pair.Key), Math.Min(left, MaxFile));
                            if (Hash(bytes) != pair.Value) throw Invalid();
                            left -= bytes.Length;
                            result._files.Add(pair.Key, bytes);
                        }
                        return result;
                    }
                }
            }
            catch (Exception e) when (e is InvalidDataException || e is FormatException) { throw Invalid(); }
        }

        // Só após confirmação. Usar os mesmos bytes verificados e a troca por ficheiro do cliente FTP.
        public void Restore(FtpClient ftp, Report report)
        {
            using (var temp = new ZipWorkspace())
            {
                var path = Path.Combine(temp.Folder, "settings");
                var i = 0;
                foreach (var pair in _files)
                {
                    report(100 * i++ / _files.Count, pair.Key);
                    File.WriteAllBytes(path, pair.Value);
                    ftp.Upload(path, RemotePath.Join(Folder, pair.Key));
                }
            }
        }
    }
}
