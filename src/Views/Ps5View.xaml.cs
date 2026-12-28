using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SidsPS5.Core;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Views
{
    /// <summary>Liga a app à consola e mostra o que lá está. Só lê.</summary>
    partial class Ps5View : UserControl, IView
    {
        /// <summary>Com menos linhas do que isto, procurar demora mais do que olhar.</summary>
        const int FilterFrom = 10;

        readonly Shell _shell;
        Scan _shown;
        /// <summary>O utilizador pediu para ligar outra PS5, apesar de já haver uma à vista.</summary>
        bool _changing;
        bool _editingFirmware;

        public Ps5View(Shell shell)
        {
            _shell = shell;
            InitializeComponent();
            // O nome que a app usa se o campo ficar vazio.
            User.Tag = new Config().Ps5User;
            FillForm();
        }

        public void Open(string argument) { }

        /// <summary>Não mexe nos campos do formulário: só são preenchidos quando ele se abre.</summary>
        public void Refresh()
        {
            var scan = _shell.Session.Overview.Scan;
            var connecting = scan == null || _changing;
            Show(ConnectPage, connecting);
            Show(ConsolePage, !connecting);
            Show(CancelChange, scan != null);
            if (!connecting) RefreshConsole(scan);
        }

        static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        void FocusLater(Control control) => Dispatcher.InvokeAsync(() =>
        {
            control.Focus();
            (control as TextBox)?.SelectAll();
        }, DispatcherPriority.Input);

        // ---- ligação ------------------------------------------------------------------

        void FillForm()
        {
            ReloadProfiles();
            FillConnection(_shell.Session.Store.Config);
        }

        void ReloadProfiles()
        {
            Profiles.ItemsSource = _shell.Session.Store.Config.Profiles.ToList();
            Profiles.Visibility = Profiles.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            Forget.Visibility = Visibility.Collapsed;
        }

        void OnProfile(object sender, SelectionChangedEventArgs e)
        {
            if (!(Profiles.SelectedItem is ConsoleProfile profile)) return;
            FillConnection(profile);
            Forget.Visibility = Visibility.Visible;
        }

        async void OnSaveProfile(object sender, RoutedEventArgs e)
        {
            var target = ReadForm();
            if (target == null) return;
            var name = await _shell.Ask(T("Guardar perfil…"), T("Os dados FTP ficam guardados neste PC sem cifra."), target.Ps5Ip, T("Guardar"), RemotePath.NameProblem);
            if (name != null && await _shell.Run(T("Guardar perfil…"), _ => _shell.Session.SaveProfile(name, target)))
            {
                ReloadProfiles();
                Profiles.SelectedIndex = Profiles.Items.Count - 1;
            }
        }

        async void OnForgetProfile(object sender, RoutedEventArgs e)
        {
            if (!(Profiles.SelectedItem is ConsoleProfile profile) || !await _shell.Confirm(T("Esquecer o perfil {0}?", profile.Name),
                T("A ligação atual mantém-se."), T("Esquecer"))) return;
            if (await _shell.Run(T("Esquecer"), _ => _shell.Session.ForgetProfile(profile))) FillForm();
        }

        void FillConnection(ConsoleProfile saved)
        {
            var automatic = Ports.Ftp.Contains(saved.Ps5FtpPort);
            var anonymous = saved.Ps5User == "" || saved.Ps5User == new Config().Ps5User;
            Ip.Text = saved.Ps5Ip;
            Port.Text = automatic ? "" : saved.Ps5FtpPort.ToString();
            User.Text = anonymous ? "" : saved.Ps5User;
            Password.Password = saved.Ps5Pass;
            Options.IsExpanded = !automatic || !anonymous || saved.Ps5Pass != "";
            FormProblem.Text = "";
            ShowFound(null);
        }

        /// <summary>A ligação escrita no formulário; null, com o motivo à vista, se algo não estiver bem.</summary>
        Config ReadForm()
        {
            var target = new Config { Ps5Ip = Ip.Text.Trim(), Ps5Pass = Password.Password };
            if (Profiles.SelectedItem is ConsoleProfile profile && profile.Ps5Ip == target.Ps5Ip) target.Ps5Firmware = profile.Ps5Firmware;
            if (User.Text.Trim() != "") target.Ps5User = User.Text.Trim();
            if (target.Ps5Ip == "") return Reject(Ip, T("Escreve o IP da PS5 ou usa «Procurar na rede»."));
            if (!IsIpv4(target.Ps5Ip)) return Reject(Ip, T("Este IP não está certo. São quatro números separados por pontos, como 192.168.1.50."));
            if (Port.Text.Trim() != "")
            {
                if (!ushort.TryParse(Port.Text, out var port) || port == 0) return Reject(Port, T("A porta é um número de 1 a 65535. Deixa vazio para a app a encontrar."));
                target.Ps5FtpPort = port;
            }
            FormProblem.Text = "";
            return target;
        }

        Config Reject(TextBox field, string problem)
        {
            FormProblem.Text = problem;
            AutomationProperties.SetHelpText(field, problem);
            if (field == Port) Options.IsExpanded = true;
            FocusLater(field);
            return null;
        }

        /// <summary>O Windows aceita «192.168.1» e lê «010» em octal; só serve o que ele escreveria da mesma maneira.</summary>
        internal static bool IsIpv4(string text) =>
            IPAddress.TryParse(text, out var address) && address.AddressFamily == AddressFamily.InterNetwork && address.ToString() == text;

        void OnFormKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || !(e.OriginalSource is TextBox || e.OriginalSource is PasswordBox)) return;
            e.Handled = true;
            OnConnect(sender, e);
        }

        async void OnConnect(object sender, RoutedEventArgs e) => await Connect();

        async Task Connect()
        {
            var target = ReadForm();
            if (target == null || !await _shell.Run(T("A ligar à PS5…"), report => SwitchTo(_shell.Session, target, report), T("PS5 ligada."))) return;
            _changing = false;
            ShowFound(null);
            Refresh();
        }

        Task Connect(FoundConsole console)
        {
            Ip.Text = console.Ip;
            Port.Text = "";
            return Connect();
        }

        /// <summary>Passa a usar esta consola e analisa-a. Se falhar, a ligação anterior volta a ficar gravada, a não ser que só lhe falte o FTP.</summary>
        internal static void SwitchTo(Session session, Config target, Report report) => session.SwitchTo(target, report);

        async void OnDiscover(object sender, RoutedEventArgs e)
        {
            if (_shell.Session.Store.Config.OfflineMode) { _shell.Go(Page.Settings); return; }
            var typed = Ip.Text;
            List<FoundConsole> found = null;
            FormProblem.Text = "";
            ShowFound(null);
            if (!await _shell.Run(T("A procurar a PS5 na rede…"), report => found = Network.Discover(report))) return;
            var confirmed = found.Where(c => c.Confirmed).ToList();
            // Se entretanto o utilizador escreveu outro IP ou saiu do ecrã, a escolha é dele.
            if (confirmed.Count == 1 && Ip.Text == typed && _shell.Current == Page.Ps5) await Connect(confirmed[0]);
            else ShowFound(confirmed.Count > 0 ? confirmed : found);
        }

        async void OnPickFound(object sender, RoutedEventArgs e) => await Connect(((FoundRow)((FrameworkElement)sender).DataContext).Console);

        /// <summary>null esconde o resultado da procura; uma lista vazia diz que não se encontrou nada.</summary>
        internal void ShowFound(List<FoundConsole> found)
        {
            if (found?.Count == 0) FormProblem.Text = T("Não encontrei nenhuma PS5. Confirma que está ligada, na mesma rede e com o jailbreak feito, ou escreve o IP.");
            Show(FoundBox, found?.Count > 0);
            FoundList.ItemsSource = found?.Select(c => new FoundRow(c)).ToList();
        }

        void OpenForm()
        {
            _changing = true;
            FillForm();
            Refresh();
            FocusLater(Ip);
        }

        void OnChangeConsole(object sender, RoutedEventArgs e) => OpenForm();

        void OnCancelChange(object sender, RoutedEventArgs e)
        {
            _changing = false;
            Refresh();
            FocusLater(MainAction);
        }

        // ---- consola ------------------------------------------------------------------

        void RefreshConsole(Scan scan)
        {
            var demo = _shell.Session.Demo;
            Subline.Text = demo ? T("Dados de exemplo") : T("{0} · vista {1}", scan.Host, Ui.Ago(scan.ScannedAt));
            MainAction.Content = demo ? T("Ligar a minha PS5") : T("Analisar de novo");
            Show(ChangeConsole, !demo);
            RefreshEnabler(scan);
            RefreshFirmware(scan);
            Services.Text = string.Join(", ", ActiveServices(scan).Select(s => s.Name));

            if (ReferenceEquals(scan, _shown)) return;
            _shown = scan;
            Warnings.ItemsSource = scan.Warnings;
            Show(Warnings, scan.Warnings.Count > 0);
            ShowApps.Content = T("Aplicações {0}", scan.Apps.Count);
            ShowHomebrew.Content = T("Homebrew {0}", scan.Homebrew.Count + scan.HomebrewFiles.Count);
            ShowPayloads.Content = T("Payloads {0}", scan.Data.PayloadFiles.Count);
            Details.ItemsSource = Sections(scan).Where(s => s.Lines.Count > 0).ToList();
            RefreshList(true);
        }

        /// <summary>O nexHEN é o recomendado: o etaHEN só ocupa o lugar dele quando é o único.</summary>
        void RefreshEnabler(Scan scan)
        {
            var both = scan.Nexhen.Present && scan.Etahen.Present;
            var (name, id, enabler) = scan.Etahen.Present && !both ? ("etaHEN", "etahen", scan.Etahen) : ("nexHEN", "nexhen", scan.Nexhen);
            EnablerName.Text = name;
            var version = enabler.Present ? _shell.Session.Overview.Find(id)?.Version ?? enabler.VersionHint ?? T("Instalado") : T("Não encontrado");
            EnablerVersion.Text = both ? T("{0} (também tens o etaHEN)", version) : version;
        }

        async void OnMainAction(object sender, RoutedEventArgs e)
        {
            if (_shell.Session.Demo) OpenForm();
            else await _shell.Run(T("A analisar a PS5…"), _shell.Session.ScanPs5, T("PS5 analisada."));
        }

        // ---- firmware -----------------------------------------------------------------

        void RefreshFirmware(Scan scan)
        {
            var demo = _shell.Session.Demo;
            var byUser = demo ? null : Versions.NormalizeFirmware(_shell.Session.Store.Config.Ps5Firmware);
            var detected = Versions.NormalizeFirmware(scan.FirmwareAuto);
            Firmware.Text = byUser == null ? detected ?? T("Não detetado")
                : detected == null || detected == byUser ? byUser : T("{0}, indicado por ti (a consola diz {1})", byUser, detected);
            EditFirmware.Content = byUser == null && detected == null ? T("Indicar") : T("Alterar");
            AutomationProperties.SetName(EditFirmware, byUser == null && detected == null ? T("Indicar o firmware") : T("Alterar o firmware"));
            Show(EditFirmware, !demo);
            _editingFirmware &= !demo;
            Show(FirmwareEditor, _editingFirmware);
            Show(FirmwareShown, !_editingFirmware);
        }

        void EditingFirmware(bool editing)
        {
            _editingFirmware = editing;
            Refresh();
            FocusLater(editing ? (Control)FirmwareInput : EditFirmware);
        }

        void OnEditFirmware(object sender, RoutedEventArgs e)
        {
            FirmwareInput.Text = _shell.Session.Overview.Firmware ?? "";
            FirmwareProblem.Text = "";
            EditingFirmware(true);
        }

        void OnCancelFirmware(object sender, RoutedEventArgs e) => EditingFirmware(false);

        void OnFirmwareKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            OnSaveFirmware(sender, e);
        }

        async void OnSaveFirmware(object sender, RoutedEventArgs e)
        {
            var typed = FirmwareInput.Text.Trim().Replace(',', '.');
            var firmware = Versions.NormalizeFirmware(typed) ?? "";
            FirmwareProblem.Text = firmware == "" && typed != "" ? T("Escreve-o assim: 13.60") : "";
            if (FirmwareProblem.Text != "") return;
            // Igual ao detetado é o mesmo que vazio: a app continua a seguir o que a consola diz.
            if (firmware == Versions.NormalizeFirmware(_shown.FirmwareAuto)) firmware = "";
            if (await _shell.Run(T("A guardar o firmware…"), _ => _shell.Session.Store.UpdateConfig(c => c.Ps5Firmware = firmware))) EditingFirmware(false);
        }

        // ---- listas -------------------------------------------------------------------

        void OnShowList(object sender, RoutedEventArgs e)
        {
            if (_shown == null) return;
            Filter.Text = "";
            RefreshList(false);
        }

        void OnFilter(object sender, TextChangedEventArgs e) { if (_shown != null) RefreshList(false); }

        /// <summary>sameList: a lista é a mesma com dados novos, por isso a posição e a escolha mantêm-se.</summary>
        void RefreshList(bool sameList)
        {
            var details = ShowDetails.IsChecked == true;
            var all = details ? new List<Row>() : (ShowApps.IsChecked == true ? Apps(_shown) : ShowHomebrew.IsChecked == true ? Homebrew(_shown) : Payloads(_shown)).ToList();
            var filter = Filter.Text.Trim();
            var rows = all.Where(r => r.Matches(filter)).ToList();

            if (sameList && Items.ItemsSource is ObservableCollection<Row> current) Merge(current, rows);
            else Items.ItemsSource = new ObservableCollection<Row>(rows);

            Show(Items, rows.Count > 0);
            Show(DetailsPage, details);
            Show(Filter, all.Count >= FilterFrom || filter != "");
            Show(Empty, !details && rows.Count == 0);
            Empty.Text = filter != "" ? T("Nada corresponde a «{0}».", filter) : T("Não encontrei nada aqui.");
        }

        /// <summary>Troca só as linhas que mudaram, para a lista não saltar.</summary>
        void Merge(ObservableCollection<Row> current, List<Row> rows)
        {
            var selected = (Items.SelectedItem as Row)?.Detail;
            var wanted = new HashSet<Row>(rows);
            for (var i = current.Count - 1; i >= 0; i--) if (!wanted.Contains(current[i])) current.RemoveAt(i);
            for (var i = 0; i < rows.Count; i++) if (i >= current.Count || !current[i].Equals(rows[i])) current.Insert(i, rows[i]);
            while (current.Count > rows.Count) current.RemoveAt(current.Count - 1);
            // A linha escolhida pode ter sido trocada, por exemplo por ter agora outra versão.
            if (selected != null && Items.SelectedItem == null) Items.SelectedItem = rows.FirstOrDefault(r => r.Detail == selected);
        }

        /// <summary>Há aplicações que não dizem o nome: se estiver no catálogo, usa-se o de lá.</summary>
        IEnumerable<Row> Apps(Scan scan) => scan.Apps.Select(a =>
            new Row(a.Name ?? _shell.Session.Catalog.Tools.Find(t => Status.IsApp(t, a))?.Name ?? a.Tid, a.Version, Join(a.Tid, a.PkgName)));

        static IEnumerable<Row> Homebrew(Scan scan) =>
            scan.Homebrew.Select(h => new Row(h.AppName ?? h.Name, h.Version, Join(h.Path, h.Tid == h.Name ? null : h.Tid)))
                .Concat(scan.HomebrewFiles.Select(f => new Row(f.Name, Ui.Size(f.Size), f.Path)))
                .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase);

        static IEnumerable<Row> Payloads(Scan scan) =>
            scan.Data.PayloadFiles.Select(f => new Row(f.Name, Ui.Size(f.Size), f.Path)).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase);

        static string Join(params string[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));

        // ---- detalhes -----------------------------------------------------------------

        IEnumerable<Section> Sections(Scan scan)
        {
            yield return new Section(T("Portas"), ActiveServices(scan));
            yield return EnablerSection("nexHEN", scan.Nexhen);
            yield return EnablerSection("etaHEN", scan.Etahen);
            yield return new Section("Autoloader", Files(T("Ficheiros"), scan.Autoloader.Files));
            yield return new Section(T("Versões lidas na consola"), scan.VersionHints.Select(v => new Row(_shell.Session.Overview.Find(v.Key)?.Tool.Name ?? v.Key, v.Value)));
        }

        /// <summary>Inclui sempre o FTP em uso, que pode estar numa porta fora do habitual.</summary>
        static IEnumerable<Row> ActiveServices(Scan scan) => scan.ServicesOpen.Union(new[] { scan.Port }).OrderBy(p => p)
            .Select(p => p == scan.Port ? new Row(Ports.Names.ContainsKey(p) ? Ports.Name(p) : "FTP", T("{0} (em uso pela app)", p)) : new Row(Ports.Name(p), p.ToString()));

        static Section EnablerSection(string name, Enabler enabler) => new Section(name,
            Files(T("Registo de falha"), enabler.CrashLog ? new List<string> { name + "_crash.log" } : new List<string>())
                .Concat(Files(T("Plugins"), enabler.Plugins))
                .Concat(Files(T("Payloads"), enabler.Payloads))
                .Concat(Files(T("Ficheiros"), enabler.Files))
                .Concat(enabler.ConfigFile == null ? Enumerable.Empty<Row>() : new[] { new Row(T("Configuração"), enabler.ConfigFile) })
                .Concat(enabler.Config.Select(c => new Row(c.Key, c.Value))));

        static IEnumerable<Row> Files(string name, List<string> files) =>
            files.Count == 0 ? Enumerable.Empty<Row>() : new[] { new Row(name, string.Join(", ", files)) };

        // ---- dados mostrados ----------------------------------------------------------

        /// <summary>Uma linha das listas ou dos detalhes.</summary>
        sealed record Row(string Name, string Side, string Detail = null)
        {
            public string Name { get; } = Name;
            /// <summary>À direita: a versão, o tamanho ou o valor.</summary>
            public string Side { get; } = Side;
            /// <summary>ID ou caminho; também identifica a linha.</summary>
            public string Detail { get; } = Detail;

            public bool Matches(string text) =>
                Ui.Culture.CompareInfo.IndexOf($"{Name} {Detail}", text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

            /// <summary>É o que os leitores de ecrã dizem.</summary>
            public override string ToString() => Join(Name, Side);
        }

        class Section
        {
            public Section(string title, IEnumerable<Row> lines) { Title = title; Lines = lines.ToList(); }
            public string Title { get; }
            public List<Row> Lines { get; }
        }

        class FoundRow
        {
            public FoundRow(FoundConsole console) { Console = console; }
            public FoundConsole Console { get; }
            public string Detail => Console.Confirmed ? "PS5" : Console.FtpPort == 0 ? T("Recebe payloads, mas ainda não tem FTP") : T("Tem FTP, mas não confirmei que é uma PS5");
            public string ActionName => T("Ligar a {0}", Console.Ip);
        }
    }
}
