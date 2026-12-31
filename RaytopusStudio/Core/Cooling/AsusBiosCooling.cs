using System.Security.Principal;
using RaytopusStudio.Core.Peripherals;

namespace RaytopusStudio.Core.Cooling;

// root\wmi ASUSManagement: yönetici izni ister, devir vermez
// SetFanPolicy çağrılmaz
public sealed class AsusBiosCooling : ICoolingProvider, IFanBios
{
    const int MaxFanTypes = 16;
    dynamic? _svc;
    dynamic? _inst;
    bool _probed;
    IReadOnlyList<CoolingDevice> _last = Array.Empty<CoolingDevice>();
    readonly object _lock = new();
    string? _board;

    public IReadOnlyList<BoardFan> Fans { get; private set; } = Array.Empty<BoardFan>();
    public event Action? Polled;

    public string Name => "ASUS BIOS";
    public string Status { get; private set; } = T("Looking for the ASUS BIOS interface…");
    public double IntervalSeconds => 30;
    public bool Slow => true;

    // çalışırken değişmez
    static readonly Lazy<bool> Elevated = new(() =>
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    });

    public static bool IsElevated() => Elevated.Value;

    public IReadOnlyList<CoolingDevice> Poll()
    {
        var list = Read();
        if (_inst != null) Polled?.Invoke(); // kilit bırakıldıktan sonra: dinleyen BIOS'a yazabilir
        return list;
    }

    IReadOnlyList<CoolingDevice> Read()
    {
        lock (_lock)
        {
            if (!_probed && !Probe()) return _last;
            if (_inst == null) return _last;
            Fans = ReadFans();
            var dev = new CoolingDevice
            {
                Id = "asus-bios",
                Name = _board ??= Board() ?? T("ASUS motherboard"),
                Source = "ASUS BIOS (WMI)",
                Note = T("The curves are in the BIOS (Q-Fan). This interface does not report speeds."),
                Channels = Fans.Select(f => new CoolingChannel($"bios{f.Socket}", T($"Fan header {f.Socket + 1}"), false, null, null,
                    $"BIOS · {(f.Profile.Length > 0 ? f.Profile : "?")} · {(f.Mode.Length > 0 ? f.Mode : "?")}")
                {
                    Curve = f.Curve is { } c ? DeviceOption.Pairs(c).Select(p => ((double)p.A, (double)p.B)).ToArray() : null,
                }).ToList(),
            };
            Status = dev.Channels.Count > 0 ? T($"ASUS BIOS · {dev.Channels.Count} fan headers") : T("The ASUS BIOS interface reported no fans");
            return _last = dev.Channels.Count > 0 ? new[] { dev } : Array.Empty<CoolingDevice>();
        }
    }

    public uint SetCurve(BoardFan fan, IReadOnlyList<int> p)
    {
        lock (_lock)
        {
            if (_inst == null) throw new InvalidOperationException(T("The BIOS interface is not open"));
            object? r = Call("SetManualFanCurve", ("FanType", fan.Socket), ("Mode", fan.Mode), ("LowTemp", (byte)p[0]), ("LowDuty", (byte)p[1]),
                ("MidTemp", (byte)p[2]), ("MidDuty", (byte)p[3]), ("HighTemp", (byte)p[4]), ("HighDuty", (byte)p[5]));
            uint code = r == null ? 1 : Convert.ToUInt32(((dynamic)r).ErrorCode);
            Fans = ReadFans();
            return code;
        }
    }

    List<BoardFan> ReadFans()
    {
        var fans = new List<BoardFan>();
        for (int t = 0; t < MaxFanTypes; t++)
        {
            try
            {
                object? policy = Call("GetFanPolicy", ("FanType", (byte)t));
                if (policy == null) continue;
                dynamic p = policy;
                if (Convert.ToUInt32(p.ErrorCode) != 0) continue;
                string mode = Convert.ToString(p.Mode) ?? "";
                string profile = Convert.ToString(p.Profile) ?? "";
                int[]? curve = null;
                object? points = Call("GetManualFanCurve", ("FanType", (byte)t), ("Mode", mode));
                if (points != null)
                {
                    dynamic c = points;
                    if (Convert.ToUInt32(c.ErrorCode) == 0)
                        curve = new int[]
                        {
                            Convert.ToByte(c.LowTemp), Convert.ToByte(c.LowDuty), Convert.ToByte(c.MidTemp), Convert.ToByte(c.MidDuty),
                            Convert.ToByte(c.HighTemp), Convert.ToByte(c.HighDuty),
                        };
                }
                fans.Add(new BoardFan((byte)t, mode, profile, curve));
            }
            catch { /* bu soket yok */ }
        }
        return fans;
    }

    bool Probe()
    {
        _probed = true;
        try
        {
            var locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
            _svc = ((dynamic)locator).ConnectServer(".", @"root\wmi");
            foreach (var o in _svc!.ExecQuery("SELECT * FROM ASUSManagement")) { _inst = o; break; }
            if (_inst == null)
            {
                Status = IsElevated() ? T("No ASUS BIOS fan interface (not an ASUS motherboard, or an old BIOS)")
                    : T("ASUS BIOS fan interface: administrator rights needed");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            Status = IsElevated() ? T("Could not read the ASUS BIOS interface: ") + ex.Message : T("ASUS BIOS fan interface: administrator rights needed");
            return false;
        }
    }

    dynamic? Call(string method, params (string Name, object Value)[] args)
    {
        dynamic inst = _inst!;
        var inParams = inst.Methods_.Item(method).InParameters.SpawnInstance_();
        foreach (var (n, v) in args) inParams.Properties_.Item(n).Value = v;
        return inst.ExecMethod_(method, inParams);
    }

    string? Board()
    {
        try
        {
            var locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
            dynamic cimv2 = ((dynamic)locator).ConnectServer(".", @"root\cimv2");
            foreach (var b in cimv2.ExecQuery("SELECT Product FROM Win32_BaseBoard")) return "ASUS " + (string)b.Product;
        }
        catch { }
        return null;
    }

    public void Dispose() { }
}
