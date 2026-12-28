using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    // O formato portátil não tem campos para credenciais nem para a ligação em uso.
    sealed class Preferences
    {
        const string Schema = "sidsPS5.preferences/1";
        const int Limit = 1024 * 1024;
        public string Format { get; set; }
        public string Language { get; set; }
        public int CheckHours { get; set; }
        public bool AutoUpdateApp { get; set; }
        public bool OfflineMode { get; set; }
        public bool NotifyTransfers { get; set; }
        public bool AnonymousReport { get; set; }
        public List<string> FavoriteTools { get; set; }
        public Dictionary<string, List<string>> FavoriteFolders { get; set; }
        public Dictionary<string, string> IgnoredVersions { get; set; }
        public List<Profile> Profiles { get; set; }

        public sealed class Profile
        {
            public string Name { get; set; }
            public string Ip { get; set; }
            public int Port { get; set; }
            public string Firmware { get; set; }
        }

        public static string Disclosure => T("Inclui IPs, nomes de perfis e pastas favoritas. Exclui utilizadores FTP, palavras-passe e tokens.");
        public string Summary => T("Aplicar as preferências e juntar os favoritos e perfis? Os perfis com o mesmo nome ficam como estão.") +
            "\n\n" + T("Modo offline") + " · " + (OfflineMode ? "✓" : "—") + "\n" +
            T("Atualizar o sidsPS5 automaticamente") + " · " + (AutoUpdateApp ? "✓" : "—") +
            "\n" + T("Relatório anónimo") + " · " + (AnonymousReport ? "✓" : "—");

        public static void Export(Store store, string path)
        {
            string json;
            lock (store.Lock)
            {
                var c = store.Config;
                json = Json.Write(new Preferences
                {
                    Format = Schema, Language = c.Language, CheckHours = c.CheckHours, AutoUpdateApp = c.AutoUpdateApp,
                    OfflineMode = c.OfflineMode, AnonymousReport = c.AnonymousReport, NotifyTransfers = c.NotifyTransfers,
                    FavoriteTools = c.FavoriteTools, FavoriteFolders = c.FavoriteFolders, IgnoredVersions = c.IgnoredVersions,
                    Profiles = c.Profiles.Select(p => new Profile { Name = p.Name, Ip = p.Ps5Ip,
                        Port = p.Ps5FtpPort, Firmware = p.Ps5Firmware }).ToList()
                });
            }
            if (System.Text.Encoding.UTF8.GetByteCount(json) > Limit) throw Invalid();
            var temp = path + "." + Guid.NewGuid().ToString("N");
            try { File.WriteAllText(temp, json); Store.Swap(temp, path); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static Preferences Read(string path)
        {
            using (var file = File.OpenRead(path))
            using (var reader = new StreamReader(file))
            {
                if (file.Length > Limit) throw Invalid();
                var json = reader.ReadToEnd();
                try
                {
                    var raw = Json.AsObject(Json.Parse(json));
                    if (raw == null || new[] { "auto_update_app", "notify_transfers", "offline_mode", "anonymous_report" }
                        .Any(key => !raw.TryGetValue(key, out var value) || !(value is bool))) throw Invalid();
                    var result = Json.Read<Preferences>(json);
                    result.Validate();
                    return result;
                }
                catch (FormatException) { throw Invalid(); }
            }
        }

        static bool ValidIp(string ip) => IPAddress.TryParse(ip, out var address) &&
            address.AddressFamily == AddressFamily.InterNetwork && address.ToString() == ip;
        static bool Label(string s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 256 && !s.Any(char.IsControl);

        void Validate()
        {
            if (Format != Schema || CheckHours < 1 || CheckHours > 168 ||
                !string.IsNullOrEmpty(Language) && !All.Any(l => l.Code == Language) ||
                Profiles == null || FavoriteFolders == null || FavoriteTools == null || IgnoredVersions == null ||
                Profiles.Any(p => !Label(p.Name) || !ValidIp(p.Ip) || p.Port < 1 || p.Port > 65535 ||
                    !string.IsNullOrEmpty(p.Firmware) && Versions.NormalizeFirmware(p.Firmware) == null) ||
                FavoriteTools.Any(id => !Label(id)) || IgnoredVersions.Any(pair => !Label(pair.Key) || !Label(pair.Value)) ||
                FavoriteFolders.Any(pair => !ValidIp(pair.Key) || pair.Value.Any(path => !Session.ValidFolder(path))))
                throw Invalid();
        }

        internal void Merge(Config c)
        {
            Validate();
            c.Language = Language ?? "";
            c.CheckHours = CheckHours;
            c.AutoUpdateApp = AutoUpdateApp;
            c.NotifyTransfers = NotifyTransfers;
            c.OfflineMode = OfflineMode;
            c.AnonymousReport = AnonymousReport;
            c.FavoriteTools = c.FavoriteTools.Union(FavoriteTools).ToList();
            foreach (var pair in FavoriteFolders)
                c.FavoriteFolders[pair.Key] = c.FavoriteFolders.TryGetValue(pair.Key, out var saved)
                    ? saved.Union(pair.Value).ToList() : pair.Value.ToList();
            foreach (var pair in IgnoredVersions) c.IgnoredVersions[pair.Key] = pair.Value;
            var names = new HashSet<string>(c.Profiles.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var p in Profiles)
                if (names.Add(p.Name)) c.Profiles.Add(new ConsoleProfile { Name = p.Name, Ps5Ip = p.Ip, Ps5FtpPort = p.Port, Ps5Firmware = p.Firmware ?? "" });
        }

        static Ps5Exception Invalid() => new Ps5Exception(T("O ficheiro de preferências é inválido ou demasiado grande."));
    }
}
