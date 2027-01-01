using RaytopusStudio.Core.Discovery;

namespace RaytopusStudio.Core.Control;

public enum ControlOverride { Auto, Live, Static, Off }

public enum ControlKind
{
    Live,
    Static,
    Paused,
    Off,
    Unsupported,
}

public sealed record ControlDecision(
    ControlKind Kind,
    string Label,
    string Reason,
    int Fps = 0,
    int ModeIndex = -1,
    double MinIntervalSeconds = 0,
    string? Via = null)
{
    public const string ViaChroma = "chroma";
    public bool Sends => Kind is ControlKind.Live or ControlKind.Static;
    public bool Faulted { get; init; }
    // her renk değişikliği cihazın kalıcı hafızasına yazılıyor
    public bool Permanent { get; init; }
}

// aynı cihaza yazan üretici programı açıksa duraklar, titremenin ana sebebi bu
// kalıcı hafıza yaklaşık 10.000 yazmaya dayanıyor, 30 sn'de bir yazmak onu dört günde bitirir
public static class DeviceRules
{
    public const int UsbFps = 30;
    public const int SlowBusFps = 15;

    // aynı cihazı yöneten başka katman ("iCUE eklentisi")
    public static ControlDecision Decide(RgbDevice d, ControlOverride ov, bool ignoreConflict, IReadOnlySet<string> runningApps,
        string? managedBy = null, bool chroma = false, bool lampAvailable = false)
    {
        var dec = DecideCore(d, ov, ignoreConflict, runningApps, managedBy, chroma, lampAvailable);
        // karar değişmez, cihaz cevap verince ışık geri gelir
        return d.Fault is { } fault && dec.Sends && dec.Via == null
            ? dec with { Label = T("Not responding · trying again"), Reason = T($"The device is not answering right now: {fault}. Raytopus tries again every few seconds; the light comes back on its own once it works."), Faulted = true }
            : dec;
    }

    static ControlDecision DecideCore(RgbDevice d, ControlOverride ov, bool ignoreConflict, IReadOnlySet<string> runningApps,
        string? managedBy, bool chroma, bool lampAvailable)
    {
        bool native = d.Backend == DeviceBackend.Native;
        if (ov == ControlOverride.Off)
            return new(ControlKind.Off, T("Off"), T("You turned this device off in its control mode. Raytopus Studio sends nothing to it."));

        if (managedBy != null)
            return new(ControlKind.Off, T($"Managed by {managedBy}"),
                T($"This device also shows up through {managedBy} and is controlled from there. Writing to the same device in two ways causes flicker, so sending through OpenRGB is off."));

        if (d.Backend == DeviceBackend.Lamp)
        {
            if (d.ColorCount == 0)
                return new(ControlKind.Unsupported, T("0 lamps"), T("The device reports no lamps in Dynamic Lighting."));
            if (!lampAvailable)
                return new(ControlKind.Paused, T("On hold · Windows"),
                    T("This device is managed by Windows Dynamic Lighting. Windows only gives control to the app in front or to the background app chosen in Settings > Personalization > Dynamic Lighting. It goes live on its own when the Raytopus window comes to the front. If \"Use Dynamic Lighting on my devices\" is off in Settings, turn it on too."));
            return new(ControlKind.Live, T($"Live · Dynamic Lighting · {UsbFps} FPS"),
                T("The device supports the Windows 11 Dynamic Lighting standard: it reported its own LED positions, and colors go straight through Windows without the vendor's software."), UsbFps, 0);
        }

        if (d.Backend == DeviceBackend.Icue)
        {
            if (d.ColorCount == 0)
                return new(ControlKind.Unsupported, "0 LED",
                    T("iCUE reports no LEDs for this device. If it is a fan channel, set the type and number of fans in iCUE, then press \"Rescan\"."));
            if (ov == ControlOverride.Static)
                return new(ControlKind.Static, T("Static color · iCUE"),
                    T("You chose static color mode. The color is sent through the iCUE SDK only when it changes."), 0, 0, 2);
            return new(ControlKind.Live, T($"Live · iCUE · {UsbFps} FPS"),
                T("This device is controlled through Corsair's official iCUE SDK. Raytopus took exclusive lighting control of it from iCUE: iCUE stops its own effect, so they don't conflict. When Raytopus closes, control goes back to iCUE."), UsbFps, 0);
        }

        if (d.ColorCount == 0 && d.Zones.Count == 0)
        {
            var holder = VendorSoftware.ConflictFor(d.Vendor, d.Name, runningApps);
            return new(ControlKind.Unsupported, T("Detection incomplete"),
                T("OpenRGB found this controller but could not read its configuration: it reports no zones (its name and location are empty too). ") +
                (holder != null
                    ? T($"The most common reason is {holder}: it was holding the device while OpenRGB started. Close {holder} completely") +
                      (holder == "Armoury Crate" ? T(" (also stop \"LightingService\" in Services)") : "") + T(" and press \"Rescan\".")
                    : T("Press \"Rescan\". If the problem continues, the device's vendor software may be running in the background.")));
        }

        if (d.ColorCount == 0 && d.Zones.Any(z => z.IsResizable))
            return new(ControlKind.Unsupported, T("0 LED · enter sizes"),
                T("This device does not report how many LEDs are connected to its ARGB / fan channels. In the \"Zones\" section below, enter the LED count for each channel (e.g. 3 fans × 8 LEDs = 24) and press \"Apply\". Raytopus remembers these numbers."));

        if (d.ColorCount == 0)
            return new(ControlKind.Unsupported, "0 LED",
                T("OpenRGB found this device but it reports no LEDs. That's normal if nothing with lighting is connected to its channels; if something is, press \"Rescan\"."));

        var conflict = VendorSoftware.ConflictFor(d.Vendor, d.Name, runningApps);
        if (chroma && conflict == "Razer Synapse" && !ignoreConflict)
            return new(ControlKind.Live, T($"Live · Razer Chroma · {UsbFps} FPS"),
                T("Razer Synapse is open. Two programs writing to the same device would cause flicker, so colors are sent through Razer's official Chroma SDK, on Synapse's own channel. Raytopus Studio shows up in the \"Chroma Apps\" list in Synapse. When Raytopus closes, Synapse goes back to its own effect. Note: Chroma writes to all Razer devices of the same type at once (e.g. all mice)."),
                UsbFps, -1, 0, ControlDecision.ViaChroma);
        if (conflict != null && !ignoreConflict)
            return new(ControlKind.Paused, T($"Conflict: {conflict}"),
                T($"{conflict} is open and writes to this device too. When two programs write at once, the lights flicker or flash. ") +
                (conflict == "iCUE" && native
                    ? T("While iCUE is open this device is controlled through iCUE. If the connection isn't made, enable the SDK in iCUE settings; when iCUE closes, Raytopus controls the device directly.")
                    : conflict == "iCUE"
                    ? T("This device does not show up in the iCUE plugin. If iCUE recognizes it, enable the iCUE SDK and press \"Rescan\"; if not, close iCUE or check \"Ignore conflict\".")
                    : T($"Close {conflict} completely (exit it from the system tray too) or check \"Ignore conflict\".")));

        int direct = d.Modes.FindIndex(m => m.IsDirect);
        int staticMode = FindStaticMode(d);
        bool directOk = direct >= 0 && !d.Modes[direct].AutoSaves;

        if (d.HoldSeconds > 0 && directOk && ov != ControlOverride.Live)
            return new(ControlKind.Static, T("Static color"),
                T($"This card restarts its lighting on every color change, so moving effects stutter on it. It shows a single color instead: a still color is applied right away, and during moving effects it changes at most once every {d.HoldSeconds:0} s. To see every change anyway, choose live mode. Nothing is written to the card's permanent memory."),
                0, direct, d.HoldSeconds);

        if (ov != ControlOverride.Static && directOk)
        {
            int fps = d.MaxFps > 0 ? Math.Min(UsbFps, d.MaxFps) : d.IsSlowBus ? SlowBusFps : UsbFps;
            string reason = native && d.Type == DeviceType.Gpu
                ? T("Raytopus controls the card's lighting itself, through the NVIDIA driver, with no other program in between. Only colors that change are sent, and nothing is written to the card's permanent memory.")
                : native
                ? T("Raytopus controls this device with its own driver, straight over USB with no other program in between. Only frames that change are sent, and nothing is written to the device's permanent memory.")
                : T("The device supports \"Direct\" mode, so the effect is sent frame by frame. Only frames that change are sent.");
            if (d.IsSlowBus && fps < UsbFps) reason += T($" The SMBus/I²C bus is slow, so the speed is limited to {fps} FPS.");
            if (d.Note != null) reason += " " + d.Note;
            if (d.Notice != null) reason = d.Notice + " " + reason;
            return new(ControlKind.Live, T($"Live · {fps} FPS"), reason, fps, direct);
        }

        // sabit modu kalıcı hafızaya yazıyorsa renk Direct'ten verilir
        int modeIndex = staticMode >= 0 && !(directOk && d.Modes[staticMode].AutoSaves) ? staticMode : direct;
        if (modeIndex < 0)
            return new(ControlKind.Unsupported, T("Not supported"),
                T("OpenRGB reports no mode with an adjustable color for this device. It would need a separate plugin."));

        if (d.Modes[modeIndex].AutoSaves)
            return new(ControlKind.Static, T("Still color only"),
                (ov == ControlOverride.Live ? T("You chose live mode, but it isn't used on this product. ") : "") +
                T("This product saves every color change to its own permanent memory. That kind of memory wears out when written too often, so moving effects are not sent to it and it keeps its last color. When you choose a still color, it is written once after a few seconds. It is not dimmed during sleep or on the lock screen either."),
                0, modeIndex) { Permanent = true };

        string why = ov == ControlOverride.Static
            ? T("You chose static color mode.")
            : ov == ControlOverride.Live && !directOk
                ? T("Live mode was requested but the device has no \"Direct\" mode. The lighting mode restarts on every update, so a live effect would flicker.")
                : T("The device can't be updated frame by frame (no \"Direct\" mode).");
        const double interval = 2;
        why += T($" To avoid flicker a single color is shown, and it is only updated when the color changes noticeably, at most once every {interval:0} s.");
        return new(ControlKind.Static, T("Static color"), why, 0, modeIndex, interval);
    }

    static int FindStaticMode(RgbDevice d)
    {
        int i = d.Modes.FindIndex(m => m.Name.Equals("Static", StringComparison.OrdinalIgnoreCase) && (m.HasModeColor || m.HasPerLedColor));
        if (i >= 0) return i;
        i = d.Modes.FindIndex(m => m.HasModeColor && m.SpeedMax == 0 && m.SpeedMin == 0);
        if (i >= 0) return i;
        return d.Modes.FindIndex(m => m.HasModeColor || (m.HasPerLedColor && !m.IsDirect));
    }
}
