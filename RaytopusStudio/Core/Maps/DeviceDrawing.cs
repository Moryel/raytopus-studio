namespace RaytopusStudio.Core.Maps;

public enum LedForm
{
    // cihazın saydığı ama üründe olmayan LED
    None,
    Rect, Ellipse,
    Path,
    Stroke,
}

// hücre biriminde, LED merkezine göre
public readonly record struct LedShape(LedForm Form, double W = 0, double H = 0, double Radius = 0, string? Path = null, bool IsKey = false)
{
    public static LedShape Dot(double size) => new(LedForm.Rect, size, size, size * .3);
    public static LedShape Stroke(double width, string path) => new(LedForm.Stroke, width, Path: path);
}

public enum OutlineKind { RoundRect, Circle, Path }

public enum PartStyle
{
    Body,
    Panel,
    Recess,
    Metal,
    Detail,
    // Kraken'in LCD'si
    Screen,
}

// Path varsa X, Y, W, H onun alanı
public readonly record struct OutlinePart(OutlineKind Kind, double X, double Y, double W, double H, double Radius = 0, PartStyle Style = PartStyle.Body, string? Path = null)
{
    public static OutlinePart FromPath(VectorPath p, PartStyle style)
    {
        var b = p.Bounds();
        return new(OutlineKind.Path, b.X, b.Y, b.W, b.H, 0, style, p.ToString());
    }

    public OutlinePart Shift(double dx, double dy) =>
        Path is { } path ? FromPath(VectorPath.Parse(path).Map(1, dx, dy), Style) : this with { X = X + dx, Y = Y + dy };
}

// hücre biriminde, 1 hücre = 19,05 mm
public sealed class DeviceDrawing
{
    public RgbDevice Device { get; }
    public (double X, double Y)[] Points { get; }
    public LedShape?[] Shapes { get; }
    public bool[] Placed { get; }
    public List<OutlinePart> Parts { get; } = new();
    public List<(string Name, int[] Leds)> Groups { get; } = new();
    public double Width, Height;

    public DeviceDrawing(RgbDevice d)
    {
        Device = d;
        Points = ((double X, double Y)[])d.LocalPoints.Clone();
        Shapes = new LedShape?[d.ColorCount];
        Placed = new bool[d.ColorCount];
    }

    public static double Mm(double mm) => mm / DeviceShapes.CellMm;

    public void Place(int led, double x, double y, LedShape? shape = null)
    {
        Points[led] = (x, y);
        Shapes[led] = shape;
        Placed[led] = true;
    }

    public void Rect(double x, double y, double w, double h, double r, PartStyle style = PartStyle.Body) =>
        Parts.Add(new(OutlineKind.RoundRect, x, y, w, h, r, style));

    public void Circle(double cx, double cy, double r, PartStyle style = PartStyle.Body) =>
        Parts.Add(new(OutlineKind.Circle, cx - r, cy - r, 2 * r, 2 * r, 0, style));

    // keep: LED'lerin yeri belli, yol yalnızca ışığın şeklini verir
    public void Strip(Polyline path, IReadOnlyList<int> leds, double width, double gap, bool keep = false)
    {
        int n = leds.Count;
        if (n == 0) return;
        double len = path.Length;
        var stops = new (double S, int Led)[n];
        for (int i = 0; i < n; i++)
        {
            double s = keep ? path.Project(Points[leds[i]]) : (i + .5) * len / n;
            stops[i] = (s, leds[i]);
            if (!keep) Points[leds[i]] = path.PointAt(s);
        }
        Array.Sort(stops, (a, b) => a.S.CompareTo(b.S));
        for (int i = 0; i < n; i++)
        {
            double s = stops[i].S;
            double from = i > 0 ? (stops[i - 1].S + s) / 2 : path.Closed ? (stops[n - 1].S - len + s) / 2 : 0;
            double to = i < n - 1 ? (s + stops[i + 1].S) / 2 : path.Closed ? (s + stops[0].S + len) / 2 : len;
            // parçalar arası boşluk
            if (i > 0 || (path.Closed && n > 1)) from += gap / 2;
            if (i < n - 1 || (path.Closed && n > 1)) to -= gap / 2;
            if (to - from < .02) (from, to) = (s - .01, s + .01);
            var (cx, cy) = Points[stops[i].Led];
            Place(stops[i].Led, cx, cy, LedShape.Stroke(width, VectorPath.FromPoints(path.Slice(from, to), closed: false, -cx, -cy)));
        }
    }

    const double KeyGap = .075;
    static readonly LedShape IsoEnter = new(LedForm.Path, 1.5 - KeyGap, 2 - KeyGap, Path: IsoEnterPath(), IsKey: true);

    static string IsoEnterPath()
    {
        const double e = KeyGap / 2, r = .13, left = -.75 + e, foot = -.5 + e, right = .75 - e, top = -1 + e, step = -e, bottom = 1 - e;
        return VectorPath.Parse(FormattableString.Invariant(
            $"M{left + r},{top} H{right - r} A{r},{r} 0 0 1 {right},{top + r} V{bottom - r} A{r},{r} 0 0 1 {right - r},{bottom} H{foot + r} A{r},{r} 0 0 1 {foot},{bottom - r} V{step} H{left + r} A{r},{r} 0 0 1 {left},{step - r} V{top + r} A{r},{r} 0 0 1 {left + r},{top} Z")).ToString();
    }

    // yerleşen tuş sayısını döndürür
    public int Keys(IReadOnlyList<KeySlot> plan, double x0, double y0)
    {
        var slots = KeyboardPlan.Match(plan, Device.LedNames, Points.Length, Device.HasSdkLayout ? Device.LocalPoints : null);
        int n = 0;
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] < 0 || Placed[i]) continue;
            var s = plan[slots[i]];
            Place(i, x0 + s.Cx, y0 + s.Cy, s.IsoEnter ? IsoEnter : new LedShape(LedForm.Rect, s.W - KeyGap, s.H - KeyGap, .13, IsKey: true));
            if (i < Device.LedNames.Length && Device.LedNames[i].Length == 0) Device.LedNames[i] = "Key: " + s.Names[0];
            n++;
        }
        return n;
    }

    // tuşu olmayan hücreler çizilmez ama renk alır, bu yüzden yerlerinde durur
    public void HideEmptyCells()
    {
        var names = Device.LedNames;
        if (Device.HasSdkLayout || names.Length != Points.Length || !names.Any(n => n.StartsWith("Key: ", StringComparison.OrdinalIgnoreCase))) return;
        for (int i = 0; i < Points.Length; i++)
            if (!Placed[i] && (names[i].Length == 0 || KeyboardPlan.LayoutOnly.Contains(KeyboardPlan.Clean(names[i]))))
                Place(i, Math.Clamp(Points[i].X / Device.Width, 0, 1) * Width, Math.Clamp(Points[i].Y / Device.Height, 0, 1) * Height, new LedShape(LedForm.None));
    }

    static readonly double FanSize = Mm(120), FanGap = Mm(8);
    public const int QlLeds = 34;

    // reverse: kablo kasada öteki uçtan giriyorsa
    public (double W, double H) Fans(int start, int count, int fans, double x0, double y0, bool reverse = false)
    {
        int per = count / fans, cols = Math.Min(3, fans), rows = (fans + cols - 1) / cols;
        for (int f = 0; f < fans; f++)
        {
            int at = reverse ? fans - 1 - f : f;
            double cx = x0 + at % cols * (FanSize + FanGap) + FanSize / 2, cy = y0 + at / cols * (FanSize + FanGap) + FanSize / 2;
            int n = f == fans - 1 ? count - f * per : per;
            Fan(start + f * per, n, cx, cy);
            Groups.Add(($"Fan {Groups.Count + 1}", Enumerable.Range(start + f * per, n).ToArray()));
        }
        return (cols * FanSize + (cols - 1) * FanGap, rows * FanSize + (rows - 1) * FanGap);
    }

    void Fan(int first, int n, double cx, double cy)
    {
        Rect(cx - FanSize / 2, cy - FanSize / 2, FanSize, FanSize, Mm(9));
        foreach (var (sx, sy) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) }) Circle(cx + sx * Mm(52.5), cy + sy * Mm(52.5), Mm(2.2), PartStyle.Recess);
        Circle(cx, cy, Mm(57), PartStyle.Recess);
        Parts.AddRange(Blades(cx, cy, Mm(20.5), Mm(47.5), 7));

        if (n == QlLeds)
        {
            // önde 4 + 12, arkada 6 + 12 LED; arka yüz önden ayna görüntüsü
            Circle(cx, cy, Mm(20.5), PartStyle.Body);
            Ring(first, 4, cx, cy, Mm(14), Mm(9), 0, clockwise: false);
            Ring(first + 4, 6, cx, cy, Mm(26), Mm(3), 30, clockwise: true);
            Ring(first + 10, 12, cx, cy, Mm(51.5), Mm(8), -15, clockwise: true);
            Ring(first + 22, 12, cx, cy, Mm(43), Mm(3), -30, clockwise: true);
        }
        else if (n == 16)
        {
            // LL: göbekte 4, dışta 12
            Circle(cx, cy, Mm(20.5), PartStyle.Body);
            Ring(first, 4, cx, cy, Mm(14), Mm(9), 0, clockwise: true);
            Ring(first + 4, 12, cx, cy, Mm(51.5), Mm(8), 0, clockwise: true);
        }
        else if (n <= 4)
        {
            Circle(cx, cy, Mm(20.5), PartStyle.Body);
            Ring(first, n, cx, cy, Mm(14), Mm(9), 0, clockwise: true);
        }
        else
        {
            Circle(cx, cy, Mm(20.5), PartStyle.Body);
            Ring(first, n, cx, cy, Mm(51.5), Mm(8), 0, clockwise: true);
        }
    }

    static IEnumerable<OutlinePart> Blades(double cx, double cy, double hub, double tip, int count)
    {
        for (int b = 0; b < count; b++)
        {
            var pts = new (double X, double Y)[9];
            for (int i = 0; i < pts.Length; i++)
            {
                double t = i / 8.0, r = hub + (tip - hub) * t, a = 2 * Math.PI * b / count + .75 * t * t;
                pts[i] = (cx + r * Math.Cos(a), cy + r * Math.Sin(a));
            }
            yield return OutlinePart.FromPath(VectorPath.Parse(VectorPath.FromPoints(pts, closed: false)), PartStyle.Detail);
        }
    }

    public static IEnumerable<OutlinePart> FanFace(double cx, double cy, double r) =>
        Blades(cx, cy, r * .34, r * .95, 11)
            .Prepend(new(OutlineKind.Circle, cx - r, cy - r, 2 * r, 2 * r, 0, PartStyle.Recess))
            .Append(new(OutlineKind.Circle, cx - r * .34, cy - r * .34, r * .68, r * .68, 0, PartStyle.Panel));

    // 240 ve 360: 120 mm fan, 280: 140 mm
    public void Radiator(int mm)
    {
        int fan = mm % 140 == 0 ? 140 : 120, fans = Math.Max(1, mm / fan);
        double w = Mm(fan), end = Mm(17), len = fans * w + 2 * end, gap = Mm(58), headH = Height, left = Width + gap;
        double dy = Math.Max(0, (len - headH) / 2), cx = left + w / 2;
        for (int i = 0; i < Parts.Count; i++) Parts[i] = Parts[i].Shift(0, dy);
        double x0 = Width - Mm(3), y0 = dy + headH / 2, x1 = left + Mm(6), y1 = len - Mm(20.5);
        foreach (double off in new[] { Mm(8.5), -Mm(8.5) })
        {
            string d = FormattableString.Invariant($"M{x0},{y0 + off} C{x0 + gap * (.75 - off * .2)},{y0 + off} {x1 - gap * (.75 + off * .2)},{y1 + off} {x1},{y1 + off}");
            Parts.Insert(0, OutlinePart.FromPath(VectorPath.Parse(VectorPath.FromPoints(Outline(VectorPath.Parse(d).Flatten()[0], Mm(5.5)), closed: true)), PartStyle.Panel));
        }
        Rect(left, 0, w, len, Mm(4), PartStyle.Metal);
        for (int f = 0; f < fans; f++)
        {
            double y = end + f * w;
            Rect(left + Mm(.5), y + Mm(.5), w - Mm(1), w - Mm(1), Mm(9));
            foreach (var (sx, sy) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
                Circle(cx + sx * (w / 2 - Mm(7.5)), y + w / 2 + sy * (w / 2 - Mm(7.5)), Mm(2.2), PartStyle.Recess);
            Parts.AddRange(FanFace(cx, y + w / 2, w / 2 - Mm(4)));
        }
        (Width, Height) = (left + w, Math.Max(len, headH));
    }

    // hortum gibi kalın çizgiler gövde rengiyle dolsun
    static (double X, double Y)[] Outline(Polyline line, double half)
    {
        const int n = 24;
        var a = new List<(double X, double Y)>();
        var b = new List<(double X, double Y)>();
        for (int i = 0; i <= n; i++)
        {
            double s = line.Length * i / n;
            var p = line.PointAt(s);
            var (p0, p1) = (line.PointAt(Math.Max(0, s - .02)), line.PointAt(Math.Min(line.Length, s + .02)));
            double tx = p1.X - p0.X, ty = p1.Y - p0.Y, l = Math.Max(1e-9, Math.Sqrt(tx * tx + ty * ty));
            a.Add((p.X - ty / l * half, p.Y + tx / l * half));
            b.Add((p.X + ty / l * half, p.Y - tx / l * half));
        }
        b.Reverse();
        return a.Concat(b).ToArray();
    }

    // startDegrees tepeden saat yönünde
    public void Ring(int start, int n, double cx, double cy, double r, double thickness, double startDegrees, bool clockwise)
    {
        if (n <= 0) return;
        double step = 2 * Math.PI / n, gap = Math.Min(step * .3, Mm(1.6) / r);
        for (int i = 0; i < n; i++)
        {
            double mid = startDegrees * Math.PI / 180 - Math.PI / 2 + (clockwise ? 1 : -1) * i * step;
            double a = mid - step / 2 + gap / 2, b = mid + step / 2 - gap / 2;
            int parts = Math.Max(2, (int)Math.Ceiling((b - a) / .12));
            var pts = new (double X, double Y)[parts + 1];
            for (int k = 0; k <= parts; k++)
            {
                double t = a + (b - a) * k / parts;
                pts[k] = (cx + r * Math.Cos(t), cy + r * Math.Sin(t));
            }
            double x = cx + r * Math.Cos(mid), y = cy + r * Math.Sin(mid);
            Place(start + i, x, y, LedShape.Stroke(thickness, VectorPath.FromPoints(pts, closed: false, -x, -y)));
        }
    }

    // 12 mm bant, metrede 60 LED
    public (double W, double H) Band(int start, int count, double x0, double y0)
    {
        const int wrap = 24;
        double pitch = Mm(16.7), h = Mm(12), rowH = Mm(20);
        for (int o = 0; o < count; o += wrap)
        {
            int n = Math.Min(wrap, count - o);
            double y = y0 + o / wrap * rowH;
            Rect(x0, y, n * pitch, h, Mm(2));
            for (int i = 0; i < n; i++)
                Place(start + o + i, x0 + (i + .5) * pitch, y + h / 2, new LedShape(LedForm.Rect, pitch - Mm(2), Mm(6), Mm(1)));
        }
        int rows = (count + wrap - 1) / wrap;
        return (Math.Min(count, wrap) * pitch, (rows - 1) * rowH + h);
    }

    public double Below => Height <= 0 ? 0 : Height + Mm(14);

    public void Finish()
    {
        const int wrap = 24;
        var rest = Enumerable.Range(0, Points.Length).Where(i => !Placed[i]).ToList();
        if (rest.Count > 0)
        {
            double y = Height <= 0 ? 0 : Height + .4;
            for (int i = 0; i < rest.Count; i++) Points[rest[i]] = (i % wrap + .5, y + i / wrap + .5);
            Width = Math.Max(Width, Math.Min(rest.Count, wrap));
            Height = y + (rest.Count + wrap - 1) / wrap;
        }
        var dots = Enumerable.Range(0, Points.Length).Where(i => Shapes[i] == null).ToList();
        if (dots.Count > 0)
        {
            var dot = LedShape.Dot(DotSize(dots));
            foreach (int i in dots) Shapes[i] = dot;
        }
        Device.SetShape(Points, Width, Height, Shapes.Select(s => s!.Value).ToArray());
        Device.Outline.AddRange(Parts);
        Device.Groups.AddRange(Groups);
    }

    double DotSize(List<int> leds)
    {
        double nearest = double.MaxValue;
        for (int a = 0; a < leds.Count; a++)
            for (int b = a + 1; b < leds.Count; b++)
            {
                double dx = Points[leds[a]].X - Points[leds[b]].X, dy = Points[leds[a]].Y - Points[leds[b]].Y, d = dx * dx + dy * dy;
                if (d > 1e-6 && d < nearest) nearest = d;
            }
        return nearest == double.MaxValue ? .8 : Math.Clamp(Math.Sqrt(nearest) * .85, .3, .85);
    }
}
