using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using SidsPS5.Core;
using SidsPS5.Views;
using static SidsPS5.Core.Lang;

namespace SidsPS5
{
    /// <summary>Janela principal: navegação, uma tarefa de cada vez, avisos e confirmações.</summary>
    partial class Shell : Window
    {
        /// <summary>true quando não há nenhuma tarefa a correr. Os botões de ação ligam o IsEnabled aqui.</summary>
        public static readonly DependencyProperty IdleProperty = DependencyProperty.Register(nameof(Idle), typeof(bool), typeof(Shell), new PropertyMetadata(true));

        readonly Dictionary<Page, UserControl> _views = new Dictionary<Page, UserControl>();
        readonly DispatcherTimer _toastTimer = new DispatcherTimer();
        TaskCompletionSource<(Choice, string)> _dialog;
        Func<string, string> _problem; // só quando o diálogo pede um nome
        IInputElement _focusBeforeDialog;
        bool _askingToClose, _closeConfirmed;
        volatile bool _cancelled;

        public Shell(Session session)
        {
            Session = session;
            Language = XmlLanguage.GetLanguage(Lang.Current.Culture.Name);
            InitializeComponent();
            // Com a escala do Windows muito alta, a altura normal não cabe no ecrã e a barra de título ficava de fora.
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            _toastTimer.Tick += (_, __) => HideToast();
            StateChanged += (_, __) => { if (WindowState == WindowState.Minimized) TrimMemory(); };
            // Com a app aberta há horas, «agora mesmo» já não era verdade.
            Activated += (_, __) => { ShowConsole(); (Content1.Content as HomeView)?.ShowTimes(); };
            Go(Page.Home);
        }

        public Session Session { get; }
        public bool Idle { get => (bool)GetValue(IdleProperty); private set => SetValue(IdleProperty, value); }
        public Page Current { get; private set; }
        /// <summary>A verificação automática de versões está a decorrer.</summary>
        public bool Checking { get; private set; }
        /// <summary>Sem pedidos automáticos ao abrir ecrãs (usado ao gravar imagens dos ecrãs).</summary>
        public bool Offline { get; set; }

        // ---- navegação ------------------------------------------------------------

        public void Go(Page page, string argument = null)
        {
            Current = page;
            if (!_views.TryGetValue(page, out var view)) _views[page] = view = Create(page);
            Content1.Content = view;
            ((RadioButton)FindName("Nav" + page)).IsChecked = true;
            ((IView)view).Refresh();
            ((IView)view).Open(argument);
            AfterChange();
        }

        UserControl Create(Page page)
        {
            switch (page)
            {
                case Page.Home: return new HomeView(this);
                case Page.Tools: return new ToolsView(this);
                case Page.Ps5: return new Ps5View(this);
                case Page.Files: return new FilesView(this);
                case Page.Send: return new SendView(this);
                default: return new SettingsView(this);
            }
        }

        void OnNavigate(object sender, RoutedEventArgs e)
        {
            var page = (Page)Enum.Parse(typeof(Page), ((RadioButton)sender).Name.Substring(3));
            if (page != Current) Go(page);
        }

        /// <summary>Atualiza o ecrã aberto e a barra lateral depois de os dados mudarem.</summary>
        public void RefreshView()
        {
            ((IView)Content1.Content).Refresh();
            AfterChange();
        }

        void AfterChange()
        {
            ShowConsole();
            Dispatcher.InvokeAsync(() => ReturnFocus(null), DispatcherPriority.Input);
        }

        /// <summary>Quem usa o teclado perde o foco quando o botão onde estava se desativa ou desaparece: volta a ele ou ao início do ecrã.</summary>
        void ReturnFocus(IInputElement element)
        {
            // Com o rato não se mexe no foco: trazer o botão à vista fazia o ecrã saltar.
            if (Keyboard.FocusedElement != this || !(InputManager.Current.MostRecentInputDevice is KeyboardDevice)) return;
            if (!(element is UIElement e && e != this && e.IsVisible && e.Focus())) Content1.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }

        void ShowConsole()
        {
            var scan = Session.Overview.Scan;
            ConsoleLine.Text = Session.Demo ? T("Demonstração") : scan == null ? T("PS5 por ligar") : scan.Host + "\n" + T("Vista {0}", Ui.Ago(scan.ScannedAt));
            if (Session.Store.Config.OfflineMode) ConsoleLine.Text = T("Modo offline");
            LeaveDemo.Visibility = Session.Demo ? Visibility.Visible : Visibility.Collapsed;
        }

        void OnLeaveDemo(object sender, RoutedEventArgs e) { Session.StopDemo(); RefreshView(); }

        /// <summary>Muda o idioma: a janela é criada de novo, no mesmo sítio, já com os outros textos.</summary>
        public void ChangeLanguage(string code)
        {
            Session.Store.UpdateConfig(c => c.Language = code);
            // Os mesmos dados: dois a gravar os mesmos ficheiros apagavam as alterações um do outro.
            var session = new Session(Session.Store);
            if (Session.Demo) session.StartDemo();
            var place = RestoreBounds; // Maximizada, o tamanho atual é o do ecrã inteiro.
            var next = new Shell(session)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = place.Left, Top = place.Top, Width = place.Width, Height = place.Height, WindowState = WindowState,
            };
            Application.Current.MainWindow = next;
            next.Go(Page.Settings);
            next.Show();
            Close();
        }

        // ---- tarefas --------------------------------------------------------------

        /// <summary>
        /// Corre uma tarefa fora da thread da interface, com progresso na barra inferior. Só há uma de cada vez.
        /// Devolve true se correu bem; em caso de erro, mostra-o e devolve false. O utilizador pode cancelá-la.
        /// </summary>
        public async Task<bool> Run(string title, Action<Report> work, string done = null, bool transfer = false)
        {
            if (!Idle) { Toast(T("Espera que a tarefa atual termine."), Tone.Warn); return false; }
            var focus = Keyboard.FocusedElement;
            var running = true;
            Idle = _cancelled = false;
            CancelJob.IsEnabled = true;
            HideToast();
            ShowProgress(0, title);
            JobBar.Visibility = Visibility.Visible;
            Ui.Announce(JobText);
            var latest = (Percent: 0, Message: title);
            var queued = 0;
            void Progress(int percent, string message)
            {
                // Todas as tarefas demoradas passam por aqui a cada bocado de ficheiro.
                if (_cancelled) throw new OperationCanceledException(T("Cancelado por ti."));
                latest = (percent, message);
                // Muitos avisos seguidos dão só uma atualização do ecrã.
                if (System.Threading.Interlocked.Exchange(ref queued, 1) == 1) return;
                Dispatcher.InvokeAsync(() => { queued = 0; if (running) ShowProgress(latest.Percent, latest.Message); }, DispatcherPriority.Background);
            }
            Exception error = null;
            try { await Task.Run(() => { try { work(Progress); } finally { Session.Refresh(); } }); }
            catch (Exception e) { error = (e as AggregateException)?.Flatten().InnerException ?? e; }
            running = false;
            Idle = true;
            JobBar.Visibility = Visibility.Collapsed;
            RefreshView();
            ReturnFocus(focus);
            if (transfer && WindowState == WindowState.Minimized && Session.Store.Config.NotifyTransfers && !(error is OperationCanceledException))
                NotifyTransfer(error == null);
            if (error == null) { if (done != null) Toast(done, Tone.Ok); }
            else if (error is OperationCanceledException) Toast(T("Cancelado."), Tone.Warn);
            else
            {
                if (!(error is Ps5Exception)) Store.Log(Session.Store.Folder, error);
                // Quem chamou só continua com o erro fechado: ao voltar a mostrar a pasta, o foco tem para onde voltar.
                await Show(T("Não foi possível concluir"), Ui.Explain(error), T("Fechar"));
            }
            TrimMemory();
            return error == null;
        }

        async void NotifyTransfer(bool ok)
        {
            try
            {
                using (var icon = new System.Windows.Forms.NotifyIcon { Icon = System.Drawing.SystemIcons.Application,
                    Text = "sidsPS5", Visible = true })
                {
                    icon.ShowBalloonTip(5000, "sidsPS5", ok ? T("Transferência concluída.") : T("A transferência falhou."),
                        ok ? System.Windows.Forms.ToolTipIcon.Info : System.Windows.Forms.ToolTipIcon.Warning);
                    await Task.Delay(7000);
                }
            }
            catch (Exception e) { Store.Log(Session.Store.Folder, e); }
        }

        void OnCancelJob(object sender, RoutedEventArgs e) { _cancelled = true; CancelJob.IsEnabled = false; }

        void ShowProgress(int percent, string message)
        {
            JobText.Text = message;
            JobPercent.Text = percent > 0 ? percent + "%" : "";
            JobProgress.Value = percent;
        }

        // ---- avisos e confirmações ------------------------------------------------

        public void Toast(string message, Tone tone)
        {
            ToastText.Text = message;
            ToastIcon.Text = tone == Tone.Ok ? "\uE73E" : "\uE7BA";
            ToastIcon.Foreground = Ui.Brush(tone);
            ToastBox.Visibility = Visibility.Visible;
            Ui.Announce(ToastText);
            _toastTimer.Stop();
            _toastTimer.Interval = TimeSpan.FromSeconds(tone == Tone.Ok ? 4 : 8);
            _toastTimer.Start();
        }

        void HideToast() { _toastTimer.Stop(); ToastBox.Visibility = Visibility.Collapsed; }

        /// <summary>Pergunta antes de agir. Obrigatório antes de qualquer escrita ou envio para a consola.</summary>
        public async Task<bool> Confirm(string title, string message, string action, string details = null) => await Choose(title, message, action, null, details) == Choice.Yes;

        /// <summary>Pergunta com uma segunda maneira de avançar; other null não a mostra.</summary>
        public async Task<Choice> Choose(string title, string message, string action, string other, string details = null) => (await Open(title, message, action, other, details, true)).choice;

        /// <summary>Mensagem com um só botão.</summary>
        public Task Show(string title, string message, string button) => Open(title, message, button, null, null, false);

        /// <summary>Pede um nome; null se o utilizador desistir. problem diz o que está mal no que está escrito, ou null se servir.</summary>
        public async Task<string> Ask(string title, string message, string name, string action, Func<string, string> problem)
        {
            var (choice, text) = await Open(title, message, action, null, null, true, name, problem);
            return choice == Choice.Yes ? text : null;
        }

        /// <summary>false se ainda não houver PS5: em vez de um aviso sem saída, leva a ligá-la.</summary>
        public async Task<bool> RequirePs5()
        {
            if (Session.Store.Config.OfflineMode) { Toast(T("Desliga o modo offline nas Definições para usar a rede."), Tone.Warn); return false; }
            if (Session.Demo || !string.IsNullOrWhiteSpace(Session.Host)) return true;
            if (await Confirm(T("Liga primeiro a tua PS5"), T("Para enviar alguma coisa, a app precisa do IP da consola."), T("Ligar à PS5"))) Go(Page.Ps5);
            return false;
        }

        async Task<(Choice choice, string text)> Open(string title, string message, string action, string other, string details, bool canCancel, string name = null, Func<string, string> problem = null)
        {
            // Um diálogo aberto nunca muda de texto: o clique que já ia a caminho confirmava outra coisa. O novo espera a sua vez.
            while (_dialog != null) await _dialog.Task;
            var dialog = _dialog = new TaskCompletionSource<(Choice, string)>();
            _focusBeforeDialog = Keyboard.FocusedElement;
            DialogTitle.Text = title;
            DialogText.Text = message;
            DialogDetailText.Text = details ?? "";
            DialogDetails.IsExpanded = false;
            DialogDetails.Visibility = string.IsNullOrEmpty(details) ? Visibility.Collapsed : Visibility.Visible;
            DialogOk.Content = action;
            DialogOk.IsDefault = problem != null;
            DialogCancel.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;
            DialogOther.Content = other;
            DialogOther.Visibility = other != null ? Visibility.Visible : Visibility.Collapsed;
            DialogField.Visibility = problem != null ? Visibility.Visible : Visibility.Collapsed;
            _problem = problem;
            DialogInput.Text = name ?? "";
            CheckName();
            DialogProblem.Text = ""; // Ainda ninguém escreveu nada.
            DialogOk.IsCancel = !canCancel; // Esc também fecha uma mensagem com um só botão.
            DialogLayer.Visibility = Visibility.Visible;
            Main.IsEnabled = false;
            // O foco começa em «Cancelar»: carregar em Enter por engano nunca envia nada.
            var first = problem != null ? DialogInput : canCancel ? (Control)DialogCancel : DialogOk;
            // Ao mudar o nome de um ficheiro, o mais comum é querer manter a extensão.
            var dot = DialogInput.Text.LastIndexOf('.');
            DialogInput.Select(0, dot > 0 ? dot : DialogInput.Text.Length);
            AutomationProperties.SetHelpText(first, $"{title}\n{message}"); // O leitor de ecrã só lê o botão com o foco.
            if (!Offline) _ = Dispatcher.InvokeAsync(() => first.Focus(), DispatcherPriority.Input);
            return await dialog.Task;
        }

        void OnDialogOk(object sender, RoutedEventArgs e) => CloseDialog(Choice.Yes);
        void OnDialogOther(object sender, RoutedEventArgs e) => CloseDialog(Choice.Other);
        void OnDialogCancel(object sender, RoutedEventArgs e) => CloseDialog(Choice.No);
        void OnDialogInput(object sender, TextChangedEventArgs e) => CheckName();

        void CheckName()
        {
            var problem = _problem?.Invoke(DialogInput.Text.Trim());
            DialogOk.IsEnabled = problem == null;
            DialogProblem.Text = problem ?? "";
        }

        internal void CloseDialog(Choice result)
        {
            if (_dialog == null) return;
            DialogLayer.Visibility = Visibility.Collapsed;
            Main.IsEnabled = true;
            _focusBeforeDialog?.Focus();
            var dialog = _dialog;
            _dialog = null;
            dialog.TrySetResult((result, DialogInput.Text.Trim()));
        }

        // ---- janela -----------------------------------------------------------------

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var dark = 1;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
        }

        protected override async void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            if (Offline) return;
            if (Session.CheckIsDue) await CheckQuietly();
            TrimMemory();
        }

        /// <summary>Verificação automática. Ninguém a pediu: não ocupa os botões, não abre diálogos e não impede de fechar.</summary>
        async Task CheckQuietly()
        {
            Checking = true;
            RefreshView();
            try { await Task.Run(() => { try { Session.ScanPc(); Session.CheckReleases(false, (_, __) => { }); } finally { Session.Refresh(); } }); }
            catch (Ps5Exception e) { Toast(e.Message, Tone.Warn); }
            finally { Checking = false; }
            RefreshView();
        }

        protected override async void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (Idle || _closeConfirmed) return;
            e.Cancel = true;
            if (_askingToClose) return;
            _askingToClose = true;
            _closeConfirmed = await Confirm(T("Fechar a app?"), T("Há uma tarefa a decorrer. Se fechares agora, um envio para a PS5 pode ficar a meio."), T("Fechar mesmo assim"));
            _askingToClose = false;
            if (_closeConfirmed) Close();
        }

        /// <summary>Devolve ao Windows a memória que a app não está a usar.</summary>
        public static void TrimMemory()
        {
            GC.Collect();
            SetProcessWorkingSetSize(new IntPtr(-1), new IntPtr(-1), new IntPtr(-1));
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);
    }
}
