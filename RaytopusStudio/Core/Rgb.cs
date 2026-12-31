namespace RaytopusStudio.Core;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static readonly Rgb Black = new(0, 0, 0);

    public static Rgb FromDoubles(double r, double g, double b) =>
        new(ToByte(r), ToByte(g), ToByte(b));

    static byte ToByte(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);

    public Rgb Scale(double f) => FromDoubles(R * f, G * f, B * f);

    public static Rgb Lerp(Rgb a, Rgb b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return FromDoubles(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);
    }

    // h 0-360, s ve v 0-1
    public static Rgb FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return FromDoubles((r + m) * 255, (g + m) * 255, (b + m) * 255);
    }

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public static bool TryParseHex(string? s, out Rgb color)
    {
        color = Black;
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim().TrimStart('#');
        if (s.Length != 6 || !uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var v)) return false;
        color = new((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }
}
