using System.Text.RegularExpressions;
using RaytopusStudio.Core.Cooling;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Kraken;
using RaytopusStudio.Core.Native;
using RaytopusStudio.Core.Peripherals;

namespace RaytopusStudio.Core;

public sealed record Product
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public required DeviceType Type { get; init; }
    // USB ya da PCI kimliği
    public string? Id { get; init; }
    public RgbDevice? Light { get; init; }
    public PeripheralInfo? Peripheral { get; init; }
    public CoolingDevice? Cooling { get; init; }
    public bool IsKraken { get; init; }
    // ışığı var ama sürülemiyorsa nedeni
    public string? LightNote { get; init; }
    public int Count { get; init; } = 1;

    public const string KrakenKey = "kraken", BoardKey = "anakart";
}

public sealed record ProductSources(
    IReadOnlyList<RgbDevice> Lights,
    IReadOnlyList<PeripheralInfo> Peripherals,
    IReadOnlyList<CoolingDevice> Cooling,
    IReadOnlyList<CoverageEntry> Usb,
    IReadOnlyList<InternalPart> Parts)
{
    public Func<InternalPart, string> WhyDark { get; init; } = p => T($"Its lighting is controlled through {p.Needs}; {p.Needs} is closed right now");
}

public static class Products
{
    public static List<Product> Build(ProductSources s)
    {
        var list = new List<Product>();
        var cooling = s.Cooling.ToList();
        var parts = s.Parts.ToList();
        string? Needs(InternalPart? p) => p == null ? null : s.WhyDark(p);
        static T? Take<T>(List<T> from, Predicate<T> match) where T : class
        {
            int i = from.FindIndex(match);
            if (i < 0) return null;
            var x = from[i];
            from.RemoveAt(i);
            return x;
        }

        foreach (var d in s.Lights)
        {
            var part = Take(parts, p => p.Type == d.Type && (d.Type != DeviceType.Gpu || SameGpu(p.Name, d.Name)));
            bool kraken = d.UsbId?.StartsWith("1E71:", StringComparison.Ordinal) == true && d.Name.Contains("Kraken", StringComparison.OrdinalIgnoreCase);
            list.Add(new Product
            {
                Key = d.Key, Name = d.Name, Type = d.Type, Light = d, Id = d.UsbId ?? part?.Id, IsKraken = kraken,
                Peripheral = s.Peripherals.FirstOrDefault(p => p.Key == d.Key || d.UsbId != null && (p.Key == "razer|" + d.UsbId || p.Key == "steel|" + d.UsbId || p.Key == "rog|" + d.UsbId)),
                Cooling = d.Type switch
                {
                    DeviceType.Gpu => Take(cooling, c => c.IsGpu && SameGpu(c.Name, d.Name)),
                    DeviceType.Motherboard => Take(cooling, c => c.IsBoard),
                    _ when kraken => Take(cooling, c => c.IsKraken),
                    _ => null,
                },
            });
        }

        // kablosuz Corsair klavyesi aşağıda, alıcısıyla ekleniyor
        foreach (var p in s.Peripherals.Where(p => list.All(x => x.Peripheral != p) && !Array.Exists(CorsairKeyboardModel.All, m => m.Key == p.Key)))
            list.Add(new Product { Key = p.Key, Name = p.Name, Type = TypeOf(p.Name, UsbOf(p.Key), DeviceType.Mouse), Id = UsbOf(p.Key), Peripheral = p });

        foreach (var c in s.Usb)
        {
            string id = c.Usb.Id;
            if (c.Kind == CoverageKind.Controlled || list.Any(x => x.Id == id || x.Light?.UsbId == id)) continue;
            if (c.Usb.Vid == "1E71" && c.Usb.Product.Contains("Kraken", StringComparison.OrdinalIgnoreCase))
                list.Add(Kraken(id, c.Usb.Product, Take(cooling, x => x.IsKraken)));
            else if (Array.Find(CorsairKeyboardModel.All, m => m.ReceiverUsbId == id || m.UsbId == id) is { } k)
            {
                if (list.All(x => x.Key != k.Key))
                    list.Add(new Product { Key = k.Key, Name = k.Name, Type = DeviceType.Keyboard, Id = id, LightNote = c.Detail, Peripheral = s.Peripherals.FirstOrDefault(p => p.Key == k.Key) });
            }
            else
                list.Add(new Product
                {
                    Key = "usb|" + id, Name = DeviceDefinitions.Find(c.Usb.Product, id)?.Name ?? WithVendor(c.Usb), Type = TypeOf(c.Usb.Product, id, c.Usb.Kind ?? DeviceType.Unknown), Id = id,
                    LightNote = c.Kind == CoverageKind.Unsupported ? c.Detail : null,
                });
        }
        if (Take(cooling, c => c.IsKraken) is { } kc) list.Add(Kraken(null, kc.Name, kc));

        foreach (var c in cooling)
        {
            var part = c.IsGpu ? Take(parts, p => p.Type == DeviceType.Gpu && SameGpu(p.Name, c.Name)) : null;
            list.Add(new Product
            {
                Key = c.IsBoard ? Product.BoardKey : NvidiaCooling.SettingsKey(c.Name), Name = PartName(part) ?? c.Name, Id = part?.Id, Cooling = c,
                Type = c.IsBoard ? DeviceType.Motherboard : c.IsGpu ? DeviceType.Gpu : DeviceType.Cooler, LightNote = Needs(part),
            });
        }
        foreach (var p in parts)
            list.Add(new Product { Key = "parca|" + p.Name, Name = PartName(p)!, Type = p.Type, Id = p.Id, Count = p.Count, LightNote = Needs(p) });
        return list;
    }

    static Product Kraken(string? id, string name, CoolingDevice? cooling)
    {
        // soğutma kaynağı yalnızca adını biliyor
        id ??= KrakenDevice.Models.FirstOrDefault(m => m.Value == name) is { Value: not null } known ? $"{KrakenDevice.Vid:X4}:{known.Key:X4}" : null;
        return new()
        {
            Key = Product.KrakenKey, Type = DeviceType.Cooler, Id = id, IsKraken = true, Cooling = cooling,
            Name = id != null && KrakenDevice.Models.TryGetValue(Convert.ToUInt16(id[5..], 16), out var model) ? model : cooling?.Name ?? name,
        };
    }

    static string? PartName(InternalPart? p) => p == null ? null : DeviceDefinitions.Find(p.Name, p.Id)?.Name ?? p.Name;

    // "logi|046D:C548|1" -> "046D:C548"
    static string? UsbOf(string key) => Regex.Match(key, @"\|([0-9A-F]{4}:[0-9A-F]{4})") is { Success: true } m ? m.Groups[1].Value : null;

    static string WithVendor(UsbDeviceInfo u) =>
        u.Product.Contains(u.Vendor, StringComparison.OrdinalIgnoreCase) || u.Vendor.Contains('(') || u.Vendor == UsbScanner.UnknownVendor ? u.Product : $"{u.Vendor} {u.Product}";

    static string Chip(string name) => Regex.Replace(
        Regex.Match(name, @"\b(RTX|GTX|GT|RX|ARC)\s*[A-Z]?\d{3,4}(\s*(TI|SUPER|XTX|XT|GRE)\b)*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Value, @"\s+", "").ToUpperInvariant();

    // "NVIDIA GeForce RTX 4070 Ti" ile "MSI GeForce RTX 4070 Ti Gaming X Trio" aynı kart
    public static bool SameGpu(string a, string b) => Chip(a) is { Length: > 0 } x && Chip(b) is { Length: > 0 } y ? x == y
        : a.Contains(b, StringComparison.OrdinalIgnoreCase) || b.Contains(a, StringComparison.OrdinalIgnoreCase);

    static readonly (DeviceType Type, string[] Words)[] Words =
    {
        (DeviceType.Accessory, new[] { "receiver", "dongle", "unifying", "alıcı", "hub" }),
        (DeviceType.Mousemat, new[] { "firefly", "goliathus", "strider", "mousepad", "mouse pad", "mouse mat", "powerplay" }),
        (DeviceType.Headset, new[] { "barracuda", "blackshark", "hammerhead", "headset", "headphone", "kulaklık", "razer kraken", "nari", "virtuoso", "void", "hs80", "arctis" }),
        (DeviceType.Keyboard, new[] { "keyboard", "klavye", "keys", "blackwidow", "huntsman", "ornata", "cynosa", "deathstalker", "k65", "k70", "k95", "k100", "strix scope" }),
        (DeviceType.Mouse, new[] { "mouse", "fare", "mx master", "mx anywhere", "mx ergo", "mx vertical", "basilisk", "deathadder", "viper", "naga", "cobra", "orochi", "lancehead", "mamba" }),
        (DeviceType.Microphone, new[] { "seiren", "microphone", "mikrofon", "wave:" }),
        (DeviceType.Speaker, new[] { "leviathan", "nommo", "speaker" }),
        (DeviceType.Motherboard, new[] { "aura led", "mystic light", "motherboard" }),
        (DeviceType.Cooler, new[] { "kraken", "aio", "hydro", "liquid" }),
    };

    public static DeviceType TypeOf(string name, string? id, DeviceType otherwise)
    {
        if (DeviceDefinitions.Find(name, id)?.DeviceType is { } known) return known;
        string n = name.ToLowerInvariant();
        foreach (var (type, words) in Words) if (words.Any(w => n.Contains(w, StringComparison.Ordinal))) return type;
        return otherwise;
    }
}
