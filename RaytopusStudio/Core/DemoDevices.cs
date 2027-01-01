using RaytopusStudio.Core.Maps;
using RaytopusStudio.Core.Native;

namespace RaytopusStudio.Core;

public static class DemoDevices
{
    public static List<RgbDevice> Create()
    {
        RgbDevice Razer(ushort pid, double x, double y) => Copy(RazerModel.Find(pid)!.Describe("demo"), x, y, $"1532:{pid:X4}");
        var board = AuraLight.Describe("demo", new AuraConfig("demo", 5, 2, new[] { 120 }, 0, 1),
            new Dictionary<string, int> { [AuraLight.ArgbZone(0)] = 8 }, "ASUS ROG STRIX B550-F GAMING");
        return new()
        {
            Copy(CorsairKeyboardModel.Find(0x2B11)!.Describe("demo", iso: true), 84, 24, "1B1C:2B11"),
            Razer(0x022A, 24, 184),
            Razer(0x0C04, 448, 40),
            Razer(0x0099, 566, 92),
            Copy(board, 24, 384, "0B05:1939"),
            Device("Corsair VENGEANCE RGB RT", "Corsair", DeviceType.Dram, 272, 384, null, (T("Module 1"), 10), (T("Module 2"), 10), (T("Module 3"), 10), (T("Module 4"), 10)),
            Device("MSI GeForce RTX 4070 Ti Gaming X Trio", "MSI", DeviceType.Gpu, 408, 384, null, ("GPU", 34)),
            Copy(LightingNodeModel.Find(0x0C1A)!.Describe("demo", null), 408, 552, "1B1C:0C1A"),
        };
    }

    public static List<RgbDevice> Unknown()
    {
        static string[] Keys(List<KeySlot> plan) => plan.Select(s => "Key: " + s.Names[0]).ToArray();
        var full = Keys(KeyboardPlan.Full(iso: false));
        var small = Keys(KeyboardPlan.Compact60(iso: false));
        static RgbZone Zone(string name, int leds, int min) => new() { Name = name, Type = 1, LedCount = leds, LedsMin = min, LedsMax = Math.Max(leds, 120) };
        var board = Copy(new RgbDevice
        {
            Name = T("Unknown motherboard"), Vendor = T("Sample"), Type = DeviceType.Motherboard, ColorCount = 66,
            Zones = { new RgbZone { Name = "Onboard", Type = 1, LedCount = 4, LedsMin = 4, LedsMax = 4 }, new RgbZone { Name = "RGB Header", Type = 1, LedCount = 2, LedsMin = 2, LedsMax = 2 }, Zone("ARGB Header 1", 60, 0) },
            Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor, ColorMode = RgbMode.ColorsPerLed } },
        }, 24, 456);
        return new()
        {
            Device(T("Unknown full-size keyboard"), T("Sample"), DeviceType.Keyboard, 24, 24, full, ("Keyboard", full.Length)),
            Device(T("Unknown 60% keyboard"), T("Sample"), DeviceType.Keyboard, 448, 24, small, ("Keyboard", small.Length)),
            Device(T("Unknown mousepad"), T("Sample"), DeviceType.Mousemat, 24, 184, null, ("LED Strip", 15)),
            Device(T("Unknown mouse"), T("Sample"), DeviceType.Mouse, 136, 232, null, ("Logo", 1), ("Scroll Wheel", 1), ("Underglow", 12)),
            Device(T("Unknown headset"), T("Sample"), DeviceType.Headset, 376, 184, null, ("Left", 9), ("Right", 9)),
            Device(T("Unknown cooler"), T("Sample"), DeviceType.Cooler, 560, 184, null, ("Ring", 24), ("Logo", 1)),
            Device(T("Unknown graphics card"), T("Sample"), DeviceType.Gpu, 376, 384, null, ("GPU", 12)),
            board,
            Device(T("Unknown RAM"), T("Sample"), DeviceType.Dram, 272, 456, null, (T("Module 1"), 8), (T("Module 2"), 8)),
            Copy(new RgbDevice
            {
                Name = T("Unknown LED strip"), Vendor = T("Sample"), Type = DeviceType.LedStrip, ColorCount = 30,
                Zones = { new RgbZone { Name = "Strip", Type = 1, LedCount = 30, LedsMin = 30, LedsMax = 30 } },
                Modes = { new RgbMode { Name = "Static", Flags = RgbMode.FlagHasModeSpecificColor | RgbMode.FlagAutomaticSave, ColorMode = RgbMode.ColorsModeSpecific, ColorsMin = 1, ColorsMax = 1, Colors = new[] { new Rgb(255, 120, 20) } } },
            }, 376, 560),
            Device(T("Unknown microphone"), T("Sample"), DeviceType.Microphone, 704, 184, null, (T("Lighting"), 1)),
        };
    }

    static RgbDevice Device(string name, string vendor, DeviceType type, double x, double y, string[]? leds, params (string Name, int Count)[] zones) => Copy(new RgbDevice
    {
        Name = name, Vendor = vendor, Type = type, LedNames = leds ?? Array.Empty<string>(), ColorCount = zones.Sum(z => z.Count),
        Zones = zones.Select(z => new RgbZone { Name = z.Name, Type = z.Count == 1 ? 0 : 1, LedCount = z.Count, LedsMin = z.Count, LedsMax = z.Count }).ToList(),
        Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor, ColorMode = RgbMode.ColorsPerLed } },
    }, x, y);

    static RgbDevice Copy(RgbDevice d, double x, double y, string? usb = null)
    {
        var c = new RgbDevice
        {
            Backend = DeviceBackend.Demo, Location = "HID: demo" + (usb == null ? "" : $" vid_{usb[..4]}&pid_{usb[5..]}"), KeyOverride = d.Name + "|HID: demo", Description = T("Sample device"),
            Name = d.Name, Vendor = d.Vendor, Type = d.Type, Zones = d.Zones, ColorCount = d.ColorCount, LedNames = d.LedNames, Modes = d.Modes,
            DefaultX = x, DefaultY = y,
        };
        c.BuildLayout();
        return c;
    }
}
