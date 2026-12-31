using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace RaytopusStudio.Core.Diagnostics;

// 10 dakikada en çok 3 kez
public static class CrashGuard
{
    public const string AfterCrashArg = "--after-crash";
    public const int MaxRestarts = 3;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    static int _restarted;

    static string StampFile => Path.Combine(AppPaths.Data, "cokmeler.txt");

    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
        {
            Log.Error("App", ev.IsTerminating ? "Fatal error" : "Unhandled error", ev.ExceptionObject as Exception);
            if (!ev.IsTerminating) return;
            RunLastAct();
            TryRestart();
        };
        // .NET'in yakalayamadığı çökmeler; Windows en az 60 sn çalışmış olmasını istiyor
        try { RegisterApplicationRestart(Autostart.TrayArg, 0); } catch { }
    }

    public static Action? LastAct { get; set; }

    // çöken iş parçacığı kilidi tutuyor olabilir: ayrı iş parçacığında, süreli
    public static bool RunLastAct(int timeoutMs = 2000)
    {
        if (LastAct is not { } act) return true;
        bool done = false;
        var t = new Thread(() =>
        {
            try { act(); done = true; }
            catch (Exception ex) { Log.Error("App", "The last task before closing failed", ex); }
        }) { IsBackground = true, Name = "Last act" };
        t.Start();
        if (t.Join(timeoutMs)) return done;
        Log.Warn("App", "The last task before closing did not finish in time: if Raytopus has the graphics card fan, the guard process will hand it back");
        return false;
    }

    public static bool TryRestart()
    {
        if (Interlocked.Exchange(ref _restarted, 1) == 1) return false;
        try
        {
            if (!Allow(StampFile, DateTime.UtcNow))
            {
                Log.Warn("App", $"Crashed {MaxRestarts} times in the last {Window.TotalMinutes:0} minutes; not restarting");
                return false;
            }
            if (Environment.ProcessPath is not { } exe) return false;
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            psi.ArgumentList.Add(Autostart.TrayArg);
            psi.ArgumentList.Add(AfterCrashArg);
            var args = Environment.GetCommandLineArgs();
            int d = Array.IndexOf(args, "--data");
            if (d >= 0 && d + 1 < args.Length) { psi.ArgumentList.Add("--data"); psi.ArgumentList.Add(args[d + 1]); }
            Process.Start(psi);
            Log.Info("App", "Restarting Raytopus");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("App", "Could not restart", ex);
            return false;
        }
    }

    public static bool Allow(string stampFile, DateTime utcNow)
    {
        var recent = new List<DateTime>();
        try
        {
            if (File.Exists(stampFile))
                foreach (var line in File.ReadAllLines(stampFile))
                    if (DateTime.TryParse(line, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) && utcNow - t < Window && t <= utcNow)
                        recent.Add(t);
        }
        catch { }
        bool ok = recent.Count < MaxRestarts;
        recent.Add(utcNow);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stampFile)!);
            File.WriteAllLines(stampFile, recent.Select(t => t.ToString("O", CultureInfo.InvariantCulture)));
        }
        catch { }
        return ok;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int RegisterApplicationRestart(string? commandLine, int flags);
}
