using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SidsPS5.Core;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Linux
{
    sealed partial class Desktop
    {
        const string FileList = ".n.files.list.t";
        List<RemoteItem> _files = new List<RemoteItem>();
        string _fileHost;

        void FolderMenu()
        {
            var folders = _session.FolderFavorites;
            Set("bookmarks", "");
            Set("recent", "");
            foreach (var path in _session.RecentFolders) { Set("item", path); Eval("lappend recent $item"); }
            foreach (var path in folders) { Set("item", path); Eval("lappend bookmarks $item"); }
            Set("toggleFolder", folders.Contains(Get("folder")) ? T("Remover dos favoritos") : T("Adicionar aos favoritos"));
            Eval("folderMenu");
        }

        void ResetFiles()
        {
            _fileHost = null;
            _files.Clear();
            Clear(FileList);
            Set("folder", "/data");
            Set("listed", "0");
            Set("fileSearch", "");
            Set("freeSpace", "");
            Set("moving", "");
            FolderMenu();
            Eval("fileActions");
        }

        void Browse(string folder)
        {
            List<RemoteItem> files = null;
            string free = "";
            Work(r => { using var ftp = _session.OpenFtp(); files = ftp.List(folder); free = Session.FreeSpace(ftp, folder); });
            Set("freeSpace", free);
            if (folder != Get("folder")) Set("fileSearch", "");
            _session.RememberFolder(folder);
            _fileHost = _session.Host;
            _files = files;
            Set("listed", "1");
            Set("folder", folder);
            FolderMenu();
            FilterFiles();
        }

        void FilterFiles()
        {
            var search = Get("fileSearch").Trim();
            Clear(FileList);
            for (int i = 0; i < _files.Count; i++)
            {
                var f = _files[i];
                if (!f.Name.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
                var ext = f.IsFolder ? "" : Path.GetExtension(f.Name).ToLowerInvariant();
                _ui.Set("verbFile", ext == ".elf" ? T("Correr na PS5…") : ext is ".zip" or ".pkg" ? T("Instalar na PS5…") : "", i.ToString());
                Add(FileList, i.ToString(), f.Name + (f.IsFolder ? "/" : ""), f.IsFolder ? "" : $"{f.Size:N0} B");
            }
            Eval("fileActions");
        }

        void Files(string action)
        {
            _session.RequireReal();
            var folder = Get("folder");
            switch (action)
            {
                case "recentFolder":
                    if (int.TryParse(Get("chosen"), out var iRecent) && _session.RecentFolders.ElementAtOrDefault(iRecent) is string recent)
                        Browse(recent);
                    return;
                case "backupConfig": case "restoreConfig":
                    if (_fileHost != _session.Host) throw new Ps5Exception(T("Abre primeiro uma pasta"));
                    BackupSettings(folder, action == "restoreConfig");
                    return;
                case "toggleFolder":
                    if (_fileHost == _session.Host) { _session.ToggleFolder(folder); FolderMenu(); }
                    return;
                case "bookmark": case "forgetFolder":
                    if (int.TryParse(Get("chosen"), out var index) && _session.FolderFavorites.ElementAtOrDefault(index) is string path)
                    {
                        if (action == "bookmark") Browse(path);
                        else { _session.ToggleFolder(path); FolderMenu(); }
                    }
                    return;
                case "installZip":
                    var zip = Eval("tk_getOpenFile -filetypes {{{ZIP} {.zip .ZIP}}}");
                    if (zip != "") LocalZip(zip, Path.GetFileName(zip));
                    return;
                case "data": Browse("/data"); return;
                case "homebrew": Browse(Scanner.HomebrewFolders[0]); return;
                case "reload": Browse(folder); return;
                case "up": Browse(RemotePath.Parent(folder)); return;
                case "stopMove": Set("moving", ""); Eval("fileActions"); return;
            }
            if (_fileHost != _session.Host) throw new Ps5Exception(T("Abre primeiro uma pasta"));
            if (action == "upload" || action == "folder")
            {
                var local = Eval(action == "folder" ? "tk_chooseDirectory" : "tk_getOpenFile");
                if (local == "") return;
                if (action == "upload" && local.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && LocalZip(local, Path.GetFileName(local), true))
                { Browse(folder); return; }
                Transfer(folder, local, null);
                Browse(folder);
                return;
            }
            if (action == "new")
            {
                var name = Ask(T("Nova pasta"), folder, "");
                if (name == null) return;
                RequireName(name);
                var path = RemotePath.Join(folder, name);
                if (Confirm(T("Nova pasta"), path + Warning(path), T("Criar"))) Write((ftp, r) => ftp.CreateFolder(path));
                return;
            }
            if (action == "paste")
            {
                var from = Get("moving");
                var to = RemotePath.Join(folder, RemotePath.Name(from));
                if (from == "" || RemotePath.IsInside(to, from) || to == from) return;
                if (Confirm(T("Mover {0}?", from), to + Warning(from) + Warning(to), T("Mover")))
                {
                    Write((ftp, r) => ftp.Move(from, to));
                    Set("moving", "");
                    Eval("fileActions");
                }
                return;
            }
            if (!int.TryParse(Selected(FileList), out var i)) return;
            var item = _files[i];
            var remote = RemotePath.Join(folder, item.Name);
            switch (action)
            {
                case "open" when item.IsFolder: Browse(remote); return;
                case "open": case "get":
                    var dest = Eval("tk_chooseDirectory");
                    if (dest != "") Transfer(folder, dest, item);
                    return;
                case "run" when !item.IsFolder:
                    var ext = Path.GetExtension(remote).ToLowerInvariant();
                    if (ext == ".zip")
                    {
                        using var temp = new ZipWorkspace();
                        var local = Path.Combine(temp.Folder, "app.zip");
                        Work(r => { using var ftp = _session.OpenFtp(); ftp.Download(remote, local, n => r(Percent(n, item.Size), item.Name)); });
                        LocalZip(local, item.Name);
                    }
                    else if (ext == ".pkg" && Confirm(T("Instalar {0}?", item.Name), $"{_session.Host}\n{remote}", T("Instalar")))
                        Change(r => Installer.InstallOnConsole(_session, remote, r));
                    else if (ext == ".elf" && Confirm(T("Correr {0}?", item.Name), remote + "\n" +
                        T("Corre na PS5 em {0}. Confirma que serve para o firmware da tua consola: um payload errado pode bloqueá-la.", _session.Host), T("Correr")))
                        Change(r => { Installer.RunOnConsole(_session, remote, r); return new InstallResult { Confirmed = true, Message = T("Pedido enviado.") }; });
                    Browse(folder);
                    return;
                case "move":
                    RemotePath.RequireFree(remote);
                    Set("moving", remote);
                    Eval("fileActions");
                    return;
                case "rename":
                    RemotePath.RequireFree(remote);
                    var name = Ask(T("Mudar o nome"), remote + Warning(remote), item.Name);
                    if (name == null || name == item.Name) return;
                    RequireName(name);
                    Write((ftp, r) => ftp.Move(remote, RemotePath.Join(folder, name)));
                    return;
                case "delete":
                    RemotePath.RequireFree(remote);
                    List<RemoteNode> nodes = null;
                    Work(r => { using var ftp = _session.OpenFtp(); nodes = RemoteFiles.Read(ftp, folder, new[] { item }, p => r(0, p)); });
                    var count = nodes.SelectMany(n => n.All).Count();
                    if (Confirm(T("Apagar {0}?", item.Name), remote + "\n" + T("Isto apaga de vez da PS5 em {0}: {1}. Não há reciclagem.",
                        _session.Host, T("{0} itens escolhidos", count)) + Warning(remote), T("Apagar")))
                        Write((ftp, r) => RemoteFiles.Delete(ftp, nodes, p => r(0, p)));
                    return;
            }
        }

        static string Warning(string path) => RemotePath.IsSystem(path) ? "\n\n" +
            T("Atenção: isto mexe numa pasta do sistema da PS5. Pode estragar jogos e dados guardados, ou impedir a consola de arrancar.") : "";

        void BackupSettings(string folder, bool restore)
        {
            if (!ConfigBackup.Allowed(folder))
                throw new Ps5Exception(T("Abre a pasta de configurações da app em /data, /user/data ou num disco externo."));
            ConfigBackup copy = null;
            if (restore)
            {
                var open = Eval("tk_getOpenFile -filetypes {{{ZIP} {.zip .ZIP}}}");
                if (open == "") return;
                Work(r => copy = ConfigBackup.Open(open, folder));
                if (!Confirm(T("Repor configurações…"), copy.RestorePrompt(_session.Host), T("Repor"))) return;
                Work(r => { using var ftp = _session.OpenFtp(); copy.Restore(ftp, r); }, true);
                Browse(folder);
                Show(T("Configurações repostas."));
                return;
            }
            Work(r => { using var ftp = _session.OpenFtp(); copy = ConfigBackup.Capture(ftp, folder, r); });
            if (!Confirm(T("Guardar configurações…"), T("A cópia pode conter dados privados. Guarda-a num local seguro.") + "\n\n" + copy.Summary, T("Guardar"))) return;
            var save = Eval("tk_getSaveFile -defaultextension .zip -initialfile sidsPS5-settings.zip");
            if (save == "") return;
            Work(r => copy.Save(save), true);
            Show(T("Guardado."));
        }

        static void RequireName(string name)
        {
            if (RemotePath.NameProblem(name) is string problem) throw new Ps5Exception(problem);
        }

        void Write(Action<FtpClient, Report> action)
        {
            Work(r => { using (var ftp = _session.OpenFtp()) action(ftp, r); _session.RescanAfterChange(r); });
            Browse(Get("folder"));
        }

        bool LocalZip(string local, string name, bool optional = false, string expected = null)
        {
            InstallPlan plan = null;
            Work(r => plan = Installer.PlanZip(_session, local, name, expected));
            if (plan == null)
            {
                if (optional) return false;
                throw HomebrewZip.Invalid();
            }
            Install(plan, name);
            return true;
        }

        void Transfer(string folder, string local, RemoteItem item)
        {
            var upload = item == null;
            TransferPlan plan = null;
            Work(r =>
            {
                using var ftp = _session.OpenFtp();
                plan = upload ? RemoteFiles.PlanUpload(ftp, new[] { local }, folder, p => r(0, p))
                    : RemoteFiles.PlanDownload(RemoteFiles.Read(ftp, folder, new[] { item }, p => r(0, p)), local);
            });
            var total = plan.Bytes;
            var details = $"{_session.Host}\n{folder}\n{local}\n{T("{0} ficheiros", plan.Files.Count)} · {total:N0} B";
            if (upload) details += Warning(folder);
            if (plan.Replaced.Count > 0) details += "\n\n" + T("{0} ficheiros já lá estão e vão ser substituídos.", plan.Replaced.Count)
                + "\n" + string.Join("\n", plan.Replaced.Take(10).Select(f => upload ? f.Remote : f.Local));
            if (!Confirm(upload ? T("Enviar {0}?", Path.GetFileName(local)) : T("Descarregar") + " " + item.Name,
                details, upload ? T("Enviar") : T("Descarregar"))) return;
            Work(r =>
            {
                using var ftp = _session.OpenFtp();
                void Progress(int i, long done) => r(Percent(done, total), i < plan.Files.Count ? plan.Files[i].Remote : folder);
                if (upload) { RemoteFiles.Upload(ftp, plan, Progress); _session.RescanAfterChange(r); }
                else RemoteFiles.Download(ftp, plan, Progress);
            }, true);
        }
    }
}
