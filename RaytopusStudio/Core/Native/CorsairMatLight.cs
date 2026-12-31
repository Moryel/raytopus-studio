using System.IO;
using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Native;

// yalnızca düğmesi olmayanlar: fare ve klavyede bu kip tuşları da bilgisayara bırakıyor
public sealed record CorsairMatModel(ushort Pid, string Name, DeviceType Type, bool Newer, (string Name, int Leds)[] Zones, int[] Places) : ILightModel
{
    public const ushort Vid = 0x1B1C;

    static readonly (string, int)[] ThreeZones = { ("Left", 1), ("Right", 1), ("Logo", 1) };

    // Places: LED'in komuttaki sırası
    public static readonly CorsairMatModel[] All =
    {
        new(0x1B9B, "Corsair MM700", DeviceType.Mousemat, true, ThreeZones, new[] { 0, 1, 2 }),
        new(0x1BC9, "Corsair MM700 3XL", DeviceType.Mousemat, true, ThreeZones, new[] { 0, 1, 2 }),
        new(0x1B3B, "Corsair MM800 RGB Polaris", DeviceType.Mousemat, false, new[] { ("Edge", 15) }, Enumerable.Range(0, 15).ToArray()),
        new(0x0A34, "Corsair ST100 RGB", DeviceType.HeadsetStand, false, new[] { ("Base", 8), ("Logo", 1) }, new[] { 0, 1, 2, 3, 5, 6, 7, 8, 4 }),
    };

    public static CorsairMatModel? Find(ushort pid) => Array.Find(All, m => m.Pid == pid);

    public string UsbId => $"{Vid:X4}:{Pid:X4}";
    public string Family => Name;
    public bool Tried => false;
    public IEnumerable<string> Detectors => new[] { Name };
    public int LedCount => Places.Length;

    public bool IsChannel(HidDevice.Collection? c) => Newer ? CorsairKeyboardModel.IsCommandChannel(c) : c is { UsagePage: 0xFFC2, Output: 65 };

    public RgbDevice Describe(string path)
    {
        var d = new RgbDevice
        {
            Backend = DeviceBackend.Native, BackendId = path, Location = path,
            Name = Name, Vendor = "Corsair", Type = Type, Description = T("Direct USB"), ColorCount = LedCount,
            LedNames = Zones.SelectMany(z => z.Leds == 1 ? new[] { z.Name } : Enumerable.Range(1, z.Leds).Select(i => $"{z.Name} LED {i}")).ToArray(),
            Zones = Zones.Select(z => new RgbZone { Name = z.Name, Type = z.Leds == 1 ? 0 : 1, LedCount = z.Leds, LedsMin = z.Leds, LedsMax = z.Leds }).ToList(),
            Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor, ColorMode = RgbMode.ColorsPerLed } },
        };
        d.BuildLayout();
        d.SaveBase();
        return d;
    }
}

public sealed class CorsairMatLight : LightDriver
{
    const byte CmdWrite = 0x07, Special = 0x04, Lighting = 0x05, Colors = 0x22, Hardware = 0x01, Software = 0x02;

    readonly CorsairMatModel _m;
    readonly IReportPort _port;
    readonly CorsairLink _link;
    readonly byte[] _data;
    bool _works;

    public CorsairMatLight(CorsairMatModel model, IReportPort port)
    {
        _m = model;
        _port = port;
        _link = new CorsairLink(port);
        _data = new byte[model.Newer ? model.LedCount * 3 : CorsairLink.Size];
    }

    public static CorsairMatLight Open(string path, CorsairMatModel m) =>
        new(m, HidDevice.OpenPath(path) ?? throw new IOException(T("Could not open the Corsair channel")));

    public override double KeepAliveSeconds => 5;

    public override void Begin()
    {
        _port.Drain();
        try { Prepare(); }
        catch (IOException) when (!_works)
        {
            // yarıda kaldıysa kendi ışığına dönsün
            try { Restore(); } catch (IOException) { }
            LightModels.Refuse(_m.UsbId);
            throw;
        }
    }

    void Prepare()
    {
        if (_m.Newer)
        {
            _link.SetMode(CorsairLink.SoftwareMode);
            _link.OpenLight(older: true);
            return;
        }
        _port.Write([CmdWrite, Special, Software], CorsairLink.Size);
        _port.Write([CmdWrite, Lighting, Software, 0, _m.Type == DeviceType.Mousemat ? (byte)0x04 : (byte)0x03], CorsairLink.Size);
    }

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != _m.LedCount) return;
        int n = frame.Length;
        if (_m.Newer)
        {
            // önce bütün R, sonra G, sonra B
            for (int i = 0; i < n; i++) (_data[_m.Places[i]], _data[_m.Places[i] + n], _data[_m.Places[i] + 2 * n]) = (frame[i].R, frame[i].G, frame[i].B);
            _link.WritePlanes(_data);
        }
        else
        {
            (_data[0], _data[1], _data[2]) = (CmdWrite, Colors, (byte)n);
            for (int i = 0; i < n; i++)
            {
                int at = 4 + _m.Places[i] * 3;
                (_data[at], _data[at + 1], _data[at + 2]) = (frame[i].R, frame[i].G, frame[i].B);
            }
            _port.Write(_data, CorsairLink.Size);
        }
        _works = true;
    }

    public override void Restore()
    {
        if (_m.Newer) _link.Release();
        else _port.Write([CmdWrite, Special, Hardware], CorsairLink.Size);
    }

    public override void Dispose() => _port.Dispose();
}
