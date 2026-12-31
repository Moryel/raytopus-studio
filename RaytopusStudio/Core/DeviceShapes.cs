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
        if (def?.Repeat != null) return Modules(p, def);
        var names = def == null ? Array.Empty<string>() : DeviceDefinitions.LedNames(def);
        int leds = names.Length;
        var zones = p.Type == DeviceType.Dram
            ? Enumerable.Range(1, Math.Clamp(p.Count, 1, 8)).Select(i => new RgbZone { Name = T($"Module {i}"), Type = 1, LedCount = 10, LedsMin = 10, LedsMax = 10 }).ToList()
            : leds > 0 ? new() { new RgbZone { Name = T("Lighting"), Type = 1, LedCount = leds, LedsMin = leds, LedsMax = leds } } : new();
        var d = new RgbDevice { Backend = DeviceBackend.Demo, Name = p.Name, Type = def?.DeviceType ?? p.Type, Zones = zones, ColorCount = zones.Sum(z => z.LedCount), LedNames = names };
        d.BuildLayout();
        if (def != null && DeviceDefinitions.Apply(def, d) && radiatorMm == 0) return d;
        if (def == null && d.ColorCount > 0) { Apply(d); return d; }

        var g = new DeviceDrawing(d);
        string? name = def != null ? DeviceDefinitions.Draw(g, def) : Generic(g) ?? Body(g);
        if (radiatorMm > 0) g.Radiator(radiatorMm);
        d.Outline.Clear();
        d.Groups.Clear();
        g.Finish();
        d.ShapeName = name;
        return d;
    }

    static RgbDevice Modules(Product p, DeviceDefinition def)
    {
        int count = Math.Clamp(p.Light?.Groups.Count > 0 ? p.Light.Groups.Count : p.Count, 1, 8), per = DeviceDefinitions.LedNames(def).Length;
        var d = new RgbDevice
        {
            Backend = DeviceBackend.Demo, Name = p.Name, Type = def.DeviceType ?? p.Type, ColorCount = count * per, LedNames = Enumerable.Repeat("", count * per).ToArray(),
            Zones = Enumerable.Range(1, count).Select(i => new RgbZone { Name = T($"Module {i}"), Type = 1, LedCount = per, LedsMin = per, LedsMax = per }).ToList(),
        };
        d.BuildLayout();
        var g = new DeviceDrawing(d);
        DeviceDefinitions.DrawParts(g, def, count);
        g.Finish();
        d.ShapeName = def.Name;
        return d;
    }

    static string Body(DeviceDrawing g)
    {
        switch (g.Device.Type)
        {
            case DeviceType.Keyboard or DeviceType.Keypad:
            {
                var plan = KeyboardPlan.Full(KeyboardPlan.WindowsLayoutIsIso());
                double side = Mm(10), pw = plan.Max(s => s.X + s.W), ph = plan.Max(s => s.Y + s.H);
                (g.Width, g.Height) = (pw + 2 * side, ph + Mm(24));
                g.Rect(0, 0, g.Width, g.Height, Mm(8));
                g.Rect(side - .14, Mm(12) - .14, pw + .28, ph + .28, Mm(4), PartStyle.Recess);
                foreach (var s in plan) g.Rect(side + s.Cx - s.W / 2 + .04, Mm(12) + s.Cy - s.H / 2 + .04, s.W - .08, s.H - .08, .13, PartStyle.Panel);
                return T("keyboard (generic drawing)");
            }
            case DeviceType.Cooler:
                (g.Width, g.Height) = (Mm(80), Mm(80));
                g.Circle(Mm(40), Mm(40), Mm(40));
                g.Circle(Mm(40), Mm(40), Mm(33), PartStyle.Panel);
                return T("cooler (generic drawing)");
            case DeviceType.Accessory:
                (g.Width, g.Height) = (Mm(15), Mm(24));
                g.Rect(Mm(1.5), 0, Mm(12), Mm(12), Mm(1), PartStyle.Metal);
                g.Rect(0, Mm(10), Mm(15), Mm(14), Mm(3));
                return T("receiver (generic drawing)");
            case DeviceType.Microphone:
                (g.Width, g.Height) = (Mm(80), Mm(150));
                g.Rect(Mm(24), 0, Mm(32), Mm(86), Mm(16));
                g.Rect(Mm(28), Mm(4), Mm(24), Mm(44), Mm(12), PartStyle.Recess);
                g.Rect(Mm(37), Mm(86), Mm(6), Mm(48), 0, PartStyle.Metal);
                g.Rect(Mm(8), Mm(134), Mm(64), Mm(14), Mm(7));
                return T("microphone (generic drawing)");
            case DeviceType.Speaker:
                (g.Width, g.Height) = (Mm(110), Mm(180));
                g.Rect(0, 0, g.Width, g.Height, Mm(8));
                g.Circle(Mm(55), Mm(46), Mm(22), PartStyle.Recess);
                g.Circle(Mm(55), Mm(118), Mm(42), PartStyle.Recess);
                g.Circle(Mm(55), Mm(118), Mm(16), PartStyle.Panel);
                return T("speaker (generic drawing)");
            default:
                (g.Width, g.Height) = (Mm(90), Mm(60));
                g.Rect(0, 0, g.Width, g.Height, Mm(8));
                g.Rect(Mm(8), Mm(8), Mm(74), Mm(44), Mm(5), PartStyle.Panel);
                return T("device (generic drawing)");
        }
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
        DeviceType.Mouse => Mouse(g),
        DeviceType.Mousemat => Mousemat(g),
        DeviceType.Gpu => Gpu(g),
        DeviceType.Motherboard => Motherboard(g),
        DeviceType.Cooler => Cooler(g),
        DeviceType.Headset => Headset(g),
        _ when g.Device.ColorCount == 0 => null,
        _ => Keyboard(g), // dizüstü klavyesi OpenRGB'den türsüz gelebiliyor
    };

    static void AsReported(DeviceDrawing g)
    {
        var d = g.Device;
        bool keys = d.Type is DeviceType.Keyboard or DeviceType.Keypad;
        // bir iki LED'li cihaz seçilemeyecek kadar küçük kalmasın
        double w = d.Width, h = d.Height, dx = 0, dy = 0;
        if (!keys && d.ColorCount <= 4) (w, h, dx, dy) = (Math.Max(w, 3), Math.Max(h, 3), Math.Max(0, 3 - w) / 2, Math.Max(0, 3 - h) / 2);
        for (int i = 0; i < d.ColorCount; i++)
            g.Place(i, d.LocalPoints[i].X + dx, d.LocalPoints[i].Y + dy, keys && !d.HasSdkLayout ? new LedShape(LedForm.Rect, .92, .92, .13, IsKey: true) : null);
        (g.Width, g.Height) = (w, h);
        g.Rect(0, 0, w, h, Mm(8));
    }

    static string? Keyboard(DeviceDrawing g)
    {
        var d = g.Device;
        if (KeyboardPlan.For(d.LedNames) is not { } plan) return null;
        double side = Mm(10), top = Mm(10), pw = plan.Max(s => s.X + s.W), ph = plan.Max(s => s.Y + s.H);
        var known = plan.SelectMany(s => s.Names).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Extra(int i) => i >= d.LedNames.Length ? d.HasSdkLayout
            : d.LedNames[i].Length > 0 && !known.Contains(KeyboardPlan.Clean(d.LedNames[i])) && !KeyboardPlan.LayoutOnly.Contains(KeyboardPlan.Clean(d.LedNames[i]));
        var extra = Enumerable.Range(0, d.ColorCount).Where(Extra).ToList();
        if (extra.Count > 0 && !d.HasSdkLayout) top += 1;

        g.Keys(plan, side, top);
        (g.Width, g.Height) = (pw + 2 * side, ph + top + Mm(12));
        if (d.HasSdkLayout)
        {
            var at = Enumerable.Range(0, d.ColorCount).Where(i => g.Placed[i]).ToList();
            double dx = at.Average(i => g.Points[i].X - d.LocalPoints[i].X), dy = at.Average(i => g.Points[i].Y - d.LocalPoints[i].Y);
            for (int i = 0; i < d.ColorCount; i++)
                if (!g.Placed[i]) g.Place(i, Math.Clamp(d.LocalPoints[i].X + dx, .4, g.Width - .4), Math.Clamp(d.LocalPoints[i].Y + dy, .4, g.Height - .4));
        }
        else
        {
            double step = Math.Min(1, pw / Math.Max(1, extra.Count));
            for (int k = 0; k < extra.Count; k++) g.Place(extra[k], side + pw - (extra.Count - k - .5) * step, Mm(8) + .4);
        }
        g.Rect(0, 0, g.Width, g.Height, Mm(8));
        g.Rect(side - .14, top - .14, pw + .28, ph + .28, Mm(4), PartStyle.Recess);
        g.HideEmptyCells();
        return T("keyboard (generic drawing)");
    }

    // modül 133 mm; iCUE hepsini tek cihaz bildirir, OpenRGB ayrı ayrı
    static string? Dram(DeviceDrawing g)
    {
        var d = g.Device;
        var all = Enumerable.Range(0, d.ColorCount);
        var modules = d.HasSdkLayout
            ? all.GroupBy(i => Math.Round(d.LocalPoints[i].X * 4)).OrderBy(m => m.Key).Select(m => m.OrderBy(i => d.LocalPoints[i].Y).ToList()).ToList()
            : d.Zones.Where(z => z.LedCount > 0).Select(z => all.Where(i => i >= z.StartIndex && i < z.StartIndex + z.LedCount).ToList()).ToList();
        if (modules.Count is 0 or > 8 || modules.Any(m => m.Count < 2) || modules.Sum(m => m.Count) != d.ColorCount) return null;
        double len = Mm(133), wide = Mm(9), pitch = Mm(16);
        for (int m = 0; m < modules.Count; m++)
        {
            double x = m * pitch + wide / 2;
            g.Rect(m * pitch, 0, wide, len, Mm(1.5), PartStyle.Metal);
            g.Strip(new Polyline(new[] { (x, Mm(2.5)), (x, len - Mm(2.5)) }, closed: false), modules[m], Mm(5.6), Mm(1));
            if (modules.Count > 1) g.Groups.Add((T($"Module {m + 1}"), modules[m].ToArray()));
        }
        (g.Width, g.Height) = ((modules.Count - 1) * pitch + wide, len);
        return modules.Count > 1 ? $"RAM × {modules.Count}" : T("RAM module");
    }

    static bool Named(RgbDevice d, int led, params string[] parts)
    {
        string zone = d.Zones.FirstOrDefault(z => led >= z.StartIndex && led < z.StartIndex + z.LedCount)?.Name ?? "";
        string name = (led < d.LedNames.Length ? d.LedNames[led] : "") + "|" + zone;
        return parts.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));
    }

    static OutlinePart Part(string mm, PartStyle style) => OutlinePart.FromPath(VectorPath.Parse(mm).Map(1 / CellMm), style);

    static string Mouse(DeviceDrawing g)
    {
        var d = g.Device;
        (g.Width, g.Height) = (Mm(68), Mm(126));
        g.Parts.Add(Part("M34,0 C52,0 62,8 64,26 C65,42 63,52 64,66 C66,84 68,92 66,102 C62,118 50,126 34,126 C18,126 6,118 2,102 C0,92 2,84 4,66 C5,52 3,42 4,26 C6,8 16,0 34,0 Z", PartStyle.Body));
        g.Parts.Add(Part("M34,1 V17 M34,47 V60 M5,58 C16,63 25,65 34,65 C43,65 52,63 63,58", PartStyle.Detail));
        g.Rect(Mm(30), Mm(19), Mm(8), Mm(26), Mm(3), PartStyle.Metal);
        var rest = new List<int>();
        bool wheel = false, logo = false;
        for (int i = 0; i < d.ColorCount; i++)
        {
            if (!wheel && Named(d, i, "wheel", "scroll", "tekerle")) { g.Place(i, Mm(34), Mm(32), LedShape.Stroke(Mm(2), $"M{V(-5)},{V(-11)} V{V(11)} M{V(5)},{V(-11)} V{V(11)}")); wheel = true; }
            else if (!logo && Named(d, i, "logo")) { g.Place(i, Mm(34), Mm(98), new LedShape(LedForm.Ellipse, Mm(15), Mm(15))); logo = true; }
            else rest.Add(i);
        }
        if (rest.Count >= 3)
            g.Strip(VectorPath.Parse("M6,40 C6,52 7,58 6,68 C4,84 2.5,92 4.5,101 C8,116 20,124 34,124 C48,124 60,116 63.5,101 C65.5,92 64,84 62,68 C61,58 62,52 62,40").Map(1 / CellMm).Flatten()[0], rest, Mm(3), Mm(1.2));
        else
            for (int k = 0; k < rest.Count; k++) g.Place(rest[k], Mm(34), Mm(logo || rest.Count > 1 ? 72 + 12 * k : 98), new LedShape(LedForm.Ellipse, Mm(8), Mm(8)));
        return T("mouse (generic drawing)");
    }

    static string V(double mm) => Mm(mm).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

    static string Mousemat(DeviceDrawing g)
    {
        (g.Width, g.Height) = (Mm(355), Mm(255));
        g.Rect(0, 0, g.Width, g.Height, Mm(14));
        g.Rect(Mm(8), Mm(8), g.Width - Mm(16), g.Height - Mm(16), Mm(8), PartStyle.Recess);
        g.Strip(VectorPath.Parse("M3.5,16 V239 A12.5,12.5 0 0 0 16,251.5 H339 A12.5,12.5 0 0 0 351.5,239 V16").Map(1 / CellMm).Flatten()[0],
            Enumerable.Range(0, g.Device.ColorCount).ToList(), Mm(4.5), Mm(2));
        return T("mousepad (generic drawing)");
    }

    static string? Gpu(DeviceDrawing g)
    {
        int n = g.Device.ColorCount;
        if (n > 40) return null;
        (g.Width, g.Height) = (Mm(300), Mm(130));
        g.Rect(0, 0, g.Width, g.Height, Mm(8));
        for (int f = 0; f < 3; f++)
        {
            g.Parts.AddRange(DeviceDrawing.FanFace(Mm(54 + f * 96), Mm(68), Mm(43)));
        }
        g.Strip(new Polyline(new[] { (Mm(70), Mm(11)), (Mm(230), Mm(11)) }, closed: false), Enumerable.Range(0, n).ToList(), Mm(7), Mm(2));
        return T("graphics card (generic drawing)");
    }

    static string Motherboard(DeviceDrawing g)
    {
        // ATX, 244 x 305 mm
        var d = g.Device;
        (g.Width, g.Height) = (Mm(244), Mm(305));
        g.Rect(0, 0, g.Width, g.Height, Mm(3));
        g.Rect(Mm(4), Mm(6), Mm(46), Mm(120), Mm(5), PartStyle.Panel);                                                    // G/Ç kapağı
        g.Rect(Mm(84), Mm(36), Mm(68), Mm(68), Mm(3), PartStyle.Metal);                                                   // işlemci yuvası
        for (int s = 0; s < 4; s++) g.Rect(Mm(170 + 10 * s), Mm(10), Mm(6), Mm(134), Mm(1.5), PartStyle.Recess);          // RAM
        for (int s = 0; s < 3; s++) g.Rect(Mm(34), Mm(166 + 44 * s), Mm(90), Mm(8), Mm(1.5), PartStyle.Recess);           // PCIe
        g.Rect(Mm(150), Mm(186), Mm(78), Mm(66), Mm(5), PartStyle.Metal);                                                 // yonga seti
        var leds = d.Zones.Where(z => !z.IsResizable && z.Matrix == null)
            .SelectMany(z => Enumerable.Range(z.StartIndex, Math.Max(0, Math.Min(z.LedCount, d.ColorCount - z.StartIndex)))).ToLookup(i => Named(d, i, "header"));
        Grid(g, leds[false].ToList(), 152, 188, 74, 62, new LedShape(LedForm.Rect, 13, 7, 2));
        Grid(g, leds[true].ToList(), 54, 286, 180, 16, new LedShape(LedForm.Rect, 11, 4, 1));
        return T("motherboard (generic drawing)");
    }

    static void Grid(DeviceDrawing g, List<int> leds, double x, double y, double w, double h, LedShape led)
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
        scale = Math.Min(scale, h / (rows * pitchY));
        (pitchX, pitchY) = (pitchX * scale, pitchY * scale);
        var shape = led with { W = Mm(led.W * scale), H = Mm(led.H * scale), Radius = Mm(led.Radius * scale) };
        double x0 = x + (w - cols * pitchX) / 2, y0 = y + (h - rows * pitchY) / 2;
        for (int k = 0; k < n; k++) g.Place(leds[k], Mm(x0 + (k % cols + .5) * pitchX), Mm(y0 + (k / cols + .5) * pitchY), shape);
    }

    static string Headset(DeviceDrawing g)
    {
        var d = g.Device;
        (g.Width, g.Height) = (Mm(172), Mm(184));
        g.Parts.Add(Part("M19,112 C6,38 46,3 86,3 C126,3 166,38 153,112 L142,108 C151,48 117,16 86,16 C55,16 21,48 30,108 Z", PartStyle.Body));
        var led = Enumerable.Range(0, d.ColorCount).ToList();
        var left = led.Where(i => Named(d, i, "left", "sol")).ToList();
        var right = led.Where(i => !left.Contains(i) && Named(d, i, "right", "sağ")).ToList();
        if (left.Count + right.Count < led.Count) (left, right) = (led.Take((led.Count + 1) / 2).ToList(), led.Skip((led.Count + 1) / 2).ToList());
        foreach (var (x, side) in new[] { (6.0, left), (110.0, right) })
        {
            g.Rect(Mm(x), Mm(92), Mm(56), Mm(88), Mm(26));
            g.Rect(Mm(x + 7), Mm(99), Mm(42), Mm(74), Mm(19), PartStyle.Panel);
            var ring = side.ToList();
            int logo = side.Count == 1 ? side[0] : side.FindIndex(i => Named(d, i, "logo")) is >= 0 and var at ? side[at] : -1;
            if (logo >= 0) { g.Place(logo, Mm(x + 28), Mm(136), new LedShape(LedForm.Ellipse, Mm(20), Mm(20))); ring.Remove(logo); }
            if (ring.Count > 0)
                g.Strip(VectorPath.Parse("M28,3.5 H30 A22.5,22.5 0 0 1 52.5,26 V62 A22.5,22.5 0 0 1 30,84.5 H26 A22.5,22.5 0 0 1 3.5,62 V26 A22.5,22.5 0 0 1 26,3.5 Z").Map(1 / CellMm, Mm(x), Mm(92)).Flatten()[0], ring, Mm(4), Mm(1.5));
        }
        return T("headset (generic drawing)");
    }

    static string? Cooler(DeviceDrawing g)
    {
        var d = g.Device;
        var ring = d.Zones.Where(z => z.Matrix == null && !z.IsResizable).MaxBy(z => z.LedCount);
        if (ring == null || ring.LedCount < 5 || d.ColorCount > 80) return null;
        double size = Mm(86), c = size / 2;
        (g.Width, g.Height) = (size, size);
        g.Circle(c, c, c);
        g.Circle(c, c, Mm(32), PartStyle.Panel);
        g.Ring(ring.StartIndex, Math.Min(ring.LedCount, d.ColorCount - ring.StartIndex), c, c, Mm(37), Mm(6), 0, clockwise: true);
        var rest = Enumerable.Range(0, d.ColorCount).Where(i => !g.Placed[i] && !d.Zones.Any(z => z.IsResizable && i >= z.StartIndex && i < z.StartIndex + z.LedCount)).ToList();
        Grid(g, rest, 21, 21, 44, 44, new LedShape(LedForm.Ellipse, 9, 9));
        return T("cooler (generic drawing)");
    }
}
