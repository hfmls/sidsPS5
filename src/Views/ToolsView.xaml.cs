using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using SidsPS5.Core;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Views
{
    /// <summary>O catálogo: lista com filtros à esquerda, a ferramenta escolhida à direita.</summary>
    partial class ToolsView : UserControl, IView
    {
        readonly Category _anyCategory = new Category { Name = T("Todas as categorias") };
        readonly Shell _shell;
        readonly List<ToolRow> _rows;
        readonly ListCollectionView _view;
        HashSet<ToolRow> _visible = new HashSet<ToolRow>();
        ToolRow _shown;
        Release _filesOf;
        /// <summary>A app está a mexer nos filtros ou na seleção: não é uma escolha do utilizador.</summary>
        bool _busy = true;

        public ToolsView(Shell shell)
        {
            _shell = shell;
            InitializeComponent();
            var categories = shell.Session.Catalog.Categories;
            CategoryBox.ItemsSource = new[] { _anyCategory }.Concat(categories).ToList();
            CategoryBox.SelectedIndex = 0;
            _rows = shell.Session.Overview.Tools.OrderByDescending(t => t.Tool.IsCore).ThenBy(t => categories.FindIndex(c => c.Id == t.Tool.Category)).Select((t, i) => new ToolRow(t, i)).ToList();
            _view = new ListCollectionView(_rows) { Filter = row => _visible.Contains((ToolRow)row) };
            _view.SortDescriptions.Add(new SortDescription(nameof(ToolRow.Favorite), ListSortDirection.Descending));
            _view.SortDescriptions.Add(new SortDescription(nameof(ToolRow.Position), ListSortDirection.Ascending));
            _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ToolRow.Group)));
            List.ItemsSource = _view;
            _busy = false;
        }

        public void Refresh()
        {
            var overview = _shell.Session.Overview;
            foreach (var row in _rows)
            {
                row.Favorite = _shell.Session.IsFavorite(row.State.Tool.Id);
                row.Update(overview.Find(row.State.Tool.Id), overview.Firmware);
            }
            // A ferramenta aberta fica à vista mesmo que já não cumpra o filtro (por exemplo, acabou de ser atualizada).
            ApplyFilter(_shown);
        }

        public void Open(string argument)
        {
            if (string.IsNullOrEmpty(argument)) return;
            var row = _rows.FirstOrDefault(r => r.State.Tool.Id == argument);
            if (row == null) return;
            if (!_visible.Contains(row)) ClearFilters();
            Select(row);
            List.ScrollIntoView(row);
            _ = MarkSeen(row);
        }

        // ---- filtros ----------------------------------------------------------------

        void ClearFilters()
        {
            _busy = true;
            Search.Text = "";
            ShowAll.IsChecked = true;
            CategoryBox.SelectedItem = _anyCategory;
            _busy = false;
            ApplyFilter();
        }

        void ApplyFilter(ToolRow keep = null)
        {
            var words = Search.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var visible = new HashSet<ToolRow>(_rows.Where(r => r == keep || Matches(r, words)));
            if (!visible.SetEquals(_visible))
            {
                _visible = visible;
                _busy = true;
                _view.Refresh();
                _busy = false;
            }
            NoResults.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            NoResultsText.Text = words.Length > 0 || CategoryBox.SelectedItem != _anyCategory ? T("Não há ferramentas com estes filtros.")
                : _shell.Session.Overview.Scan == null ? T("Liga a tua PS5 para veres o que tens instalado.") : T("Não há nada desatualizado.");
            Detail.Visibility = visible.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (visible.Count == 0) return;
            Select(visible.Contains(_shown) ? _shown : (ToolRow)_view.GetItemAt(0));
            if (keep == null) List.ScrollIntoView(_shown);
        }

        bool Matches(ToolRow row, string[] words) =>
            (ShowOutdated.IsChecked != true || row.State.Status == ToolStatus.Outdated && !row.State.Sent && !row.State.Ignored)
            && (ShowInstalled.IsChecked != true || row.State.Installed)
            && (CategoryBox.SelectedItem == _anyCategory || ((Category)CategoryBox.SelectedItem).Id == row.State.Tool.Category)
            && words.All(row.Contains);

        void OnFilter(object sender, RoutedEventArgs e) { if (!_busy) ApplyFilter(); }

        void OnClearFilters(object sender, RoutedEventArgs e) { ClearFilters(); Search.Focus(); }

        void OnSearchKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || Search.Text == "") return;
            Search.Text = "";
            e.Handled = true;
        }

        // ---- ferramenta escolhida -----------------------------------------------------

        void OnFavorite(object sender, RoutedEventArgs e)
        {
            try { _shell.Session.ToggleTool(_shown.State.Tool.Id); }
            catch (Ps5Exception error) { _shell.Toast(error.Message, Tone.Bad); return; }
            _shown.Favorite = !_shown.Favorite;
            _busy = true;
            _view.Refresh();
            _busy = false;
            Select(_shown);
            List.ScrollIntoView(_shown);
        }

        void Select(ToolRow row)
        {
            _busy = true;
            List.SelectedItem = row;
            _busy = false;
            ShowDetail(row);
        }

        async void OnSelect(object sender, SelectionChangedEventArgs e)
        {
            if (_busy) return;
            // Ctrl+clique tira a seleção; o painel tem sempre uma ferramenta.
            if (List.SelectedItem == null) { Select(_shown); return; }
            ShowDetail((ToolRow)List.SelectedItem);
            await MarkSeen(_shown);
        }

        void ShowDetail(ToolRow row)
        {
            IgnoreVersion.Visibility = row.State.Status == ToolStatus.Outdated && row.State.Latest?.Available == true ? Visibility.Visible : Visibility.Collapsed;
            IgnoreVersion.Content = row.State.Ignored ? T("Voltar a avisar") : T("Ignorar esta versão");
            RestoreZip.Visibility = Downloads.PreviousZip(_shell.Session.Store, row.State.Tool) == null ? Visibility.Collapsed : Visibility.Visible;
            Detail.DataContext = new ToolDetail(row, _shell.Session.Host);
            if (row == _shown && row.State.Latest == _filesOf) return;
            // Só muda com a ferramenta ou com a release: assim o foco e a posição não se perdem ao atualizar.
            var files = ToolFile.List(row.State);
            FileList.ItemsSource = files;
            FilesBox.Visibility = files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _filesOf = row.State.Latest;
            if (row == _shown) return;
            _shown = row;
            // Com botão de instalar, as instruções são só para quem quiser fazê-lo à mão.
            HowTo.IsExpanded = !row.State.CanInstall;
            News.IsExpanded = Technical.IsExpanded = false;
            // Sem um ficheiro principal, a escolha é do utilizador.
            FilesBox.IsExpanded = row.State.Asset == null;
            DetailScroll.ScrollToTop();
        }

        async Task MarkSeen(ToolRow row)
        {
            if (!row.State.IsNew) return;
            row.State.IsNew = false;
            row.Changed();
            if (!_shell.Session.Demo) await Task.Run(() => _shell.Session.MarkSeen(new[] { row.State }));
        }

        async void OnMainAction(object sender, RoutedEventArgs e) => await Actions.RunMain(_shell, _shown.State);

        async void OnInstallZip(object sender, RoutedEventArgs e)
        {
            if (!await _shell.RequirePs5()) return;
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = T("Instalar ZIP…"), Filter = "ZIP (*.zip)|*.zip" };
            if (dialog.ShowDialog(_shell) != true) return;
            await InstallZip(dialog.FileName);
        }

        async void OnRestoreZip(object sender, RoutedEventArgs e)
        {
            var tool = _shown.State.Tool;
            if (await _shell.RequirePs5() && Downloads.PreviousZip(_shell.Session.Store, tool) is string path) await InstallZip(path, tool.ZipTitleId);
        }

        async Task InstallZip(string path, string expected = null)
        {
            var name = System.IO.Path.GetFileName(path);
            InstallPlan plan = null;
            if (!await _shell.Run(T("A preparar {0}…", name), _ =>
                plan = Installer.PlanZip(_shell.Session, path, name, expected) ?? throw HomebrewZip.Invalid())) return;
            if (await _shell.Confirm(T("Instalar {0}?", name), plan.Summary, T("Instalar"), plan.Details))
                await Actions.RunPlan(_shell, plan);
        }

        async void OnDownloadFile(object sender, RoutedEventArgs e) => await Actions.Download(_shell, _shown.State, FileOf(sender));

        async void OnInstallFile(object sender, RoutedEventArgs e) => await Actions.Install(_shell, _shown.State, FileOf(sender));

        static Asset FileOf(object button) => ((ToolFile)((FrameworkElement)button).DataContext).Asset;

        void OnIgnoreVersion(object sender, RoutedEventArgs e)
        {
            try { _shell.Session.ToggleIgnored(_shown.State); Refresh(); ApplyFilter(); }
            catch (Ps5Exception error) { _shell.Toast(error.Message, Tone.Bad); }
        }

        void OpenLink(string url)
        {
            if (_shell.Session.Store.Config.OfflineMode) _shell.Toast(T("Desliga o modo offline nas Definições para usar a rede."), Tone.Warn);
            else Ui.OpenExternal(url);
        }

        void OnOpenSite(object sender, RoutedEventArgs e) => OpenLink(((ToolDetail)Detail.DataContext).Site);

        void OnOpenRelease(object sender, RoutedEventArgs e) => OpenLink(((ToolDetail)Detail.DataContext).ReleaseUrl);
    }

    /// <summary>Uma linha da lista. O objeto mantém-se entre atualizações para a seleção não se perder.</summary>
    class ToolRow : INotifyPropertyChanged
    {
        readonly string _searchText;

        public ToolRow(ToolState state, int position)
        {
            Position = position;
            State = state;
            var t = state.Tool;
            _group = t.IsCore ? T("Essenciais") : state.CategoryName;
            _searchText = string.Join(" ", new[] { t.Name, t.Desc, t.Repo, t.Id, state.CategoryName }.Concat(t.Aliases));
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public ToolState State { get; private set; }
        public string Firmware { get; private set; }
        /// <summary>null quando não se sabe o firmware da consola ou o que a ferramenta suporta.</summary>
        public bool? Compatible => Versions.SupportsFirmware(State.Tool, Firmware);

        readonly string _group;
        public int Position { get; }
        public bool Favorite { get; set; }
        public string Group => Favorite ? T("Favoritos") : _group;
        public string Name => State.Tool.Name;
        // Sem releases só há commits: a data diz mais do que o código do commit.
        public string Version => State.Version == null && State.Latest?.IsCommit == true ? T("última: {0}", Ui.Day(State.Latest.Date)) : Ui.VersionText(State);
        public string LatestText => State.Latest.IsCommit ? T("atualizado a {0}", Ui.Day(State.Latest.Date)) : $"{Ui.ShortTag(State.Latest.Tag)} · {Ui.Day(State.Latest.Date)}";
        public bool IsNew => State.IsNew;
        public string SpokenName => IsNew ? $"{Name}, {Status}, {T("Saiu uma versão nova")}" : $"{Name}, {Status}";

        // Um exploit corre-se, não se instala: o que interessa é se serve para esta consola ou, sem saber o firmware dela, para quais serve.
        bool IsExploit => State.Tool.Category == "jailbreak" && !State.Installed && !string.IsNullOrEmpty(State.Tool.Fw);
        public string Status => !IsExploit ? Ui.StatusText(State) : Compatible == true ? T("Compatível") : Compatible == false ? T("Não compatível") : T("Firmware {0}", State.Tool.Fw);
        public Tone Tone => !IsExploit ? Ui.StatusTone(State) : Compatible == true ? Tone.Ok : Tone.Neutral;

        public void Update(ToolState state, string firmware) { State = state; Firmware = firmware; Changed(); }

        public void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));

        public bool Contains(string word) => Ui.Culture.CompareInfo.IndexOf(_searchText, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
    }

    /// <summary>Um dado com rótulo e, se fizer falta, uma observação por baixo.</summary>
    class Fact
    {
        public Fact(string label, string value, string remark = null, Tone tone = Tone.Neutral) { Label = label; Value = value; Remark = remark; Tone = tone; }
        public string Label { get; }
        public string Value { get; }
        public string Remark { get; }
        public Tone Tone { get; }
    }

    /// <summary>Os textos do painel da ferramenta escolhida.</summary>
    class ToolDetail
    {
        readonly ToolRow _row;
        readonly ToolState _state;
        readonly Tool _tool;
        readonly string _host;

        public ToolDetail(ToolRow row, string host)
        {
            _host = host;
            _row = row;
            _state = row.State;
            _tool = _state.Tool;
        }

        public string Name => _tool.Name;
        public string Star => _row.Favorite ? "\uE735" : "\uE734";
        public string FavoriteLabel => _row.Favorite ? T("Remover dos favoritos") : T("Adicionar aos favoritos");
        public string Status => _state.Running ? T("{0}, a correr agora", _row.Status) : _row.Status;
        public Tone Tone => _row.Tone;
        public string Kind => $" · {_state.CategoryName}" + (_tool.Category == "pc" ? "" : $" · {_tool.Platform}");
        public string Description => _tool.Desc;
        public string Action => Actions.Label(_state);
        public string ActionName => $"{Action}: {Name}";
        /// <summary>Um exploit que corre no browser da PS5: o endereço escreve-se lá à mão, por isso tem de estar à vista.</summary>
        bool IsWebPage => _tool.Category == "jailbreak" && _state.Asset == null && !string.IsNullOrEmpty(_tool.Home);
        public string Site => string.IsNullOrEmpty(_tool.Home) || IsWebPage ? "https://github.com/" + _tool.Repo : _tool.Home;
        public string Note => _state.Note;
        /// <summary>{0} é o lugar do IP da consola.</summary>
        public string HowTo => _tool.Install?.Replace("{0}", string.IsNullOrWhiteSpace(_host) ? T("IP_DA_PS5") : _host);
        public string Remarks => _tool.Notes;
        public string News => _state.Latest?.Notes;
        public string ReleaseUrl => _state.Latest?.Url;

        public List<Fact> Facts
        {
            get
            {
                var facts = new List<Fact>();
                if (_state.Installed) facts.Add(new Fact(T("Instalada"), _state.Version ?? T("versão desconhecida")));
                facts.Add(LatestFact());
                if (!string.IsNullOrEmpty(_tool.Fw)) facts.Add(FirmwareFact());
                if (IsWebPage) facts.Add(new Fact(T("Endereço"), _tool.Home));
                return facts;
            }
        }

        Fact LatestFact()
        {
            var latest = _state.Latest;
            return new Fact(T("Última"), latest?.Available == true ? _row.LatestText : latest?.Error == null ? T("por verificar") : T("não foi possível verificar"));
        }

        Fact FirmwareFact() => _row.Compatible == null ? new Fact(T("Firmware"), _tool.Fw, _row.Firmware == null && _tool.FwMin != null ? T("Indica o da tua PS5 em «A minha PS5» para saberes se serve.") : null)
            : _row.Compatible == true ? new Fact(T("Firmware"), _tool.Fw, T("Compatível com a tua PS5 ({0})", _row.Firmware), Tone.Ok)
            : new Fact(T("Firmware"), _tool.Fw, T("Não é compatível com a tua PS5 ({0})", _row.Firmware), Tone.Warn);

        public List<Fact> Technical => new[]
        {
            new Fact(T("Local"), _state.Source),
            new Fact(T("Por instalar"), _state.PendingPackage),
            new Fact(T("Commit"), _state.Latest?.IsCommit == true ? _state.Latest.Tag : null),
            new Fact(T("Ficheiro"), _state.Asset?.Name),
            new Fact(T("No PC"), _state.ReadyFile),
            new Fact(T("Repositório"), _tool.Repo),
            new Fact(T("Origem"), _tool.Official ? T("projeto oficial") : T("projeto da comunidade")),
            new Fact(T("Verificação"), _state.Latest?.Error),
        }.Where(f => !string.IsNullOrEmpty(f.Value)).ToList();
    }

    /// <summary>Um ficheiro da release.</summary>
    class ToolFile
    {
        public Asset Asset { get; private set; }
        public bool CanInstall { get; private set; }
        public string Name => Asset.Name;
        public string Size => Asset.Size > 0 ? Ui.Size(Asset.Size.Value) : "";
        public string DownloadName => T("Descarregar {0}", Name);
        public string InstallName => T("Instalar {0}", Name);

        /// <summary>O ficheiro principal só entra quando o botão principal instala em vez de descarregar.</summary>
        public static List<ToolFile> List(ToolState t) =>
            (t.Latest?.Assets ?? new List<Asset>()).Where(a => t.CanInstall || a.Name != t.Asset?.Name)
                .Select(a => new ToolFile { Asset = a, CanInstall = a.Name != t.Asset?.Name && IsPayload(t.Tool, a.Name) }).ToList();

        // Há releases com os dois ficheiros (nexHEN-PS4.elf e nexHEN-PS5.elf): o da PS4 nunca vai para a PS5.
        static bool IsPayload(Tool tool, string name) =>
            tool.InstallKind == InstallKind.Payload && Regex.IsMatch(name, @"\.(elf|bin)$", RegexOptions.IgnoreCase) && name.IndexOf("PS4", StringComparison.OrdinalIgnoreCase) < 0;
    }
}
