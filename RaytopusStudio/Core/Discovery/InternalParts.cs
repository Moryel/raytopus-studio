using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace RaytopusStudio.Core.Discovery;

// Id: ekran kartının PCI kimliği ("10DE:2782:1462:5132")
public sealed record InternalPart(DeviceType Type, string Name, string Detail, string Needs, int Count = 1, string? Id = null);

// SMBus'taki parçalar çekirdek sürücüsü olmadan sürülemiyor, iCUE ya da OpenRGB gerekiyor
public static class InternalParts
{
    // parça numarasının ilk üç harfi
    static readonly Dictionary<string, string> CorsairRgb = new()
    {
        ["CMN"] = "Vengeance RGB RT", ["CMW"] = "Vengeance RGB Pro", ["CMG"] = "Vengeance RGB RS", ["CMH"] = "Vengeance RGB",
        ["CMR"] = "Vengeance RGB", ["CMT"] = "Dominator RGB", ["CMP"] = "Dominator Titanium",
    };

    public static string? RgbMemory(string manufacturer, string partNumber)
    {
        string p = partNumber.Trim().ToUpperInvariant();
        if (p.Length >= 3 && manufacturer.Contains("Corsair", StringComparison.OrdinalIgnoreCase) && CorsairRgb.TryGetValue(p[..3], out var series))
            return "Corsair " + series;
        if (Regex.IsMatch(p, @"^F[45]-.*(GTZ[RN]|GTR[SG]|TZ5[RN])")) return "G.Skill Trident Z RGB";
        if (Regex.IsMatch(p, @"^KF\d{3}[CS]\d{2}[A-Z]{1,3}A[KW]?\d?[-/]")) return "Kingston Fury RGB";
        return null;
    }

    static readonly Dictionary<string, string> BoardMakers = new()
    {
        ["1462"] = "MSI", ["1043"] = "ASUS", ["1458"] = "Gigabyte", ["3842"] = "EVGA", ["19DA"] = "Zotac", ["1569"] = "Palit", ["10B0"] = "Gainward",
        ["1DA2"] = "Sapphire", ["148C"] = "PowerColor", ["1682"] = "XFX", ["1849"] = "ASRock", ["7377"] = "Colorful", ["1B4C"] = "KFA2", ["196E"] = "PNY",
    };

    // "NVIDIA GeForce RTX 4070 Ti" + 1462 -> "MSI GeForce RTX 4070 Ti"
    public static string? BoardName(string name, string pnpId)
    {
        var m = Regex.Match(pnpId, @"SUBSYS_[0-9A-F]{4}([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!m.Success || !BoardMakers.TryGetValue(m.Groups[1].Value.ToUpperInvariant(), out var maker)) return null;
        return $"{maker} {Regex.Replace(name, @"^(NVIDIA|AMD|Intel)\s+", "")}";
    }

    // "PCI\VEN_10DE&DEV_2782&SUBSYS_51321462" -> "10DE:2782:1462:5132"
    public static string? PciId(string pnpId)
    {
        var m = Regex.Match(pnpId, @"VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})&SUBSYS_([0-9A-F]{4})([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return m.Success ? $"{m.Groups[1].Value}:{m.Groups[2].Value}:{m.Groups[4].Value}:{m.Groups[3].Value}".ToUpperInvariant() : null;
    }

    public static List<InternalPart> Scan()
    {
        var parts = new List<InternalPart>();
        try
        {
            foreach (var g in MemoryModules(ReadSmbios()).Select(m => RgbMemory(m.Manufacturer, m.Part)).OfType<string>().GroupBy(n => n))
                parts.Add(new(DeviceType.Dram, g.Key, T($"{g.Count()} modules"), g.Key.StartsWith("Corsair") ? "iCUE" : "OpenRGB", g.Count()));
            foreach (var (name, id) in DisplayAdapters().Select(a => (Name: BoardName(a.Name, a.PnpId), Id: PciId(a.PnpId))).Distinct())
                if (name != null) parts.Add(new(DeviceType.Gpu, name, T("graphics card"), "OpenRGB", Id: id));
        }
        catch (Exception ex) { Diagnostics.Log.Warn("Hardware", "Could not read internal parts: " + ex.Message); }
        return parts;
    }

    public static List<(string Name, string Id)> Adapters() =>
        DisplayAdapters().Select(a => (Name: BoardName(a.Name, a.PnpId) ?? a.Name, Id: PciId(a.PnpId))).Where(a => a.Id != null).Select(a => (a.Name, a.Id!)).Distinct().ToList();

    // SMBIOS tür 17
    public static List<(string Manufacturer, string Part)> MemoryModules(ReadOnlySpan<byte> table)
    {
        var list = new List<(string, string)>();
        int at = 0;
        while (at + 4 <= table.Length)
        {
            int type = table[at], length = table[at + 1];
            if (length < 4 || at + length > table.Length) break;
            var body = table.Slice(at, length);
            var texts = new List<string>();
            int p = at + length;
            while (p < table.Length && table[p] != 0)
            {
                int end = table[p..].IndexOf((byte)0);
                if (end < 0) { p = table.Length; break; }
                texts.Add(Encoding.Latin1.GetString(table.Slice(p, end)).Trim());
                p += end + 1;
            }
            at = texts.Count == 0 ? p + 2 : p + 1;
            if (type == 127) break;
            if (type != 17 || length <= 0x1A || (body[0x0C] | body[0x0D] << 8) == 0) continue; // boş yuva
            string Text(int index) => index >= 1 && index <= texts.Count ? texts[index - 1] : "";
            list.Add((Text(body[0x17]), Text(body[0x1A])));
        }
        return list;
    }

    static byte[] ReadSmbios()
    {
        const uint RSMB = 0x52534D42;
        uint size = GetSystemFirmwareTable(RSMB, 0, null, 0);
        if (size <= 8) return Array.Empty<byte>();
        var raw = new byte[size];
        uint got = GetSystemFirmwareTable(RSMB, 0, raw, size);
        return got > 8 && got <= size ? raw[8..(int)got] : Array.Empty<byte>(); // ilk 8 bayt sürüm ve uzunluk
    }

    static IEnumerable<(string Name, string PnpId)> DisplayAdapters()
    {
        for (uint i = 0; i < 32; i++)
        {
            var d = new DISPLAY_DEVICE { Size = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevicesW(null, i, ref d, 0)) yield break;
            yield return (d.Text ?? "", d.Id ?? "");
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [DllImport("kernel32.dll")]
    static extern uint GetSystemFirmwareTable(uint provider, uint table, [Out] byte[]? buffer, uint size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevicesW(string? device, uint index, ref DISPLAY_DEVICE info, uint flags);
}