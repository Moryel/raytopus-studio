using System.IO;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Native;

sealed class SahteRapor : IReportPort
{
    readonly Queue<byte[]> _in = new();
    public readonly List<byte[]> Sent = new();
    public Func<byte[], IEnumerable<byte[]>>? Answer;
    public bool Broken, Disposed;

    public void Write(ReadOnlySpan<byte> data, int reportLength)
    {
        if (Broken) throw new IOException("sahte: cihaz çıkarıldı");
        if (data.Length > reportLength) throw new ArgumentException($"rapor taşıyor: {data.Length} > {reportLength}");
        var b = new byte[reportLength];
        data.CopyTo(b);
        Sent.Add(b);
        if (Answer != null) foreach (var a in Answer(b)) _in.Enqueue(a);
    }

    public byte[]? Read(int reportLength, int timeoutMs) => _in.TryDequeue(out var r) ? r : null;
    public void Drain(int max = 64) => _in.Clear();
    public void Dispose() => Disposed = true;

    public List<byte[]> Take() { var l = Sent.ToList(); Sent.Clear(); return l; }
}

sealed class SahteOzellik : IFeaturePort
{
    static int _count;
    public string Path { get; } = "sahte-ozellik-" + Interlocked.Increment(ref _count);
    public int Length => 91;
    public readonly List<byte[]> Sent = new();
    public byte Brightness = 200, Current = 200;
    public bool IgnoresTemporary;
    public int BusyFor;
    // 2 tamam, 5 desteklenmiyor
    public byte Status = 2;
    public int FailNext;
    public bool Disposed;
    // yalnızca bu işlem kimliğine cevap verir
    public byte? OnlyId;
    // ışık karesini tanımaz
    public bool RefusesFrames;

    public bool Set(byte[] buf)
    {
        if (FailNext > 0) { FailNext--; return false; }
        Sent.Add((byte[])buf.Clone());
        if (buf[7] == 0x0F && buf[8] == 0x04)
        {
            if (buf[9] == 1) Brightness = Current = buf[11];
            else if (!IgnoresTemporary) Current = buf[11];
        }
        return true;
    }

    public byte[]? Get(byte reportId)
    {
        // son komutun aynısını tamam durumuyla geri verir
        var r = (byte[])Sent[^1].Clone();
        r[1] = BusyFor > 0 ? (byte)1 : OnlyId is { } id && r[2] != id || RefusesFrames && (r[7], r[8]) is (0x0F, 0x02) or (0x03, 0x0A) ? (byte)5 : Status;
        if (BusyFor > 0) BusyFor--;
        if ((r[7], r[8]) is (0x0F, 0x84) or (0x03, 0x83)) r[11] = r[9] == 1 ? Brightness : Current;
        return r;
    }

    public void Dispose() => Disposed = true;
    public List<byte[]> Take() { var l = Sent.ToList(); Sent.Clear(); return l; }
}

// sürücü kapanıp açılsa da cihaz aynı kalır
sealed class SahteCihaz
{
    readonly object _lock = new();
    readonly List<(double Ms, Rgb[] Frame, bool Full)> _sends = new();
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    int _open, _opens, _begins, _keepAlives, _restores, _overlaps, _sendCount;

    public readonly string Path;
    public readonly int Leds;
    public volatile bool Unplugged;
    public volatile int SendMs;
    public volatile string? Notice;
    public bool KeepOnlyLast;
    public double KeepAliveSeconds = 60;
    public int MaxFps = 30;

    public SahteCihaz(string path, int leds) { Path = path; Leds = leds; }

    public int Opens => Volatile.Read(ref _opens);
    public int Begins => Volatile.Read(ref _begins);
    public int KeepAlives => Volatile.Read(ref _keepAlives);
    public int Restores => Volatile.Read(ref _restores);
    public int SendCount => Volatile.Read(ref _sendCount);
    // kanal öncekisi kapanmadan açıldı
    public int Overlaps => Volatile.Read(ref _overlaps);
    public bool IsOpen => Volatile.Read(ref _open) > 0;
    public List<(double Ms, Rgb[] Frame, bool Full)> Sends { get { lock (_lock) return _sends.ToList(); } }
    public Rgb[]? Shown { get { lock (_lock) return _sends.Count == 0 ? null : _sends[^1].Frame; } }
    public void Clear() { lock (_lock) _sends.Clear(); }

    public LightDriver Open()
    {
        if (Unplugged) throw new IOException("sahte: cihaz yok");
        if (Interlocked.Increment(ref _open) > 1) Interlocked.Increment(ref _overlaps);
        Interlocked.Increment(ref _opens);
        return new Driver(this);
    }

    public NativeCandidate Candidate(string name, string vendor = "Razer", DeviceType type = DeviceType.Mouse) =>
        new(Path, sizes => Describe(name, vendor, type, sizes), _ => Open());

    RgbDevice Describe(string name, string vendor, DeviceType type, IReadOnlyDictionary<string, int>? sizes)
    {
        int n = sizes != null && sizes.TryGetValue("Kanal", out int s) ? s : Leds;
        var d = new RgbDevice
        {
            Backend = DeviceBackend.Native, BackendId = Path, Location = Path, Name = name, Vendor = vendor, Type = type, ColorCount = n,
            Zones = { new RgbZone { Name = "Kanal", Type = 1, LedCount = n, LedsMin = 0, LedsMax = 300 } },
            Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor, ColorMode = RgbMode.ColorsPerLed } },
        };
        d.BuildLayout();
        d.SaveBase();
        return d;
    }

    sealed class Driver : LightDriver
    {
        readonly SahteCihaz _c;
        bool _closed;
        public Driver(SahteCihaz c) => _c = c;
        public override double KeepAliveSeconds => _c.KeepAliveSeconds;
        public override int MaxFps => _c.MaxFps;
        public override string? Notice => _c.Notice;

        void Check()
        {
            if (_closed) throw new ObjectDisposedException("sahte sürücü");
            if (_c.SendMs > 0) Thread.Sleep(_c.SendMs);
            if (_c.Unplugged) throw new IOException("sahte: cihaz çıkarıldı");
        }

        public override void Begin() { Check(); Interlocked.Increment(ref _c._begins); }

        public override void Send(ReadOnlySpan<Rgb> frame, bool full)
        {
            Check();
            Interlocked.Increment(ref _c._sendCount);
            lock (_c._lock)
            {
                if (_c.KeepOnlyLast) _c._sends.Clear();
                _c._sends.Add((_c._clock.Elapsed.TotalMilliseconds, frame.ToArray(), full));
            }
        }

        public override void KeepAlive(ReadOnlySpan<Rgb> frame) { Check(); Interlocked.Increment(ref _c._keepAlives); }
        public override void Restore() { Check(); Interlocked.Increment(ref _c._restores); }

        public override void Dispose()
        {
            if (_closed) return;
            _closed = true;
            Interlocked.Decrement(ref _c._open);
        }
    }
}

static class Bekle
{
    public static bool Until(Func<bool> done, int timeoutMs)
    {
        long end = Environment.TickCount64 + timeoutMs;
        while (!done())
        {
            if (Environment.TickCount64 > end) return done();
            Thread.Sleep(5);
        }
        return true;
    }

    public static async Task<bool> UntilAsync(Func<bool> done, int timeoutMs)
    {
        long end = Environment.TickCount64 + timeoutMs;
        while (!done())
        {
            if (Environment.TickCount64 > end) return done();
            await Task.Delay(10);
        }
        return true;
    }

    public static Rgb[] Solid(int n, byte r, byte g, byte b) => Enumerable.Repeat(new Rgb(r, g, b), n).ToArray();
}
