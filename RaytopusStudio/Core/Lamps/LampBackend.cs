using System.Diagnostics;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Discovery;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;
using Windows.System;

namespace RaytopusStudio.Core.Lamps;

// HID LampArray; Windows ışığı öndeki uygulamaya ya da ayarlarda seçilen arka plan uygulamasına veriyor
public sealed class LampBackend : IDisposable
{
    sealed class Entry
    {
        public required string Id;
        public required LampArray Lamps;
        public required RgbDevice Device;
    }

    sealed class Target
    {
        public required Entry Entry;
        public Rgb[]? Latest;
        public Rgb[]? LastSent;
        public long LastSendTicks;
        public double MinInterval;
        public string? LastError;
    }

    readonly object _lock = new();
    readonly Dictionary<string, Entry> _entries = new();
    readonly Dictionary<string, Target> _targets = new();
    readonly AutoResetEvent _signal = new(false);
    DeviceWatcher? _watcher;
    Thread? _thread;
    volatile bool _stop;
    volatile bool _blackout;

    public IReadOnlyList<RgbDevice> Devices { get; private set; } = Array.Empty<RgbDevice>();
    public string Status { get; private set; } = T("Dynamic Lighting has not started");

    public event Action? DevicesChanged;
    // arka plandan
    public event Action? AvailabilityChanged;
    public event Action<string>? SendError;

    public void Start()
    {
        if (_watcher != null) return;
        try
        {
            _watcher = DeviceInformation.CreateWatcher(LampArray.GetDeviceSelector());
            _watcher.Added += async (_, info) => await AddAsync(info.Id, info.Name);
            _watcher.Removed += (_, upd) => Remove(upd.Id);
            _watcher.EnumerationCompleted += (_, _) => { Status = T($"Dynamic Lighting · {Devices.Count} devices"); DevicesChanged?.Invoke(); };
            _watcher.Start();
            Status = T("Looking for Dynamic Lighting…");
        }
        catch (Exception ex)
        {
            _watcher = null;
            Status = T("Dynamic Lighting can't be used: ") + ex.Message;
        }
        _thread ??= new Thread(Loop) { IsBackground = true, Name = "Dynamic Lighting sender" };
        if (!_thread.IsAlive) _thread.Start();
    }

    async Task AddAsync(string id, string name)
    {
        try
        {
            var la = await LampArray.FromIdAsync(id);
            if (la == null) return;
            var dev = BuildDevice(id, name, la);
            var entry = new Entry { Id = id, Lamps = la, Device = dev };
            // 22H2'den önce yalnızca etkin mi sorulabiliyor
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)) la.AvailabilityChanged += (_, _) => AvailabilityChanged?.Invoke();
            lock (_lock) { _entries[id] = entry; Devices = _entries.Values.Select(e => e.Device).ToList(); }
            Status = T($"Dynamic Lighting · {Devices.Count} devices");
            DevicesChanged?.Invoke();
        }
        catch (Exception ex)
        {
            SendError?.Invoke(T($"{name}: could not open the Dynamic Lighting device ({ex.Message})"));
        }
    }

    void Remove(string id)
    {
        lock (_lock)
        {
            if (!_entries.Remove(id)) return;
            _targets.Remove(id);
            Devices = _entries.Values.Select(e => e.Device).ToList();
        }
        Status = T($"Dynamic Lighting · {Devices.Count} devices");
        DevicesChanged?.Invoke();
    }

    static RgbDevice BuildDevice(string id, string name, LampArray la)
    {
        int n = la.LampCount;
        var vid = la.HardwareVendorId.ToString("X4");
        string vendor = UsbScanner.VendorName(vid) ?? "";
        var type = MapKind(la.LampArrayKind);
        var names = new string[n];
        if (type == DeviceType.Keyboard)
            foreach (var (vk, keyName) in KeyTable)
                try { foreach (int i in la.GetIndicesForKey(vk)) if (i >= 0 && i < n) names[i] = "Key: " + keyName; } catch { }
        for (int i = 0; i < n; i++) names[i] ??= "";

        var dev = new RgbDevice
        {
            Backend = DeviceBackend.Lamp,
            BackendId = id,
            Name = string.IsNullOrWhiteSpace(name) ? $"{vendor} {RgbDevice.TypeLabel(type)}".Trim() : name,
            Vendor = vendor,
            Type = type,
            Description = T("Windows Dynamic Lighting"),
            Location = $"Lamp: VID_{vid}&PID_{la.HardwareProductId:X4}",
            ColorCount = n,
            Zones = { new RgbZone { Name = T("Lamps"), LedCount = n } },
            Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor, ColorMode = RgbMode.ColorsPerLed } },
            LedNames = names,
        };
        dev.BuildLayout();
        if (n > 0)
        {
            // konumlar metre
            var pts = new (double X, double Y)[n];
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            for (int i = 0; i < n; i++)
            {
                var p = la.GetLampInfo(i).Position;
                pts[i] = (p.X * 1000, p.Y * 1000);
                minX = Math.Min(minX, pts[i].X); maxX = Math.Max(maxX, pts[i].X);
                minY = Math.Min(minY, pts[i].Y); maxY = Math.Max(maxY, pts[i].Y);
            }
            int distinct = pts.Select(p => (Math.Round(p.X, 1), Math.Round(p.Y, 1))).Distinct().Count();
            if (maxX - minX + maxY - minY > 1 && distinct >= n * 0.9)
            {
                for (int i = 0; i < n; i++) pts[i] = ((pts[i].X - minX) / DeviceShapes.CellMm + 0.6, (pts[i].Y - minY) / DeviceShapes.CellMm + 0.6);
                double bw = Math.Max(la.BoundingBox.X * 1000, maxX - minX) / DeviceShapes.CellMm + 1.2;
                double bh = Math.Max(la.BoundingBox.Y * 1000, maxY - minY) / DeviceShapes.CellMm + 1.2;
                dev.SetShape(pts, bw, bh);
            }
        }
        dev.SaveBase();
        return dev;
    }

    static DeviceType MapKind(LampArrayKind k) => k switch
    {
        LampArrayKind.Keyboard => DeviceType.Keyboard,
        LampArrayKind.Mouse => DeviceType.Mouse,
        LampArrayKind.GameController => DeviceType.Gamepad,
        LampArrayKind.Chassis => DeviceType.Case,
        _ when OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) && k == LampArrayKind.Headset => DeviceType.Headset,
        LampArrayKind.Scene or LampArrayKind.Notification or LampArrayKind.Furniture or LampArrayKind.Art => DeviceType.Light,
        LampArrayKind.Peripheral or LampArrayKind.Wearable => DeviceType.Accessory,
        _ => DeviceType.Unknown,
    };

    public bool IsAvailable(RgbDevice d)
    {
        Entry? e;
        lock (_lock) _entries.TryGetValue(d.BackendId, out e);
        if (e == null) return false;
        try { return e.Lamps.IsEnabled && (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) || e.Lamps.IsAvailable); }
        catch { return false; } // o anda çıkarılmış
    }

    public bool IsEnabled(RgbDevice d)
    {
        lock (_lock) return _entries.TryGetValue(d.BackendId, out var e) && e.Lamps.IsEnabled;
    }

    public void SetTargets(IEnumerable<(RgbDevice Device, ControlDecision Decision)> targets)
    {
        lock (_lock)
        {
            var old = new Dictionary<string, Target>(_targets);
            _targets.Clear();
            foreach (var (d, dec) in targets)
            {
                if (d.Backend != DeviceBackend.Lamp || !dec.Sends || !_entries.TryGetValue(d.BackendId, out var e)) continue;
                var t = old.TryGetValue(d.BackendId, out var prev) ? prev : new Target { Entry = e };
                t.Entry = e;
                double min = 0;
                try { min = e.Lamps.MinUpdateInterval.TotalSeconds; } catch { }
                t.MinInterval = Math.Max(min, 1.0 / Math.Max(1, dec.Fps == 0 ? 30 : dec.Fps));
                _targets[d.BackendId] = t;
            }
        }
        _signal.Set();
    }

    public void Submit(RgbDevice d, Rgb[] frame)
    {
        lock (_lock)
            if (_targets.TryGetValue(d.BackendId, out var t)) t.Latest = frame;
        _signal.Set();
    }

    public void Blackout() { _blackout = true; _signal.Set(); }

    public void ReleaseAll()
    {
        lock (_lock) _targets.Clear();
    }

    void Loop()
    {
        var work = new List<(Target T, Rgb[] Frame)>();
        bool waiting = false;
        while (!_stop)
        {
            _signal.WaitOne(waiting ? 5 : 100);
            waiting = false;
            try { Step(work, ref waiting); }
            catch (Exception ex)
            {
                Diagnostics.Log.Error("Dynamic Lighting", "Sender error", ex);
                Thread.Sleep(500);
            }
        }
    }

    void Step(List<(Target T, Rgb[] Frame)> work, ref bool waiting)
    {
        work.Clear();
        long now = Stopwatch.GetTimestamp();
        bool black = _blackout;
        _blackout = false;
        lock (_lock)
        {
            foreach (var t in _targets.Values)
            {
                int n = t.Entry.Device.ColorCount;
                if (black) { t.Latest = new Rgb[n]; t.LastSent = null; t.LastSendTicks = 0; }
                if (t.Latest is not { } f || f.Length != n) continue;
                if (t.LastSent != null && f.AsSpan().SequenceEqual(t.LastSent) &&
                    Stopwatch.GetElapsedTime(t.LastSendTicks, now).TotalSeconds < DeviceRouter.KeepAliveSeconds) continue;
                if (t.LastSendTicks != 0 && Stopwatch.GetElapsedTime(t.LastSendTicks, now).TotalSeconds < t.MinInterval) { waiting = true; continue; }
                t.LastSent = f;
                t.LastSendTicks = now;
                work.Add((t, f));
            }
        }
        foreach (var (t, frame) in work)
        {
            try
            {
                var colors = new Windows.UI.Color[frame.Length];
                var idx = new int[frame.Length];
                for (int i = 0; i < frame.Length; i++)
                {
                    colors[i] = Windows.UI.Color.FromArgb(255, frame[i].R, frame[i].G, frame[i].B);
                    idx[i] = i;
                }
                t.Entry.Lamps.SetColorsForIndices(colors, idx);
                t.LastError = null;
            }
            catch (Exception ex)
            {
                if (t.LastError != ex.Message) SendError?.Invoke(T($"{t.Entry.Device.Name}: could not send color ({ex.Message})"));
                t.LastError = ex.Message;
            }
        }
    }

    public void Dispose()
    {
        _stop = true;
        _signal.Set();
        try { if (_watcher is { Status: DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted }) _watcher.Stop(); } catch { }
        _thread?.Join(500);
    }

    static readonly (VirtualKey Key, string Name)[] KeyTable = BuildKeyTable();

    static (VirtualKey, string)[] BuildKeyTable()
    {
        var l = new List<(VirtualKey, string)>();
        for (char c = 'A'; c <= 'Z'; c++) l.Add(((VirtualKey)c, c.ToString()));
        for (char c = '0'; c <= '9'; c++) l.Add(((VirtualKey)c, c.ToString()));
        for (int i = 1; i <= 12; i++) l.Add(((VirtualKey)((int)VirtualKey.F1 + i - 1), $"F{i}"));
        for (int i = 0; i <= 9; i++) l.Add(((VirtualKey)((int)VirtualKey.NumberPad0 + i), $"Number Pad {i}"));
        l.AddRange(new (VirtualKey, string)[]
        {
            (VirtualKey.Escape, "Escape"), (VirtualKey.Back, "Backspace"), (VirtualKey.Tab, "Tab"), (VirtualKey.Enter, "Enter"),
            (VirtualKey.LeftControl, "Left Control"), (VirtualKey.RightControl, "Right Control"), (VirtualKey.LeftShift, "Left Shift"),
            (VirtualKey.RightShift, "Right Shift"), (VirtualKey.LeftMenu, "Left Alt"), (VirtualKey.RightMenu, "Right Alt"),
            (VirtualKey.Space, "Space"), (VirtualKey.CapitalLock, "Caps Lock"), (VirtualKey.NumberKeyLock, "Num Lock"),
            (VirtualKey.Scroll, "Scroll Lock"), (VirtualKey.Snapshot, "Print Screen"), (VirtualKey.Insert, "Insert"),
            (VirtualKey.Delete, "Delete"), (VirtualKey.Home, "Home"), (VirtualKey.End, "End"), (VirtualKey.PageUp, "Page Up"),
            (VirtualKey.PageDown, "Page Down"), (VirtualKey.Up, "Up Arrow"), (VirtualKey.Down, "Down Arrow"),
            (VirtualKey.Left, "Left Arrow"), (VirtualKey.Right, "Right Arrow"), (VirtualKey.LeftWindows, "Left Windows"),
            (VirtualKey.RightWindows, "Right Windows"), (VirtualKey.Application, "Menu"), (VirtualKey.Multiply, "Number Pad *"),
            (VirtualKey.Add, "Number Pad +"), (VirtualKey.Subtract, "Number Pad -"), (VirtualKey.Decimal, "Number Pad ."),
            (VirtualKey.Divide, "Number Pad /"),
            ((VirtualKey)0xBA, ";"), ((VirtualKey)0xBB, "="), ((VirtualKey)0xBC, ","), ((VirtualKey)0xBD, "-"), ((VirtualKey)0xBE, "."),
            ((VirtualKey)0xBF, "/"), ((VirtualKey)0xC0, "`"), ((VirtualKey)0xDB, "["), ((VirtualKey)0xDC, "\\ (ANSI)"), ((VirtualKey)0xDD, "]"),
            ((VirtualKey)0xDE, "'"),
        });
        return l.ToArray();
    }
}
