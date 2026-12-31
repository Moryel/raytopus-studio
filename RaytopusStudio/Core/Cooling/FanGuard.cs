using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using RaytopusStudio.Core.Diagnostics;

namespace RaytopusStudio.Core.Cooling;

public enum GuardState { Ready, Starting, Failed }

public interface IFanGuard
{
    // bekçi yoksa başlatır ama beklemez
    GuardState Beat();
    // false: başlatılamadı ya da süre yetmedi
    bool Prepare(int timeoutMs);
    void Rest();
}

// kart elle verilen hızı Raytopus ölse de koruyor: boru koparsa ya da susarsa bekçi fanı geri verir
public sealed class FanGuard : IFanGuard
{
    public const int RetryMs = 30_000;
    const int ConnectMs = 15_000, StuckMs = 10_000, StableMs = 60_000, MaxLosses = 3;

    readonly object _lock = new();
    Task<NamedPipeServerStream?>? _starting;
    NamedPipeServerStream? _pipe;
    Task _beat = Task.CompletedTask;
    long _beatAt, _readyAt, _retryAt;
    int _losses; // art arda kapanan bekçi

    public Action<string> Launch { get; init; } = FanGuardProcess.Launch;
    public Func<long> Clock { get; init; } = () => Environment.TickCount64;

    public GuardState Beat()
    {
        lock (_lock)
        {
            if (_starting is { IsCompleted: true } done)
            {
                _starting = null;
                _pipe = done.Result;
                if (_pipe == null) _retryAt = Clock() + RetryMs;
                else _readyAt = Clock();
            }
            if (_pipe != null)
            {
                if (Send()) return GuardState.Ready;
                Close();
                _losses = Clock() - _readyAt < StableMs ? _losses + 1 : 1;
                Log.Warn("Guard", $"The guard process has closed (time {_losses})");
                if (_losses >= MaxLosses) (_losses, _retryAt) = (0, Clock() + RetryMs);
            }
            if (_starting == null)
            {
                if (Clock() < _retryAt) return GuardState.Failed;
                _starting = Task.Run(Start);
            }
            return GuardState.Starting;
        }
    }

    public bool Prepare(int timeoutMs)
    {
        lock (_lock) _retryAt = 0; // kullanıcı istedi, bekleme yok
        for (long end = Clock() + timeoutMs; ; Thread.Sleep(20))
        {
            var state = Beat();
            if (state == GuardState.Ready) return true;
            if (state == GuardState.Failed || Clock() > end) return false;
        }
    }

    public void Rest()
    {
        lock (_lock)
        {
            // boru kapanınca bekçi kendisi çıkar
            _starting?.ContinueWith(t => t.Result?.Dispose(), TaskScheduler.Default);
            _starting = null;
            Close();
        }
    }

    void Close()
    {
        _pipe?.Dispose();
        _pipe = null;
        _beat.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted); // yarım gönderim hata sayılmasın
        _beat = Task.CompletedTask;
    }

    bool Send()
    {
        if (!_beat.IsCompleted) return Clock() - _beatAt < StuckMs; // bekçi bir süredir okumuyor
        if (!_beat.IsCompletedSuccessfully) return false;
        try
        {
            _beatAt = Clock();
            _beat = _pipe!.WriteAsync(new byte[] { 1 }, 0, 1);
            return !_beat.IsFaulted;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { return false; }
    }

    NamedPipeServerStream? Start()
    {
        NamedPipeServerStream? pipe = null;
        try
        {
            string name = $"raytopus-bekci-{Guid.NewGuid():N}";
            // aynı kullanıcı, aynı izin düzeyi
            pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 0, 4096);
            Launch(name);
            using var limit = new CancellationTokenSource(ConnectMs);
            pipe.WaitForConnectionAsync(limit.Token).GetAwaiter().GetResult();
            Log.Info("Guard", "On duty: if Raytopus closes or freezes, the graphics card fan goes back to the card");
            return pipe;
        }
        catch (Exception ex)
        {
            pipe?.Dispose();
            Log.Warn("Guard", "The guard process could not be started: " + (ex is OperationCanceledException ? "it did not connect in time" : ex.Message));
            return null;
        }
    }
}

// --fan-guard <boru>; deftere yazmaz, onu sonraki Raytopus temizler
public static class FanGuardProcess
{
    public const string Arg = "--fan-guard", Stay = "--stay";
    // Raytopus saniyede bir ses verir, yoğun işlemcide gecikebilir
    public const int SilentMs = 15_000;

    public static bool Handles(string[] args) => args.Length > 1 && args[0] == Arg;

    public static void Launch(string pipe) => Start(Arg, pipe, "--data", AppPaths.Data);

    static void Start(params string[] args)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
    }

    public static int Run(string[] args) => Run(args, SilentMs, why => GiveBack(why, CoolingSwitch.DefaultFile, sw => new NvidiaCooling(sw)));

    public static int Run(string[] args, int silentMs, Action<string> giveBack)
    {
        try
        {
            if (!args.Contains(Stay))
            {
                // Görev Yöneticisi alt süreçleri de sonlandırabiliyor: ara süreç hemen kapanınca bekçi Raytopus'un alt süreci sayılmıyor
                Start([.. args, Stay]);
                return 0;
            }
            using var beats = new NamedPipeClientStream(".", args[1], PipeDirection.In, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            beats.Connect(10_000);
            Watch(beats, silentMs, giveBack);
            return 0;
        }
        catch (Exception ex)
        {
            Log.Warn("Guard", "The guard process could not stand guard: " + ex.Message);
            return 1;
        }
    }

    // boru kapanınca döner
    public static void Watch(Stream beats, int silentMs, Action<string> giveBack)
    {
        var buffer = new byte[64];
        Task<int>? read = null;
        bool given = false;
        while (true)
        {
            read ??= beats.ReadAsync(buffer, 0, buffer.Length);
            int got;
            try
            {
                if (!read.Wait(given ? Timeout.Infinite : silentMs))
                {
                    given = true;
                    giveBack("Raytopus is not responding");
                    continue;
                }
                got = read.Result;
            }
            catch (AggregateException) { got = 0; } // boru koptu
            read = null;
            if (got > 0) { given = false; continue; }
            giveBack("Raytopus closed");
            return;
        }
    }

    // null: dosya okunamıyor
    static List<string>? Orphans(string ledger)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return CoolingSwitch.Stored(ledger).Where(c => c.Value.Active && GpuControl.IsFanKey(c.Key)).Select(c => c.Key).ToList(); }
            catch (Exception) when (attempt < 5) { Thread.Sleep(100); } // virüs tarayıcısı kilitlemiş olabilir
            catch (Exception) { return null; }
        }
    }

    // düzgün kapanışta fan zaten kartta, karta bakılmaz
    public static void GiveBack(string why, string ledger, Func<CoolingSwitch, ICoolingProvider> open, int tries = 60, int waitMs = 1000)
    {
        var fans = Orphans(ledger);
        if (fans is { Count: 0 }) return;
        Log.Warn("Guard", $"{why}: handing the graphics card fan back to the card");
        var sw = new CoolingSwitch(); // bellekte ve kapalı
        using var cards = open(sw);
        // defter okunamıyorsa bütün kartların fanı verilir
        foreach (var key in fans ?? cards.Poll().Select(c => GpuControl.FanKey(c.Name)).ToList()) sw.Keep(key, GpuControl.FanTaken);
        for (int i = 0; i < tries && sw.Any("gpu|", active: true); i++)
        {
            if (i > 0) Thread.Sleep(waitMs);
            try { cards.Poll(); }
            catch (Exception ex) { Log.Warn("Guard", "Could not read the graphics card: " + ex.Message); }
        }
        if (sw.Any("gpu|", active: true)) Log.Warn("Guard", "The graphics card fan could not be handed back; it will recover when Raytopus or the PC is restarted");
    }
}
