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
        foreach (var r in RazerModel.All)
            Add($"{r.Name}|USB 1532:{r.Pid:X4}", r.Name, r.Type, $"1532:{r.Pid:X4}", r.Type switch
            {
                DeviceType.Mouse => T("Lighting · DPI and stages · polling rate · wheel"),
                DeviceType.Keyboard => T("Lighting · Windows key lock"),
                _ => T("Lighting"),
            });
        foreach (var n in LightingNodeModel.All)
            Add($"{n.Name}|USB {LightingNodeModel.Vid:X4}:{n.Pid:X4}", n.Name, DeviceType.LedStrip, $"{LightingNodeModel.Vid:X4}:{n.Pid:X4}", n.Channels == 1 ? T("Lighting of connected fans") : T($"Lighting of fans and strips on {n.Channels} channels"), n.Pid == 0x0C1A ? null : never);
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
                DeviceType.Gpu => T("Temperature · fan, power and temperature limit with administrator rights"),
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
