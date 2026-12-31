using System.Diagnostics;
using RaytopusStudio.Core.Control;

namespace RaytopusStudio.Core.Razer;

// Src[yuva] = LED numarası, -1 boş
public sealed record ChromaMap(ChromaKind Kind, int[] Src)
{
    public static ChromaKind? KindFor(DeviceType t) => t switch
    {
        DeviceType.Keyboard => ChromaKind.Keyboard,
        DeviceType.Mouse => ChromaKind.Mouse,
        DeviceType.Mousemat => ChromaKind.Mousepad,
        DeviceType.Headset => ChromaKind.Headset,
        DeviceType.Keypad => ChromaKind.Keypad,
        DeviceType.LedStrip or DeviceType.Light or DeviceType.Speaker or DeviceType.Accessory or DeviceType.HeadsetStand => ChromaKind.ChromaLink,
        _ => null,
    };

    // null: kategorisi yok
    public static ChromaMap? Build(RgbDevice d)
    {
        if (d.ColorCount == 0 || KindFor(d.Type) is not { } kind) return null;
        var src = new int[ChromaSdk.SlotCount(kind)];
        Array.Fill(src, -1);
        // yuva sırası bilinen ürünlerde tanım dosyasından (Firefly V2'de ters)
        if (DeviceDefinitions.ChromaSlots(d) is { } slots)
        {
            for (int k = 0; k < src.Length && k < slots.Length; k++) if (slots[k] < d.ColorCount) src[k] = slots[k];
            return src.Any(s => s >= 0) ? new ChromaMap(kind, src) : null;
        }
        switch (kind)
        {
            case ChromaKind.Keyboard:
                // tuş adı biliniyorsa yeri oradan, çünkü her modelin matrisi Chroma ızgarasıyla aynı değil
                bool matrix = FromMatrix(d, src, ChromaSdk.KeyboardRows, ChromaSdk.KeyboardCols);
                if (!ByName(d, src) && !matrix)
                {
                    if (d.ColorCount == src.Length) for (int i = 0; i < src.Length; i++) src[i] = i;
                    else Nearest(d, src, ChromaSdk.KeyboardRows, ChromaSdk.KeyboardCols);
                }
                break;
            case ChromaKind.Keypad:
                if (!FromMatrix(d, src, ChromaSdk.KeypadRows, ChromaSdk.KeypadCols)) Nearest(d, src, ChromaSdk.KeypadRows, ChromaSdk.KeypadCols);
                break;
            case ChromaKind.Mouse:
                MapMouse(d, src);
                break;
            default:
                // LED'ler sırayla; yuva fazlaysa boş kalır, LED fazlaysa yayılır
                for (int k = 0; k < src.Length; k++)
                    src[k] = d.ColorCount <= src.Length ? (k < d.ColorCount ? k : -1) : k * d.ColorCount / src.Length;
                break;
        }
        return src.Any(s => s >= 0) ? new ChromaMap(kind, src) : null;
    }

    // Cynosa Chroma'nın matrisi ızgaranın kendisi
    static readonly string[] KeyGrid = Native.RazerModel.Find(0x022A)!.Keys!;

    static bool ByName(RgbDevice d, int[] src)
    {
        var at = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < d.LedNames.Length && i < d.ColorCount; i++)
            if (d.LedNames[i].StartsWith("Key: ", StringComparison.OrdinalIgnoreCase)) at.TryAdd(d.LedNames[i], i);
        var found = Enumerable.Range(0, src.Length).Where(k => at.ContainsKey(KeyGrid[k])).ToList();
        if (found.Count < 40) return false;
        foreach (int k in found) src[k] = at[KeyGrid[k]];
        return true;
    }

    static bool FromMatrix(RgbDevice d, int[] src, int rows, int cols)
    {
        bool any = false;
        foreach (var z in d.Zones)
        {
            if (z.Matrix is not { } m || z.MatrixHeight != rows || z.MatrixWidth != cols) continue;
            for (int i = 0; i < m.Length; i++)
                if (m[i] != 0xFFFFFFFF && z.StartIndex + (int)m[i] < d.ColorCount) { src[i] = z.StartIndex + (int)m[i]; any = true; }
        }
        return any;
    }

    static void Nearest(RgbDevice d, int[] src, int rows, int cols)
    {
        var pts = d.LocalPoints;
        if (pts.Length == 0) return;
        double w = Math.Max(1e-6, d.Width), h = Math.Max(1e-6, d.Height);
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                double x = (c + 0.5) / cols * w, y = (r + 0.5) / rows * h;
                int best = -1; double bd = double.MaxValue;
                for (int i = 0; i < pts.Length; i++)
                {
                    double dd = (pts[i].X - x) * (pts[i].X - x) + (pts[i].Y - y) * (pts[i].Y - y);
                    if (dd < bd) { bd = dd; best = i; }
                }
                src[r * cols + c] = best;
            }
    }

    // 9 x 7; tekerlek (2,3), arka ışık (4,3), logo (7,3), halka: sol (1-7,0), alt (8,1-5), sağ (7-1,6)
    static readonly (int R, int C)[] MouseRing =
        Enumerable.Range(1, 7).Select(r => (r, 0))
        .Concat(Enumerable.Range(1, 5).Select(c => (8, c)))
        .Concat(Enumerable.Range(1, 7).Reverse().Select(r => (r, 6)))
        .ToArray();

    static void MapMouse(RgbDevice d, int[] src)
    {
        const int cols = ChromaSdk.MouseCols;
        var rest = new List<int>();
        for (int i = 0; i < d.ColorCount; i++)
        {
            string n = i < d.LedNames.Length ? d.LedNames[i] : "";
            if (n.Contains("scroll", StringComparison.OrdinalIgnoreCase) || n.Contains("wheel", StringComparison.OrdinalIgnoreCase)) src[2 * cols + 3] = i;
            else if (n.Contains("logo", StringComparison.OrdinalIgnoreCase)) src[7 * cols + 3] = i;
            else if (n.Contains("backlight", StringComparison.OrdinalIgnoreCase)) src[4 * cols + 3] = i;
            else rest.Add(i);
        }
        // kalan LED'ler halkaya eşit aralıkla
        if (rest.Count > 0)
            for (int k = 0; k < MouseRing.Length; k++)
                src[MouseRing[k].R * cols + MouseRing[k].C] = rest[k * rest.Count / MouseRing.Length];
        if (d.ColorCount == 1) src[7 * cols + 3] = 0;
    }
}

// Synapse açıkken doğrudan yazmak titretiyor, renkler onun SDK'sından gider
public sealed class ChromaBackend : IDisposable
{
    sealed class Target
    {
        public required RgbDevice Device;
        public required ChromaMap Map;
        public Rgb[]? Latest;
        public Rgb[]? LastSent;
        public long LastSendTicks;
        public int Fps = 30;
        public int LastError;
    }

    readonly object _lock = new();
    readonly Dictionary<string, Target> _targets = new();
    readonly AutoResetEvent _signal = new(false);
    readonly ManualResetEventSlim _blackDone = new(true);
    Thread? _thread;
    volatile bool _stop;
    volatile bool _wantInit;
    volatile bool _blackout;
    bool _inited;
    bool _loaded;
    long _initErrorAt;
    long _failingSince;
    long _lastReinit;

    // reddedilen başlatma bu süre sonra yeniden denenir
    public static readonly TimeSpan InitRetry = TimeSpan.FromSeconds(30);
    // bu süre kesintisiz hata olursa oturum yeniden açılır
    public static readonly TimeSpan FailingReinit = TimeSpan.FromSeconds(5);

    public bool SynapseRunning { get; set; }
    public int? InitError { get; private set; }
    public bool IsInitialized => _inited;
    public bool Available => ChromaSdk.FindDll() != null && SynapseRunning && InitError == null;
    public string Status => ChromaSdk.FindDll() == null ? T("No Razer Chroma SDK")
        : !SynapseRunning ? T("Razer Chroma · Synapse is closed")
        : InitError is { } e ? T($"Razer Chroma could not be started: {ChromaSdk.Describe(e)}")
        : _inited ? T("Razer Chroma connected") : T("Razer Chroma ready");

    public event Action? StateChanged;
    public event Action<string>? SendError;

    public static bool IsRazer(RgbDevice d) =>
        d.Backend is DeviceBackend.OpenRgb or DeviceBackend.Native &&
        (d.Vendor.Contains("Razer", StringComparison.OrdinalIgnoreCase) || d.Name.StartsWith("Razer", StringComparison.OrdinalIgnoreCase) ||
         d.UsbId?.StartsWith("1532:") == true);

    public bool CanDrive(RgbDevice d) => Available && IsRazer(d) && ChromaMap.KindFor(d.Type) != null && d.ColorCount > 0;

    public void ResetError() => InitError = null;

    public void SetTargets(IEnumerable<(RgbDevice Device, ControlDecision Decision)> targets)
    {
        var wanted = targets.Where(t => t.Decision.Via == ControlDecision.ViaChroma && t.Decision.Sends).ToList();
        lock (_lock)
        {
            var old = new Dictionary<string, Target>(_targets);
            _targets.Clear();
            foreach (var (d, dec) in wanted)
            {
                if (ChromaMap.Build(d) is not { } map) continue;
                var t = old.TryGetValue(d.Key, out var prev) ? prev : new Target { Device = d, Map = map };
                t.Device = d;
                t.Map = map;
                t.Fps = Math.Max(1, dec.Fps == 0 ? 30 : dec.Fps);
                _targets[d.Key] = t;
            }
            _wantInit = _targets.Count > 0;
        }
        if (_wantInit) EnsureThread(); // Razer cihazı yoksa iş parçacığı açılmaz
        _signal.Set();
    }

    public void Submit(RgbDevice d, Rgb[] frame)
    {
        lock (_lock)
        {
            if (!_targets.TryGetValue(d.Key, out var t) || ReferenceEquals(t.Latest, frame)) return;
            t.Latest = frame;
        }
        _signal.Set();
    }

    public void Blackout(int timeoutMs = 300)
    {
        if (!_inited) return;
        _blackDone.Reset();
        _blackout = true;
        _signal.Set();
        _blackDone.Wait(timeoutMs);
    }

    public void ReleaseAll()
    {
        lock (_lock) { _targets.Clear(); _wantInit = false; }
        _signal.Set();
        for (int i = 0; i < 20 && _inited; i++) Thread.Sleep(10);
    }

    void EnsureThread()
    {
        if (_thread != null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Razer Chroma sender" };
        _thread.Start();
    }

    void Loop()
    {
        var work = new List<Target>();
        bool waiting = false;
        while (!_stop)
        {
            _signal.WaitOne(waiting ? 5 : _wantInit ? 100 : 1000);
            waiting = false;
            // hata iş parçacığını öldürmesin, Razer cihazları sessizce donar
            try { Step(work, ref waiting); }
            catch (Exception ex)
            {
                SendError?.Invoke(T("Razer Chroma error: ") + ex.Message);
                try { if (_inited) ChromaSdk.UnInit(); } catch { }
                _inited = false;
                Thread.Sleep(1000);
            }
        }
        if (_inited) { try { ChromaSdk.UnInit(); } catch { } _inited = false; }
    }

    void Step(List<Target> work, ref bool waiting)
    {
        {
            // Synapse geç açılmış olabilir
            if (InitError != null && _initErrorAt != 0 && Stopwatch.GetElapsedTime(_initErrorAt) >= InitRetry)
            {
                InitError = null;
                _initErrorAt = 0;
                StateChanged?.Invoke();
            }

            if (_wantInit && !_inited && InitError == null && SynapseRunning)
            {
                if (!_loaded)
                {
                    var err = ChromaSdk.TryLoad();
                    if (err != null) { InitError = -1; _initErrorAt = Stopwatch.GetTimestamp(); SendError?.Invoke(err); StateChanged?.Invoke(); return; }
                    _loaded = true;
                }
                int r = ChromaSdk.Init();
                if (r == ChromaSdk.Success || r == 1152) { _inited = true; _failingSince = 0; Thread.Sleep(150); }
                else { InitError = r; _initErrorAt = Stopwatch.GetTimestamp(); }
                StateChanged?.Invoke();
                if (!_inited) return;
            }
            if (_inited && (!_wantInit || !SynapseRunning))
            {
                try { ChromaSdk.UnInit(); } catch { }
                _inited = false;
                lock (_lock) foreach (var t in _targets.Values) t.LastSent = null;
                StateChanged?.Invoke();
                return;
            }
            if (!_inited) return;

            work.Clear();
            long now = Stopwatch.GetTimestamp();
            bool black = _blackout;
            _blackout = false;
            lock (_lock)
            {
                foreach (var t in _targets.Values)
                {
                    if (black) { t.Latest = new Rgb[t.Device.ColorCount]; t.LastSent = null; t.LastSendTicks = 0; }
                    if (t.Latest is not { } f || f.Length != t.Device.ColorCount) continue;
                    if (t.LastSent != null && f.AsSpan().SequenceEqual(t.LastSent) &&
                        Stopwatch.GetElapsedTime(t.LastSendTicks, now).TotalSeconds < DeviceRouter.KeepAliveSeconds) continue;
                    if (t.LastSendTicks != 0 && Stopwatch.GetElapsedTime(t.LastSendTicks, now).TotalSeconds < 1.0 / t.Fps) { waiting = true; continue; }
                    work.Add(t);
                }
            }
            bool anyOk = false, anyFail = false;
            foreach (var t in work)
            {
                var frame = t.Latest!;
                var src = t.Map.Src;
                var param = new uint[src.Length];
                for (int k = 0; k < src.Length; k++)
                    if (src[k] >= 0 && src[k] < frame.Length)
                    {
                        var c = frame[src[k]];
                        param[k] = (uint)(c.R | (c.G << 8) | (c.B << 16)); // 0x00BBGGRR
                    }
                int r = ChromaSdk.Send(t.Map.Kind, param);
                if (r != ChromaSdk.Success && r != t.LastError) SendError?.Invoke(T($"{t.Device.Name}: could not send to Chroma ({ChromaSdk.Describe(r)})"));
                t.LastError = r;
                t.LastSent = frame;
                t.LastSendTicks = Stopwatch.GetTimestamp();
                if (r == ChromaSdk.Success) anyOk = true; else anyFail = true;
            }
            if (black) _blackDone.Set();

            // Synapse yeniden başladıysa oturum bayat
            if (anyOk) _failingSince = 0;
            else if (anyFail)
            {
                if (_failingSince == 0) _failingSince = Stopwatch.GetTimestamp();
                else if (ShouldReinit(Stopwatch.GetElapsedTime(_failingSince),
                             _lastReinit == 0 ? TimeSpan.MaxValue : Stopwatch.GetElapsedTime(_lastReinit)))
                {
                    try { ChromaSdk.UnInit(); } catch { }
                    _inited = false;
                    _failingSince = 0;
                    _lastReinit = Stopwatch.GetTimestamp();
                    lock (_lock) foreach (var t in _targets.Values) { t.LastSent = null; t.LastError = 0; }
                    SendError?.Invoke(T("Razer Chroma is not answering · reopening the session"));
                    StateChanged?.Invoke();
                }
            }
        }
    }

    // son açılıştan beri en az 10 sn
    public static bool ShouldReinit(TimeSpan failingFor, TimeSpan sinceLastReinit) =>
        failingFor >= FailingReinit && sinceLastReinit >= TimeSpan.FromSeconds(10);

    public void Dispose()
    {
        lock (_lock) { _targets.Clear(); _wantInit = false; }
        _stop = true;
        _signal.Set();
        _thread?.Join(800);
    }
}
