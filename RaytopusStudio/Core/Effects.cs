namespace RaytopusStudio.Core;

public enum ColorKind { None, Single, Two, Stops }

// Options doluysa düğme grubu, değilse kaydırıcı
public sealed record ParamDef(string Key, string Label, double Min, double Max, double Default,
    string? Low = null, string? High = null, string[]? Options = null);

public sealed class EffectSettings
{
    public Rgb Color1 { get; set; } = new(0, 220, 255);
    public Rgb Color2 { get; set; } = new(255, 0, 160);
    // 0,1-3
    public double Speed { get; set; } = 1;
    // 0-1
    public double Brightness { get; set; } = 1;

    // null: efektin varsayılanı
    public Rgb[]? Lut;
    public Rgb[]? LutCycle;
    public bool Random;
    public bool TwoColors;
    public double Width = 1, CenterX = .5, CenterY = .5, Density = 1, Boost = 5, Decay = 5, BlendAmount = .5;
    public double AngleCos = 1, AngleSin;
    public int Direction = 1;
    public int Region;
    public double RegionX, RegionY, RegionW = 1, RegionH = 1;
    public double Level;
    public Rgb ScreenColor;
    // R,G,B 0-255
    public float[]? ScreenGrid;
    public int GridW, GridH;
    // 1: en yakın ekran kenarı
    public int EdgeMode;
    public double Saturation;
    public Lighting.LightClip? Clip;

    public void Set(string key, double v)
    {
        switch (key)
        {
            case "speed": Speed = v; break;
            case "width": Width = v; break;
            case "angle": AngleCos = Math.Cos(v * Math.PI / 180); AngleSin = Math.Sin(v * Math.PI / 180); break;
            case "centerX": CenterX = v; break;
            case "centerY": CenterY = v; break;
            case "density": Density = v; break;
            case "boost": Boost = v; break;
            case "decay": Decay = v; break;
            case "blend": BlendAmount = v; break;
            case "direction": Direction = v >= .5 ? -1 : 1; break;
            case "colors": TwoColors = v >= .5; break;
            case "region": Region = (int)v; break;
            case "rx": RegionX = v; break;
            case "ry": RegionY = v; break;
            case "rw": RegionW = v; break;
            case "rh": RegionH = v; break;
            case "edge": EdgeMode = v >= .5 ? 1 : 0; break;
            case "sat": Saturation = v; break;
        }
    }

    public (double X, double Y, double W, double H) ScreenRect => Region switch
    {
        1 => (0, 0, .5, 1), 2 => (.5, 0, .5, 1), 3 => (0, 0, 1, .5), 4 => (0, .5, 1, .5), 5 => (.25, .25, .5, .5),
        6 => (RegionX, RegionY, RegionW, RegionH), _ => (0, 0, 1, 1),
    };
}

public readonly record struct KeyHit(double X, double Y, double Time);

public sealed class FxContext
{
    public double T;
    public double Now;
    public double Nx, Ny, X, Y;
    public int Seed;
    public double LastHit = -1e9;
    public KeyHit[] Hits = Array.Empty<KeyHit>();
    public int HitCount;
    // 0: alttaki katman görünür
    public double Alpha = 1;
}

// nx, ny: LED'in katman alanındaki yeri (0-1)
public abstract class Effect
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract string Glyph { get; }
    public virtual ColorKind Colors => ColorKind.None;
    public virtual bool SupportsRandom => false;
    public virtual bool SupportsPlayback => false;
    public virtual bool NeedsKeys => false;
    public virtual bool IsStill => false;
    // karanlığı alttaki katmanı örtmez; en parlak hâli tam örter, 0: her yeri örter
    public virtual double Peak(EffectSettings s) => 0;
    public virtual bool ShowsBelow => false;
    public virtual bool NeedsAudio => false;
    public virtual bool NeedsScreen => false;
    public virtual bool NeedsScreenGrid => false;
    public virtual double CycleSeconds(EffectSettings s) => 3 / Math.Max(.1, s.Speed);
    public virtual IReadOnlyList<string> DefaultStops { get; } = new[] { "#FF0000", "#FFFF00", "#00FF00", "#00FFFF", "#0000FF", "#FF00FF" };
    public virtual IReadOnlyList<ParamDef> Params => Array.Empty<ParamDef>();

    public bool UsesColor1 => Colors is ColorKind.Single or ColorKind.Two;
    public bool UsesColor2 => Colors == ColorKind.Two;
    public bool UsesSpeed => Params.Any(p => p.Key == "speed");

    public abstract Rgb Compute(FxContext c, EffectSettings s);

    public Rgb Compute(double t, double nx, double ny, int seed, EffectSettings s) =>
        Compute(new FxContext { T = t, Now = t, Nx = nx, Ny = ny, Seed = seed }, s);

    protected static readonly ParamDef SpeedP = new("speed", T("Speed"), .1, 3, 1, T("Slow"), T("Fast"));
    protected static readonly ParamDef DurationP = new("speed", T("Duration"), .1, 3, 1, T("Slow"), T("Fast"));
    protected static readonly ParamDef WidthP = new("width", T("Width"), .2, 3, 1, T("Narrow"), T("Wide"));
    protected static readonly ParamDef AngleP = new("angle", T("Angle"), 0, 360, 0, "0°", "360°");
    protected static readonly ParamDef CenterXP = new("centerX", T("Center X"), 0, 1, .5, T("Left"), T("Right"));
    protected static readonly ParamDef CenterYP = new("centerY", T("Center Y"), 0, 1, .5, T("Top"), T("Bottom"));
    protected static readonly ParamDef ColorCountP = new("colors", T("Colors"), 0, 1, 0, Options: new[] { T("One"), T("Two") });

    public static readonly Effect[] All =
    {
        new StaticEffect(), new GradientEffect(), new BreathingEffect(), new SpectrumEffect(),
        new RainbowWaveEffect(), new ColorWaveEffect(), new WheelEffect(), new RippleEffect(),
        new ReactiveEffect(), new KeyRippleEffect(), new ScannerEffect(), new StarlightEffect(),
        new RainEffect(), new FireEffect(), new PlasmaEffect(), new AuroraEffect(),
        new AudioMeterEffect(), new AmbientEffect(), new ScreenMirrorEffect(), new VideoEffect(), new PaintEffect(),
        new LightningEffect(), new OceanEffect(), new LavaEffect(), new FirefliesEffect(), new MeteorEffect(), new FireworksEffect(),
        new SpiralEffect(), new MosaicEffect(), new HeartbeatEffect(), new ChaseEffect(), new RadarEffect(), new KeyCrossEffect(), new AudioPulseEffect(),
    };

    public static Effect ById(string? id) => All.FirstOrDefault(e => e.Id == id) ?? All[0];

    protected static double Max(Rgb c) => Math.Max(c.R, Math.Max(c.G, c.B));

    protected static double Frac(double v) => v - Math.Floor(v);

    protected static double Hash(int seed)
    {
        uint x = (uint)seed * 2654435761u;
        x ^= x >> 15; x *= 2246822519u; x ^= x >> 13;
        return (x & 0xFFFFFF) / 16777216.0;
    }

    protected static Rgb RandomColor(int seed) => Rgb.FromHsv(Hash(seed) * 360, 1, 1);

    protected static Rgb Ramp(EffectSettings s, double k) =>
        s.Lut != null ? s.Lut[(int)(Math.Clamp(k, 0, 1) * 255)] : Rgb.Lerp(s.Color1, s.Color2, k);

    Rgb[]? _own;

    // renk seçilmediyse efektin kendi renkleri
    protected Rgb Tone(EffectSettings s, double k) => (s.Lut ?? (_own ??= Lighting.LightingEngine.BuildLut(
        DefaultStops.Select((c, i) => new Lighting.ColorStop { Pos = i / (double)(DefaultStops.Count - 1), Color = c }).ToList(), cyclic: false)))[(int)(Math.Clamp(k, 0, 1) * 255)];

    protected static Rgb Cycle(EffectSettings s, double k)
    {
        k = Frac(k);
        return s.LutCycle != null ? s.LutCycle[Math.Min(255, (int)(k * 256))] : Rgb.FromHsv(k * 360, 1, 1);
    }

    // 0° soldan sağa
    protected static double Project(FxContext c, EffectSettings s)
    {
        double n = Math.Max(.001, Math.Abs(s.AngleCos) + Math.Abs(s.AngleSin));
        return ((c.Nx - .5) * s.AngleCos + (c.Ny - .5) * s.AngleSin) / n + .5;
    }

    static double Smooth(double k) => k * k * (3 - 2 * k);
    static double Hash3(int x, int y, int z) => Hash(x * 73856093 ^ y * 19349663 ^ z * 83492791);

    protected static double Noise(double x, double y, double z)
    {
        int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y), zi = (int)Math.Floor(z);
        double xf = Smooth(x - xi), yf = Smooth(y - yi), zf = Smooth(z - zi);
        static double L(double a, double b, double k) => a + (b - a) * k;
        double c00 = L(Hash3(xi, yi, zi), Hash3(xi + 1, yi, zi), xf);
        double c10 = L(Hash3(xi, yi + 1, zi), Hash3(xi + 1, yi + 1, zi), xf);
        double c01 = L(Hash3(xi, yi, zi + 1), Hash3(xi + 1, yi, zi + 1), xf);
        double c11 = L(Hash3(xi, yi + 1, zi + 1), Hash3(xi + 1, yi + 1, zi + 1), xf);
        return L(L(c00, c10, yf), L(c01, c11, yf), zf);
    }
}

sealed class StaticEffect : Effect
{
    public override string Id => "static";
    public override string Name => T("Static Color");
    public override string Description => T("Selected LEDs stay one color");
    public override bool IsStill => true;
    public override string Glyph => "■";
    public override ColorKind Colors => ColorKind.Single;
    public override Rgb Compute(FxContext c, EffectSettings s) => s.Color1;
}

sealed class GradientEffect : Effect
{
    public override string Id => "gradient";
    public override string Name => T("Gradient");
    public override string Description => T("A still color blend at the angle you choose");
    public override bool IsStill => true;
    public override string Glyph => "▤";
    public override ColorKind Colors => ColorKind.Stops;
    public override IReadOnlyList<string> DefaultStops { get; } = new[] { "#00DCFF", "#FF00A0" };
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { AngleP };
    public override Rgb Compute(FxContext c, EffectSettings s) => Ramp(s, Project(c, s));
}

sealed class BreathingEffect : Effect
{
    public override string Id => "breathing";
    public override bool ShowsBelow => true;
    public override double Peak(EffectSettings s) => s.Random ? 255 : s.TwoColors ? Math.Max(Max(s.Color1), Max(s.Color2)) : Max(s.Color1);
    public override string Name => T("Breathing");
    public override string Description => T("Slowly fades in and out");
    public override string Glyph => "∿";
    public override ColorKind Colors => ColorKind.Two;
    public override bool SupportsRandom => true;
    public override bool SupportsPlayback => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { ColorCountP, DurationP };
    public override double CycleSeconds(EffectSettings s) => 10 / 3.0 / Math.Max(.1, s.Speed);
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double phase = c.T * s.Speed * .3;
        int cycle = (int)Math.Floor(phase);
        double k = .5 - .5 * Math.Cos(phase * 2 * Math.PI);
        var col = s.Random ? RandomColor(cycle) : s.TwoColors && (cycle & 1) == 1 ? s.Color2 : s.Color1;
        return col.Scale(k * k);
    }
}

sealed class SpectrumEffect : Effect
{
    public override string Id => "spectrum";
    public override string Name => T("Spectrum Cycle");
    public override string Description => T("Everything changes color together");
    public override string Glyph => "◐";
    public override ColorKind Colors => ColorKind.Stops;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { DurationP };
    public override double CycleSeconds(EffectSettings s) => 9 / Math.Max(.1, s.Speed);
    public override Rgb Compute(FxContext c, EffectSettings s) => Cycle(s, c.T * s.Speed / 9);
}

sealed class RainbowWaveEffect : Effect
{
    public override string Id => "rainbow-wave";
    public override string Name => T("Wave");
    public override string Description => T("Colors sweep in the direction you choose");
    public override string Glyph => "≈";
    public override ColorKind Colors => ColorKind.Stops;
    public override bool SupportsPlayback => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { SpeedP, WidthP, AngleP };
    public override Rgb Compute(FxContext c, EffectSettings s) => Cycle(s, Project(c, s) / s.Width - c.T * s.Speed / 3);
}

sealed class ColorWaveEffect : Effect
{
    public override string Id => "color-wave";
    public override string Name => T("Two-Color Wave");
    public override string Description => T("A wave flowing between two colors");
    public override string Glyph => "≋";
    public override ColorKind Colors => ColorKind.Two;
    public override bool SupportsPlayback => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { SpeedP, WidthP, AngleP };
    public override double CycleSeconds(EffectSettings s) => 2.5 / Math.Max(.1, s.Speed);
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double k = .5 + .5 * Math.Sin(2 * Math.PI * (Project(c, s) * 1.2 / s.Width - c.T * s.Speed * .4));
        return Rgb.Lerp(s.Color1, s.Color2, k);
    }
}

sealed class WheelEffect : Effect
{
    public override string Id => "wheel";
    public override string Name => T("Color Wheel");
    public override string Description => T("Colors spin around a center point");
    public override string Glyph => "◴";
    public override ColorKind Colors => ColorKind.Stops;
    public override bool SupportsPlayback => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[]
    {
        SpeedP, CenterXP, CenterYP, new ParamDef("direction", T("Direction"), 0, 1, 0, Options: new[] { T("Clockwise"), T("Reverse") }),
    };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double a = Math.Atan2(c.Ny - s.CenterY, c.Nx - s.CenterX) / (2 * Math.PI);
        return Cycle(s, a - s.Direction * c.T * s.Speed / 3);
    }
}

sealed class RippleEffect : Effect
{
    public override string Id => "ripple";
    public override string Name => T("Ripple");
    public override string Description => T("Rings that keep spreading from one point");
    public override string Glyph => "◎";
    public override ColorKind Colors => ColorKind.Stops;
    public override bool SupportsPlayback => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { SpeedP, WidthP, CenterXP, CenterYP };
    public override double CycleSeconds(EffectSettings s) => 360 / 140.0 / Math.Max(.1, s.Speed);
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double dx = c.Nx - s.CenterX, dy = (c.Ny - s.CenterY) * .7;
        return Cycle(s, (Math.Sqrt(dx * dx + dy * dy) * 520 / s.Width - c.T * s.Speed * 140) / 360);
    }
}

sealed class ReactiveEffect : Effect
{
    public override string Id => "reactive";
    public override bool ShowsBelow => true;
    public override string Name => T("Reactive");
    public override string Description => T("The key you press lights up, then fades");
    public override string Glyph => "▣";
    public override ColorKind Colors => ColorKind.Single;
    public override bool SupportsRandom => true;
    public override bool NeedsKeys => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { new ParamDef("speed", T("Fade time"), .1, 3, 1, T("Long"), T("Short")) };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double k = 1 - (c.Now - c.LastHit) * s.Speed / 1.2;
        c.Alpha = Math.Clamp(k, 0, 1);
        return s.Random ? RandomColor((int)(c.LastHit * 1000) + c.Seed) : s.Color1;
    }
}

sealed class KeyRippleEffect : Effect
{
    public override string Id => "key-ripple";
    public override bool ShowsBelow => true;
    public override string Name => T("Key Ripple");
    public override string Description => T("A ripple that spreads across the desk from the key you press");
    public override string Glyph => "◉";
    public override ColorKind Colors => ColorKind.Stops;
    public override bool NeedsKeys => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { SpeedP, WidthP };
    public override IReadOnlyList<string> DefaultStops { get; } = new[] { "#00DCFF", "#FFFFFF", "#FF00A0" };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double best = 0, pos = 0;
        double band = 2.2 * s.Width * 16, travel = 26 * 16 * s.Speed;
        for (int i = 0; i < c.HitCount; i++)
        {
            var h = c.Hits[i];
            double age = c.Now - h.Time;
            if (age < 0 || age > 2.5 / s.Speed) continue;
            double dx = c.X - h.X, dy = c.Y - h.Y, d = Math.Sqrt(dx * dx + dy * dy);
            double k = (1 - Math.Abs(d - age * travel) / band) * (1 - age * s.Speed / 2.5);
            if (k > best) { best = k; pos = age * s.Speed / 2.5; }
        }
        c.Alpha = Math.Clamp(best, 0, 1);
        return s.Lut != null ? Ramp(s, pos) : Cycle(s, pos);
    }
}

sealed class ScannerEffect : Effect
{
    public override string Id => "scanner";
    public override bool ShowsBelow => true;
    public override double Peak(EffectSettings s) => s.Random ? 255 : Max(s.Color1);
    public override string Name => T("Scanner");
    public override string Description => T("A bar of light moving back and forth");
    public override string Glyph => "⇆";
    public override ColorKind Colors => ColorKind.Two;
    public override bool SupportsPlayback => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { SpeedP, WidthP, AngleP };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double p = Frac(c.T * s.Speed * .35);
        double pos = (p < .5 ? p * 2 : 2 - p * 2) * 1.2 - .1;
        double k = Math.Max(0, 1 - Math.Abs(Project(c, s) - pos) / (.12 * s.Width));
        return Rgb.Lerp(s.Color2.Scale(.15), s.Color1, k * k);
    }
}

sealed class StarlightEffect : Effect
{
    public override string Id => "starlight";
    public override bool ShowsBelow => true;
    public override double Peak(EffectSettings s) => s.Random ? 255 : Max(s.Color1);
    public override string Name => T("Starlight");
    public override string Description => T("LEDs twinkle at random");
    public override string Glyph => "✦";
    public override ColorKind Colors => ColorKind.Two;
    public override bool SupportsRandom => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[]
    {
        new ParamDef("density", T("Density"), .05, 1, 1, T("Sparse"), T("Dense")), DurationP,
    };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double rate = .25 + Hash(c.Seed * 7 + 3) * .35;
        double x = c.T * s.Speed * rate + Hash(c.Seed);
        int cycle = (int)Math.Floor(x);
        double p = x - cycle;
        double k = Hash(c.Seed * 31 + cycle * 17) > s.Density ? 0 : p < .12 ? p / .12 : Math.Max(0, 1 - (p - .12) / .3);
        return Rgb.Lerp(s.Color2.Scale(.12), s.Random ? RandomColor(c.Seed + cycle * 101) : s.Color1, k * k);
    }
}

sealed class RainEffect : Effect
{
    public override string Id => "rain";
    public override bool ShowsBelow => true;
    public override double Peak(EffectSettings s) => s.Random ? 255 : Max(s.Color1);
    public override string Name => T("Rain");
    public override string Description => T("Drops falling from above");
    public override string Glyph => "┊";
    public override ColorKind Colors => ColorKind.Two;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { SpeedP, new ParamDef("density", T("Column density"), .05, 1, 1, T("Sparse"), T("Dense")) };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        int col = (int)Math.Floor(c.Nx * 48);
        double k = 0;
        if (Hash(col * 53 + 5) <= s.Density)
        {
            double speed = .35 + Hash(col * 13 + 1) * .5;
            double d = Frac(c.T * s.Speed * speed + Hash(col * 31 + 7)) * 1.6 - .3 - c.Ny;
            k = d < 0 || d > .35 ? 0 : 1 - d / .35;
        }
        return Rgb.Lerp(s.Color2.Scale(.08), s.Color1, k * k);
    }
}

sealed class FireEffect : Effect
{
    public override string Id => "fire";
    public override bool ShowsBelow => true;
    public override double Peak(EffectSettings s) => s.Lut != null ? s.Lut.Max(Max) : 255;
    public override string Name => T("Fire");
    public override string Description => T("Flames flickering upward");
    public override string Glyph => "▲";
    public override ColorKind Colors => ColorKind.Stops;
    public override IReadOnlyList<string> DefaultStops { get; } = new[] { "#000000", "#C80A00", "#FF5A00", "#FFC828" };
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { SpeedP };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double n = Noise(c.Nx * 6, c.Ny * 4 + c.T * s.Speed * 1.8, c.T * s.Speed * .5);
        double heat = Math.Clamp(c.Ny * 1.15 - .25 + (n - .5) * .9, 0, 1);
        if (s.Lut != null) return Ramp(s, heat);
        if (heat < .4) return Rgb.Lerp(Rgb.Black, new Rgb(200, 10, 0), heat / .4);
        if (heat < .75) return Rgb.Lerp(new Rgb(200, 10, 0), new Rgb(255, 90, 0), (heat - .4) / .35);
        return Rgb.Lerp(new Rgb(255, 90, 0), new Rgb(255, 200, 40), (heat - .75) / .25);
    }
}

sealed class PlasmaEffect : Effect
{
    public override string Id => "plasma";
    public override string Name => T("Plasma");
    public override string Description => T("Fluid colors that melt into each other");
    public override string Glyph => "░";
    public override ColorKind Colors => ColorKind.Stops;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { SpeedP };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double tt = c.T * s.Speed * .6, nx = c.Nx, ny = c.Ny;
        double v = Math.Sin(nx * 9 + tt) + Math.Sin((ny * 7 + tt) * .8) + Math.Sin(nx * 5 + ny * 6 + tt * 1.3)
                 + Math.Sin(Math.Sqrt(nx * nx * 60 + ny * ny * 40) - tt);
        return Cycle(s, (v * 45 + tt * 30) / 360);
    }
}

sealed class AuroraEffect : Effect
{
    public override string Id => "aurora";
    public override bool ShowsBelow => true;
    public override double Peak(EffectSettings s) => Math.Max(Max(s.Color1), Max(s.Color2));
    public override string Name => T("Aurora");
    public override string Description => T("Curtains of light drifting between two colors");
    public override string Glyph => "▒";
    public override ColorKind Colors => ColorKind.Two;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { SpeedP };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double tt = c.T * s.Speed * .25;
        double band = Noise(c.Nx * 3, tt, 1.7), glow = Noise(c.Nx * 5 + 10, c.Ny * 2, tt * 1.5);
        return Rgb.Lerp(s.Color1, s.Color2, band).Scale(.15 + .85 * Math.Clamp(glow * 1.6 - .35, 0, 1));
    }
}

sealed class AudioMeterEffect : Effect
{
    public override string Id => "audio-meter";
    public override bool ShowsBelow => true;
    public override string Name => T("Audio Meter");
    public override string Description => T("LEDs rise with the sound level of your PC");
    public override string Glyph => "▂";
    public override ColorKind Colors => ColorKind.Stops;
    public override bool NeedsAudio => true;
    public override IReadOnlyList<string> DefaultStops { get; } = new[] { "#00FF6A", "#FFC800", "#FF1E1E" };
    public override IReadOnlyList<ParamDef> Params { get; } = new[]
    {
        new ParamDef("boost", T("Rise"), 1, 10, 7, T("Slow"), T("Fast")), new ParamDef("decay", T("Fall"), 1, 10, 4, T("Slow"), T("Fast")),
    };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double h = 1 - c.Ny;
        c.Alpha = Math.Clamp((s.Level - h) * 12 + 1, 0, 1);
        return s.Lut != null ? Ramp(s, h) : Rgb.FromHsv(120 - 120 * h, 1, 1);
    }
}

sealed class AmbientEffect : Effect
{
    public override string Id => "ambient";
    public override string Name => T("Screen Color");
    public override string Description => T("The average color of the screen area you choose");
    public override string Glyph => "▭";
    public override bool NeedsScreen => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[]
    {
        new ParamDef("region", T("Area"), 0, 6, 0, Options: new[] { T("Full"), T("Left"), T("Right"), T("Top"), T("Bottom"), T("Center"), T("Custom") }),
        new ParamDef("blend", T("Smoothing"), 0, 1, .5, T("Precise"), T("Smooth")),
        new ParamDef("rx", T("Custom X"), 0, 1, 0), new ParamDef("ry", T("Custom Y"), 0, 1, 0),
        new ParamDef("rw", T("Custom width"), .05, 1, 1), new ParamDef("rh", T("Custom height"), .05, 1, 1),
    };
    public override Rgb Compute(FxContext c, EffectSettings s) => s.ScreenColor;
}

public sealed class ScreenMirrorEffect : Effect
{
    public const string EffectId = "screen-mirror";
    public const double EdgeDepth = .06;

    public override string Id => EffectId;
    public override string Name => T("Screen Mirror");
    public override string Description => T("Every LED takes the color at its own spot on the screen");
    public override string Glyph => "◫";
    public override bool NeedsScreen => true;
    public override bool NeedsScreenGrid => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[]
    {
        new ParamDef("edge", T("Mapping"), 0, 1, 0, Options: new[] { T("Position"), T("Edges") }),
        new ParamDef("blend", T("Smoothing"), 0, 1, .35, T("Precise"), T("Smooth")),
        new ParamDef("sat", T("Vibrance"), 0, 1, .3, T("Natural"), T("Vivid")),
    };

    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        if (s.ScreenGrid is not { } g || s.GridW < 2 || s.GridH < 2) return Rgb.Black;
        var (x, y) = MapPoint(c.Nx, c.Ny, s.EdgeMode);
        double fx = x * (s.GridW - 1), fy = y * (s.GridH - 1);
        int x0 = (int)fx, y0 = (int)fy, x1 = Math.Min(x0 + 1, s.GridW - 1), y1 = Math.Min(y0 + 1, s.GridH - 1);
        double ax = fx - x0, ay = fy - y0;
        Span<double> rgb = stackalloc double[3];
        for (int ch = 0; ch < 3; ch++)
        {
            double top = g[(y0 * s.GridW + x0) * 3 + ch] * (1 - ax) + g[(y0 * s.GridW + x1) * 3 + ch] * ax;
            double bot = g[(y1 * s.GridW + x0) * 3 + ch] * (1 - ax) + g[(y1 * s.GridW + x1) * 3 + ch] * ax;
            rgb[ch] = top * (1 - ay) + bot * ay;
        }
        return Saturate(rgb[0], rgb[1], rgb[2], s.Saturation);
    }

    public static (double X, double Y) MapPoint(double nx, double ny, int edgeMode)
    {
        double x = Math.Clamp(nx, 0, 1), y = Math.Clamp(ny, 0, 1);
        if (edgeMode != 1) return (x, y);
        double l = x, r = 1 - x, t = y, b = 1 - y, m = Math.Min(Math.Min(l, r), Math.Min(t, b));
        if (m == l) x = EdgeDepth;
        else if (m == r) x = 1 - EdgeDepth;
        else if (m == t) y = EdgeDepth;
        else y = 1 - EdgeDepth;
        return (x, y);
    }

    // k 0: aynı, 1: iki kat
    public static Rgb Saturate(double r, double g, double b, double k)
    {
        double gray = (r + g + b) / 3, f = 1 + Math.Clamp(k, 0, 1);
        static byte B(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
        return new Rgb(B(gray + (r - gray) * f), B(gray + (g - gray) * f), B(gray + (b - gray) * f));
    }
}

public sealed class VideoEffect : Effect
{
    public const string EffectId = "video";
    public override string Id => EffectId;
    public override string Name => T("Video");
    public override string Description => T("Your own video, GIF or picture, spread across the desk");
    public override string Glyph => "▶";
    public override bool SupportsPlayback => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[]
    {
        SpeedP, new ParamDef("sat", T("Vibrance"), 0, 1, .3, T("Natural"), T("Vivid")),
    };
    public override double CycleSeconds(EffectSettings s) => (s.Clip?.Seconds ?? 1) / Math.Max(.1, s.Speed);
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        if (s.Clip == null) { c.Alpha = 0; return Rgb.Black; }
        var (r, g, b) = s.Clip.At(c.Nx, c.Ny, c.T * s.Speed);
        return ScreenMirrorEffect.Saturate(r, g, b, s.Saturation);
    }
}

public sealed class PaintEffect : Effect
{
    public const string EffectId = "paint";
    public override string Id => EffectId;
    public override string Name => T("Paint");
    public override string Description => T("Give each LED its own color with the pen");
    public override bool IsStill => true;
    public override string Glyph => "✎";
    public override ColorKind Colors => ColorKind.Single;
    public override Rgb Compute(FxContext c, EffectSettings s) => Rgb.Black;
}
