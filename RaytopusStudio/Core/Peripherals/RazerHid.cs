using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Peripherals;

// [0] durum [1] işlem kimliği [2-3] kalan paket [4] protokol [5] veri boyu [6] sınıf [7] komut [8-87] argümanlar [88] XOR (2-87) [89] boş
// Windows'ta başa rapor kimliği gelir, 91 bayt
public sealed class RazerHid : IDisposable
{
    public const int ReportSize = 90;

    public enum Status : byte { New = 0x00, Busy = 0x01, Ok = 0x02, Failure = 0x03, Timeout = 0x04, NotSupported = 0x05 }

    readonly IFeaturePort _ch;
    public byte TransactionId { get; }
    public string Path => _ch.Path;
    // bilinmeyen komutta NotSupported ya da Failure
    public Status LastStatus { get; private set; }

    public RazerHid(IFeaturePort ch, byte tid) { _ch = ch; TransactionId = tid; }

    // 91 baytlık özellik raporu
    public static RazerHid? Open(ushort pid, byte transactionId)
    {
        foreach (var path in HidDevice.FindPaths(0x1532, pid))
        {
            var c = HidDevice.Describe(path);
            if (c?.Feature != ReportSize + 1) continue;
            if (HidDevice.OpenFeature(path) is { } ch) return new RazerHid(ch, transactionId);
        }
        return null;
    }

    public static byte[] Build(byte tid, byte cls, byte cmd, byte size, ReadOnlySpan<byte> args)
    {
        var r = new byte[ReportSize];
        r[0] = (byte)Status.New;
        r[1] = tid;
        r[5] = size;
        r[6] = cls;
        r[7] = cmd;
        args.CopyTo(r.AsSpan(8, Math.Min(args.Length, 80)));
        r[88] = Crc(r);
        return r;
    }

    public static byte Crc(ReadOnlySpan<byte> r)
    {
        byte c = 0;
        for (int i = 2; i < 88; i++) c ^= r[i];
        return c;
    }

    // 80 bayt argüman ya da null; Synapse de aynı kanalı kullanabilir, komutu tutmayan cevap atlanır
    public (byte[]? Args, Status Status) Send(byte cls, byte cmd, byte size, ReadOnlySpan<byte> args, int attempts = 4)
    {
        var r = Exchange(cls, cmd, size, args, attempts);
        LastStatus = r.Status;
        return r;
    }

    (byte[]? Args, Status Status) Exchange(byte cls, byte cmd, byte size, ReadOnlySpan<byte> args, int attempts)
    {
        var req = Build(TransactionId, cls, cmd, size, args);
        var buf = new byte[ReportSize + 1];
        req.CopyTo(buf, 1);
        Status last = Status.Timeout;
        // ışık sürücüsü aynı kanala saniyede onlarca kare yazıyor
        lock (Native.RazerBus.LockFor(Path))
        for (int a = 0; a < attempts; a++)
        {
            if (!_ch.Set(buf)) { last = Status.Timeout; Thread.Sleep(20); continue; }
            for (int poll = 0; poll < 10; poll++)
            {
                Thread.Sleep(poll == 0 ? 8 : 15);
                var resp = _ch.Get(0);
                if (resp == null) { last = Status.Timeout; break; }
                var r = resp.AsSpan(1, ReportSize);
                if (r[6] != cls || r[7] != cmd) { last = Status.Busy; continue; }
                last = (Status)r[0];
                if (last == Status.Busy) continue;
                if (last == Status.Ok) return (r.Slice(8, 80).ToArray(), last);
                return (null, last);
            }
        }
        return (null, last);
    }

    public const byte VarStore = 0x01;

    public string? Serial()
    {
        var (a, _) = Send(0x00, 0x82, 0x16, ReadOnlySpan<byte>.Empty);
        if (a == null) return null;
        int n = Array.IndexOf(a, (byte)0, 0, 22);
        var s = System.Text.Encoding.ASCII.GetString(a, 0, n < 0 ? 22 : n).Trim();
        return s.Length > 0 ? s : null;
    }

    public string? Firmware()
    {
        var (a, _) = Send(0x00, 0x81, 0x02, ReadOnlySpan<byte>.Empty);
        return a == null ? null : $"v{a[0]}.{a[1]}";
    }

    public (int X, int Y)? GetDpi()
    {
        var (a, _) = Send(0x04, 0x85, 0x07, stackalloc byte[] { VarStore });
        if (a == null) return null;
        return ((a[1] << 8) | a[2], (a[3] << 8) | a[4]);
    }

    public Status SetDpi(int x, int y)
    {
        Span<byte> p = stackalloc byte[] { VarStore, (byte)(x >> 8), (byte)x, (byte)(y >> 8), (byte)y, 0, 0 };
        return Send(0x04, 0x05, 0x07, p).Status;
    }

    // [0] kalıcı alan [1] etkin kademe (1'den) [2] sayı, sonra kademe başına 7 bayt: numara, x (2), y (2), 0, 0

    public const int MaxStages = 5;

    // FirstNumber: cihazın ilk kademeye verdiği numara (0 ya da 1)
    public sealed record StageTable(int Active, IReadOnlyList<(int X, int Y)> Stages, int FirstNumber);

    public StageTable? GetDpiStages()
    {
        var (a, _) = Send(0x04, 0x86, 0x26, stackalloc byte[] { VarStore });
        if (a == null || a[2] is < 1 or > MaxStages) return null;
        var list = new List<(int, int)>();
        for (int i = 0, o = 3; i < a[2]; i++, o += 7) list.Add(((a[o + 1] << 8) | a[o + 2], (a[o + 3] << 8) | a[o + 4]));
        return new StageTable(Math.Clamp((int)a[1], 1, list.Count), list, a[3]);
    }

    public Status SetDpiStages(StageTable t)
    {
        Span<byte> p = stackalloc byte[3 + MaxStages * 7];
        p.Clear();
        p[0] = VarStore;
        p[1] = (byte)t.Active;
        p[2] = (byte)t.Stages.Count;
        for (int i = 0, o = 3; i < t.Stages.Count; i++, o += 7)
        {
            var (x, y) = t.Stages[i];
            p[o] = (byte)(t.FirstNumber + i);
            p[o + 1] = (byte)(x >> 8); p[o + 2] = (byte)x;
            p[o + 3] = (byte)(y >> 8); p[o + 4] = (byte)y;
        }
        return Send(0x04, 0x06, 0x26, p).Status;
    }

    // sınıf 02: [0] kalıcı alan [1] değer

    int? GetWheel(byte cmd)
    {
        var (a, _) = Send(0x02, cmd, 0x02, stackalloc byte[] { VarStore });
        return a?[1];
    }

    Status SetWheel(byte cmd, int value) => Send(0x02, cmd, 0x02, stackalloc byte[] { VarStore, (byte)value }).Status;

    // 0 kademeli, 1 serbest
    public int? GetScrollMode() => GetWheel(0x94);
    public Status SetScrollMode(int mode) => SetWheel(0x14, mode);
    public int? GetScrollAcceleration() => GetWheel(0x96);
    public Status SetScrollAcceleration(int on) => SetWheel(0x16, on);
    public int? GetSmartReel() => GetWheel(0x97);
    public Status SetSmartReel(int on) => SetWheel(0x17, on);

    // 60-900 sn
    public int? GetIdleSeconds()
    {
        var (a, _) = Send(0x07, 0x83, 0x02, ReadOnlySpan<byte>.Empty);
        return a == null ? null : (a[0] << 8) | a[1];
    }

    public Status SetIdleSeconds(int s) => Send(0x07, 0x03, 0x02, stackalloc byte[] { (byte)(s >> 8), (byte)s }).Status;

    // yüzde; cihaz 255 üzerinden tutar
    public int? GetLowBattery()
    {
        var (a, _) = Send(0x07, 0x81, 0x01, ReadOnlySpan<byte>.Empty);
        return a == null ? null : (int)Math.Round(a[0] / 255.0 * 100);
    }

    public Status SetLowBattery(int percent) => Send(0x07, 0x01, 0x01, stackalloc byte[] { (byte)(percent * 255 / 100) }).Status;

    const byte GameLed = 0x08;

    // açıkken Windows tuşu çalışmaz
    public int? GetGameMode()
    {
        var (a, _) = Send(0x03, 0x80, 0x03, stackalloc byte[] { VarStore, GameLed });
        return a?[2];
    }

    public Status SetGameMode(int on) => Send(0x03, 0x00, 0x03, stackalloc byte[] { VarStore, GameLed, (byte)on }).Status;

    // 125 / 500 / 1000 Hz
    public int? GetPollingRate()
    {
        var (a, _) = Send(0x00, 0x85, 0x01, ReadOnlySpan<byte>.Empty);
        return a == null ? null : PollingFromByte(a[0]);
    }

    public Status SetPollingRate(int hz) =>
        PollingToByte(hz) is { } b ? Send(0x00, 0x05, 0x01, stackalloc byte[] { b }).Status : Status.NotSupported;

    // 8000 Hz'e kadar
    public int? GetHyperPollingRate()
    {
        var (a, _) = Send(0x00, 0xC0, 0x01, ReadOnlySpan<byte>.Empty);
        return a == null ? null : HyperFromByte(a[1]);
    }

    // [0] hedef (0 fare, 1 alıcı) [1] hız; alıcısı olmayan cihaz ikincisini reddedebilir
    public Status SetHyperPollingRate(int hz)
    {
        if (HyperToByte(hz) is not { } b) return Status.NotSupported;
        var st = Send(0x00, 0x40, 0x02, stackalloc byte[] { 0x00, b }).Status;
        if (st == Status.Ok) Send(0x00, 0x40, 0x02, stackalloc byte[] { 0x01, b }, attempts: 1);
        return st;
    }

    public int? GetBattery()
    {
        var (a, _) = Send(0x07, 0x80, 0x02, ReadOnlySpan<byte>.Empty, attempts: 1);
        return a == null ? null : (int)Math.Round(a[1] / 255.0 * 100);
    }

    public bool? IsCharging()
    {
        var (a, _) = Send(0x07, 0x84, 0x02, ReadOnlySpan<byte>.Empty, attempts: 1);
        return a == null ? null : a[1] != 0;
    }

    public static int? PollingFromByte(byte b) => b switch { 0x01 => 1000, 0x02 => 500, 0x08 => 125, _ => null };
    public static byte? PollingToByte(int hz) => hz switch { 1000 => 0x01, 500 => 0x02, 125 => 0x08, _ => null };
    public static int? HyperFromByte(byte b) => b switch { 0x01 => 8000, 0x02 => 4000, 0x04 => 2000, 0x08 => 1000, 0x10 => 500, 0x20 => 250, 0x40 => 125, _ => null };
    public static byte? HyperToByte(int hz) => hz switch { 8000 => 0x01, 4000 => 0x02, 2000 => 0x04, 1000 => 0x08, 500 => 0x10, 250 => 0x20, 125 => 0x40, _ => null };

    public void Dispose() => _ch.Dispose();
}
