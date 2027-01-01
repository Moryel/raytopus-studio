using System.Runtime.CompilerServices;

namespace RaytopusStudio.Core.Lighting;

// konumlar sahne pikseli
public sealed class LedSurface
{
    public required string Key { get; init; }
    public required int Ordinal { get; init; }
    public required double[] Xs { get; init; }
    public required double[] Ys { get; init; }
    public required Rgb[] Frame { get; init; }
    // kapalı ve çakışan cihazlar alana katılmaz
    public bool InBounds { get; set; } = true;
    public IReadOnlyDictionary<int, int>? KeyMap { get; init; }
    public double[]? LastHit;
}

// her iş parçacığından çağrılabilir; efektin alanı kapsadığı LED'lerdir
public sealed class LightingEngine
{
    public const double FadeSeconds = 0.6;
    const int MaxHits = 24;

    sealed class Runtime
    {
        public bool Running;
        public double Start, NextRandom = -1, Level;
        public Rgb Screen;
        public bool HasScreen;
        public float[]? Grid;
    }

    sealed class CompiledLayer
    {
        // kopyalanır: katman düzenlenirken çizim yarım değer görmesin
        public required PlaybackStart Start;
        public required PlaybackEnd End;
        public required int Count;
        public required HashSet<int> StartKeys, EndKeys;
        public required Effect Effect;
        public required EffectSettings Settings;
        public required Runtime Run;
        public required double Opacity;
        public required BlendMode Blend;
        public required double Peak;
        public required HashSet<string>? Devices;
        public required Dictionary<string, HashSet<int>>? Leds;
        public required Dictionary<string, Dictionary<int, Rgb>>? Paint;
        public double MinX, MinY, W = 1, H = 1, T;
        public bool Active = true;

        public bool Covers(string key, out HashSet<int>? mask)
        {
            mask = null;
            if (Devices == null || Devices.Contains(key)) return true;
            return Leds != null && Leds.TryGetValue(key, out mask);
        }
    }

    sealed class Compiled
    {
        public required List<CompiledLayer> Layers;
        public required double Brightness;
        public bool Still;
    }

    readonly object _gate = new();

    readonly ConditionalWeakTable<LightLayer, Runtime> _runtime = new();
    readonly KeyHit[] _hits = new KeyHit[MaxHits];
    readonly FxContext _ctx = new();
    int _hitCount, _hitNext;
    Compiled _cur;
    Compiled? _prev;
    double _fadeStart = -1, _lastT;
    Rgb[] _scratch = Array.Empty<Rgb>();

    // 0-1
    public double AudioLevel { get; set; }
    // x, y, g, y 0-1
    public Func<double, double, double, double, Rgb>? ScreenAverage { get; set; }
    // R,G,B 0-255; false: kare yok
    public Func<float[], bool>? ScreenGrid { get; set; }
    public int ScreenGridW { get; set; } = Input.ScreenSampler.W;
    public int ScreenGridH { get; set; } = Input.ScreenSampler.H;
    float[] _gridIn = Array.Empty<float>();

    public bool NeedsKeys { get; private set; }
    public bool NeedsAudio { get; private set; }
    public bool NeedsScreen { get; private set; }
    public bool NeedsScreenGrid { get; private set; }

    public LightingEngine() => _cur = Compile(new LightingProfile());

    public void Load(LightingProfile profile, double t, bool crossfade)
    {
        var next = Compile(profile);
        lock (_gate)
        {
            if (crossfade) { _prev = _cur; _fadeStart = t; }
            _cur = next;
            NeedsKeys = next.Layers.Any(l => l.Effect.NeedsKeys || l.Start is PlaybackStart.AnyKey or PlaybackStart.SelectedKeys || l.End == PlaybackEnd.SelectedKeys);
            NeedsAudio = next.Layers.Any(l => l.Effect.NeedsAudio);
            NeedsScreen = next.Layers.Any(l => l.Effect.NeedsScreen);
            NeedsScreenGrid = next.Layers.Any(l => l.Effect.NeedsScreenGrid);
        }
    }

    public bool IsFading(double t) => _prev != null && t - _fadeStart < FadeSeconds;

    // kare değişmeyecek, döngü yavaşlar
    public bool IsStill(double t) => _cur.Still && !IsFading(t);

    Compiled Compile(LightingProfile p)
    {
        var hidden = p.Groups.Where(g => !g.Visible).Select(g => g.Name).ToHashSet();
        bool solo = p.Layers.Any(l => l.Solo && l.Enabled);
        var compiled = new Compiled
        {
            Brightness = Math.Clamp(p.Brightness, 0, 1),
            Layers = p.Layers.Where(l => l.Enabled && (!solo || l.Solo) && l.Opacity > 0 && (l.Group == null || !hidden.Contains(l.Group))).Select(l =>
            {
                var fx = Effect.ById(l.EffectId);
                var settings = BuildSettings(l, fx);
                return new CompiledLayer
                {
                    Start = l.Start, End = l.End, Count = l.Count, StartKeys = l.StartKeys.ToHashSet(), EndKeys = l.EndKeys.ToHashSet(),
                    Effect = fx, Settings = settings, Peak = l.Blend == BlendMode.Normal ? fx.Peak(settings) : 0, Run = _runtime.GetOrCreateValue(l),
                    Opacity = Math.Clamp(l.Opacity, 0, 1), Blend = l.Blend,
                    Devices = l.Targets.Count > 0 ? l.Targets.Where(t => !LightLayer.TryParseLedKey(t, out _, out _)).ToHashSet() : null,
                    Leds = CompileLeds(l.Targets),
                    Paint = l.IsPaint ? CompilePaint(l.Paint) : null,
                };
            }).ToList(),
        };
        compiled.Still = compiled.Layers.All(l => l.Effect.IsStill && (!l.Effect.SupportsPlayback || l.Start == PlaybackStart.Always));
        return compiled;
    }

    public static EffectSettings BuildSettings(LightLayer l, Effect fx)
    {
        var s = new EffectSettings
        {
            Color1 = Rgb.TryParseHex(l.Color1, out var c1) ? c1 : Rgb.Black,
            Color2 = Rgb.TryParseHex(l.Color2, out var c2) ? c2 : Rgb.Black,
            Speed = Math.Clamp(l.Speed, .1, 3),
            Random = l.RandomColors,
            Clip = fx.Id == VideoEffect.EffectId ? LightClip.Find(l.Clip) : null,
        };
        foreach (var p in fx.Params)
        {
            double v = l.Params.TryGetValue(p.Key, out var x) ? x : p.Key == "speed" ? l.Speed : p.Default;
            s.Set(p.Key, Math.Clamp(v, p.Min, p.Max));
        }
        if (fx.Colors == ColorKind.Stops && l.Stops.Count >= 2)
        {
            s.Lut = BuildLut(l.Stops, cyclic: false);
            s.LutCycle = BuildLut(l.Stops, cyclic: true);
        }
        return s;
    }

    public static Rgb[] BuildLut(IReadOnlyList<ColorStop> stops, bool cyclic)
    {
        var sorted = stops.Select(s => (Pos: Math.Clamp(s.Pos, 0, 1), Col: Rgb.TryParseHex(s.Color, out var c) ? c : Rgb.Black)).OrderBy(s => s.Pos).ToList();
        if (cyclic) sorted.Add((sorted[0].Pos + 1, sorted[0].Col));
        var lut = new Rgb[256];
        for (int i = 0; i < 256; i++)
        {
            double p = sorted[0].Pos + (cyclic ? i / 256.0 : Math.Max(0, i / 255.0 - sorted[0].Pos));
            if (!cyclic) p = i / 255.0;
            int k = 0;
            while (k < sorted.Count - 2 && p > sorted[k + 1].Pos) k++;
            var (a, b) = (sorted[k], sorted[Math.Min(k + 1, sorted.Count - 1)]);
            double span = b.Pos - a.Pos;
            lut[i] = Rgb.Lerp(a.Col, b.Col, span <= 0 ? 0 : (p - a.Pos) / span);
        }
        return lut;
    }

    static Dictionary<string, HashSet<int>>? CompileLeds(List<string> targets)
    {
        Dictionary<string, HashSet<int>>? map = null;
        foreach (var t in targets)
            if (LightLayer.TryParseLedKey(t, out var key, out int i))
            {
                map ??= new();
                if (!map.TryGetValue(key, out var set)) map[key] = set = new();
                set.Add(i);
            }
        return map;
    }

    static Dictionary<string, Dictionary<int, Rgb>> CompilePaint(Dictionary<string, string> paint)
    {
        var map = new Dictionary<string, Dictionary<int, Rgb>>();
        foreach (var (k, hex) in paint)
            if (LightLayer.TryParseLedKey(k, out var key, out int i) && Rgb.TryParseHex(hex, out var c))
            {
                if (!map.TryGetValue(key, out var m)) map[key] = m = new();
                m[i] = c;
            }
        return map;
    }

    public void OnKey(int key, double t, IReadOnlyList<LedSurface> surfaces)
    {
        lock (_gate) Hit(key, t, surfaces);
    }

    void Hit(int key, double t, IReadOnlyList<LedSurface> surfaces)
    {
        foreach (var s in surfaces)
        {
            if (s.KeyMap == null || !s.KeyMap.TryGetValue(key, out int led) || led >= s.Frame.Length) continue;
            if (s.LastHit == null) { s.LastHit = new double[s.Frame.Length]; Array.Fill(s.LastHit, -1e9); }
            s.LastHit[led] = t;
            _hits[_hitNext] = new KeyHit(s.Xs[led], s.Ys[led], t);
            _hitNext = (_hitNext + 1) % MaxHits;
            _hitCount = Math.Min(MaxHits, _hitCount + 1);
        }
        foreach (var l in _cur.Layers)
        {
            bool starts = l.Start == PlaybackStart.AnyKey || (l.Start == PlaybackStart.SelectedKeys && l.StartKeys.Contains(key));
            if (l.Run.Running && l.End == PlaybackEnd.SelectedKeys && l.EndKeys.Contains(key)) l.Run.Running = false;
            else if (starts) { l.Run.Running = true; l.Run.Start = t; }
        }
    }

    void Prepare(Compiled c, double t, double dt)
    {
        bool gridRead = false, gridOk = false;
        foreach (var l in c.Layers)
        {
            var run = l.Run;
            double cycle = l.Effect.CycleSeconds(l.Settings) * Math.Max(1, l.Count);
            if (!l.Effect.SupportsPlayback || l.Start == PlaybackStart.Always)
            {
                l.Active = true;
                l.T = t;
            }
            else
            {
                if (l.Start == PlaybackStart.Random && !run.Running)
                {
                    if (run.NextRandom < 0) run.NextRandom = t + 1 + Random.Shared.NextDouble() * 6;
                    if (t >= run.NextRandom) { run.Running = true; run.Start = t; run.NextRandom = -1; }
                }
                bool limited = l.End == PlaybackEnd.Count || (l.Start == PlaybackStart.Random && l.End == PlaybackEnd.Loop);
                if (run.Running && limited && t - run.Start >= cycle) run.Running = false;
                l.Active = run.Running;
                l.T = t - run.Start;
            }
            if (l.Effect.NeedsAudio)
            {
                double target = Math.Sqrt(Math.Clamp(AudioLevel, 0, 1));
                double rate = target > run.Level ? l.Settings.Boost * 3.5 : l.Settings.Decay * 1.2;
                run.Level += (target - run.Level) * Math.Min(1, rate * dt);
                l.Settings.Level = run.Level;
            }
            if (l.Effect.NeedsScreenGrid && ScreenGrid != null)
            {
                int n = ScreenGridW * ScreenGridH * 3;
                if (!gridRead)
                {
                    if (_gridIn.Length != n) _gridIn = new float[n];
                    gridOk = ScreenGrid(_gridIn);
                    gridRead = true;
                }
                if (gridOk)
                {
                    if (run.Grid == null || run.Grid.Length != n) run.Grid = (float[])_gridIn.Clone();
                    else
                    {
                        // ani sahne değişiminde LED'ler titremesin
                        float k = (float)Math.Min(1, dt * (1.5 + (1 - l.Settings.BlendAmount) * 18));
                        var g = run.Grid;
                        for (int i = 0; i < n; i++) g[i] += (_gridIn[i] - g[i]) * k;
                    }
                }
                l.Settings.ScreenGrid = run.Grid;
                l.Settings.GridW = ScreenGridW;
                l.Settings.GridH = ScreenGridH;
            }
            else if (l.Effect.NeedsScreen && ScreenAverage != null)
            {
                var (x, y, w, h) = l.Settings.ScreenRect;
                var col = ScreenAverage(x, y, w, h);
                run.Screen = run.HasScreen ? Rgb.Lerp(run.Screen, col, Math.Min(1, dt * (1.5 + (1 - l.Settings.BlendAmount) * 18))) : col;
                run.HasScreen = true;
                l.Settings.ScreenColor = run.Screen;
            }
        }
    }

    public void Render(double t, IReadOnlyList<LedSurface> surfaces)
    {
        lock (_gate) Draw(t, surfaces);
    }

    void Draw(double t, IReadOnlyList<LedSurface> surfaces)
    {
        double dt = Math.Clamp(t - _lastT, 0, .25);
        _lastT = t;
        Prepare(_cur, t, dt);
        foreach (var layer in _cur.Layers) ComputeBounds(layer, surfaces);
        foreach (var s in surfaces) RenderSurface(_cur, t, s, s.Frame);
        if (_prev == null) return;
        double k = (t - _fadeStart) / FadeSeconds;
        if (k >= 1) { _prev = null; return; }
        Prepare(_prev, t, dt);
        foreach (var layer in _prev.Layers) ComputeBounds(layer, surfaces);

        foreach (var s in surfaces)
        {
            if (_scratch.Length < s.Frame.Length) _scratch = new Rgb[s.Frame.Length * 2];
            var old = _scratch.AsSpan(0, s.Frame.Length);
            RenderSurface(_prev, t, s, old);
            double e = k * k * (3 - 2 * k);
            for (int i = 0; i < old.Length; i++) s.Frame[i] = Rgb.Lerp(old[i], s.Frame[i], e);
        }
    }

    void RenderSurface(Compiled c, double t, LedSurface s, Span<Rgb> frame)
    {
        frame.Fill(Rgb.Black);
        var fx = _ctx;
        fx.Now = t;
        fx.Hits = _hits;
        fx.HitCount = _hitCount;
        foreach (var layer in c.Layers)
        {
            if (layer.Paint != null)
            {
                if (layer.Paint.TryGetValue(s.Key, out var painted))
                    foreach (var (i, col) in painted)
                        if (i < frame.Length) frame[i] = Blend(frame[i], col, layer.Blend, layer.Opacity);
                continue;
            }
            if (!layer.Active || !layer.Covers(s.Key, out var mask)) continue;
            fx.T = layer.T;
            for (int i = 0; i < frame.Length; i++)
            {
                if (mask != null && !mask.Contains(i)) continue;
                fx.X = s.Xs[i];
                fx.Y = s.Ys[i];
                fx.Nx = (fx.X - layer.MinX) / layer.W;
                fx.Ny = (fx.Y - layer.MinY) / layer.H;
                fx.Seed = s.Ordinal * 10000 + i;
                fx.LastHit = s.LastHit != null ? s.LastHit[i] : -1e9;
                fx.Alpha = 1;
                var col = layer.Effect.Compute(fx, layer.Settings);
                if (layer.Peak > 0) frame[i] = Rgb.Lerp(frame[i], Over(frame[i], col, layer.Peak), layer.Opacity);
                else if (fx.Alpha > 0) frame[i] = Blend(frame[i], col, layer.Blend, layer.Opacity * fx.Alpha);
            }
        }
        if (c.Brightness < 1)
            for (int i = 0; i < frame.Length; i++) frame[i] = frame[i].Scale(c.Brightness);
    }

    static void ComputeBounds(CompiledLayer layer, IReadOnlyList<LedSurface> surfaces)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        for (int pass = 0; pass < 2 && minX == double.MaxValue; pass++)
            foreach (var s in surfaces)
            {
                if (pass == 0 && !s.InBounds) continue;
                if (!layer.Covers(s.Key, out var mask)) continue;
                for (int i = 0; i < s.Xs.Length; i++)
                {
                    if (mask != null && !mask.Contains(i)) continue;
                    double x = s.Xs[i], y = s.Ys[i];
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        if (minX == double.MaxValue) { minX = minY = 0; maxX = maxY = 1; }
        layer.MinX = minX;
        layer.MinY = minY;
        layer.W = Math.Max(1, maxX - minX);
        layer.H = Math.Max(1, maxY - minY);
    }

    // siyahın üstünde renk aynen kalır
    static Rgb Over(Rgb below, Rgb c, double peak)
    {
        double left = 1 - Math.Min(1, Math.Max(c.R, Math.Max(c.G, c.B)) / peak);
        return new Rgb(Sat(c.R + (int)(below.R * left)), Sat(c.G + (int)(below.G * left)), Sat(c.B + (int)(below.B * left)));
    }

    public static Rgb Blend(Rgb a, Rgb b, BlendMode mode, double opacity)
    {
        Rgb mixed = mode switch
        {
            BlendMode.Add => new Rgb(Sat(a.R + b.R), Sat(a.G + b.G), Sat(a.B + b.B)),
            BlendMode.Multiply => new Rgb((byte)(a.R * b.R / 255), (byte)(a.G * b.G / 255), (byte)(a.B * b.B / 255)),
            BlendMode.Screen => new Rgb(Scr(a.R, b.R), Scr(a.G, b.G), Scr(a.B, b.B)),
            BlendMode.Lighten => new Rgb(Math.Max(a.R, b.R), Math.Max(a.G, b.G), Math.Max(a.B, b.B)),
            _ => b,
        };
        return opacity >= 1 ? mixed : Rgb.Lerp(a, mixed, opacity);
    }

    static byte Sat(int v) => (byte)Math.Min(255, v);
    static byte Scr(byte a, byte b) => (byte)(255 - (255 - a) * (255 - b) / 255);
}
