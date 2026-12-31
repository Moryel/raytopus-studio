using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace RaytopusStudio.Core;

// paketli bir programın içinden açılan kopya başlangıç kaydını yazamıyor, kullanıcının açtığı onun yerine geçer
public sealed class SingleInstance : IDisposable
{
    // eski ad bilerek duruyor: 1.0.1 açıkken yenisi de açılırsa ikisi aynı cihaza yazmasın
    public const string AppName = @"Local\PrizmaStudio";

    readonly Mutex _mutex;
    readonly EventWaitHandle _show, _quit;
    readonly EventWaitHandle? _inside;
    readonly ManualResetEvent _stop = new(false);
    readonly Thread _listener;

    // null: başka kopya açık, süreç kapanmalı
    // onShow ve onQuit kendi iş parçacıklarından çağrılır
    public static SingleInstance? Claim(Action onShow, Action onQuit, bool show, bool wait, bool inside, string name = AppName, int waitMs = 20000)
    {
        Mutex mutex;
        bool first;
        try { mutex = new Mutex(true, name + ".Instance", out first); }
        catch (UnauthorizedAccessException)
        {
            // açık olan yönetici yetkisiyle çalışıyor, ona ulaşılamaz
            Diagnostics.Log.Warn("App", "Raytopus is already running as administrator; closing the second copy");
            return null;
        }
        // kilidin varlığı yetmez, sahibi az önce kapanmış olabilir
        bool Take(int ms)
        {
            try { return mutex.WaitOne(ms); }
            catch (AbandonedMutexException) { return true; }
        }
        // yerini başka kopya aldıysa beklemeyi bırakır
        bool TakeOver()
        {
            long end = Environment.TickCount64 + waitMs;
            while (Environment.TickCount64 < end)
            {
                if (Take(100)) return true;
                if (!InsideExists(name)) return Take(0);
            }
            return false;
        }
        if (first || Take(0) || wait && Take(waitMs) || !inside && InsideExists(name) && Signal(name + ".Quit") && TakeOver())
            return new SingleInstance(mutex, name, inside, onShow, onQuit);

        mutex.Dispose();
        if (show)
        {
            AllowSetForegroundWindow(-1); // açık kopya kendini öne alabilsin
            Signal(name + ".Show");
        }
        return null;
    }

    public static bool QuitRunning(string name = AppName, int waitMs = 15000)
    {
        Mutex? running;
        try { if (!Mutex.TryOpenExisting(name + ".Instance", out running)) return true; }
        catch (UnauthorizedAccessException) { return false; } // yönetici yetkisiyle açılmış
        using (running)
        {
            Signal(name + ".Quit");
            try
            {
                if (!running.WaitOne(waitMs)) return false;
                running.ReleaseMutex();
            }
            catch (AbandonedMutexException) { running.ReleaseMutex(); }
            return true;
        }
    }

    // kilidini bırakan süreç bir süre daha yaşayabiliyor, donmuş olan hiç kapanmıyor; ikisi de dosyaları kilitli tutar
    // önce en eskisi: fan bekçisi onun kapandığını görünce fanı karta bırakıp kendisi çıkar
    public static bool EndCopies(string exe, int waitMs = 10_000)
    {
        var copies = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).Where(p => p.Id != Environment.ProcessId && Runs(p, exe)).OrderBy(Started).ToList();
        try
        {
            foreach (var p in copies)
            {
                if (p.WaitForExit(waitMs)) continue;
                Diagnostics.Log.Warn("App", $"Copy {p.Id} did not close, ending it");
                try { p.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
                if (!p.WaitForExit(5000)) return false;
            }
            return true;
        }
        catch (Win32Exception) { return false; }
        finally { foreach (var p in copies) p.Dispose(); }
    }

    static bool Runs(Process p, string exe)
    {
        try { return string.Equals(p.MainModule?.FileName, Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { return false; }
    }

    static DateTime Started(Process p)
    {
        try { return p.StartTime; }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { return DateTime.MaxValue; }
    }

    static bool InsideExists(string name)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name + ".Inside", out var inside)) return false;
            inside.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return false; }
    }

    static bool Signal(string name)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name, out var ev)) return false;
            using (ev) return ev.Set();
        }
        catch { return false; }
    }

    SingleInstance(Mutex mutex, string name, bool inside, Action onShow, Action onQuit)
    {
        _mutex = mutex;
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show");
        _quit = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Quit");
        if (inside) _inside = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Inside");
        _listener = new Thread(() =>
        {
            var signals = new WaitHandle[] { _stop, _show, _quit };
            while (true)
            {
                int which = WaitHandle.WaitAny(signals);
                if (which == 0) return;
                try { if (which == 1) onShow(); else onQuit(); }
                catch (Exception ex) { Diagnostics.Log.Error("App", "Could not carry out the other copy's request", ex); }
            }
        }) { IsBackground = true, Name = "Single instance" };
        _listener.Start();
    }

    // kilidi alan iş parçacığından çağrılmalı
    public void Dispose()
    {
        _stop.Set();
        if (Thread.CurrentThread != _listener) _listener.Join(2000);
        _show.Dispose();
        _quit.Dispose();
        _inside?.Dispose();
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        _mutex.Dispose();
    }

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);
}
