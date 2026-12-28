using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    class StoreTests
    {
        static string Folder => Program.TempFolder;

        // ---- dados gravados ----------------------------------------------------------------

        /// <summary>Uma pasta de dados completa, com todos os campos preenchidos.</summary>
        internal static void PutSampleFiles(string folder)
        {
            Put(folder, "config", @"{'ps5_ip': '10.0.0.5', 'ps5_ftp_port': 1337, 'ps5_user': 'joão', 'ps5_pass': 'ção 😀', 'ps5_firmware': '13.6', 'github_token': 'token-de-teste',
                'check_hours': 12, 'demo': false, 'last_discovered': [{'ip': '10.0.0.5', 'ports': [1337]}]}");
            Put(folder, "state", @"{'seen_versions': {'nexhen': 'v1.49', 'overdrive': 'v1.1.10'},
                'pc_matches': {'pcsx2': {'name': 'PCSX2', 'version': '2.9.1', 'publisher': 'PCSX2 Team', 'location': 'C:\\Programas\\PCSX2'}},
                'send_history': [
                    {'at': '2026-12-01T10:00:00Z', 'label': 'nexHEN v1.49', 'target': '10.0.0.5:9021', 'mode': 'payload', 'auto': false, 'ok': true, 'detail': 'Enviado'},
                    {'at': '2026-12-02T10:00:00Z', 'label': 'Overdrive', 'target': '10.0.0.5:9021', 'mode': 'payload', 'auto': true, 'ok': false, 'detail': 'porta fechada'}],
                'last_check': '2026-12-02T09:00:00Z', 'pc_scan_at': '2026-12-02T09:30:00Z', 'pc_program_count': 211}");
            Put(folder, "cache", @"{'repos': {
                'ItsJokerZz/nexHEN': {'repo': 'ItsJokerZz/nexHEN', 'kind': 'release', 'tag': 'v1.50', 'title': 'v1.50 RELEASE', 'date': '2026-12-01T08:00:00Z', 'url': 'https://example.org/nexhen',
                    'notes': 'Linha 1\nLinha «2»', 'assets': [{'name': 'nexHEN-PS5.elf', 'url': 'https://example.org/nexHEN-PS5.elf', 'size': 3000000000}, {'name': 'sem-tamanho.zip', 'url': 'https://example.org/x'}],
                    'fetched_at': '2026-12-02T09:00:00Z', 'asset_sizes': {'nexHEN-PS5.elf': 3000000000}},
                'BreadJS/elnino': {'repo': 'BreadJS/elnino', 'kind': 'commit', 'tag': 'e58691e', 'title': 'feat', 'date': null, 'url': '', 'notes': '', 'assets': [], 'branch': 'main', 'fetched_at': '2026-12-02T09:00:00Z', 'error': 'HTTP 500'},
                'pkgzone:ps5:ITEM00001': {'source': 'pkgzone', 'kind': 'release', 'tag': 'v1.14', 'version': '1.14', 'title': 'Itemzflow v1.14', 'assets': [], 'item_name': 'Itemzflow', 'console': 'ps5', 'title_id': 'ITEM00001'}},
                'checked_at': '2026-12-02T09:00:00Z'}");
            Put(folder, "ps5_scan", @"{'demo': false, 'connected': true, 'host': '10.0.0.5', 'port': 1337, 'ftp_kind': 'ps5', 'scanned_at': '2026-12-02T09:10:00Z', 'root_dirs': ['data', 'user'],
                'firmware_auto': null, 'firmware_source': null, 'services_open': [1337, 9021],
                'apps': [{'tid': 'ITEM00001', 'name': 'Itemzflow', 'version': '1.14', 'category': null, 'pkg_name': 'PS5_ITEM00001_v1.14.pkg', 'pkg_size': 5000000000}, {'tid': 'PPSA00001', 'name': null, 'version': null, 'category': null}],
                'homebrew': [{'name': 'Jogo ção', 'location': '/data/homebrew', 'has_eboot': true, 'tid': 'PPSA00002', 'app_name': 'Jogo', 'version': '01.000.002'}],
                'homebrew_files': [{'name': 'x.pkg', 'location': '/data/homebrew', 'size': 5000000000}],
                'version_hints': {'nexhen': '1.50'}, 'version_hint_paths': {'nexhen': '/data/nexHEN/version.txt'},
                'etahen': {'present': false, 'config': {}, 'plugins': [], 'log_found': false, 'crash_log': false, 'version_hint': null, 'files': [], 'config_file': null},
                'nexhen': {'present': true, 'config': {'ftp': 1, 'nome': 'texto'}, 'plugins': ['a.plugin'], 'payloads': ['b.elf'], 'log_found': true, 'crash_log': true, 'version_hint': '1.50', 'files': ['config.ini'], 'config_file': '/data/nexHEN/config.ini'},
                'autoloader': {'present': true, 'files': ['autoload.txt']},
                'data': {'dirs': ['nexHEN'], 'files': [], 'payload_files': [{'name': 'y.elf', 'path': '/data/payloads/y.elf', 'size': 4096}]},
                'warnings': ['aviso ção']}");
        }

        static void Put(string folder, string name, string json)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, name + ".json"), json.Replace('\'', '"'));
        }

        public void ReadsEveryFile()
        {
            PutSampleFiles(Folder);
            var store = new Store(Folder);
            Check.Equal("10.0.0.5:1337 joão ção 😀 13.6 token-de-teste 12",
                $"{store.Config.Ps5Ip}:{store.Config.Ps5FtpPort} {store.Config.Ps5User} {store.Config.Ps5Pass} {store.Config.Ps5Firmware} {store.Config.GithubToken} {store.Config.CheckHours}", "configuração;");

            Check.Equal("v1.49", store.State.SeenVersions["nexhen"], "versão vista;");
            Check.Equal("PCSX2 2.9.1", $"{store.State.PcMatches["pcsx2"].Name} {store.State.PcMatches["pcsx2"].Version}", "programa do PC;");
            Check.Equal("nexHEN v1.49: True, Overdrive: False", string.Join(", ", store.State.SendHistory.Select(h => $"{h.Label}: {h.Ok}")), "histórico;");

            var nexhen = store.Releases.Repos["ItsJokerZz/nexHEN"];
            Check.Equal("v1.50 Linha 1\nLinha «2»", nexhen.Tag + " " + nexhen.Notes, "versão conhecida;");
            Check.Equal(3000000000, nexhen.Assets[0].Size, "tamanho acima de 2 GB;");
            Check.Equal(null, nexhen.Assets[1].Size, "tamanho por saber;");
            Check.True(store.Releases.Repos["BreadJS/elnino"].IsCommit, "um commit continua a ser um commit");

            var scan = store.LastScan;
            Check.Equal("10.0.0.5:1337 ITEM00001 PPSA00001", $"{scan.Host}:{scan.Port} {string.Join(" ", scan.Apps.Select(a => a.Tid))}", "análise;");
            Check.Equal("1 texto", scan.Nexhen.Config["ftp"] + " " + scan.Nexhen.Config["nome"], "configuração do nexHEN;");
            Check.Equal("/data/homebrew/Jogo ção", scan.Homebrew.Single().Path, "pasta de homebrew;");
            Check.Equal(4096L, scan.Data.PayloadFiles.Single().Size, "payload;");
        }

        public void SavingLosesNothing()
        {
            PutSampleFiles(Folder);
            var store = new Store(Folder);
            var before = Dump(store);
            store.UpdateConfig(c => { });
            store.UpdateState(s => { });
            store.UpdateReleases(r => { });
            store.SaveScan(store.LastScan);
            Check.Equal(before, Dump(new Store(Folder)), "dados depois de gravar e reabrir;");
        }

        static string Dump(Store store) => string.Join("\n", new object[] { store.Config, store.State, store.Releases, store.LastScan }.Select(Json.Write));

        public void StartsEmptyWithoutFiles()
        {
            var store = new Store(Path.Combine(Folder, "nova", "pasta"));
            Check.Equal(Json.Write(new Config()), Json.Write(store.Config), "configuração;");
            Check.True(store.LastScan == null && store.State.SendHistory.Count == 0 && store.Releases.Repos.Count == 0, "sem análise, histórico nem versões");
            Check.Equal(0, Directory.GetFileSystemEntries(store.Folder).Length, "abrir a app não grava nada;");
        }

        /// <summary>Um campo a null vale o mesmo que um campo em falta.</summary>
        public void ExplicitNullsBecomeTheDefaults()
        {
            Put(Folder, "config", "{'ps5_ip': null, 'ps5_ftp_port': null, 'ps5_user': null, 'ps5_pass': null, 'ps5_firmware': null, 'github_token': null, 'check_hours': null}");
            Put(Folder, "state", "{'seen_versions': null, 'pc_matches': null, 'send_history': null, 'pc_scan_at': null}");
            Put(Folder, "cache", "{'repos': null, 'checked_at': null}");
            Put(Folder, "ps5_scan", "null");
            var store = new Store(Folder);
            Check.Equal(Json.Write(new Config()), Json.Write(store.Config), "configuração;");
            Check.True(store.LastScan == null, "sem análise");
            store.UpdateState(s => { s.SeenVersions["a"] = "1"; s.PcMatches["b"] = new PcProgram(); s.SendHistory.Add(new HistoryEntry()); });
            store.UpdateReleases(r => r.Repos["c"] = new Release());
        }

        // ---- ficheiros estragados -----------------------------------------------------------

        public void ADamagedFileIsKeptAndTheOthersStillCount()
        {
            var number = 0;
            foreach (var damaged in new[] { "", "{", "{\"ps5_ip\": \"10.0.0.5\", \"ps5_us", new string('\0', 200), "{\"ps5_ip\": \"10.0.0.5\"} lixo", "não é JSON" })
            {
                var folder = Path.Combine(Folder, (number++).ToString());
                PutSampleFiles(folder);
                File.WriteAllText(Path.Combine(folder, "config.json"), damaged);

                var store = new Store(folder);
                Check.Equal("", store.Config.Ps5Ip, "configuração vazia;");
                Check.Equal(2, store.State.SendHistory.Count, "histórico;");
                store.UpdateConfig(c => c.Ps5Ip = "10.0.0.6");
                Check.Equal("10.0.0.6", new Store(folder).Config.Ps5Ip, "nova configuração;");
                Check.Equal(damaged, File.ReadAllText(Directory.GetFiles(folder, "config.corrompido-*.json").Single()), "o que estava no ficheiro estragado;");
            }
        }

        // ---- gravação ----------------------------------------------------------------------

        public void KeepsTheLast40Sends()
        {
            var store = new Store(Folder);
            for (var i = 1; i <= 45; i++) store.AddHistory(new HistoryEntry { Label = i.ToString() });
            Check.Equal(string.Join(" ", Enumerable.Range(6, 40)), string.Join(" ", new Store(Folder).State.SendHistory.Select(h => h.Label)));
        }

        public void UpdatesAtTheSameTimeAreNotLost()
        {
            var store = new Store(Folder);
            Parallel.For(0, 60, new ParallelOptions { MaxDegreeOfParallelism = 6 }, i =>
            {
                store.UpdateState(s => s.SeenVersions["ferramenta" + i] = "v" + i);
                store.UpdateConfig(c => c.CheckHours++);
            });
            var saved = new Store(Folder);
            Check.Equal(60, saved.State.SeenVersions.Count, "versões vistas;");
            Check.Equal(66, saved.Config.CheckHours, "alterações à configuração;");
        }

        /// <summary>Como quando outro programa tem o ficheiro aberto: a gravação falha, mas não estraga o que lá estava.</summary>
        public void AFailedSaveKeepsTheFileAndTheNextOneWorks()
        {
            PutSampleFiles(Folder);
            var store = new Store(Folder);
            var path = Path.Combine(Folder, "config.json");
            var before = File.ReadAllText(path);
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                Check.Fails("Não consigo usar o ficheiro", () => store.UpdateConfig(c => c.Ps5Ip = "10.0.0.6"));
            Check.Equal(before, File.ReadAllText(path), "o ficheiro depois da falha;");
            store.UpdateConfig(c => c.CheckHours = 24);
            Check.Equal("10.0.0.6 24", new Store(Folder).Config.Ps5Ip + " " + new Store(Folder).Config.CheckHours, "gravação seguinte;");
        }

        /// <summary>O envio já foi feito: não poder gravar o histórico não pode parecer uma falha do envio.</summary>
        public void ALockedHistoryIsSavedLater()
        {
            PutSampleFiles(Folder);
            var store = new Store(Folder);
            using (new FileStream(Path.Combine(Folder, "state.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                store.AddHistory(new HistoryEntry { Label = "durante" });
            Check.Equal(2, new Store(Folder).State.SendHistory.Count, "ainda não ficou gravado;");
            Check.True(File.ReadAllText(Path.Combine(Folder, "app.log")).Contains("state.json"), "o motivo fica no registo");
            store.AddHistory(new HistoryEntry { Label = "depois" });
            Check.Equal("durante depois", string.Join(" ", new Store(Folder).State.SendHistory.Skip(2).Select(h => h.Label)), "gravação seguinte;");
        }

        /// <summary>O antivírus prende um ficheiro acabado de gravar durante uns milissegundos.</summary>
        public void ABrieflyLockedFileIsRetried()
        {
            PutSampleFiles(Folder);
            var store = new Store(Folder);
            var held = new FileStream(Path.Combine(Folder, "config.json"), FileMode.Open, FileAccess.Read, FileShare.None);
            Task.Delay(200).ContinueWith(_ => held.Dispose());
            store.UpdateConfig(c => c.CheckHours = 24);
            Check.Equal(24, new Store(Folder).Config.CheckHours);
        }

        public void ForgettingTheScanIsSaved()
        {
            PutSampleFiles(Folder);
            new Store(Folder).SaveScan(null);
            Check.Equal(null, new Store(Folder).LastScan);
        }

        public void NowIsTheSameInEveryCulture()
        {
            var before = Thread.CurrentThread.CurrentCulture;
            try
            {
                foreach (var culture in new[] { "pt-PT", "th-TH", "ar-SA", "fa-IR" })
                {
                    Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                    var now = DateTime.ParseExact(Store.Now(), "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                    Check.True(Math.Abs((DateTime.UtcNow - now).TotalMinutes) < 1, $"hora certa com o Windows em {culture}");
                }
            }
            finally { Thread.CurrentThread.CurrentCulture = before; }
        }
    }
}
