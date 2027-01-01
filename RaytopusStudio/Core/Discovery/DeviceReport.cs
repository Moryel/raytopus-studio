using System.Text;
using System.Text.RegularExpressions;
using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Discovery;

public sealed record ReportChannel(string Interface, ushort UsagePage, ushort Usage, int Input, int Output, int Feature);

public sealed record ReportedDevice(string Name, string Id, DeviceType? Kind = null, string? Revision = null, string? Control = null, bool Lamp = false)
{
    public IReadOnlyList<ReportChannel> Channels { get; init; } = Array.Empty<ReportChannel>();
    public bool Controlled => Control != null;
}

// null: sorulmadı ya da cevaplanmadı; cevaplar İngilizce saklanır
public sealed record ReportAnswers(string? Light = null, string? Control = null, string? Build = null, string? Test = null, IReadOnlyList<string>? Probe = null, string? Colors = null)
{
    public static readonly string[] Lights = ["Yes", "No", "Not sure"], YesNo = ["Yes", "No"], Controls = ["Its maker's software", "OpenRGB", "Another program", "Nothing"];
}

// kullanıcının GitHub'a yapıştırdığı metin, arayüzün dili ne olursa olsun İngilizce
public static class DeviceReport
{
    const int MaxName = 80, MaxChannels = 40, MaxLink = 2000;

    // yalnızca okur, seri numarası alınmaz
    public static List<ReportedDevice> Scan(IReadOnlyList<CoverageEntry> coverage, IReadOnlyList<RgbDevice>? lights = null)
    {
        var paths = HidDevice.AllPaths().Where(p => UsbScanner.ParseVidPid(p) != null).ToLookup(p => { var (v, i) = UsbScanner.ParseVidPid(p)!.Value; return $"{v}:{i}"; });
        var list = UsbScanner.Scan(everything: true).Select(u => new ReportedDevice(Clean(u.Vendor, u.Product), u.Id, u.Kind, u.Revision, ControlOf(coverage.FirstOrDefault(c => c.Usb.Id == u.Id)), u.HasLampArray)
        {
            Channels = paths[u.Id].Select(p => HidDevice.Describe(p) is { } c ? new ReportChannel(InterfaceOf(p), c.UsagePage, c.Usage, c.Input, c.Output, c.Feature) : null)
                .OfType<ReportChannel>().Distinct().OrderBy(c => c.Interface, StringComparer.Ordinal).Take(MaxChannels).ToList(),
        }).ToList();
        list.AddRange(InternalParts.Adapters().Select(a => new ReportedDevice(Clean("", a.Name), a.Id, DeviceType.Gpu, Control: CardControl(a.Name, a.Id, lights ?? []))));
        return list.OrderBy(d => d.Controlled).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static string? ControlOf(CoverageEntry? c) => c is not { Kind: CoverageKind.Controlled or CoverageKind.Managed } ? null
        : c.Source == T("Dynamic Lighting") ? "Windows Dynamic Lighting" : c.Source;

    static string? CardControl(string name, string id, IReadOnlyList<RgbDevice> lights) =>
        lights.FirstOrDefault(l => l.Type == DeviceType.Gpu && (l.Backend == DeviceBackend.Native ? l.BackendId.EndsWith("#" + id, StringComparison.OrdinalIgnoreCase) : Products.SameGpu(l.Name, name))) is not { } light ? null
        : light.Backend == DeviceBackend.Native ? "NVIDIA driver" : light.Backend == DeviceBackend.Icue ? "iCUE" : "OpenRGB";

    // ad cihazdan gelir, metnin biçimini bozamamalı
    public static string Clean(string vendor, string product)
    {
        string name = product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) || vendor == UsbScanner.UnknownVendor ? product : $"{vendor} {product}";
        name = Regex.Replace(Regex.Replace(name, @"[\p{C}`*@<>\[\]]", ""), @"\s+", " ").Trim();
        return name.Length > MaxName ? name[..MaxName] : name;
    }

    public static string InterfaceOf(string path)
    {
        var m = Regex.Match(path, @"vid_[0-9a-f]{4}&pid_[0-9a-f]{4}(?:&mi_([0-9a-f]{2}))?(?:&col([0-9a-f]{2}))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        string mi = m.Groups[1].Success ? "MI_" + m.Groups[1].Value.ToUpperInvariant() : "", col = m.Groups[2].Success ? "COL" + m.Groups[2].Value.ToUpperInvariant() : "";
        return $"{mi} {col}".Trim() is { Length: > 0 } s ? s : "-";
    }

    public static string Text(ReportedDevice d, string version, Version windows, ReportAnswers? answers = null)
    {
        var s = new StringBuilder();
        void Line(FormattableString text) => s.Append(FormattableString.Invariant(text)).Append('\n');
        Line($"**{d.Name}**");
        Line($"");
        Line($"```");
        Line($"Raytopus {version}, Windows {windows.Major}.{windows.Minor}.{Math.Max(0, windows.Build)}");
        bool usb = d.Kind != DeviceType.Gpu;
        Line($"{(usb ? "USB" : "PCI")} {d.Id}{(d.Revision == null ? "" : ", revision " + d.Revision)}");
        if (d.Kind != null) Line($"Type: {d.Kind}");
        Line($"Controlled by Raytopus: {(d.Control == null ? "no" : "yes, " + d.Control)}");
        if (usb)
        {
            Line($"Windows Dynamic Lighting: {(d.Lamp ? "yes" : "no")}");
            Line($"");
            if (d.Channels.Count == 0) Line($"No HID interfaces");
            else Line($"{"Interface",-14}{"Usage",-11}{"In",5}{"Out",5}{"Feature",9}");
            foreach (var c in d.Channels) Line($"{c.Interface,-14}{c.UsagePage,-4:X4}:{c.Usage,-6:X4}{c.Input,5}{c.Output,5}{c.Feature,9}");
        }
        var a = answers ?? new();
        if (a.Probe is { Count: > 0 })
        {
            Line($"");
            foreach (var line in a.Probe) Line($"{line}");
        }
        Line($"```");
        Line($"");
        Line($"- Exact model: ");
        if (a.Test != null) Line($"- Light test: {a.Test}");
        if (a.Colors != null) Line($"- Color comparison: {a.Colors}");
        if (a.Light != null) Line($"- Has lights: {a.Light}");
        if (!d.Controlled || a.Control != null) Line($"- Its lights are controlled today by: {a.Control}");
        if (!d.Controlled) Line($"- Number of LEDs or zones: ");
        Line($"- Can you test a build: {a.Build}");
        return s.ToString();
    }

    // Windows uzun adresi açmıyor; sığmayan rapor elle yapıştırılır
    public static (string Url, bool Filled) Link(ReportedDevice d, string text)
    {
        static string Escape(string s) => Uri.EscapeDataString(s).Replace("%20", "+");
        string page = $"{About.NewDevice}&title={Escape(d.Name)}", filled = $"{page}&report={Escape(text)}";
        return filled.Length <= MaxLink ? (filled, true) : (page, false);
    }
}
