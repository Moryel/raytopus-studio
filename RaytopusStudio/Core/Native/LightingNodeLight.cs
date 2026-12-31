using System.IO;
using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Native;

public sealed record LightingNodeModel(ushort Pid, string Name, int Channels, bool Tried = false) : ILightModel
{
    public const ushort Vid = 0x1B1C;
    // 6 x QL120
    public const int MaxLeds = 204;

    public static readonly LightingNodeModel[] All =
    {
        new(0x0C1A, "Corsair Lighting Node Core", 1, Tried: true),
        new(0x0C0B, "Corsair Lighting Node Pro", 2),
        // fanlarına dokunulmaz, yalnızca ışık kanalları
        new(0x0C10, "Corsair Commander Pro", 2),
        new(0x0C1E, "Corsair LS100 Lighting Kit", 1),
        new(0x0C23, "Corsair LT100", 2),
        new(0x1D00, "Corsair 1000D Obsidian", 2),
        new(0x1D04, "Corsair SPEC OMEGA RGB", 2),
    };

    public static LightingNodeModel? Find(ushort pid) => Array.Find(All, m => m.Pid == pid);

    public string UsbId => $"{Vid:X4}:{Pid:X4}";
    public string Family => Name;
    public IEnumerable<string> Detectors => new[] { Name };

    public static string Zone(int channel) => $"Corsair RGB Header {channel + 1}";

    // denetleyici LED sayısını söylemiyor: fazlası zararsız, eksiği fanları karanlıkta bırakır
    static int LedsOf(int channel, IReadOnlyDictionary<string, int>? sizes) =>
        sizes != null && sizes.TryGetValue(Zone(channel), out int n) ? Math.Clamp(n, 0, MaxLeds) : MaxLeds;

    public RgbDevice Describe(string path, IReadOnlyDictionary<string, int>? sizes)
    {
        var d = new RgbDevice
        {
            Backend = DeviceBackend.Native, BackendId = path, Location = path,
            Name = Name, Vendor = "Corsair", Type = DeviceType.LedStrip, Description = T("Direct USB"),
            Zones = Enumerable.Range(0, Channels).Select(c => new RgbZone
            {
                Name = Zone(c), Type = 1, LedsMin = 0, LedsMax = MaxLeds,
                LedCount = LedsOf(c, sizes),
            }).ToList(),
            ColorCount = Enumerable.Range(0, Channels).Sum(c => LedsOf(c, sizes)),
            Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor, ColorMode = RgbMode.ColorsPerLed } },
        };
        d.BuildLayout();
        d.SaveBase();
        return d;
    }
}

// 50 LED'lik parçalar, önce R, sonra G, sonra B, en sonda göster
// 20 sn komut almazsa kendi efektine dönüyor
public sealed class LightingNodeLight : LightDriver
{
    const int Out = 64, In = 16;
    public const int ChunkLeds = 50;
    const byte CmdFirmware = 0x02, CmdColors = 0x32, CmdShow = 0x33, CmdBegin = 0x34, CmdReset = 0x37, CmdPortState = 0x38;
    const byte Hardware = 0x01, Software = 0x02;

    readonly IReportPort _port;
    readonly int[] _leds;          // kanal başına
    readonly byte[] _buf = new byte[Out];
    Rgb[]? _last;
    int _alive;

    public LightingNodeLight(IReportPort port, int[] ledsPerChannel) { _port = port; _leds = ledsPerChannel; }

    public static LightingNodeLight Open(string path, RgbDevice d) =>
        new(HidDevice.OpenPath(path) ?? throw new IOException(T("Could not open the Lighting Node")), d.Zones.Select(z => z.LedCount).ToArray());

    public override double KeepAliveSeconds => 4;

    byte[]? Command(params ReadOnlySpan<byte> data)
    {
        _port.Write(data, Out);
        return _port.Read(In, 15); // onay okunmazsa cihazın kuyruğu doluyor
    }

    public string? Firmware()
    {
        _port.Drain();
        _port.Write(stackalloc byte[] { CmdFirmware }, Out);
        var r = _port.Read(In, 200);
        return r is { Length: >= 4 } ? $"{r[1]}.{r[2]}.{r[3]}" : null;
    }

    public override void Begin()
    {
        _last = null;
        _alive = 0;
        _port.Drain();
        for (int c = 0; c < _leds.Length; c++) Command(CmdPortState, (byte)c, Software);
    }

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != _leds.Sum()) return;
        int start = 0;
        for (int c = 0; c < _leds.Length; c++)
        {
            for (int o = 0; o < _leds[c]; o += ChunkLeds)
            {
                int n = Math.Min(ChunkLeds, _leds[c] - o);
                var part = frame.Slice(start + o, n);
                var old = _last == null || full ? default : _last.AsSpan(start + o, n);
                for (int plane = 0; plane < 3; plane++)
                {
                    if (old.Length == n && SamePlane(part, old, plane)) continue;
                    Array.Clear(_buf);
                    _buf[0] = CmdColors;
                    _buf[1] = (byte)c;
                    _buf[2] = (byte)o;
                    _buf[3] = (byte)n;
                    _buf[4] = (byte)plane;
                    for (int i = 0; i < n; i++) _buf[5 + i] = Plane(part[i], plane);
                    Command(_buf);
                }
            }
            start += _leds[c];
        }
        Command(CmdShow, 0xFF);
        _last ??= new Rgb[frame.Length];
        frame.CopyTo(_last);
    }

    static byte Plane(Rgb c, int plane) => plane == 0 ? c.R : plane == 1 ? c.G : c.B;

    static bool SamePlane(ReadOnlySpan<Rgb> a, ReadOnlySpan<Rgb> b, int plane)
    {
        for (int i = 0; i < a.Length; i++) if (Plane(a[i], plane) != Plane(b[i], plane)) return false;
        return true;
    }

    // arada bir tüm kare, kaybolan paket olduysa düzelsin
    public override void KeepAlive(ReadOnlySpan<Rgb> frame)
    {
        if (++_alive % 4 == 0) Send(frame, full: true);
        else Command(CmdShow, 0xFF);
    }

    public override void Restore()
    {
        for (int c = 0; c < _leds.Length; c++)
        {
            Command(CmdReset, (byte)c);
            Command(CmdBegin, (byte)c);
            Command(CmdPortState, (byte)c, Hardware);
        }
        Command(CmdShow, 0xFF);
        _last = null;
    }

    public override void Dispose() => _port.Dispose();
}
