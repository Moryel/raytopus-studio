using System.Diagnostics;
using RaytopusStudio.Core.Timing;

namespace RaytopusStudio.Core.Native;

// yalnızca son kare tutulur; hata olunca kanal kapanır, artan aralıklarla yeniden açılır
// boştayken kanal kapalı, üretici programı cihazı kullanabilir
public sealed class NativeWorker
{
    readonly Func<LightDriver> _open;
    readonly Action<string?> _status;
    readonly Action? _batteryRead;
    readonly Action<string?>? _noticed;
    NativeWorker? _previous;
    readonly AutoResetEvent _signal = new(false);   // yeni kare ya da istek
    readonly AutoResetEvent _control = new(false);  // yalnızca istek, hata sonrası beklemeyi keser
    readonly object _lock = new();
    readonly Thread _thread;

    Rgb[]? _latest;
    bool _drive, _restore, _reopen;
    double _intervalMs = 1000.0 / 30;
    ExitBehavior _exit = ExitBehavior.Keep;
    volatile bool _stop;
    volatile Rgb[]? _sent;
    volatile BatteryReading? _battery;
    long _frames, _reopens;

    public long Frames => Interlocked.Read(ref _frames);
    // 1: hiç kopmadı
    public long Opens => Interlocked.Read(ref _reopens);
    public bool IsAlive => _thread.IsAlive;
    public BatteryReading? Battery => _battery;

    // olaylar gönderici iş parçacığından gelir
    // previous: kanalı o bırakmadan açılmaz
    public NativeWorker(string name, Func<LightDriver> open, Action<string?> status, NativeWorker? previous = null, Action? batteryRead = null, Action<string?>? noticed = null)
    {
        _open = open;
        _status = status;
        _batteryRead = batteryRead;
        _noticed = noticed;
        _previous = previous;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Light · " + name };
        _thread.Start();
    }

    public void Drive(int fps)
    {
        double ms = 1000.0 / Math.Max(1, fps);
        lock (_lock)
        {
            if (_drive && _intervalMs == ms) return;
            _drive = true;
            _intervalMs = ms;
        }
        Wake();
    }

    // restore: önce kendi moduna döndür
    public void Idle(bool restore)
    {
        lock (_lock)
        {
            if (!_drive) return;
            _drive = false;
            _restore = restore;
            _latest = null;
        }
        Wake();
    }

    public void Submit(Rgb[] frame)
    {
        lock (_lock)
        {
            if (!_drive || ReferenceEquals(_latest, frame)) return;
            _latest = frame;
        }
        _signal.Set();
    }

    public void Reopen()
    {
        lock (_lock) _reopen = true;
        Wake();
    }

    // uykuya geçerken karartma
    public bool Flush(Rgb[] frame, int timeoutMs)
    {
        lock (_lock) { if (!_drive) return true; }
        Submit(frame);
        long start = Stopwatch.GetTimestamp();
        while (!ReferenceEquals(_sent, frame))
        {
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= timeoutMs) return false;
            PreciseTimer.Sleep(2);
        }
        return true;
    }

    public void Stop(ExitBehavior exit)
    {
        lock (_lock) _exit = exit;
        _stop = true;
        Wake();
    }

    public bool Join(int timeoutMs) => _thread.Join(timeoutMs);

    void Wake()
    {
        _control.Set();
        _signal.Set();
    }

    void Loop()
    {
        _previous?.Join(3000);
        _previous = null; // eski göndericiler zincir hâlinde bellekte kalmasın
        using var timer = new PreciseTimer();
        LightDriver? drv = null;
        long sentAt = 0;
        int fails = 0;
        bool reported = false;
        double wait = 0;

        void Close()
        {
            var d = drv;
            drv = null;
            _sent = null;
            try { d?.Dispose(); } catch { }
        }

        void Know(BatteryReading? battery)
        {
            if (Equals(_battery, battery)) return;
            _battery = battery;
            _batteryRead?.Invoke();
        }

        string? told = null;
        void Tell(string? notice)
        {
            if (told == notice) return;
            told = notice;
            _noticed?.Invoke(notice);
        }

        while (true)
        {
            if (wait > 0) timer.Wait(wait, _signal);
            if (_stop) break;
            Rgb[]? frame;
            bool drive, restore, reopen;
            double interval;
            lock (_lock)
            {
                (frame, drive, restore, reopen, interval) = (_latest, _drive, _restore, _reopen, _intervalMs);
                _reopen = _restore = false;
            }
            try
            {
                if (!drive)
                {
                    if (drv != null && restore) drv.Restore();
                    Close();
                    Know(null);
                    Tell(null);
                    fails = 0;
                    if (reported) { reported = false; _status(null); }
                    wait = double.PositiveInfinity;
                    continue;
                }
                if (reopen) Close();
                if (frame == null) { wait = double.PositiveInfinity; continue; }

                bool same = false;
                if (drv != null && _sent is { } last)
                {
                    same = ReferenceEquals(last, frame) || frame.AsSpan().SequenceEqual(last);
                    if (same) _sent = frame; // aynı renkler zaten cihazda, karartmayı bekleyen boşuna beklemesin
                    double due = same ? drv.KeepAliveSeconds * 1000 : Math.Max(interval, 1000.0 / drv.MaxFps);
                    double left = due - Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds;
                    if (left > 0.5) { wait = left; continue; }
                }

                if (drv == null)
                {
                    drv = _open();
                    Interlocked.Increment(ref _reopens);
                    drv.Begin();
                    drv.Send(frame, full: true);
                }
                else if (same) drv.KeepAlive(frame);
                else drv.Send(frame, full: false);

                sentAt = Stopwatch.GetTimestamp();
                _sent = frame;
                Interlocked.Increment(ref _frames);
                Know(drv.Battery);
                Tell(drv.Notice);
                fails = 0;
                if (reported) { reported = false; _status(null); }
                wait = drv.KeepAliveSeconds * 1000;
            }
            catch (Exception ex)
            {
                Close();
                fails++;
                // tek seferlik aksama sessizce toparlanır
                if (fails == 2) { reported = true; _status(ex.Message); }
                timer.Wait(RetryDelayMs(fails), _control);
                wait = 0.01;
            }
        }

        try
        {
            ExitBehavior exit;
            lock (_lock) exit = _exit;
            if (drv != null && _sent is { } last)
            {
                if (exit == ExitBehavior.Off) drv.Send(new Rgb[last.Length], full: true);
                else if (exit == ExitBehavior.Restore) drv.Restore();
            }
        }
        catch { /* cihaz zaten yok */ }
        Close();
    }

    // 0,2 sn'den başlar, 5 sn'de sabitlenir
    public static double RetryDelayMs(int fails) => Math.Min(5000, 200 * Math.Pow(2, Math.Clamp(fails - 1, 0, 10)));
}