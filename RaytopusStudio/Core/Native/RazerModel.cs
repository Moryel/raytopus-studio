using System.Collections.Frozen;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace RaytopusStudio.Core.Native;

public enum RazerCommand { Extended, Standard, Linear }

// modeller\razer.json; Interface: özellik raporunun USB arayüzü (MI_xx); Zones LED sırasıyla, adı "Void" olan bölgede LED yok
public sealed record RazerModel(ushort Pid, string Name, DeviceType Type, RazerCommand Command, int Interface, byte[] Ids, byte LedId, int Rows, int Cols,
    (string Name, int Leds)[] Zones, string[]? Keys, bool Tried) : ILightModel
{
    const string Gap = "Void";

    static readonly Lazy<(RazerModel[] Models, FrozenDictionary<ushort, int> MaxDpi)> Loaded = new(Load);
    static readonly Lazy<FrozenDictionary<ushort, RazerModel>> ByPid = new(() => All.ToFrozenDictionary(m => m.Pid));

    public static RazerModel[] All => Loaded.Value.Models;

    public static RazerModel? Find(ushort pid) => ByPid.Value.GetValueOrDefault(pid);

    // ışığı sürülmeyen fareler de var; bilinmeyende null
    public static int? MaxDpi(ushort pid) => Loaded.Value.MaxDpi.TryGetValue(pid, out int dpi) ? dpi : null;

    public string UsbId => $"1532:{Pid:X4}";

    // LED -> satır * sütun
    public int[] Cells { get; } = Places(Zones);

    public int LedCount => Cells.Length;

    // kablolu ve kablosuz kimliği ayrı olan ürünün ortak adı
    public string Family => Name.Replace(" (Wired)", "").Replace(" (Wireless)", "");

    public IEnumerable<string> Detectors => new[] { Name };

    static int[] Places((string Name, int Leds)[] zones)
    {
        var list = new List<int>();
        int at = 0;
        foreach (var (name, leds) in zones)
        {
            if (name != Gap) list.AddRange(Enumerable.Range(at, leds));
            at += leds;
        }
        return list.ToArray();
    }

    sealed record File(Dictionary<string, string[]> Keys, Entry[] Models, Dictionary<int, string[]> Dpi);

    sealed record Entry(string Usb, string Name, DeviceType Type, RazerCommand Command, int Interface, string[] Ids, byte Led, int Cols, Dictionary<string, int> Zones, string? Keys, int Rows = 1, bool Tried = false);

    static (RazerModel[], FrozenDictionary<ushort, int>) Load()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        using var s = typeof(RazerModel).Assembly.GetManifestResourceStream("modeller.razer.json") ?? throw new FileNotFoundException("modeller.razer.json");
        var file = JsonSerializer.Deserialize<File>(s, options)!;
        var models = file.Models.Select(e => new RazerModel(Convert.ToUInt16(e.Usb[5..], 16), e.Name, e.Type, e.Command, e.Interface,
            e.Ids.Select(i => byte.Parse(i, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray(), e.Led, e.Rows, e.Cols,
            e.Zones.Select(z => (z.Key, z.Value)).ToArray(), e.Keys == null ? null : KeyNames(file.Keys[e.Keys]), e.Tried)).ToArray();
        return (models, file.Dpi.SelectMany(d => d.Value.Select(pid => (Pid: Convert.ToUInt16(pid, 16), Max: d.Key))).ToFrozenDictionary(x => x.Pid, x => x.Max));
    }

    static string[] KeyNames(string[] rows) =>
        rows.SelectMany(r => r.Split('|')).Select(n => n.Length == 0 ? "" : n[0] == '*' && n.Length > 1 ? n[1..] : "Key: " + n).ToArray();

    public RgbDevice Describe(string path)
    {
        var d = new RgbDevice
        {
            Backend = DeviceBackend.Native, BackendId = path, Location = path,
            Name = Name, Vendor = "Razer", Type = Type, Description = T("Direct USB"),
            ColorCount = LedCount, LedNames = LedNames(),
            Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor, ColorMode = RgbMode.ColorsPerLed } },
        };
        foreach (var (name, leds) in Zones)
        {
            if (name == Gap) continue;
            int width = Keys != null && d.Zones.Count == 0 ? Cols : 0;
            d.Zones.Add(new RgbZone
            {
                Name = name, Type = width > 0 ? 2 : leds == 1 ? 0 : 1, LedCount = leds, LedsMin = leds, LedsMax = leds,
                MatrixWidth = width, MatrixHeight = width > 0 ? leds / width : 0, Matrix = width > 0 ? Enumerable.Range(0, leds).Select(i => (uint)i).ToArray() : null,
            });
        }
        d.BuildLayout();
        d.SaveBase();
        return d;
    }

    string[] LedNames() => (Keys ?? Enumerable.Empty<string>())
        .Concat(Zones.Skip(Keys == null ? 0 : 1).Where(z => z.Name != Gap).SelectMany(z => z.Leds == 1 ? new[] { z.Name } : Enumerable.Range(1, z.Leds).Select(i => $"{z.Name} LED {i}"))).ToArray();
}
