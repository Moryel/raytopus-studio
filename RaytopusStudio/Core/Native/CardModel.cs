using System.Collections.Frozen;

namespace RaytopusStudio.Core.Native;

public enum CardFamily
{
    // MsiLed: MsiTwo'nun LED LED sürülen kanalı
    Msi, MsiTwo, MsiLed, Aura, Palit, PalitTwo, Galax, GalaxTwo, Pny, EpicX, EpicXLarge, Colorful, ColorfulTwo, EvgaPascal, EvgaTuring, EvgaAmpere,
    // Fusion: tek bölge, FusionTwo: dört bölge, ötekiler 50 serisi
    Fusion, FusionTwo, FusionSingle, FusionGaming, FusionWater, FusionAorusWater, FusionMaster, FusionIce,
    // NVIDIA'nın kendi bölgeleri; NvidiaRgb: beyaz kanalı kullanılmaz
    Nvidia, NvidiaRgb,
}

// kartın sürülme yolu; aynı PCI kimliğiyle iki ayrı ışık denetleyicisi satılabiliyor, cevap veren kullanılır
public sealed record CardWay(CardFamily Family, byte Address);

public sealed record CardZone(string Name, int Leds = 1);

// Slots: bölgelerin karttaki sırası
public sealed record CardLayout(CardWay Way, IReadOnlyList<CardZone> Zones, int[] Slots)
{
    public int LedCount => Zones.Sum(z => z.Leds);
}

// modeller\nvidia.json; UsbId: PCI kimliği
public sealed record CardModel(string UsbId, string Name, CardWay[] Ways, bool Tried) : ILightModel
{
    static readonly Lazy<CardModel[]> Loaded = new(Load);
    static readonly Lazy<FrozenDictionary<string, CardModel>> ById = new(() => All.ToFrozenDictionary(m => m.UsbId, StringComparer.OrdinalIgnoreCase));

    public static CardModel[] All => Loaded.Value;

    public static CardModel? Find(string? id) => id == null ? null : ById.Value.GetValueOrDefault(id);

    // renkleri kendiliğinden kalıcı hafızasına yazan kartlar (Zotac, Manli) listeye alınmaz
    public string Vendor => Name.Split(' ')[0] is var first && first == "iGame" ? "Colorful" : first;

    public string Family => $"{Vendor} GeForce";

    // NVIDIA'nın bölgelerini OpenRGB'de tek algılayıcı buluyor
    public IEnumerable<string> Detectors => Ways[0].Family is CardFamily.Nvidia or CardFamily.NvidiaRgb ? ["Nvidia NvAPI Illumination"] : [Name];

    sealed record File(Entry[] Cards);

    sealed record Entry(string Id, string Name, CardFamily Family, string At = "0", bool Tried = false);

    static CardModel[] Load() => ModelFile.Read<File>("nvidia").Cards.GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
        .Select(g => new CardModel(g.Key, g.First().Name, g.Select(c => new CardWay(c.Family, (byte)ModelFile.Hex(c.At))).ToArray(), g.Any(c => c.Tried))).ToArray();

    // Location OpenRGB'ninkiyle aynı, kaynak değişince kullanıcının düzeni kaybolmaz
    public RgbDevice Describe(string path, int index, CardLayout layout)
    {
        var way = layout.Way;
        var d = new RgbDevice
        {
            Backend = DeviceBackend.Native, BackendId = path, Location = $"I2C: Nvidia NvAPI I2C on GPU {index}, address 0x{way.Address:X2}",
            Name = Name, Vendor = Vendor, Type = DeviceType.Gpu, Description = T("NVIDIA driver"), MaxFps = CardLight.FpsOf(way.Family), HoldSeconds = way.Family == CardFamily.MsiTwo ? 10 : 0,
            ColorCount = layout.LedCount,
            LedNames = layout.Zones.SelectMany(z => z.Leds == 1 ? [z.Name] : Enumerable.Range(1, z.Leds).Select(i => $"{z.Name} LED {i}")).ToArray(),
            Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor, ColorMode = RgbMode.ColorsPerLed } },
        };
        d.Zones.AddRange(layout.Zones.Select(z => new RgbZone { Name = z.Name, Type = z.Leds == 1 ? 0 : 1, LedCount = z.Leds, LedsMin = z.Leds, LedsMax = z.Leds }));
        d.BuildLayout();
        d.SaveBase();
        return d;
    }
}
