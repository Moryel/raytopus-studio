using System.IO;
using System.Text;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Kraken;

namespace RaytopusStudio.Core.Cooling;

// kaldırma programı çağırır: --hand-back <rapor dosyası>
// anakarttaki ve Kraken'deki eğri program silinse de kalıyor
public static class CoolingHandBack
{
    const string Arg = "--hand-back";

    // Prefix: defterdeki kayıtların başı
    public sealed record Part(string Prefix, Func<CoolingSwitch, ICoolingProvider> Open, string Stuck);

    static readonly Part[] Parts =
    {
        new("gpu|", sw => new NvidiaCooling(sw), T("The graphics card's fan, power or temperature limit is still at the value Raytopus set. It goes back on its own when the PC restarts.")),
        new("board|", sw =>
        {
            var bios = new AsusBiosCooling();
            _ = new BoardFans(bios, sw) { Allowed = AsusBiosCooling.IsElevated };
            return bios;
        }, T("The motherboard fan curve is still the one Raytopus wrote. You can change it on the BIOS Q-Fan screen.")),
        new("kraken|", sw => new KrakenDriver(sw), T("The Kraken still has the speed curve Raytopus wrote. It changes when you choose a profile in NZXT CAM.")),
    };

    sealed class KrakenDriver : ICoolingProvider
    {
        readonly KrakenService _svc;
        public KrakenDriver(CoolingSwitch sw)
        {
            _svc = new KrakenService(sw);
            _svc.SetCamRunning(VendorSoftware.Running().Contains("NZXT CAM"));
            _svc.Start();
        }
        public string Name => "NZXT Kraken";
        public string Status => _svc.State;
        public double IntervalSeconds => 1;
        public IReadOnlyList<CoolingDevice> Poll() => Array.Empty<CoolingDevice>();
        public void Dispose() => _svc.Dispose();
    }

    public static bool Handles(string[] args) => args.Length > 1 && args[0] == Arg;

    public static int Run(string[] args)
    {
        string left;
        Language.Set(Language.Saved(AppPaths.Settings));
        try
        {
            // kapat isteğine cevap vermeyen kopya burada sonlandırılır
            bool closed = SingleInstance.QuitRunning();
            closed = SingleInstance.EndCopies(Environment.ProcessPath!) && (closed || SingleInstance.QuitRunning(waitMs: 1000));
            left = !closed ? T("The running Raytopus could not be closed. Close it from its tray icon and try again.")
                : string.Join(Environment.NewLine, Ledgers(args).SelectMany(f => Leave(Open(f), Parts)).Distinct());
        }
        catch (Exception ex)
        {
            Log.Error("Uninstall", "Could not restore cooling", ex);
            left = T("The cooling settings could not be restored: ") + ex.Message;
        }
        File.WriteAllText(args[1], left, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return left.Length == 0 ? 0 : 1;
    }

    // kaldırma iznini başka bir hesap vermiş olabilir, bütün kullanıcılara bakılır
    static List<string> Ledgers(string[] args)
    {
        var files = new List<string> { CoolingSwitch.DefaultFile };
        if (!args.Contains("--data") && Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) is { } users)
        {
            try { files.AddRange(Directory.EnumerateDirectories(users).SelectMany(AppPaths.DataFolders).Select(d => Path.Combine(d, "sogutma.json"))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Uninstall", "Could not look into other users' folders: " + ex.Message); }
        }
        return files.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToList();
    }

    public static CoolingSwitch Open(string ledger) =>
        ledger.Equals(CoolingSwitch.DefaultFile, StringComparison.OrdinalIgnoreCase) ? new(ledger) : CoolingSwitch.Borrow(ledger);

    // geri alınamayanları döndürür
    public static List<string> Leave(CoolingSwitch sw, IEnumerable<Part> parts, int limitMs = 25_000, int pollMs = 1000)
    {
        sw.Set(false, T("Raytopus is being uninstalled."));
        bool Left(Part p) => sw.Any(p.Prefix, active: true);
        var open = parts.Where(Left).Select(p => (Part: p, Driver: p.Open(sw))).ToList();
        try
        {
            for (long end = Environment.TickCount64 + limitMs; ; Thread.Sleep(pollMs))
            {
                foreach (var (part, driver) in open)
                    if (Left(part)) driver.Poll();
                if (!open.Any(o => Left(o.Part)) || Environment.TickCount64 >= end) break;
            }
            return open.Where(o => Left(o.Part)).Select(o => o.Part.Stuck).ToList();
        }
        finally { foreach (var (_, driver) in open) driver.Dispose(); }
    }
}
