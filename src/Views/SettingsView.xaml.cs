using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using SidsPS5.Core;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Views
{
    /// <summary>Preferências (gravadas ao sair de cada campo), relatório, pastas e demonstração.</summary>
    partial class SettingsView : UserControl, IView
    {
        const int MaxHours = 168;
        readonly Shell _shell;
        // O que está gravado, tal como foi mostrado: um campo diferente disto está a ser editado.
        string _shownFirmware = "", _shownHours = "";
        bool _choosingLanguage;

        public SettingsView(Shell shell)
        {
            _shell = shell;
            InitializeComponent();
            AppVersion.Text = "sidsPS5 " + Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
            OpenData.ToolTip = Store.Folder;
            OpenDownloads.ToolTip = Store.Downloads;
            Languages.ItemsSource = new[] { new { Code = "", Name = T("Como no Windows") } }.Concat(Lang.All.Select(l => new { l.Code, l.Name })).ToList();
            Languages.SelectedValue = Store.Config.Language ?? "";
            Languages.DropDownOpened += (_, __) => _choosingLanguage = true;
            Languages.DropDownClosed += (_, __) => _choosingLanguage = false;
            // Fechar a janela não tira o foco ao campo que se estava a escrever.
            shell.Closing += (_, __) => SaveFields();
        }

        Store Store => _shell.Session.Store;

        public void Open(string argument)
        {
            Firmware.Text = _shownFirmware;
            Hours.Text = _shownHours;
            foreach (var note in new[] { FirmwareNote, HoursNote, TokenNote }) Note(note, Hint(note));
        }

        public void Refresh()
        {
            var config = Store.Config;
            Fill(Firmware, config.Ps5Firmware ?? "", ref _shownFirmware);
            Fill(Hours, Math.Max(1, config.CheckHours).ToString(), ref _shownHours);
            HoursUnit.Text = _shownHours == "1" ? T("hora") : T("horas");
            AutoUpdate.IsChecked = config.AutoUpdateApp;
            OfflineMode.IsChecked = config.OfflineMode;
            AnonymousReport.IsChecked = config.AnonymousReport;
            NotifyTransfers.IsChecked = config.NotifyTransfers;
            UpdateNow.Visibility = Store.Updates.Installed == null && !Store.Updates.Checking && !config.OfflineMode ? Visibility.Visible : Visibility.Collapsed;
            Note(UpdateNote, Store.Updates.Status(Store));
            var hasToken = !string.IsNullOrEmpty(config.GithubToken);
            Token.Visibility = hasToken ? Visibility.Collapsed : Visibility.Visible;
            RemoveToken.Visibility = hasToken ? Visibility.Visible : Visibility.Collapsed;
            // Na demonstração, a barra lateral já tem o botão para sair.
            DemoRow.Visibility = _shell.Session.Demo ? Visibility.Collapsed : Visibility.Visible;
            Firmware.Tag = string.IsNullOrEmpty(Store.LastScan?.FirmwareAuto) ? T("Por indicar") : T("Automático");
        }

        static void Fill(TextBox field, string saved, ref string shown)
        {
            if (field.Text == shown) field.Text = saved;
            shown = saved;
        }

        string Hint(TextBlock note)
        {
            if (note == HoursNote) return T("O sidsPS5 procura atualizações ao abrir e enquanto estiver aberto.");
            if (note == TokenNote) return string.IsNullOrEmpty(Store.Config.GithubToken) ? T("Opcional. Só faz falta se o GitHub recusar verificações por serem muitas.") : T("Está guardado neste PC.");
            var detected = Store.LastScan?.FirmwareAuto;
            return string.IsNullOrEmpty(detected) ? T("Serve para saber o que é compatível. Está na PS5, em Definições → Sistema → Software do sistema → Informações da consola.") : T("Detetado na consola: {0}. Só precisas de escrever outro se estiver errado.", detected);
        }

        static void Note(TextBlock note, string text, Tone tone = Tone.Neutral)
        {
            note.Text = text;
            note.Foreground = Ui.Brush(tone);
            if (tone != Tone.Neutral) Ui.Announce(note);
        }

        // ---- preferências -----------------------------------------------------------

        void OnAutoUpdate(object sender, RoutedEventArgs e)
        {
            if (Write(UpdateNote, c => c.AutoUpdateApp = AutoUpdate.IsChecked == true)) Refresh();
        }

        void OnPreferences(object sender, RoutedEventArgs e)
        {
            if (Write(UpdateNote, c =>
            {
                c.OfflineMode = OfflineMode.IsChecked == true;
                c.NotifyTransfers = NotifyTransfers.IsChecked == true;
                c.AnonymousReport = AnonymousReport.IsChecked == true;
            })) _shell.RefreshView();
        }

        async void OnNews(object sender, RoutedEventArgs e) => await _shell.Show(AppVersion.Text, AppUpdates.News, T("Fechar"));

        async void OnExport(object sender, RoutedEventArgs e)
        {
            SaveFields();
            var title = T("Exportar preferências…");
            if (!await _shell.Confirm(title, Preferences.Disclosure, T("Guardar"))) return;
            var dialog = new SaveFileDialog { FileName = "sidsPS5.json", Filter = "JSON|*.json", Title = title };
            if (dialog.ShowDialog(_shell) == true)
                await _shell.Run(title, _ => Preferences.Export(Store, dialog.FileName), T("Guardado."));
        }

        async void OnImport(object sender, RoutedEventArgs e)
        {
            SaveFields();
            var title = T("Importar preferências…");
            var dialog = new OpenFileDialog { Filter = "JSON|*.json", Title = title };
            if (dialog.ShowDialog(_shell) != true) return;
            Preferences prefs = null;
            if (!await _shell.Run(title, _ => prefs = Preferences.Read(dialog.FileName))) return;
            if (!await _shell.Confirm(title, prefs.Summary, T("Importar"))) return;
            if (await _shell.Run(title, _ => Store.Import(prefs))) _shell.ChangeLanguage(Store.Config.Language);
        }

        async void OnUpdateNow(object sender, RoutedEventArgs e)
        {
            if (await _shell.Run(T("A verificar…"), r => Store.Updates.Check(Store, false, r)))
                _shell.Toast(Store.Updates.Message, Store.Updates.Installed != null ? Tone.Ok : Tone.Neutral);
        }

        void OnLanguage(object sender, SelectionChangedEventArgs e)
        {
            var code = (string)Languages.SelectedValue;
            var current = Store.Config.Language ?? "";
            if (code == current) return;
            if (_choosingLanguage) { _shell.ChangeLanguage(code); return; }
            // Com a lista fechada, cada seta (ou a roda do rato) mudava logo de idioma e recriava a janela: agora só a abre.
            Languages.SelectedValue = current;
            Languages.IsDropDownOpen = true;
        }

        void OnFieldLeft(object sender, RoutedEventArgs e) => Save(sender);

        void OnFieldKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; Save(sender); } }

        void SaveFields()
        {
            foreach (var field in new object[] { Firmware, Hours, Token }) Save(field);
        }

        void Save(object field)
        {
            if (field == Firmware) SaveFirmware();
            else if (field == Hours) SaveHours();
            else SaveToken();
        }

        void SaveFirmware()
        {
            var text = Firmware.Text.Trim().Replace(',', '.');
            var firmware = text == "" ? "" : Versions.NormalizeFirmware(text);
            // Igual ao detetado é o mesmo que vazio, tal como em «A minha PS5».
            if (firmware != null && firmware == Versions.NormalizeFirmware(Store.LastScan?.FirmwareAuto)) firmware = "";
            if (firmware == null) Note(FirmwareNote, T("Escreve-o como aparece na consola, por exemplo 13.60."), Tone.Bad);
            else Save(FirmwareNote, Firmware, firmware, _shownFirmware, c => c.Ps5Firmware = firmware);
        }

        void SaveHours()
        {
            var valid = int.TryParse(Hours.Text.Trim(), out var hours) && hours >= 1 && hours <= MaxHours;
            if (!valid) Note(HoursNote, T("Escreve um número de 1 a {0}.", MaxHours), Tone.Bad);
            else Save(HoursNote, Hours, hours.ToString(), _shownHours, c => c.CheckHours = hours);
        }

        void Save(TextBlock note, TextBox field, string value, string shown, Action<Config> change)
        {
            field.Text = value;
            if (value != shown) { if (Write(note, change)) Note(note, T("Guardado."), Tone.Ok); }
            else if (note.Foreground == Ui.Brush(Tone.Bad)) Note(note, Hint(note));
        }

        void SaveToken()
        {
            var token = Token.Password.Trim();
            if (token == "") return;
            if (token.Any(c => c <= ' ' || c > '~')) { Note(TokenNote, T("Isto não parece um token: copia-o outra vez do GitHub."), Tone.Bad); return; }
            var hadFocus = Token.IsKeyboardFocusWithin;
            if (!Write(TokenNote, c => c.GithubToken = token)) return;
            Token.Clear();
            Note(TokenNote, T("Guardado neste PC."), Tone.Ok);
            if (hadFocus) RemoveToken.Focus();
        }

        void OnRemoveToken(object sender, RoutedEventArgs e)
        {
            if (!Write(TokenNote, c => c.GithubToken = "")) return;
            Note(TokenNote, T("Removido."), Tone.Ok);
            Token.Focus();
        }

        bool Write(TextBlock note, Action<Config> change)
        {
            try { Store.UpdateConfig(change); }
            catch (Ps5Exception e)
            {
                Note(note, e.Message, Tone.Bad);
                return false;
            }
            _shell.Session.Refresh();
            Refresh();
            return true;
        }

        // ---- relatório, pastas e demonstração -------------------------------------

        async void OnCopyReport(object sender, RoutedEventArgs e) => await WithReport(report =>
        {
            Clipboard.SetDataObject(report, true);
            _shell.Toast(T("Relatório copiado."), Tone.Ok);
            return Task.CompletedTask;
        });

        async void OnSaveReport(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog { FileName = T("Relatório PS5 {0:yyyy-MM-dd}", DateTime.Now) + ".md", Filter = $"{T("Texto (Markdown)")}|*.md|{T("Texto simples")}|*.txt" };
            if (dialog.ShowDialog(_shell) != true) return;
            await WithReport(async report =>
            {
                await Task.Run(() => File.WriteAllText(dialog.FileName, report));
                _shell.Toast(T("Relatório guardado."), Tone.Ok);
            });
        }

        async Task WithReport(Func<string, Task> use)
        {
            ReportButtons.IsEnabled = false;
            var session = _shell.Session;
            try { await use(await Task.Run(() => TextReport.Build(session.Overview, session.Catalog, Store.Config.AnonymousReport))); }
            catch (ExternalException) { _shell.Toast(T("Outra app está a usar a área de transferência. Tenta outra vez."), Tone.Warn); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { _shell.Toast(T("Não consegui guardar o relatório: {0}", e.Message), Tone.Bad); }
            finally { ReportButtons.IsEnabled = true; }
        }

        async void OnCleanup(object sender, RoutedEventArgs e)
        {
            var title = T("Limpar downloads antigos…");
            DownloadCleanup plan = null;
            if (!await _shell.Run(title, r => plan = DownloadCleanup.Preview(_shell.Session))) return;
            if (plan.Count == 0) { _shell.Toast(plan.Summary, Tone.Neutral); return; }
            if (!await _shell.Confirm(title, plan.Summary, T("Apagar"))) return;
            string result = null;
            if (await _shell.Run(title, r => result = plan.Apply(_shell.Session))) _shell.Toast(result, Tone.Ok);
        }

        void OnOpenData(object sender, RoutedEventArgs e) => Ui.OpenExternal(Store.Folder);

        void OnOpenDownloads(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(Store.Downloads);
            Ui.OpenExternal(Store.Downloads);
        }

        void OnDemo(object sender, RoutedEventArgs e) { _shell.Session.StartDemo(); _shell.RefreshView(); }
    }
}
