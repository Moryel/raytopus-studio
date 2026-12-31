using System.Globalization;
using System.Windows;
using System.Windows.Media;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Input;
using RaytopusStudio.Core.Maps;
using RaytopusStudio.Imza;

namespace RaytopusStudio;

public sealed class ArtGeometry
{
    // 19,05 mm
    public const double Cell = 16;

    readonly Geometry?[] _shapes, _capShapes;

    public RgbDevice Device { get; }
    public double Width => Device.Width * Cell;
    public double Height => Device.Height * Cell;
    public Geometry?[] Leds { get; }
    public Geometry?[] Caps { get; }
    public Rect[] Bounds { get; }
    public IReadOnlyList<(Geometry Shape, PartStyle Style)> Parts { get; }

    public ArtGeometry(RgbDevice d)
    {
        Device = d;
        int n = d.ColorCount;
        _shapes = new Geometry?[n];
        _capShapes = new Geometry?[n];
        Leds = new Geometry?[n];
        Caps = new Geometry?[n];
        Bounds = new Rect[n];
        for (int i = 0; i < n; i++)
        {
            _shapes[i] = Build(d.LedShapes[i]);
            if (d.LedShapes[i].IsKey && _shapes[i] is { } key) _capShapes[i] = Inset(key, d.LedShapes[i], CapInset);
            Move(i);
        }
        Parts = d.Outline.Select(o => (Build(o), o.Style)).ToList();
    }

    static Geometry? Build(LedShape s)
    {
        switch (s.Form)
        {
            case LedForm.Rect: return new RectangleGeometry(new Rect(-s.W / 2, -s.H / 2, s.W, s.H), s.Radius, s.Radius);
            case LedForm.Ellipse: return new EllipseGeometry(new Point(0, 0), s.W / 2, s.H / 2);
            case LedForm.Path: return Geometry.Parse(s.Path!);
            case LedForm.Stroke:
                var pen = new Pen(Brushes.Black, s.W) { LineJoin = PenLineJoin.Round };
                return Geometry.Parse(s.Path!).GetWidenedPathGeometry(pen, .004, ToleranceType.Absolute);
            default: return null;
        }
    }

    const double CapInset = .068;

    static Geometry Inset(Geometry g, LedShape s, double by) => s.Form == LedForm.Rect
        ? new RectangleGeometry(new Rect(-s.W / 2 + by, -s.H / 2 + by, s.W - 2 * by, s.H - 2 * by), Math.Max(.03, s.Radius - by / 2), Math.Max(.03, s.Radius - by / 2))
        : Geometry.Combine(g, g.GetWidenedPathGeometry(new Pen(Brushes.Black, 2 * by) { LineJoin = PenLineJoin.Round }, .002, ToleranceType.Absolute), GeometryCombineMode.Exclude, null, .002, ToleranceType.Absolute);

    static Geometry Build(OutlinePart o)
    {
        Geometry g = o.Kind switch
        {
            OutlineKind.Path => Geometry.Parse(o.Path!).Clone(),
            OutlineKind.Circle => new EllipseGeometry(new Rect(o.X, o.Y, o.W, o.H)),
            _ => new RectangleGeometry(new Rect(o.X, o.Y, o.W, o.H), o.Radius, o.Radius),
        };
        g.Transform = new ScaleTransform(Cell, Cell);
        g.Freeze();
        return g;
    }

    public void Move(int i)
    {
        var (x, y) = Device.LocalPoints[i];
        Geometry? Placed(Geometry? shape)
        {
            if (shape == null) return null;
            var g = shape.Clone();
            g.Transform = new MatrixTransform(Cell, 0, 0, Cell, x * Cell, y * Cell);
            g.Freeze();
            return g;
        }
        Leds[i] = Placed(_shapes[i]);
        Caps[i] = Placed(_capShapes[i]);
        Bounds[i] = Leds[i]?.Bounds ?? Rect.Empty;
    }

    // LED yoksa -1
    public int HitLed(Point p, double slack)
    {
        int near = -1;
        double best = double.MaxValue;
        Pen? edge = null;
        for (int i = 0; i < Leds.Length; i++)
        {
            if (Leds[i] is not { } g) continue;
            var b = Bounds[i];
            b.Inflate(slack, slack);
            if (!b.Contains(p)) continue;
            if (g.FillContains(p)) return i;
            if (!g.StrokeContains(edge ??= new Pen(Brushes.Black, slack * 2), p)) continue;
            double d = (new Point(Device.LocalPoints[i].X * Cell, Device.LocalPoints[i].Y * Cell) - p).LengthSquared;
            if (d < best) { best = d; near = i; }
        }
        return near;
    }

    public IEnumerable<int> LedsIn(Rect area)
    {
        var box = new RectangleGeometry(area);
        for (int i = 0; i < Leds.Length; i++)
            if (Leds[i] is { } g && Bounds[i].IntersectsWith(area) && (area.Contains(Bounds[i]) || g.FillContainsWithDetail(box) is not (IntersectionDetail.Empty or IntersectionDetail.NotCalculated)))
                yield return i;
    }

    static readonly Dictionary<(LedShape, double), Point[][]> _grown = new();

    // mm kadar büyütülmüş LED. Hesap pahalı, LED'lerin çoğu aynı şekilde: bir kez yapılır
    public Glow Grow(int i, double mm)
    {
        var at = Device.LocalPoints[i];
        var shape = Device.LedShapes[i];
        if (!_grown.TryGetValue((shape, mm), out var lines))
        {
            var g = _shapes[i]!.Clone();
            g.Transform = new ScaleTransform(Cell, Cell);
            double by = mm * Cell / DeviceShapes.CellMm;
            if (shape is { IsKey: true, Form: LedForm.Rect } && mm > 0) g = new RectangleGeometry(Rect.Inflate(g.Bounds, by, by));
            else if (mm > 0) g = Geometry.Combine(g, g.GetWidenedPathGeometry(new Pen(Brushes.Black, 2 * by) { LineJoin = PenLineJoin.Round }, .03, ToleranceType.Absolute), GeometryCombineMode.Union, null, .03, ToleranceType.Absolute);
            else g = g.GetOutlinedPathGeometry(.01, ToleranceType.Absolute);
            lines = g.GetFlattenedPathGeometry(mm > 0 ? .03 : .01, ToleranceType.Absolute).Figures
                .Select(f => f.Segments.SelectMany(s => s is PolyLineSegment p ? p.Points : Enumerable.Repeat(((LineSegment)s).Point, 1)).Prepend(f.StartPoint).ToArray()).ToArray();
            if (_grown.Count >= 2048) _grown.Clear();
            _grown[(shape, mm)] = lines;
        }
        return new(i, lines, new Vector(at.X * Cell, at.Y * Cell));
    }

    public static Geometry Outline(IEnumerable<Glow> glows)
    {
        var g = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var dc = g.Open())
            foreach (var x in glows)
                foreach (var line in x.Lines)
                {
                    dc.BeginFigure(line[0] + x.At, true, true);
                    dc.PolyLineTo(line.Skip(1).Select(p => p + x.At).ToList(), false, false);
                }
        g.Freeze();
        return g;
    }

    public bool HitBody(Point p) => Parts.Any(x => x.Style != PartStyle.Detail && x.Shape.FillContains(p));
}

public enum LedMark : byte { None, Target, Selected }

public sealed class DeviceArt : FrameworkElement
{
    readonly ArtGeometry _geo;
    readonly ProductArt _art;
    readonly VisualCollection _layers;
    readonly DrawingVisual _body = new(), _light = new(), _caps = new(), _marks = new(), _hoverMark = new();
    DrawingVisual? _screen;
    string _screenText = "";
    readonly double _line;
    LedMark[] _marked;
    bool _whole;
    int _hover = -1;
    readonly ProductImages? _images;

    public DeviceArt(ProductArt art, double fit = 0)
    {
        _art = art;
        _geo = art.Geometry;
        _line = fit > _geo.Height ? _geo.Height / fit : 1;
        _marked = new LedMark[_geo.Leds.Length];
        _layers = new VisualCollection(this) { _body, _light, _marks, _hoverMark };
        _images = art.Images;
        Zoom = 1;
        DrawBody();
        DrawLight();
        if (_images?.Caps != null) _layers.Insert(_layers.IndexOf(_light) + 1, _caps);
    }

    protected override int VisualChildrenCount => _layers.Count;
    protected override Visual GetVisualChild(int index) => _layers[index];
    protected override Size MeasureOverride(Size available) => new(_geo.Width, _geo.Height);

    static Brush Shade(byte r1, byte g1, byte b1, byte r2, byte g2, byte b2)
    {
        var b = new LinearGradientBrush(Color.FromRgb(r1, g1, b1), Color.FromRgb(r2, g2, b2), 90);
        b.Freeze();
        return b;
    }

    static Pen Line(byte r, byte g, byte b, double width)
    {
        var p = new Pen(ImzaColors.Brush(Color.FromRgb(r, g, b)), width) { LineJoin = PenLineJoin.Round };
        p.Freeze();
        return p;
    }

    static readonly (Brush? Fill, Pen Edge)[] Styles =
    {
        (Shade(0x2D, 0x2F, 0x35, 0x22, 0x24, 0x28), Line(0x4B, 0x4F, 0x59, 1.1)),  // Body
        (Shade(0x35, 0x38, 0x3F, 0x2A, 0x2C, 0x32), Line(0x45, 0x49, 0x53, .8)),   // Panel
        (Shade(0x15, 0x16, 0x19, 0x18, 0x19, 0x1C), Line(0x33, 0x36, 0x3D, .8)),   // Recess
        (Shade(0x43, 0x47, 0x50, 0x33, 0x36, 0x3D), Line(0x5A, 0x5F, 0x6B, .8)),   // Metal
        (null, Line(0x44, 0x48, 0x52, .9)),                                        // Detail
        (Shade(0x0B, 0x0C, 0x0E, 0x10, 0x11, 0x14), Line(0x2C, 0x2F, 0x36, .8)),   // Screen
    };

    void DrawBody()
    {
        using var dc = _body.RenderOpen();
        foreach (var (shape, style) in _images?.Drawn ?? _geo.Parts)
        {
            var (fill, edge) = Styles[(int)style];
            if (_line < 1)
            {
                edge = new Pen(edge.Brush, edge.Thickness * _line) { LineJoin = PenLineJoin.Round };
                edge.Freeze();
            }
            dc.DrawGeometry(fill, edge, shape);
        }
    }

    public string ScreenText
    {
        get => _screenText;
        set
        {
            if (value == _screenText) return;
            _screenText = value;
            if (_geo.Parts.LastOrDefault(p => p.Style == PartStyle.Screen).Shape is not { } screen) return;
            if (_screen == null) _layers.Insert(_images == null ? 1 : 2, _screen = new DrawingVisual());
            var b = screen.Bounds;
            using var dc = _screen.RenderOpen();
            if (value.Length == 0) return;
            double size = Math.Min(b.Width, b.Height) * .42;
            var text = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, CapFace, size, CapText, 1);
            if (text.Width > b.Width * .8) text.SetFontSize(size * b.Width * .8 / text.Width);
            dc.DrawText(text, new Point(b.X + (b.Width - text.Width) / 2, b.Y + (b.Height - text.Height) / 2));
        }
    }

    internal static readonly Brush CapFill = ImzaColors.Brush(Color.FromArgb(0x80, 0x22, 0x24, 0x29));
    static readonly Brush CapText = ImzaColors.Brush(Color.FromArgb(0xE6, 0xF2, 0xF3, 0xF5));
    static readonly Brush CapPrint = ImzaColors.Brush(Color.FromArgb(0xD9, 0xC4, 0xC7, 0xCC));
    static readonly Brush CapDark = ImzaColors.Brush(Color.FromRgb(0x26, 0x28, 0x2B));
    internal static readonly Pen Bezel = Line(0x0C, 0x0D, 0x0F, 1.6);
    internal static readonly Brush Lens = Glass();
    static readonly Typeface CapFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    static readonly Dictionary<string, Geometry> Signs = new()
    {
        [KeyLegends.Up] = Sign("M0,3 V-3 M-2.4,-.6 L0,-3 L2.4,-.6"),
        [KeyLegends.Down] = Sign("M0,-3 V3 M-2.4,.6 L0,3 L2.4,.6"),
        [KeyLegends.Left] = Sign("M3,0 H-3 M-.6,-2.4 L-3,0 L-.6,2.4"),
        [KeyLegends.Right] = Sign("M-3,0 H3 M.6,-2.4 L3,0 L.6,2.4"),
        [KeyLegends.Back] = Sign("M5,0 H-5 M-2.6,-2.4 L-5,0 L-2.6,2.4"),
        [KeyLegends.Enter] = Sign("M3.4,-3 V1 H-3.4 M-1,-1.4 L-3.4,1 L-1,3.4"),
        [KeyLegends.Menu] = Sign("M-2.6,-2.4 H2.6 M-2.6,0 H2.6 M-2.6,2.4 H2.6"),
        [KeyLegends.Play] = Sign("M-3.6,-2.5 L.2,0 L-3.6,2.5 Z M2,-2.5 V2.5 M3.8,-2.5 V2.5"),
        [KeyLegends.Next] = Sign("M-2.8,-2.5 L1.2,0 L-2.8,2.5 Z M2.8,-2.5 V2.5"),
        [KeyLegends.Previous] = Sign("M2.8,-2.5 L-1.2,0 L2.8,2.5 Z M-2.8,-2.5 V2.5"),
        [KeyLegends.Stop] = Sign("M-2.2,-2.2 H2.2 V2.2 H-2.2 Z"),
        [KeyLegends.Mute] = Sign("M-4.4,-1.1 H-2.9 L-.7,-2.8 V2.8 L-2.9,1.1 H-4.4 Z M1.6,-1.4 L4.4,1.4 M4.4,-1.4 L1.6,1.4"),
        [KeyLegends.Quieter] = Sign("M-4.4,-1.1 H-2.9 L-.7,-2.8 V2.8 L-2.9,1.1 H-4.4 Z M1.6,0 H4.4"),
        [KeyLegends.Louder] = Sign("M-4.4,-1.1 H-2.9 L-.7,-2.8 V2.8 L-2.9,1.1 H-4.4 Z M1.6,0 H4.4 M3,-1.4 V1.4"),
    };

    static Brush Glass()
    {
        var b = new LinearGradientBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x30, 0, 0, 0), 90);
        b.Freeze();
        return b;
    }

    static Geometry Sign(string d) { var g = Geometry.Parse(d); g.Freeze(); return g; }

    void DrawLight()
    {
        _light.Children.Clear();
        foreach (var layer in _art.Layers)
        {
            var v = new DrawingVisual();
            using (var dc = v.RenderOpen()) dc.DrawDrawing(layer);
            _light.Children.Add(v);
        }
        if (_images == null || _images.Caps != null) DrawCaps();
    }

    void DrawCaps()
    {
        using var dc = _caps.RenderOpen();
        if (_images?.Caps is { } caps) { foreach (var c in caps) DrawCap(dc, c); return; }
        var d = _geo.Device;
        for (int i = 0; i < _geo.Leds.Length && i < d.LedNames.Length; i++)
            if (_geo.Leds[i] != null && d.LedShapes[i].IsKey) DrawCap(dc, new(d.LedNames[i], d.LocalPoints[i].X, d.LocalPoints[i].Y, d.LedShapes[i].W, d.LedShapes[i].Form == LedForm.Path, false));
    }

    void DrawCap(DrawingContext dc, KeyCap c)
    {
        if (c.Name.Length == 0 || KeyLegends.Cap(c.Name) is not { Length: > 0 } cap) return;
        // resimdeki tuşun üst yüzü daha küçük ve biraz yukarıda
        var (ink, scale, up) = _images == null ? (CapText, 1.0, 0.0) : (c.Dark ? CapDark : CapPrint, .78, .8);
        double x = c.X * ArtGeometry.Cell + (c.IsoEnter ? ArtGeometry.Cell / 8 : 0), y = c.Y * ArtGeometry.Cell - up;
        if (Signs.TryGetValue(cap, out var g))
        {
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, x, y));
            dc.DrawGeometry(null, new Pen(ink, .95) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, g);
            dc.Pop();
            return;
        }
        double room = c.W * ArtGeometry.Cell - 3 - 4 * up, size = (cap.Length == 1 ? 7.2 : 5.4) * scale;
        var text = new FormattedText(cap, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, CapFace, size, ink, 1);
        if (text.Width > room) text.SetFontSize(size * room / text.Width);
        dc.DrawText(text, new Point(x - text.Width / 2, y - text.Height / 2));
    }

    public bool ShowCaps
    {
        get => _layers.Contains(_caps);
        set
        {
            if (value == ShowCaps || _images != null) return;
            if (value) _layers.Insert(_layers.IndexOf(_light) + 1, _caps); else _layers.Remove(_caps);
        }
    }

    public void LedMoved(int i)
    {
        _geo.Move(i);
        _art.Build();
        DrawLight();
        DrawMarks();
    }

    Pen _selectedPen = null!, _targetPen = null!, _hoverPen = null!, _framePen = null!;
    double _zoom;
    bool _framed;

    public double Zoom
    {
        get => _zoom;
        set
        {
            if (value == _zoom || value <= 0) return;
            _zoom = value;
            _selectedPen = Line(0xF2, 0xF3, 0xF5, 2 / value);
            _targetPen = Line(0x4C, 0x9B, 0xE8, 1.4 / value);
            _hoverPen = Line(0xC9, 0xCC, 0xD3, 1.4 / value);
            _framePen = Line(0x4C, 0x9B, 0xE8, 1.4 / value);
            DrawMarks();
        }
    }

    public bool Framed { get => _framed; set { if (_framed == value) return; _framed = value; DrawMarks(); } }

    public void Mark(LedMark[] marks, bool whole)
    {
        if (whole == _whole && marks.AsSpan().SequenceEqual(_marked)) return;
        (_marked, _whole) = (marks, whole);
        DrawMarks();
    }

    void DrawMarks()
    {
        using (var dc = _marks.RenderOpen())
        {
            if (_framed)
            {
                double gap = 6 / _zoom;
                dc.DrawRoundedRectangle(null, _framePen, new Rect(-gap, -gap, _geo.Width + 2 * gap, _geo.Height + 2 * gap), gap, gap);
            }
            if (_whole)
            {
                var style = _geo.Parts.Any(p => p.Style == PartStyle.Body) ? PartStyle.Body : PartStyle.Metal;
                foreach (var p in _geo.Parts) if (p.Style == style) dc.DrawGeometry(null, _targetPen, p.Shape);
            }
            foreach (var kind in new[] { LedMark.Target, LedMark.Selected })
                for (int i = 0; i < _marked.Length; i++)
                    if (_marked[i] == kind && _geo.Leds[i] is { } g) dc.DrawGeometry(null, kind == LedMark.Selected ? _selectedPen : _targetPen, g);
        }
        DrawHover();
    }

    // -1: yok
    public int Hover { get => _hover; set { if (_hover == value) return; _hover = value; DrawHover(); } }

    void DrawHover()
    {
        using var dc = _hoverMark.RenderOpen();
        if (_hover >= 0 && _hover < _marked.Length && _marked[_hover] != LedMark.Selected && _geo.Leds[_hover] is { } g) dc.DrawGeometry(null, _hoverPen, g);
    }
}
