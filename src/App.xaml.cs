using System.IO;
using System.Windows;
namespace LyricSky;
public partial class App : Application
{
    private static Mutex? _mutex;
    static EventWaitHandle? _bringBack;
    static int _crashed;
    const string BringBackName = "LyricSky_BringBack";

    protected override void OnStartup(StartupEventArgs e)
    {
        // une seule fenêtre LyricSky à la fois : la relancer ramène celle qui tourne déjà (sauf au démarrage de Windows)
        _mutex = new Mutex(true, "LyricSky_SingleInstance", out bool isNew);
        if (!isNew)
        {
            if (!AppInfo.Background)
                try { using var ev = EventWaitHandle.OpenExisting(BringBackName); ev.Set(); } catch { }
            Shutdown(); return;
        }
        _bringBack = new EventWaitHandle(false, EventResetMode.AutoReset, BringBackName);

        // une erreur imprévue ne ferme pas l'appli sans rien dire : on l'écrit et on prévient
        DispatcherUnhandledException += (_, ev) => { ev.Handled = true; Crash(ev.Exception); };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Crash(ev.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ev) => ev.SetObserved();

        base.OnStartup(e);
        var w = new MainWindow();
        if (AppInfo.Background) { w.ShowActivated = false; w.WindowState = WindowState.Minimized; w.StartHidden(); }
        w.Show();
        var waiter = new Thread(() => { while (_bringBack.WaitOne()) w.Dispatcher.BeginInvoke(w.BringBack); }) { IsBackground = true, Name = "bring back" };
        waiter.Start();
    }

    static void Crash(Exception? ex)
    {
        if (Interlocked.Exchange(ref _crashed, 1) == 1) return;
        string file = Path.Combine(AppInfo.Sub("logs"), "crash.log");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} LyricSky {AppInfo.VersionText}, Windows {Environment.OSVersion.Version}\n{ex}\n\n");
        }
        catch { }
        try { MessageBox.Show(string.Format(Strings.Crash, file), Strings.CrashTitle, MessageBoxButton.OK, MessageBoxImage.Error); } catch { }
        Environment.Exit(1);
    }
}
