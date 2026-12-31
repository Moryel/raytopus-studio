using System.Collections.Frozen;
using System.Text.Json;
using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Native;

// Air: alıcı üzerinden; Two ve New: yeni klavyelerin paketleri; Ask: hangisi olduğu yazılım sürümüne bağlı
public enum SteelSeriesFamily
{
    Aerox, AeroxCable, AeroxAir, Rival3Air, Rival3, Rival5, Rival100, Rival300, Rival700, Sensei, Qck,
    ApexOld, ApexTen, ApexEight, Apex, ApexTwo, ApexNew, ApexAsk, ApexTwoAsk, ApexAir,
}

// modeller\steelseries.json; Codes: LED'in komuttaki numarası
public sealed record SteelSeriesModel(ushort Pid, string Name, DeviceType Type, SteelSeriesFamily Command, int Interface, bool VendorPage,
    string[] LedNames, byte[] Codes, bool Tried, string[] Also) : ILightModel
{
    public const ushort Vid = 0x1038;

    static readonly Lazy<SteelSeriesModel[]> Loaded = new(Load);
    static readonly Lazy<FrozenDictionary<ushort, SteelSeriesModel>> ByPid = new(() => All.ToFrozenDictionary(m => m.Pid));

    public static SteelSeriesModel[] All => Loaded.Value;

    public static SteelSeriesModel? Find(ushort pid) => ByPid.Value.GetValueOrDefault(pid);

    public string UsbId => $"{Vid:X4}:{Pid:X4}";
    public int LedCount => Codes.Length;
    public string Family => Name.Replace(" Wireless Wired", " Wireless").Replace(" (Old Firmware)", "").Replace(" (stm32)", "");
    public IEnumerable<string> Detectors => Also.Prepend(Name);

    public bool PerKey => Command >= SteelSeriesFamily.Apex;

    // komutların bir bölümü ya da hepsi özellik raporuyla gider; uzunluk rapor kimliğiyle, 0: gerekmiyor
    public int FeatureBytes => Command switch
    {
        SteelSeriesFamily.Aerox or SteelSeriesFamily.AeroxCable or SteelSeriesFamily.AeroxAir or SteelSeriesFamily.Rival3Air => 2,
        SteelSeriesFamily.Rival5 => 4 + 10 * 3,
        SteelSeriesFamily.Rival700 => 14,
        SteelSeriesFamily.Qck => 29,
        >= SteelSeriesFamily.Apex => 3 + LedCount * 4,
        _ => 0,
    };

    public bool NeedsOutput => Command is not (SteelSeriesFamily.Rival5 or SteelSeriesFamily.Rival700);

    // rapor kimliği hariç en uzun komut
    public int OutputBytes => Command switch
    {
        SteelSeriesFamily.Aerox => 11,
        SteelSeriesFamily.AeroxCable or SteelSeriesFamily.AeroxAir or SteelSeriesFamily.Rival3Air => 6,
        SteelSeriesFamily.Rival3 => 7,
        SteelSeriesFamily.Rival100 or SteelSeriesFamily.Rival300 => 5,
        SteelSeriesFamily.Sensei => 0x22,
        SteelSeriesFamily.ApexOld => 0x16,
        SteelSeriesFamily.ApexTen => 2 + 10 * 3,
        SteelSeriesFamily.ApexEight => 2 + 8 * 3,
        _ => 2,
    };

    public bool IsChannel(HidDevice.Collection? c) => c != null
        && (VendorPage ? c is { UsagePage: 0xFFC0, Usage: 1 } : c is not { UsagePage: 1, Usage: 2 or 6 })
        && c.Feature >= FeatureBytes && (!NeedsOutput || c.Output > OutputBytes);

    sealed record File(Dictionary<string, string> Codes, Dictionary<string, string[]> Keys, Dictionary<string, FamilyEntry> Families, Entry[] Models);

    sealed record FamilyEntry(DeviceType Type, int Interface, bool VendorPage = false, Dictionary<string, byte>? Leds = null);

    sealed record Entry(string Usb, string Name, SteelSeriesFamily Family, string? Keys = null, string[]? Also = null, bool Tried = false);

    static SteelSeriesModel[] Load()
    {
        var file = ModelFile.Read<File>("steelseries");
        return file.Models.Select(e =>
        {
            var f = file.Families[JsonNamingPolicy.CamelCase.ConvertName(e.Family.ToString())];
            var keys = e.Keys == null ? null : file.Keys[e.Keys].SelectMany(r => r.Split('|')).ToArray();
            return new SteelSeriesModel(Convert.ToUInt16(e.Usb[5..], 16), e.Name, f.Type, e.Family, f.Interface, f.VendorPage,
                keys?.Select(k => "Key: " + k).ToArray() ?? f.Leds!.Keys.ToArray(),
                keys?.Select(k => file.Codes.TryGetValue(k, out var own) ? (byte)ModelFile.Hex(own) : HidKeys.Codes[k]).ToArray() ?? f.Leds!.Values.ToArray(), e.Tried, e.Also ?? Array.Empty<string>());
        }).ToArray();
    }

    public RgbDevice Describe(string path) => NativeDevice.Create(path, Name, "SteelSeries", Type, LedNames);
}
