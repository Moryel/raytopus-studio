using RaytopusStudio.Core.Maps;

namespace RaytopusStudio.Core;

public sealed class ShapeOptions
{
    public bool Reverse { get; init; }
    // 0: şerit
    public IReadOnlyDictionary<string, int>? ZoneFans { get; init; }
    // hücre biriminde x,y,x,y
    public double[]? Custom { get; init; }
}

// 1 hücre = 19,05 mm, bir klavye tuşu
public static class DeviceShapes
{
    public const double CellMm = 19.05;
    static double Mm(double mm) => mm / CellMm;

    public static void Apply(RgbDevice d, ShapeOptions? opt = null)
    {
        opt ??= new ShapeOptions();
        d.Outline.Clear();
        d.Groups.Clear();
        d.ShapeName = null;
        if (d.ColorCount == 0) return;
        if (d.HasSdkLayout) d.RestoreBase(); else d.BuildLayout();

        var g = new DeviceDrawing(d);
        var names = new List<string>();
        if ((DeviceDefinitions.Draw(g) ?? Generic(g)) is { } body) names.Add(body);
        var fanZones = Attached(g, opt, names);
        if (!g.Placed.Contains(true)) AsReported(g);
        g.Finish();
        d.ShapeName = names.Count == 0 ? null : string.Join(" + ", names);

        if (opt.Reverse) ReverseStrips(d, fanZones);
        if (opt.Custom is { } c && c.Length == d.ColorCount * 2) ApplyCustom(d, c);
    }

    // radiatorMm 0: yalnızca pompa başlığı
    public static RgbDevice Picture(Product p, int radiatorMm = 0)
    {
        if (Array.Find(Native.CorsairKeyboardModel.All, m => m.Key == p.Key) is { } keyboard)
        {
            var k = keyboard.Describe($"cizim#vid_{keyboard.UsbId[..4]}&pid_{keyboard.UsbId[5..]}&mi_01", KeyboardPlan.WindowsLayoutIsIso());
            Apply(k);
            return k;
        }
        var def = DeviceDefinitions.Find(p.Name, p.Id);
        if (def?.Repeat != null || def == null && p.Type == DeviceType.Dram) return Modules(p, def);
        var names = def == null ? Array.Empty<string>() : DeviceDefinitions.LedNames(def);
        int leds = names.Length;
        var zones = leds > 0 ? new List<RgbZone> { new() { Name = T("Lighting"), Type = 1, LedCount = leds, LedsMin = leds, LedsMax = leds } } : new();
        var d = new RgbDevice { Backend = DeviceBackend.Demo, Name = p.Name, Type = def?.DeviceType ?? p.Type, Zones = zones, ColorCount = zones.Sum(z => z.LedCount), LedNames = names };
        d.BuildLayout();
        if (def != null && DeviceDefinitions.Apply(def, d) && radiatorMm == 0) return d;

        var g = new DeviceDrawing(d);
        string? name = def != null ? DeviceDefinitions.Draw(g, def) : Generic(g);
        if (radiatorMm > 0) g.Radiator(radiatorMm);
        d.Outline.Clear();
        d.Groups.Clear();
        g.Finish();
        d.ShapeName = name;
        return d;
    }

    static RgbDevice Modules(Product p, DeviceDefinition? def)
    {
        int count = Math.Clamp(p.Light?.Groups.Count > 0 ? p.Light.Groups.Count : p.Count, 1, 8), per = def == null ? 10 : DeviceDefinitions.LedNames(def).Length;
        var d = new RgbDevice
        {
            Backend = DeviceBackend.Demo, Name = p.Name, Type = def?.DeviceType ?? p.Type, ColorCount = count * per, LedNames = Enumerable.Repeat("", count * per).ToArray(),
            Zones = Enumerable.Range(1, count).Select(i => new RgbZone { Name = T($"Module {i}"), Type = 1, LedCount = per, LedsMin = per, LedsMax = per }).ToList(),
        };
        d.BuildLayout();
        var g = new DeviceDrawing(d);
        if (def != null) DeviceDefinitions.DrawParts(g, def, count); else GenericBodies.Modules(g, GenericForms.For(d), count);
        g.Finish();
        d.ShapeName = def?.Name ?? RamName(count);
        return d;
    }

    public static bool CanReverse(RgbDevice d) => !d.HasSdkLayout && d.Zones.Any(IsStrip);

    static bool IsStrip(RgbZone z) =>
        z.Type == 1 && z.LedCount > 1 && z.Matrix == null &&
        (z.IsResizable || z.Name.Contains("Strip", StringComparison.OrdinalIgnoreCase));

    public static double[] Flatten((double X, double Y)[] pts) => pts.SelectMany(p => new[] { Math.Round(p.X, 3), Math.Round(p.Y, 3) }).ToArray();

    static void ApplyCustom(RgbDevice d, double[] c)
    {
        var pts = new (double X, double Y)[d.ColorCount];
        for (int i = 0; i < pts.Length; i++) pts[i] = (c[2 * i], c[2 * i + 1]);
        d.SetShape(pts, Math.Max(d.Width, pts.Max(p => p.X)), Math.Max(d.Height, pts.Max(p => p.Y)));
        d.ShapeName = (d.ShapeName ?? T("Device layout")) + T(" · edited by hand");
    }

    static void ReverseStrips(RgbDevice d, HashSet<RgbZone> fanZones)
    {
        if (!CanReverse(d)) return;
        var pts = ((double X, double Y)[])d.LocalPoints.Clone();
        var shapes = (LedShape[])d.LedShapes.Clone();
        foreach (var z in d.Zones.Where(z => IsStrip(z) && !fanZones.Contains(z)))
        {
            int n = Math.Min(z.LedCount, pts.Length - z.StartIndex);
            if (n <= 0) continue;
            Array.Reverse(pts, z.StartIndex, n);
            Array.Reverse(shapes, z.StartIndex, n);
        }
        d.SetShape(pts, d.Width, d.Height, shapes);
    }

    public static int FansIn(RgbDevice d, ShapeOptions opt, RgbZone z)
    {
        int count = Math.Min(z.LedCount, d.ColorCount - z.StartIndex);
        if (count <= 0) return 0;
        if (opt.ZoneFans != null && opt.ZoneFans.TryGetValue(z.Name, out int f)) return count >= f * 3 ? f : 0;
        bool corsair = d.Vendor.Contains("Corsair", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("Corsair", StringComparison.OrdinalIgnoreCase);
        if (!corsair || d.Type is not (DeviceType.LedStrip or DeviceType.Cooler)) return 0;
        if (count % DeviceDrawing.QlLeds == 0) return count / DeviceDrawing.QlLeds;       // QL120
        return d.Backend == DeviceBackend.Icue && count % 8 == 0 ? count / 8 : 0;          // SP / ML RGB
    }

    static HashSet<RgbZone> Attached(DeviceDrawing g, ShapeOptions opt, List<string> names)
    {
        var d = g.Device;
        var fanZones = new HashSet<RgbZone>();
        foreach (var z in d.Zones)
        {
            int count = Math.Min(z.LedCount, d.ColorCount - z.StartIndex);
            if (count <= 0 || z.Matrix != null || Enumerable.Range(z.StartIndex, count).Any(i => g.Placed[i])) continue;
            int fans = FansIn(d, opt, z);
            if (fans == 0 && (d.HasSdkLayout || !(z.IsResizable || d.Type == DeviceType.LedStrip && count > 1))) continue;
            double y = g.Below;
            var (w, h) = fans > 0 ? g.Fans(z.StartIndex, count, fans, 0, y, opt.Reverse && IsStrip(z)) : g.Band(z.StartIndex, count, 0, y);
            g.Width = Math.Max(g.Width, w);
            g.Height = y + h;
            if (fans > 0) fanZones.Add(z);
            names.Add(fans == 0 ? T($"strip with {count} LEDs") : count == fans * DeviceDrawing.QlLeds ? T($"{fans} × QL120 fan") : T($"{fans} × 120 mm fan"));
        }
        return fanZones;
    }

    static string? Generic(DeviceDrawing g) => g.Device.Type switch
    {
        DeviceType.Keyboard or DeviceType.Keypad => Keyboard(g),
        DeviceType.Dram => Dram(g),
        _ when g.Device.HasSdkLayout => null,
        DeviceType.LedStrip when g.Device.ColorCount > 0 => null,
        _ => Keyboard(g) ?? GenericBodies.Draw(g), // dizüstü klavyesi OpenRGB'den türsüz gelebiliyor
    };

    static void AsReported(DeviceDrawing g)
    {
        var d = g.Device;
        bool keys = d.Type is DeviceType.Keyboard or DeviceType.Keypad;
        // bir iki LED'li cihaz seçilemeyecek kadar küçük kalmasın
        double w = d.Width, h = d.Height, dx = 0, dy = 0;
        if (keys && !d.HasSdkLayout) (w, h, dx, dy) = (w + 2 * Mm(10), h + 2 * Mm(10), Mm(10), Mm(10));
        else if (!keys && d.ColorCount <= 4) (w, h, dx, dy) = (Math.Max(w, 3), Math.Max(h, 3), Math.Max(0, 3 - w) / 2, Math.Max(0, 3 - h) / 2);
        for (int i = 0; i < d.ColorCount; i++)
            g.Place(i, d.LocalPoints[i].X + dx, d.LocalPoints[i].Y + dy, keys && !d.HasSdkLayout ? new LedShape(LedForm.Rect, .92, .92, .13, IsKey: true) : null);
        (g.Width, g.Height) = (w, h);
        g.Rect(0, 0, w, h, Mm(8));
        if (keys && !d.HasSdkLayout) g.Rect(dx - .14, dy - .14, d.Width + .28, d.Height + .28, Mm(4), PartStyle.Recess);
    }

    static string? Keyboard(DeviceDrawing g)
    {
        var d = g.Device;
        if (KeyboardForm.For(d) is not { } k) return null;
        (g.Width, g.Height) = (k.Width, k.Height + k.Rest);
        if (k.Zones) KeyZones(g, k); else g.Keys(k.Keys, 0, 0);
        if (d.HasSdkLayout)
        {
            var at = Enumerable.Range(0, d.ColorCount).Where(i => g.Placed[i]).ToList();
            double dx = at.Average(i => g.Points[i].X - d.LocalPoints[i].X), dy = at.Average(i => g.Points[i].Y - d.LocalPoints[i].Y);
            for (int i = 0; i < d.ColorCount; i++)
                if (!g.Placed[i]) g.Place(i, Math.Clamp(d.LocalPoints[i].X + dx, .4, k.Width - .4), Math.Clamp(d.LocalPoints[i].Y + dy, .4, k.Height - .4));
        }
        foreach (var l in k.Lights) g.Place(l.Led, l.X, l.Y, new LedShape(LedForm.Rect, l.W, Mm(3), Mm(1.5)));
        g.Rect(0, 0, k.Width, k.Height, Mm(8));
        if (k.Rest > 0) g.Rect(0, k.Height, k.Width, k.Rest, Mm(10), PartStyle.Panel);
        foreach (var t in k.Trays) g.Rect(t.X, t.Y, t.W, t.H, Mm(4), PartStyle.Recess);
        foreach (var p in k.Parts) g.Rect(p.X, p.Y, p.W, p.H, Mm(3), PartStyle.Metal);
        if (k.Zones) foreach (var s in k.Keys) g.Rect(s.X + .04, s.Y + .04, s.W - .08, s.H - .08, .13, PartStyle.Panel);
        g.HideEmptyCells();
        return k.Title;
    }

    // soldan sağa bölgeler, her biri payına düşen tuşları aydınlatır
    static void KeyZones(DeviceDrawing g, KeyboardForm k)
    {
        var d = g.Device;
        var leds = Enumerable.Range(0, d.ColorCount).Except(k.Lights.Select(l => l.Led)).OrderBy(i => Named(d, i, "left", "sol") ? 0 : Named(d, i, "right", "sağ") ? 2 : 1).ToList();
        double x0 = k.Keys.Min(s => s.X), wide = (k.Keys.Max(s => s.X + s.W) - x0) / Math.Max(1, leds.Count), top = k.Keys.Min(s => s.Y), y = (top + k.Keys.Max(s => s.Y + s.H)) / 2;
        for (int n = 0; n < leds.Count; n++)
        {
            double from = x0 + n * wide, to = from + wide, x = (from + to) / 2;
            var path = new System.Text.StringBuilder();
            foreach (var s in k.Keys.SelectMany(s => s.IsoEnter ? new[] { s with { H = 1 }, s with { X = s.X + .25, Y = s.Y + .97, W = 1.25, H = 1.03 } } : new[] { s }))
            {
                double a = Math.Max(from, s.X + .0375), b = Math.Min(to, s.X + s.W - .0375);
                if (b - a > .02) path.Append(FormattableString.Invariant($"M{a - x:0.####},{s.Y + .0375 - y:0.####} H{b - x:0.####} V{s.Y + s.H - .0375 - y:0.####} H{a - x:0.####} Z "));
            }
            g.Place(leds[n], x, y, new LedShape(LedForm.Path, wide, 2 * (y - top), Path: path.ToString()));
        }
    }

    // modül 133 mm; iCUE hepsini tek cihaz bildirir, OpenRGB ayrı ayrı
    static string? Dram(DeviceDrawing g)
    {
        var d = g.Device;
        var all = Enumerable.Range(0, d.ColorCount);
        var modules = d.HasSdkLayout
            ? all.GroupBy(i => Math.Round(d.LocalPoints[i].X * 4)).OrderBy(m => m.Key).Select(m => m.OrderBy(i => d.LocalPoints[i].Y).ToList()).ToList()
            : d.Zones.Where(z => z.LedCount > 0).Select(z => all.Where(i => i >= z.StartIndex && i < z.StartIndex + z.LedCount).ToList()).ToList();
        if (modules.Sum(m => m.Count) != d.ColorCount) return null;
        // tek LED'lik bölgeler ayrı modül değil, aynı modülün parçaları
        if (modules.Count > 1 && modules.Any(m => m.Count < 2)) modules = new() { all.ToList() };
        if (modules.Count is 0 or > 8) return null;
        double len = Mm(133), wide = Mm(9), pitch = Mm(16);
        for (int m = 0; m < modules.Count; m++)
        {
            double x = m * pitch + wide / 2;
            g.Rect(m * pitch, 0, wide, len, Mm(1.5), PartStyle.Metal);
            g.Strip(new Polyline(new[] { (x, Mm(2.5)), (x, len - Mm(2.5)) }, closed: false), modules[m], Mm(5.6), Mm(1));
            if (modules.Count > 1) g.Groups.Add((T($"Module {m + 1}"), modules[m].ToArray()));
        }
        (g.Width, g.Height) = ((modules.Count - 1) * pitch + wide, len);
        return RamName(modules.Count);
    }

    static string RamName(int modules) => modules > 1 ? $"RAM × {modules}" : T("RAM module");

    internal static bool Named(RgbDevice d, int led, params string[] parts)
    {
        string zone = d.Zones.FirstOrDefault(z => led >= z.StartIndex && led < z.StartIndex + z.LedCount)?.Name ?? "";
        string name = (led < d.LedNames.Length ? d.LedNames[led] : "") + "|" + zone;
        return parts.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));
    }

    // balanced: satırlar eşit dolar, eksik satır ortalanır
    internal static void Grid(DeviceDrawing g, List<int> leds, double x, double y, double w, double h, LedShape led, bool balanced = false)
    {
        int n = leds.Count;
        if (n == 0) return;
        double pitchX = led.W * 1.35, pitchY = led.H * 1.6, scale = 1;
        int cols = Math.Clamp((int)(w / pitchX), 1, n), rows;
        while (true)
        {
            rows = (n + cols - 1) / cols;
            scale = Math.Min(1, w / (cols * pitchX));
            if (rows * pitchY * scale <= h || cols >= n) break;
            cols++;
        }
        if (balanced && rows > 1)
        {
            cols = Math.Clamp((int)Math.Ceiling(Math.Sqrt(n * w * pitchY / (h * pitchX))), 1, n);
            rows = (n + cols - 1) / cols;
            scale = Math.Min(1, w / (cols * pitchX));
        }
        scale = Math.Min(scale, h / (rows * pitchY));
        (pitchX, pitchY) = (pitchX * scale, pitchY * scale);
        var shape = led with { W = Mm(led.W * scale), H = Mm(led.H * scale), Radius = Mm(led.Radius * scale) };
        double x0 = x + (w - cols * pitchX) / 2, y0 = y + (h - rows * pitchY) / 2;
        for (int k = 0; k < n; k++)
        {
            int missing = balanced ? cols - Math.Min(cols, n - k / cols * cols) : 0;
            g.Place(leds[k], Mm(x0 + (k % cols + .5 + missing / 2.0) * pitchX), Mm(y0 + (k / cols + .5) * pitchY), shape);
        }
    }
}
