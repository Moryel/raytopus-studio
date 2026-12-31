using System.Diagnostics;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Timing;

namespace RaytopusStudio.Core.Lighting;

public sealed class LoopDevice
{
    public required RgbDevice Device { get; init; }
    public required LedSurface Surface { get; init; }

    ControlDecision _decision = new(ControlKind.Off, "", "");
    public ControlDecision Decision
    {
        get => _decision;
        set
        {
            if (value.Kind != _decision.Kind || value.ModeIndex != _decision.ModeIndex) StaticReset = true;
            _decision = value;
        }
    }

    // dizi yerinde değişmez, yeni karede yenisi gelir
    public Rgb[] Frame { get => _frame; internal set => _frame = value; }
    volatile Rgb[] _frame = Array.Empty<Rgb>();

    internal volatile bool StaticReset = true;
    internal Rgb StaticColor;
    internal double StaticTime;
    // kalıcı hafızasına kaydeden cihaza verilen kare; null: henüz verilmedi
    internal Rgb[]? Kept;
}

// kendi iş parçacığı, saniyede 30 kare; hiçbir hata döngüyü durdurmaz
public sealed class LightingLoop : IDisposable
{
    public const int Fps = 30;
    // durağan görüntüde; Wake beklemeyi keser
    const double StillMs = 400;
    const int StaticChangeThreshold = 12;
    // sn; görüntü durulunca seçilen renk uzun beklemez
    const double SettledInterval = 2;
    public const double IdentifyStep = 0.35;
    // sn; renk seçerken ara tonlar kalıcı hafızaya yazılmasın
    public const double PermanentSettle = 3;

    readonly LightingEngine _engine;
    readonly Action<RgbDevice, Rgb[]> _send;
    readonly Func<double> _audio;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly AutoResetEvent _wake = new(false);
    readonly Thread _thread;
    volatile bool _stop;

    volatile LoopDevice[] _devices = Array.Empty<LoopDevice>();
    volatile LedSurface[] _surfaces = Array.Empty<LedSurface>();
    volatile IReadOnlyDictionary<string, int[]>? _highlight;
    volatile Tuple<LoopDevice, double>? _identify;
    volatile Tuple<string, Rgb?, double>? _held;
    volatile int _heldLed;
    // sırayla yanarken o an yanan, 1'den başlar
    public int HeldLed => _heldLed;
    double _fps, _lastTick;
    long _errors;

    // send ve audio döngünün iş parçacığından çağrılır
    public LightingLoop(LightingEngine engine, Action<RgbDevice, Rgb[]> send, Func<double> audio)
    {
        _engine = engine;
        _send = send;
        _audio = audio;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Lighting loop" };
    }

    // sn
    public double Now => _clock.Elapsed.TotalSeconds;
    public double MeasuredFps => Volatile.Read(ref _fps);
    public double SecondsSinceTick => Now - Volatile.Read(ref _lastTick);
    public long Errors => Interlocked.Read(ref _errors);
    // ms; kare aralığı 33
    public double SlowestFrameMs => Volatile.Read(ref _slowest);
    double _slowest;
    public bool Resting { get => _resting; private set => _resting = value; }
    volatile bool _resting;
    // döngünün iş parçacığından, dinleyici beklememeli
    public event Action? FrameChanged;
    public bool Live { get; set; }
    public bool Paused { get; set; }

    public void Start()
    {
        if (_thread.ThreadState.HasFlag(System.Threading.ThreadState.Unstarted)) _thread.Start();
    }

    public void Wake() => _wake.Set();

    public void SetDevices(IEnumerable<LoopDevice> devices)
    {
        var list = devices.ToArray();
        _identify = null;
        _surfaces = list.Select(d => d.Surface).ToArray();
        _devices = list;
        Wake();
    }

    // cihaz anahtarı, LED numaraları; null: yok
    public void SetHighlight(IReadOnlyDictionary<string, int[]>? leds)
    {
        _highlight = leds is { Count: > 0 } ? leds : null;
        Wake();
    }

    // kalıcı hafızasına kaydeden cihazda yapılmaz
    public void Identify(LoopDevice d)
    {
        if (d.Decision.Permanent) return;
        _identify = Tuple.Create(d, Now);
        Wake();
    }

    // ışık denemesi: cihaz bu renkte kalır, renk yoksa LED'ler sırayla yanar; anahtar null: biter
    public void Hold(string? device, Rgb? color = null)
    {
        _held = device == null ? null : Tuple.Create(device, color, Now);
        Wake();
    }

    public void OnKey(int key)
    {
        _engine.OnKey(key, Now, _surfaces);
        Wake();
    }

    void Loop()
    {
        using var timer = new PreciseTimer();
        double next = Now, fpsFrom = Now;
        int frames = 0;
        while (!_stop)
        {
            double t = Now;
            bool still = false;
            Volatile.Write(ref _lastTick, t);
            try
            {
                if (!Paused)
                {
                    still = Tick(t);
                    frames++;
                    Volatile.Write(ref _slowest, Math.Max(_slowest, (Now - t) * 1000));
                }
                else still = true;
                Resting = still;
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _errors);
                Diagnostics.Log.Error("Lighting loop", "Could not produce a frame", ex);
            }
            if (t - fpsFrom >= 1)
            {
                Volatile.Write(ref _fps, frames / (t - fpsFrom));
                frames = 0;
                fpsFrom = t;
            }
            if (still)
            {
                timer.Wait(StillMs, _wake);
                double rest = t + 1.0 / Fps - Now;
                if (rest > 0) timer.Wait(rest * 1000); // sürükleme gibi sık uyandırmalar hız sınırını aşmasın
                next = Now;
                continue;
            }
            next += 1.0 / Fps;
            double ahead = next - Now;
            if (ahead > 0) timer.Wait(ahead * 1000);
            else if (ahead < -.25) next = Now; // uykudan sonra birikmiş kareleri koşturma
        }
    }

    public bool Tick(double t)
    {
        var devices = _devices;
        if (_engine.NeedsAudio) _engine.AudioLevel = _audio();
        _engine.Render(t, _surfaces);

        var highlight = _highlight;
        bool changed = false, settled = _engine.IsStill(t);
        foreach (var d in devices)
        {
            var frame = d.Surface.Frame;
            var dec = d.Decision;
            bool permanent = dec.Permanent && frame.Length > 0;
            if (permanent) HoldPermanent(d, frame, settled, t);
            bool identifying = !permanent && (HeldFrame(d, frame, t) || IdentifyFrame(d, frame, t));
            if (!identifying && highlight != null && highlight.TryGetValue(d.Device.Key, out var leds)) Blink(frame, leds, t);
            // önizleme de cihazın gerçekte göstereceğini göstersin
            if (dec.Kind == ControlKind.Static && frame.Length > 0 && !identifying && !permanent)
            {
                var c = frame[frame.Length / 2];
                // görüntü durulduysa küçük fark da yazılır
                if (d.StaticReset || (t - d.StaticTime >= (settled ? Math.Min(dec.MinIntervalSeconds, SettledInterval) : dec.MinIntervalSeconds) && MaxDiff(c, d.StaticColor) >= (settled ? 1 : StaticChangeThreshold)))
                {
                    d.StaticReset = false;
                    d.StaticColor = c;
                    d.StaticTime = t;
                }
                Array.Fill(frame, d.StaticColor);
            }
            if (d.Frame.Length != frame.Length || !frame.AsSpan().SequenceEqual(d.Frame))
            {
                d.Frame = (Rgb[])frame.Clone();
                changed = true;
            }
            if (!Live || !dec.Sends || d.Frame.Length == 0) continue;
            if (!permanent) _send(d.Device, d.Frame);
            else if (d.Kept is { } kept) _send(d.Device, kept); // seçili LED'lerin yanıp sönmesi yalnızca ekranda
        }
        if (changed) FrameChanged?.Invoke();
        return !changed && highlight == null && _identify == null && _held is not { Item2: null } && settled;
    }

    // duran renk PermanentSettle sonra cihazın olur; kareye cihazda gerçekte duran renk konur
    void HoldPermanent(LoopDevice d, Rgb[] frame, bool settled, double t)
    {
        if (_identify is { } id && id.Item1 == d) Interlocked.CompareExchange(ref _identify, null, id); // test sürerken cihazın kaynağı değişti
        if (d.StaticReset) (d.StaticReset, d.Kept, d.StaticTime) = (false, null, double.NaN);
        var c = frame[frame.Length / 2];
        if (!settled) d.StaticTime = double.NaN;
        else if (double.IsNaN(d.StaticTime) || c != d.StaticColor) (d.StaticColor, d.StaticTime) = (c, t);
        else if (t - d.StaticTime >= PermanentSettle && d.Kept?[0] != c) d.Kept = Enumerable.Repeat(c, frame.Length).ToArray();
        Array.Fill(frame, d.Kept?[0] ?? Reported(d.Device));
    }

    // cihazın Raytopus'tan önce bildirdiği renk
    static Rgb Reported(RgbDevice d) =>
        d.ActiveMode >= 0 && d.ActiveMode < d.Modes.Count && d.Modes[d.ActiveMode] is { HasModeColor: true, Colors: { Length: > 0 } c } ? c[0] : Rgb.Black;

    bool HeldFrame(LoopDevice d, Rgb[] frame, double t)
    {
        if (_held is not { } held || held.Item1 != d.Device.Key) return false;
        Array.Fill(frame, held.Item2 ?? Rgb.Black);
        if (held.Item2 != null) return true;
        var order = Enumerable.Range(0, frame.Length).Where(d.Device.HasLed).ToArray();
        if (order.Length == 0) return true;
        int at = (int)((t - held.Item3) / Math.Min(IdentifyStep, 15.0 / order.Length)) % order.Length;
        frame[order[at]] = new Rgb(255, 255, 255);
        _heldLed = at + 1;
        return true;
    }

    bool IdentifyFrame(LoopDevice d, Rgb[] frame, double t)
    {
        if (_identify is not { } id || id.Item1 != d) return false;
        // tur en fazla 15 sn sürsün
        var order = Enumerable.Range(0, frame.Length).Where(d.Device.HasLed).ToArray();
        int n = order.Length, step = (int)((t - id.Item2) / Math.Min(IdentifyStep, 15.0 / Math.Max(1, n)));
        if (n == 0 || step >= Math.Max(n, 6) + 2) { Interlocked.CompareExchange(ref _identify, null, id); return false; }
        Array.Fill(frame, new Rgb(12, 12, 12));
        frame[order[0]] = new Rgb(255, 0, 0); // ilk LED kırmızı
        if (step > 0 && step < n) frame[order[step]] = new Rgb(255, 255, 255);
        return true;
    }

    static void Blink(Rgb[] frame, int[] leds, double t)
    {
        double k = .25 + .55 * (.5 + .5 * Math.Sin(t * 8));
        foreach (int i in leds)
            if (i < frame.Length) frame[i] = Rgb.Lerp(frame[i], new Rgb(255, 255, 255), k);
    }

    static int MaxDiff(Rgb a, Rgb b) =>
        Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        if (!_thread.ThreadState.HasFlag(System.Threading.ThreadState.Unstarted) && Thread.CurrentThread != _thread) _thread.Join(1000);
    }
}