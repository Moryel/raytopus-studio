using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Maps;

namespace RaytopusStudio;

public sealed record ImagePart(ImageSource Image, Rect Area, Geometry Clip, int[] Leds, bool Fan = false, bool Back = false, bool Cut = false);

// tuşun yazısı, hücre biriminde ortası
public readonly record struct KeyCap(string Name, double X, double Y, double W, bool IsoEnter, bool Dark);

public sealed class ProductImages
{
    const double Mm = ArtGeometry.Cell / DeviceShapes.CellMm, PerMm = 4, Margin = 10, FanSide = 120, TapeStep = 16.5;
    // genel resimlerin kenarındaki boşluk, piksel
    const int Edge = 40;
    // null: dosya yok; resim yalnızca onu gösteren bir ürün ekrandayken bellekte kalır
    static readonly Dictionary<string, WeakReference<BitmapSource>?> _files = new();
    static readonly Dictionary<(LedShape, double), Geometry> _grown = new();
    static readonly Geometry Module = Frozen(Geometry.Parse("M0,9.4 L9.4,0 H128.9 L138.3,9.4 V36 H0 Z"));

    static readonly Brush Dark = Imza.ImzaColors.Brush(Color.FromRgb(0x24, 0x26, 0x2A));

    readonly ArtGeometry _geo;
    readonly List<ImagePart> _images = new();
    readonly Dictionary<int, (Geometry Wide, Geometry Near)> _pads = new();
    readonly HashSet<int> _lit = new();

    // tuş yazıları resimde yoktur, Windows'un düzeninden gelir
    public IReadOnlyList<KeyCap>? Caps { get; private set; }
    // resmi olmayan parçalar düz çizilir
    public IReadOnlyList<(Geometry Shape, PartStyle Style)> Drawn { get; }
    public IReadOnlyList<int> DrawnLeds { get; }

    ProductImages(ArtGeometry g)
    {
        _geo = g;
        var d = g.Device;
        string shape = (d.ShapeName ?? "").Split(" + ")[0].Split(" · ")[0];
        var def = DeviceDefinitions.All.FirstOrDefault(x => x.Name == shape || x.Repeat != null && DeviceDefinitions.Describes(x, d.Name, d.UsbId));
        string file = Path.GetFileNameWithoutExtension(def?.SourcePath ?? "");
        if (def?.Repeat != null) Modules(file, side: shape == def.Name);
        else if (def != null && Load(file) is { } image) Body(image, def);
        else if (def == null) Generic(shape);
        foreach (var (_, leds) in d.Groups.Where(x => x.Name.StartsWith("Fan ", StringComparison.Ordinal))) Fan(leds);
        foreach (var z in d.Zones) if (Enumerable.Range(z.StartIndex, z.LedCount).All(i => i < d.ColorCount && !_lit.Contains(i) && Tape(i))) Tape(z);

        var covered = _images.Select(p => { var r = p.Area; r.Inflate(-r.Width * .03, -r.Height * .03); return r; }).ToList();
        Drawn = g.Parts.Where(p => !covered.Any(r => r.Contains(p.Shape.Bounds))).ToList();
        DrawnLeds = Enumerable.Range(0, d.ColorCount).Where(i => g.Leds[i] != null && !_lit.Contains(i)).ToList();
    }

    // elle taşınan LED'lerin yeri resme uymaz, o cihaz düz çizilir
    public static ProductImages? For(ArtGeometry g)
    {
        if (g.Device.ShapeName?.EndsWith(T("edited by hand"), StringComparison.Ordinal) == true) return null;
        var all = new ProductImages(g);
        return all._images.Count > 0 ? all : null;
    }

    static T Frozen<T>(T x) where T : Freezable { x.Freeze(); return x; }

    static BitmapSource? Load(string file)
    {
        if (_files.TryGetValue(file, out var kept))
        {
            if (kept == null) return null;
            if (kept.TryGetTarget(out var loaded)) return loaded;
        }
        string path = Path.Combine(AppContext.BaseDirectory, "urunler", file + ".png");
        _files[file] = null;
        try
        {
            if (!File.Exists(path)) return null;
            var b = new BitmapImage();
            b.BeginInit();
            (b.CacheOption, b.UriSource) = (BitmapCacheOption.OnLoad, new Uri(path));
            b.EndInit();
            _files[file] = new(Frozen(b));
            return b;
        }
        catch (Exception ex)
        {
            Core.Diagnostics.Log.Warn("Product image", $"could not read {file}.png, using the flat drawing: {ex.Message}");
            return null;
        }
    }

    void Add(BitmapSource image, double x, double y, Geometry clip, int[] leds, bool fan = false)
    {
        _images.Add(new(image, new Rect((x - Margin) * Mm, (y - Margin) * Mm, image.PixelWidth / PerMm * Mm, image.PixelHeight / PerMm * Mm), Frozen(clip), leds, fan));
        _lit.UnionWith(leds);
    }

    void Body(BitmapSource image, DeviceDefinition def)
    {
        // radyatörlü çizimde pompa başlığı ortaya iner
        double w = def.WidthMm * Mm, h = def.HeightMm * Mm, top = _geo.Device.Type == DeviceType.Cooler ? Math.Max(0, (_geo.Height - h) / 2) : 0;
        var area = new Rect(-1, top - 1, w + 2, h + 2);
        Geometry clip = Geometry.Empty;
        foreach (var (shape, style) in _geo.Parts)
            if (style != PartStyle.Detail && area.Contains(shape.Bounds)) clip = Join(clip, shape);
        if (_geo.Device.Type == DeviceType.Cooler && Load("fan-120") is { } blades)
            foreach (var box in _geo.Parts.Where(p => p.Style == PartStyle.Body && !area.Contains(p.Shape.Bounds)).Select(p => p.Shape.Bounds))
                _images.Add(new(blades, Rect.Inflate(box, Margin / FanSide * box.Width, Margin / FanSide * box.Height), Frozen(new RectangleGeometry(box)), Array.Empty<int>(), Fan: true));
        Add(image, 0, top / Mm, clip, Enumerable.Range(0, _geo.Leds.Length).Where(i => _geo.Leds[i] != null && area.Contains(_geo.Bounds[i])).ToArray());
    }

    // modeli bilinmeyen ürün: türünün markasız resmi
    void Generic(string shape)
    {
        var d = _geo.Device;
        if (_geo.Parts.Count == 0) return;
        if (KeyboardForm.For(d) is { } keyboard && shape == keyboard.Title) Keyboard(keyboard);
        else if (shape.Length == 0)
        {
            // cihazın bildirdiği dizilim
            var body = _geo.Parts[0].Shape.Bounds;
            if (body.Width < 8 || body.Height < 8) return;
            var keys = Enumerable.Range(0, d.ColorCount).Where(i => d.LedShapes[i].IsKey).Select(i => new KeySlot(new[] { d.LedNames.ElementAtOrDefault(i) ?? "" }, d.LocalPoints[i].X - .5, d.LocalPoints[i].Y - .5, 1, 1));
            var form = new KeyboardForm(keys.ToList(), KeyboardLook.Dark, body.Width / ArtGeometry.Cell, body.Height / ArtGeometry.Cell);
            form.Trays.AddRange(_geo.Parts.Where(p => p.Style == PartStyle.Recess).Select(p => p.Shape.Bounds).Select(b => (b.X / ArtGeometry.Cell, b.Y / ArtGeometry.Cell, b.Width / ArtGeometry.Cell, b.Height / ArtGeometry.Cell)));
            Keyboard(form);
        }
        else if (GenericForms.For(d) is var form && form.Type == DeviceType.Dram && shape.StartsWith("RAM", StringComparison.Ordinal)) Modules(form);
        else if (shape == form.Title) Layers(form.File, 0, 0, form.Width, _geo.Parts, Enumerable.Range(0, d.ColorCount));
    }

    void Keyboard(KeyboardForm form)
    {
        if (KeyboardImage.Make(form, Load) is not { } image) return;
        const double one = ArtGeometry.Cell / KeyboardImage.Cell, edge = KeyboardImage.Margin * one;
        var d = _geo.Device;
        int[] leds = Enumerable.Range(0, d.ColorCount).Where(i => _geo.Leds[i] != null && (d.LedShapes[i].IsKey || form.Zones && !form.Lights.Exists(l => l.Led == i))).ToArray();
        _images.Add(new(image, new Rect(-edge, -edge, image.PixelWidth * one, image.PixelHeight * one), _geo.Parts[0].Shape, leds, Back: true));
        _lit.UnionWith(leds);
        var names = form.Keys.Select(k => k.Names[0]).ToArray();
        var slots = KeyboardPlan.Match(form.Keys, d.LedNames, d.ColorCount, null);
        for (int i = 0; i < slots.Length; i++) if (slots[i] >= 0) names[slots[i]] = d.LedNames[i];
        Caps = form.Keys.Select((k, n) => new KeyCap(names[n], k.Cx, k.Cy, k.W, k.IsoEnter, KeyboardImage.DarkInk(form, k))).ToList();
    }

    // önden ve üstten görünüş ayrı resim; stüdyoda bellek üstten görünür
    void Modules(GenericForm form)
    {
        var groups = _geo.Device.Groups.Count > 0 ? _geo.Device.Groups.Select(x => x.Leds).ToList() : _geo.Device.Zones.Where(z => z.LedCount > 0).Select(z => Enumerable.Range(z.StartIndex, z.LedCount).ToArray()).ToList();
        bool front = _geo.Width > _geo.Height;
        foreach (int m in Enumerable.Range(0, groups.Count).Reverse())
        {
            var (x, y) = front ? GenericBodies.ModuleAt(m, groups.Count) : (m * 16, 0);
            var body = new Rect(x * Mm, y * Mm, (front ? form.Width : 9) * Mm, (front ? form.Height : 133) * Mm);
            Layers(front ? form.File : form.File + "-ust", x, y, front ? form.Width : 9, new[] { ((Geometry)new RectangleGeometry(body), PartStyle.Body) }, groups[m]);
        }
    }

    // gövdenin resmi, üstünde ışığı geçiren katman; o yalnızca LED'i olan yerlerde çizilir
    void Layers(string file, double x, double y, double width, IEnumerable<(Geometry Shape, PartStyle Style)> parts, IEnumerable<int> which)
    {
        if (Load(file) is not { } image) return;
        double one = width * Mm / (image.PixelWidth - 2 * Edge);
        var area = new Rect(x * Mm - Edge * one, y * Mm - Edge * one, image.PixelWidth * one, image.PixelHeight * one);
        var body = Rect.Inflate(area, 1 - Edge * one, 1 - Edge * one);
        Geometry clip = Geometry.Empty;
        foreach (var (shape, style) in parts) if (style != PartStyle.Detail && body.Contains(shape.Bounds)) clip = Join(clip, shape);
        _images.Add(new(image, area, Frozen(clip), Array.Empty<int>()));
        if (Load(file + "-isik") is not { } lit) return;
        // mikrofonun ya da bir parçanın ardında kalan LED de aynı ışık çizgisindendir
        int[] leds = which.Where(i => _geo.Leds[i] != null && body.Contains(_geo.Bounds[i])).GroupBy(i => _geo.Device.LedShapes[i] is var s && s.Form == LedForm.Path ? (s.Form, 0) : (s.Form, s.W))
            .Where(line => line.Any(i => Through(lit, area, i))).SelectMany(line => line).Order().ToArray();
        if (leds.Length == 0) return;
        var near = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (int i in leds) near.Children.Add(Grow(i, 1.6));
        _images.Add(new(lit, area, Frozen(Geometry.Combine(near, clip, GeometryCombineMode.Intersect, null, .02, ToleranceType.Absolute)), leds, Back: true, Cut: true));
        _lit.UnionWith(leds);
    }

    // LED'in yeri resmin ışık geçiren parçasına denk geliyor mu; petekte ve örgüde yalnızca delikler geçirir
    bool Through(BitmapSource image, Rect area, int led)
    {
        var pixels = Inside(led).Select(p => (X: (int)((p.X - area.X) / area.Width * image.PixelWidth), Y: (int)((p.Y - area.Y) / area.Height * image.PixelHeight)))
            .Where(p => p.X >= 0 && p.Y >= 0 && p.X < image.PixelWidth && p.Y < image.PixelHeight).ToList();
        if (pixels.Count == 0) return false;
        int x0 = pixels.Min(p => p.X), y0 = pixels.Min(p => p.Y), w = pixels.Max(p => p.X) - x0 + 1, h = pixels.Max(p => p.Y) - y0 + 1;
        var px = new uint[w * h];
        new FormatConvertedBitmap(new CroppedBitmap(image, new Int32Rect(x0, y0, w, h)), PixelFormats.Bgra32, null, 0).CopyPixels(px, w * 4, 0);
        return pixels.Count(p => px[(p.Y - y0) * w + p.X - x0] >> 24 is > 0 and < 160) * 5 > pixels.Count;
    }

    IEnumerable<Point> Inside(int led)
    {
        var at = _geo.Device.LocalPoints[led];
        var shape = _geo.Device.LedShapes[led];
        if (shape is { Form: LedForm.Stroke, Path: { } path })
        {
            foreach (var line in VectorPath.Parse(path).Flatten())
                for (int k = 0; k < 12; k++)
                {
                    double s = line.Length * (k + .5) / 12;
                    var (a, b, c) = (line.PointAt(s - .01), line.PointAt(s + .01), line.PointAt(s));
                    var across = new Vector(a.Y - b.Y, b.X - a.X);
                    if (across.Length > 0) across.Normalize();
                    for (int j = -4; j <= 4; j++) yield return new Point(at.X + c.X, at.Y + c.Y) * new Matrix(ArtGeometry.Cell, 0, 0, ArtGeometry.Cell, 0, 0) + across * (j / 9.0 * shape.W * ArtGeometry.Cell);
                }
            yield break;
        }
        var box = _geo.Bounds[led];
        for (int k = 0; k < 144; k++)
        {
            var p = new Point(box.X + box.Width * (k % 12 + .5) / 12, box.Y + box.Height * (k / 12 + .5) / 12);
            if (_geo.Leds[led]!.FillContains(p)) yield return p;
        }
    }

    // side: önden görünüş; stüdyoda bellek üstten görünür
    void Modules(string file, bool side)
    {
        if (Load(side ? file : file + "-ust") is not { } image) return;
        var groups = _geo.Device.Groups.Count > 0 ? _geo.Device.Groups.Select(x => x.Leds) : _geo.Device.Zones.Where(z => z.LedCount > 0).Select(z => Enumerable.Range(z.StartIndex, z.LedCount).ToArray());
        foreach (var (leds, box) in groups.Select(x => (x, Box: Around(x))).OrderBy(x => x.Box.Y))
        {
            var (x, y) = side ? (box.X / Mm - 1.4, box.Y / Mm - 1.4) : ((box.X + box.Width / 2) / Mm - 4.5, (box.Y + box.Height / 2) / Mm - 66.5);
            Add(image, x, y, side ? new GeometryGroup { Children = { Module }, Transform = new MatrixTransform(Mm, 0, 0, Mm, x * Mm, y * Mm) } : new RectangleGeometry(new Rect(x * Mm, y * Mm, 9 * Mm, 133 * Mm)), leds);
        }
    }

    void Fan(int[] leds)
    {
        if (Load("fan-120") is not { } image) return;
        var box = Around(leds);
        // önde ve arkada halka varsa ortak merkezleri, yoksa gövdenin ortası
        var body = _geo.Parts.Where(p => p.Style == PartStyle.Body && Math.Abs(p.Shape.Bounds.Width - FanSide * Mm) < .1 && p.Shape.Bounds.Contains(box)).Select(p => p.Shape.Bounds).FirstOrDefault(Rect.Empty);
        if (body.IsEmpty) return;
        Add(image, body.X / Mm, body.Y / Mm, new RectangleGeometry(body, 9 * Mm, 9 * Mm), leds, fan: true);
    }

    bool Tape(int i) => _geo.Leds[i] != null && _geo.Device.LedShapes[i] is { Form: LedForm.Rect, IsKey: false } s && Math.Abs(s.H * DeviceShapes.CellMm - 6) < .1;

    void Tape(RgbZone z)
    {
        if (z.LedCount == 0 || Load("argb-serit") is not { } image) return;
        var one = Frozen(new CroppedBitmap(image, new Int32Rect((int)((Margin + TapeStep) * PerMm), 0, (int)(TapeStep * PerMm), image.PixelHeight)));
        for (int i = z.StartIndex; i < z.StartIndex + z.LedCount; i++)
        {
            var (x, y) = (_geo.Device.LocalPoints[i].X * ArtGeometry.Cell, _geo.Device.LocalPoints[i].Y * ArtGeometry.Cell);
            double w = _geo.Bounds[i].Width + 2 * Mm;
            var area = new Rect(x - w / 2 - .1, y - (5.5 + Margin) * Mm, w + .2, (11 + 2 * Margin) * Mm);
            _images.Add(new(one, area, Frozen(new RectangleGeometry(new Rect(area.X, y - 5.5 * Mm, area.Width, 11 * Mm))), new[] { i }));
            _lit.Add(i);
        }
    }

    Rect Around(int[] leds)
    {
        var r = Rect.Empty;
        foreach (int i in leds) r.Union(_geo.Bounds[i]);
        return r;
    }

    static Geometry Join(Geometry a, Geometry b) => Geometry.Combine(a, b, GeometryCombineMode.Union, null, .05, ToleranceType.Absolute);

    Geometry Grow(int i, double mm)
    {
        var g = _geo.Leds[i]!;
        if (_geo.Device.LedShapes[i] is { IsKey: true, Form: LedForm.Rect })
        {
            var b = g.Bounds;
            b.Inflate(mm * Mm, mm * Mm);
            return Frozen(new RectangleGeometry(b));
        }
        // hesap pahalı, LED'lerin çoğu aynı şekilde: bir kez hesaplanır, yerine kaydırılır
        var at = _geo.Device.LocalPoints[i];
        var (x, y) = (at.X * ArtGeometry.Cell, at.Y * ArtGeometry.Cell);
        if (!_grown.TryGetValue((_geo.Device.LedShapes[i], mm), out var grown))
        {
            grown = Join(g, g.GetWidenedPathGeometry(new Pen(Brushes.Black, mm * 2 * Mm) { LineJoin = PenLineJoin.Round }, .05, ToleranceType.Absolute));
            grown.Transform = new TranslateTransform(-x, -y);
            grown = Frozen(grown.GetFlattenedPathGeometry(.01, ToleranceType.Absolute));
            if (_grown.Count >= 2048) _grown.Clear();
            _grown[(_geo.Device.LedShapes[i], mm)] = grown;
        }
        var placed = grown.Clone();
        placed.Transform = new TranslateTransform(x, y);
        return Frozen(placed);
    }

    public void Moved(int i) => _pads.Remove(i);

    // önce geniş pay, sonra LED'in kendisi: komşu renkler ortada buluşur
    public void Draw(DrawingContext dc, SolidColorBrush[] brushes)
    {
        foreach (var p in _images)
        {
            if (p.Back || p.Fan && p.Leds.Length == 0) dc.DrawGeometry(Dark, null, p.Clip);
            dc.PushClip(p.Clip);
            foreach (int i in p.Leds) if (Wide(p, i)) dc.DrawGeometry(brushes[i], null, Pads(p, i).Wide);
            foreach (int i in p.Leds) if (!Behind(p, i)) dc.DrawGeometry(brushes[i], null, Pads(p, i).Near);
            if (!p.Cut) dc.Pop();
            dc.DrawImage(p.Image, p.Area);
            if (p.Cut) dc.Pop();
        }
    }

    // QL120'nin arka yüzündeki halkalar kanatların arasından görünür
    static bool Behind(ImagePart p, int i) => p.Fan && p.Leds.Length == DeviceDrawing.QlLeds && i - p.Leds[0] is (>= 4 and < 10) or >= 22;
    // klavyede ışık tuşların arasına ve kenarına da yayılır
    bool Wide(ImagePart p, int i) => p.Fan ? Behind(p, i) || p.Leds.Length != DeviceDrawing.QlLeds : _geo.Device.LedShapes[i].IsKey || p.Back && !p.Cut;

    (Geometry Wide, Geometry Near) Pads(ImagePart p, int i)
    {
        if (_pads.TryGetValue(i, out var kept)) return kept;
        bool key = _geo.Device.LedShapes[i].IsKey;
        return _pads[i] = (Wide(p, i) ? Grow(i, p.Fan ? 9 : 3) : Geometry.Empty, Behind(p, i) ? Geometry.Empty : Grow(i, p.Fan ? 1.3 : key ? .75 : 1.2));
    }
}
