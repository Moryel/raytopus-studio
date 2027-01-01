using RaytopusStudio.Core.Lighting;

namespace RaytopusStudio.Core;

sealed class LightningEffect : Effect
{
    public override string Id => "lightning";
    public override bool ShowsBelow => true;
    public override double Peak(EffectSettings s) => Max(s.Color1);
    public override string Name => T("Thunderstorm");
    public override string Description => T("Dark clouds, and lightning that strikes somewhere else each time");
    public override string Glyph => "ϟ";
    public override ColorKind Colors => ColorKind.Two;
    public override IReadOnlyList<ParamDef> Params { get; } = new[]
    {
        SpeedP, new ParamDef("density", T("Density"), .05, 1, .8, T("Sparse"), T("Dense")), WidthP,
    };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        // gözü yormasın: en hızlısında bile saniyede üçten az parlama
        double x = c.T * s.Speed / 2.6;
        int n = (int)Math.Floor(x);
        double age = (x - n) * 2.6 - Hash(n * 29 + 3) * 1.2, flash = 0;
        if (age >= 0 && Hash(n * 13 + 5) <= s.Density)
        {
            double bolt = .1 + .8 * Hash(n * 7 + 1) + .16 * (Noise(c.Ny * 5, n * 3.7, 2) - .5), d = (c.Nx - bolt) / (.16 * s.Width);
            double light = Math.Exp(-age * 9) + (age > .18 ? .8 * Math.Exp(-(age - .18) * 4) : 0);
            flash = Math.Clamp(light * (.25 + Math.Exp(-d * d)), 0, 1);
        }
        double cloud = .1 + .14 * Noise(c.Nx * 3 + c.T * s.Speed * .2, c.Ny * 2, c.T * s.Speed * .15);
        return Rgb.Lerp(s.Color2.Scale(cloud), s.Color1, flash);
    }
}

sealed class OceanEffect : Effect
{
    public override string Id => "ocean";
    public override string Name => T("Ocean");
    public override string Description => T("Slow swells with foam on their crests");
    public override string Glyph => "≈";
    public override ColorKind Colors => ColorKind.Stops;
    public override IReadOnlyList<string> DefaultStops { get; } = new[] { "#001030", "#0048B0", "#00B4D0", "#D8FFFF" };
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { SpeedP, WidthP };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double t = c.T * s.Speed, x = c.Nx / s.Width;
        double swell = .24 * Math.Sin(x * 7 - t * 1.1 + c.Ny * 3) + .14 * Math.Sin(x * 12 + t * .8 + c.Ny * 6);
        double chop = Noise(x * 8, c.Ny * 5 - t * .5, t * .5) - .5;
        return Tone(s, .42 + swell + chop * .55);
    }
}

sealed class LavaEffect : Effect
{
    public override string Id => "lava";
    public override string Name => T("Lava Lamp");
    public override string Description => T("Warm blobs that rise, sink and merge");
    public override string Glyph => "●";
    public override ColorKind Colors => ColorKind.Stops;
    public override IReadOnlyList<string> DefaultStops { get; } = new[] { "#1C0038", "#C00848", "#FF5000", "#FFC030" };
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { SpeedP, new ParamDef("width", T("Size"), .4, 2, 1, T("Small"), T("Large")) };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double t = c.T * s.Speed, heat = 0;
        for (int i = 0; i < 7; i++)
        {
            double dx = c.Nx - (i + .5) / 7 - .07 * Math.Sin(t * .31 + i * 2.1), dy = (c.Ny - .5 - .6 * Math.Sin(t * (.25 + .3 * Hash(i * 17 + 2)) + i * 1.9)) * .6;
            double r = (.07 + .05 * Hash(i * 5 + 11)) * s.Width;
            heat += r * r / (dx * dx + dy * dy + .0008);
        }
        return Tone(s, heat / (heat + .9));
    }
}

sealed class FirefliesEffect : Effect
{
    public override string Id => "fireflies";
    public override bool ShowsBelow => true;
    public override double Peak(EffectSettings s) => s.Random ? 255 : Max(s.Color1);
    public override string Name => T("Fireflies");
    public override string Description => T("Soft lights that wander around and glow in turn");
    public override string Glyph => "∴";
    public override ColorKind Colors => ColorKind.Single;
    public override bool SupportsRandom => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[]
    {
        SpeedP, new ParamDef("density", T("Count"), .1, 1, .6, T("Few"), T("Many")), new ParamDef("width", T("Size"), .4, 2, 1, T("Small"), T("Large")),
    };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double best = 0, t = c.T * s.Speed;
        int who = 0, count = (int)Math.Ceiling(s.Density * 50);
        for (int i = 0; i < count; i++)
        {
            double a = Hash(i * 3 + 1), b = Hash(i * 3 + 2);
            double x = Hash(i * 11 + 4) + .12 * Math.Sin(t * (.3 + a * .4) + b * 6.3), y = Hash(i * 19 + 8) + .18 * Math.Sin(t * (.25 + b * .4) + a * 6.3);
            double dx = (c.Nx - x) / (.055 * s.Width), dy = (c.Ny - y) / (.085 * s.Width), glow = Math.Sin(t * (.7 + a) + b * 6.3);
            double k = glow <= 0 ? 0 : glow * Math.Exp(-dx * dx - dy * dy);
            if (k > best) (best, who) = (k, i);
        }
        return (s.Random ? RandomColor(who * 7 + 1) : s.Color1).Scale(best);
    }
}

sealed class MeteorEffect : Effect
{
    public override string Id => "meteor";
    public override bool ShowsBelow => true;
    public override double Peak(EffectSettings s) => Math.Max(Max(s.Color1), Max(s.Color2));
    public override string Name => T("Meteor Shower");
    public override string Description => T("Streaks that cross the desk and leave a fading tail");
    public override string Glyph => "☄";
    public override ColorKind Colors => ColorKind.Two;
    public override IReadOnlyList<ParamDef> Params { get; } = new[]
    {
        SpeedP, new ParamDef("density", T("Density"), .05, 1, .85, T("Sparse"), T("Dense")), new ParamDef("width", T("Tail"), .3, 3, 1, T("Short"), T("Long")),
        new ParamDef("angle", T("Angle"), 0, 360, 25, "0°", "360°"),
    };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double n = Math.Max(.001, Math.Abs(s.AngleCos) + Math.Abs(s.AngleSin));
        double along = Project(c, s), across = ((c.Ny - .5) * s.AngleCos - (c.Nx - .5) * s.AngleSin) / n + .5;
        int lane = (int)Math.Floor(across * 12);
        double x = c.T * s.Speed * (.3 + .3 * Hash(lane * 13 + 1)) + Hash(lane * 31 + 7), tail = .35 * s.Width;
        int round = (int)Math.Floor(x);
        if (Hash(lane * 57 + round * 23) > s.Density) return Rgb.Black;
        double d = (x - round) * (1.05 + tail) - along;
        if (d < 0 || d > tail) return Rgb.Black;
        double k = 1 - d / tail;
        return Rgb.Lerp(s.Color2, s.Color1, k * k).Scale(k * k);
    }
}

sealed class FireworksEffect : Effect
{
    public override string Id => "fireworks";
    public override bool ShowsBelow => true;
    public override double Peak(EffectSettings s) => s.LutCycle != null ? s.LutCycle.Max(Max) : 255;
    public override string Name => T("Fireworks");
    public override string Description => T("Bursts that open at random spots and fade out");
    public override string Glyph => "✺";
    public override ColorKind Colors => ColorKind.Stops;
    public override IReadOnlyList<ParamDef> Params { get; } = new[]
    {
        SpeedP, new ParamDef("density", T("Count"), .1, 1, .6, T("Few"), T("Many")), new ParamDef("width", T("Size"), .4, 2, 1, T("Small"), T("Large")),
    };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double best = 0, hue = 0;
        int count = (int)Math.Ceiling(s.Density * 6);
        for (int i = 0; i < count; i++)
        {
            double x = c.T * s.Speed / (1.9 + Hash(i * 5 + 3)) + Hash(i * 7 + 9);
            int n = (int)Math.Floor(x), seed = i * 977 + n * 31;
            double p = x - n, dx = c.Nx - (.08 + .84 * Hash(seed + 1)), dy = (c.Ny - (.1 + .8 * Hash(seed + 2))) * .7;
            double far = Math.Sqrt(dx * dx + dy * dy) / (.3 * s.Width), front = 1 - Math.Exp(-4 * p);
            double ring = 1 - Math.Abs(far - front) / (.16 + .2 * p), core = p < .15 ? 1 - far * 4 : 0;
            double k = Math.Max(ring, core) * (1 - p) * (1 - p);
            if (k > best) (best, hue) = (k, Hash(seed + 3));
        }
        return Cycle(s, hue).Scale(Math.Min(1, best * 1.3));
    }
}

sealed class SpiralEffect : Effect
{
    public override string Id => "spiral";
    public override string Name => T("Spiral");
    public override string Description => T("Color arms that wind around a center point");
    public override string Glyph => "๑";
    public override ColorKind Colors => ColorKind.Stops;
    public override bool SupportsPlayback => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[]
    {
        SpeedP, WidthP, CenterXP, CenterYP, new ParamDef("direction", T("Direction"), 0, 1, 0, Options: new[] { T("Clockwise"), T("Reverse") }),
    };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double dx = c.Nx - s.CenterX, dy = (c.Ny - s.CenterY) * .7;
        return Cycle(s, Math.Atan2(dy, dx) / Math.PI + s.Direction * (Math.Sqrt(dx * dx + dy * dy) * 2.4 / s.Width - c.T * s.Speed / 3));
    }
}

sealed class MosaicEffect : Effect
{
    public override string Id => "mosaic";
    public override string Name => T("Mosaic");
    public override string Description => T("Blocks that change color one by one");
    public override string Glyph => "▦";
    public override ColorKind Colors => ColorKind.Stops;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { SpeedP, new ParamDef("width", T("Size"), .4, 3, 1, T("Small"), T("Large")) };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        int block = (int)Math.Floor(c.Nx * 14 / s.Width) * 131 + (int)Math.Floor(c.Ny * 8 / s.Width) * 17;
        double x = c.T * s.Speed * .35 + Hash(block + 5);
        int n = (int)Math.Floor(x);
        return Rgb.Lerp(Cycle(s, Hash(block + n * 7919)), Cycle(s, Hash(block + (n + 1) * 7919)), Math.Clamp((x - n - .75) * 4, 0, 1));
    }
}

sealed class HeartbeatEffect : Effect
{
    public override string Id => "heartbeat";
    public override bool ShowsBelow => true;
    public override double Peak(EffectSettings s) => Max(s.Color1);
    public override string Name => T("Heartbeat");
    public override string Description => T("A double beat that spreads from a center point");
    public override string Glyph => "♥";
    public override ColorKind Colors => ColorKind.Single;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { new ParamDef("speed", T("Speed"), .4, 1.5, 1, T("Calm"), T("Excited")), CenterXP, CenterYP };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double dx = c.Nx - s.CenterX, dy = (c.Ny - s.CenterY) * .7, far = Math.Sqrt(dx * dx + dy * dy);
        double age = Frac(c.T * s.Speed / 1.1 - far * .25);
        double beat = Math.Max(Thump(age), .65 * Thump(age - .27)) * (1 - .45 * Math.Min(1, far));
        return s.Color1.Scale(.05 + .95 * beat);

        static double Thump(double a) => a < 0 ? 0 : a < .05 ? a / .05 : Math.Exp(-(a - .05) * 9);
    }
}

sealed class ChaseEffect : Effect
{
    public override string Id => "chase";
    public override string Name => T("Chase");
    public override string Description => T("Two-color blocks that run one after another");
    public override string Glyph => "▸";
    public override ColorKind Colors => ColorKind.Two;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { SpeedP, WidthP, AngleP };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double k = Math.Abs(Frac(Project(c, s) * 5 / s.Width - c.T * s.Speed * .7) - .5) * 2;
        return Rgb.Lerp(s.Color1, s.Color2, Math.Clamp((k - .5) * 8 + .5, 0, 1));
    }
}

sealed class RadarEffect : Effect
{
    public override string Id => "radar";
    public override bool ShowsBelow => true;
    public override double Peak(EffectSettings s) => Max(s.Color1);
    public override string Name => T("Radar");
    public override string Description => T("A beam that turns around a center point and leaves a trail");
    public override string Glyph => "◔";
    public override ColorKind Colors => ColorKind.Single;
    public override IReadOnlyList<ParamDef> Params { get; } = new[]
    {
        SpeedP, new ParamDef("width", T("Tail"), .3, 3, 1, T("Short"), T("Long")), CenterXP, CenterYP,
        new ParamDef("direction", T("Direction"), 0, 1, 0, Options: new[] { T("Clockwise"), T("Reverse") }),
    };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double turn = Math.Atan2(c.Ny - s.CenterY, c.Nx - s.CenterX) / (2 * Math.PI);
        double k = Math.Max(0, 1 - Frac(c.T * s.Speed / 3 - s.Direction * turn) / (.32 * s.Width));
        return s.Color1.Scale(k * k);
    }
}

sealed class KeyCrossEffect : Effect
{
    public override string Id => "key-cross";
    public override bool ShowsBelow => true;
    public override string Name => T("Key Cross");
    public override string Description => T("Light runs along the row and column of the key you press");
    public override string Glyph => "✚";
    public override ColorKind Colors => ColorKind.Single;
    public override bool SupportsRandom => true;
    public override bool NeedsKeys => true;
    public override IReadOnlyList<ParamDef> Params { get; } = new[] { SpeedP, WidthP };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double best = 0, band = 9 * s.Width, life = 1.2 / s.Speed;
        int seed = 0;
        for (int i = 0; i < c.HitCount; i++)
        {
            var h = c.Hits[i];
            double age = c.Now - h.Time, dx = Math.Abs(c.X - h.X), dy = Math.Abs(c.Y - h.Y);
            if (age < 0 || age > life || (dx > band && dy > band)) continue;
            double far = Math.Max(dx, dy), front = age * 900 * s.Speed;
            double k = far > front + band ? 0 : (1 - age / life) * Math.Exp(-far / 500);
            if (k > best) (best, seed) = (k, (int)(h.Time * 1000));
        }
        c.Alpha = best;
        return s.Random ? RandomColor(seed) : s.Color1;
    }
}

sealed class AudioPulseEffect : Effect
{
    public override string Id => "audio-pulse";
    public override bool ShowsBelow => true;
    public override string Name => T("Audio Pulse");
    public override string Description => T("A circle of light that grows with the sound of your PC");
    public override string Glyph => "◍";
    public override ColorKind Colors => ColorKind.Stops;
    public override bool NeedsAudio => true;
    public override IReadOnlyList<string> DefaultStops { get; } = new[] { "#FFFFFF", "#FF2A7A", "#6A00FF", "#0060FF" };
    public override IReadOnlyList<ParamDef> Params { get; } = new[]
    {
        new ParamDef("boost", T("Rise"), 1, 10, 8, T("Slow"), T("Fast")), new ParamDef("decay", T("Fall"), 1, 10, 5, T("Slow"), T("Fast")), CenterXP, CenterYP,
    };
    public override Rgb Compute(FxContext c, EffectSettings s)
    {
        double dx = c.Nx - s.CenterX, dy = (c.Ny - s.CenterY) * .7, far = Math.Sqrt(dx * dx + dy * dy) / .62;
        c.Alpha = Math.Clamp((s.Level * 1.1 - far) * 5, 0, 1);
        return Tone(s, far / Math.Max(.15, s.Level * 1.1));
    }
}
