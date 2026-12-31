using System.Diagnostics;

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
        new("msi", "MSI Center", new[] { "MSI.CentralServer", "MSI Center", "MysticLight" }),
    };

    public static HashSet<string> Processes()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                names.Add(p.ProcessName);
                p.Dispose();
            }
        }
        catch { }
        return names;
    }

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
