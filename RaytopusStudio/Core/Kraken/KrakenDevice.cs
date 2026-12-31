using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Kraken;

public sealed record KrakenStatus(double LiquidTemp, int PumpRpm, int PumpDuty, int FanRpm, int FanDuty, bool FirmwareFault)
{
    // okumaya başlanan an
    public long At { get; init; }
}

public sealed record KrakenLcd(int Brightness, int Orientation);

public interface IKraken : IDisposable
{
    string Model { get; }
    // false: CAM açık, yalnızca dinlenir
    bool CanWrite { get; }
    string Firmware { get; }
    KrakenLcd? Lcd { get; }
    KrakenStatus GetStatus();
    void SetCurve(KrakenDevice.Channel channel, IReadOnlyList<int> duties);
    void SetLcd(int brightness, int orientation);
    bool SetLcdLiquidMode();
}

// Kraken Z / 2023 / 2024; protokol bilgisi liquidctl'in kraken3 sürücüsünden
public sealed class KrakenDevice : IKraken
{
    public const ushort Vid = 0x1E71;
    const int ReportLength = 64;
    const int MaxReadAttempts = 12;
    public const int CurvePoints = 40;      // 20-59 °C
    public const int CurveStartTemp = 20;

    public static readonly IReadOnlyDictionary<ushort, string> Models = new Dictionary<ushort, string>
    {
        [0x3008] = "NZXT Kraken Z (Z53/Z63/Z73)",
        [0x300C] = "NZXT Kraken 2023 Elite",
        [0x300E] = "NZXT Kraken 2023",
        [0x3012] = "NZXT Kraken 2024 Elite RGB",
        [0x3014] = "NZXT Kraken 2024 Plus",
    };

    public enum Channel { Pump, Fan }

    // liquidctl'in alt sınırları
    public static int MinDuty(Channel c) => c == Channel.Pump ? 20 : 0;

    readonly HidDevice _hid;
    readonly object _io = new();

    public ushort Pid { get; }
    public string Model => Models.TryGetValue(Pid, out var m) ? m : $"NZXT Kraken ({Pid:X4})";
    // CAM açıkken Windows yalnızca okuma izni veriyor
    public bool CanWrite => !_hid.IsReadOnly;
    public string Firmware { get; private set; } = "?";
    public KrakenLcd? Lcd { get; private set; }

    KrakenDevice(HidDevice hid, ushort pid)
    {
        _hid = hid;
        Pid = pid;
    }

    public static KrakenDevice? Open()
    {
        foreach (var pid in Models.Keys)
        {
            var hid = HidDevice.Open(Vid, pid, ReportLength);
            if (hid == null) continue;
            var dev = new KrakenDevice(hid, pid);
            try
            {
                dev.Initialize();
                return dev;
            }
            catch
            {
                dev.Dispose();
                throw;
            }
        }
        return null;
    }

    void Initialize()
    {
        if (!CanWrite) return; // dinlerken bellenim ve LCD bilgisi okunamıyor
        lock (_io)
        {
            // durum raporunun aralığı, CAM de aynısını gönderiyor
            Write(0x70, 0x02, 0x01, 0xB8, 0x01);
            Write(0x70, 0x01);
            var fw = Transact(new byte[] { 0x10, 0x01 }, 0x11, 0x01);
            Firmware = $"{fw[0x11]}.{fw[0x12]}.{fw[0x13]}";
            Lcd = ReadLcdLocked();
        }
    }

    public KrakenStatus GetStatus()
    {
        lock (_io)
        {
            // CAM 74 02 istiyor, cevap 75 02 geliyor
            var m = CanWrite ? Transact(new byte[] { 0x74, 0x01 }, 0x75, 0x01) : Listen(0x75, 3000);
            return ParseStatus(m);
        }
    }

    // 75 xx
    public static KrakenStatus ParseStatus(byte[] m)
    {
        bool fault = m[15] == 0xFF && m[16] == 0xFF;
        return new KrakenStatus(
            LiquidTemp: fault ? double.NaN : m[15] + m[16] / 10.0,
            PumpRpm: m[18] << 8 | m[17],
            PumpDuty: m[19],
            FanRpm: m[24] << 8 | m[23],
            FanDuty: m[25],
            FirmwareFault: fault);
    }

    // eğriyi çağıran denetler (KrakenProfiles)
    public void SetCurve(Channel channel, IReadOnlyList<int> duties)
    {
        if (duties.Count != CurvePoints) throw new ArgumentException($"The curve must have {CurvePoints} points");
        var msg = new byte[4 + CurvePoints];
        msg[0] = 0x72;
        if (channel == Channel.Pump) { msg[1] = 0x01; msg[2] = 0x01; msg[3] = 0x00; }
        else { msg[1] = 0x02; msg[2] = 0x01; msg[3] = 0x01; }
        for (int i = 0; i < CurvePoints; i++)
            msg[4 + i] = (byte)Math.Clamp(duties[i], MinDuty(channel), 100);
        lock (_io) Write(msg);
    }

    public KrakenLcd? ReadLcd()
    {
        lock (_io) return Lcd = ReadLcdLocked();
    }

    KrakenLcd ReadLcdLocked()
    {
        var m = Transact(new byte[] { 0x30, 0x01 }, 0x31, 0x01);
        return new KrakenLcd(m[0x18], m[0x1A] * 90);
    }

    public void SetLcd(int brightness, int orientation)
    {
        brightness = Math.Clamp(brightness, 0, 100);
        int rot = ((orientation % 360 + 360) % 360) / 90;
        lock (_io)
        {
            Write(0x30, 0x02, 0x01, (byte)brightness, 0x00, 0x00, 0x01, (byte)rot);
            Lcd = ReadLcdLocked();
        }
    }

    public bool SetLcdLiquidMode()
    {
        // 14. bayt 1 ise oldu
        lock (_io)
        {
            Write(0x38, 0x01, 0x02, 0x00);
            var m = _hid.Read(ReportLength, 1000);
            return m != null && m.Length > 14 && m[14] == 1;
        }
    }

    void Write(params byte[] data) => _hid.Write(data, ReportLength);

    // istek göndermeden dinler, arada geçen bellenim cevabını (11 xx) da alır
    byte[] Listen(byte p0, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            var m = _hid.Read(ReportLength, (int)Math.Max(50, deadline - Environment.TickCount64));
            if (m == null || m.Length < 2) continue;
            if (m[0] == 0x11 && m.Length > 0x13) Firmware = $"{m[0x11]}.{m[0x12]}.{m[0x13]}";
            if (m[0] == p0)
                return m.Length >= ReportLength ? m : m.Concat(new byte[ReportLength - m.Length]).ToArray();
        }
        throw new TimeoutException(T("The Kraken sent no status report (NZXT CAM may not be requesting reports)"));
    }

    byte[] Transact(byte[] request, byte p0, byte p1)
    {
        Write(request);
        for (int i = 0; i < MaxReadAttempts; i++)
        {
            var m = _hid.Read(ReportLength, 500);
            if (m == null) continue;
            if (m.Length >= 2 && m[0] == p0 && m[1] == p1)
                return m.Length >= ReportLength ? m : m.Concat(new byte[ReportLength - m.Length]).ToArray();
        }
        throw new TimeoutException(T($"The Kraken did not answer {p0:X2} {p1:X2}"));
    }

    public void Dispose() => _hid.Dispose();
}
