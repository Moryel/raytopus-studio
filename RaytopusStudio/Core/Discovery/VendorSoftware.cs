using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RaytopusStudio.Core.Discovery;

public static class VendorSoftware
{
    sealed record App(string Vendor, string Name, string[] Processes);

    static readonly App[] Apps =
    {
        new("corsair", "iCUE", new[] { "iCUE" }),
        new("razer", "Razer Synapse", new[] { "RazerAppEngine", "Razer Synapse 3", "Razer Synapse Service", "Razer Synapse" }),
        new("steelseries", "SteelSeries GG", new[] { "SteelSeriesGG", "SteelSeriesEngine", "SteelSeriesEngine3" }),
        // lghub_updater hizmeti program kapalıyken de çalışıyor
        new("logitech", "Logitech G HUB", new[] { "lghub", "lghub_agent", "LCore" }),
        new("hyperx", "HyperX NGENUITY", new[] { "HyperX NGENUITY", "NGENUITY", "NGenuity2" }),
        // ışığa yazan yalnızca LightingService, Armoury Crate açık kalabilir
        new("asus", "Armoury Crate", new[] { "LightingService" }),
        new("nzxt", "NZXT CAM", new[] { "NZXT CAM" }),
        new("roccat", "Roccat Swarm", new[] { "ROCCAT_Swarm", "ROCCAT_Swarm_Monitor", "Turtle Beach Swarm II" }),
        new("turtle", "Roccat Swarm", new[] { "ROCCAT_Swarm", "ROCCAT_Swarm_Monitor", "Turtle Beach Swarm II" }),
        new("cooler master", "Cooler Master MasterPlus", new[] { "MasterPlus", "MasterPlusApp", "CoolerMaster.MasterPlus" }),
        new("msi", "MSI Center", new[] { "MSI.CentralServer", "MSI Center", "MysticLight" }),
        new("gigabyte", "Gigabyte Control Center", new[] { "GCC", "RGBFusion" }),
        new("evga", "EVGA Precision X1", new[] { "PrecisionX_x64" }),
        new("palit", "ThunderMaster", new[] { "ThunderMaster" }),
        new("pny", "PNY VelocityX", new[] { "VelocityX" }),
        new("colorful", "iGame Center", new[] { "iGame Center" }),
    };

    public static HashSet<string> Processes()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var list = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (list.IsInvalid) return names;
        var e = new ProcessEntry { Size = Marshal.SizeOf<ProcessEntry>() };
        for (bool more = Process32FirstW(list, ref e); more; more = Process32NextW(list, ref e))
            names.Add(e.File.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? e.File[..^4] : e.File);
        return names;
    }

    const uint SnapProcess = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry
    {
        public int Size;
        public uint Usage, Id;
        public IntPtr Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(SafeFileHandle list, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(SafeFileHandle list, ref ProcessEntry entry);


    public static HashSet<string> Running() => Running(Processes());

    public static HashSet<string> Running(IReadOnlySet<string> processes) =>
        Apps.Where(a => a.Processes.Any(processes.Contains)).Select(a => a.Name).ToHashSet();

    public static string? ConflictFor(string vendor, string name, IReadOnlySet<string> running)
    {
        var text = (vendor + " " + name).ToLowerInvariant();
        foreach (var a in Apps)
            if (running.Contains(a.Name) && text.Contains(a.Vendor)) return a.Name;
        if (running.Contains("Armoury Crate") && (text.Contains("rog") || text.Contains("aura"))) return "Armoury Crate";
        return null;
    }
}
