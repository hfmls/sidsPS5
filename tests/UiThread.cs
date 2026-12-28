using System;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace SidsPS5.Tests
{
    /// <summary>
    /// A thread das janelas nos testes. Usa outro ambiente de trabalho do Windows: nada aparece no ecrã
    /// nem fica com o teclado de quem está a usar o PC.
    /// </summary>
    static class UiThread
    {
        static readonly TaskCompletionSource<Dispatcher> Ready = new TaskCompletionSource<Dispatcher>();
        static readonly NativeStart Main = Start;
        static Exception _crash;

        /// <summary>Corre a ação, espera que o ecrã assente e deixa passar para o teste qualquer erro da interface.</summary>
        public static void Run(Action action)
        {
            // Uma thread do .NET já nasce com uma janela do COM e o Windows não a deixa mudar de ambiente de trabalho.
            if (!Ready.Task.IsCompleted) CreateThread(IntPtr.Zero, UIntPtr.Zero, Main, IntPtr.Zero, 0, out _);
            Exception error = null;
            Ready.Task.Result.Invoke(() =>
            {
                try { action(); }
                catch (Exception e) { error = e; }
            });
            Ready.Task.Result.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            error = error ?? Interlocked.Exchange(ref _crash, null);
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        }

        static uint Start(IntPtr _)
        {
            const uint GenericAll = 0x10000000;
            try
            {
                if (!SetThreadDesktop(CreateDesktop("sidsPS5-tests", IntPtr.Zero, IntPtr.Zero, 0, GenericAll, IntPtr.Zero))) throw new Win32Exception();
                Thread.CurrentThread.SetApartmentState(ApartmentState.STA);
                Thread.CurrentThread.IsBackground = true;
                var app = new App();
                app.InitializeComponent();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Dispatcher.CurrentDispatcher.UnhandledException += (sender, e) => { _crash = e.Exception; e.Handled = true; };
                Ready.SetResult(Dispatcher.CurrentDispatcher);
            }
            catch (Exception e) { Ready.SetException(e); return 1; }
            Dispatcher.Run();
            return 0;
        }

        delegate uint NativeStart(IntPtr parameter);
        [DllImport("kernel32.dll")] static extern IntPtr CreateThread(IntPtr security, UIntPtr stack, NativeStart start, IntPtr parameter, uint flags, out uint id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SetThreadDesktop(IntPtr desktop);
    }
}
