using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RaytopusStudio.Core.Maps;

namespace RaytopusStudio;

// klavyenin parçalarından dizilimine göre tek resim çıkarır
static class KeyboardImage
{
    public const int Cell = 80, Margin = 42;
    const int Halo = 17, Rim = 6, BoxCorner = 92, TrayCorner = 210, RestCorner = 126, Whole = 9999;

    // hücre biriminde: boyut, komşularıyla çizilmiş yeri, tek başına çizilmiş yeri
    static readonly (double W, double H, bool Iso, double X, double Y, double AloneX, double AloneY)[] Tiles =
    {
        (1, 1, false, 1, 1, .5, 7.5), (1.25, 1, false, 2, 1, 2, 7.5), (1.5, 1, false, 3.25, 1, 3.75, 7.5), (1.75, 1, false, 4.75, 1, 5.75, 7.5),
        (2, 1, false, 1, 2, 8, 7.5), (2.25, 1, false, 3, 2, .5, 9), (2.75, 1, false, 5.25, 2, 3.25, 9), (6.25, 1, false, 2, 3, .5, 10.5),
        (1.5, 2, true, 3, 4, 7.25, 9.5), (1, 2, false, 5.5, 4, 9.5, 9.5),
    };

    static readonly Dictionary<string, WeakReference<BitmapSource>> _made = new();

    sealed record Sheet(uint[] Px, int W, int H);

    enum Mix { Replace, Over, Brighter, Darker }

    public static BitmapSource? Make(KeyboardForm f, Func<string, BitmapSource?> load)
    {
        string id = FormattableString.Invariant($"{f.Look}|{f.Width:0.###}|{f.Height:0.###}|{f.Rest:0.###}|") + string.Join(";", f.Trays.Concat(f.Parts.Select(p => (p.X, p.Y, p.W, p.H)))) + "|"
            + string.Join(";", f.Keys.Select(k => FormattableString.Invariant($"{k.X:0.###},{k.Y:0.###},{k.W:0.##},{k.H:0.##},{k.IsoEnter}")));
        if (_made.TryGetValue(id, out var made) && made.TryGetTarget(out var kept)) return kept;

        string look = f.Look switch { KeyboardLook.Light => "-beyaz", KeyboardLook.Slim => "-ince", _ => "" }, second = f.Look switch { KeyboardLook.Light => "-orta", KeyboardLook.TwoTone => "-gri", _ => look };
        int W = Px(f.Width) + 2 * Margin, H = Px(f.Height + f.Rest) + 2 * Margin;
        if (W > 6000 || H > 6000 || Read(load("genel-kutu" + look)) is not { } box || Read(load("genel-tuslar" + look)) is not { } caps) return null;
        var others = second == look ? caps : Read(load("genel-tuslar" + second)) ?? caps;
        var to = new uint[W * H];
        if (f.Rest > 0 && Read(load("genel-bilek")) is { } rest) Slice(to, W, new(0, H - rest.H, W, rest.H), rest, new(0, 0, rest.W, rest.H), RestCorner, Mix.Over);
        Slice(to, W, new(0, 0, W, Px(f.Height) + 2 * Margin), box, new(0, 0, box.W, box.H), BoxCorner, Mix.Over);
        if (f.Trays.Count > 0 && Read(load(f.Look == KeyboardLook.Light ? "genel-tabla-beyaz" : "genel-tabla")) is { } plate)
            foreach (var (x, y, w, h) in f.Trays)
                Slice(to, W, new(Px(x), Px(y), Px(w) + 2 * Margin, Px(h) + 2 * Margin), plate, new(0, 0, plate.W, plate.H), TrayCorner, (x, y, w, h) == f.Trays[0] ? Mix.Replace : Mix.Darker, trim: Margin - Rim);

        // ters L Enter'ın köşesine komşu tuş taşar, o yüzden önce çizilir
        var order = f.Keys.OrderByDescending(k => k.IsoEnter).Select(k => (Key: k, Tile: Tile(k), Sheet: Accent(k) ? others : caps)).ToList();
        if (f.Trays.Count > 0 || f.Look == KeyboardLook.Slim)
            foreach (var (k, t, sheet) in order)
                Slice(to, W, new(Margin + Px(k.X) - Halo, Margin + Px(k.Y) - Halo, Px(k.W) + 2 * Halo, Px(k.H) + 2 * Halo), sheet,
                    new(Margin + Px(t.AloneX) - Halo, Margin + Px(t.AloneY) - Halo, Px(t.W) + 2 * Halo, Px(t.H) + 2 * Halo), 40 + Halo, f.Look == KeyboardLook.Slim ? Mix.Darker : Mix.Brighter, only: Tray(f, k));
        foreach (var (k, t, sheet) in order)
            Slice(to, W, new(Margin + Px(k.X), Margin + Px(k.Y), Px(k.W), Px(k.H)), sheet, new(Margin + Px(t.X), Margin + Px(t.Y), Px(t.W), Px(t.H)), 40, Mix.Replace);
        foreach (var p in f.Parts)
            if (Read(load(p.File)) is { } part) Slice(to, W, new(Px(p.X), Px(p.Y), part.W, part.H), part, new(0, 0, part.W, part.H), Whole, Mix.Over);

        var image = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, to, W * 4);
        image.Freeze();
        foreach (string dead in _made.Where(m => !m.Value.TryGetTarget(out _)).Select(m => m.Key).ToList()) _made.Remove(dead);
        _made[id] = new(image);
        return image;
    }

    // harf, rakam, F tuşu ve boşluk olmayanlar
    static bool Accent(KeySlot k) => k.Names[0] is { Length: > 1 } n && n != "Space" && !(n[0] == 'F' && char.IsDigit(n[1])) && !(n.StartsWith("Number Pad", StringComparison.Ordinal) && char.IsDigit(n[^1])) && !KeyboardPlan.LayoutOnly.Contains(n);

    public static bool DarkInk(KeyboardForm f, KeySlot k) => f.Look == KeyboardLook.Light && !Accent(k);

    static int Px(double cells) => (int)Math.Round(cells * Cell);

    // tuşun çevresine yayılan ışık tepsinin dışına taşmaz
    static Int32Rect? Tray(KeyboardForm f, KeySlot k)
    {
        foreach (var (x, y, w, h) in f.Trays) if (k.Cx > x && k.Cx < x + w && k.Cy > y && k.Cy < y + h) return new(Margin + Px(x), Margin + Px(y), Px(w), Px(h));
        return null;
    }

    static (double W, double H, bool Iso, double X, double Y, double AloneX, double AloneY) Tile(KeySlot k) =>
        k.IsoEnter ? Tiles[8] : k.H > 1.5 ? Tiles[9] : Tiles.Take(8).Where(t => t.W <= k.W + .01).DefaultIfEmpty(Tiles[0]).MaxBy(t => t.W);

    static Sheet? Read(BitmapSource? b)
    {
        if (b == null) return null;
        var c = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
        var px = new uint[c.PixelWidth * c.PixelHeight];
        c.CopyPixels(px, c.PixelWidth * 4, 0);
        return new(px, c.PixelWidth, c.PixelHeight);
    }

    // köşeler olduğu gibi kalır, ortası ileri geri tekrarlanır
    static int[] Map(int n, int m, int corner)
    {
        int c = Math.Min(corner, Math.Min(n, m) / 2), mid = Math.Max(1, m - 2 * c);
        int From(int i)
        {
            if (i < c) return i;
            int j = (i - c) % (2 * mid);
            return Math.Min(m - 1, c + (j < mid ? j : 2 * mid - 1 - j));
        }
        return Enumerable.Range(0, n).Select(i => i < (n + 1) / 2 ? From(i) : m - 1 - From(n - 1 - i)).ToArray();
    }

    static void Slice(uint[] to, int width, Int32Rect at, Sheet from, Int32Rect part, int corner, Mix mix, int trim = 0, Int32Rect? only = null)
    {
        int[] xs = Map(at.Width, part.Width, corner), ys = Map(at.Height, part.Height, corner);
        int height = to.Length / width;
        for (int y = trim; y < at.Height - trim; y++)
        {
            int ty = at.Y + y, sy = part.Y + ys[y];
            if (ty < 0 || ty >= height || sy < 0 || sy >= from.H || only is { } r && (ty < r.Y || ty >= r.Y + r.Height)) continue;
            for (int x = trim; x < at.Width - trim; x++)
            {
                int tx = at.X + x, sx = part.X + xs[x];
                if (tx < 0 || tx >= width || sx < 0 || sx >= from.W || only is { } c0 && (tx < c0.X || tx >= c0.X + c0.Width)) continue;
                uint c = from.Px[sy * from.W + sx];
                ref uint cell = ref to[ty * width + tx];
                if (mix == Mix.Over) cell = Over(c, cell);
                else if (mix == Mix.Brighter) { if (c >> 24 < cell >> 24) cell = Fade(cell, c, Math.Min(1, ((cell >> 24) - (c >> 24)) / 40.0)); }
                else if (mix == Mix.Replace || c >> 24 < cell >> 24 || c >> 24 == cell >> 24 && Light(c) < Light(cell)) cell = c;
            }
        }
    }

    // ışığın bittiği yerde zemin basamak yapmaz
    static uint Fade(uint from, uint to, double t)
    {
        uint Mixed(int shift) => (uint)Math.Round((from >> shift & 0xFF) * (1 - t) + (to >> shift & 0xFF) * t) << shift;
        return to & 0xFF000000 | Mixed(16) | Mixed(8) | Mixed(0);
    }

    static uint Light(uint c) => (c & 0xFF) + (c >> 8 & 0xFF) + (c >> 16 & 0xFF);

    static uint Over(uint c, uint under)
    {
        uint a = c >> 24, b = (under >> 24) * (255 - a) / 255, sum = a + b;
        if (a == 255 || b == 0) return c;
        uint Mixed(int shift) => ((c >> shift & 0xFF) * a + (under >> shift & 0xFF) * b + sum / 2) / sum << shift;
        return sum << 24 | Mixed(16) | Mixed(8) | Mixed(0);
    }
}
