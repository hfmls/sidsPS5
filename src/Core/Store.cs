using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>Dados do utilizador em JSON, com escrita atómica e alterações protegidas por lock.</summary>
    class Store
    {
        const int MaxHistory = 40;

        /// <summary>Protege os dados: usa-o quem os altera e quem os lê enquanto pode haver uma tarefa a correr.</summary>
        public object Lock { get; } = new object();
        public string Folder { get; }
        public string Downloads => Path.Combine(Folder, "downloads");

        public Store(string folder)
        {
            Folder = folder;
            Directory.CreateDirectory(folder);
            Config = Load<Config>("config") ?? new Config();
            State = Load<State>("state") ?? new State();
            Releases = Load<ReleaseCache>("cache") ?? new ReleaseCache();
            LastScan = Load<Scan>("ps5_scan");
        }

        public Config Config { get; private set; }
        public State State { get; }
        public ReleaseCache Releases { get; }
        public Scan LastScan { get; private set; }
        public AppUpdates Updates { get; } = new AppUpdates();

        /// <summary>Pasta de dados: --data, ou userdata ao lado do .exe, ou %LOCALAPPDATA%.</summary>
        public static string DefaultFolder()
        {
            var beside = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "userdata");
            // Com dados lá dentro é sempre esta: uma falha de escrita passageira não pode abrir a app vazia noutra pasta.
            if (File.Exists(Path.Combine(beside, "config.json"))) return beside;
            try
            {
                Directory.CreateDirectory(beside);
                using (File.Create(Path.Combine(beside, Path.GetRandomFileName()), 1, FileOptions.DeleteOnClose)) { }
                return beside;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sidsPS5");
            }
        }

        public void UpdateConfig(Action<Config> change) { lock (Lock) { change(Config); Save("config", Config); } }

        public void Import(Preferences preferences)
        {
            lock (Lock)
            {
                var next = Json.Read<Config>(Json.Write(Config));
                preferences.Merge(next);
                Save("config", next);
                Config = next;
            }
        }

        public bool FirstLaunchAfterUpdate()
        {
            var version = AppUpdates.Current.ToString(3);
            var previous = State.AppVersion;
            if (version == previous) return false;
            var upgrade = Version.TryParse(previous, out var old) ? old < AppUpdates.Current :
                new[] { "cache", "config", "state", "ps5_scan" }.Any(name => File.Exists(FilePath(name)));
            UpdateState(s => s.AppVersion = version);
            return upgrade;
        }

        public void UpdateState(Action<State> change) { lock (Lock) { change(State); SaveIfFree("state", State); } }

        public void UpdateReleases(Action<ReleaseCache> change) { lock (Lock) { change(Releases); SaveIfFree("cache", Releases); } }

        public Release Release(Tool tool)
        {
            lock (Lock) return Releases.Repos.TryGetValue(tool.ReleaseKey ?? "", out var release) ? release : null;
        }

        public void SaveScan(Scan scan)
        {
            lock (Lock)
            {
                if (scan != null && scan != LastScan) scan.Changes = ScanChanges.Compare(LastScan, scan);
                LastScan = scan;
                SaveIfFree("ps5_scan", scan);
            }
        }

        public void AddHistory(HistoryEntry entry) => UpdateState(s =>
        {
            entry.At = Now();
            s.SendHistory.Add(entry);
            if (s.SendHistory.Count > MaxHistory) s.SendHistory.RemoveRange(0, s.SendHistory.Count - MaxHistory);
        });

        public static string Now() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        /// <summary>Junta um erro ao app.log, na pasta de dados.</summary>
        public static void Log(string folder, Exception error)
        {
            try { File.AppendAllText(Path.Combine(folder, "app.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {error}\r\n\r\n"); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        public static string Resource(string name)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd();
        }

        string FilePath(string name) => Path.Combine(Folder, name + ".json");

        T Load<T>(string name) where T : class
        {
            var path = FilePath(name);
            if (!File.Exists(path)) return null;
            string text = null;
            Insist(path, () => text = File.ReadAllText(path));
            try { return Json.Read<T>(text); }
            catch (FormatException)
            {
                // Guarda o ficheiro danificado em vez de o apagar na gravação seguinte.
                Insist(path, () => File.Move(path, FilePath($"{name}.corrompido-{DateTime.Now:yyyyMMdd-HHmmss-fff}")));
                return null;
            }
        }

        void Save(string name, object value)
        {
            var path = FilePath(name);
            var temp = path + ".tmp";
            Insist(path, () =>
            {
                using (var file = File.Create(temp))
                using (var writer = new StreamWriter(file))
                {
                    writer.Write(Json.Write(value));
                    writer.Flush();
                    // No disco antes da troca: uma falha de energia não pode deixar um ficheiro vazio.
                    file.Flush(true);
                }
                Replace(temp, path);
            });
        }

        /// <summary>
        /// O histórico, as versões e a análise continuam em memória e seguem na gravação seguinte:
        /// não os poder gravar agora nunca pode parecer que o envio para a PS5 falhou.
        /// </summary>
        void SaveIfFree(string name, object value)
        {
            try { Save(name, value); }
            catch (Ps5Exception e) { Log(Folder, e); }
        }

        /// <summary>Outros programas, como o antivírus, prendem os ficheiros por instantes: insiste durante um segundo.</summary>
        static void Insist(string path, Action operation)
        {
            for (var attempt = 1; ; attempt++)
            {
                try { operation(); return; }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    if (attempt == 50)
                        throw new Ps5Exception(T("Não consigo usar o ficheiro {0} ({1}). Fecha o programa que o tem aberto ou liberta espaço no disco, e tenta de novo.", path, e.Message.TrimEnd('.')), e);
                }
                Thread.Sleep(20);
            }
        }

        /// <summary>Põe um ficheiro pronto no lugar do antigo num só passo: se o Windows não deixar, o antigo fica como estava.</summary>
        public static void Swap(string ready, string path) => Insist(path, () => Replace(ready, path));

        static void Replace(string ready, string path)
        {
#if NETFRAMEWORK
            if (!MoveFileEx(ready, path, ReplaceExisting)) throw new IOException(new Win32Exception().Message);
#else
            File.Move(ready, path, true);
#endif
        }

        const int ReplaceExisting = 1;
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string from, string to, int flags);
    }
}
