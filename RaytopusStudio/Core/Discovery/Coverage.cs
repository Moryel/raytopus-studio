using RaytopusStudio.Core.Native;

namespace RaytopusStudio.Core.Discovery;

public enum CoverageKind
{
    Controlled,
    Managed,
    NoLighting,
    Unsupported,
}

public sealed record CoverageEntry(UsbDeviceInfo Usb, CoverageKind Kind, string Source, string Detail);

public static class Coverage
{
    public const string Direct = "direct USB";

    public static List<CoverageEntry> Build(IReadOnlyList<UsbDeviceInfo> usb, IReadOnlyList<RgbDevice> devices, bool krakenConnected,
        IReadOnlyDictionary<string, string>? directErrors = null, Func<UsbDeviceInfo, (CoverageKind Kind, string Detail)>? whyDark = null)
    {
        var list = new List<CoverageEntry>();
        foreach (var u in usb)
        {
            var direct = devices.FirstOrDefault(d => d.Backend == DeviceBackend.Native && d.UsbId == u.Id);
            var orgb = devices.FirstOrDefault(d => d.Backend == DeviceBackend.OpenRgb && d.UsbId == u.Id);
            var lamp = devices.FirstOrDefault(d => d.Backend == DeviceBackend.Lamp && d.UsbId == u.Id);
            var icue = u.Vid == "1B1C" ? devices.FirstOrDefault(d => d.Backend == DeviceBackend.Icue && SameProduct(d.Name, u.Product)) : null;

            if (icue != null) list.Add(new(u, CoverageKind.Controlled, "iCUE", icue.Name));
            else if (direct != null) list.Add(new(u, CoverageKind.Controlled, Direct, direct.Name));
            else if (orgb != null && orgb.ColorCount > 0) list.Add(new(u, CoverageKind.Controlled, "OpenRGB", orgb.Name));
            else if (lamp != null) list.Add(new(u, CoverageKind.Controlled, T("Dynamic Lighting"), lamp.Name));
            else if (directErrors != null && directErrors.TryGetValue(u.Id, out var why)) list.Add(new(u, CoverageKind.Unsupported, Direct, why + T(" · will try again")));
            else if (orgb != null) list.Add(new(u, CoverageKind.Unsupported, "OpenRGB", T("OpenRGB found it but it reports no LEDs (zone sizes may not be entered)")));
            else if (u.Vid == "1E71" && u.Product.Contains("kraken", StringComparison.OrdinalIgnoreCase))
                list.Add(new(u, CoverageKind.Managed, "Kraken", krakenConnected ? T("Kraken plugin connected") : T("Kraken plugin connecting")));
            else if (Array.Find(CorsairKeyboardModel.All, m => m.ReceiverUsbId == u.Id) is { } keyboard)
                list.Add(usb.Any(x => x.Id == keyboard.UsbId)
                    ? new(u, CoverageKind.NoLighting, "", T("Wireless receiver: the keyboard is connected by cable right now"))
                    : new(u, CoverageKind.Unsupported, "", T("The keyboard doesn't accept colors while wireless and shows its own lighting. Set the switch on its back to Off and plug in the USB cable, and Raytopus will control its lighting")));
            else if (u.HasLampArray) list.Add(new(u, CoverageKind.Unsupported, T("Dynamic Lighting"),
                T("It reports Dynamic Lighting but Windows did not hand the device to Raytopus (Settings › Personalization › Dynamic Lighting)")));
            else
            {
                var (kind, detail) = whyDark?.Invoke(u) ?? (NoLighting(u.Product) is { } none ? (CoverageKind.NoLighting, none)
                    : (CoverageKind.Unsupported, T("Raytopus has no driver for it and no other source recognizes it (OpenRGB, Dynamic Lighting)")));
                list.Add(new(u, kind, "", detail));
            }
        }
        return list;
    }

    // null: anlaşılmıyor
    public static string? NoLighting(string product)
    {
        bool Has(params string[] words) => words.Any(w => product.Contains(w, StringComparison.OrdinalIgnoreCase));
        return Has("receiver", "slipstream", "dongle", "unifying", "lightspeed") ? T("Wireless receiver: lighting is controlled from the entry of the device connected to it")
            : Has("barracuda", "headset", "hub", "audio", "webcam", "microphone") ? T("This type of device has no lighting")
            : null;
    }

    public static bool SameProduct(string a, string b)
    {
        string na = ProductKey(a), nb = ProductKey(b);
        return na.Length >= 3 && nb.Length >= 3 && (na.Contains(nb) || nb.Contains(na));
    }

    // "K65 PLUS Wireless Receiver" -> "k65plus"
    public static string ProductKey(string name)
    {
        name = name.ToLowerInvariant();
        foreach (var w in new[] { "corsair", "wireless", "receiver", "keyboard", "rgb", "(unnamed)" }) name = name.Replace(w, "");
        return new string(name.Where(char.IsLetterOrDigit).ToArray());
    }
}
