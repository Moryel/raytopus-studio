using System.Windows.Controls;
using System.Windows.Media;

namespace RaytopusStudio.Imza;

// App.xaml'deki renklerin kopyası, ikisi birlikte değişmeli
public static class ImzaColors
{
    public static readonly Color Ink = Color.FromRgb(0x1C, 0x1D, 0x21);      // Panel
    public static readonly Color Ink2 = Color.FromRgb(0x16, 0x17, 0x1A);     // Bg
    public static readonly Color Cream = Color.FromRgb(0xE9, 0xEA, 0xED);    // Text
    public static readonly Color Cream2 = Color.FromRgb(0xA0, 0xA4, 0xAE);   // Muted
    public static readonly Color Cream3 = Color.FromRgb(0x8A, 0x8F, 0x99);   // Hint
    public static readonly Color Line = Color.FromRgb(0x2A, 0x2C, 0x32);
    public static readonly Color Accent = Color.FromRgb(0x4C, 0x9B, 0xE8);
    public static readonly Color Ok = Color.FromRgb(0x5C, 0xC9, 0x8A);
    public static readonly Color Warn = Color.FromRgb(0xE3, 0xB3, 0x41);
    public static readonly Color Err = Color.FromRgb(0xE5, 0x67, 0x5A);

    public static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Round(Math.Clamp(a, 0, 1) * 255), c.R, c.G, c.B);
}

public static class ImzaText
{
    public static void SetBar(TextBlock tb, double percent, int width, string? suffix = null)
    {
        tb.Text = suffix ?? Percent(percent);
        tb.FontSize = 12;
        tb.Foreground = ImzaColors.Brush(ImzaColors.Cream2);
    }
}
