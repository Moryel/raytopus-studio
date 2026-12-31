using System.IO;
using System.Net.NetworkInformation;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Native;

namespace RaytopusStudio.Core.Discovery;

public enum EngineMode
{
    // hizmetini devre dışı bırakan kullanıcıya sorulmadan açılmaz
    Auto,
    On, Off,
}

public enum EngineState
{
    NotNeeded,
    Off,
    NotInstalled,
    // kullanıcının kendi açtığı
    Own,
    Running,
    Waiting,
    // yeni bir ürün takılana ya da taranana kadar denenmez
    Failed,
}

public enum EngineStep { None, Start, Stop }

// USB ya da PCI kimliği
public sealed record EngineTarget(string Id, string Name, DeviceType Type)
{
    // dizüstü klavyesi, ağ lambaları
    public static readonly EngineTarget Computer = new("bilgisayar", T("The computer itself"), DeviceType.Unknown);
}

public sealed record EngineOff(IReadOnlySet<string> Names, IReadOnlySet<string> Brands)
{
    public bool Covers(string detector) => Names.Contains(detector) || OpenRgbInstall.NeedsKernelDriver(detector) ||
        Brands.Any(b => detector.StartsWith(b + " ", StringComparison.OrdinalIgnoreCase));
    public string Signature => string.Join("|", Names.Order(StringComparer.Ordinal)) + "#" + string.Join("|", Brands.Order(StringComparer.Ordinal));
}

public interface IEngineProcess : IDisposable
{
    int Id { get; }
    bool HasExited { get; }
    void Kill();
}

// kararı Plan verir, açıp kapatmayı DeviceManager yapar
// ayar klasörü ve portu kendine ait, kullanıcının OpenRGB'sine dokunulmaz
public sealed class OpenRgbEngine : IDisposable
{
    public const int FirstPort = 6743, MaxMisses = 3, MaxCrashes = 3;
    const long CrashWindowMs = 600_000;

    // ms; liste bu kadar değişmezse tarama bitmiştir
    public int SettleMs { get; init; } = 20_000;
    // bir an kopan cihaz için kapanıp açılmasın
    public int IdleMs { get; init; } = 30_000;
    // bu süre bağlanılamazsa yeniden açılır
    public int SilentMs { get; init; } = 30_000;
    public int RetryMs { get; init; } = 5_000;
    public int BasePort { get; init; } = FirstPort;

    // testler sahtesini koyuyor
    public Func<string?, string?> FindExe { get; set; } = remembered => OpenRgbInstall.FindExe(remembered);
    public Func<ServiceState> QueryService { get; set; } = OpenRgbInstall.QueryService;
    public Func<int, bool> IsOtherRunning { get; set; } = OpenRgbInstall.IsOtherRunning;
    public Func<string, IReadOnlyList<string>> ReadNames { get; set; } = OpenRgbInstall.Names;
    // OpenRGB --config'e bakmadan önce %APPDATA%\OpenRGB'ye yazıyor; orası kullanıcının, ona kendi klasörümüzü gösteriyoruz
    public Func<string, IReadOnlyList<string>, IEngineProcess> Launch { get; set; } = (exe, args) => HiddenProcess.Start(exe, args, AppPaths.Data);
    public Func<long> Clock { get; set; } = () => Environment.TickCount64;

    readonly object _lock = new();
    // kimlik, kaç açılışta soruldu
    readonly Dictionary<string, int> _misses = new();
    readonly HashSet<string> _missed = new(), _found = new();
    HashSet<string> _targets = new();
    IEngineProcess? _process;
    string? _exe, _stamp, _signature, _shape;
    long _nextFind = long.MinValue, _startedAt, _retryAt = long.MinValue;
    long? _silentSince, _listAt, _idleSince;
    readonly List<long> _crashes = new();
    IReadOnlyList<string> _names = Array.Empty<string>();
    bool _disposed;

    public EngineMode Mode { get; set; }
    public string? RememberedPath { get; set; }

    public EngineState State { get; private set; }
    public string? Error { get; private set; }
    // ayardan değil, hizmet devre dışı olduğu için
    public bool OffByService { get; private set; }
    // 0: çalışmıyor
    public int Port { get; private set; }
    public bool IsRunning => Port != 0;
    public int ProcessId { get { lock (_lock) return _process?.Id ?? 0; } }
    // null: bakılmadı ya da kurulu değil
    public string? Exe { get { lock (_lock) return _exe; } }
    public IReadOnlyList<string> Names { get { lock (_lock) return _names; } }

    // arka plandan çağrılır
    public event Action<Dictionary<string, int>, string?>? MemoryChanged;

    public void Load(IReadOnlyDictionary<string, int>? misses, string? stamp)
    {
        lock (_lock)
        {
            _misses.Clear();
            foreach (var (id, n) in misses ?? new Dictionary<string, int>()) if (n > 0) _misses[id] = n;
            _stamp = stamp;
        }
    }

    public void Forget()
    {
        lock (_lock)
        {
            _missed.Clear();
            _misses.Clear();
            _crashes.Clear();
            _nextFind = _retryAt = long.MinValue;
            if (_listAt != null) _listAt = Clock();
        }
    }

    public bool IsUnknown(string id) { lock (_lock) return Unknown(id); }
    bool Unknown(string id) => _missed.Contains(id) || _misses.GetValueOrDefault(id) >= MaxMisses;

    // dosyaya ve kayıt defterine bakar, arka planda çağrılır
    public EngineStep Plan(IReadOnlyList<EngineTarget> targets, EngineOff off, bool seen)
    {
        var service = QueryService();
        bool own = service is ServiceState.Running or ServiceState.Starting || seen && IsOtherRunning(ProcessId);
        lock (_lock)
        {
            long now = Clock();
            if (_process is { HasExited: true }) Broke(now, T("closed on its own"));
            else if (_silentSince is { } since && now - since > SilentMs) Broke(now, T("opened but did not answer"));

            var ids = targets.Select(t => t.Id).ToHashSet();
            _missed.IntersectWith(ids); // çıkarılıp takılan ürün bir kez daha sorulur
            if (ids.Except(_targets).Any())
            {
                if (_listAt != null) _listAt = now;
                if (_targets.Count > 0) { _crashes.Clear(); _retryAt = long.MinValue; }
            }
            _targets = ids;

            OffByService = Mode == EngineMode.Auto && service == ServiceState.Disabled;
            FindProgram(now);
            if (own) return Rest(EngineState.Own, now, atOnce: true);
            if (Mode == EngineMode.Off || OffByService) return Rest(EngineState.Off, now, atOnce: true);

            Judge(now, targets);
            if (ids.All(Unknown)) return Rest(EngineState.NotNeeded, now, atOnce: false);
            _idleSince = null;
            if (_process != null)
            {
                State = EngineState.Running;
                if (_signature == off.Signature) return EngineStep.None;
                Log.Info("OpenRGB", "The detectors to keep off changed, reopening the background program");
                return EngineStep.Stop;
            }
            if (_exe == null) { State = EngineState.NotInstalled; return EngineStep.None; }
            if (_crashes.Count >= MaxCrashes) { State = EngineState.Failed; return EngineStep.None; }
            if (now < _retryAt) { State = EngineState.Waiting; return EngineStep.None; }
            return EngineStep.Start;
        }
    }

    EngineStep Rest(EngineState state, long now, bool atOnce)
    {
        if (_process == null)
        {
            (State, _idleSince) = (state, null);
            return EngineStep.None;
        }
        _idleSince ??= now;
        if (!atOnce && now - _idleSince < IdleMs) return EngineStep.None;
        State = state;
        return EngineStep.Stop;
    }

    void FindProgram(long now)
    {
        if (now < _nextFind) return;
        _nextFind = now + 60_000;
        _exe = FindExe(RememberedPath);
        if (_exe == null) { _names = Array.Empty<string>(); return; }
        RememberedPath = _exe;
        string stamp = OpenRgbInstall.Stamp(_exe);
        if (_names.Count == 0 || stamp != _stamp) _names = ReadNames(_exe);
        if (stamp == _stamp) return;
        // program ya da ayarları değişti, eskiden tanımadığını tanıyor olabilir
        _stamp = stamp;
        _misses.Clear();
        _missed.Clear();
        Remember();
    }

    // liste durulduysa tarama bitmiştir, listede olmayanı tanımıyor
    void Judge(long now, IReadOnlyList<EngineTarget> targets)
    {
        if (_process == null || _listAt is not { } at || now - at < SettleMs) return;
        var missing = targets.Where(t => !_found.Contains(t.Id) && !Unknown(t.Id)).ToList();
        if (missing.Count == 0) return;
        foreach (var t in missing)
        {
            _missed.Add(t.Id);
            _misses[t.Id] = _misses.GetValueOrDefault(t.Id) + 1;
        }
        Log.Info("OpenRGB", "Products it doesn't know: " + string.Join(", ", missing.Select(t => $"{t.Name} ({t.Id}, time {_misses[t.Id]})")));
        Remember();
    }

    void Remember() => MemoryChanged?.Invoke(new(_misses), _stamp);

    public void Report(IReadOnlyList<RgbDevice> list, IReadOnlyList<EngineTarget> targets)
    {
        lock (_lock)
        {
            if (_process == null) return;
            string shape = string.Join("|", list.Select(d => d.Key));
            if (shape != _shape || _listAt == null) (_shape, _listAt) = (shape, Clock());
            _silentSince = null;
            _found.Clear();
            bool changed = false;
            foreach (var t in targets.Where(t => Finds(list, t)))
            {
                _found.Add(t.Id);
                _missed.Remove(t.Id);
                changed |= _misses.Remove(t.Id);
            }
            if (changed) Remember();
        }
    }

    // cevap vermiyorsa bir süre sonra yeniden açılır
    public void Lost()
    {
        lock (_lock)
        {
            if (_process == null) return;
            _silentSince ??= Clock();
            _listAt = null;
        }
    }

    public static bool Finds(IReadOnlyList<RgbDevice> list, EngineTarget t) => list.Any(d =>
        t.Type == DeviceType.Gpu ? d.Type == DeviceType.Gpu && Products.SameGpu(d.Name, t.Name)
        : t == EngineTarget.Computer ? d.UsbId == null && d.Type != DeviceType.Gpu
        : d.UsbId == t.Id || d.UsbId == null && Coverage.SameProduct(d.Name, t.Name));

    // 0: açılamadı, nedeni Error'da
    public int Start(EngineOff off)
    {
        lock (_lock)
        {
            if (_process != null || _exe == null || _disposed) return Port;
            _startedAt = Clock();
            try
            {
                // ayarlarını ve eklentilerini herkesin yazabildiği klasörden yüklüyor
                if (IsElevated()) throw new InvalidOperationException(T("OpenRGB isn't opened in the background while Raytopus runs as administrator"));
                int port = FreePort(BasePort);
                WriteConfig(_exe, off);
                _process = Launch(_exe, Arguments(port, Folder));
                (Port, State, _signature, _silentSince) = (port, EngineState.Running, off.Signature, _startedAt);
                Log.Info("OpenRGB", $"Opened in the background (port {port}); asked about: {string.Join(", ", _targets.Where(id => !Unknown(id)))}");
            }
            catch (Exception ex) { Broke(_startedAt, T("could not be opened: ") + ex.Message); }
            return Port;
        }
    }

    public Func<bool> IsElevated { get; set; } = Cooling.AsusBiosCooling.IsElevated;

    public void Stop()
    {
        lock (_lock)
        {
            if (_process == null) return;
            Close();
            Log.Info("OpenRGB", "Background program closed");
        }
    }

    void Broke(long now, string why)
    {
        _crashes.RemoveAll(t => now - t > CrashWindowMs);
        _crashes.Add(now);
        _retryAt = now + RetryMs * (long)Math.Pow(3, _crashes.Count - 1);
        (Error, State) = (why, _crashes.Count >= MaxCrashes ? EngineState.Failed : EngineState.Waiting);
        Log.Warn("OpenRGB", $"Background program: {why} (time {_crashes.Count})");
        Close();
    }

    void Close()
    {
        try { _process?.Kill(); } catch (Exception ex) { Log.Warn("OpenRGB", "Could not close the program: " + ex.Message); }
        _process?.Dispose();
        (_process, Port, _signature, _shape) = (null, 0, null, null);
        (_silentSince, _listAt, _idleSince) = (null, null, null);
        _found.Clear();
    }

    static int FreePort(int first)
    {
        var used = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(e => e.Port).ToHashSet();
        for (int p = first; p < first + 50; p++) if (!used.Contains(p)) return p;
        throw new IOException(T("no free port found"));
    }

    // --server tek başına penceresiz çalıştırıyor
    public static string[] Arguments(int port, string folder) =>
        new[] { "--server", "--server-host", "127.0.0.1", "--server-port", port.ToString(), "--config", folder, "--noautoconnect" };

    public void Dispose()
    {
        lock (_lock) _disposed = true;
        Stop();
    }

    public bool Knows(string product) => OpenRgbInstall.Match(Names, product) != null;

    public string Explain(string id, string product)
    {
        string none = T("Raytopus can't control this product's lighting itself");
        if (State == EngineState.Off)
            return Knows(product) ? T("OpenRGB can control its lighting, but its use is turned off. Turn it on in Settings › OpenRGB")
                : T($"{none}. Whether OpenRGB knows it is unclear because its use is turned off (Settings › OpenRGB)");
        if (IsUnknown(id)) return T($"{none}, and OpenRGB doesn't know it either");
        return State switch
        {
            EngineState.NotInstalled => T($"{none}. If OpenRGB is installed, Raytopus uses it in the background on its own (Settings › OpenRGB)"),
            EngineState.Own => T($"{none}, and the open OpenRGB doesn't report this product either"),
            EngineState.Failed => T($"{none}. OpenRGB could not be asked either: {Error}"),
            _ => T("Asking OpenRGB…"),
        };
    }

    public static string Folder => Path.Combine(AppPaths.Data, "openrgb");
    public static string ConfigPath => Path.Combine(Folder, "OpenRGB.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    void WriteConfig(string exe, EngineOff off)
    {
        var user = OpenRgbInstall.UserConfig is { } path ? OpenRgbInstall.ReadConfig(path) : null;
        AppPaths.WriteAtomic(ConfigPath, BuildConfig(OpenRgbInstall.ReadConfig(ConfigPath), user, ReadNames(exe), off).ToJsonString(Json));
    }

    // listede olmayan algılayıcıyı OpenRGB kendisi açıyor
    // kullanıcının elle tanıttığı aygıtlar da alınır (ağ lambaları, QMK)
    public static JsonObject BuildConfig(JsonObject? previous, JsonObject? user, IReadOnlyList<string> names, EngineOff off)
    {
        var config = previous ?? new JsonObject();
        var detectors = new JsonObject();
        foreach (var n in names.Concat(off.Names).Concat(OpenRgbInstall.KernelDetectors).Distinct(StringComparer.Ordinal)) detectors[n] = !off.Covers(n);
        if (config["Detectors"] is not JsonObject section) config["Detectors"] = section = new JsonObject();
        section["detectors"] = detectors;
        config["LogManager"] = new JsonObject { ["log_file"] = true, ["file_count_limit"] = 3 };
        if (user != null)
        {
            foreach (var key in config.Select(p => p.Key).Where(IsManual).ToList()) config.Remove(key);
            foreach (var (key, value) in user) if (IsManual(key) && value != null) config[key] = value.DeepClone();
        }
        return config;
    }

    static bool IsManual(string section) => section.EndsWith("Devices", StringComparison.Ordinal) && section != "DebugDevices";

    // ışıklı ürün bağlanmayan ofis alıcıları; genel algılayıcılar uyuyan fareyi 7 sn bekliyor
    static readonly string[] OfficeReceivers = { "046D:C548", "046D:C52B", "046D:C532", "046D:C534", "046D:C52F" };

    // OpenRGB'ye hiç sorulmayanlar
    static readonly HashSet<string> OwnModels = CorsairKeyboardModel.All.SelectMany(m => new[] { m.UsbId, m.ReceiverUsbId })
        .Concat(AuraLight.Pids.Select(p => $"{AuraLight.Vid:X4}:{p:X4}")).Concat(OfficeReceivers).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsOwnModel(string usbId) => OwnModels.Contains(usbId) || LightModels.All.Any(m => m.UsbId.Equals(usbId, StringComparison.OrdinalIgnoreCase) && LightModels.IsOurs(m));

    static readonly HashSet<string> OwnNames = CorsairKeyboardModel.All.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
    // OpenRGB'de aile adıyla geçenler
    static readonly string[] AuraNames = { "ASUS Aura Motherboard", "ASUS Aura Addressable" }, SlipstreamNames = { "Corsair Slipstream Wireless Receiver HW", "Corsair Slipstream Wireless Receiver SW" },
        LogitechNames = { "Logitech HID++ 2.0", "Logitech Lightspeed Receiver" };

    public static bool IsOwnName(string detector) => OwnNames.Contains(detector) || LightModels.All.Any(m => m.Detectors.Contains(detector) && LightModels.IsOurs(m)) || AuraNames.Contains(detector);

    // üretici programı açık olan markaya karışılmaz; Razer hariç, renkler Synapse'in kanalından gidiyor
    public static List<EngineTarget> Targets(IEnumerable<UsbDeviceInfo> usb, IReadOnlyList<InternalPart> parts, IReadOnlySet<string> apps)
    {
        var list = new List<EngineTarget>();
        foreach (var u in usb)
            if (!IsOwnModel(u.Id) && Blocker(u.Vendor, u.Product, apps) == null) list.Add(new(u.Id, u.Product, u.Kind ?? DeviceType.Unknown));
        foreach (var p in parts)
            if (p is { Type: DeviceType.Gpu, Id: { } id } && Blocker("", p.Name, apps) == null) list.Add(new(id, p.Name, p.Type));
        list.Add(EngineTarget.Computer);
        return list;
    }

    public static EngineOff OffFor(IEnumerable<UsbDeviceInfo> usb, IReadOnlyList<InternalPart> parts, IReadOnlySet<string> apps)
    {
        var plugged = usb.ToList();
        var names = OwnNames.Concat(LightModels.All.Where(LightModels.IsOurs).SelectMany(m => m.Detectors)).ToHashSet(StringComparer.Ordinal);
        // aile adı başka modelleri de kapsıyor, yalnızca bizimki takılıysa kapatılır
        if (plugged.Any(u => AuraLight.Pids.Any(p => u.Id == $"{AuraLight.Vid:X4}:{p:X4}"))) names.UnionWith(AuraNames);
        if (plugged.Any(u => CorsairKeyboardModel.All.Any(m => m.ReceiverUsbId == u.Id))) names.UnionWith(SlipstreamNames);
        var logitech = plugged.Where(u => u.Vid == "046D").ToList();
        if (logitech.Count > 0 && logitech.All(u => IsOwnModel(u.Id))) names.UnionWith(LogitechNames);
        else if (logitech.Any(u => IsOwnModel(u.Id) && !OfficeReceivers.Contains(u.Id))) names.Add(LogitechNames[0]);
        var brands = plugged.Where(u => Blocker(u.Vendor, u.Product, apps) != null).Select(u => u.Vendor)
            .Concat(parts.Where(p => p.Type == DeviceType.Gpu && Blocker("", p.Name, apps) != null).Select(p => p.Name.Split(' ')[0]));
        return new(names, brands.ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    public static string? Blocker(string vendor, string product, IReadOnlySet<string> apps) =>
        VendorSoftware.ConflictFor(vendor, product, apps) is { } app && app != "Razer Synapse" ? app : null;
}
