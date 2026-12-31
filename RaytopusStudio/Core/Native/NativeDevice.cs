namespace RaytopusStudio.Core.Native;

static class NativeDevice
{
    // farede her ışık ayrı bölge, ötekilerde tek bölge
    public static RgbDevice Create(string path, string name, string vendor, DeviceType type, string[] leds)
    {
        var d = new RgbDevice
        {
            Backend = DeviceBackend.Native, BackendId = path, Location = path,
            Name = name, Vendor = vendor, Type = type, Description = T("Direct USB"),
            ColorCount = leds.Length, LedNames = leds,
            Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor, ColorMode = RgbMode.ColorsPerLed } },
        };
        if (type == DeviceType.Mouse && leds.Length <= 12)
            d.Zones.AddRange(leds.Select(n => new RgbZone { Name = n, Type = 0, LedCount = 1, LedsMin = 1, LedsMax = 1 }));
        else
            d.Zones.Add(new RgbZone { Name = type.ToString(), Type = 1, LedCount = leds.Length, LedsMin = leds.Length, LedsMax = leds.Length });
        d.BuildLayout();
        d.SaveBase();
        return d;
    }
}
