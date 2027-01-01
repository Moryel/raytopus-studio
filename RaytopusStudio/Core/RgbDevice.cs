using System.Text.RegularExpressions;
using RaytopusStudio.Core.Maps;

namespace RaytopusStudio.Core;

public enum DeviceType
{
    Motherboard = 0, Dram = 1, Gpu = 2, Cooler = 3, LedStrip = 4, Keyboard = 5, Mouse = 6,
    Mousemat = 7, Headset = 8, HeadsetStand = 9, Gamepad = 10, Light = 11, Speaker = 12,
    Virtual = 13, Storage = 14, Case = 15, Microphone = 16, Accessory = 17, Keypad = 18, Unknown = 19,
}

public sealed class RgbZone
{
    public string Name { get; init; } = "";
    public int Type { get; init; }
    public int LedCount { get; init; }
    // Min != Max: boyutlandırılabilir bölge (ARGB)
    public int LedsMin { get; init; }
    public int LedsMax { get; init; }
    public bool IsResizable => LedsMax > LedsMin;
    public int StartIndex { get; set; }
    public int MatrixWidth { get; init; }
    public int MatrixHeight { get; init; }
    // 0xFFFFFFFF: boş hücre
    public uint[]? Matrix { get; init; }
}

public sealed class RgbMode
{
    public const uint FlagHasPerLedColor = 1 << 5;
    public const uint FlagHasModeSpecificColor = 1 << 6;
    public const uint FlagAutomaticSave = 1 << 9;
    public const uint ColorsPerLed = 1;
    public const uint ColorsModeSpecific = 2;

    public string Name { get; set; } = "";
    public int Value { get; set; }
    public uint Flags { get; set; }
    public uint SpeedMin { get; set; }
    public uint SpeedMax { get; set; }
    public uint BrightnessMin { get; set; }
    public uint BrightnessMax { get; set; }
    public uint ColorsMin { get; set; }
    public uint ColorsMax { get; set; }
    public uint Speed { get; set; }
    public uint Brightness { get; set; }
    public uint Direction { get; set; }
    public uint ColorMode { get; set; }
    public Rgb[] Colors { get; set; } = Array.Empty<Rgb>();

    public bool HasPerLedColor => (Flags & FlagHasPerLedColor) != 0;
    public bool HasModeColor => (Flags & FlagHasModeSpecificColor) != 0 && ColorsMax > 0;
    public bool AutoSaves => (Flags & FlagAutomaticSave) != 0;
    public bool IsDirect => Name.Equals("Direct", StringComparison.OrdinalIgnoreCase) && HasPerLedColor;

    public RgbMode WithSingleColor(Rgb c)
    {
        var copy = (RgbMode)MemberwiseClone();
        int n = (int)Math.Clamp(Math.Max(1, Colors.Length), Math.Max(1, ColorsMin), Math.Max(1, ColorsMax));
        copy.Colors = Enumerable.Repeat(c, n).ToArray();
        copy.ColorMode = ColorsModeSpecific;
        return copy;
    }

    public RgbMode WithPerLed()
    {
        var copy = (RgbMode)MemberwiseClone();
        copy.ColorMode = ColorsPerLed;
        return copy;
    }
}

public enum DeviceBackend
{
    OpenRgb, Icue, Demo, Lamp,
    Native,
}

public sealed class RgbDevice
{
    public DeviceBackend Backend { get; init; } = DeviceBackend.OpenRgb;
    public string BackendId { get; init; } = "";

    // -1: demo
    public int Index { get; init; } = -1;
    public DeviceType Type { get; init; }
    public string Name { get; init; } = "";
    public string Vendor { get; init; } = "";
    public string Description { get; init; } = "";
    public string Location { get; init; } = "";
    public string Serial { get; init; } = "";
    public string? Note { get; init; }
    public List<RgbMode> Modes { get; init; } = new();
    public int ActiveMode { get; init; }
    public List<RgbZone> Zones { get; init; } = new();
    public int ColorCount { get; init; }
    // yavaş kartlar; 0: kaynağın hızı
    public int MaxFps { get; init; }
    // sn; her renkte ışığı yeniden başlayan cihaz, hareketli efektte rengi bundan sık değişmez; 0: akıcı
    public double HoldSeconds { get; init; }
    public string[] LedNames { get; init; } = Array.Empty<string>();

    public double? DefaultX { get; init; }
    public double? DefaultY { get; init; }
    public int DefaultRotation { get; init; }

    // USB konumu takıldığı porta göre değişiyor, kimlik bu yüzden ad + VID:PID + arayüz
    public string Key => KeyOverride ?? (_key ??= Backend switch
    {
        DeviceBackend.Icue => $"icue|{BackendId}",
        DeviceBackend.Lamp => $"lamp|{BackendId}",
        _ when UsbId is { } usb => $"{Name}|USB {usb}{UsbInterface}{(Duplicate > 0 ? $"#{Duplicate + 1}" : "")}",
        _ => $"{Name}|{Location}",
    });
    string? _key;

    // aynı cihaz iki kaynakta da varsa (iCUE ve USB) ortak anahtar
    public string? KeyOverride { get; set; }

    // porta bağlı eski kimlik, kayıtları taşımak için
    public string LegacyKey => $"{Name}|{Location}";

    public int Duplicate { get => _duplicate; set { _duplicate = value; _key = null; } }
    int _duplicate;

    public string UsbInterface { get { ParseLocation(); return _usbInterface!; } }

    string? _usbInterface, _usbId;

    void ParseLocation()
    {
        if (_usbInterface != null) return;
        var id = Regex.Match(Location, @"vid_([0-9a-f]{4})&pid_([0-9a-f]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        _usbId = id.Success ? $"{id.Groups[1].Value.ToUpperInvariant()}:{id.Groups[2].Value.ToUpperInvariant()}" : null;
        var mi = Regex.Match(Location, @"&mi_([0-9a-f]{2})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        _usbInterface = mi.Success ? ":MI" + mi.Groups[1].Value.ToUpperInvariant() : "";
    }

    // aynı modelden iki cihaz varsa yalnızca tam konum eşleşir
    public bool IsLegacyKeyOf(string key, bool hasTwins)
    {
        if (key == LegacyKey) return true;
        if (hasTwins || UsbId is not { } usb || !key.StartsWith(Name + "|", StringComparison.Ordinal)) return false;
        string loc = key[(Name.Length + 1)..];
        if (loc.StartsWith("USB ", StringComparison.Ordinal)) return false; // yeni biçim
        var m = Regex.Match(loc, @"vid_([0-9a-f]{4})&pid_([0-9a-f]{4})(?:&mi_([0-9a-f]{2}))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!m.Success) return false;
        string id = $"{m.Groups[1].Value.ToUpperInvariant()}:{m.Groups[2].Value.ToUpperInvariant()}";
        string mi = m.Groups[3].Success ? ":MI" + m.Groups[3].Value.ToUpperInvariant() : "";
        return id == usb && mi == UsbInterface;
    }

    public static void AssignDuplicates(IEnumerable<RgbDevice> devices)
    {
        foreach (var group in devices.Where(d => d.Backend is DeviceBackend.OpenRgb or DeviceBackend.Native && d.UsbId != null)
                     .GroupBy(d => (d.Backend, d.Name, d.UsbId, d.UsbInterface)))
        {
            int i = 0;
            foreach (var d in group.OrderBy(d => string.IsNullOrWhiteSpace(d.Serial) ? 1 : 0).ThenBy(d => d.Serial, StringComparer.Ordinal).ThenBy(d => d.Index).ThenBy(d => d.Location, StringComparer.OrdinalIgnoreCase))
                d.Duplicate = i++;
        }
    }

    public bool HasSdkLayout => Backend is DeviceBackend.Icue or DeviceBackend.Lamp;

    public bool IsSlowBus =>
        Location.StartsWith("I2C", StringComparison.OrdinalIgnoreCase) ||
        Location.Contains("SMBus", StringComparison.OrdinalIgnoreCase);

    public string? UsbId { get { ParseLocation(); return _usbId; } }

    // yöneticinin iş parçacığında yazılır
    public string? Fault { get; set; }
    public string? Notice { get; set; }

    public (double X, double Y)[] LocalPoints { get; private set; } = Array.Empty<(double, double)>();
    public double Width { get; private set; }
    public double Height { get; private set; }
    public LedShape[] LedShapes { get; private set; } = Array.Empty<LedShape>();
    // klavye ızgarasının boş hücreleri
    public bool HasLed(int i) => LedShapes[i].Form != LedForm.None;
    public int RealLeds => LedShapes.Length == ColorCount ? LedShapes.Count(s => s.Form != LedForm.None) : ColorCount;
    public List<OutlinePart> Outline { get; } = new();
    public List<(string Name, int[] Leds)> Groups { get; } = new();
    public string? ShapeName { get; set; }

    const int LineWrap = 24;

    public void BuildLayout()
    {
        var pts = new (double X, double Y)[ColorCount];
        var placed = new bool[ColorCount];
        double y = 0;
        int start = 0;
        foreach (var z in Zones)
        {
            z.StartIndex = start;
            int count = Math.Min(z.LedCount, Math.Max(0, ColorCount - start));
            double zoneH = 0;
            if (z.Matrix is { } m && z.MatrixWidth > 0 && z.MatrixHeight > 0)
            {
                for (int r = 0; r < z.MatrixHeight; r++)
                    for (int c = 0; c < z.MatrixWidth; c++)
                    {
                        uint v = m[r * z.MatrixWidth + c];
                        if (v == 0xFFFFFFFF || v >= count) continue;
                        int gi = start + (int)v;
                        if (placed[gi]) continue;
                        pts[gi] = (c + 0.5, y + r + 0.5);
                        placed[gi] = true;
                    }
                zoneH = z.MatrixHeight;
                int extra = 0;
                for (int j = 0; j < count; j++)
                    if (!placed[start + j])
                    {
                        pts[start + j] = (extra % LineWrap + 0.5, y + zoneH + extra / LineWrap + 0.5);
                        placed[start + j] = true;
                        extra++;
                    }
                if (extra > 0) zoneH += (extra + LineWrap - 1) / LineWrap;
            }
            else
            {
                for (int j = 0; j < count; j++)
                {
                    pts[start + j] = (j % LineWrap + 0.5, y + j / LineWrap + 0.5);
                    placed[start + j] = true;
                }
                zoneH = count == 0 ? 0 : (count + LineWrap - 1) / LineWrap;
            }
            if (zoneH > 0) y += zoneH + 0.4;
            start += z.LedCount;
        }
        int rest = 0;
        for (int i = 0; i < ColorCount; i++)
            if (!placed[i]) { pts[i] = (rest % LineWrap + 0.5, y + rest / LineWrap + 0.5); rest++; }
        if (rest > 0) y += (rest + LineWrap - 1) / LineWrap + 0.4;

        LocalPoints = pts;
        LedShapes = Dots(ColorCount);
        Width = pts.Length == 0 ? 1 : Math.Max(1, pts.Max(p => p.X + 0.5));
        Height = Math.Max(1, y - 0.4);
    }

    static LedShape[] Dots(int n) => Enumerable.Repeat(LedShape.Dot(.8), n).ToArray();

    (double X, double Y)[]? _basePoints;
    double _baseW, _baseH;

    public void SaveBase()
    {
        _basePoints = ((double X, double Y)[])LocalPoints.Clone();
        _baseW = Width;
        _baseH = Height;
    }

    public void RestoreBase()
    {
        if (_basePoints == null)
        {
            if (LocalPoints.Length != ColorCount) BuildLayout(); // katman LED yerlerini bildirmemiş
            SaveBase();
            return;
        }
        LocalPoints = ((double X, double Y)[])_basePoints.Clone();
        LedShapes = Dots(ColorCount);
        Width = _baseW;
        Height = _baseH;
    }

    public void SetShape((double X, double Y)[] points, double width, double height, LedShape[]? shapes = null)
    {
        if (points.Length != ColorCount) return;
        if (shapes is { } s && s.Length == ColorCount) LedShapes = s;
        else if (LedShapes.Length != ColorCount) LedShapes = Dots(ColorCount);
        LocalPoints = points;
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
    }

    public static string TypeLabel(DeviceType t) => t switch
    {
        DeviceType.Motherboard => T("Motherboard"),
        DeviceType.Dram => T("RAM"),
        DeviceType.Gpu => T("Graphics Card"),
        DeviceType.Cooler => T("Cooler"),
        DeviceType.LedStrip => T("LED Strip"),
        DeviceType.Keyboard => T("Keyboard"),
        DeviceType.Mouse => T("Mouse"),
        DeviceType.Mousemat => T("Mousepad"),
        DeviceType.Headset => T("Headset"),
        DeviceType.HeadsetStand => T("Headset Stand"),
        DeviceType.Gamepad => T("Gamepad"),
        DeviceType.Light => T("Light"),
        DeviceType.Speaker => T("Speaker"),
        DeviceType.Virtual => T("Virtual"),
        DeviceType.Storage => T("Storage"),
        DeviceType.Case => T("Case"),
        DeviceType.Microphone => T("Microphone"),
        DeviceType.Accessory => T("Accessory"),
        DeviceType.Keypad => T("Keypad"),
        _ => T("Unknown"),
    };
}
