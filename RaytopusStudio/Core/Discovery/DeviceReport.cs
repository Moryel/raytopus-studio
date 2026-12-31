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

// kullanıcının GitHub'a yapıştırdığı metin, arayüzün dili ne olursa olsun İngilizce
public static class DeviceReport
{
    const int MaxName = 80, MaxChannels = 40;

    // yalnızca okur, seri numarası alınmaz
    public static List<ReportedDevice> Scan(IReadOnlyList<CoverageEntry> coverage)
    {
        var paths = HidDevice.AllPaths().Where(p => UsbScanner.ParseVidPid(p) != null).ToLookup(p => { var (v, i) = UsbScanner.ParseVidPid(p)!.Value; return $"{v}:{i}"; });
        var list = UsbScanner.Scan(everything: true).Select(u => new ReportedDevice(Clean(u.Vendor, u.Product), u.Id, u.Kind, u.Revision, ControlOf(coverage.FirstOrDefault(c => c.Usb.Id == u.Id)), u.HasLampArray)
        {
            Channels = paths[u.Id].Select(p => HidDevice.Describe(p) is { } c ? new ReportChannel(InterfaceOf(p), c.UsagePage, c.Usage, c.Input, c.Output, c.Feature) : null)
                .OfType<ReportChannel>().Distinct().OrderBy(c => c.Interface, StringComparer.Ordinal).Take(MaxChannels).ToList(),
        }).ToList();
        list.AddRange(InternalParts.Adapters().Select(a => new ReportedDevice(Clean("", a.Name), a.Id, DeviceType.Gpu)));
        return list.OrderBy(d => d.Controlled).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static string? ControlOf(CoverageEntry? c) => c is not { Kind: CoverageKind.Controlled or CoverageKind.Managed } ? null
        : c.Source == T("Dynamic Lighting") ? "Windows Dynamic Lighting" : c.Source;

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

    public static string Text(ReportedDevice d, string version, Version windows)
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
        if (usb)
        {
            Line($"Controlled by Raytopus: {(d.Control == null ? "no" : "yes, " + d.Control)}");
            Line($"Windows Dynamic Lighting: {(d.Lamp ? "yes" : "no")}");
            Line($"");
            if (d.Channels.Count == 0) Line($"No HID interfaces");
            else Line($"{"Interface",-14}{"Usage",-11}{"In",5}{"Out",5}{"Feature",9}");
            foreach (var c in d.Channels) Line($"{c.Interface,-14}{c.UsagePage,-4:X4}:{c.Usage,-6:X4}{c.Input,5}{c.Output,5}{c.Feature,9}");
        }
        Line($"```");
        Line($"");
        Line($"- Exact model: ");
        Line($"- Its lights are controlled today by: ");
        Line($"- Number of LEDs or zones: ");
        Line($"- Can you test a build: ");
        return s.ToString();
    }
}
