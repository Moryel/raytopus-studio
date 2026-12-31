using System.Diagnostics;
using RaytopusStudio.Core.Control;

namespace RaytopusStudio.Core.Icue;

// iCUE açık kalır, sürülen cihazlarda özel ışık kontrolü istenir
public sealed class IcueBackend : IDisposable
{
    sealed class Target
    {
        public required RgbDevice Device;
        public required uint[] LedIds;
        public Rgb[]? Latest;
        public Rgb[]? LastSent;
        public long LastSendTicks;
        public int Fps = 30;
    }

    IcueSdk.SessionStateChangedHandler? _handler; // GC toplamasın
    Dictionary<string, uint[]> _ledIds = new();
    readonly Dictionary<string, Target> _targets = new();
    readonly HashSet<string> _controlled = new();
    // SDK bu kilit altında çağrılmaz, iCUE yavaşlarsa ışık döngüsü beklemesin
    readonly object _lock = new();
    readonly object _sdk = new();
    // önceden hazırlanan kare karartmadan sonra gönderilmesin
    int _epoch;
    bool _claim;
    long _claimAgainAt;
    readonly AutoResetEvent _signal = new(false);
    Thread? _thread;
    volatile bool _stop;
    bool _loaded;

    public IcueSdk.SessionState State { get; private set; } = IcueSdk.SessionState.Closed;
    public bool IsConnected => State == IcueSdk.SessionState.Connected;
    public string Status { get; private set; } = T("The iCUE plugin has not started");
    public string? ServerVersion { get; private set; }
    public IReadOnlyList<RgbDevice> Devices { get; private set; } = Array.Empty<RgbDevice>();

    public event Action? StateChanged;
    public event Action<string>? SendError;

    // sonuç StateChanged ile gelir
    public bool Start()
    {
        if (!_loaded)
        {
            var err = IcueSdk.TryLoad();
            if (err != null) { Status = err; return false; }
            _loaded = true;
        }
        _handler ??= OnSessionState;
        var e = IcueSdk.CorsairConnect(_handler, IntPtr.Zero);
        if (e != IcueSdk.Error.Success) { Status = T("Could not connect to iCUE: ") + IcueSdk.Describe(e); return false; }
        Status = T("Connecting to iCUE…");
        if (_thread == null)
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "iCUE sender" };
            _thread.Start();
        }
        return true;
    }

    public void Restart()
    {
        if (!_loaded) { Start(); return; }
        try { IcueSdk.CorsairDisconnect(); } catch { }
        State = IcueSdk.SessionState.Closed;
        Start();
    }

    void OnSessionState(IntPtr context, ref IcueSdk.SessionStateChanged e)
    {
        State = e.State;
        ServerVersion = e.Details.Server.ToString();
        Status = e.State switch
        {
            IcueSdk.SessionState.Connected => T($"iCUE connected · SDK server {e.Details.Server}"),
            IcueSdk.SessionState.Connecting => T("Connecting to iCUE…"),
            IcueSdk.SessionState.Timeout => T("iCUE did not answer (is iCUE open?)"),
            IcueSdk.SessionState.ConnectionRefused => T("iCUE refused the connection: enable the SDK in iCUE settings"),
            IcueSdk.SessionState.ConnectionLost => T("The iCUE connection was lost"),
            _ => T("iCUE is not connected"),
        };
        if (e.State != IcueSdk.SessionState.Connected)
            lock (_lock) { _targets.Clear(); _controlled.Clear(); }
        StateChanged?.Invoke();
    }

    // null: kablolu
    public int? ReadBattery(RgbDevice d)
    {
        if (!IsConnected || d.Backend != DeviceBackend.Icue) return null;
        try { return IcueSdk.ReadInt(d.BackendId, IcueSdk.PropertyId.BatteryLevel); }
        catch { return null; }
    }

    public void LoadDevices()
    {
        if (!IsConnected)
        {
            lock (_lock) _ledIds = new();
            Devices = Array.Empty<RgbDevice>();
            return;
        }
        var filter = new IcueSdk.DeviceFilter { DeviceTypeMask = IcueSdk.DeviceType.All };
        var infos = new IcueSdk.DeviceInfo[IcueSdk.DeviceCountMax];
        var e = IcueSdk.CorsairGetDevices(ref filter, infos.Length, infos, out int count);
        if (e != IcueSdk.Error.Success) { Status = T("Could not read the iCUE device list: ") + IcueSdk.Describe(e); return; }

        var list = new List<RgbDevice>();
        var old = Devices;
        Dictionary<string, uint[]> oldIds, newIds = new();
        lock (_lock) oldIds = _ledIds;
        for (int i = 0; i < count; i++)
        {
            var info = infos[i];
            var pos = new IcueSdk.LedPosition[IcueSdk.LedCountMax];
            int n = 0;
            if (info.LedCount > 0 && IcueSdk.CorsairGetLedPositions(info.Id, pos.Length, pos, out n) != IcueSdk.Error.Success) n = 0;
            var type = MapType(info.Type);
            pos = InOrder(pos.Take(n), type);
            var ids = pos.Select(p => p.Id).ToArray();
            newIds[info.Id] = ids;
            if (old.FirstOrDefault(d => d.BackendId == info.Id) is { } same && oldIds.TryGetValue(info.Id, out var was) && was.AsSpan().SequenceEqual(ids))
            {
                list.Add(same);
                continue;
            }

            var dev = new RgbDevice
            {
                Backend = DeviceBackend.Icue,
                BackendId = info.Id,
                Name = info.Model.StartsWith("Corsair", StringComparison.OrdinalIgnoreCase) ? info.Model : "Corsair " + info.Model,
                Vendor = "Corsair",
                Type = type,
                Description = "iCUE SDK",
                Serial = info.Serial,
                Location = "iCUE",
                ColorCount = n,
                Zones = { new RgbZone { Name = T("LEDs"), LedCount = n } },
                Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor, ColorMode = RgbMode.ColorsPerLed } },
                LedNames = type == DeviceType.Keyboard ? ids.Select(Input.KeyNames.IcueName).ToArray() : Array.Empty<string>(),
            };
            dev.BuildLayout();
            if (n > 0) ApplyPositions(dev, pos);
            dev.SaveBase();
            list.Add(dev);
        }
        lock (_lock) _ledIds = newIds;
        Devices = list;
        Status = T($"iCUE connected · {list.Count} devices · SDK server {ServerVersion}");
    }

    // iCUE tuşları karışık sırada bildiriyor, profiller sırayla hatırladığı için numaraya göre dizilir
    public static IcueSdk.LedPosition[] InOrder(IEnumerable<IcueSdk.LedPosition> leds, DeviceType type) =>
        leds.OrderBy(p => type == DeviceType.Keyboard ? Input.KeyNames.IcueOrder(Input.KeyNames.IcueName(p.Id)) : 0).ThenBy(p => p.Id).ToArray();

    // mm; 1 hücre = 19,05 mm
    static void ApplyPositions(RgbDevice dev, ReadOnlySpan<IcueSdk.LedPosition> pos)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in pos)
        {
            minX = Math.Min(minX, p.Cx); maxX = Math.Max(maxX, p.Cx);
            minY = Math.Min(minY, p.Cy); maxY = Math.Max(maxY, p.Cy);
        }
        double span = Math.Max(maxX - minX, maxY - minY);
        // konum yok ya da gerçek değil (fan kanalları metrelerce uzuyor)
        if (span < 1 || span > 700) return;
        int distinct = 0;
        var seen = new HashSet<(double, double)>();
        foreach (var p in pos) if (seen.Add((Math.Round(p.Cx, 1), Math.Round(p.Cy, 1)))) distinct++;
        if (distinct < pos.Length * 0.9) return;

        var pts = new (double X, double Y)[pos.Length];
        for (int i = 0; i < pos.Length; i++)
            pts[i] = ((pos[i].Cx - minX) / DeviceShapes.CellMm + 0.6, (pos[i].Cy - minY) / DeviceShapes.CellMm + 0.6);
        dev.SetShape(pts, (maxX - minX) / DeviceShapes.CellMm + 1.2, (maxY - minY) / DeviceShapes.CellMm + 1.2);
    }

    static DeviceType MapType(IcueSdk.DeviceType t) => t switch
    {
        IcueSdk.DeviceType.Keyboard => DeviceType.Keyboard,
        IcueSdk.DeviceType.Mouse => DeviceType.Mouse,
        IcueSdk.DeviceType.Mousemat => DeviceType.Mousemat,
        IcueSdk.DeviceType.Headset => DeviceType.Headset,
        IcueSdk.DeviceType.HeadsetStand => DeviceType.HeadsetStand,
        IcueSdk.DeviceType.FanLedController or IcueSdk.DeviceType.LedController => DeviceType.LedStrip,
        IcueSdk.DeviceType.MemoryModule => DeviceType.Dram,
        IcueSdk.DeviceType.Cooler => DeviceType.Cooler,
        IcueSdk.DeviceType.Motherboard => DeviceType.Motherboard,
        IcueSdk.DeviceType.GraphicsCard => DeviceType.Gpu,
        IcueSdk.DeviceType.GameController => DeviceType.Gamepad,
        _ => DeviceType.Unknown,
    };

    public void SetTargets(IEnumerable<(RgbDevice Device, ControlDecision Decision)> targets)
    {
        if (!IsConnected) return;
        var wanted = targets.Where(t => t.Device.Backend == DeviceBackend.Icue && t.Decision.Sends && t.Device.ColorCount > 0).ToList();
        lock (_lock)
        {
            var old = new Dictionary<string, Target>(_targets);
            _targets.Clear();
            foreach (var (d, dec) in wanted)
            {
                if (!_ledIds.TryGetValue(d.BackendId, out var ids) || ids.Length != d.ColorCount) continue;
                var t = old.TryGetValue(d.BackendId, out var prev) ? prev : new Target { Device = d, LedIds = ids };
                t.Device = d;
                t.LedIds = ids;
                t.Fps = dec.Kind == ControlKind.Live ? Math.Max(1, dec.Fps) : 30;
                _targets[d.BackendId] = t;
            }
            _claim = true;
        }
        _signal.Set();
    }

    // alınamayan kontrol 5 sn'de bir yeniden istenir
    void Claim()
    {
        List<string> release;
        List<(string Id, string Name)> request;
        lock (_lock)
        {
            if (!_claim && (_claimAgainAt == 0 || Environment.TickCount64 < _claimAgainAt)) return;
            _claim = false;
            _claimAgainAt = 0;
            release = _controlled.Where(id => !_targets.ContainsKey(id)).ToList();
            request = _targets.Values.Where(t => !_controlled.Contains(t.Device.BackendId)).Select(t => (t.Device.BackendId, t.Device.Name)).ToList();
        }
        foreach (var id in release)
        {
            lock (_sdk) IcueSdk.CorsairReleaseControl(id);
            lock (_lock) _controlled.Remove(id);
        }
        foreach (var (id, name) in request)
        {
            IcueSdk.Error e;
            lock (_sdk) e = IcueSdk.CorsairRequestControl(id, IcueSdk.AccessLevel.ExclusiveLightingControl);
            lock (_lock)
            {
                if (e == IcueSdk.Error.Success) _controlled.Add(id);
                else _claimAgainAt = Environment.TickCount64 + 5000;
            }
            Report(name, T("could not take control"), e == IcueSdk.Error.Success ? null : IcueSdk.Describe(e));
        }
    }

    public void Submit(RgbDevice d, Rgb[] frame)
    {
        lock (_lock)
        {
            if (_targets.TryGetValue(d.BackendId, out var t)) t.Latest = frame;
        }
        _signal.Set();
    }

    void Loop()
    {
        var work = new List<(string Id, string Name, uint[] Leds, Rgb[] Frame)>();
        bool waiting = false;
        while (!_stop)
        {
            _signal.WaitOne(waiting ? 5 : 100);
            waiting = false;
            // hata iş parçacığını düşürmesin
            try { Step(work, ref waiting); }
            catch (Exception ex)
            {
                Report("Corsair", T("could not send color"), ex.Message);
                Thread.Sleep(500);
            }
        }
    }

    void Step(List<(string Id, string Name, uint[] Leds, Rgb[] Frame)> work, ref bool waiting)
    {
        Claim();
        work.Clear();
        long now = Stopwatch.GetTimestamp();
        int epoch;
        // gönderirken karartma ya da yenileme listeyi değiştirebilir
        lock (_lock)
        {
            epoch = _epoch;
            foreach (var t in _targets.Values)
            {
                if (t.Latest is not { } f || f.Length != t.LedIds.Length) continue;
                if (t.LastSent != null && f.AsSpan().SequenceEqual(t.LastSent) &&
                    Stopwatch.GetElapsedTime(t.LastSendTicks, now).TotalSeconds < DeviceRouter.KeepAliveSeconds) continue;
                if (t.LastSendTicks != 0 && Stopwatch.GetElapsedTime(t.LastSendTicks, now).TotalSeconds < 1.0 / t.Fps) { waiting = true; continue; }
                t.LastSent = f;
                t.LastSendTicks = now;
                work.Add((t.Device.BackendId, t.Device.Name, t.LedIds, f));
            }
        }
        foreach (var (id, name, leds, frame) in work)
        {
            var colors = new IcueSdk.LedColor[frame.Length];
            for (int i = 0; i < frame.Length; i++)
                colors[i] = new IcueSdk.LedColor { Id = leds[i], R = frame[i].R, G = frame[i].G, B = frame[i].B, A = 255 };
            IcueSdk.Error e;
            lock (_sdk)
            {
                if (epoch != Volatile.Read(ref _epoch)) return; // arada karartılmış
                e = IcueSdk.CorsairSetLedColors(id, colors.Length, colors);
            }
            Report(name, T("could not send color"), e == IcueSdk.Error.Success ? null : IcueSdk.Describe(e));
        }
    }

    readonly Dictionary<string, string> _lastError = new();

    // aynı hata saniyede 30 kez yazılmasın
    void Report(string device, string what, string? error)
    {
        string key = device + "|" + what;
        if (error == null) { _lastError.Remove(key); return; }
        if (_lastError.TryGetValue(key, out var old) && old == error) return;
        _lastError[key] = error;
        SendError?.Invoke($"{device}: {what} ({error})");
    }

    // iCUE takıldıysa uyku ya da çıkış gecikmesin
    bool WithSdk(Action a)
    {
        if (!Monitor.TryEnter(_sdk, 500)) return false;
        try { a(); return true; }
        catch { return false; }
        finally { Monitor.Exit(_sdk); }
    }

    public void Blackout()
    {
        if (!IsConnected) return;
        List<(string Id, uint[] Leds)> all;
        lock (_lock)
        {
            _epoch++;
            all = _targets.Values.Select(t => (t.Device.BackendId, t.LedIds)).ToList();
            foreach (var t in _targets.Values)
            {
                t.LastSent = new Rgb[t.LedIds.Length];
                t.Latest = null;
            }
        }
        WithSdk(() =>
        {
            foreach (var (id, leds) in all)
                IcueSdk.CorsairSetLedColors(id, leds.Length, leds.Select(l => new IcueSdk.LedColor { Id = l, A = 255 }).ToArray());
        });
    }

    public void ReleaseAll()
    {
        if (!_loaded) return;
        List<string> held;
        lock (_lock)
        {
            _epoch++;
            _targets.Clear();
            held = _controlled.ToList();
            _controlled.Clear();
        }
        WithSdk(() => { foreach (var id in held) IcueSdk.CorsairReleaseControl(id); });
    }

    public void Dispose()
    {
        _stop = true;
        _signal.Set();
        _thread?.Join(500);
        if (!_loaded) return;
        ReleaseAll();
        WithSdk(() => IcueSdk.CorsairDisconnect());
    }
}
