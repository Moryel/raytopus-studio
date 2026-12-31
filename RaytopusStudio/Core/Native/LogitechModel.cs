using System.Collections.Frozen;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Peripherals;

namespace RaytopusStudio.Core.Native;

// Zones: bölgeye duran renk; Types: tuş türü ve numarası (0x8080); Keys: tek numara (0x8081)
public enum LogitechLightKind { Zones, Types, Keys }

// ürünün kendi anlattığı; Effects ve Keys özelliklerin sırası, New: 0x8071
public sealed record LogitechLights(LogitechLightKind Kind, byte Effects, bool New, byte Keys, string[] LedNames, ushort[] Codes, (byte Zone, byte Effect)[] Off)
{
    const ushort FeatureZones = 0x8070, FeatureNewZones = 0x8071, FeatureTypes = 0x8080, FeatureKeys = 0x8081;
    const ushort EffectOff = 0x0000, EffectStatic = 0x0001;
    const byte Wired = LogitechHidpp.WiredDevice;

    static readonly string[] Places = { "", "Primary", "Logo", "Left", "Right", "Combined", "Group 1", "Group 2", "Group 3", "Group 4", "Group 5", "Group 6" };

    // yalnızca okur; null: tanıdığımız bir ışık komutu yok
    public static LogitechLights? Read(LogitechHidpp link, LogitechModel m)
    {
        byte keys = Feature(FeatureKeys), types = Feature(FeatureTypes), effects = Feature(FeatureNewZones);
        bool isNew = effects != 0;
        if (!isNew) effects = Feature(FeatureZones);

        if (keys != 0 && KeyZones(link, keys) is { Length: > 0 } zones)
        {
            var names = Unique(zones.Select((z, i) => m.Type == DeviceType.Keyboard ? KeyName(z) : $"LED {i + 1}"));
            return new(LogitechLightKind.Keys, effects, isNew, keys, names, zones.Select(z => (ushort)z).ToArray(), effects == 0 ? [] : Zones(link, effects, isNew, EffectOff).Select(e => (e.Zone, e.Effect)).ToArray());
        }
        if (types != 0 && m.Board.Length > 0 && link.HasWide && link.Request(Wired, types, 0, []) is { } t)
        {
            int known = t[0] << 8 | t[1];
            var board = m.Board.Where(k => (known & k.Code >> 8) != 0).ToArray();
            return board.Length == 0 ? null : new(LogitechLightKind.Types, effects, isNew, types, board.Select(k => k.Name).ToArray(), board.Select(k => k.Code).ToArray(), []);
        }
        if (effects == 0) return null;
        var lit = Zones(link, effects, isNew, EffectStatic);
        return lit.Length == 0 ? null : new(LogitechLightKind.Zones, effects, isNew, 0,
            Unique(lit.Select(e => e.Place > 0 && e.Place < Places.Length ? Places[e.Place] : "Zone")), lit.Select(e => (ushort)(e.Zone << 8 | e.Effect)).ToArray(), []);

        byte Feature(ushort id) => link.FeatureIndex(Wired, id) ?? 0;
    }

    static byte[] KeyZones(LogitechHidpp link, byte feature)
    {
        var zones = new List<byte>();
        for (byte page = 0; page < 3; page++)
        {
            if (link.Request(Wired, feature, 0, [0, page, 0]) is not { } r) continue;
            for (int bit = page == 0 ? 1 : 0; bit < 112; bit++)
                if ((r[2 + bit / 8] & 1 << bit % 8) != 0 && page * 112 + bit < 0xFF) zones.Add((byte)(page * 112 + bit));
        }
        return zones.ToArray();
    }

    static (byte Zone, int Place, byte Effect)[] Zones(LogitechHidpp link, byte feature, bool isNew, ushort wanted)
    {
        var list = new List<(byte, int, byte)>();
        int count = Math.Min((int)((isNew ? link.Request(Wired, feature, 0, [0xFF, 0xFF, 0]) : link.Request(Wired, feature, 0, [])) is { } i ? i[isNew ? 2 : 0] : 0), 16);
        for (byte zone = 0; zone < count; zone++)
        {
            if ((isNew ? link.Request(Wired, feature, 0, [zone, 0xFF, 0]) : link.Request(Wired, feature, 1, [zone])) is not { } z) continue;
            int place = isNew ? z[2] << 8 | z[3] : z[1] << 8 | z[2], effects = Math.Min((int)z[isNew ? 4 : 3], 32);
            for (byte e = 0; e < effects; e++)
            {
                if ((isNew ? link.Request(Wired, feature, 0, [zone, e, 0, 0]) : link.Request(Wired, feature, 2, [zone, e])) is not { } r || (r[2] << 8 | r[3]) != wanted) continue;
                list.Add((zone, place, e));
                break;
            }
        }
        return list.ToArray();
    }

    // harf ve rakamlar HID numarasından üç eksik, değiştirici tuşlar 0x68'den başlıyor
    static string KeyName(byte zone) => zone switch
    {
        0x99 => "Lighting",
        0x9B => "Key: Media Play/Pause",
        0x9C => "Key: Media Mute",
        0x9D => "Key: Media Next",
        0x9E => "Key: Media Previous",
        >= 0xB4 and <= 0xBC => $"Key: G{zone - 0xB3}",
        0xD2 => "Logo",
        _ => HidKeys.Names.TryGetValue((byte)(zone is >= 0x68 and <= 0x6F ? zone + 0x78 : zone + 3), out var key) ? "Key: " + key : $"LED {zone}",
    };

    static string[] Unique(IEnumerable<string> names)
    {
        var all = names.ToArray();
        var count = new Dictionary<string, int>();
        return all.Select(n =>
        {
            count[n] = count.GetValueOrDefault(n) + 1;
            return all.Count(x => x == n) > 1 ? $"{n} {count[n]}" : n;
        }).ToArray();
    }
}

// modeller\logitech.json; yalnızca kabloyla bağlı ürünler, alıcıdakiler OpenRGB'ye kalıyor
public sealed record LogitechModel(ushort Pid, string Name, DeviceType Type, (string Name, ushort Code)[] Board, bool Tried, string[] Also) : ILightModel
{
    public const ushort Vid = 0x046D;

    static readonly Lazy<LogitechModel[]> Loaded = new(Load);
    static readonly Lazy<FrozenDictionary<ushort, LogitechModel>> ByPid = new(() => All.ToFrozenDictionary(m => m.Pid));

    public static LogitechModel[] All => Loaded.Value;

    public static LogitechModel? Find(ushort pid) => ByPid.Value.GetValueOrDefault(pid);

    public string UsbId => $"{Vid:X4}:{Pid:X4}";
    public string Family => Name.Replace(" (wired)", "", StringComparison.OrdinalIgnoreCase);
    public IEnumerable<string> Detectors => Also.Prepend(Name);

    // uzun HID++ raporu; kullanım numarası sayfaya göre 0002, 0202 ya da 0602
    public static bool IsChannel(HidDevice.Collection? c) => c is { UsagePage: 0xFF00 or 0xFF43, Output: >= 20 } && (c.Usage & 0xFF) == 2;

    public static bool IsWide(HidDevice.Collection? c) => c is { UsagePage: 0xFF43, Usage: 0x0604, Output: >= 64 };

    sealed record File(Dictionary<string, BoardEntry> Boards, Entry[] Models);

    sealed record BoardEntry(bool NumberPad, Dictionary<string, string> More);

    sealed record Entry(string Usb, string Name, DeviceType Type = DeviceType.Mouse, string? Board = null, string[]? Also = null, bool Tried = false);

    static LogitechModel[] Load()
    {
        var file = ModelFile.Read<File>("logitech");
        var boards = file.Boards.ToDictionary(b => b.Key, b => HidKeys.Codes.OrderBy(k => k.Value)
            .Where(k => b.Value.NumberPad || k.Value is < 0x53 or > 0x63)
            .Select(k => ("Key: " + k.Key, (ushort)(0x0100 | k.Value)))
            .Concat(b.Value.More.Select(k => (k.Key, (ushort)ModelFile.Hex(k.Value)))).ToArray());
        return file.Models.Select(e => new LogitechModel(Convert.ToUInt16(e.Usb[5..], 16), e.Name, e.Type, e.Board == null ? [] : boards[e.Board], e.Tried, e.Also ?? [])).ToArray();
    }

    public RgbDevice Describe(string path, LogitechLights lights) => NativeDevice.Create(path, Name, "Logitech", Type, lights.LedNames);
}
