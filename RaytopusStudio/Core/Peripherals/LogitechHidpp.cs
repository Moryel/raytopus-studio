using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Peripherals;

// [0] 0x11 [1] cihaz (1-6) [2] özellik sırası [3] işlev<<4 | yazılım kimliği [4-19] parametre
public sealed class LogitechHidpp : IDisposable
{
    const byte Long = 0x11, Wide = 0x12;
    // kabloyla ya da kendi alıcısıyla bağlı ürünün numarası
    public const byte WiredDevice = 0xFF;

    public const ushort FeatureRoot = 0x0000, FeatureDeviceName = 0x0005, FeatureBatteryStatus = 0x1000,
        FeatureUnifiedBattery = 0x1004, FeatureHaptic = 0x19B0, FeatureDeviceStatus = 0x1D4B, FeatureAdcMeasurement = 0x1F20,
        FeatureSmartShift = 0x2110, FeatureSmartShiftTorque = 0x2111, FeatureHiResWheel = 0x2121, FeatureThumbWheel = 0x2150,
        FeatureAdjustableDpi = 0x2201, FeatureExtendedDpi = 0x2202, FeatureReportRate = 0x8060, FeatureExtendedReportRate = 0x8061;

    readonly IReportPort _dev;
    readonly IReportPort? _short, _wide;
    readonly byte _softwareId;
    readonly object _lock = new();
    readonly Dictionary<(byte, ushort), byte?> _featureIndex = new();
    public string Path { get; }

    // HID++ 1.0 hata kodu (0x8F)
    public byte? LastReceiverError { get; private set; }

    // softwareId: cevabın kime geldiği bundan anlaşılır
    public LogitechHidpp(IReportPort longPort, IReportPort? shortPort, string path, IReportPort? widePort = null, byte softwareId = 0x0A)
    {
        _dev = longPort;
        _short = shortPort;
        _wide = widePort;
        _softwareId = softwareId;
        Path = path;
    }

    public bool HasWide => _wide != null;

    // uzun: FF00, 20 bayt; kısa: 7 bayt, alıcının hataları
    public static LogitechHidpp? Open(ushort pid)
    {
        HidDevice? longDev = null, shortDev = null;
        foreach (var path in HidDevice.FindPaths(0x046D, pid))
        {
            var c = HidDevice.Describe(path);
            if (c is { UsagePage: 0xFF00, Output: 20 } && longDev == null) longDev = HidDevice.OpenPath(path);
            else if (c is { UsagePage: 0xFF00, Output: 7 } && shortDev == null) shortDev = HidDevice.OpenPath(path);
        }
        if (longDev == null) { shortDev?.Dispose(); return null; }
        return new LogitechHidpp(longDev, shortDev, longDev.Path);
    }

    // null: hata ya da zaman aşımı
    public byte[]? Request(byte device, byte featureIndex, byte function, ReadOnlySpan<byte> args, int timeoutMs = 400) =>
        Ask(_dev, Long, 20, device, featureIndex, function, args, timeoutMs);

    // 64 baytlık rapor; cevabı uzun kanaldan gelir
    public byte[]? RequestWide(byte device, byte featureIndex, byte function, ReadOnlySpan<byte> args, int timeoutMs = 400) =>
        _wide == null ? null : Ask(_wide, Wide, 64, device, featureIndex, function, args, timeoutMs);

    byte[]? Ask(IReportPort to, byte report, int length, byte device, byte featureIndex, byte function, ReadOnlySpan<byte> args, int timeoutMs)
    {
        var req = new byte[length];
        req[0] = report;
        req[1] = device;
        req[2] = featureIndex;
        req[3] = (byte)((function << 4) | _softwareId);
        args[..Math.Min(args.Length, length - 4)].CopyTo(req.AsSpan(4));
        lock (_lock)
        {
            LastReceiverError = null;
            try { to.Write(req, length); } catch { return null; }
            long end = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < end)
            {
                byte[]? r, e;
                try { r = _dev.Read(20, 25); }
                catch (System.IO.IOException) { return null; } // alıcı o anda çıkarıldı
                if (r is { Length: >= 20 } && r[0] == Long && r[1] == device)
                {
                    if (r[2] == 0xFF && r[3] == featureIndex && r[4] == req[3]) return null; // HID++ 2.0 hatası
                    if (r[2] == featureIndex && r[3] == req[3]) return r.AsSpan(4, 16).ToArray();
                }
                // 10 <cihaz> 8F <özellik> <işlev> <hata> 00
                try { e = _short?.Read(7, 5); }
                catch (System.IO.IOException) { return null; }
                if (e is { Length: >= 6 } && e[0] == 0x10 && e[1] == device && e[2] == 0x8F && e[3] == featureIndex && e[4] == req[3])
                {
                    LastReceiverError = e[5];
                    return null;
                }
            }
        }
        return null;
    }

    // yazılım kimliği 0 olmayan rapor başka programın cevabıdır
    public (byte Device, byte FeatureIndex)? Listen(int timeoutMs)
    {
        try
        {
            lock (_lock)
            {
                var r = _dev.Read(20, timeoutMs);
                return r is { Length: >= 20 } && r[0] == Long && r[1] is >= 1 and <= 6 && r[2] < 0x80 && (r[3] & 0x0F) == 0 ? (r[1], r[2]) : null;
            }
        }
        catch (System.IO.IOException)
        {
            Thread.Sleep(timeoutMs); // hata hemen dönüyor, çağıran boşa dönmesin
            return null;
        }
    }

    public enum SlotState { Online, Offline, Empty, NoAnswer }

    public (SlotState State, string? Version) Probe(byte device)
    {
        var r = Request(device, 0x00, 0x1, stackalloc byte[] { 0, 0, 0x5A }, timeoutMs: 300);
        if (r != null && r[2] == 0x5A) return (SlotState.Online, $"{r[0]}.{r[1]}");
        // yuvaya başka cihaz eşlenmiş olabilir
        foreach (var k in _featureIndex.Keys.Where(k => k.Item1 == device).ToList()) _featureIndex.Remove(k);
        return LastReceiverError switch
        {
            0x04 => (SlotState.Offline, null),          // eşleşmiş ama kapalı
            0x08 or 0x09 => (SlotState.Empty, null),    // yuva boş
            _ => (SlotState.NoAnswer, null),
        };
    }

    // sıra cihazdan cihaza değişiyor, kökten (0x0000) sorulur
    public byte? FeatureIndex(byte device, ushort feature)
    {
        if (_featureIndex.TryGetValue((device, feature), out var cached)) return cached;
        var r = Request(device, 0x00, 0x0, stackalloc byte[] { (byte)(feature >> 8), (byte)feature });
        byte? idx = r != null && r[0] != 0 ? r[0] : null;
        if (r != null) _featureIndex[(device, feature)] = idx; // zaman aşımı saklanmaz, cihaz uykuda olabilir
        return idx;
    }

    // null: kapalı ya da HID++ 2.0 değil
    public string? Ping(byte device)
    {
        var r = Request(device, 0x00, 0x1, stackalloc byte[] { 0, 0, 0x5A }, timeoutMs: 300);
        return r != null && r[2] == 0x5A ? $"{r[0]}.{r[1]}" : null;
    }

    public string? Name(byte device)
    {
        if (FeatureIndex(device, FeatureDeviceName) is not { } fi) return null;
        var c = Request(device, fi, 0x0, ReadOnlySpan<byte>.Empty);
        if (c == null) return null;
        int len = c[0];
        var sb = new System.Text.StringBuilder();
        var offset = new byte[1];
        while (sb.Length < len)
        {
            int before = sb.Length;
            offset[0] = (byte)before;
            var part = Request(device, fi, 0x1, offset);
            if (part == null) break;
            foreach (var b in part) { if (b == 0 || sb.Length >= len) break; sb.Append((char)b); }
            if (sb.Length == before) break; // bildirdiğinden kısa ad verdi
        }
        return sb.Length > 0 ? sb.ToString() : null;
    }

    // HID++ 1.0, 0xB5; cihaz uykudayken de okunur (Bolt)
    public string? PairedName(byte slot)
    {
        // ad: 60+yuva, 1. parça -> 11 FF 83 B5 <alt kayıt> <parça> <uzunluk> <harfler>
        var r = ReceiverRegister(0xB5, (byte)(0x60 + slot), 0x01);
        if (r == null) return null;
        int len = Math.Min((int)r[2], 13);
        if (len <= 0) return null;
        var s = new string(System.Text.Encoding.ASCII.GetString(r, 3, len).TakeWhile(c => c >= ' ' && c < 127).ToArray()).Trim();
        return s.Length > 0 ? s : null;
    }

    byte[]? ReceiverRegister(byte register, byte p0, byte p1, int timeoutMs = 300)
    {
        if (_short == null) return null;
        lock (_lock)
        {
            try
            {
                _short.Write(new byte[] { 0x10, 0xFF, 0x83, register, p0, p1, 0 }, 7);
                long end = Environment.TickCount64 + timeoutMs;
                while (Environment.TickCount64 < end)
                {
                    var r = _dev.Read(20, 25);
                    if (r is { Length: >= 20 } && r[0] == Long && r[1] == 0xFF && r[2] == 0x83 && r[3] == register && r[4] == p0) return r.AsSpan(4, 16).ToArray();
                    var e = _short.Read(7, 5);
                    if (e is { Length: >= 6 } && e[0] == 0x10 && e[1] == 0xFF && e[2] == 0x8F && e[3] == 0x83) return null; // alıcı reddetti
                }
            }
            catch (System.IO.IOException) { }
            return null;
        }
    }

    public sealed record BatteryInfo(int? Percent, string Level, bool Charging, bool External);

    // 0x1004, yoksa eski 0x1000
    public BatteryInfo? Battery(byte device)
    {
        if (FeatureIndex(device, FeatureUnifiedBattery) is { } u && Request(device, u, 0x1, ReadOnlySpan<byte>.Empty) is { } s)
        {
            // [0] yüzde (0: bilinmiyor) [1] seviye [2] şarj [3] harici güç
            string level = (s[1] & 0x08) != 0 ? T("full") : (s[1] & 0x04) != 0 ? T("good") : (s[1] & 0x02) != 0 ? T("low") : (s[1] & 0x01) != 0 ? T("critical") : "?";
            return new BatteryInfo(s[0] > 0 ? s[0] : null, level, s[2] is 1 or 2, s[3] != 0);
        }
        if (FeatureIndex(device, FeatureBatteryStatus) is { } b && Request(device, b, 0x0, ReadOnlySpan<byte>.Empty) is { } o)
        {
            // [0] yüzde [1] sonraki seviye [2] 0 deşarj, 1-4 şarj
            return new BatteryInfo(o[0] > 0 ? o[0] : null, "?", o[2] is >= 1 and <= 4, o[2] is >= 1 and <= 4);
        }
        return null;
    }

    // 0x02 kaydı: bağlı cihaz sayısı; kısa raporlar ayrı arayüzde
    public static int? ReceiverConnectedCount(ushort pid)
    {
        foreach (var path in HidDevice.FindPaths(0x046D, pid))
        {
            if (HidDevice.Describe(path) is not { UsagePage: 0xFF00, Output: 7 }) continue;
            using var d = HidDevice.OpenPath(path);
            if (d == null) continue;
            using var longDev = Open(pid);
            d.Write(new byte[] { 0x10, 0xFF, 0x81, 0x02, 0, 0, 0 }, 7);
            long end = Environment.TickCount64 + 500;
            while (Environment.TickCount64 < end)
            {
                var r = d.Read(7, 100);
                if (r is { Length: >= 7 } && r[0] == 0x10 && r[1] == 0xFF && r[2] == 0x81 && r[3] == 0x02) return r[5];
                if (r is { Length: >= 7 } && r[0] == 0x10 && r[1] == 0xFF && r[2] == 0x8F) return null; // hata
            }
        }
        return null;
    }

    public void Dispose() { _dev.Dispose(); _short?.Dispose(); _wide?.Dispose(); }
}
