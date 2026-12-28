using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
#if !NETFRAMEWORK
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
#endif
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>A atualização da aplicação é independente das versões das ferramentas e da consola.</summary>
    sealed class AppUpdates
    {
        const string Repo = "hfmls/sidsPS5";
        const string Api = "https://api.github.com/repos/" + Repo + "/releases/latest";
        const string Downloads = "https://github.com/" + Repo + "/releases/download/";
        const long MaxDownload = 100L * 1024 * 1024;
#if NETFRAMEWORK
        const FileOptions TempOptions = FileOptions.DeleteOnClose;
#else
        const FileOptions TempOptions = FileOptions.None;
#endif
        readonly object _swap = new object();
        Action _onExit;
        int _checking;
        int _failures;
        long _retryTicks;
        public bool Checking => Volatile.Read(ref _checking) != 0;
        internal DateTime RetryAt => new DateTime(Interlocked.Read(ref _retryTicks), DateTimeKind.Utc);
        volatile bool _closing;
        public string Installed { get; private set; }
        public string Message { get; private set; }

        internal sealed class Package
        {
            public Version Version { get; set; }
            public string Name { get; set; }
            public string Url { get; set; }
            public long Size { get; set; }
            public string Hash { get; set; }
        }

        public static Version Current => typeof(AppUpdates).Assembly.GetName().Version;
        public static string News => T("Agora podes guardar configurações, ver o espaço livre, pesquisar ficheiros e ignorar versões. Nas Definições encontras o modo offline, os relatórios anónimos e a migração de preferências.");

        internal static string FileName
        {
            get
            {
#if NETFRAMEWORK
                return "sidsPS5.exe";
#else
                return RuntimeInformation.ProcessArchitecture switch
                {
                    Architecture.X64 => "sidsPS5-linux-x64.tar.gz",
                    Architecture.Arm64 => "sidsPS5-linux-arm64.tar.gz",
                    _ => throw Invalid(),
                };
#endif
            }
        }

        public bool Due(Store store) => Due(store, DateTimeOffset.UtcNow);

        internal bool Due(Store store, DateTimeOffset now)
        {
            if (_closing || store.Config.OfflineMode || !store.Config.AutoUpdateApp || Installed != null) return false;
            var retry = RetryAt;
            if (retry != DateTime.MinValue) return retry <= now.UtcDateTime || retry > now.UtcDateTime.AddHours(1);
            return !DateTimeOffset.TryParse(store.Releases.AppCheckedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
                || time > now || (now - time).TotalHours >= Math.Max(1, store.Config.CheckHours);
        }

        internal void RetryLater(bool network)
        {
            var minutes = network ? new[] { 5, 15, 60 }[Math.Min(_failures++, 2)] : 60;
            Interlocked.Exchange(ref _retryTicks, DateTime.UtcNow.AddMinutes(minutes).Ticks);
        }

        public string Status(Store store)
        {
            if (Installed != null) return T("O sidsPS5 {0} fica ativo quando voltares a abrir a app.", Installed);
            if (store.Config.OfflineMode) return T("Modo offline");
            if (Checking) return Message ?? T("A verificar…");
            var message = Message ?? T("As novas versões do GitHub ficam ativas na abertura seguinte.");
            if (DateTimeOffset.TryParse(store.Releases.AppCheckedAt, out var time))
                message += " " + T("Última verificação do sidsPS5 em {0:g}.", time.LocalDateTime);
            if (store.Config.AutoUpdateApp && RetryAt > DateTime.UtcNow)
                message += " " + T("Nova tentativa às {0:t}.", RetryAt.ToLocalTime());
            return message;
        }

        /// <summary>Esperar pela escrita no disco, sem ficar à espera da rede.</summary>
        public void Stop()
        {
            _closing = true;
            lock (_swap)
            {
                var finish = _onExit;
                _onExit = null;
                finish?.Invoke();
            }
        }

        public void Check(Store store, bool automatic, Report report)
        {
            if (Interlocked.Exchange(ref _checking, 1) != 0) return;
            try
            {
                if (automatic && !Due(store) || Installed != null || _closing) return;
                store.Config.RequireOnline();
                Message = T("A verificar…");
                report(0, Message);
                var package = Parse(Http.GetText(Api, "application/vnd.github+json", allowRedirect: false), Current, FileName);
                if (_closing || store.Config.OfflineMode || automatic && !store.Config.AutoUpdateApp) throw new OperationCanceledException();
                if (package == null) Message = T("O sidsPS5 está atualizado.");
                else
                {
                    var target = Target();
                    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
                    using (var temp = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, TempOptions))
                    {
#if !NETFRAMEWORK
                        // O Linux permite retirar o nome do ficheiro enquanto o usamos.
                        File.Delete(path);
#endif
                        var progress = T("A descarregar {0}…", "sidsPS5 " + package.Version);
                        int lastPercent = -1;
                        Http.DownloadTo(package.Url, temp, (n, _) =>
                        {
                            if (n > package.Size) throw Invalid();
                            if (_closing || store.Config.OfflineMode || automatic && !store.Config.AutoUpdateApp) throw new OperationCanceledException();
                            var percent = (int)(100 * n / package.Size);
                            if (percent != lastPercent) { lastPercent = percent; Message = progress + " " + percent + "%"; }
                            report((int)(90 * n / package.Size), progress);
                        });
                        Message = T("A verificar…");
                        report(92, Message);
                        lock (_swap)
                        {
                            if (_closing) throw new OperationCanceledException();
                            Prepare(package, temp, target, candidate =>
                            {
                                report(99, T("A verificar…"));
                                if (_closing || store.Config.OfflineMode || automatic && !store.Config.AutoUpdateApp) throw new OperationCanceledException();
                                if (Target() != target) throw Invalid();
#if NETFRAMEWORK
                                Replace(candidate, target);
#else
                                StageLinux(candidate, target);
#endif
                                Installed = package.Version.ToString();
                                Message = T("O sidsPS5 {0} fica ativo quando voltares a abrir a app.", Installed);
                            });
                        }
                    }
                }
                _failures = 0;
                Interlocked.Exchange(ref _retryTicks, 0);
                lock (_swap)
                    if (!_closing) store.UpdateReleases(cache => cache.AppCheckedAt = Store.Now());
            }
            catch (OperationCanceledException) { Message = T("Cancelado."); if (!automatic) throw; }
            catch (Exception e)
            {
                if (!store.Config.OfflineMode) RetryLater(Http.IsNetworkError(e));
                Message = e is Ps5Exception ? e.Message : T("Não consegui atualizar o sidsPS5. Tenta novamente ou descarrega a versão do GitHub.");
                if (!automatic) throw new Ps5Exception(Message, e);
            }
            finally { Interlocked.Exchange(ref _checking, 0); }
        }

        // A tag, a origem, o ficheiro exato e o SHA-256 vêm da mesma resposta HTTPS. Não se seguem links das notas.
        internal static Package Parse(string json, Version current, string name)
        {
            var root = Json.AsObject(Json.Parse(json));
            var tag = Json.Text(root, "tag_name");
            if (root == null || !root.TryGetValue("draft", out var draft) || !(draft is false)
                || !root.TryGetValue("prerelease", out var pre) || !(pre is false)
                || !Regex.IsMatch(tag ?? "", @"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z")
                || !Version.TryParse(tag.Substring(1), out var version)) throw Invalid();
            if (version <= new Version(current.Major, current.Minor, current.Build)) return null;
            if (!root.TryGetValue("assets", out var items) || !(items is List<object> assets)) throw Invalid();
            var matching = assets.Where(a => Json.Text(a, "name") == name).ToList();
            if (matching.Count != 1) throw Invalid();
            var file = matching[0];
            var url = Json.Text(file, "browser_download_url");
            var digest = Json.Text(file, "digest");
            if (url != Downloads + tag + "/" + name || Json.Text(file, "state") != "uploaded"
                || !long.TryParse(Json.Text(file, "size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size)
                || size <= 0 || size > MaxDownload || !Regex.IsMatch(digest ?? "", @"\Asha256:[a-fA-F0-9]{64}\z")) throw Invalid();
            return new Package { Version = version, Name = name, Url = url, Size = size, Hash = digest.Substring(7) };
        }

        static string Target()
        {
            if (Assembly.GetEntryAssembly() != typeof(AppUpdates).Assembly) throw Invalid();
#if NETFRAMEWORK
            var path = typeof(AppUpdates).Assembly.Location;
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || AssemblyName.GetAssemblyName(path).Version != Current) throw Invalid();
#else
            var path = Environment.ProcessPath;
            if (!OperatingSystem.IsLinux() || Path.GetFileName(path) != "sidsPS5"
                || File.ResolveLinkTarget("/proc/self/exe", false)?.FullName != path) throw Invalid();
#endif
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) != 0) throw Invalid();
            return path;
        }

        internal static void Prepare(Package package, Stream input, string target, Action<string> install)
        {
            var candidate = target + "." + Guid.NewGuid().ToString("N") + ".new";
            var created = false;
            try
            {
                input.Position = 0;
                using (var sha = SHA256.Create())
                {
                    if (input.Length != package.Size || !string.Equals(BitConverter.ToString(sha.ComputeHash(input)).Replace("-", ""),
                        package.Hash, StringComparison.OrdinalIgnoreCase)) throw Invalid();
                    input.Position = 0;
                    using (var output = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        created = true;
#if NETFRAMEWORK
                        input.CopyTo(output);
#else
                        ExtractLinux(input, output);
#endif
                        output.Flush(true);
                    }
                }
#if NETFRAMEWORK
                var assembly = AssemblyName.GetAssemblyName(candidate);
                if (assembly.Name != "sidsPS5" || assembly.Version.ToString(3) != package.Version.ToString()) throw Invalid();
#else
                if (!OperatingSystem.IsLinux()) throw Invalid();
                File.SetUnixFileMode(candidate, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    (File.GetUnixFileMode(target) & (UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute)));
#endif
                install(candidate);
            }
            finally { if (created && File.Exists(candidate)) File.Delete(candidate); }
        }

#if !NETFRAMEWORK
        // O .NET lê componentes do executável Linux à medida que são precisos. Só trocar depois de fechar a interface.
        void StageLinux(string candidate, string target)
        {
            var pending = candidate + ".pending";
            byte[] expected;
            using (var file = File.OpenRead(candidate)) expected = SHA256.HashData(file);
            File.Move(candidate, pending);
            _onExit = () =>
            {
                try
                {
                    if (Target() != target || (File.GetAttributes(pending) & FileAttributes.ReparsePoint) != 0) throw Invalid();
                    using (var file = File.OpenRead(pending))
                        if (!CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(file))) throw Invalid();
                    Replace(pending, target);
                }
                catch
                {
                    if (File.Exists(pending)) File.Delete(pending);
                    throw;
                }
            };
        }

        static void ExtractLinux(Stream input, Stream output)
        {
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var tar = new TarReader(gzip);
            // O pacote produzido por linux/build.py começa pelo executável. Nunca extrair nomes do TAR no disco.
            var entry = tar.GetNextEntry();
            if (entry?.Name != "sidsPS5/sidsPS5" || entry.EntryType != TarEntryType.RegularFile ||
                entry.Length < 64 || entry.Length > 2 * MaxDownload || entry.DataStream == null) throw Invalid();
            var header = new byte[20];
            entry.DataStream.ReadExactly(header);
            if (header[0] != 127 || header[1] != 'E' || header[2] != 'L' || header[3] != 'F' || header[4] != 2 || header[5] != 1
                || BitConverter.ToUInt16(header, 18) != (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 183 : 62)) throw Invalid();
            output.Write(header);
            entry.DataStream.CopyTo(output);
            if (output.Length != entry.Length) throw Invalid();
        }
#endif

        internal static void Replace(string candidate, string target)
        {
#if NETFRAMEWORK
            // O Windows deixa mudar o nome do executável aberto, mas não escrever por cima dele.
            var previous = target + ".sids.old";
            if (File.Exists(previous))
            {
                var old = AssemblyName.GetAssemblyName(previous);
                if (old.Name != "sidsPS5" || old.Version >= Current) throw Invalid();
                File.Delete(previous);
            }
            File.Move(target, previous);
            try { File.Move(candidate, target); }
            catch { File.Move(previous, target); throw; }
#else
            File.Move(candidate, target, true);
#endif
        }

        static Ps5Exception Invalid() => new Ps5Exception(T("A atualização não passou na verificação. O sidsPS5 mantém a versão atual."));
    }
}
