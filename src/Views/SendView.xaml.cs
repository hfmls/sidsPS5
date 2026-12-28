using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using SidsPS5.Core;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Views
{
    /// <summary>Envia um payload escolhido pelo utilizador e mostra tudo o que já foi enviado.</summary>
    partial class SendView : UserControl, IView
    {
        readonly Shell _shell;
        readonly ObservableCollection<HistoryRow> _history = new ObservableCollection<HistoryRow>();
        string _file;

        public SendView(Shell shell)
        {
            _shell = shell;
            InitializeComponent();
            History.ItemsSource = _history;
            FileMode.Checked += (_, __) => UpdateGate();
            UriMode.Checked += (_, __) => UpdateGate();
            Address.TextChanged += (_, __) => UpdateGate();
            UpdateGate();
        }

        bool SendsFile => FileMode.IsChecked == true;

        public void Open(string argument) { }

        public void Refresh()
        {
            var rows = _shell.Session.Overview.History.Select(HistoryRow.From).ToList();
            // Troca só as linhas que mudaram, para a lista não saltar.
            for (var i = 0; i < rows.Count; i++)
                if (i == _history.Count) _history.Add(rows[i]);
                else if (!Same(_history[i], rows[i])) _history[i] = rows[i];
            while (_history.Count > rows.Count) _history.RemoveAt(rows.Count);
            HistoryBox.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        static bool Same(HistoryRow a, HistoryRow b) => a.Text == b.Text && a.When == b.When && a.Detail == b.Detail;

        /// <summary>«Enviar» só fica disponível quando há o que enviar.</summary>
        void UpdateGate() => SendGate.IsEnabled = SendsFile ? _file != null : Payload.IsAddress(Address.Text.Trim());

        // ---- escolher o ficheiro ------------------------------------------------------

        void OnPickFile(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Title = T("Escolher payload"), Filter = T("Payloads") + " (*.elf, *.bin)|*.elf;*.bin" };
            if (dialog.ShowDialog(_shell) == true) UseFile(dialog.FileName);
        }

        void UseFile(string path)
        {
            _file = path;
            FileName.Text = Path.GetFileName(path);
            FileFolder.Text = Path.GetDirectoryName(path);
            FileName.ToolTip = FileFolder.ToolTip = path;
            PickButton.Content = T("Mudar…");
            FileMode.IsChecked = true;
            UpdateGate();
        }

        void OnDragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Handled = true;
            e.Effects = DroppedPayload(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
            if (e.Effects == DragDropEffects.Copy) Form.Background = (Brush)FindResource("Selected");
        }

        void OnDragLeave(object sender, DragEventArgs e) => Form.ClearValue(Border.BackgroundProperty);

        void OnDrop(object sender, DragEventArgs e)
        {
            Form.ClearValue(Border.BackgroundProperty);
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Handled = true;
            e.Effects = DragDropEffects.Copy; // Senão, o programa de origem lê que pode ter sido movido e pode apagar o original.
            if (DroppedPayload(e) is string path) UseFile(path);
        }

        static string DroppedPayload(DragEventArgs e) =>
            (e.Data.GetData(DataFormats.FileDrop) as string[])?.FirstOrDefault(p => new[] { ".elf", ".bin" }.Contains(Path.GetExtension(p).ToLowerInvariant()));

        // ---- enviar ---------------------------------------------------------------------

        void OnAddressKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (_shell.Idle && SendGate.IsEnabled) OnSend(sender, e);
        }

        async void OnSend(object sender, RoutedEventArgs e)
        {
            if (!await _shell.RequirePs5()) return;
            try { _shell.Session.RequireReal(); }
            catch (Ps5Exception error) { await _shell.Show(T("Enviar payload"), error.Message, T("Percebi")); return; }
            if (SendsFile) await SendFile(_file, PortElfldr.IsChecked == true ? Ports.Elfldr : PortLoader.IsChecked == true ? Ports.ExploitLoader : 0);
            else await SendUri(Address.Text.Trim());
        }

        /// <summary>chosenPort 0 = automático.</summary>
        async Task SendFile(string path, int chosenPort)
        {
            var session = _shell.Session;
            var name = Path.GetFileName(path);
            var port = 0;
            var size = 0L;
            if (!await _shell.Run(T("A preparar {0}…", name), _ =>
            {
                if (!File.Exists(path)) throw new Ps5Exception(T("O ficheiro já não está onde estava. Escolhe-o de novo."));
                size = new FileInfo(path).Length;
                var open = chosenPort != 0 ? new[] { chosenPort } : Network.OpenPorts(session.Host, Ports.Payload).ToArray();
                port = Payload.ChoosePort(name, Payload.IsElf(path), open);
            })) return;
            if (!await Confirm(name, $"{path}\n{Ui.Size(size)} · {PortText(port)}")) return;
            await _shell.Run(T("A enviar {0}…", name), report => { Installer.SendFile(session, path, port, report); session.RescanAfterChange(report); }, T("Payload enviado."), true);
        }

        async Task SendUri(string uri)
        {
            var name = uri.Substring(uri.LastIndexOf('/') + 1);
            if (!await Confirm(name.Length > 0 ? name : uri, $"{uri}\n{PortText(Ports.Elfldr)}")) return;
            await _shell.Run(T("A pedir à PS5 que carregue o payload…"), report => { Installer.SendUri(_shell.Session, uri, report); _shell.Session.RescanAfterChange(report); }, T("Pedido enviado."));
        }

        static string PortText(int port) => T("porta {0} ({1})", port, Ports.Name(port));

        Task<bool> Confirm(string name, string details) => _shell.Confirm(T("Enviar {0}?", name),
            T("Segue para a PS5 em {0}. Confirma que serve para o firmware da tua consola: um payload errado pode bloqueá-la.", _shell.Session.Host), T("Enviar"), details);
    }
}
