using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace RaytopusStudio.Core.Discovery;

public enum ServiceState
{
    None, Running, Starting, Stopped,
    Disabled,
}

// yalnızca okur
public static class OpenRgbInstall
{
    public const string ProcessName = "OpenRGB", Site = "https://openrgb.org";

    // var olup olmadıklarına bakılmaz
    public static IEnumerable<string> Candidates(string? remembered)
    {
        if (!string.IsNullOrWhiteSpace(remembered)) yield return remembered;
        foreach (var p in RegistryCandidates()) yield return p;
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (pf.Length > 0) yield return Path.Combine(pf, "OpenRGB", "OpenRGB.exe");
        if (pf86.Length > 0) yield return Path.Combine(pf86, "OpenRGB", "OpenRGB.exe");
        if (local.Length > 0) yield return Path.Combine(local, "Programs", "OpenRGB", "OpenRGB.exe");
        if (home.Length > 0) yield return Path.Combine(home, "scoop", "apps", "openrgb", "current", "OpenRGB.exe");
    }

    static IEnumerable<string> RegistryCandidates()
    {
        var found = new List<string>();
        try
        {
            foreach (var (hive, path) in new[]
            {
                (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
                (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
                (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            })
            {
                using var root = hive.OpenSubKey(path);
                if (root == null) continue;
                foreach (var name in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(name);
                    if (k?.GetValue("DisplayName") is not string dn || !dn.Contains("OpenRGB", StringComparison.OrdinalIgnoreCase)) continue;
                    if (k.GetValue("InstallLocation") is string loc && loc.Length > 0) found.Add(Path.Combine(loc, "OpenRGB.exe"));
                    if (k.GetValue("DisplayIcon") is string icon && icon.Length > 0) found.Add(icon.Split(',')[0].Trim('"'));
                }
            }
        }
        catch { }
        return found;
    }

    public static string? FindExe(string? remembered, Func<string, bool>? exists = null) =>
        Candidates(remembered).FirstOrDefault(p => OnDrive(p) && p.EndsWith("\\OpenRGB.exe", StringComparison.OrdinalIgnoreCase) && (exists ?? File.Exists)(p));

    // ağdaki (\\sunucu) ya da yeri belirsiz program çalıştırılmaz
    static bool OnDrive(string path) => path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';

    public static string? RunningPath()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName(ProcessName))
                using (p)
                    try { if (p.MainModule?.FileName is { } f) return f; } catch { }
        }
        catch { }
        return null;
    }

    public static bool IsOtherRunning(int except)
    {
        bool other = false;
        try
        {
            foreach (var p in Process.GetProcessesByName(ProcessName))
                using (p) other |= p.Id != except;
        }
        catch { }
        return other;
    }

    // program ya da ayarları değişince değişir
    public static string Stamp(string exe) => $"{FileStamp(exe)}+{(UserConfig is { } config ? FileStamp(config) : "")}";

    static string FileStamp(string path)
    {
        try { var f = new FileInfo(path); return f.Exists ? $"{f.Length:x}-{f.LastWriteTimeUtc.Ticks:x}" : ""; }
        catch { return ""; }
    }

    const string ServiceName = "OpenRGB";

    public static ServiceState QueryService()
    {
        IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return ServiceState.None;
        try
        {
            IntPtr svc = OpenService(scm, ServiceName, SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) return ServiceState.None;
            try
            {
                if (!QueryServiceStatus(svc, out var st)) return ServiceState.None;
                return st.CurrentState switch
                {
                    4 => ServiceState.Running,            // SERVICE_RUNNING
                    2 or 5 or 6 => ServiceState.Starting, // START_PENDING, CONTINUE_PENDING, PAUSE_PENDING
                    _ => IsDisabled() ? ServiceState.Disabled : ServiceState.Stopped,
                };
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    static bool IsDisabled()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName);
            return k?.GetValue("Start") is 4; // SERVICE_DISABLED
        }
        catch { return false; }
    }

    // OpenRGB her ürün için ayar dosyasına bir satır yazıyor, liste oradan okunur
    public static IReadOnlyList<string> Names(string? exe)
    {
        var files = new List<string> { OpenRgbEngine.ConfigPath };
        if (exe != null && Path.GetDirectoryName(exe) is { } folder) files.Add(Path.Combine(folder, "service_config", "OpenRGB.json"));
        if (UserConfig is { } user) files.Add(user);
        IReadOnlyList<string> best = Array.Empty<string>();
        foreach (var f in files)
            if (ReadConfig(f) is { } json && Detectors(json) is { } names && names.Count > best.Count) best = names;
        return best;
    }

    public static string? UserConfig =>
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) is { Length: > 0 } roaming ? Path.Combine(roaming, "OpenRGB", "OpenRGB.json") : null;

    // null: yok ya da bozuk
    public static JsonObject? ReadConfig(string path)
    {
        try { return File.Exists(path) ? JsonNode.Parse(AppPaths.ReadText(path, 16)) as JsonObject : null; }
        catch { return null; }
    }

    public static IReadOnlyList<string> Detectors(JsonObject config) =>
        (config["Detectors"] as JsonObject)?["detectors"] is JsonObject d ? d.Select(p => p.Key).Order(StringComparer.OrdinalIgnoreCase).ToList() : Array.Empty<string>();

    // SMBus ve Super I/O: çekirdek sürücüsü gerekir, hile korumalarıyla çakışır
    public static readonly IReadOnlySet<string> KernelDetectors = new HashSet<string>(StringComparer.Ordinal)
    {
        "Corsair DRAM", "Corsair Vengeance RGB DRAM", "Crucial Ballistix", "ENE SMBus DRAM", "Gigabyte RGB Fusion 2 DRAM", "HyperX DRAM",
        "Kingston Fury DDR4 DRAM", "Kingston Fury DDR5 DRAM", "Patriot Viper", "Patriot Viper Steel", "Patriot Viper V550", "T-Force Xtreem DDR4 DRAM",
        "ASRock Motherboard SMBus Controllers", "ASUS Aura SMBus Motherboard", "EVGA Motherboard SMBus Controllers", "Gigabyte RGB Fusion 2 SMBus",
        "Gigabyte RGB", "Gigabyte RGB Fusion", "MSI-RGB",
    };

    // yeni sürümlerin ekledikleri adından anlaşılır
    public static bool NeedsKernelDriver(string name) =>
        KernelDetectors.Contains(name) || name.EndsWith(" DRAM", StringComparison.Ordinal) || name.Contains("SMBus", StringComparison.Ordinal);

    // Windows adın sonuna "Gaming Keyboard" gibi sözcükler ekleyebiliyor
    public static string? Match(IReadOnlyList<string> names, string product)
    {
        string p = Key(product);
        if (p.Length < 6) return null;
        string? best = null;
        foreach (var n in names)
        {
            string k = Key(n);
            if (k == p) return n;
            if (k.Length >= 8 && n.Contains(' ') && p.StartsWith(k, StringComparison.Ordinal) && k.Length > (best == null ? 0 : Key(best).Length)) best = n;
        }
        return best;
    }

    static string Key(string s)
    {
        foreach (var w in new[] { "GeForce", "Radeon", "Series" }) s = s.Replace(w, "", StringComparison.OrdinalIgnoreCase);
        return new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    }

    const uint SC_MANAGER_CONNECT = 0x0001, SERVICE_QUERY_STATUS = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    struct SERVICE_STATUS { public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint; }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr OpenSCManager(string? machine, string? db, uint access);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr OpenService(IntPtr scm, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool QueryServiceStatus(IntPtr svc, out SERVICE_STATUS status);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool CloseServiceHandle(IntPtr h);
}
