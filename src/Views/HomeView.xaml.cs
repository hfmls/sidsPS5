using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SidsPS5.Core;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Views
{
    /// <summary>Responde a uma pergunta: há alguma coisa a fazer?</summary>
    partial class HomeView : UserControl, IView
    {
        const int MaxNews = 5, MaxHistory = 5;
        readonly Shell _shell;
        bool _allNews;

        public HomeView(Shell shell)
        {
            _shell = shell;
            InitializeComponent();
        }

        public void Open(string argument) { }

        public void Refresh()
        {
            var o = _shell.Session.Overview;
            var missing = o.MissingEssentials.ToList();
            var outdated = o.Outdated.OrderByDescending(t => t.Tool.IsCore).ToList();
            // Um pacote já copiado para a consola não está em falta: só falta instalá-lo lá.
            var attention = missing.Select(t => t.PendingPackage != null ? new Row(t, Ui.StatusText(t), Tone.Warn) : new Row(t, T("Essencial em falta"), Tone.Bad))
                .Concat(outdated.Select(t => new Row(t, Ui.VersionText(t), Tone.Warn))).ToList();
            // As desatualizadas já estão em cima; nas atualizadas, a versão nova já lá está.
            var news = o.New.Where(t => t.Status != ToolStatus.Outdated && t.Status != ToolStatus.Current)
                .Select(t => new Row(t, $"{Ui.ShortTag(t.Latest.Tag)} · {Ui.Day(t.Latest.Date)}", Tone.Neutral)).ToList();

            var essentials = o.Scan == null ? new List<Essential>() : o.Essentials.Where(t => t.Sent || t.Installed && t.Status != ToolStatus.Outdated).Select(t => new Essential(t)).ToList();

            // Há ferramentas que não dizem a versão instalada: sem ela, a app não pode garantir que está tudo em dia.
            Headline.Text = o.Scan == null ? T("Liga a tua PS5")
                : attention.Count == 1 ? T("1 coisa a tratar") : attention.Count > 1 ? T("{0} coisas a tratar", attention.Count)
                : o.CheckedAt == null ? T("Falta verificar as versões")
                : essentials.All(e => e.Tone == Tone.Ok) ? T("Está tudo em dia") : T("Nada a tratar");
            ShowTimes();
            MainAction.Content = o.Scan == null ? T("Ligar à PS5") : T("Verificar agora");
            if (_shell.Session.Store.Config.OfflineMode) MainAction.Content = T("Modo offline");
            TryDemo.Visibility = o.Scan == null ? Visibility.Visible : Visibility.Collapsed;
            Changes.Visibility = o.Scan?.Changes == null ? Visibility.Collapsed : Visibility.Visible;
            Changes.Content = T("O que mudou ({0})", o.Scan?.Changes?.Count ?? 0);

            Fill(AttentionBox, Attention, o.Scan == null ? new List<Row>() : attention);
            var count = UpdateQueue.Candidates(_shell.Session).Count();
            UpdateAll.Content = T("Atualizar em conjunto ({0})", count);
            UpdateAll.Visibility = count > 1 && !_shell.Session.Demo ? Visibility.Visible : Visibility.Collapsed;
            Fill(EssentialsBox, Essentials, essentials);
            Fill(NewBox, News, _allNews ? news : news.Take(MaxNews).ToList());
            MoreNews.Content = T("Ver todas ({0})", news.Count);
            MoreNews.Visibility = !_allNews && news.Count > MaxNews ? Visibility.Visible : Visibility.Collapsed;
            Fill(HistoryBox, History, o.History.Take(MaxHistory).Select(HistoryRow.From).ToList());
        }

        /// <summary>À parte: ao voltar à janela horas depois, «agora mesmo» já não é verdade, e refazer as listas tirava o foco a quem usa o teclado.</summary>
        public void ShowTimes()
        {
            var o = _shell.Session.Overview;
            Subline.Text = o.Scan == null
                ? T("A app lê o que tens instalado e diz-te o que falta ou está desatualizado. Só lê: não altera nada na consola.")
                : _shell.Checking ? T("PS5 vista {0} · a verificar versões…", Ui.Ago(o.Scan.ScannedAt))
                : o.CheckedAt == null ? T("PS5 vista {0} · versões por verificar", Ui.Ago(o.Scan.ScannedAt))
                : T("PS5 vista {0} · versões verificadas {1}", Ui.Ago(o.Scan.ScannedAt), Ui.Ago(o.CheckedAt));
        }

        static void Fill<T>(UIElement session, ItemsControl list, List<T> items)
        {
            list.ItemsSource = items;
            session.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        async void OnMainAction(object sender, RoutedEventArgs e)
        {
            if (_shell.Session.Store.Config.OfflineMode) _shell.Go(Page.Settings);
            else if (_shell.Session.Overview.Scan == null) _shell.Go(Page.Ps5);
            else await Actions.UpdateEverything(_shell);
        }

        async void OnToolAction(object sender, RoutedEventArgs e) => await Actions.RunMain(_shell, ((Row)((FrameworkElement)sender).DataContext).Tool);

        async void OnUpdateAll(object sender, RoutedEventArgs e)
        {
            UpdateQueue queue = null;
            string result = null;
            if (!await _shell.Run(T("A verificar…"), report => queue = UpdateQueue.Prepare(_shell.Session, report))) return;
            if (!await _shell.Confirm(queue.Title, queue.Summary, T("Atualizar"))) return;
            if (await _shell.Run(T("Atualizar"), report => result = queue.Run(_shell.Session, report), transfer: true))
                await _shell.Show(T("Atualizações"), result, T("Fechar"));
        }

        async void OnChanges(object sender, RoutedEventArgs e)
        {
            var changes = _shell.Session.Overview.Scan?.Changes;
            if (changes != null) await _shell.Show(T("O que mudou"), changes.Summary(), T("Fechar"));
        }

        void OnOpenTool(object sender, RoutedEventArgs e) => _shell.Go(Page.Tools, ((Row)((FrameworkElement)sender).DataContext).Tool.Tool.Id);

        void OnMoreNews(object sender, RoutedEventArgs e) { _allNews = true; Refresh(); }

        void OnTryDemo(object sender, RoutedEventArgs e) { _shell.Session.StartDemo(); _shell.RefreshView(); }

        void OnMarkSeen(object sender, RoutedEventArgs e)
        {
            _shell.Session.MarkSeen(_shell.Session.Overview.New);
            _shell.Session.Refresh();
            _shell.RefreshView();
        }

        /// <summary>Um essencial que está instalado e não precisa de nada.</summary>
        class Essential : Row
        {
            public Essential(ToolState state) : base(state, null, Ui.StatusTone(state)) { }
            public string Version => Tool.Version ?? (Tool.Status == ToolStatus.Installed && !Tool.Covered ? T("versão desconhecida") : "");
            public string Status => Ui.StatusText(Tool);
            public string SpokenName => string.Join(", ", new[] { Name, Status, Version }.Where(p => p != ""));
        }

        class Row
        {
            public Row(ToolState tool, string reason, Tone tone) { Tool = tool; Reason = reason; Tone = tone; }
            public ToolState Tool { get; }
            public string Name => Tool.Tool.Name;
            public string Reason { get; }
            public Tone Tone { get; }
            public string Action => Actions.Label(Tool);
            public string ActionName => $"{Action}: {Name}";
        }
    }

    /// <summary>Uma linha do histórico de envios.</summary>
    class HistoryRow
    {
        public string Text { get; private set; }
        public string When { get; private set; }
        public string Detail { get; private set; }
        /// <summary>O motivo de um envio que falhou ou ficou por confirmar; null se correu bem.</summary>
        public string Problem => Tone == Tone.Ok ? null : Detail;
        public string Icon { get; private set; }
        public Tone Tone { get; private set; }

        public static HistoryRow From(HistoryEntry e) => new HistoryRow
        {
            Text = !e.Ok ? T("{0} — falhou", e.Label) : e.Pending ? T("{0} — por confirmar", e.Label) : e.Label,
            When = Ui.Ago(e.At),
            Detail = e.Detail,
            Icon = e.Ok && !e.Pending ? "\uE73E" : "\uE7BA",
            Tone = !e.Ok ? Tone.Bad : e.Pending ? Tone.Warn : Tone.Ok,
        };
    }
}
