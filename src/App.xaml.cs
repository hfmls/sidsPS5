using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SidsPS5.Core;
using static SidsPS5.Core.Lang;

namespace SidsPS5
{
    public partial class App : Application
    {
        const int MaxErrors = 20;
        Mutex _single;
        int _errors;

        /// <summary>A opção --data &lt;pasta&gt; usa outra pasta de dados.</summary>
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            // A interface não precisa da placa gráfica: sem ela, a app gasta menos memória.
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            Lang.Use("");

            var data = Path.GetFullPath(Option(e.Args, "--data") ?? Store.DefaultFolder());
            DispatcherUnhandledException += (_, args) => OnError(data, args);

            _single = new Mutex(true, "sidsPS5-" + data.ToLowerInvariant().GetHashCode(), out var first);
            if (!first) { ShowRunning(); Shutdown(); return; }

            var window = new Shell(new Session(data));
            MainWindow = window;
            var store = window.Session.Store;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            timer.Tick += (_, __) =>
            {
                if (MainWindow is Shell active && active.Idle && !active.DialogLayer.IsVisible &&
                    !store.Updates.Checking && store.Updates.Due(store)) CheckApp(store);
            };
            Exit += (_, __) => { timer.Stop(); store.Updates.Stop(); };
            var showNews = store.FirstLaunchAfterUpdate();
            window.Show();
            if (showNews)
                window.Toast("sidsPS5 " + AppUpdates.Current.ToString(3) + " · " + AppUpdates.News, Tone.Neutral);
            timer.Start();
            if (store.Updates.Due(store)) CheckApp(store);
        }

        async void CheckApp(Store store)
        {
            var task = Task.Run(() => store.Updates.Check(store, true, (_, __) => { }));
            while (!task.IsCompleted)
            {
                if (MainWindow is Shell view && view.Current == Page.Settings && view.IsLoaded) view.RefreshView();
                await Task.WhenAny(task, Task.Delay(750));
            }
            await task;
            // Uma mudança de idioma pode ter recriado a janela entretanto.
            if (MainWindow is Shell active && active.IsLoaded)
            {
                if (active.Current == Page.Settings) active.RefreshView();
                if (store.Updates.Installed != null) active.Toast(store.Updates.Message, Tone.Ok);
            }
        }

        /// <summary>Com a janela aberta, um erro inesperado só dá um aviso. Se não abriu, ou se o erro se repete sem fim, a app diz porquê e fecha.</summary>
        void OnError(string data, DispatcherUnhandledExceptionEventArgs args)
        {
            args.Handled = true;
            if (++_errors <= MaxErrors) Store.Log(data, args.Exception);
            if (_errors < MaxErrors && MainWindow is Shell shell && shell.IsLoaded)
            {
                shell.Toast(T("Algo falhou. O detalhe ficou em app.log, na pasta de dados."), Tone.Bad);
                return;
            }
            MessageBox.Show(T("A app teve de fechar.") + "\n\n" + args.Exception.GetBaseException().Message + "\n\n" + T("O detalhe ficou em {0}.", Path.Combine(data, "app.log")),
                "sidsPS5", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }

        static string Option(string[] args, string name)
        {
            var index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        static void ShowRunning()
        {
            var me = Process.GetCurrentProcess();
            // Descarregado outra vez, o ficheiro chama-se «sidsPS5 (1).exe», e o processo também.
            var other = Process.GetProcesses().FirstOrDefault(p => p.Id != me.Id && (p.ProcessName == me.ProcessName || p.ProcessName.StartsWith("sidsPS5")) && p.MainWindowHandle != IntPtr.Zero);
            if (other == null) return;
            // Só se estiver minimizada: «restaurar» uma janela maximizada encolhia-a.
            if (IsIconic(other.MainWindowHandle)) ShowWindow(other.MainWindowHandle, 9);
            SetForegroundWindow(other.MainWindowHandle);
        }

        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    }
}
