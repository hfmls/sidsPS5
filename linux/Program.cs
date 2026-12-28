using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SidsPS5.Core;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Linux
{
    sealed partial class Desktop
    {
        readonly Tk _ui;
        Session _session;
        Store Store => _session.Store;
        Overview Overview => _session.Overview;

        [System.Runtime.Versioning.SupportedOSPlatform("linux")]
        static int Main(string[] args)
        {
            var check = args.SequenceEqual(new[] { "--self-test" });
            try
            {
                using var scratch = check ? new ZipWorkspace() : null;
                var data = scratch?.Folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sidsPS5");
                Directory.CreateDirectory(data, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                AppUpdates updates;
                using (var ui = new Tk())
                {
                    var app = new Desktop(ui, data);
                    updates = app.Store.Updates;
                    if (check) app.Test();
                    else app.Open();
                }
                updates.Stop();
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"sidsPS5 · {RuntimeInformation.ProcessArchitecture} · Linux + Tk 8.6\n{e}");
                return 1;
            }
        }

        Desktop(Tk ui, string folder)
        {
            _ui = ui;
            _session = new Session(folder);
            Load();
        }

        void Load()
        {
            _ui.Load();
            Fill(Store.Config);
            Profiles();
            Set("fw", Store.Config.Ps5Firmware);
            Set("hours", Store.Config.CheckHours.ToString());
            Set("autoApp", Store.Config.AutoUpdateApp ? "1" : "0");
            Set("offline", Store.Config.OfflineMode ? "1" : "0");
            Set("notify", Store.Config.NotifyTransfers ? "1" : "0");
            Set("anonymous", Store.Config.AnonymousReport ? "1" : "0");
            Set("news", "sidsPS5 " + AppUpdates.Current.ToString(3) + " · " + AppUpdates.News);
            Set("token", Store.Config.GithubToken);
            Set("location", "sidsPS5 " + typeof(Desktop).Assembly.GetName().Version.ToString(3) + "   ·   " + Store.Folder);
            Set("folder", "/data");
            Refresh();
            Eval("wm deiconify .; update");
        }

        void Test()
        {
            _session.StartDemo();
            Refresh();
            ShowNews();
            if (Eval("winfo manager .n.home.news") != "pack" || Get("news") == "") throw new InvalidDataException();
            if (Overview.Find("orion") == null || Eval("llength [.n.tools.list.t children {}]") == "0") throw new InvalidDataException();
            foreach (var page in new[] { "home", "tools", "ps", "files", "send", "settings" }) Eval($".n select .n.{page}; update");
            Eval("set action {}; .n.settings.update.auto invoke");
            if (Get("action") != "autoApp") throw new InvalidDataException();
            Execute("autoApp");
            Set("action", "");
            if (new Store(Store.Folder).Config.AutoUpdateApp || Get("updateNote") == "") throw new InvalidDataException();
            Eval(".n.tools.list.t selection set orion; update");
            if (Get("description") != Overview.Find("orion").Tool.Desc) throw new InvalidDataException();
            Execute("favorite");
            if (Eval("lindex [.n.tools.list.t children {}] 0") != "orion" || !_session.IsFavorite("orion")) throw new InvalidDataException();
            Execute("favorite");
            if (_session.IsFavorite("orion")) throw new InvalidDataException();
            Eval("after 100 {.d.f.actions.cancel invoke}");
            if (Confirm("sidsPS5", "ZIP", T("Instalar"))) throw new InvalidDataException();
            Work(r => { r(50, "sidsPS5"); _session.SaveProfile("demo", new ConsoleProfile { Ps5Ip = "127.0.0.1" }); });
            if (new Store(Store.Folder).Config.Profiles.Count != 1) throw new InvalidDataException();
            _session.StopDemo();
            Store.UpdateConfig(c => c.Ps5Ip = "127.0.0.1");
            _session.ToggleFolder("/data/test [1]");
            Store.SaveScan(new Scan { Host = _session.Host });
            Store.SaveScan(new Scan { Host = _session.Host, Apps = { new InstalledApp { Tid = "test" } } });
            _session.Refresh();
            Refresh();
            if (Eval("lindex $bookmarks 0") != "/data/test [1]" || Overview.Scan.Changes?.Count != 1 ||
                DownloadCleanup.Preview(_session).Count != 0) throw new InvalidDataException();
            Eval("set action {}; .n.files.nav.star.m.remove invoke 0");
            if (Get("action") != "forgetFolder") throw new InvalidDataException();
            Execute("forgetFolder");
            if (_session.FolderFavorites.Count != 0) throw new InvalidDataException();
            _files.Add(new RemoteItem { Name = "first.bin" });
            _files.Add(new RemoteItem { Name = "Config.ini" });
            Set("fileSearch", "CONFIG");
            Execute("fileFilter");
            if (Eval(".n.files.list.t children {}") != "1") throw new InvalidDataException();
            Eval("set action {}; .n.settings.options.offline invoke");
            if (Get("action") != "preferences") throw new InvalidDataException();
            Execute("preferences");
            if (!new Store(Store.Folder).Config.OfflineMode || Get("fileSearch") != "" || Get("updateNote") != T("Modo offline"))
                throw new InvalidDataException();
            ReloadSettings();
            if (Get("offline") != "1" || Get("anonymous") != "1") throw new InvalidDataException();
            Console.WriteLine($"sidsPS5 {RuntimeInformation.ProcessArchitecture} · Tk {Eval("package present Tk")} · OK");
        }

        void Set(string key, string value) => _ui.Set(key, value);
        string Get(string key) => _ui.Get(key);
        string Eval(string code) => _ui.Eval(code);

        bool Dialog(string title, string message, string action, string input = null)
        {
            Set("heading", title);
            Set("message", message);
            Set("ok", action ?? T("Fechar"));
            Set("confirm", action == null ? "0" : "1");
            Set("ask", input == null ? "0" : "1");
            Set("value", input);
            return Eval("dialog") == "1";
        }

        bool Confirm(string title, string message, string action) => Dialog(title, message, action);
        void Show(string message, string title = "sidsPS5") => Dialog(title, message, null);
        string Ask(string title, string message, string value) => Dialog(title, message, T("Guardar"), value) ? Get("value").Trim() : null;

        void ShowNews() => Eval("pack .n.home.news -after .n.home.title -anchor w -pady 6");

        void Open()
        {
            var store = Store;
            if (store.FirstLaunchAfterUpdate()) ShowNews();
            Task check = null;
            if (store.Updates.Due(store))
                check = Task.Run(() => store.Updates.Check(store, true, (_, __) => { }));
            if (_session.CheckIsDue) Handle("refresh");
            while (true)
            {
                if (check?.IsCompleted == true)
                {
                    check = null;
                    UpdateStatus();
                }
                if (check == null && store.Updates.Due(store))
                    check = Task.Run(() => store.Updates.Check(store, true, (_, __) => { }));
                if (check != null) UpdateStatus();
                if (Get("action") == "")
                {
                    if (check == null && (store.Config.OfflineMode || !store.Config.AutoUpdateApp || store.Updates.Installed != null))
                        Eval("vwait action");
                    else
                    {
                        Set("waitMs", check == null ? "60000" : "500");
                        Eval("set tick [after $waitMs {act tick}]; vwait action; after cancel $tick");
                    }
                }
                var action = Get("action");
                Set("action", "");
                if (action == "quit") break;
                if (action != "tick") Handle(action);
            }
        }

        void UpdateStatus()
        {
            Set("updateNote", Store.Updates.Status(Store));
            if (Store.Updates.Installed != null) Set("status", Get("updateNote"));
            var disabled = Store.Config.OfflineMode || Store.Updates.Installed != null || Store.Updates.Checking;
            Eval(".n.settings.update.appUpdate state " + (disabled ? "disabled" : "!disabled"));
        }

        void Handle(string action)
        {
            try { Execute(action); }
            catch (OperationCanceledException) { Show(T("Cancelado.")); }
            catch (Exception e)
            {
                if (!(e is Ps5Exception)) Store.Log(Store.Folder, e);
                Show(e.Message, T("Não foi possível concluir"));
            }
        }

        // A janela e o intérprete pertencem à thread principal. Só o trabalho demorado vai para outra.
        void Notify(bool success)
        {
            if (!Store.Config.NotifyTransfers || Eval("wm state .") != "iconic") return;
            try
            {
                var info = new System.Diagnostics.ProcessStartInfo("/usr/bin/notify-send") { UseShellExecute = false };
                info.ArgumentList.Add("sidsPS5");
                info.ArgumentList.Add(success ? T("Transferência concluída.") : T("A transferência falhou."));
                using var notification = System.Diagnostics.Process.Start(info);
            }
            catch (System.ComponentModel.Win32Exception) { Eval("bell"); }
        }

        void Work(Action<Report> work, bool transfer = false)
        {
            using var cancel = new CancellationTokenSource();
            var gate = new object();
            var latest = (percent: 0, message: T("A preparar…"));
            Set("progress", latest.message);
            Eval("startJob");
            try
            {
                var task = Task.Run(() => work((p, m) =>
                {
                    cancel.Token.ThrowIfCancellationRequested();
                    lock (gate) latest = (p, m);
                }));
                while (!task.IsCompleted)
                {
                    lock (gate) { Set("progress", latest.message); Set("percent", latest.percent.ToString()); }
                    Eval("update");
                    if (Get("cancelled") == "1") cancel.Cancel();
                    Thread.Sleep(35);
                }
                task.GetAwaiter().GetResult();
                if (transfer) Notify(true);
            }
            catch (OperationCanceledException) { throw; }
            catch { if (transfer) Notify(false); throw; }
            finally
            {
                Eval("endJob");
                _session.Refresh();
                Refresh();
            }
        }

        void Add(string view, string id, params string[] cells)
        {
            Set("id", id);
            Set("cells", "");
            foreach (var cell in cells) { Set("cell", cell); Eval("lappend cells $cell"); }
            Eval(view + " insert {} end -id $id -values $cells");
        }

        void Clear(string view) => Eval(view + " delete [" + view + " children {}]");
        string Selected(string view) => Eval("selectRow " + view);

        void Refresh()
        {
            var scan = Overview.Scan;
            Set("changes", T("O que mudou ({0})", scan?.Changes?.Count ?? 0));
            Eval(scan?.Changes == null ? "pack forget .n.home.changes" : "pack .n.home.changes -before .n.home.list -anchor w");
            FolderMenu();
            Set("status", _session.Demo ? T("Demonstração") : Store.Config.OfflineMode ? T("Modo offline") :
                scan == null ? T("PS5 por ligar") : $"{scan.Host}   ·   {Overview.Firmware}");
            UpdateStatus();
            Set("demoLabel", _session.Demo ? T("Sair da demonstração") : T("Ver com dados de exemplo"));
            Eval(".n.home.a.demo configure -text $demoLabel");
            var updates = UpdateQueue.Candidates(_session).Count();
            Set("updates", T("Atualizar em conjunto ({0})", updates));
            Eval(".n.home.a.batch configure -text $updates");
            Eval(updates > 1 && !_session.Demo && !Store.Config.OfflineMode ? ".n.home.a.batch state !disabled" : ".n.home.a.batch state disabled");
            Clear(".n.home.list.t");
            foreach (var t in Overview.Tools.OrderByDescending(t => t.Status == ToolStatus.Outdated).ThenByDescending(t => t.Tool.IsCore))
                if (t.Installed || t.Tool.IsCore || t.Sent)
                    Add(".n.home.list.t", t.Tool.Id, t.Tool.Name, t.Version, t.Latest?.Tag, Status.StatusText(t));
            Clear(".n.ps.list.t");
            var i = 0;
            if (scan != null)
            {
                foreach (var a in scan.Homebrew) Add(".n.ps.list.t", (++i).ToString(), a.AppName ?? a.Name, a.Tid, a.Version);
                foreach (var a in scan.Apps) Add(".n.ps.list.t", (++i).ToString(), a.Name, a.Tid, a.Version);
            }
            Clear(".n.send.list.t");
            foreach (var h in Overview.History) Add(".n.send.list.t", (++i).ToString(), h.Label, h.Target, h.Detail);
            Tools();
        }

        void Tools()
        {
            var selected = Selected(".n.tools.list.t");
            Clear(".n.tools.list.t");
            foreach (var t in Overview.Tools.OrderByDescending(t => _session.IsFavorite(t.Tool.Id)))
            {
                var id = t.Tool.Id;
                if (!(t.Tool.Name + " " + t.CategoryName + " " + t.Tool.ZipTitleId).Contains(Get("search"), StringComparison.OrdinalIgnoreCase)) continue;
                var favorite = _session.IsFavorite(id);
                Add(".n.tools.list.t", id, (favorite ? "★  " : "") + t.Tool.Name, t.CategoryName, t.Latest?.Tag, Status.StatusText(t));
                _ui.Set("favoriteLabel", favorite ? T("Remover dos favoritos") : T("Adicionar aos favoritos"), id);
                _ui.Set("desc", t.Tool.Desc, id);
                _ui.Set("ignoreLabel", t.Status == ToolStatus.Outdated && t.Latest?.Available == true ?
                    (t.Ignored ? T("Voltar a avisar") : T("Ignorar esta versão")) : "", id);
                _ui.Set("caninstall", t.CanInstall && !t.Covered && !_session.Demo && !Store.Config.OfflineMode ? "1" : "0", id);
                _ui.Set("hasfile", t.Asset != null && !Store.Config.OfflineMode ? "1" : "0", id);
                _ui.Set("backup", !_session.Demo && Downloads.PreviousZip(Store, t.Tool) != null ? "1" : "0", id);
                _ui.Set("verb", !t.Installed ? T("Instalar") : t.Status == ToolStatus.Current ? T("Reinstalar") : T("Atualizar"), id);
            }
            Set("selected", selected);
            Eval("set w .n.tools.list.t; if {$selected ne {} && [$w exists $selected]} {$w selection set $selected; $w see $selected}; describe");
        }

        void Execute(string action)
        {
            var tool = Overview.Find(Selected(".n.tools.list.t"));
            switch (action)
            {
                case "connect": Eval(".n select .n.ps"); break;
                case "details":
                    Set("search", "");
                    Tools();
                    Set("selected", Selected(".n.home.list.t"));
                    Eval(".n select .n.tools; if {$selected ne {}} {.n.tools.list.t selection set $selected; .n.tools.list.t see $selected}");
                    break;
                case "filter": Tools(); break;
                case "fileFilter": FilterFiles(); break;
                case "ignore":
                    if (tool != null) { _session.ToggleIgnored(tool); Refresh(); }
                    break;
                case "favorite":
                    if (tool != null) { _session.ToggleTool(tool.Tool.Id); Tools(); }
                    break;
                case "changes":
                    if (Overview.Scan?.Changes is ScanChanges changes) Show(changes.Summary(), T("O que mudou"));
                    break;
                case "cleanup":
                    DownloadCleanup cleanup = null;
                    Work(r => cleanup = DownloadCleanup.Preview(_session));
                    if (cleanup.Count == 0) { Show(cleanup.Summary); break; }
                    if (!Confirm(T("Limpar downloads antigos…"), cleanup.Summary, T("Apagar"))) break;
                    string cleaned = null;
                    Work(r => cleaned = cleanup.Apply(_session));
                    Show(cleaned);
                    break;
                case "autoApp":
                    Store.UpdateConfig(c => c.AutoUpdateApp = Get("autoApp") == "1");
                    UpdateStatus();
                    break;
                case "preferences":
                    Store.UpdateConfig(c =>
                    {
                        c.OfflineMode = Get("offline") == "1";
                        c.NotifyTransfers = Get("notify") == "1";
                        c.AnonymousReport = Get("anonymous") == "1";
                    });
                    if (Store.Config.OfflineMode) ResetFiles();
                    Refresh();
                    break;
                case "news": Show(AppUpdates.News, "sidsPS5 " + AppUpdates.Current.ToString(3)); break;
                case "exportPrefs":
                    if (!Confirm(T("Exportar preferências…"), Preferences.Disclosure, T("Guardar"))) break;
                    var export = Eval("tk_getSaveFile -defaultextension .json -initialfile sidsPS5.json");
                    if (export == "") break;
                    Preferences.Export(Store, export);
                    Show(T("Guardado."));
                    break;
                case "importPrefs":
                    var import = Eval("tk_getOpenFile -filetypes {{{JSON} {.json}}}");
                    if (import == "") break;
                    var prefs = Preferences.Read(import);
                    if (!Confirm(T("Importar preferências…"), prefs.Summary, T("Importar"))) break;
                    Store.Import(prefs);
                    ReloadSettings();
                    Show(T("Guardado."));
                    break;
                case "appUpdate":
                    Work(r => Store.Updates.Check(Store, false, r));
                    break;
                case "demo":
                    if (_session.Demo) _session.StopDemo(); else _session.StartDemo();
                    ResetFiles();
                    Refresh();
                    break;
                case "check": case "refresh":
                    Store.Config.RequireOnline();
                    int errors = 0;
                    Work(r =>
                    {
                        errors = _session.CheckReleases(action == "check", r);
                        if (action == "check" && !_session.Demo && Overview.Scan != null) _session.ScanPs5(r);
                    });
                    if (errors > 0) Show(T("{0} ferramentas ficaram por verificar.", errors));
                    break;
                case "how": Show(tool.Tool.Install + "\n\n" + tool.Tool.Notes + "\n" + tool.Source, tool.Tool.Name); break;
                case "notes": Show(tool.Latest?.Notes ?? tool.Tool.Desc, tool.Tool.Name); break;
                case "download":
                    string path = null;
                    Work(r => path = Downloads.Get(Store, tool.Tool, tool.Latest, tool.Asset, (n, size) => r(Percent(n, size), tool.Asset.Name)), true);
                    Show(path, T("Descarregado."));
                    break;
                case "install":
                    InstallPlan plan = null;
                    Work(r => plan = Installer.Plan(_session, tool.Tool));
                    Install(plan, tool.Tool.Name);
                    break;
                case "restore":
                    if (Downloads.PreviousZip(Store, tool.Tool) is string old) LocalZip(old, Path.GetFileName(old), expected: tool.Tool.ZipTitleId);
                    break;
                case "batch":
                    UpdateQueue batch = null;
                    Work(r => batch = UpdateQueue.Prepare(_session, r));
                    if (!Confirm(batch.Title, batch.Summary, T("Atualizar"))) break;
                    string result = null;
                    Work(r => result = batch.Run(_session, r), true);
                    Show(result, T("Atualizações"));
                    break;
                case "report":
                    Set("report", TextReport.Build(Overview, _session.Catalog, Store.Config.AnonymousReport));
                    Eval("clipboard clear; clipboard append -- $report");
                    Show(T("Copiado."));
                    break;
                case "payload": case "sendUri": SendPayload(action == "payload"); break;
                case "save": Settings(); break;
                case "scan": case "saveProfile": case "useProfile": case "forget": case "discover": ConsoleAction(action); break;
                default: Files(action); break;
            }
        }

        static int Percent(long n, long total) => total <= 0 ? 0 : (int)Math.Min(100, n * 100 / total);

        void Install(InstallPlan plan, string name)
        {
            if (!Confirm(T("Instalar {0}?", name), plan.Summary + "\n\n" + plan.Details, T("Instalar"))) return;
            Change(r => Installer.Run(_session, plan, r));
        }

        void Change(Func<Report, InstallResult> change)
        {
            InstallResult result = null;
            var refreshed = true;
            Work(r => { result = change(r); refreshed = _session.RescanAfterChange(r); }, true);
            var message = result.Message + "\n\n" + result.NextStep;
            if (!refreshed) message += "\n" + T("Não consegui voltar a ler a PS5. Quando ela responder, carrega em «Verificar agora», no Início.");
            Show(message.Trim(), result.Confirmed ? T("Enviado") : T("Falta confirmar na PS5"));
        }

        void Profiles()
        {
            Set("profiles", "");
            foreach (var p in Store.Config.Profiles) { Set("item", p.Name); Eval("lappend profiles $item"); }
            Eval(".n.ps.profiles.list configure -values $profiles; .n.ps.profiles.list set {}");
        }

        void Fill(ConsoleProfile p)
        {
            Set("ip", p.Ps5Ip);
            Set("port", p.Ps5FtpPort.ToString());
            Set("user", p.Ps5User);
            Set("pass", p.Ps5Pass);
        }

        void ConsoleAction(string action)
        {
            var selected = int.Parse(Eval(".n.ps.profiles.list current"));
            var profile = selected < 0 ? null : Store.Config.Profiles[selected];
            switch (action)
            {
                case "useProfile": if (profile != null) Fill(profile); return;
                case "forget":
                    if (profile != null && Confirm(T("Esquecer o perfil {0}?", profile.Name), T("A ligação atual mantém-se."), T("Esquecer")))
                    { _session.ForgetProfile(profile); Profiles(); Fill(Store.Config); }
                    return;
                case "discover":
                    Store.Config.RequireOnline();
                    List<FoundConsole> found = null;
                    Work(r => found = Network.Discover(r));
                    if (found.Count == 0) Show(T("Não encontrei nenhuma PS5. Confirma que está ligada, na mesma rede e com o jailbreak feito, ou escreve o IP."));
                    foreach (var c in found)
                        if (Confirm(T("Ligar a {0}", c.Ip), c.Ip, T("Ligar")))
                        { Fill(new ConsoleProfile { Ps5Ip = c.Ip, Ps5FtpPort = c.FtpPort > 0 ? c.FtpPort : 2121 }); ConsoleAction("scan"); break; }
                    return;
            }
            var ip = Get("ip").Trim();
            if (!IPAddress.TryParse(ip, out var address) || address.AddressFamily != AddressFamily.InterNetwork || address.ToString() != ip)
                throw new Ps5Exception(T("Este IP não está certo. São quatro números separados por pontos, como 192.168.1.50."));
            if (!ushort.TryParse(Get("port") == "" ? "2121" : Get("port"), out var port) || port == 0)
                throw new Ps5Exception(T("A porta é um número de 1 a 65535. Deixa vazio para a app a encontrar."));
            var target = new ConsoleProfile { Ps5Ip = ip, Ps5FtpPort = port, Ps5User = Get("user"), Ps5Pass = Get("pass"),
                Ps5Firmware = profile?.Ps5Ip == ip ? profile.Ps5Firmware : "" };
            if (action == "saveProfile")
            {
                var name = Ask(T("Guardar perfil…"), T("Os dados FTP ficam guardados neste PC sem cifra."), ip);
                if (name != null) { _session.SaveProfile(name, target); Profiles(); }
                return;
            }
            ResetFiles();
            Work(r => _session.SwitchTo(target, r));
            Fill(Store.Config);
            Set("fw", Store.Config.Ps5Firmware);
        }

        void Settings()
        {
            var language = All[int.Parse(Eval(".n.settings.language.c current"))].Code;
            if (!int.TryParse(Get("hours"), out var hours) || hours < 1 || hours > 168) throw new Ps5Exception(T("Horas entre verificações") + " (1–168)");
            var fw = Get("fw").Trim();
            if (fw != "") fw = Versions.NormalizeFirmware(fw) ?? throw new Ps5Exception(T("Firmware da PS5") + " (NN.NN)");
            Store.UpdateConfig(c => { c.Ps5Firmware = fw; c.CheckHours = hours; c.Language = language; c.GithubToken = Get("token").Trim(); });
            if (language != Current.Code) ReloadSettings();
            else { _session.Refresh(); Refresh(); }
            Show(T("Guardado."));
        }

        void ReloadSettings()
        {
            var demo = _session.Demo;
            _session = new Session(Store);
            if (demo) _session.StartDemo();
            ResetFiles();
            Eval("destroy .top .n");
            Load();
            Eval(".n select .n.settings");
        }

        void SendPayload(bool file)
        {
            _session.RequireReal();
            var path = file ? Eval("tk_getOpenFile -filetypes {{{ELF / BIN} {.elf .bin}}}") : Get("uri").Trim();
            if (path == "") return;
            var port = Ports.Elfldr;
            if (file) Work(r => port = Payload.ChoosePort(path, Payload.IsElf(path), Network.OpenPorts(_session.Host, Ports.Payload)));
            else if (!Payload.IsAddress(path)) throw new Ps5Exception(T("o endereço não é válido"));
            if (!Confirm(T("Enviar {0}?", Path.GetFileName(path)), T("Segue para a PS5 em {0}. Confirma que serve para o firmware da tua consola: um payload errado pode bloqueá-la.", _session.Host)
                + $"\n{path}\n{port}", T("Enviar"))) return;
            Change(r =>
            {
                if (file) Installer.SendFile(_session, path, port, r); else Installer.SendUri(_session, path, r);
                return new InstallResult { Confirmed = true, Message = T("Pedido enviado.") };
            });
        }
    }
}
