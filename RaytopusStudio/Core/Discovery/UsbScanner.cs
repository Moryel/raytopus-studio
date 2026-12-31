using System.Runtime.InteropServices;
using System.Text;

namespace RaytopusStudio.Core.Discovery;

public sealed record UsbDeviceInfo(string Vid, string Pid, string Vendor, string Product, string InstanceId)
{
    public string Id => $"{Vid}:{Pid}";
    // Windows Dinamik Aydınlatma
    public bool HasLampArray { get; init; }
    // null: hiçbiri
    public DeviceType? Kind { get; init; }
    // aygıt yazılımının sürümü, cihazın bildirdiği gibi
    public string? Revision { get; init; }
}

// aygıt ağacı (cfgmgr32), sürücü gerekmez
public static class UsbScanner
{
    static readonly Dictionary<string, string> RgbVendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1B1C"] = "Corsair", ["1532"] = "Razer", ["0B05"] = "ASUS", ["1E71"] = "NZXT",
        ["1462"] = "MSI", ["0DB0"] = "MSI", ["046D"] = "Logitech", ["1038"] = "SteelSeries",
        ["0951"] = "HyperX", ["03F0"] = "HyperX", ["2516"] = "Cooler Master", ["048D"] = T("ITE (RGB controller)"),
        ["26CE"] = "ASRock", ["1044"] = "Gigabyte",
        ["1E7D"] = "Roccat", ["10F5"] = "Turtle Beach", ["0CF2"] = "Lian Li", ["264A"] = "Thermaltake",
        ["3842"] = "EVGA", ["31E3"] = "Wooting", ["320F"] = "Glorious", ["258A"] = T("SinoWealth (Glorious etc.)"),
        ["04D9"] = T("Holtek (Ducky etc.)"), ["3367"] = "Endgame Gear", ["187C"] = "Alienware", ["054C"] = "Sony",
        ["0FD9"] = "Elgato", ["3434"] = "Keychron", ["0738"] = "Mad Catz", ["1209"] = T("Open hardware (QMK etc.)"),
        ["0C45"] = T("Microdia (Redragon etc.)"),
    };

    public static string? VendorName(string vid) => RgbVendors.TryGetValue(vid, out var v) ? v : null;

    public static string UnknownVendor => T("Unknown brand");

    public static bool IsCandidate(string vid, bool hasLampArray, DeviceType? kind = null) => hasLampArray || kind != null || RgbVendors.ContainsKey(vid);

    public static List<UsbDeviceInfo> Scan() => Scan(everything: false);

    // everything: ışığı olmayacak HID cihazları da
    public static List<UsbDeviceInfo> Scan(bool everything)
    {
        var result = new List<UsbDeviceInfo>();
        try
        {
            var children = HidChildren();
            var seen = new HashSet<string>();
            foreach (var id in DeviceIds("USB"))
            {
                // bileşik cihazın alt arayüzleri &MI_ içeriyor, atlanır
                var parts = id.Split('\\');
                if (parts.Length < 2 || parts[1].Contains("&MI_", StringComparison.OrdinalIgnoreCase)) continue;
                if (ParseVidPid(parts[1]) is not { } vp) continue;
                var (vid, pid) = vp;
                var (lamp, kind) = children.GetValueOrDefault($"{vid}:{pid}");
                if (!IsCandidate(vid, lamp, kind) && !(everything && children.ContainsKey($"{vid}:{pid}"))) continue;
                if (!seen.Add($"{vid}:{pid}")) continue;

                string product = T($"USB device {vid}:{pid}");
                string? revision = null;
                if (CM_Locate_DevNodeW(out uint inst, id, 0) == 0)
                {
                    revision = RevisionOf(GetStringList(inst, HardwareIds));
                    product = GetString(inst, BusReportedDeviceDesc) ?? GetString(inst, FriendlyName) ?? GetString(inst, DeviceDesc) ?? product;
                }
                string vendor = VendorName(vid) ?? GetManufacturer(id) ?? UnknownVendor;
                result.Add(new UsbDeviceInfo(vid, pid, vendor, product.Trim(), id) { HasLampArray = lamp, Kind = kind, Revision = revision });
            }
        }
        catch (Exception)
        {
            // taranamazsa liste boş kalır, uygulama çalışır
        }
        return result.OrderBy(d => d.Vendor).ThenBy(d => d.Product).ToList();
    }

    internal static (string Vid, string Pid)? ParseVidPid(string s)
    {
        var m = System.Text.RegularExpressions.Regex.Match(s, @"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        return m.Success ? (m.Groups[1].Value.ToUpperInvariant(), m.Groups[2].Value.ToUpperInvariant()) : null;
    }

    // "USB\VID_1532&PID_0099&REV_0200" -> "0200"
    public static string? RevisionOf(IEnumerable<string> hardwareIds) =>
        hardwareIds.Select(h => System.Text.RegularExpressions.Regex.Match(h, "&REV_([0-9A-F]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)).FirstOrDefault(m => m.Success)?.Groups[1].Value.ToUpperInvariant();

    // anahtar VID:PID
    static Dictionary<string, (bool Lamp, DeviceType? Kind)> HidChildren()
    {
        var all = new Dictionary<string, (bool, DeviceType?)>(StringComparer.OrdinalIgnoreCase);
        foreach (var usb in DeviceIds("HID").Where(id => ParseVidPid(id) != null).GroupBy(id => ParseVidPid(id)!.Value))
        {
            var ids = usb.Select(id => (Id: id, Hardware: CM_Locate_DevNodeW(out uint inst, id, 0) == 0 ? GetStringList(inst, HardwareIds) : Array.Empty<string>())).ToList();
            all[$"{usb.Key.Vid}:{usb.Key.Pid}"] = (ids.Any(x => IsLampArrayHardwareId(x.Hardware)), KindOf(ids));
        }
        return all;
    }

    // HID_DEVICE_UP:0059_U:0001
    public static bool IsLampArrayHardwareId(IEnumerable<string> hardwareIds) =>
        hardwareIds.Any(h => h.Contains("UP:0059_U:0001", StringComparison.OrdinalIgnoreCase));

    static readonly (string Usage, DeviceType Kind)[] Usages =
    {
        ("UP:0001_U:0002", DeviceType.Mouse), ("UP:0001_U:0006", DeviceType.Keyboard), ("UP:0001_U:0007", DeviceType.Keypad),
        ("UP:0001_U:0004", DeviceType.Gamepad), ("UP:0001_U:0005", DeviceType.Gamepad), ("UP:000B_U:0005", DeviceType.Headset),
    };

    // fareler klavye, klavyeler fare arayüzü de bildiriyor; asıl türü en küçük numaralı arayüz
    public static DeviceType? KindOf(IEnumerable<(string Id, string[] Hardware)> children)
    {
        foreach (var (_, hardware) in children.OrderBy(c => c.Id.Split('\\').ElementAtOrDefault(1) ?? "", StringComparer.OrdinalIgnoreCase))
            foreach (var (usage, kind) in Usages)
                if (hardware.Any(h => h.Contains(usage, StringComparison.OrdinalIgnoreCase))) return kind;
        return null;
    }

    static string? GetManufacturer(string id) =>
        CM_Locate_DevNodeW(out uint inst, id, 0) == 0 && GetString(inst, Manufacturer) is { } m &&
        !m.StartsWith("(", StringComparison.Ordinal) && !m.Contains("Standard", StringComparison.OrdinalIgnoreCase) ? m : null;

    static IEnumerable<string> DeviceIds(string enumerator)
    {
        const uint flags = CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT;
        if (CM_Get_Device_ID_List_SizeW(out uint len, enumerator, flags) != 0 || len == 0) return Array.Empty<string>();
        var buf = new char[len];
        if (CM_Get_Device_ID_ListW(enumerator, buf, len, flags) != 0) return Array.Empty<string>();
        return new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    static byte[]? GetRaw(uint inst, DEVPROPKEY key)
    {
        uint size = 0;
        CM_Get_DevNode_PropertyW(inst, ref key, out _, null, ref size, 0);
        if (size == 0) return null;
        var buf = new byte[size];
        if (CM_Get_DevNode_PropertyW(inst, ref key, out _, buf, ref size, 0) != 0) return null;
        return buf;
    }

    static string? GetString(uint inst, DEVPROPKEY key)
    {
        if (GetRaw(inst, key) is not { } buf) return null;
        var s = Encoding.Unicode.GetString(buf).TrimEnd('\0');
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    static string[] GetStringList(uint inst, DEVPROPKEY key) =>
        GetRaw(inst, key) is { } buf ? Encoding.Unicode.GetString(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();

    const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x1;
    const uint CM_GETIDLIST_FILTER_PRESENT = 0x100;

    [StructLayout(LayoutKind.Sequential)]
    struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
        public DEVPROPKEY(string g, uint p) { fmtid = new Guid(g); pid = p; }
    }

    static readonly DEVPROPKEY BusReportedDeviceDesc = new("540b947e-8b40-45bc-a8a2-6a0b894cbda2", 4);
    static readonly DEVPROPKEY FriendlyName = new("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
    static readonly DEVPROPKEY DeviceDesc = new("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
    static readonly DEVPROPKEY HardwareIds = new("a45c254e-df1c-4efd-8020-67d146a850e0", 3);
    static readonly DEVPROPKEY Manufacturer = new("a45c254e-df1c-4efd-8020-67d146a850e0", 13);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_ID_List_SizeW(out uint len, string? filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_ID_ListW(string? filter, [Out] char[] buffer, uint len, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY key, out uint type, byte[]? buffer, ref uint size, uint flags);
}
