using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SidsPS5.Core;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Views
{
    /// <summary>
    /// O que muda ficheiros, no PC ou na consola. Cada ação guarda a consola e a pasta que estavam à vista quando foi
    /// pedida, e só escreve depois de o utilizador confirmar.
    /// </summary>
    partial class FilesView
    {
        /// <summary>Janela do Windows para escolher uma pasta do PC: só os testes a trocam.</summary>
        internal static Func<Window, string, string> PickFolder = FolderPicker.Show;

        List<string> _moving; // caminhos escolhidos em «Mover…», à espera da pasta de destino

        void OnBackupMenu(object sender, RoutedEventArgs e)
        {
            if (!_shell.Idle || !CanSend) return;
            var menu = new ContextMenu { PlacementTarget = BackupMenu, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            var save = new MenuItem { Header = T("Guardar configurações…") };
            var restore = new MenuItem { Header = T("Repor configurações…") };
            save.Click += async (_, __) => await BackupSettings(false);
            restore.Click += async (_, __) => await BackupSettings(true);
            menu.Items.Add(save);
            menu.Items.Add(restore);
            menu.IsOpen = true;
        }

        async Task BackupSettings(bool restore)
        {
            var here = (host: _host, folder: _folder);
            var title = restore ? T("Repor configurações…") : T("Guardar configurações…");
            if (!ConfigBackup.Allowed(here.folder))
            {
                await _shell.Show(title, T("Abre a pasta de configurações da app em /data, /user/data ou num disco externo."), T("Fechar"));
                return;
            }
            ConfigBackup copy = null;
            if (restore)
            {
                var open = new OpenFileDialog { Title = title, Filter = "ZIP|*.zip" };
                if (open.ShowDialog(_shell) != true) return;
                if (!await _shell.Run(title, _ => copy = ConfigBackup.Open(open.FileName, here.folder))) return;
                if (await _shell.Confirm(title, copy.RestorePrompt(here.host), T("Repor")))
                    await Change(here, title, copy.Restore, T("Configurações repostas."), transfer: true);
                return;
            }
            if (!await _shell.Run(title, report =>
            {
                using (var ftp = Connect(here.host)) copy = ConfigBackup.Capture(ftp, here.folder, report);
            })) return;
            if (!await _shell.Confirm(title, T("A cópia pode conter dados privados. Guarda-a num local seguro."), T("Guardar"), copy.Summary)) return;
            var save = new SaveFileDialog { Title = title, Filter = "ZIP|*.zip", FileName = $"sidsPS5-{DateTime.Now:yyyyMMdd-HHmmss}.zip" };
            if (save.ShowDialog(_shell) == true)
                await _shell.Run(title, _ => copy.Save(save.FileName), T("Guardado."), true);
        }

        async void OnNewFolder(object sender, RoutedEventArgs e) => await CreateFolder();
        async void OnRename(object sender, RoutedEventArgs e) => await Rename(Selected[0]);
        async void OnDelete(object sender, RoutedEventArgs e) => await Delete(Selected);
        async void OnDownload(object sender, RoutedEventArgs e) => await Download(new List<Row> { (Row)((FrameworkElement)sender).DataContext });
        async void OnDownloadSelected(object sender, RoutedEventArgs e) => await Download(Selected);
        async void OnRun(object sender, RoutedEventArgs e) => await RunOnConsole(Selected[0]);
        void OnMove(object sender, RoutedEventArgs e) => StartMoving(Selected);
        async void OnMoveHere(object sender, RoutedEventArgs e) => await MoveHere();
        void OnKeep(object sender, RoutedEventArgs e) { _moving = null; ShowSelection(); }

        /// <summary>Escreve na consola e volta a mostrar a pasta, mesmo que tenha falhado: pode ter ficado alguma coisa feita.</summary>
        async Task Change((string host, string folder) here, string title, Action<FtpClient, Report> work, string done, string select = null, bool transfer = false)
        {
            await _shell.Run(title, report =>
            {
                using (var ftp = Connect(here.host)) work(ftp, report);
                _shell.Session.RescanAfterChange(report);
            }, done, transfer);
            if (_shell.Current == Page.Files && Connected && (_host, _folder).Equals(here)) await Browse(here.folder, true, select);
        }

        static string SystemWarning(string path) => RemotePath.IsSystem(path)
            ? "\n\n" + T("Atenção: isto mexe numa pasta do sistema da PS5. Pode estragar jogos e dados guardados, ou impedir a consola de arrancar.") : "";

        static string Lines(IEnumerable<string> lines, int count)
        {
            var shown = lines.Take(10).ToList();
            var more = count - shown.Count;
            if (more > 0) shown.Add(more == 1 ? T("e mais 1") : T("e mais {0}", more));
            return string.Join("\n", shown);
        }

        // ---- criar, mudar o nome e mover --------------------------------------------------

        async Task CreateFolder()
        {
            var here = (_host, _folder);
            var name = await _shell.Ask(T("Nova pasta"), T("Fica em {0}, na PS5.", _folder) + SystemWarning(_folder), "", T("Criar"), RemotePath.NameProblem);
            if (name != null) await Change(here, T("A criar a pasta…"), (ftp, _) => ftp.CreateFolder(RemotePath.Join(here._folder, name)), T("Pasta criada."), name);
        }

        async Task Rename(Row row)
        {
            var here = (_host, _folder);
            var name = await _shell.Ask(T("Mudar o nome"), row.Path + SystemWarning(row.Path), row.Name, T("Mudar"), RemotePath.NameProblem);
            if (name != null && name != row.Name)
                await Change(here, T("A mudar o nome…"), (ftp, _) => ftp.Move(row.Path, RemotePath.Join(here._folder, name)), T("Nome mudado."), name);
        }

        void StartMoving(List<Row> rows)
        {
            _moving = rows.Select(r => r.Path).ToList();
            ShowSelection();
        }

        async Task MoveHere()
        {
            var here = (_host, _folder);
            var (from, to) = (_moving, _folder);
            var one = from.Count == 1;
            if (from.Any(p => RemotePath.Parent(p) == to)) { _shell.Toast(T("É a mesma pasta. Abre aquela para onde queres mover."), Tone.Warn); return; }
            if (from.Any(p => p == to || RemotePath.IsInside(to, p))) { _shell.Toast(T("Uma pasta não pode ir para dentro dela própria."), Tone.Warn); return; }
            var title = one ? T("Mover {0}?", RemotePath.Name(from[0])) : T("Mover {0} itens?", from.Count);
            if (!await _shell.Confirm(title, T("De {0} para {1}, na PS5 em {2}.", RemotePath.Parent(from[0]), to, _host) + SystemWarning(to) + (RemotePath.IsSystem(to) ? "" : SystemWarning(from[0])),
                T("Mover"), one ? null : Lines(from, from.Count))) return;

            var left = from.ToList();
            await Change(here, T("A mover…"), (ftp, report) =>
            {
                foreach (var path in from)
                {
                    report(100 * (from.Count - left.Count) / from.Count, T("A mover {0}…", RemotePath.Name(path)));
                    ftp.Move(path, RemotePath.Join(to, RemotePath.Name(path)));
                    left.Remove(path);
                }
            }, T("Movido."), RemotePath.Name(from[0]));
            _moving = left.Count > 0 ? left : null;
            ShowSelection();
        }

        /// <summary>Ctrl+V: acaba de mover o que está à espera ou envia os ficheiros copiados no Explorador do Windows.</summary>
        async Task Paste()
        {
            if (_moving != null) { await MoveHere(); return; }
            var files = new string[0];
            try { files = Clipboard.GetFileDropList().Cast<string>().ToArray(); }
            catch (System.Runtime.InteropServices.ExternalException) { } // Presa por outro programa.
            if (files.Length > 0) await Send(files);
        }

        // ---- apagar -------------------------------------------------------------------------

        async Task Delete(List<Row> rows)
        {
            var here = (_host, _folder);
            List<RemoteNode> nodes = null;
            if (!await _shell.Run(T("A ver o que vai ser apagado…"), report => nodes = Read(here._host, here._folder, rows, report))) return;

            var all = nodes.SelectMany(n => n.All).ToList();
            var files = all.Where(n => !n.IsFolder).ToList();
            var contents = $"{Count(all.Count - files.Count, files.Count)} ({Ui.Size(files.Sum(f => f.Size))})";
            var title = rows.Count == 1 ? T("Apagar {0}?", rows[0].Name) : T("Apagar {0} itens?", rows.Count);
            if (!await _shell.Confirm(title, T("Isto apaga de vez da PS5 em {0}: {1}. Não há reciclagem.", here._host, contents) + SystemWarning(rows[0].Path), T("Apagar"), Lines(all.Select(n => n.Path), all.Count))) return;

            var done = 0;
            await Change(here, T("A apagar…"), (ftp, report) => RemoteFiles.Delete(ftp, nodes, path => report(100 * done++ / all.Count, T("A apagar {0}…", path))), T("Apagado."));
        }

        List<RemoteNode> Read(string host, string folder, List<Row> rows, Report report)
        {
            using (var ftp = Connect(host)) return RemoteFiles.Read(ftp, folder, rows.Select(r => r.Item), path => report(0, T("A ver {0}…", path)));
        }

        // ---- descarregar ----------------------------------------------------------------------

        async Task Download(List<Row> rows)
        {
            if (!_shell.Idle) { _shell.Toast(T("Espera que a tarefa atual termine."), Tone.Warn); return; }
            if (rows.Count > 1 || rows[0].IsFolder)
            {
                var folder = PickFolder(_shell, T("Escolhe a pasta de destino no PC"));
                if (folder != null) await Receive(rows, folder);
                return;
            }
            var file = rows[0];
            var dialog = new SaveFileDialog { FileName = RemoteFiles.LocalName(file.Name), Filter = T("Todos os ficheiros") + "|*.*", AddExtension = false };
            if (dialog.ShowDialog(_shell) != true) return;
            var plan = new TransferPlan();
            plan.Files.Add(new Transfer { Local = dialog.FileName, Remote = file.Path, Size = file.Bytes });
            await Receive(_host, plan, T("{0} descarregado.", file.Name));
        }

        /// <summary>Descarrega vários itens, com o que têm dentro, para uma pasta do PC.</summary>
        async Task Receive(List<Row> rows, string folder)
        {
            var here = (_host, _folder);
            TransferPlan plan = null;
            if (!await _shell.Run(T("A preparar…"), report => plan = RemoteFiles.PlanDownload(Read(here._host, RemotePath.Parent(rows[0].Path), rows, report), folder))) return;
            if (plan.Replaced.Count > 0)
                plan = await Approve(plan, T("Substituir ficheiros no PC?"), T("Ficam em {0}.", folder), T("Substituir"), plan.Replaced.Select(f => f.Local));
            if (plan != null) await Receive(here._host, plan, plan.Files.Count == 1 ? T("1 ficheiro descarregado.") : T("{0} ficheiros descarregados.", plan.Files.Count));
        }

        Task Receive(string host, TransferPlan plan, string done) => _shell.Run(T("A descarregar…"), report =>
        {
            RequireSpace(plan);
            using (var ftp = Connect(host)) RemoteFiles.Download(ftp, plan, Progress(plan, report, n => T("A descarregar {0}…", n), (n, i, count) => T("A descarregar {0}… ({1} de {2})", n, i, count)));
        }, done, true);

        /// <summary>Vale mais dizê-lo já do que ao fim de uma hora.</summary>
        static void RequireSpace(TransferPlan plan)
        {
            var drive = plan.Files.Count > 0 ? Path.GetPathRoot(plan.Files[0].Local) : "";
            if (!drive.EndsWith(@":\")) return; // Numa pasta de rede não se sabe.
            var free = new DriveInfo(drive).AvailableFreeSpace;
            if (free < plan.Bytes) throw new Ps5Exception(T("O disco {0} não tem espaço suficiente: são precisos {1} e só há {2} livres.", drive, Ui.Size(plan.Bytes), Ui.Size(free)));
        }

        // ---- enviar -----------------------------------------------------------------------------

        async void OnSendFiles(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Multiselect = true, Title = T("Enviar para {0}", _folder), Filter = T("Todos os ficheiros") + "|*.*" };
            if (dialog.ShowDialog(_shell) == true) await Send(dialog.FileNames);
        }

        async void OnSendFolder(object sender, RoutedEventArgs e)
        {
            if (PickFolder(_shell, T("Enviar para {0}", _folder)) is string folder) await Send(new[] { folder });
        }

        void OnDragOver(object sender, DragEventArgs e)
        {
            var accept = CanSend && _shell.Idle && IsEnabled && e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = accept ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            DropText.Text = T("Larga para enviar para {0}", _folder);
            DropHint.Visibility = accept ? Visibility.Visible : Visibility.Collapsed;
        }

        void OnDragLeave(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

        async void OnDrop(object sender, DragEventArgs e)
        {
            DropHint.Visibility = Visibility.Collapsed;
            e.Handled = true;
            e.Effects = DragDropEffects.Copy; // Senão, o programa de origem lê que podem ter sido movidos e pode apagar os originais.
            if (CanSend && _shell.Idle && IsEnabled && e.Data.GetData(DataFormats.FileDrop) is string[] items) await Send(items);
        }

        /// <summary>Envia ficheiros e pastas inteiras para a pasta que está à vista.</summary>
        async Task Send(string[] items)
        {
            var here = (_host, _folder);
            if (items.Length == 1 && items[0].EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && File.Exists(items[0])
                && await OfferZip(items[0], null)) return;
            TransferPlan plan = null;
            if (!await _shell.Run(T("A preparar o envio…"), report =>
            {
                using (var ftp = Connect(here._host)) plan = RemoteFiles.PlanUpload(ftp, items, here._folder, path => report(0, T("A ver {0}…", path)));
            })) return;
            if (plan.Files.Count + plan.Folders.Count == 0) { _shell.Toast(T("Não há nada para enviar."), Tone.Warn); return; }

            var name = Path.GetFileName(items[0]);
            var size = Ui.Size(plan.Bytes);
            var one = items.Length == 1 && plan.Files.Count == 1 && plan.Files[0].Local == items[0];
            var where = one ? T("Vai para {0}, na PS5 em {1} ({2}).", plan.Files[0].Remote, here._host, size)
                : T("Destino: {0}, na PS5 em {1}. Conteúdo: {2} ({3}).", here._folder, here._host, Count(plan.Folders.Count, plan.Files.Count), size);
            plan = await Approve(plan, items.Length == 1 ? T("Enviar {0}?", name) : T("Enviar {0} itens?", items.Length), where + SystemWarning(here._folder), T("Enviar"),
                one ? null : plan.Files.Select(f => $"{f.Remote} ({Ui.Size(f.Size)})"));
            if (plan == null) return;

            await Change(here, T("A enviar…"), (ftp, report) =>
                RemoteFiles.Upload(ftp, plan, Progress(plan, report, n => T("A enviar {0}…", n), (n, i, count) => T("A enviar {0}… ({1} de {2})", n, i, count))),
                items.Length == 1 ? T("{0} enviado.", name) : T("{0} itens enviados.", items.Length), name, true);
        }

        /// <summary>
        /// Pergunta antes de transferir e diz o que vai ser substituído. Devolve o plano aprovado, que pode ser só o que falta, ou null.
        /// </summary>
        async Task<TransferPlan> Approve(TransferPlan plan, string title, string where, string action, IEnumerable<string> details)
        {
            var replaced = plan.Replaced;
            var missing = plan.OnlyMissing();
            var equal = plan.Files.Count - missing.Files.Count;
            var canSkip = equal > 0 && missing.Files.Count > 0;
            var text = where;
            if (replaced.Count == 1) text += "\n\n" + T("Já lá está e vai ser substituído: {0}.", $"{Path.GetFileName(replaced[0].Local)} ({Ui.Size(replaced[0].Existing.Value)})");
            else if (replaced.Count > 1) text += "\n\n" + T("{0} ficheiros já lá estão e vão ser substituídos.", replaced.Count);
            if (canSkip) text += " " + (equal == 1 ? T("«Só o que falta» deixa ficar o que já lá está com o mesmo tamanho.") : T("«Só o que falta» deixa ficar os {0} que já lá estão com o mesmo tamanho.", equal));

            var answer = await _shell.Choose(title, text, replaced.Count > 0 && action == T("Enviar") ? T("Enviar e substituir") : action, canSkip ? T("Só o que falta") : null,
                details == null ? null : Lines(details, plan.Files.Count));
            return answer == Choice.Yes ? plan : answer == Choice.Other ? missing : null;
        }

        /// <summary>O que aparece na barra durante uma transferência: o ficheiro, a posição dele, a velocidade e o tempo que falta.</summary>
        static Action<int, long> Progress(TransferPlan plan, Report report, Func<string, string> one, Func<string, int, int, string> many)
        {
            var total = plan.Bytes;
            var pace = new Pace();
            return (index, done) =>
            {
                if (index >= plan.Files.Count) { report(0, T("A criar as pastas…")); return; }
                var name = RemotePath.Name(plan.Files[index].Remote);
                var text = plan.Files.Count == 1 ? one(name) : many(name, index + 1, plan.Files.Count);
                report(total == 0 ? 0 : (int)Math.Min(100, 100 * done / total), $"{text} {pace.Text(done, total)}");
            };
        }

        // ---- correr e instalar -----------------------------------------------------------------------

        /// <summary>false para continuar com o envio normal do ZIP, sem extrair.</summary>
        async Task<bool> OfferZip(string path, Row remote)
        {
            var name = remote?.Name ?? Path.GetFileName(path);
            var host = _host;
            InstallPlan plan = null;
            if (!await _shell.Run(T("A preparar {0}…", name), report =>
            {
                if (remote != null)
                {
                    using (var ftp = Connect(host))
                        ftp.Download(remote.Path, path, done => report(remote.Bytes > 0 ? (int)Math.Min(100, 100 * done / remote.Bytes) : 0,
                            T("A descarregar {0}… {1}", name, Ui.Size(done))));
                }
                plan = Installer.PlanZip(_shell.Session, path, name);
                if (plan == null && remote != null) throw HomebrewZip.Invalid();
            })) return true;
            if (plan == null) return false;
            var answer = await _shell.Choose(T("Instalar {0}?", name), plan.Summary, T("Instalar"),
                remote == null ? T("Só enviar o ZIP") : null, plan.Details);
            if (answer == Choice.Other) return false;
            if (answer == Choice.Yes)
            {
                await Actions.RunPlan(_shell, plan);
                if (_shell.Current == Page.Files && Connected && _host == host && _folder != null) await Browse(_folder, true);
            }
            return true;
        }

        /// <summary>Corre um payload ou instala um pacote que já está na consola.</summary>
        async Task RunOnConsole(Row row)
        {
            var session = _shell.Session;
            if (row.IsZip)
            {
                using (var temp = new ZipWorkspace()) await OfferZip(Path.Combine(temp.Folder, "app.zip"), row);
                return;
            }
            if (row.IsPackage)
            {
                if (!await _shell.Confirm(T("Instalar {0}?", row.Name), T("O ShadowMount+ instala-o na PS5 em {0}, a partir de onde está.", _host), T("Instalar"), row.Path)) return;
                InstallResult result = null;
                var updated = true;
                if (await _shell.Run(T("A instalar {0}…", row.Name), report =>
                {
                    result = Installer.InstallOnConsole(session, row.Path, report);
                    updated = session.RescanAfterChange(report);
                })) await Actions.Tell(_shell, result, updated);
                return;
            }
            if (!await _shell.Confirm(T("Correr {0}?", row.Name), T("Corre na PS5 em {0}. Confirma que serve para o firmware da tua consola: um payload errado pode bloqueá-la.", _host), T("Correr"), row.Path)) return;
            await _shell.Run(T("A correr {0}…", row.Name), report => { Installer.RunOnConsole(session, row.Path, report); session.RescanAfterChange(report); }, T("Pedido enviado."));
        }
    }
}
