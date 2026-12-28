using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SidsPS5.Core;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Views
{
    /// <summary>Uma lista onde se escolhem muitas linhas de uma vez: uma a uma, mil ficheiros paravam a app 5 segundos.</summary>
    class FileList : ListBox
    {
        public void Choose(IEnumerable<object> rows) => SetSelectedItems(rows);
    }

    /// <summary>Navega nas pastas da consola por FTP. O que cria, muda, envia e apaga está em FilesView.Actions.cs.</summary>
    partial class FilesView : UserControl, IView
    {
        const string StartFolder = "/data";
        readonly Shell _shell;
        string _host;    // consola a que pertence a listagem
        string _folder;  // pasta à vista; null enquanto nenhuma abriu
        string _wanted;  // última pasta pedida, que «Tentar de novo» repete
        int _request;
        bool _loading;
        Button _sort;
        bool _descending;
        List<Row> _all;

        public FilesView(Shell shell)
        {
            _shell = shell;
            InitializeComponent();
            // Na janela e não aqui: ao entrar no ecrã e no fim de uma tarefa o foco pode estar fora dele.
            shell.KeyDown += OnKeyDown;
            _sort = ByName;
            ShowSort();
        }

        bool Connected => !_shell.Session.Store.Config.OfflineMode && !_shell.Session.Demo && !string.IsNullOrWhiteSpace(_shell.Session.Host);
        bool CanSend => Connected && _folder != null && _folder != "/";
        List<Row> Rows => (List<Row>)Files.ItemsSource;
        /// <summary>As linhas escolhidas, pela ordem em que estão no ecrã.</summary>
        List<Row> Selected => Rows?.Where(new HashSet<object>(Files.SelectedItems.Cast<object>()).Contains).ToList() ?? new List<Row>();

        public void Refresh()
        {
            var demo = _shell.Session.Demo;
            Browser.Visibility = Connected ? Visibility.Visible : Visibility.Collapsed;
            Offer.Visibility = Connected ? Visibility.Collapsed : Visibility.Visible;
            OfferText.Text = demo ? T("Na demonstração não há ficheiros para ver.") : T("Liga a tua PS5 para veres o que lá está, descarregares e enviares ficheiros.");
            OfferButton.Content = demo ? T("Sair da demonstração") : T("Ligar à PS5");
            if (_shell.Session.Store.Config.OfflineMode)
            {
                OfferText.Text = T("Desliga o modo offline nas Definições para usar a rede.");
                OfferButton.Content = T("Definições");
            }
            // A listagem de uma consola nunca pode servir para enviar ficheiros para outra.
            if (_host != null && (!Connected || _host != _shell.Session.Host)) Forget();
            if (Connected && _host == null && !_shell.Offline) _ = Browse(StartFolder);
        }

        public void Open(string argument)
        {
            if (Connected && !_shell.Offline && !_loading) _ = Browse(_folder ?? StartFolder);
        }

        void Forget()
        {
            _request++;
            _loading = false;
            _host = _folder = null;
            _moving = null;
            _all = null;
            Space.Text = FileSearch.Text = "";
            Files.ItemsSource = null;
            ErrorBar.Visibility = Visibility.Collapsed;
            ShowFolderState();
        }

        // ---- navegar --------------------------------------------------------------

        /// <summary>Abre uma pasta. select: o nome a escolher depois de abrir; sem ele, mantém-se o que estava escolhido.</summary>
        async Task Browse(string path, bool moveFocus = false, string select = null)
        {
            var request = ++_request;
            _loading = true;
            _wanted = path;
            var host = _host = _shell.Session.Host;
            ErrorBar.Visibility = Visibility.Collapsed;
            ShowFolderState();
            List<RemoteItem> items = null;
            Exception error = null;
            string free = "";
            try
            {
                items = await Task.Run(() =>
                {
                    using (var ftp = Connect(host))
                    {
                        var result = ftp.List(path);
                        free = Session.FreeSpace(ftp, path);
                        return result;
                    }
                });
            }
            catch (Exception e) { error = e; }
            if (request != _request) return;

            _loading = false;
            if (error == null)
            {
                Space.Text = free;
                _shell.Session.RememberFolder(path);
                ShowItems(path, items, moveFocus, select);
            }
            else ShowError(error);
            ShowFolderState();
        }

        FtpClient Connect(string host)
        {
            if (host != _shell.Session.Host) throw new Ps5Exception(T("Entretanto mudaste de PS5. Abre a pasta outra vez."));
            return _shell.Session.OpenFtp();
        }

        void ShowError(Exception error)
        {
            if (!(error is Ps5Exception)) Store.Log(_shell.Session.Store.Folder, error);
            ErrorText.Text = Ui.Explain(error);
            ErrorBar.Visibility = Visibility.Visible;
            Ui.Announce(ErrorText);
        }

        void ShowItems(string path, List<RemoteItem> items, bool moveFocus, string select)
        {
            var reloaded = path == _folder;
            var hadFocus = Files.IsKeyboardFocusWithin;
            var index = reloaded ? Files.SelectedIndex : -1;
            var scroller = (ScrollViewer)(VisualTreeHelper.GetChildrenCount(Files) > 0 ? VisualTreeHelper.GetChild(Files, 0) : null);
            var offset = reloaded ? scroller?.VerticalOffset ?? 0 : 0;
            // Ao atualizar mantém o que estava escolhido; ao subir escolhe a pasta de onde se veio.
            var selected = select != null ? new[] { select } : reloaded ? Selected.Select(r => r.Name).ToArray() : new[] { ChildTowards(path, _folder) };

            _folder = path;
            _all = null;
            if (!reloaded) FileSearch.Text = "";
            _all = items.Select(i => new Row(i, path)).ToList();
            ShowRows(_all, selected);
            scroller?.ScrollToVerticalOffset(offset);
            Files.UpdateLayout();
            if ((!reloaded || select != null) && Files.SelectedItem != null) Files.ScrollIntoView(Files.SelectedItem);
            if (hadFocus || moveFocus) FocusList(index);
        }

        void ShowRows(IEnumerable<Row> rows, IEnumerable<string> selected)
        {
            var filter = FileSearch.Text.Trim();
            var list = rows.Where(r => r.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            list.Sort(Compare);
            var names = new HashSet<string>(selected);
            Files.ItemsSource = list;
            Files.Choose(list.Where(r => names.Contains(r.Name)));
        }

        void OnSearch(object sender, TextChangedEventArgs e)
        {
            if (_all == null) return;
            ShowRows(_all, Selected.Select(r => r.Name).ToList());
            ShowFolderState();
        }

        /// <summary>index: a linha onde ficar se não houver nada escolhido, como depois de apagar; -1 deixa a seta escolher a primeira.</summary>
        void FocusList(int index)
        {
            if (Files.SelectedItem != null) index = Files.SelectedIndex;
            index = Math.Min(index, Files.Items.Count - 1);
            var row = index < 0 ? null : (UIElement)Files.ItemContainerGenerator.ContainerFromIndex(index);
            (row ?? Files).Focus();
        }

        /// <summary>Nome da pasta dentro de folder por onde se passa para chegar a inside; null se inside estiver noutro lado.</summary>
        static string ChildTowards(string folder, string inside) =>
            inside != null && RemotePath.IsInside(inside, folder) ? inside.Substring(RemotePath.Join(folder, "").Length).Split('/')[0] : null;

        void ShowFolderState()
        {
            Crumbs.ItemsSource = Crumb.For(_folder);
            FolderStar.Content = _shell.Session.FolderFavorites.Contains(_folder) ? "\uE735" : "\uE734";
            SendBox.IsEnabled = CanSend;
            BackupMenu.IsEnabled = CanSend && _shell.Idle && !_loading;
            SendBox.ToolTip = CanSend ? null : T("Abre primeiro uma pasta");
            var rows = Rows;
            Files.Opacity = _loading ? 0.5 : 1;
            Summary.Text = _loading ? T("A abrir a pasta…") : rows == null ? T("Sem acesso à pasta") : rows.Count == 0 ? T("Pasta vazia") : Count(rows.Count(r => r.IsFolder), rows.Count(r => !r.IsFolder));
            Card.Visibility = rows == null ? Visibility.Collapsed : Visibility.Visible;
            Columns.Visibility = rows?.Count > 0 ? Visibility.Visible : Visibility.Hidden;
            Empty.Visibility = rows?.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Empty.Text = T("Esta pasta está vazia.") + (CanSend ? "\n" + T("Podes arrastar ficheiros e pastas para aqui.") : "");
            if (_all?.Count > 0 && rows?.Count == 0) Empty.Text = Summary.Text = T("Sem resultados.");
            ShowSelection();
        }

        /// <summary>«2 pastas, 1 ficheiro».</summary>
        static string Count(int folders, int files)
        {
            var counts = new[]
            {
                folders == 0 ? null : folders == 1 ? T("1 pasta") : T("{0} pastas", folders),
                files == 0 ? null : files == 1 ? T("1 ficheiro") : T("{0} ficheiros", files),
            };
            return string.Join(", ", counts.Where(c => c != null));
        }

        void OnFavorites(object sender, RoutedEventArgs e)
        {
            var session = _shell.Session;
            var host = session.Host;
            var current = _folder;
            var menu = new ContextMenu { PlacementTarget = (Button)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            var favorites = session.FolderFavorites;
            var toggle = new MenuItem { Header = favorites.Contains(current) ? T("Remover dos favoritos") : T("Adicionar aos favoritos"),
                IsEnabled = current != null && !_loading };
            void Toggle(string path)
            {
                if (host != session.Host) return;
                try { session.ToggleFolder(path); ShowFolderState(); }
                catch (Ps5Exception error) { _shell.Toast(error.Message, Tone.Bad); }
            }
            toggle.Click += (_, __) => Toggle(current);
            menu.Items.Add(toggle);
            if (favorites.Count != 0) menu.Items.Add(new Separator());
            var remove = new MenuItem { Header = T("Remover dos favoritos") };
            foreach (var path in favorites)
            {
                var open = new MenuItem { Header = new TextBlock { Text = path }, IsChecked = path == current };
                open.Click += async (_, __) => { if (host == session.Host) await Browse(path, true); };
                menu.Items.Add(open);
                if (path == current) continue;
                var forget = new MenuItem { Header = new TextBlock { Text = path } };
                forget.Click += (_, __) => Toggle(path);
                remove.Items.Add(forget);
            }
            if (remove.HasItems) { menu.Items.Add(new Separator()); menu.Items.Add(remove); }
            var recent = new MenuItem { Header = T("Pastas recentes") };
            foreach (var path in session.RecentFolders)
            {
                var open = new MenuItem { Header = new TextBlock { Text = path }, IsChecked = path == current };
                open.Click += async (_, __) => { if (host == session.Host) await Browse(path, true); };
                recent.Items.Add(open);
            }
            if (recent.HasItems) menu.Items.Add(recent);
            menu.IsOpen = true;
        }

        async void OnCrumb(object sender, RoutedEventArgs e) => await Browse(((Crumb)((FrameworkElement)sender).DataContext).Path, true);
        async void OnShortcut(object sender, RoutedEventArgs e) => await Browse((string)((FrameworkElement)sender).Tag, true);
        async void OnReload(object sender, RoutedEventArgs e) => await Browse(_folder ?? StartFolder);
        async void OnRetry(object sender, RoutedEventArgs e) => await Browse(_wanted, true);
        async void OnRowDoubleClick(object sender, MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Left) await Activate((Row)((FrameworkElement)sender).DataContext); }

        Task Activate(Row row) => row.IsFolder ? Browse(row.Path, true) : Download(new List<Row> { row });

        void OnConnect(object sender, RoutedEventArgs e)
        {
            if (_shell.Session.Store.Config.OfflineMode) { _shell.Go(Page.Settings); return; }
            if (!_shell.Session.Demo) { _shell.Go(Page.Ps5); return; }
            _shell.Session.StopDemo();
            _shell.RefreshView();
        }

        // ---- ordenar ------------------------------------------------------------------

        void OnSort(object sender, RoutedEventArgs e)
        {
            // À primeira, o que mais interessa: os nomes de A a Z, o mais recente e o maior em cima.
            _descending = sender == _sort ? !_descending : sender != ByName;
            _sort = (Button)sender;
            ShowSort();
            if (Rows != null) ShowRows(Rows, Selected.Select(r => r.Name).ToList());
        }

        void ShowSort()
        {
            string Title(Button column, string name) => column == _sort ? $"{name} {(_descending ? "↓" : "↑")}" : name;
            ByName.Content = Title(ByName, T("Nome"));
            ByDate.Content = Title(ByDate, T("Alterado"));
            BySize.Content = Title(BySize, T("Tamanho"));
        }

        /// <summary>As pastas ficam sempre primeiro.</summary>
        int Compare(Row a, Row b)
        {
            if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
            var names = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            var order = _sort == ByName ? names : _sort == ByDate ? Nullable.Compare(a.Modified, b.Modified) : a.IsFolder ? 0 : a.Bytes.CompareTo(b.Bytes);
            return order == 0 ? names : _descending ? -order : order;
        }

        // ---- escolher ---------------------------------------------------------------------

        void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => ShowSelection();
        /// <summary>Com Ctrl ou Shift, um clique ao lado de uma linha não deita fora o que já estava escolhido.</summary>
        void OnEmptySpace(object sender, MouseButtonEventArgs e) { if (Keyboard.Modifiers == ModifierKeys.None) Files.UnselectAll(); }

        /// <summary>A barra por baixo da lista: o que está escolhido e o que se pode fazer com isso.</summary>
        void ShowSelection()
        {
            var rows = Selected;
            var one = rows.Count == 1 ? rows[0] : null;
            var canChange = rows.Count > 0 && CanChange(rows);
            SelectionText.Text = _moving != null ? (_moving.Count == 1 ? T("Abre a pasta para onde vai «{0}».", RemotePath.Name(_moving[0])) : T("Abre a pasta para onde vão os {0} itens.", _moving.Count))
                : rows.Count == 0 ? T("Escolhe um ou mais itens para veres o que podes fazer.")
                : one != null ? one.Name : T("{0} itens escolhidos", rows.Count);
            void Show(Button button, bool visible) => button.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            RunButton.Content = one?.RunLabel;
            Show(RunButton, _moving == null && one?.RunLabel != null);
            Show(DownloadButton, _moving == null && rows.Count > 0);
            Show(RenameButton, _moving == null && one != null && canChange);
            Show(MoveButton, _moving == null && canChange);
            Show(DeleteButton, _moving == null && canChange);
            Show(MoveHereButton, _moving != null && CanSend && !_loading);
            Show(KeepButton, _moving != null);
        }

        static bool CanChange(List<Row> rows) => !rows.Any(r => RemotePath.IsFixed(r.Path));

        void OnContextMenu(object sender, ContextMenuEventArgs e)
        {
            var menu = Files.ContextMenu;
            menu.Items.Clear();
            void Add(string text, RoutedEventHandler action, string keys = "", bool enabled = true)
            {
                var item = new MenuItem { Header = text, InputGestureText = keys, IsEnabled = enabled && _shell.Idle };
                item.Click += action;
                menu.Items.Add(item);
            }
            var rows = Selected;
            var canChange = _moving == null && rows.Count > 0 && CanChange(rows);
            if (rows.Count == 1 && rows[0].IsFolder) Add(T("Abrir"), async (_, __) => await Activate(rows[0]), T("Enter"));
            if (rows.Count == 1 && rows[0].RunLabel != null) Add(rows[0].RunLabel, OnRun);
            if (rows.Count > 0)
            {
                Add(T("Descarregar…"), OnDownloadSelected);
                Add(T("Copiar o caminho"), (_, __) => Copy(string.Join("\r\n", rows.Select(r => r.Path))));
                menu.Items.Add(new Separator());
            }
            if (rows.Count == 1) Add(T("Mudar o nome…"), OnRename, "F2", canChange);
            if (rows.Count > 0) Add(T("Mover…"), OnMove, T("Ctrl+X"), canChange);
            if (_moving != null) Add(T("Mover para aqui"), OnMoveHere, T("Ctrl+V"), CanSend);
            if (rows.Count > 0)
            {
                Add(T("Apagar…"), OnDelete, T("Del"), canChange);
                ((MenuItem)menu.Items[menu.Items.Count - 1]).Foreground = Ui.Brush(Tone.Bad);
                return;
            }
            Add(T("Nova pasta"), OnNewFolder, T("Ctrl+N"), CanSend);
            Add(T("Enviar ficheiros…"), OnSendFiles, "", CanSend);
            Add(T("Enviar pasta…"), OnSendFolder, "", CanSend);
            Add(T("Atualizar"), OnReload, "F5");
        }

        /// <summary>A área de transferência pode estar presa por outro programa.</summary>
        void Copy(string text)
        {
            try { Clipboard.SetDataObject(text); _shell.Toast(T("Copiado."), Tone.Ok); }
            catch (System.Runtime.InteropServices.ExternalException) { _shell.Toast(T("Outra app está a usar a área de transferência. Tenta outra vez."), Tone.Warn); }
        }

        async void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (!Connected || !IsVisible || !IsEnabled) return;
            var inList = Files.IsKeyboardFocusWithin;
            var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
            if (ctrl && e.Key == Key.F) { FileSearch.Focus(); FileSearch.SelectAll(); e.Handled = true; return; }
            if (FileSearch.IsKeyboardFocusWithin && e.Key == Key.Escape) { FileSearch.Clear(); Files.Focus(); e.Handled = true; return; }
            if (FileSearch.IsKeyboardFocusWithin && e.Key != Key.F5) return;
            var free = _shell.Idle && _moving == null;
            var rows = Selected;
            Func<Task> action =
                e.Key == Key.F5 ? () => Browse(_folder ?? StartFolder)
                : e.Key == Key.Back && inList && _folder != "/" ? () => Browse(RemotePath.Parent(_folder), true)
                : e.Key == Key.Enter && inList && rows.Count == 1 ? () => Activate(rows[0])
                : e.Key == Key.Escape && _moving != null ? () => { OnKeep(null, null); return Task.CompletedTask; }
                : e.Key == Key.N && ctrl && CanSend && _shell.Idle ? () => CreateFolder()
                : e.Key == Key.V && ctrl && CanSend && _shell.Idle ? () => Paste()
                : e.Key == Key.Enter && inList && rows.Count > 1 && free ? () => Download(rows)
                : !inList || rows.Count == 0 || !free || !CanChange(rows) ? null
                : e.Key == Key.F2 && rows.Count == 1 ? () => Rename(rows[0])
                : e.Key == Key.Delete ? () => Delete(rows)
                : e.Key == Key.X && ctrl ? () => { StartMoving(rows); return Task.CompletedTask; }
                : (Func<Task>)null;
            if (action == null) return;
            e.Handled = true;
            await action();
        }

        // ---- dados --------------------------------------------------------------------

        class Row
        {
            public Row(RemoteItem item, string folder)
            {
                Item = item;
                Path = RemotePath.Join(folder, item.Name);
            }

            public RemoteItem Item { get; }
            public string Path { get; }
            public string Name => Item.Name;
            public bool IsFolder => Item.IsFolder;
            public long Bytes => Item.Size;
            public DateTime? Modified => Item.Modified;
            public string Size => IsFolder ? "" : Ui.Size(Bytes);
            public string Date => Modified == null ? "" : Ui.Day(Modified.Value);
            public string Icon => IsFolder ? "\uE8B7" : "\uE7C3";
            public string Label => IsFolder ? T("Pasta {0}", Name) : $"{Name}, {Size}";
            public string DownloadLabel => T("Descarregar {0}", Name);
            /// <summary>O que a consola sabe fazer com este ficheiro; null se nada.</summary>
            public string RunLabel => Is(".elf") ? T("Correr na PS5…") : IsPackage || IsZip ? T("Instalar na PS5…") : null;
            public bool IsPackage => Is(".pkg");
            public bool IsZip => Is(".zip");
            public override string ToString() => Name;

            bool Is(string extension) => !IsFolder && Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
        }

        class Crumb
        {
            public string Name { get; private set; }
            public string Path { get; private set; }
            public bool IsCurrent { get; private set; }
            public bool IsLink => !IsCurrent;
            public bool HasParent => Path != "/";

            /// <summary>As partes do caminho. Sem nenhuma pasta aberta fica só a raiz, para haver sempre por onde entrar.</summary>
            public static List<Crumb> For(string folder)
            {
                var crumbs = new List<Crumb> { new Crumb { Name = "PS5", Path = "/", IsCurrent = folder == "/" } };
                foreach (var name in (folder ?? "").Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var path = RemotePath.Join(crumbs.Last().Path, name);
                    crumbs.Add(new Crumb { Name = name, Path = path, IsCurrent = path == folder });
                }
                return crumbs;
            }
        }
    }
}
