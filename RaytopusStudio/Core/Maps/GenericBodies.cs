namespace RaytopusStudio.Core.Maps;

// modeli bilinmeyen ürünün gövdesi ve LED'lerinin o gövdedeki yeri
static class GenericBodies
{
    static double Mm(double mm) => mm / DeviceShapes.CellMm;
    static VectorPath Read(string mm, double x = 0, double y = 0) => VectorPath.Parse(mm).Map(1 / DeviceShapes.CellMm, Mm(x), Mm(y));

    // null: LED'leri gövdeye sığmıyor
    public static string? Draw(DeviceDrawing g)
    {
        var d = g.Device;
        var form = GenericForms.For(d);
        if (d.Zones.Any(z => z.Matrix != null && (form.Type == DeviceType.Unknown || z.LedCount > 24))) return null;
        var leds = d.Zones.Where(z => !z.IsResizable).SelectMany(z => Enumerable.Range(z.StartIndex, Math.Max(0, Math.Min(z.LedCount, d.ColorCount - z.StartIndex)))).ToList();
        // yalnızca kanalı olan denetleyicinin şeritleri çizilir, gövdesi değil
        if (leds.Count == 0 && d.ColorCount > 0 && form.Type != DeviceType.Motherboard) return null;

        if (form.Type == DeviceType.Light && leds.Count > 1)
        {
            if (leds.Count != d.ColorCount) return null;
            (g.Width, g.Height) = g.Band(0, leds.Count, 0, 0);
            return T($"strip with {leds.Count} LEDs");
        }

        var dots = form.Lights.Length == 0 ? leds : form.Dots != null ? leds.Where(i => DeviceShapes.Named(d, i, "header", "argb", "jrainbow")).ToList() : new();
        if (dots.Count > 80) return null;
        var spread = new List<(LightSpot Spot, List<int> Leds)>();
        var sides = form.Pair ? Sides(d, form, leds) : new[] { (form.Lights, leds.Except(dots).ToList()) };
        foreach (var (lights, mine) in sides) spread.AddRange(Share(d, lights, mine, sides.Max(x => x.Item2.Count)));
        if (spread.Any(s => Length(s.Spot) / s.Leds.Count < Mm(.7))) return null;

        (g.Width, g.Height) = (Mm(form.Width), Mm(form.Height));
        Parts(g, form);
        foreach (var (spot, mine) in spread) Place(g, spot, mine);
        if (form.Dots is { } at) DeviceShapes.Grid(g, dots, at.X, at.Y, at.W, at.H, form.Lights.Length == 0 ? new LedShape(LedForm.Rect, 7, 7, 2) : new LedShape(LedForm.Rect, 11, 4, 1), balanced: form.Lights.Length == 0);
        return form.Title;
    }

    // bellekler önden, arka arkaya
    public static (double X, double Y) ModuleAt(int module, int count) => (module * 9, (count - 1 - module) * 15);

    public static void Modules(DeviceDrawing g, GenericForm form, int count)
    {
        int per = g.Device.ColorCount / count;
        for (int m = count - 1; m >= 0; m--)
        {
            var (x, y) = ModuleAt(m, count);
            Parts(g, form, x, y);
            Place(g, form.Lights[0], Enumerable.Range(m * per, per).ToList(), x, y);
        }
        (g.Width, g.Height) = (Mm(form.Width + (count - 1) * 9), Mm(form.Height + (count - 1) * 15));
    }

    static void Parts(DeviceDrawing g, GenericForm form, double x = 0, double y = 0)
    {
        void Add(string? paths, PartStyle style) { foreach (string p in paths?.Split('|') ?? Array.Empty<string>()) g.Parts.Add(OutlinePart.FromPath(Read(p, x, y), style)); }
        Add(form.Body, PartStyle.Body);
        Add(form.Recess, PartStyle.Recess);
        foreach (var f in form.Fans) g.Parts.AddRange(DeviceDrawing.FanFace(Mm(x + f.X), Mm(y + f.Y), Mm(f.R)));
        Add(form.Panel, PartStyle.Panel);
        Add(form.Detail, PartStyle.Detail);
    }

    static (LightSpot[], List<int>)[] Sides(RgbDevice d, GenericForm form, List<int> leds)
    {
        bool Left(LightSpot s) => Read(s.Path).Bounds() is var b && b.X + b.W / 2 < Mm(form.Width / 2);
        var (one, other) = (form.Lights.Where(Left).ToArray(), form.Lights.Where(s => !Left(s)).ToArray());
        var left = leds.Where(i => DeviceShapes.Named(d, i, "left", "sol")).ToList();
        var right = leds.Where(i => !left.Contains(i) && DeviceShapes.Named(d, i, "right", "sağ")).ToList();
        // yan bildirmeyen tek LED ya da logo iki yanı birden yakar
        if (left.Count + right.Count == 0 && (leds.Count == 1 || leds.Any(i => Spot(d, one, i) >= 0))) return new[] { (one.Zip(other, (a, b) => a with { Path = a.Path + " " + b.Path }).ToArray(), leds) };
        if (left.Count + right.Count < leds.Count) (left, right) = (leds.Take((leds.Count + 1) / 2).ToList(), leds.Skip((leds.Count + 1) / 2).ToList());
        return new[] { (one, left), (other, right) };
    }

    static int Spot(RgbDevice d, LightSpot[] lights, int led) => Array.FindIndex(lights, s => s.Words != null && DeviceShapes.Named(d, led, s.Words.Split('|')));

    static double Length(LightSpot s)
    {
        var p = Read(s.Path);
        return s.Width == 0 ? p.Bounds() is var b ? Math.Max(b.W, b.H) : 0 : p.Flatten().Sum(l => l.Length);
    }

    // adı yerini söyleyen LED oraya, kalan azsa her ışığa bir tane, çoksa asıl ışıklara boylarına göre
    static IEnumerable<(LightSpot, List<int>)> Share(RgbDevice d, LightSpot[] lights, List<int> leds, int most)
    {
        var on = lights.Select(_ => new List<int>()).ToArray();
        var rest = new List<int>();
        foreach (int i in leds)
        {
            int at = Spot(d, lights, i);
            (at < 0 ? rest : on[at]).Add(i);
        }
        var free = Enumerable.Range(0, lights.Length).Where(k => on[k].Count == 0 && !lights[k].Extra).ToList();
        if (rest.Count + most - leds.Count > free.Count)
        {
            var main = free.Where(k => lights[k].Main).ToList();
            free = main.Count > 0 ? main : Enumerable.Range(0, lights.Length).Where(k => lights[k].Main).ToList();
        }
        var counts = rest.Count <= free.Count ? free.Select((_, k) => k < rest.Count ? 1 : 0).ToArray() : Counts(rest.Count, free.Select(k => Length(lights[k])).ToArray());
        for (int k = 0, at = 0; k < free.Count; at += counts[k++]) on[free[k]].AddRange(rest.GetRange(at, counts[k]));
        return lights.Zip(on).Where(p => p.Second.Count > 0);
    }

    // herkese en az bir, gerisi parçaların boyu yakın kalacak biçimde
    static int[] Counts(int n, double[] length)
    {
        var count = length.Select(_ => 1).ToArray();
        for (int left = n - length.Length; left > 0; left--) count[Enumerable.Range(0, length.Length).MaxBy(k => length[k] / count[k])]++;
        return count;
    }

    static void Place(DeviceDrawing g, LightSpot spot, List<int> leds, double x = 0, double y = 0)
    {
        var path = Read(spot.Path, x, y);
        var lines = path.Flatten();
        if (spot.Width == 0 && (lines.Count == 1 || leds.Count < lines.Count)) { Fill(g, path, leds); return; }
        double width = Mm(spot.Width);
        if (leds.Count >= lines.Count)
        {
            int at = 0;
            foreach (var (line, n) in lines.Zip(Counts(leds.Count, lines.Select(l => l.Length).ToArray())))
            {
                if (spot.Width == 0) Fill(g, VectorPath.Parse(VectorPath.FromPoints(line.Points, closed: true)), leds.GetRange(at, n));
                else g.Strip(line, leds.GetRange(at, n), width, Math.Min(Mm(1.2), line.Length / n * .35));
                at += n;
            }
            return;
        }
        // LED çizgiden az: bir LED birkaç çizgiyi birden yakar
        double total = lines.Sum(l => l.Length), sum = 0;
        for (int k = 0, from = 0, to = 0; k < leds.Count; k++, from = to)
        {
            int last = lines.Count - (leds.Count - 1 - k);
            do sum += lines[to++].Length; while (to < last && sum + lines[to].Length / 2 <= total * (k + 1) / leds.Count + 1e-9);
            var mine = lines.GetRange(from, to - from);
            double len = mine.Sum(l => l.Length), cx = mine.Sum(l => Middle(l).X * l.Length) / len, cy = mine.Sum(l => Middle(l).Y * l.Length) / len;
            g.Place(leds[k], cx, cy, LedShape.Stroke(width, string.Join(" ", mine.Select(l => VectorPath.FromPoints(l.Points, l.Closed, -cx, -cy)))));
        }
    }

    static (double X, double Y) Middle(Polyline l)
    {
        var (a, b) = (l.PointAt(l.Closed ? 0 : l.Length / 2), l.PointAt(l.Length / 2));
        return ((a.X + b.X) / 2, (a.Y + b.Y) / 2);
    }

    // dolu şekil uzun kenarı boyunca dilimlenir
    static void Fill(DeviceDrawing g, VectorPath path, List<int> leds)
    {
        var b = path.Bounds();
        int n = leds.Count;
        if (n == 1)
        {
            double x = b.X + b.W / 2, y = b.Y + b.H / 2;
            g.Place(leds[0], x, y, new LedShape(LedForm.Path, b.W, b.H, Path: path.Map(1, -x, -y).ToString()));
            return;
        }
        bool wide = b.W >= b.H;
        double start = wide ? b.X : b.Y, step = (wide ? b.W : b.H) / n, gap = Math.Min(Mm(1.2), step * .35);
        var all = path.Flatten()[0].Points;
        for (int k = 0; k < n; k++)
        {
            double from = start + k * step + (k > 0 ? gap / 2 : 0), to = start + (k + 1) * step - (k < n - 1 ? gap / 2 : 0);
            var piece = Cut(Cut(all, p => (wide ? p.X : p.Y) - from), p => to - (wide ? p.X : p.Y));
            double x = (piece.Min(p => p.X) + piece.Max(p => p.X)) / 2, y = (piece.Min(p => p.Y) + piece.Max(p => p.Y)) / 2;
            g.Place(leds[k], x, y, new LedShape(LedForm.Path, piece.Max(p => p.X) - piece.Min(p => p.X), piece.Max(p => p.Y) - piece.Min(p => p.Y), Path: VectorPath.FromPoints(piece, closed: true, -x, -y)));
        }
    }

    // çokgenin side'ı eksi olmayan yanı
    static List<(double X, double Y)> Cut(IReadOnlyList<(double X, double Y)> p, Func<(double X, double Y), double> side)
    {
        var kept = new List<(double X, double Y)>();
        for (int i = 0; i < p.Count; i++)
        {
            var (a, b) = (p[i], p[(i + 1) % p.Count]);
            double s = side(a), t = side(b);
            if (s >= 0) kept.Add(a);
            if (s < 0 != t < 0) kept.Add((a.X + (b.X - a.X) * s / (s - t), a.Y + (b.Y - a.Y) * s / (s - t)));
        }
        return kept;
    }
}
