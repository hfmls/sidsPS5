using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>
    /// Ponto de entrada da lógica. Os métodos são síncronos e podem demorar: a interface corre-os
    /// fora da sua thread, um de cada vez, e lê apenas a fotografia em <see cref="Overview"/>.
    /// </summary>
    class Session
    {
        public Store Store { get; }
        public Catalog Catalog { get; }
        public Overview Overview { get; private set; }
        /// <summary>Consola fictícia, só em memória: nada é enviado nem guardado.</summary>
        public bool Demo { get; private set; }

        readonly HashSet<string> _sent = new HashSet<string>();
        Scan _demoScan;

        public Session(string dataFolder) : this(new Store(dataFolder)) { }

        public Session(Store store)
        {
            Store = store;
            Lang.Use(Store.Config.Language);
            Catalog = LoadCatalog();
            Refresh();
        }

        public string Host => Store.Config.Ps5Ip;

        public static string FreeSpace(FtpClient ftp, string path)
        {
            try
            {
                if (ftp.FreeBytes(path) is long bytes)
                {
                    var size = (double)bytes;
                    var unit = 0;
                    while (size >= 1024 && unit < 4) { unit++; size /= 1024; }
                    return T("{0} livres", size.ToString("0.#", Current.Culture) + " " + new[] { "B", "KB", "MB", "GB", "TB" }[unit]);
                }
            }
            catch (Ps5Exception) { } // A listagem continua disponível se o servidor não indicar o espaço.
            return "";
        }

        public bool IsFavorite(string id) => Store.Config.FavoriteTools.Contains(id);

        public void ToggleTool(string id)
        {
            if (Overview.Find(id) == null) return;
            Store.UpdateConfig(c => Toggle(c.FavoriteTools, id));
        }

        public List<string> FolderFavorites => !Demo && !string.IsNullOrEmpty(Host) &&
            Store.Config.FavoriteFolders.TryGetValue(Host, out var saved)
            ? saved.Where(ValidFolder).Distinct().ToList() : new List<string>();

        internal static bool ValidFolder(string path) => path != null && path.StartsWith("/", StringComparison.Ordinal)
            && !path.Any(char.IsControl) && (path == "/" || path.Substring(1).Split('/').All(p => p != "" && p != "." && p != ".."));

        public void ToggleFolder(string path)
        {
            RequireReal();
            if (!ValidFolder(path)) throw new Ps5Exception(T("Abre primeiro uma pasta"));
            Store.UpdateConfig(c =>
            {
                var folders = FolderFavorites;
                Toggle(folders, path);
                if (folders.Count == 0) c.FavoriteFolders.Remove(Host);
                else c.FavoriteFolders[Host] = folders;
            });
        }

        static void Toggle(List<string> list, string key)
        {
            if (list.RemoveAll(s => s == key) == 0) list.Add(key);
        }

        public List<string> RecentFolders
        {
            get
            {
                lock (Store.Lock)
                    return !Demo && !string.IsNullOrEmpty(Host) && Store.State.RecentFolders.TryGetValue(Host, out var saved)
                        ? saved.Where(ValidFolder).Distinct().Take(5).ToList() : new List<string>();
            }
        }

        public void RememberFolder(string path)
        {
            if (Demo || string.IsNullOrEmpty(Host) || !ValidFolder(path)) return;
            var recent = RecentFolders;
            if (recent.FirstOrDefault() == path) return;
            recent.Remove(path);
            recent.Insert(0, path);
            Store.UpdateState(s => s.RecentFolders[Host] = recent.Take(5).ToList());
        }

        public void ToggleIgnored(ToolState item)
        {
            if (item?.Latest?.Available != true || item.Status != ToolStatus.Outdated) return;
            Store.UpdateConfig(c =>
            {
                if (item.Ignored) c.IgnoredVersions.Remove(item.Tool.Id);
                else c.IgnoredVersions[item.Tool.Id] = Downloads.VersionOf(item.Latest);
            });
            Refresh();
        }

        static Catalog LoadCatalog()
        {
            var catalog = Json.Read<Catalog>(Store.Resource("catalog.json"));
#if !NETFRAMEWORK
            catalog.Tools.RemoveAll(tool => tool.IsPc);
#endif
            foreach (var category in catalog.Categories) category.Name = Lang.T(category.Name);
            foreach (var tool in catalog.Tools)
            {
                tool.Desc = Lang.T(tool.Desc);
                tool.Install = Lang.T(tool.Install);
                tool.Notes = Lang.T(tool.Notes);
                tool.VersionNote = Lang.T(tool.VersionNote);
                tool.Fw = Lang.T(tool.Fw);
            }
            return catalog;
        }

        /// <summary>Recalcula o estado de tudo. Chamar depois de cada ação, de qualquer thread.</summary>
        public void Refresh() { lock (Store.Lock) Overview = Read(); }

        Overview Read()
        {
            var scan = Demo ? _demoScan : Store.LastScan;
            var names = Catalog.Categories.ToDictionary(c => c.Id, c => c.Name);
            var tools = Catalog.Tools.Select(tool =>
            {
                var release = Store.Release(tool);
                var asset = Releases.PickAsset(tool, release);
                var state = Status.Evaluate(tool, release, scan, Store.State, Downloads.Find(Store, tool, release, asset));
                state.Ignored = state.Status == ToolStatus.Outdated && release?.Available == true &&
                    Store.Config.IgnoredVersions.TryGetValue(tool.Id, out var ignored) && ignored == Downloads.VersionOf(release);
                if (state.Ignored) state.IsNew = false;
                state.CategoryName = names[tool.Category];
                state.Sent = !Demo && _sent.Contains(tool.Id) && state.Status != ToolStatus.Installed && state.Status != ToolStatus.Current;
                return state;
            }).ToList();
            var firmware = Versions.NormalizeFirmware(Demo ? null : Store.Config.Ps5Firmware) ?? Versions.NormalizeFirmware(scan?.FirmwareAuto);
            return new Overview(tools, scan, firmware, Store.Releases.CheckedAt, Enumerable.Reverse(Store.State.SendHistory).ToList());
        }

        // ---- versões ----------------------------------------------------------

        /// <summary>Uma data no futuro é de quando o relógio do PC estava errado: também está na hora.</summary>
        public bool CheckIsDue => !Store.Config.OfflineMode && (
            !DateTime.TryParse(Store.Releases.CheckedAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var last)
            || last > DateTime.UtcNow || (DateTime.UtcNow - last).TotalHours > Math.Max(1, Store.Config.CheckHours));

        public int CheckReleases(bool force, Report report)
        {
            var result = Releases.CheckAll(Catalog, Store, force, report);
            // Na primeira vez que se vê uma ferramenta não há «novidade»: só se regista a versão.
            Store.UpdateState(s =>
            {
                foreach (var tool in Catalog.Tools)
                    if (!s.SeenVersions.ContainsKey(tool.Id) && Store.Release(tool) is Release r && r.Available && !r.IsCommit) s.SeenVersions[tool.Id] = r.Tag;
            });
            return result;
        }

        public void MarkSeen(IEnumerable<ToolState> tools) => Store.UpdateState(s =>
        {
            foreach (var t in tools.Where(t => t.Latest?.Available == true)) s.SeenVersions[t.Tool.Id] = t.Latest.Tag;
        });

        // ---- PS5 e PC -----------------------------------------------------------

        public void SaveProfile(string name, ConsoleProfile target)
        {
            var profile = new ConsoleProfile { Name = name.Trim() };
            if (profile.Name == "") throw new Ps5Exception(T("Escreve um nome."));
            target.CopyTo(profile);
            if (Host == target.Ps5Ip) profile.Ps5Firmware = Store.Config.Ps5Firmware;
            Store.UpdateConfig(c =>
            {
                if (c.Profiles.Any(p => string.Equals(p.Name, profile.Name, StringComparison.OrdinalIgnoreCase)))
                    throw new Ps5Exception(T("Já existe um perfil com esse nome."));
                c.Profiles.Add(profile);
            });
        }

        public void ForgetProfile(ConsoleProfile profile) => Store.UpdateConfig(c => c.Profiles.Remove(profile));

        /// <summary>A ligação anterior só é substituída se a nova funcionar ou já receber payloads.</summary>
        public void SwitchTo(ConsoleProfile target, Report report)
        {
            Store.Config.RequireOnline();
            var previous = new ConsoleProfile();
            Store.Config.CopyTo(previous);
            var another = previous.Ps5Ip != "" && previous.Ps5Ip != target.Ps5Ip;
            if (Demo) StopDemo();
            try
            {
                Store.UpdateConfig(c =>
                {
                    target.CopyTo(c);
                    if (!another && previous.Ps5Ip == target.Ps5Ip) c.Ps5Firmware = previous.Ps5Firmware;
                });
                ScanPs5(report);
            }
            catch (NoFtpException)
            {
                if (another) { Store.SaveScan(null); lock (Store.Lock) _sent.Clear(); }
                throw;
            }
            catch
            {
                Store.UpdateConfig(c => previous.CopyTo(c));
                throw;
            }
        }

#if NETFRAMEWORK
        public void ScanPc()
        {
            var found = PcPrograms.Find(Catalog.Tools);
            Store.UpdateState(s => { s.PcMatches = found; s.PcScanAt = Store.Now(); });
        }
#endif

        /// <summary>Analisa a consola configurada (só leitura). Se a porta mudou, encontra-a sozinha.</summary>
        public void ScanPs5(Report report)
        {
            ReadPs5(report);
            lock (Store.Lock) _sent.Clear();
        }

        void ReadPs5(Report report)
        {
            RequireReal();
            report(2, T("A procurar o FTP da PS5…"));
            var port = FindFtpPort();
            Store.SaveScan(Scanner.Run(Host, port, Store.Config.Ps5User, Store.Config.Ps5Pass, Catalog.Tools, report));
            if (port != Store.Config.Ps5FtpPort) Store.UpdateConfig(c => c.Ps5FtpPort = port);
        }

        /// <summary>Volta a ler a consola depois de uma alteração. false: não chegou ao fim, e o que se mostra é a análise anterior.</summary>
        public bool RescanAfterChange(Report report)
        {
            if (Demo || Store.LastScan == null) return true;
            try { ReadPs5((_, message) => report(99, T("A atualizar o estado…"))); return true; }
            // O envio já está feito: nem cancelar nem falhar esta leitura pode parecer que foi ele que não se fez.
            catch (Exception) { return false; }
        }

        /// <summary>Um payload corre em memória: até à próxima análise, conta como tratado.</summary>
        public void MarkSent(Tool tool) { lock (Store.Lock) _sent.Add(tool.Id); }

        /// <summary>A porta configurada ou, se o enabler mudou, outra porta de FTP conhecida.</summary>
        public int FindFtpPort()
        {
            Store.Config.RequireOnline();
            var known = new[] { Store.Config.Ps5FtpPort }.Concat(Ports.Ftp).Where(p => p > 0).Distinct().ToList();
            var open = Network.OpenPorts(Host, known.Concat(Ports.Payload));
            if (known.Any(open.Contains)) return known.First(open.Contains);
            if (open.Count > 0)
                throw new NoFtpException(T("A PS5 em {0} já recebe payloads, mas ainda não tem FTP. Instala o nexHEN, em «Ferramentas», e tenta de novo.", Host));
            throw new Ps5Exception(T("Não encontrei FTP aberto em {0}. Confirma que a PS5 está ligada, na mesma rede, e que o nexHEN, o ftpsrv ou o etaHEN está ativo.", Host));
        }

        public FtpClient OpenFtp()
        {
            RequireReal();
            return new FtpClient(Host, FindFtpPort(), Store.Config.Ps5User, Store.Config.Ps5Pass);
        }

        /// <summary>Todas as ações sobre a consola passam por aqui primeiro.</summary>
        public void RequireReal()
        {
            Store.Config.RequireOnline();
            if (Demo) throw new Ps5Exception(T("Estás na demonstração: nada é enviado para uma consola. Sai da demonstração para usar a tua PS5."));
            if (string.IsNullOrWhiteSpace(Host)) throw new Ps5Exception(T("Liga primeiro a tua PS5, no ecrã «A minha PS5»."));
        }

        public void StartDemo()
        {
            _demoScan = Json.Read<Scan>(Store.Resource("demo-scan.json"));
            _demoScan.ScannedAt = Store.Now();
            Demo = true;
            Refresh();
        }

        public void StopDemo() { Demo = false; _demoScan = null; Refresh(); }
    }
}
