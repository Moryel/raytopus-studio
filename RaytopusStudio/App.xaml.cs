using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Diagnostics;

namespace RaytopusStudio;

public partial class App : Application
{
    const string QuitArg = "--quit";
    public const string WaitArg = "--wait-previous";

    SingleInstance? _instance;

    void Slider_Loaded(object sender, RoutedEventArgs e)
    {
        var s = (Slider)sender;
        s.LargeChange = (s.Maximum - s.Minimum) / 20;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // iki kopya aynı cihaza yazarsa ışıklar titriyor
        bool tool = e.Args.Any(a => a is "--screenshot" or "--demo" or "--smoke");
        bool tray = e.Args.Contains(Autostart.TrayArg) && !tool;
        if (e.Args.Contains(QuitArg) && !tool)
        {
            Environment.Exit(SingleInstance.QuitRunning() ? 0 : 1);
            return;
        }
        if (tool)
        {
            AppSettings.ReadOnly = true;
            Log.Folder = Path.Combine(AppPaths.Logs, "arac");
        }
        else
        {
            _instance = SingleInstance.Claim(
                onShow: () =>
                {
                    Log.Info("App", "Raytopus was opened again while running; the second copy closed and the open window was brought to the front");
                    OnWindow(w => w.ShowFromTray());
                },
                onQuit: () => OnWindow(w => w.ExitApp()),
                show: !tray, wait: e.Args.Contains(CrashGuard.AfterCrashArg) || e.Args.Contains(WaitArg), inside: AppPaths.IsVirtualized);
            if (_instance == null)
            {
                Environment.Exit(0);
                return;
            }
            AppPaths.MoveOldData();
        }
        int lang = Array.IndexOf(e.Args, "--lang");
        Core.Language.Set(tool && lang >= 0 && lang + 1 < e.Args.Length ? e.Args[lang + 1] : Core.Language.Saved(AppPaths.Settings));

        DispatcherUnhandledException += (_, ev) =>
        {
            Log.Error("UI", "Unhandled error", ev.Exception);
            ev.Handled = true;
        };
        if (!tool) CrashGuard.Install();
        TaskScheduler.UnobservedTaskException += (_, ev) =>
        {
            Log.Error("Task", "Unobserved task error", ev.Exception);
            ev.SetObserved();
        };
        Log.Info("App", $"Raytopus started · {Environment.ProcessPath} · Windows {Environment.OSVersion.Version} · administrator: {Core.Cooling.AsusBiosCooling.IsElevated()} · data: {AppPaths.Data}" +
                             (AppPaths.IsVirtualized ? " · opened from inside another program" : ""));

        try
        {
            base.OnStartup(e);

            var w = new MainWindow();
            MainWindow = w;
            if (tray)
            {
                Log.Info("App", e.Args.Contains(CrashGuard.AfterCrashArg) ? "Started in the tray (after a crash)" : "Started in the tray");
                w.StartRuntime();
            }
            else w.Show();
        }
        catch (Exception ex)
        {
            Log.Error("App", "Could not start", ex);
            if (!tool)
            {
                CrashGuard.RunLastAct();
                CrashGuard.TryRestart();
            }
            Environment.Exit(1);
        }
    }

    void OnWindow(Action<MainWindow> action) => Dispatcher.BeginInvoke(() => { if (MainWindow is MainWindow w) action(w); });

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("App", "Raytopus closed");
        base.OnExit(e);
    }
}
