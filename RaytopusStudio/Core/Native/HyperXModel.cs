using System.Collections.Frozen;
using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Native;

// Planes: kırmızı, yeşil ve mavi ayrı komutlarda; Numbered, Eve, QuadcastTwo: numaralı parçalar
public enum HyperXFamily
{
    Board, Small, EliteTwo, Mat, MatOld, Microphone, Haste, Surge, Core, Raid, Planes, Dart, DartAir, OriginsCore, Numbered, Eve, QuadcastTwo,
}

// modeller\hyperx.json; Codes: LED'in komuttaki yeri
public sealed record HyperXModel(string UsbId, string Name, DeviceType Type, HyperXFamily Command, int Interface, ushort Page, string[] LedNames, int[] Codes, bool Tried) : ILightModel
{
    static readonly Lazy<HyperXModel[]> Loaded = new(Load);
    static readonly Lazy<FrozenDictionary<string, HyperXModel>> ById = new(() => All.ToFrozenDictionary(m => m.UsbId, StringComparer.OrdinalIgnoreCase));

    public static HyperXModel[] All => Loaded.Value;

    // 03F0 HP'nin, HyperX olmayan ürünleri de var
    public static HyperXModel? Find(ushort vid, ushort pid) => ById.Value.GetValueOrDefault($"{vid:X4}:{pid:X4}");

    public int LedCount => Codes.Length;
    public string Family => Name.Replace(" (HP)", "").Replace(" (Wired)", "").Replace(" (Wireless)", "");
    public IEnumerable<string> Detectors => [Name];

    public bool UsesOutput => Command >= HyperXFamily.Dart;

    // rapor kimliğiyle
    public int FeatureBytes => UsesOutput ? 0 : Command is HyperXFamily.Surge or HyperXFamily.Core or HyperXFamily.Raid or HyperXFamily.Planes ? 264 : 65;

    public bool IsChannel(HidDevice.Collection? c) => c != null
        && (Page != 0 ? c.UsagePage == Page : c is not { UsagePage: 1, Usage: 2 or 6 })
        && (UsesOutput ? c.Output >= 64 : c.Feature >= FeatureBytes);

    sealed record File(Dictionary<string, Dictionary<string, string>> Leds, Dictionary<string, FamilyEntry> Families, Entry[] Models);

    sealed record FamilyEntry(DeviceType Type, int Interface, string? Page = null, int Strip = 0, Dictionary<string, int>? Leds = null);

    sealed record Entry(string Usb, string Name, HyperXFamily Family, string? Leds = null, int Strip = 0, string? Page = null, bool Tried = false);

    static HyperXModel[] Load()
    {
        var file = ModelFile.Read<File>("hyperx");
        var boards = file.Leds.ToDictionary(b => b.Key, b => b.Value.ToDictionary(l => l.Key, l => ModelFile.Hex(l.Value)));
        return file.Models.Select(e =>
        {
            var f = file.Families[System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(e.Family.ToString())];
            var leds = e.Leds != null ? boards[e.Leds]
                : Enumerable.Range(0, e.Strip > 0 ? e.Strip : f.Strip).ToDictionary(i => $"LED {i + 1}", i => i).Concat(f.Leds ?? new()).ToDictionary();
            return new HyperXModel(e.Usb, e.Name, f.Type, e.Family, f.Interface, (ushort)ModelFile.Hex(e.Page ?? f.Page ?? "0"), leds.Keys.ToArray(), leds.Values.ToArray(), e.Tried);
        }).ToArray();
    }

    public RgbDevice Describe(string path) => NativeDevice.Create(path, Name, "HyperX", Type, LedNames);
}
