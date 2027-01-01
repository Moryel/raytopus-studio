using RaytopusStudio.Core.Kraken;
using RaytopusStudio.Core.Native;

namespace RaytopusStudio.Core;

public sealed record SupportedProduct(Product Product, string Manages, RgbDevice? Drawing = null, string? Untried = null)
{
    public RgbDevice Picture() => Drawing ?? DeviceShapes.Picture(Product);
}

public static class SupportedProducts
{
    public static List<SupportedProduct> All()
    {
        var list = new List<SupportedProduct>();
        string never = T("Not tried on a real one yet");
        void Add(string key, string name, DeviceType type, string? id, string manages, string? untried = null) =>
            list.Add(new(new Product { Key = key, Name = name, Type = type, Id = id, IsKraken = type == DeviceType.Cooler }, manages, Untried: untried));

        foreach (var k in CorsairKeyboardModel.All) Add(k.Key, k.Name, DeviceType.Keyboard, k.UsbId, T("Battery · lighting and volume knob over the cable"));
        foreach (var r in RazerModel.All.Where(r => r.Tried))
            Add($"{r.Name}|USB {r.UsbId}", r.Name, r.Type, r.UsbId, r.Type switch
            {
                DeviceType.Mouse => T("Lighting · DPI and stages · polling rate · wheel"),
                DeviceType.Keyboard => T("Lighting · Windows key lock"),
                _ => T("Lighting"),
            });
        foreach (var n in LightingNodeModel.All.Where(HasCard))
            Add($"{n.Name}|USB {n.UsbId}", n.Name, DeviceType.LedStrip, n.UsbId, n.Channels == 1 ? T("Lighting of connected fans") : T($"Lighting of fans and strips on {n.Channels} channels"), n.Tried ? null : never);
        list.Add(new(new Product { Key = "ql120", Name = "Corsair QL120 RGB", Type = DeviceType.LedStrip }, T("Lighting · when connected to a Lighting Node"), Ql120()));
        foreach (var (pid, name) in KrakenDevice.Models)
            Add(Product.KrakenKey + pid, name, DeviceType.Cooler, $"{KrakenDevice.Vid:X4}:{pid:X4}", T("Pump and fan curve · screen · liquid temperature"), pid == 0x300E ? T("Pump, fan and screen control not tried yet") : never);

        // sürücüsü olmayan ama çizimi olan modeller
        foreach (var def in DeviceDefinitions.All.Where(d => d.SourcePath?.StartsWith(DeviceDefinitions.BuiltInFolder, StringComparison.OrdinalIgnoreCase) == true))
        {
            string? id = def.Match.Usb.FirstOrDefault() ?? def.Match.Pci?.FirstOrDefault();
            if (list.Any(x => DeviceDefinitions.Describes(def, x.Product.Name, x.Product.Id))) continue;
            var type = def.DeviceType ?? DeviceType.Unknown;
            Add("model|" + def.Name, def.Name, type, id, type switch
            {
                DeviceType.Motherboard => T("Lighting · fan curves with administrator rights"),
                DeviceType.Gpu => id != null && CardModel.Find(id) != null ? T("Lighting · temperature · fan, power and temperature limit with administrator rights") : T("Temperature · fan, power and temperature limit with administrator rights"),
                DeviceType.Mouse => T("DPI · wheel · haptics · battery"),
                DeviceType.Dram => T("Lighting while iCUE is open"),
                DeviceType.Headset => T("Recognized; battery and settings can't be read yet"),
                _ => T("Lighting"),
            }, type switch
            {
                DeviceType.Motherboard => T("Fan control not tried yet"),
                DeviceType.Gpu => T("Fan and limit control not tried yet"),
                DeviceType.Mouse => never,
                _ => null,
            });
        }
        return list;
    }

    static bool HasCard(ILightModel m) => m.Tried || DeviceDefinitions.All.Any(d => d.Match.Usb.Contains(m.UsbId, StringComparer.OrdinalIgnoreCase) || d.Match.Pci?.Contains(m.UsbId, StringComparer.OrdinalIgnoreCase) == true);

    // ışığı sürülür ama gerçeğinde denenmedi, çizimi de yok
    public static List<string> Untried() => LightModels.All.Where(m => !HasCard(m)).Select(m => m.Family).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();

    static RgbDevice Ql120()
    {
        const int n = Maps.DeviceDrawing.QlLeds;
        var d = new RgbDevice
        {
            Backend = DeviceBackend.Demo, Name = "Corsair QL120 RGB", Vendor = "Corsair", Type = DeviceType.LedStrip, ColorCount = n,
            Zones = { new RgbZone { Name = "Fan", Type = 1, LedCount = n, LedsMin = n, LedsMax = n } },
        };
        DeviceShapes.Apply(d);
        return d;
    }
}
