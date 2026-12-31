using System.Buffers;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RaytopusStudio.Core.Maps;
using RaytopusStudio.Imza;

namespace RaytopusStudio;

// LED'in boyadığı yer, çizgiler LED'in ortasına göre
public readonly record struct Glow(int Led, Point[][] Lines, Vector At);

// LED renkleri küçük bir resme yazılır, şekilleri o boyar; her LED'in fırçası ayrıyken WPF her karede bütün şekilleri yeniden ölçüyordu
public sealed class LightMap
{
    public const int Ground = 1, First = 2;
    const int Rim = 2, MaxPixels = 250_000;

    readonly Rect _area;
    readonly double _scale;
    readonly int _width, _height;
    readonly ushort[] _spots;
    WriteableBitmap? _image;

    // scale: birim başına nokta
    public LightMap(Rect area, double scale)
    {
        _scale = Math.Min(scale, Math.Sqrt(MaxPixels / Math.Max(1, area.Width * area.Height)));
        area.Inflate(Rim / _scale, Rim / _scale);
        (_width, _height) = ((int)Math.Ceiling(area.Width * _scale), (int)Math.Ceiling(area.Height * _scale));
        _area = new Rect(area.X, area.Y, _width / _scale, _height / _scale);
        _spots = new ushort[_width * _height];
    }

    // ortası çizgiyi geçen ilk nokta
    int Column(double x) => (int)Math.Ceiling((x - _area.X) * _scale - .5);
    int Row(double y) => (int)Math.Ceiling((y - _area.Y) * _scale - .5);

    (int Left, int Top, int Right, int Bottom) Spots(Rect box) =>
        (Math.Max(0, Column(box.Left) - 1), Math.Max(0, Row(box.Top) - 1), Math.Min(_width, Column(box.Right) + 1), Math.Min(_height, Row(box.Bottom) + 1));

    public void Fill(Rect box, int value)
    {
        var (left, top, right, bottom) = Spots(box);
        for (int r = top; r < bottom; r++) Array.Fill(_spots, (ushort)value, r * _width + left, right - left);
    }

    // sonra gelen öncekinin üstüne yazar
    public void Paint(Glow g, Rect box)
    {
        var (left, top, right, bottom) = Spots(box);
        top = Math.Max(top, Row(g.Lines.Min(l => l.Min(p => p.Y)) + g.At.Y));
        bottom = Math.Min(bottom, Row(g.Lines.Max(l => l.Max(p => p.Y)) + g.At.Y));
        var cuts = new List<(double X, int Turn)>();
        for (int r = top; r < bottom; r++)
        {
            double y = _area.Y + (r + .5) / _scale - g.At.Y;
            cuts.Clear();
            foreach (var line in g.Lines)
                for (int i = 0, j = line.Length - 1; i < line.Length; j = i++)
                {
                    var (a, b) = (line[j], line[i]);
                    if (a.Y <= y != b.Y <= y) cuts.Add((a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y) + g.At.X, b.Y > a.Y ? 1 : -1));
                }
            cuts.Sort((a, b) => a.X.CompareTo(b.X));
            for (int k = 0, turn = 0; k + 1 < cuts.Count; k++)
            {
                turn += cuts[k].Turn;
                int from = Math.Max(left, Column(cuts[k].X)), to = Math.Min(right, Column(cuts[k + 1].X));
                if (turn != 0 && to > from) Array.Fill(_spots, (ushort)(g.Led + First), r * _width + from, to - from);
            }
        }
    }

    public bool Has(int led) => Array.IndexOf(_spots, (ushort)(led + First)) >= 0;

    // live: renkleri sonra değişecek
    public Brush Brush(int[] colors, bool live)
    {
        BitmapSource image;
        if (live)
        {
            image = _image = new WriteableBitmap(_width, _height, 96, 96, PixelFormats.Pbgra32, null);
            Show(colors);
        }
        else image = BitmapSource.Create(_width, _height, 96, 96, PixelFormats.Pbgra32, null, Array.ConvertAll(_spots, s => colors[s]), _width * 4);
        var brush = new ImageBrush(image) { Viewport = _area, ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        if (!live) brush.Freeze();
        return brush;
    }

    public void Show(int[] colors)
    {
        var px = ArrayPool<int>.Shared.Rent(_spots.Length);
        for (int i = 0; i < _spots.Length; i++) px[i] = colors[_spots[i]];
        _image?.WritePixels(new Int32Rect(0, 0, _width, _height), px, _width * 4, 0);
        ArrayPool<int>.Shared.Return(px);
    }
}

// ürünün katmanları alttan üste; tek numaralılar ışık, renk değişince yalnızca onlar yenilenir. Ürünün bütün görünümleri bunu paylaşır
public sealed class ProductArt
{
    static readonly Color DarkColor = Color.FromRgb(0x24, 0x26, 0x2A);
    static readonly Brush Dark = ImzaColors.Brush(DarkColor);

    readonly bool _live;
    readonly int[] _colors;
    readonly List<LightMap> _lights = new();
    readonly List<DrawingGroup> _layers = new();
    readonly List<(int Layer, Rect Area)> _placed = new();
    readonly SortedDictionary<int, List<(Geometry Shape, Glow[] Glows, bool Ground, double Scale)>> _glows = new();

    public ArtGeometry Geometry { get; }
    public ProductImages? Images { get; }
    public IReadOnlyList<DrawingGroup> Layers => _layers;
    public IReadOnlyList<LightMap> Lights => _lights;

    // still: ışığı değişmeyen resim, listeler için
    public ProductArt(ArtGeometry geometry, Color? still = null)
    {
        Geometry = geometry;
        Images = ProductImages.For(geometry);
        _live = still == null;
        _colors = new int[geometry.Leds.Length + LightMap.First];
        Array.Fill(_colors, Argb(still ?? Colors.Black));
        (_colors[0], _colors[LightMap.Ground]) = (0, Argb(DarkColor));
        Build();
    }

    public static int Argb(Color c) => 0xFF << 24 | c.R << 16 | c.G << 8 | c.B;

    public void Show(ReadOnlySpan<int> colors)
    {
        if (colors.SequenceEqual(_colors.AsSpan(LightMap.First))) return;
        colors.CopyTo(_colors.AsSpan(LightMap.First));
        foreach (var l in _lights) l.Show(_colors);
    }

    public void Build()
    {
        _layers.Clear();
        _lights.Clear();
        _placed.Clear();
        _glows.Clear();
        foreach (var p in Images?.Parts ?? Array.Empty<ImagePart>())
        {
            var clip = p.Clip.Bounds;
            if (p.Leds.Length > 0) Light(p.Clip, Images!.Glows(p).ToArray(), p.Back, .5);
            else if (p.Back || p.Fan) Still(clip, new GeometryDrawing(Dark, null, p.Clip));
            var image = new ImageDrawing(p.Image, p.Area);
            Still(p.Cut ? clip : p.Area, p.Cut ? new DrawingGroup { ClipGeometry = p.Clip, Children = { image } } : image);
        }
        Flat((Images?.DrawnLeds ?? Enumerable.Range(0, Geometry.Leds.Length)).Where(i => Geometry.Leds[i] != null).ToArray());
        foreach (var (at, all) in _glows)
        {
            var area = Rect.Empty;
            foreach (var x in all) area.Union(x.Shape.Bounds);
            var map = new LightMap(area, all.Max(x => x.Scale) * (_live ? 2 : 1));
            foreach (var x in all)
            {
                if (x.Ground) map.Fill(x.Shape.Bounds, LightMap.Ground);
                foreach (var g in x.Glows) map.Paint(g, x.Shape.Bounds);
            }
            var brush = map.Brush(_colors, _live);
            foreach (var x in all) _layers[at].Children.Add(new GeometryDrawing(brush, null, x.Shape));
            if (_live) _lights.Add(map);
        }
        for (int i = 0; i < _layers.Count; i++)
        {
            bool light = _glows.ContainsKey(i);
            if (!light) RenderOptions.SetBitmapScalingMode(_layers[i], BitmapScalingMode.HighQuality);
            if (!light || !_live) _layers[i].Freeze();
        }
    }

    // resmi olmayan LED'ler: çerçeve, ışık, üstünde cam ya da tuşun yüzü
    void Flat(int[] leds)
    {
        if (leds.Length == 0) return;
        var area = Rect.Empty;
        foreach (int i in leds) area.Union(Geometry.Bounds[i]);
        if (Images != null) foreach (int i in leds) Still(area, new GeometryDrawing(DeviceArt.Bezel.Brush, DeviceArt.Bezel, Geometry.Leds[i]));
        var exact = leds.Select(i => Geometry.Grow(i, 0)).ToArray();
        Light(ArtGeometry.Outline(exact), leds.Select(i => Geometry.Grow(i, 1.2)).Concat(exact).ToArray(), ground: false, 1);
        foreach (int i in leds)
        {
            if (Images != null) Still(area, new GeometryDrawing(DeviceArt.Lens, null, Geometry.Leds[i]));
            if (Geometry.Caps[i] is { } cap) Still(area, new GeometryDrawing(DeviceArt.CapFill, null, cap));
        }
    }

    // altında kaldığı ya da üstüne geldiği parçaların sırası bozulmaz
    int Place(Rect area, int kind)
    {
        int at = 0;
        foreach (var (layer, other) in _placed)
        {
            var both = Rect.Intersect(area, other);
            if (!both.IsEmpty && both.Width > .5 && both.Height > .5) at = Math.Max(at, layer);
        }
        if (at % 2 != kind) at++;
        _placed.Add((at, area));
        while (_layers.Count <= at) _layers.Add(new DrawingGroup());
        return at;
    }

    void Still(Rect area, Drawing d) => _layers[Place(area, 0)].Children.Add(d);

    void Light(Geometry shape, Glow[] glows, bool ground, double scale)
    {
        int at = Place(shape.Bounds, 1);
        if (!_glows.TryGetValue(at, out var all)) _glows[at] = all = new();
        all.Add((shape, glows, ground, scale));
    }
}
