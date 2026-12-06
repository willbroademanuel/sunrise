using System.Windows;
using System.Windows.Threading;

namespace Sunrise;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandled;
        Views.SliderClick.Register();
        Views.Ui.CompactControls();
        if (e.Args.Length >= 2 && e.Args[0] == "--bench")
        {
            Shutdown(Services.SelfTest.Bench(e.Args[1]));
            return;
        }
        if (e.Args.Length >= 2 && e.Args[0] == "--selftest")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int fps = e.Args.Length >= 3 ? int.Parse(e.Args[2]) : 60;
            double seconds = e.Args.Length >= 4 ? double.Parse(e.Args[3], System.Globalization.CultureInfo.InvariantCulture) : 4;
            int code = await Services.SelfTest.RunAsync(e.Args[1], seconds, fps);
            Shutdown(code);
            return;
        }
        base.OnStartup(e);
        if (e.Args.Length >= 2 && e.Args[0] == "--add-sound")
        {
            // Straight to the trim dialog for an audio file (handy for testing and "Open with").
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            var host = new Window { Width = 0, Height = 0, WindowStyle = WindowStyle.None, ShowInTaskbar = false, Left = -10000 };
            host.Show();
            Views.SoundTrimDialog.Show(host, e.Args[1], Services.SoundKind.Click);
            host.Close();
            return;
        }
        if (e.Args.Length >= 2 && e.Args[0] == "--open")
        {
            // Open a recording straight in the editor (handy for testing / file associations).
            await Services.FFmpeg.InitAsync();
            var editor = new Views.EditorWindow(Model.Session.Load(e.Args[1]));
            editor.Show();
            return;
        }
        new MainWindow().Show();
    }

    static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "Sunrise - unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
