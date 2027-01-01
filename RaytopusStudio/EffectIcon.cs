using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Lighting;
using RaytopusStudio.Imza;
using LightEffect = RaytopusStudio.Core.Effect;

namespace RaytopusStudio;

// Dururken sade bir simge; canlanınca çevresine halka çizilir, efekt ikisinde birlikte oynar
public sealed class EffectIcon : FrameworkElement
{
    const int N = 24, R = 48, Parts = 96;
    static readonly Rgb Rest = Of("Muted"), Track = Of("LineStrong"), Off = Rgb.Lerp(Track, Of("Hint"), .4);
    static readonly Brush OffBrush = ImzaColors.Brush(Color.FromRgb(Off.R, Off.G, Off.B));
    static readonly int[] PartAt = Enumerable.Range(0, R * R).Select(i => (int)(Turn(i % R - 23.5, i / R - 23.5) * Parts) % Parts).ToArray();
    static readonly KeyHit[] OneHit = { new(0, 0, 0) };
    static readonly int[] Presses = { 0, 3, 1, 2, 0, 1, 3, 2 };

    readonly LightEffect _fx;
    readonly EffectSettings _s;
    readonly EffectMark _mark;
    readonly double _symbol, _share;
    readonly bool _colored;
    readonly WriteableBitmap _light = new(N, N, 96, 96, PixelFormats.Bgr32, null), _ring = new(R, R, 96, 96, PixelFormats.Bgr32, null);
    readonly byte[] _lightPx = new byte[N * N * 4], _ringPx = new byte[R * R * 4];
    readonly Rgb[] _parts = new Rgb[Parts];
    readonly Brush _lightBrush;
    readonly Pen _ringPen;
    readonly FxContext _c = new();
    readonly DispatcherTimer _timer = new(DispatcherPriority.Render);
    bool _alive, _down;
    double _t, _on, _sweep;
    long _last;

    // colored: dururken de katmanın renginde
    public EffectIcon(LightEffect fx, LightLayer layer, double size, double symbol, bool colored = false)
    {
        (_fx, _mark, _symbol, _share, _colored) = (fx, Icons.Effect(fx.Id), symbol, symbol / size, colored);
        _s = LightingEngine.BuildSettings(layer, fx);
        (Width, Height, IsHitTestVisible) = (size, size, false);
        ImageBrush Over(ImageSource image, double side) => new(image) { ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, side, side), Stretch = Stretch.Fill };
        _lightBrush = Over(_light, N);
        _ringPen = new Pen(Over(_ring, size), size < 40 ? 1.5 : 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        _timer.Tick += (_, _) => Step();
        Unloaded += (_, _) => { if (!IsLoaded) Alive = false; };
        Show(0, 0, 0);
    }

    static Rgb Of(string key) { var c = ((SolidColorBrush)Application.Current.FindResource(key)).Color; return new(c.R, c.G, c.B); }

    // tepeden saat yönünde 0-1
    static double Turn(double x, double y) => (Math.Atan2(x, -y) / (2 * Math.PI) + 1) % 1;

    public bool Down { set { if (_down != value) { _down = value; InvalidateVisual(); } } }

    public bool Alive
    {
        set
        {
            if (_alive == value) return;
            _alive = value;
            if (!SystemParameters.ClientAreaAnimation) { Show(1, value ? 1 : 0, 1); return; }
            if (_on == 0) (_t, _sweep) = (0, 0);
            _last = Stopwatch.GetTimestamp();
            _timer.Interval = TimeSpan.FromMilliseconds(15);
            _timer.Start();
        }
    }

    void Step()
    {
        double dt = Math.Min(.05, Stopwatch.GetElapsedTime(_last).TotalSeconds);
        _last = Stopwatch.GetTimestamp();
        Show(_t + dt, Math.Clamp(_on + (_alive ? dt / .2 : -dt / .18), 0, 1), Math.Min(1, _sweep + dt / .45));
        if (!_alive && _on == 0) _timer.Stop();
        else if (_alive && _sweep == 1) _timer.Interval = TimeSpan.FromMilliseconds(33);
    }

    // on: 0 duruyor, 1 canlı; sweep: halkanın çizilen payı
    void Show(double t, double on, double sweep)
    {
        (_t, _on, _sweep) = (t, on, sweep);
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                double u = (x + .5) / N, v = (y + .5) / N;
                var c = _colored ? Lamp(Still(u, v), Off) : LitAtRest(u, v) ? Rest : Off;
                Put(_lightPx, y * N + x, on > 0 ? Rgb.Lerp(c, Lamp(Symbol(u, v, t), Off), on) : c);
            }
        _light.WritePixels(new Int32Rect(0, 0, N, N), _lightPx, N * 4, 0);
        if (on > 0)
        {
            for (int i = 0; i < Parts; i++) _parts[i] = Lamp(Ring(i, t), Track);
            for (int i = 0; i < PartAt.Length; i++) Put(_ringPx, i, _parts[PartAt[i]]);
            _ring.WritePixels(new Int32Rect(0, 0, R, R), _ringPx, R * 4, 0);
        }
        InvalidateVisual();
    }

    static void Put(byte[] px, int i, Rgb c) => (px[4 * i], px[4 * i + 1], px[4 * i + 2]) = (c.B, c.G, c.R);

    // sönen LED siyah değil, yanmayan çizginin renginde
    static Rgb Lamp(Rgb c, Rgb off)
    {
        double dark = 1 - Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0;
        return new((byte)(c.R + off.R * dark), (byte)(c.G + off.G * dark), (byte)(c.B + off.B * dark));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double c = Width / 2, k = _symbol / N * (_down ? .94 : 1);
        if (_on > 0)
        {
            dc.PushOpacity(_alive ? 1 : _on);
            dc.DrawGeometry(null, _ringPen, Arc(c, c - _ringPen.Thickness / 2 - (_down ? 1.5 : 0), 1 - Math.Pow(1 - _sweep, 3)));
            dc.Pop();
        }
        dc.PushTransform(new MatrixTransform(k, 0, 0, k, c - 12 * k, c - 12 * k));
        if (_mark.Dim != null) dc.DrawGeometry(_fx.NeedsAudio || _fx.Id == "reactive" ? _lightBrush : OffBrush, null, _mark.Dim);
        switch (_fx.Id)
        {
            case "rain" when _on > 0:
                int i = 0;
                foreach (var drop in ((GeometryGroup)_mark.Lit).Children)
                {
                    double from = drop.Bounds.Top, y = (from + _t * (17 + 3 * i++)) % 16;
                    dc.PushOpacity(1 - _on + _on * Math.Clamp(Math.Min(y, 15 - y) / 4, 0, 1));
                    Lit(drop, new TranslateTransform(0, (y - from) * _on));
                    dc.Pop();
                }
                break;
            case "scanner": Lit(_mark.Lit, new TranslateTransform(7 * Swing(_t) * _on, 0)); break;
            case "wheel": Lit(_mark.Lit, new RotateTransform(_t * 100 % 90 * _on, 12, 12)); break;
            case "breathing": double s = 1 - .12 * _on * (1 - Breath(_t)); Lit(_mark.Lit, new ScaleTransform(s, s, 12, 11)); break;
            default: dc.DrawGeometry(_lightBrush, null, _mark.Lit); break;
        }
        dc.Pop();

        // şekil oynar, renkler yerinde kalır
        void Lit(Geometry g, Transform t) => dc.DrawGeometry(_lightBrush, null, new GeometryGroup { Children = { g }, Transform = t });
    }

    static Geometry Arc(double c, double r, double part)
    {
        if (part > .999) return new EllipseGeometry(new Point(c, c), r, r);
        double a = part * 2 * Math.PI;
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(new Point(c, c - r), false, false);
            x.ArcTo(new Point(c + r * Math.Sin(a), c - r * Math.Cos(a)), new Size(r, r), 0, part > .5, SweepDirection.Clockwise, true, false);
        }
        return g;
    }

    double Swing(double t) => Math.Sin(t * _s.Speed * 2.4);
    double Breath(double t) => .5 - .5 * Math.Cos((t + 1.667 / _s.Speed) * _s.Speed * .6 * Math.PI);

    Rgb Ring(int part, double t)
    {
        double turn = (part + .5) / Parts, nx = .5 + .5 * Math.Sin(turn * 2 * Math.PI), ny = .5 - .5 * Math.Cos(turn * 2 * Math.PI);
        switch (_fx.Id)
        {
            case "rain": return One(t * 1.4 + 4, (Math.Floor(nx * 12) + .5) / 12, ny);
            case "fire": return One(t + 53.6, nx, .3 + .7 * ny);
            case "starlight": return Star(100 + part / 4, t);
            case "reactive":
                double side = turn * 4 + .5, off = Math.Abs(side % 1 - .5);
                return Pressed((int)side % 4, t).Scale(Math.Clamp((.46 - off) / .06, 0, 1));
            case "key-ripple": return Wave(.72, t);
            case "audio-meter": return Meter(ny, .5 + .3 * Math.Sin(t * 5.1) + .16 * Math.Sin(t * 2.3 + 1));
            case PaintEffect.EffectId:
                var (round, at) = Stroke(t);
                int piece = part / 8, pass = piece <= at ? round : round - 1;
                return pass < 0 ? Rgb.Black : Paint(piece, pass);
            default: return Field(nx, ny, t);
        }
    }

    // u, v: simgenin içinde 0-1
    Rgb Symbol(double u, double v, double t)
    {
        switch (_fx.Id)
        {
            case "scanner" or "rain": return _s.Color1;
            case "gradient": return One(t, u, v);
            case "fire": return One(t + 53.6, u, .5 + .5 * v);
            case "starlight": int star = StarAt(u, v); return Rgb.Lerp(Star(star, t), _s.Color1, star == 43 ? .5 : 0);
            case "reactive": return Pressed(v < .47 ? 0 : u < .37 ? 3 : u > .63 ? 1 : 2, t);
            case "key-ripple": return Wave(Math.Max(Math.Abs(u - .5), Math.Abs(v - .5)), t);
            case "audio-meter":
                var (col, row) = Cell(u, v);
                return Meter(1 - (row + .5) / 5, .55 + .28 * Math.Sin(t * (5.1 + col) + col * 1.9) + .2 * Math.Sin(t * 2.3 + col));
            case PaintEffect.EffectId: var (round, at) = Stroke(t); return Paint(Math.Min(at, 11), round);
            default: return Field(.5 + (u - .5) * _share, .5 + (v - .5) * _share, t);
        }
    }

    // halkayla simgenin ortak alanı
    Rgb Field(double nx, double ny, double t) => _fx.Id switch
    {
        "breathing" => One(t + 1.667 / _s.Speed, nx, ny),
        "scanner" => _s.Color1.Scale(Math.Clamp(1.25 - Math.Abs(nx - .5 - .5 * Swing(t)) / .11, 0, 1)),
        "plasma" => One(t * 1.5 + 1.7, nx, ny),
        "aurora" => Vivid(One(t * 3 + 33.4, nx, ny)),
        "lightning" => One(t * 1.5, nx, ny),
        "heartbeat" => One(t, .5 + (nx - .5) * .5, .5 + (ny - .5) * .5),
        "key-cross" => _s.Color1.Scale(Math.Clamp(1.2 - Math.Abs(Math.Max(Math.Abs(nx - .5), Math.Abs(ny - .5)) - t * .7 % .8) / .2, 0, 1)),
        "audio-pulse" => Pulse(nx, ny, .55 + .3 * Math.Sin(t * 5.1) + .15 * Math.Sin(t * 2.3)),
        "ambient" => Rgb.FromHsv(t * 70 % 360, .75, 1),
        VideoEffect.EffectId => Rgb.FromHsv((nx * 160 + ny * 120 + t * 60) % 360, .8, 1),
        ScreenMirrorEffect.EffectId => Rgb.FromHsv((nx * 300 + t * 90) % 360, .8, 1),
        _ => One(t, nx, ny),
    };

    Rgb Still(double u, double v)
    {
        switch (_fx.Id)
        {
            case "static" or "breathing" or "scanner" or "rain" or "starlight" or "lightning" or "fireflies" or "meteor" or "heartbeat" or "radar" or "key-cross" or PaintEffect.EffectId: return _s.Color1;
            case "reactive": return LitAtRest(u, v) ? _s.Color1 : Rgb.Black;
            case "audio-meter": return LitAtRest(u, v) ? Meter(1 - (Cell(u, v).Row + .5) / 5, 1) : Rgb.Black;
            case "fireworks": return Rgb.FromHsv(u * 300, .8, 1);
            case "audio-pulse": return Pulse(u, v, 1);
            case "ambient": return Rest;
            case "spectrum": return One(9 * Math.Clamp(.72 * (1 - Math.Sqrt((u - .5) * (u - .5) + (v - .742) * (v - .742)) / .4), 0, 1) / _s.Speed, u, v);
            case "fire": return One(53.6, u, .5 + .5 * v);
            case "key-ripple": return Hue(Math.Max(Math.Abs(u - .5), Math.Abs(v - .5)));
            default: return Field(u, v, 0);
        }
    }

    bool LitAtRest(double u, double v) => _fx.Id switch
    {
        "reactive" => v < .47,
        "audio-meter" => Cell(u, v) is var (col, row) && row < Icons.MeterRest[col],
        _ => true,
    };

    static (int Col, int Row) Cell(double u, double v) => (Math.Clamp((int)((u * N - 2.4) / 4.8), 0, 3), Math.Clamp((int)((20.9 - v * N) / 3.5), 0, 4));
    static int StarAt(double u, double v) => u > .68 && v < .3 ? 25 : u > .75 && v > .7 ? 3 : 43;

    Rgb Pulse(double x, double y, double level) { _s.Level = level; return One(0, x, y); }

    Rgb Meter(double y, double level) { _s.Level = level; return One(0, 0, y); }

    // 21,7: üç yıldızın da parlak olduğu an
    Rgb Star(int seed, double t) { _c.Seed = seed; return One(t * 1.6 + 21.7, 0, 0); }

    // sırayla basılan dört yön tuşu
    Rgb Pressed(int side, double t)
    {
        const double Beat = .42;
        for (int i = (int)(t / Beat), last = Math.Max(0, i - 7); i >= last; i--)
            if (Presses[i % 8] == side) { _c.LastHit = 0; return One((t - i * Beat) * 1.7, 0, 0); }
        return Rgb.Black;
    }

    // far: 0 merkez, .5 simgenin kenarı, .72 halka
    Rgb Wave(double far, double t) => Hue(far).Scale(Math.Clamp(1.3 - Math.Abs(far - t * .85 % 1.05) / .15, 0, 1));

    Rgb Hue(double far)
    {
        (_c.X, _c.Hits, _c.HitCount) = (far * 1100, OneHit, 1);
        return Vivid(One(far * 1100 / (416 * _s.Speed), 0, 0));
    }

    static (int Round, int At) Stroke(double t) => ((int)(t / .1) / 22, (int)(t / .1) % 22);
    static Rgb Paint(int piece, int pass) => Rgb.FromHsv((piece * 5 + pass * 2) % 12 * 30, .9, 1);

    static Rgb Vivid(Rgb c)
    {
        double top = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0;
        return top > 0 ? c.Scale(Math.Pow(top, .4) / top) : c;
    }

    Rgb One(double t, double nx, double ny)
    {
        (_c.T, _c.Now, _c.Nx, _c.Ny, _c.Alpha) = (t, t, nx, ny, 1);
        var r = _fx.Compute(_c, _s);
        return r.Scale(Math.Clamp(_c.Alpha, 0, 1));
    }
}
