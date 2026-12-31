using System.Diagnostics;

namespace RaytopusStudio.Core.Control;

// yalnızca son kare tutulur; canlı cihaza kare değişmese de 2 sn'de bir yeniden gönderilir
public sealed class DeviceRouter : IDisposable
{
    sealed class Target
    {
        public required RgbDevice Device;
        public required ControlDecision Decision;
        public Rgb[]? Latest;
        public Rgb[]? LastSent;
        public long LastSendTicks;
        public bool Prepared;
        public bool StaticViaMode;
    }

    public const double KeepAliveSeconds = 2;

    readonly OpenRgbClient _client;
    readonly MemoryGuard _memory;
    readonly Dictionary<int, Target> _targets = new();
    readonly object _lock = new();
    readonly AutoResetEvent _signal = new(false);
    readonly Thread _thread;
    volatile bool _stop;

    public event Action<Exception>? Failed;

    public DeviceRouter(OpenRgbClient client, MemoryGuard? memory = null)
    {
        _client = client;
        _memory = memory ?? new();
        _thread = new Thread(Loop) { IsBackground = true, Name = "Raytopus router" };
        _thread.Start();
    }

    // aynı karar yeniden hazırlanmaz, mod değişimi ışığı yanıp söndürüyor
    public void SetTargets(IEnumerable<(RgbDevice Device, ControlDecision Decision)> targets)
    {
        lock (_lock)
        {
            var old = new Dictionary<int, Target>(_targets);
            _targets.Clear();
            foreach (var (d, dec) in targets)
            {
                if (!dec.Sends) _memory.Forget(d); // sürülmezken üretici programı başka renk yazabilir
                if (d.Index < 0 || !dec.Sends) continue;
                if (old.TryGetValue(d.Index, out var prev) && prev.Device.Key == d.Key &&
                    prev.Decision.Kind == dec.Kind && prev.Decision.ModeIndex == dec.ModeIndex)
                {
                    prev.Device = d;
                    prev.Decision = dec;
                    _targets[d.Index] = prev;
                }
                else
                {
                    _targets[d.Index] = new Target { Device = d, Decision = dec };
                }
            }
        }
    }

    public void Pause()
    {
        lock (_lock) _targets.Clear();
    }

    public void Submit(int deviceIndex, Rgb[] frame)
    {
        lock (_lock)
        {
            if (_targets.TryGetValue(deviceIndex, out var t)) t.Latest = frame;
        }
        _signal.Set();
    }

    void Loop()
    {
        var work = new List<(Target T, Rgb[] Frame)>();
        bool waiting = false;
        while (!_stop)
        {
            _signal.WaitOne(waiting ? 5 : 100);
            waiting = false;
            long now = Stopwatch.GetTimestamp();
            work.Clear();
            lock (_lock)
            {
                foreach (var t in _targets.Values)
                {
                    if (t.Latest is not { } frame || frame.Length != t.Device.ColorCount) continue;
                    if (t.LastSent != null && frame.AsSpan().SequenceEqual(t.LastSent) &&
                        (t.Decision.Kind != ControlKind.Live || t.StaticViaMode ||
                         Stopwatch.GetElapsedTime(t.LastSendTicks, now).TotalSeconds < KeepAliveSeconds)) continue;
                    if (t.Decision.Kind == ControlKind.Live && t.LastSendTicks != 0)
                    {
                        double elapsed = Stopwatch.GetElapsedTime(t.LastSendTicks, now).TotalSeconds;
                        if (elapsed < 1.0 / Math.Max(1, t.Decision.Fps)) { waiting = true; continue; }
                    }
                    work.Add((t, frame));
                }
            }

            try
            {
                foreach (var (t, frame) in work)
                {
                    bool permanent = t.Decision.Permanent;
                    if (permanent && _memory.Shows(t.Device, t.Decision.ModeIndex, frame[0]))
                    {
                        // rengi önceki bağlantıda yazılmış
                        t.StaticViaMode = t.Device.Modes[t.Decision.ModeIndex].HasModeColor;
                        t.Prepared = true;
                        t.LastSent = frame;
                        continue;
                    }
                    if (permanent && !_memory.Spend(t.Device)) continue;
                    if (!t.Prepared) Prepare(t);
                    if (t.Decision.Kind == ControlKind.Static && t.StaticViaMode)
                        _client.UpdateMode(t.Device.Index, t.Decision.ModeIndex, t.Device.Modes[t.Decision.ModeIndex].WithSingleColor(frame[0]));
                    else
                        _client.UpdateLeds(t.Device.Index, frame);
                    t.LastSent = frame;
                    t.LastSendTicks = Stopwatch.GetTimestamp();
                    if (!permanent) continue;
                    _memory.Written(t.Device, t.Decision.ModeIndex, frame[0]);
                    Diagnostics.Log.Info("OpenRGB", $"{t.Device.Name}: color #{frame[0].R:X2}{frame[0].G:X2}{frame[0].B:X2} written once to the device's permanent memory");
                }
            }
            catch (Exception ex)
            {
                _stop = true;
                Failed?.Invoke(ex);
            }

            if (work.Count > 0) Thread.Sleep(4); // hattı boğmasın
        }
    }

    void Prepare(Target t)
    {
        var d = t.Device;
        var dec = t.Decision;
        if (dec.Kind == ControlKind.Live)
        {
            _client.UpdateMode(d.Index, dec.ModeIndex, d.Modes[dec.ModeIndex].WithPerLed());
        }
        else
        {
            var mode = d.Modes[dec.ModeIndex];
            t.StaticViaMode = mode.HasModeColor;
            if (!t.StaticViaMode) _client.UpdateMode(d.Index, dec.ModeIndex, mode.WithPerLed());
        }
        t.Prepared = true;
    }

    // brief: ışık birazdan geri gelecek (uyku, kilit)
    public void Finish(ExitBehavior behavior, Func<RgbDevice, (int Index, RgbMode Mode)?> original, bool brief = false)
    {
        List<Target> list;
        lock (_lock)
        {
            list = _targets.Values.ToList();
            _targets.Clear();
        }
        if (behavior == ExitBehavior.Keep) return;
        foreach (var t in list)
        {
            try
            {
                var d = t.Device;
                if (t.Decision.Permanent)
                {
                    if (brief || !t.Prepared) continue; // Raytopus'un yazmadığı cihaz olduğu gibi kalır
                    _memory.Forget(d);
                }
                if (behavior == ExitBehavior.Off)
                {
                    if (!t.Prepared) continue;
                    if (t.Decision.Kind == ControlKind.Static && t.StaticViaMode)
                        _client.UpdateMode(d.Index, t.Decision.ModeIndex, d.Modes[t.Decision.ModeIndex].WithSingleColor(Rgb.Black));
                    else
                        _client.UpdateLeds(d.Index, new Rgb[d.ColorCount]);
                }
                else if (original(d) is { } o && !o.Mode.IsDirect && o.Index >= 0 && o.Index < d.Modes.Count)
                {
                    _client.UpdateMode(d.Index, o.Index, o.Mode);
                }
            }
            catch { /* bağlantı kopmuş */ }
        }
    }

    public void Dispose()
    {
        _stop = true;
        _signal.Set();
        _thread.Join(500);
    }
}
