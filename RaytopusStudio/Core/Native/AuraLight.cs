using System.IO;
using System.Text;
using Microsoft.Win32;
using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Native;

// Onboard 12V başlıkları da sayar, onlar sonda; OnboardEffect -1: kanal yok
public sealed record AuraConfig(string Firmware, int Onboard, int Headers, int[] ArgbMax, int OnboardEffect, int FirstArgbEffect);

// 65 bayt, ilki 0xEC; kaydetme komutu (EC 3F 55) hiç gönderilmez
public sealed class AuraLight : LightDriver
{
    public const ushort Vid = 0x0B05;
    // 1939 denendi, ötekiler aynı aile
    public static readonly ushort[] Pids = { 0x1939, 0x18F3, 0x19AF };

    const int Report = 65;
    const byte Head = 0xEC, OnboardChannel = 0x04;
    public const int LedsPerPacket = 20;
    const int DefaultArgbMax = 120;

    readonly IReportPort _port;
    readonly AuraConfig _cfg;
    readonly int[] _argb;
    readonly byte[] _buf = new byte[Report];
    Rgb[]? _last;

    public AuraLight(IReportPort port, AuraConfig cfg, int[] argbLeds)
    {
        _port = port;
        _cfg = cfg;
        _argb = argbLeds;
    }

    static byte[]? Ask(IReportPort port, ReadOnlySpan<byte> request, byte answer)
    {
        port.Drain();
        port.Write(request, Report);
        // cevap başka rapordan sonra gelebilir
        for (int i = 0; i < 4; i++)
        {
            var r = port.Read(Report, 500);
            if (r == null) return null;
            if (r.Length > 32 && r[0] == Head && r[1] == answer) return r;
        }
        return null;
    }

    // hiçbir şey değiştirmez
    public static AuraConfig? ReadConfig(IReportPort port)
    {
        var fw = Ask(port, stackalloc byte[] { Head, 0x82 }, 0x02);
        if (fw == null) return null;
        string firmware = new string(Encoding.ASCII.GetString(fw, 2, 16).TakeWhile(c => c >= ' ' && c < 127).ToArray()).Trim();

        var cfg = Ask(port, stackalloc byte[] { Head, 0xB0 }, 0x30);
        if (cfg == null) return null;
        const int table = 4;
        int argbCount = cfg[table + 0x02], total = cfg[table + 0x1B], headers = cfg[table + 0x1D];
        if (argbCount > 8 || total > 100) return null; // tanımadığımız bir sürüm
        if (total < headers) headers = 0;

        bool aula3 = firmware.StartsWith("AULA3-AR32", StringComparison.OrdinalIgnoreCase);
        int onboardEffect = total > 0 ? (aula3 ? argbCount : 0) : -1;
        int firstArgb = aula3 || total == 0 ? 0 : 1;

        var max = new int[argbCount];
        Span<byte> pick = stackalloc byte[] { Head, 0x31, 0 }, ask = stackalloc byte[] { Head, 0xB1 };
        for (int i = 0; i < argbCount; i++)
        {
            max[i] = DefaultArgbMax;
            port.Drain();
            pick[2] = (byte)(firstArgb + i);
            port.Write(pick, Report);
            var info = Ask(port, ask, 0x31);
            if (info != null && info[2] == firstArgb + i && (info[3] & 0xF0) == 0x20 && info[5] > 0) max[i] = info[5];
        }
        return new AuraConfig(firmware, total, headers, max, onboardEffect, firstArgb);
    }

    // BIOS'un bildirdiği model
    public static string BoardName()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            if (k?.GetValue("BaseBoardProduct") is string p && !string.IsNullOrWhiteSpace(p)) return "ASUS " + p.Trim();
        }
        catch { }
        return "ASUS motherboard";
    }

    public static string ArgbZone(int i) => $"Addressable RGB Header {i + 1}";

    public static RgbDevice Describe(string path, AuraConfig cfg, IReadOnlyDictionary<string, int>? sizes, string? name = null)
    {
        var zones = new List<RgbZone>();
        var leds = new List<string>();
        if (cfg.Onboard > 0)
        {
            zones.Add(new RgbZone { Name = "Aura Mainboard", Type = 1, LedCount = cfg.Onboard, LedsMin = cfg.Onboard, LedsMax = cfg.Onboard });
            int plain = cfg.Onboard - cfg.Headers;
            for (int i = 0; i < cfg.Onboard; i++)
                leds.Add(i < plain ? $"Aura Mainboard, LED {i + 1}" : $"Aura Mainboard, RGB Header {i - plain + 1}");
        }
        for (int h = 0; h < cfg.ArgbMax.Length; h++)
        {
            string zone = ArgbZone(h);
            int n = sizes != null && sizes.TryGetValue(zone, out int s) ? Math.Clamp(s, 0, cfg.ArgbMax[h]) : 0;
            zones.Add(new RgbZone { Name = zone, Type = 1, LedCount = n, LedsMin = 0, LedsMax = cfg.ArgbMax[h] });
            for (int i = 0; i < n; i++) leds.Add($"{zone}, LED {i + 1}");
        }
        var d = new RgbDevice
        {
            Backend = DeviceBackend.Native, BackendId = path, Location = path,
            Name = name ?? BoardName(), Vendor = "ASUS", Type = DeviceType.Motherboard,
            Description = T("Direct USB · Aura ") + cfg.Firmware,
            ColorCount = leds.Count, LedNames = leds.ToArray(), Zones = zones,
            Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor, ColorMode = RgbMode.ColorsPerLed } },
        };
        d.BuildLayout();
        d.SaveBase();
        return d;
    }

    public static AuraLight Open(string path, AuraConfig cfg, RgbDevice d) =>
        new(HidDevice.OpenPath(path) ?? throw new IOException(T("Could not open the Aura controller")), cfg,
            Enumerable.Range(0, cfg.ArgbMax.Length).Select(i => d.Zones.First(z => z.Name == ArgbZone(i)).LedCount).ToArray());

    public override void Begin()
    {
        _last = null;
        _port.Drain();
        // 1. nesil davranışı, sonra her kanal doğrudan moda
        _port.Write(stackalloc byte[] { Head, 0x52, 0x53, 0x00, 0x01 }, Report);
        _port.Read(Report, 100);
        Thread.Sleep(50);
        if (_cfg.OnboardEffect >= 0) SetDirect(_cfg.OnboardEffect);
        for (int i = 0; i < _argb.Length; i++) SetDirect(_cfg.FirstArgbEffect + i);
    }

    void SetDirect(int channel) => _port.Write(stackalloc byte[] { Head, 0x35, (byte)channel, 0x00, 0x00, 0xFF }, Report);

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != _cfg.Onboard + _argb.Sum()) return;
        int start = 0;
        if (_cfg.Onboard > 0) { Channel(OnboardChannel, frame, start, _cfg.Onboard, full); start = _cfg.Onboard; }
        for (int i = 0; i < _argb.Length; i++)
        {
            if (_argb[i] > 0) Channel((byte)i, frame, start, _argb[i], full);
            start += _argb[i];
        }
        _last ??= new Rgb[frame.Length];
        frame.CopyTo(_last);
    }

    void Channel(byte channel, ReadOnlySpan<Rgb> frame, int start, int count, bool full)
    {
        var part = frame.Slice(start, count);
        if (!full && _last != null && part.SequenceEqual(_last.AsSpan(start, count))) return;
        for (int o = 0; o < count; o += LedsPerPacket)
        {
            int n = Math.Min(LedsPerPacket, count - o);
            Array.Clear(_buf);
            _buf[0] = Head;
            _buf[1] = 0x40;
            _buf[2] = (byte)(channel | (o + n >= count ? 0x80 : 0) | (o > 255 ? 0x10 : 0)); // son pakette uygula biti
            _buf[3] = (byte)o;
            _buf[4] = (byte)n;
            for (int i = 0; i < n; i++)
            {
                _buf[5 + i * 3] = part[o + i].R;
                _buf[6 + i * 3] = part[o + i].G;
                _buf[7 + i * 3] = part[o + i].B;
            }
            _port.Write(_buf, Report);
        }
    }

    public override void Dispose() => _port.Dispose();
}
