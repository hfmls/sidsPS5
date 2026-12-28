using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>Lê por FTP o que está instalado na consola. Nunca escreve nada.</summary>
    static class Scanner
    {
        const int MaxPayloads = 60;
        /// <summary>Onde o ShadowMount+ procura apps; a primeira é a do disco interno.</summary>
        public static readonly string[] HomebrewFolders = { "/data/homebrew", "/mnt/ext1/homebrew", "/mnt/ext0/homebrew", "/mnt/usb0/homebrew" };
        /// <summary>Onde o Package Installer do nexHEN procura pacotes para instalar.</summary>
        public const string PackageFolder = "/data/pkgs";
        static readonly Regex TitleId = new Regex(@"^[A-Za-z]{4}\d{5}$");
        static readonly Regex FirmwareText = new Regex(@"^[^\n]{0,200}?\b(1[0-4]|[1-9])\.(\d\d)\b");
        static readonly string[] FirmwareFiles =
        {
            "/system_data/priv/mms/version.txt", "/system_data/priv/version.txt", "/system_data/version.txt",
            "/system_data/priv/etc/version.txt", "/system/common/etc/version", "/user/system/version.txt",
        };

        public static bool IsPs5Root(IEnumerable<RemoteItem> root) =>
            root.Any(i => i.Name.Equals("user", StringComparison.OrdinalIgnoreCase) || i.Name.Equals("data", StringComparison.OrdinalIgnoreCase));

        public static Scan Run(string host, int port, string user, string password, IEnumerable<Tool> tools, Report report)
        {
            report(5, T("A ligar à PS5…"));
            Func<FtpClient> connect = () => new FtpClient(host, port, user, password);
            using (var ftp = connect())
            {
                if (!IsPs5Root(ftp.List("/")))
                    throw new Ps5Exception(T("O FTP respondeu, mas não parece ser uma PS5. Confirma o IP e a porta."));
                var scan = new Scan { Host = host, Port = port, ScannedAt = Store.Now() };

                var services = Task.Run(() => Network.OpenPorts(host, Ports.Names.Keys));

                report(12, T("A ler a pasta de dados…"));
                scan.FirmwareAuto = ReadFirmware(ftp);
                var data = ftp.ListOrEmpty("/data");
                string Folder(string name) =>
                    data.Where(i => i.IsFolder && i.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(i => "/data/" + i.Name).FirstOrDefault();

                scan.Nexhen = ReadEnabler(ftp, Folder("nexHEN"), "nexHEN");
                scan.Etahen = ReadEnabler(ftp, Folder("etaHEN"), "etaHEN");
                if (Folder("ps5_autoloader") is string autoloader)
                    scan.Autoloader = new Autoloader { Present = true, Files = Names(ftp, autoloader) };

                report(30, T("A ler o homebrew…"));
                ReadHomebrew(ftp, scan);

                report(40, T("A procurar payloads…"));
                scan.Data.PayloadFiles = FindPayloads(ftp, data, Folder);

                ReadApps(ftp, connect, scan, report);

                report(92, T("A confirmar versões…"));
                ReadVersionFiles(ftp, scan, tools);
                scan.ServicesOpen = services.Result;
                ReadWebVersions(scan);
                report(100, T("Análise concluída."));
                return scan;
            }
        }

        static string ReadFirmware(FtpClient ftp)
        {
            foreach (var path in FirmwareFiles)
            {
                var match = FirmwareText.Match(ftp.ReadText(path, 512) ?? "");
                if (match.Success) return $"{match.Groups[1].Value}.{match.Groups[2].Value}";
            }
            return null;
        }

        static Enabler ReadEnabler(FtpClient ftp, string folder, string name)
        {
            var result = new Enabler();
            if (folder == null) return result;
            result.Present = true;
            result.Files = ftp.ListOrEmpty(folder).Where(i => !i.IsFolder).Select(i => i.Name).ToList();
            result.Plugins = Names(ftp, folder + "/plugins");
            result.Payloads = Names(ftp, folder + "/payloads");
            result.CrashLog = result.Files.Any(f => f.Equals(name + "_crash.log", StringComparison.OrdinalIgnoreCase));

            var ini = result.Files.Where(f => Regex.IsMatch(f, @"^config.*\.ini$", RegexOptions.IgnoreCase)).OrderBy(f => f.Length).FirstOrDefault();
            if (ini != null)
            {
                result.ConfigFile = $"{folder}/{ini}";
                result.Config = ParseIni(ftp.ReadText(result.ConfigFile, 32768) ?? "");
            }

            // Os registos mais recentes são os últimos por ordem de nome; a pasta logs tem prioridade.
            var logs = Names(ftp, folder + "/logs").Select(f => $"{folder}/logs/{f}").Reverse().Concat(result.Files.Select(f => $"{folder}/{f}").Reverse())
                .Where(f => f.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && !f.EndsWith("_crash.log", StringComparison.OrdinalIgnoreCase));
            foreach (var log in logs.Take(3))
            {
                var match = Regex.Match(ftp.ReadText(log, 65536) ?? "", name + @"[^\d\n]{0,16}v?(\d+\.\d+(?:\.\d+)?[A-Za-z]?)", RegexOptions.IgnoreCase);
                if (!match.Success) continue;
                result.VersionHint = match.Groups[1].Value;
                break;
            }
            return result;
        }

        internal static Dictionary<string, string> ParseIni(string text)
        {
            var result = new Dictionary<string, string>();
            foreach (var line in text.Split('\n').Select(l => l.Trim()))
            {
                var equals = line.IndexOf('=');
                if (equals > 0 && "#;[".IndexOf(line[0]) < 0) result[line.Substring(0, equals).Trim()] = line.Substring(equals + 1).Trim();
            }
            return result;
        }

        static void ReadHomebrew(FtpClient ftp, Scan scan)
        {
            foreach (var location in HomebrewFolders.Concat(new[] { PackageFolder }))
                foreach (var item in ftp.ListOrEmpty(location))
                {
                    if (!item.IsFolder)
                    {
                        scan.HomebrewFiles.Add(new RemoteFile { Name = item.Name, Location = location, Size = item.Size });
                        continue;
                    }
                    if (location == PackageFolder) continue;
                    var folder = new HomebrewFolder { Name = item.Name, Location = location };
                    var param = ftp.ReadText(folder.Path + "/sce_sys/param.json", 65536);
                    if (param != null)
                    {
                        var app = AppMetadata.FromJson(param);
                        folder.Tid = app.Tid;
                        folder.AppName = app.Name;
                        folder.Version = app.Version;
                    }
                    scan.Homebrew.Add(folder);
                }
        }

        static List<PayloadFile> FindPayloads(FtpClient ftp, List<RemoteItem> data, Func<string, string> folder)
        {
            var found = new Dictionary<string, PayloadFile>();
            void Search(string path, IEnumerable<RemoteItem> items, int depth)
            {
                foreach (var item in items)
                {
                    if (found.Count >= MaxPayloads) return;
                    var full = $"{path}/{item.Name}";
                    if (item.IsFolder) { if (depth > 0) Search(full, ftp.ListOrEmpty(full), depth - 1); }
                    else if (Regex.IsMatch(item.Name, @"\.(elf|bin)$", RegexOptions.IgnoreCase))
                        found[full] = new PayloadFile { Name = item.Name, Path = full, Size = item.Size };
                }
            }
            Search("/data", data, 0);
            foreach (var name in new[] { "payloads", "payload", "elfldr" })
                if (folder(name) is string path) Search(path, ftp.ListOrEmpty(path), 0);
            foreach (var name in new[] { "nexHEN", "etaHEN" })
                if (folder(name) is string path)
                    foreach (var sub in new[] { "/payloads", "/plugins" }) Search(path + sub, ftp.ListOrEmpty(path + sub), 0);
            if (folder("pldmgr") is string manager)
                foreach (var sub in new[] { "/payloads", "/local", "/repo" }) Search(manager + sub, ftp.ListOrEmpty(manager + sub), 3);
            return found.Values.ToList();
        }

        static void ReadApps(FtpClient ftp, Func<FtpClient> connect, Scan scan, Report report)
        {
            var meta = TitleIds(ftp, "/user/appmeta");
            var all = meta.Union(TitleIds(ftp, "/user/app")).OrderBy(t => t).ToList();
            var apps = new ConcurrentDictionary<string, InstalledApp>();
            void Read(FtpClient own, string tid)
            {
                apps[tid] = ReadApp(own, tid, meta.Contains(tid));
                report(45 + 45 * apps.Count / all.Count, T("A ler as aplicações… {0} de {1}", apps.Count, all.Count));
            }

            var queue = new ConcurrentQueue<string>(all);
            void Work()
            {
                try
                {
                    using (var own = connect())
                        while (queue.TryDequeue(out var tid)) Read(own, tid);
                }
                catch (Ps5Exception) { } // O que ficar por ler é tratado a seguir, na ligação principal.
            }
            Task.WaitAll(Enumerable.Range(0, Math.Min(4, all.Count)).Select(_ => Task.Run((Action)Work)).ToArray());

            // Com várias ligações o servidor pode recusar ou devolver vazio de passagem: relê essas apps uma a uma.
            try
            {
                foreach (var tid in all)
                    if (!apps.TryGetValue(tid, out var app) || app.Name == null && app.Version == null && app.PkgName == null) Read(ftp, tid);
            }
            catch (Ps5Exception)
            {
                scan.Warnings.Add(T("A ligação caiu a meio: algumas aplicações aparecem sem nome nem versão. Analisa de novo."));
            }
            scan.Apps = all.Select(tid => apps.TryGetValue(tid, out var app) ? app : new InstalledApp { Tid = tid })
                .OrderBy(a => a.Name ?? a.Tid, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static HashSet<string> TitleIds(FtpClient ftp, string path) =>
            new HashSet<string>(ftp.ListOrEmpty(path).Where(i => i.IsFolder && TitleId.IsMatch(i.Name)).Select(i => i.Name));

        static InstalledApp ReadApp(FtpClient ftp, string tid, bool hasMeta)
        {
            var app = new InstalledApp { Tid = tid };
            foreach (var folder in hasMeta ? new[] { $"/user/appmeta/{tid}", $"/user/app/{tid}/sce_sys" } : new[] { $"/user/app/{tid}/sce_sys" })
            {
                if (app.Name != null && app.Version != null) break;
                var json = ftp.ReadText(folder + "/param.json", 65536);
                Fill(app, json != null ? AppMetadata.FromJson(json) : AppMetadata.FromSfo(ftp.ReadHead(folder + "/param.sfo", 65536)));
            }
            if (app.Name == null || app.Version == null) app.PkgName = AppMetadata.SourcePackage(ftp.ReadText($"/user/app/{tid}/app.json", 16384));
            return app;
        }

        static void Fill(InstalledApp app, InstalledApp found)
        {
            app.Name = app.Name ?? found.Name;
            app.Version = app.Version ?? found.Version;
        }

        static void ReadVersionFiles(FtpClient ftp, Scan scan, IEnumerable<Tool> tools)
        {
            foreach (var tool in tools)
                foreach (var probe in tool.VersionProbes)
                {
                    var match = Regex.Match(ftp.ReadText(probe.Path, 4096) ?? "", probe.Regex);
                    if (!match.Success) continue;
                    scan.VersionHints[tool.Id] = match.Groups[1].Value.Trim();
                    scan.VersionHintPaths[tool.Id] = probe.Path;
                }
        }

        /// <summary>Alguns serviços dizem a versão na própria página web.</summary>
        static void ReadWebVersions(Scan scan)
        {
            void Probe(int port, string id, string path, Func<string, string> read)
            {
                if (!scan.ServicesOpen.Contains(port)) return;
                var url = $"http://{scan.Host}:{port}{path}";
                try
                {
                    var version = read(port == Ports.ShadowMount ? Http.PostJson(url, "{}", 4000) : Http.GetText(url, timeout: 4000));
                    if (string.IsNullOrEmpty(version)) return;
                    scan.VersionHints[id] = version;
                    scan.VersionHintPaths[id] = url;
                }
                catch (Exception e) when (e is FormatException || Http.IsNetworkError(e)) { }
            }
            Probe(Ports.PatchDl, "patchdl", "/api/status", text => Json.Text(Json.Parse(text), "version"));
            Probe(Ports.ShadowMount, "ShadowMount+", "/api/v1/version", text => Json.Text(Json.Parse(text), "shadowmount_version"));
            Probe(Ports.PayloadManager, "ps5-payload-manager", "/", text =>
                Regex.Match(text, @"<title>[^<]*Payload Manager\s+v?([0-9][0-9A-Za-z._-]*)", RegexOptions.IgnoreCase).Groups[1].Value.TrimEnd('.'));
        }

        static List<string> Names(FtpClient ftp, string path) => ftp.ListOrEmpty(path).Select(i => i.Name).ToList();
    }

    /// <summary>Nome e versão de uma app a partir de param.json, param.sfo ou app.json.</summary>
    static class AppMetadata
    {
        public static InstalledApp FromJson(string text)
        {
            var app = new InstalledApp();
            object root;
            try { root = Json.Parse(text); } catch (FormatException) { return app; }
            app.Tid = Json.Text(root, "titleId", "titleID", "title_id", "TITLE_ID");
            app.Name = Json.Text(root, "titleName", "name", "TITLE", "title") ?? LocalizedName(root);
            app.Version = Json.Text(root, "contentVersion", "version", "appVer", "APP_VER", "VERSION");
            return app;
        }

        static string LocalizedName(object root)
        {
            if (Json.AsObject(root) == null || !Json.AsObject(root).TryGetValue("localizedParameters", out var value)) return null;
            var languages = Json.AsObject(value);
            if (languages == null) return null;
            // Primeiro o idioma da app, depois o inglês e o idioma original do jogo.
            var order = new[] { Lang.Current.Culture.Name }.Concat(languages.Keys.Where(l => l.StartsWith(Lang.Current.Code)))
                .Concat(new[] { "en-US", "en-GB", Json.Text(languages, "defaultLanguage") ?? "" }).Concat(languages.Keys);
            return order.Where(languages.ContainsKey).Select(l => Json.Text(languages[l], "titleName", "name")).FirstOrDefault(n => n != null);
        }

        /// <summary>Formato PSF da Sony: cabeçalho, índice de 16 bytes por entrada, chaves e dados.</summary>
        public static InstalledApp FromSfo(byte[] raw)
        {
            var app = new InstalledApp();
            if (raw == null || raw.Length < 20 || Encoding.ASCII.GetString(raw, 0, 4) != "\0PSF") return app;
            long keys = BitConverter.ToUInt32(raw, 8), data = BitConverter.ToUInt32(raw, 12), count = BitConverter.ToUInt32(raw, 16);
            var values = new Dictionary<string, object>();
            for (var i = 0; i < Math.Min(count, 200) && 20 + i * 16 + 16 <= raw.Length; i++)
            {
                var entry = 20 + i * 16;
                var key = ReadString(raw, keys + BitConverter.ToUInt16(raw, entry), raw.Length);
                if (BitConverter.ToUInt16(raw, entry + 2) != 0x0404)
                    values[key] = ReadString(raw, data + BitConverter.ToUInt32(raw, entry + 12), BitConverter.ToUInt32(raw, entry + 4));
            }
            app.Tid = Json.Text(values, "TITLE_ID");
            app.Name = Json.Text(values, "TITLE");
            app.Version = Json.Text(values, "APP_VER", "VERSION");
            return app;
        }

        static string ReadString(byte[] raw, long start, long maxLength)
        {
            if (start >= raw.Length) return "";
            var end = start;
            while (end < raw.Length && end - start < maxLength && raw[end] != 0) end++;
            return Encoding.UTF8.GetString(raw, (int)start, (int)(end - start));
        }

        /// <summary>Nome do pacote de onde a app foi instalada (app.json → pieces[].url).</summary>
        public static string SourcePackage(string text)
        {
            if (text == null) return null;
            object root;
            try { root = Json.Parse(text); } catch (FormatException) { return null; }
            if (Json.AsObject(root) == null || !Json.AsObject(root).TryGetValue("pieces", out var pieces)) return null;
            return (pieces as List<object> ?? new List<object>())
                .Select(p => (Json.Text(p, "url") ?? "").Replace('\\', '/').Split('/').Last())
                .FirstOrDefault(n => Regex.IsMatch(n, @"\.(pkg|exfat|zip)$", RegexOptions.IgnoreCase));
        }
    }
}
