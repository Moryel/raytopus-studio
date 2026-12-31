using System.IO;
using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Native;

// fanlarına dokunulmaz, yalnızca ışık kanalları
public sealed record NzxtModel(ushort Pid, string Name, int Channels, bool Tried = false) : ILightModel
{
    public const ushort Vid = 0x1E71;

    public static readonly NzxtModel[] All =
    {
        new(0x2001, "NZXT Hue 2", 4),
        new(0x2002, "NZXT Hue 2 Ambient", 2),
        new(0x2006, "NZXT Smart Device V2", 2),
        new(0x200D, "NZXT Smart Device V2", 2),
        new(0x200F, "NZXT Smart Device V2", 2),
        new(0x2009, "NZXT RGB & Fan Controller", 2),
        new(0x200E, "NZXT RGB & Fan Controller", 2),
        new(0x2010, "NZXT RGB & Fan Controller", 2),
        new(0x2011, "NZXT RGB & Fan Controller", 6),
        new(0x2019, "NZXT RGB & Fan Controller", 6),
        new(0x201F, "NZXT RGB & Fan Controller", 6),
        new(0x2020, "NZXT RGB & Fan Controller", 6),
        new(0x2022, "NZXT RGB & Fan Controller 2024", 6),
        new(0x2012, "NZXT RGB Controller", 3),
        new(0x2021, "NZXT RGB Controller", 3),
    };

    static readonly Dictionary<byte, (string Name, int Leds)> Parts = new()
    {
        [0x01] = ("Hue+ Strip", 10), [0x02] = ("Aer RGB", 8), [0x04] = ("Hue 2 Strip 300 mm", 10), [0x05] = ("Hue 2 Strip 250 mm", 8), [0x06] = ("Hue 2 Strip 200 mm", 6),
        [0x08] = ("Cable Comb", 14), [0x09] = ("Underglow 300 mm", 15), [0x0A] = ("Underglow 200 mm", 10), [0x0B] = ("Aer RGB 2 120", 8), [0x0C] = ("Aer RGB 2 140", 8),
        [0x13] = ("F120 RGB", 18), [0x14] = ("F140 RGB", 18), [0x15] = ("F120 RGB Duo", 20), [0x16] = ("F140 RGB Duo", 20), [0x17] = ("F120 RGB Core", 8), [0x18] = ("F140 RGB Core", 8),
        [0x19] = ("F120 RGB Core", 8), [0x1C] = ("F280 RGB Core", 16), [0x1D] = ("F360 RGB Core", 24), [0x1F] = ("F420 RGB Core", 24),
    };

    public static NzxtModel? Find(ushort pid) => Array.Find(All, m => m.Pid == pid);
    public static IEnumerable<byte> KnownParts => Parts.Keys;

    public string UsbId => $"{Vid:X4}:{Pid:X4}";
    public string Family => Name;
    public IEnumerable<string> Detectors => [Name];

    public static bool IsChannel(HidDevice.Collection? c) => c is { Input: NzxtLight.Size, Output: NzxtLight.Size };

    // kanal, ad, LED; tanınmayan parça atlanır, bir kanala en çok 40 LED gider
    public List<(int Channel, string Name, int Leds)> Accessories(byte[] reply)
    {
        var list = new List<(int, string, int)>();
        for (int c = 0; c < Channels; c++)
        {
            int room = NzxtLight.MaxLeds;
            for (int i = 0; i < 6 && 15 + c * 6 + i < reply.Length; i++)
            {
                byte id = reply[15 + c * 6 + i];
                if (id == 0) continue;
                // LED sayısı bilinmeyenin arkasındakiler kayar
                if (!Parts.TryGetValue(id, out var part) || room == 0) break;
                int leds = Math.Min(room, part.Leds);
                list.Add((c, $"Channel {c + 1} #{i + 1} {part.Name}", leds));
                room -= leds;
            }
        }
        return list;
    }

    public RgbDevice Describe(string path, IReadOnlyList<(int Channel, string Name, int Leds)> parts)
    {
        var d = new RgbDevice
        {
            Backend = DeviceBackend.Native, BackendId = path, Location = path,
            Name = Name, Vendor = "NZXT", Type = DeviceType.LedStrip, Description = T("Direct USB"),
            Zones = parts.Select(p => new RgbZone { Name = p.Name, Type = 1, LedsMin = p.Leds, LedsMax = p.Leds, LedCount = p.Leds }).ToList(),
            ColorCount = parts.Sum(p => p.Leds),
            Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor, ColorMode = RgbMode.ColorsPerLed } },
        };
        d.BuildLayout();
        d.SaveBase();
        return d;
    }
}

public sealed class NzxtLight(IReportPort port, NzxtModel model, int[] leds) : LightDriver
{
    public const int Size = 64, MaxLeds = 40;
    const int PerPacket = 20;

    readonly byte[] _buf = new byte[Size];
    Rgb[]? _last;
    bool _works = model.Tried;

    public override int MaxFps => 20;
    public override double KeepAliveSeconds => 5;

    public static IReportPort Port(string path) => HidDevice.OpenPath(path) ?? throw new IOException(T("Could not open the NZXT controller (another program may have locked it)"));

    public static NzxtLight Open(string path, NzxtModel m, IReadOnlyList<(int Channel, string Name, int Leds)> parts) => new(Port(path), m, PerChannel(m, parts));

    public static int[] PerChannel(NzxtModel m, IReadOnlyList<(int Channel, string Name, int Leds)> parts) =>
        Enumerable.Range(0, m.Channels).Select(c => parts.Where(p => p.Channel == c).Sum(p => p.Leds)).ToArray();

    // yalnızca okur; null: cevap gelmedi
    public static byte[]? ReadAccessories(IReportPort port)
    {
        port.Drain();
        port.Write([0x20, 0x03], Size);
        for (int i = 0; i < 20; i++)
            if (port.Read(Size, 100) is { Length: > 15 } r && r[0] == 0x21 && r[1] == 0x03) return r;
        return null;
    }

    public override void Begin() => _last = null;

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != leds.Sum()) return;
        try
        {
            int start = 0;
            for (int c = 0; c < leds.Length; start += leds[c++])
            {
                var part = frame.Slice(start, leds[c]);
                if (part.IsEmpty || !full && _last != null && part.SequenceEqual(_last.AsSpan(start, leds[c]))) continue;
                for (int from = 0; from < part.Length; from += PerPacket) Colors(c, from / PerPacket, part.Slice(from, Math.Min(PerPacket, part.Length - from)));
                Write([0x22, 0xA0, (byte)(1 << c), 0, 0x01, 0, 0, 0x28, 0, 0, 0x80, 0, 0x32, 0, 0, 0x01]);
            }
        }
        catch (IOException) when (!_works)
        {
            LightModels.Refuse(model.UsbId);
            throw;
        }
        _works = true;
        _last = frame.ToArray();
    }

    void Colors(int channel, int group, ReadOnlySpan<Rgb> colors)
    {
        Span<byte> data = stackalloc byte[4 + PerPacket * 3];
        data.Clear();
        (data[0], data[1], data[2]) = (0x22, (byte)(0x10 | group), (byte)(1 << channel));
        for (int i = 0; i < colors.Length; i++) (data[4 + i * 3], data[5 + i * 3], data[6 + i * 3]) = (colors[i].G, colors[i].R, colors[i].B);
        Write(data);
    }

    void Write(ReadOnlySpan<byte> data)
    {
        Array.Clear(_buf);
        data.CopyTo(_buf);
        port.Write(_buf, Size);
    }

    public override void Dispose() => port.Dispose();
}
