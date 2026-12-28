using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SidsPS5.Core;

namespace SidsPS5.Tests
{
    /// <summary>
    /// Grava cada ecrã em PNG, com os dados de exemplo, na janela normal e na mínima:
    /// sidsPS5.Tests.exe --screens pasta [idioma] [cache.json]
    /// </summary>
    static class Screens
    {
        public static void Save(string folder, string language, string cache) => UiThread.Run(() =>
        {
            Directory.CreateDirectory(folder);
            var data = Path.Combine(Path.GetTempPath(), "sidsps5-tests", Path.GetRandomFileName());
            Directory.CreateDirectory(data);
            if (cache != null) File.Copy(cache, Path.Combine(data, "cache.json"));
            new Store(data).UpdateConfig(c => c.Language = language);
            var shell = new Shell(new Session(data)) { Offline = true, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
            shell.Show();
            foreach (var small in new[] { false, true })
            {
                if (small) { shell.Width = shell.MinWidth; shell.Height = shell.MinHeight; }
                shell.Session.StopDemo();
                void Shot(string name) => Capture(shell, Path.Combine(folder, name + (small ? "-min" : "") + ".png"));
                shell.Go(Page.Home);
                Shot("0-start");
                shell.Session.StartDemo();
                foreach (Page page in Enum.GetValues(typeof(Page)))
                {
                    shell.Go(page);
                    Shot($"{(int)page + 1}-{page.ToString().ToLowerInvariant()}");
                }
                shell.Go(Page.Tools, "nexhen");
                Shot("7-tool");
                _ = shell.Confirm("nexHEN?", "192.168.1.50", "OK", "nexHEN-PS5.elf");
                Shot("8-confirm");
                shell.CloseDialog(Choice.No);
            }
            shell.Close();
            SaveFiles(folder, data);
            Directory.Delete(data, true);
        });

        /// <summary>O ecrã Ficheiros precisa de uma consola: usa a simulada, com nomes de exemplo.</summary>
        static void SaveFiles(string folder, string data)
        {
            using (var ps5 = new FakePs5(Path.Combine(data, "ps5")))
            {
                foreach (var name in new[] { "homebrew", "itemzflow", "nexHEN", "payloads", "pkgs" }) Directory.CreateDirectory(Path.Combine(ps5.Root, "data", name));
                foreach (var (name, size) in new[] { ("autoload.txt", 312), ("ftpsrv-ps5.elf", 214000), ("Itemzflow_v1.14.pkg", 3200000), ("notas.txt", 1840) }) ps5.Put("/data/" + name, new byte[size]);
                var session = new Session(data);
                session.Store.UpdateConfig(c => { c.Ps5Ip = "127.0.0.1"; c.Ps5FtpPort = ps5.FtpPort; });
                var shell = new Shell(session) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
                shell.Offline = true;
                shell.Show();
                shell.Offline = false;
                shell.Go(Page.Files);
                shell.Offline = true;
                var list = (ListBox)((FrameworkElement)shell.Content1.Content).FindName("Files");
                Wait(shell, () => list.Items.Count > 0);
                foreach (var small in new[] { false, true })
                {
                    if (small) { shell.Width = shell.MinWidth; shell.Height = shell.MinHeight; }
                    void Shot(string name) => Capture(shell, Path.Combine(folder, name + (small ? "-min" : "") + ".png"));
                    list.UnselectAll();
                    Shot("9-files");
                    list.SelectedItem = list.Items.Cast<object>().First(i => i.ToString().EndsWith(".elf"));
                    Shot("10-files-selected");
                    _ = shell.Ask(Lang.T("Mudar o nome"), "/data/ftpsrv-ps5.elf", "ftpsrv-ps5.elf", Lang.T("Mudar"), RemotePath.NameProblem);
                    Shot("11-name");
                    shell.CloseDialog(Choice.No);
                }
                shell.Close();
            }
        }

        static void Wait(Shell shell, Func<bool> condition)
        {
            var limit = DateTime.Now.AddSeconds(20);
            while (!condition() && DateTime.Now < limit) { shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); System.Threading.Thread.Sleep(20); }
        }

        static void Capture(Shell shell, string file)
        {
            shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var root = (FrameworkElement)shell.Content;
            var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var background = new DrawingVisual();
            using (var context = background.RenderOpen()) context.DrawRectangle(shell.Background, null, new Rect(root.RenderSize));
            bitmap.Render(background);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(file)) encoder.Save(stream);
        }
    }
}
