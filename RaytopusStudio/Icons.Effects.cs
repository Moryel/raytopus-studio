using System.Windows;
using System.Windows.Media;

namespace RaytopusStudio;

// Lit efektin renginde yanar, Dim sönük kalır
public sealed record EffectMark(Geometry Lit, Geometry? Dim = null);

public static partial class Icons
{
    public static readonly int[] MeterRest = { 3, 5, 4, 2 };

    static readonly Dictionary<string, EffectMark> _effects = new()
    {
        ["static"] = new(Fill("M8.8,15.8 C8.8,13.9 5.3,12.9 5.3,9.3 A6.7,6.7 0 0 1 18.7,9.3 C18.7,12.9 15.2,13.9 15.2,15.8 Z"),
            Line("M9.4,18.5 H14.6 M10.9,21.3 H13.1", 1.9)),
        ["gradient"] = new(Grid(4, 4, (c, r) => Dot(4.4 + c * 5.1, 4.3 + r * 5.13, 2.2 - c * .52))),
        ["breathing"] = new(Fill("M8.6,6.4 C6.7,6.4 3,12.9 3,17.6 C3,19.8 4.3,20.7 6,20.4 C8.2,20 10,18.9 10,16.8 V7.9 C10,6.9 9.5,6.4 8.6,6.4 Z " +
                                 "M15.4,6.4 C17.3,6.4 21,12.9 21,17.6 C21,19.8 19.7,20.7 18,20.4 C15.8,20 14,18.9 14,16.8 V7.9 C14,6.9 14.5,6.4 15.4,6.4 Z"),
            Line("M12,3.4 V10.2 M12,10.2 L9.4,12.6 M12,10.2 L14.6,12.6", 1.7)),
        ["spectrum"] = new(Line("M2.8,17.8 A9.2,9.2 0 0 1 21.2,17.8 M6.4,17.8 A5.6,5.6 0 0 1 17.6,17.8 M10,17.8 A2,2 0 0 1 14,17.8", 2.1)),
        ["rainbow-wave"] = new(Fill("M2,19.6 C5.4,18.6 5.9,13.8 8.1,9.8 C10.1,6.2 13.2,4.2 16.6,4.4 C20,4.6 22.3,7.3 22,10.3 C21.8,12.6 20.1,14 18.2,13.9 C16.6,13.8 15.6,12.6 15.8,11.3 " +
                                    "C15.9,10.5 16.4,9.9 17.1,9.7 C14.9,9.4 13.1,10.8 12.8,13.1 C12.4,16.4 15.6,19.4 22,19.6 Z", .5)),
        ["color-wave"] = new(Line("M2.8,9.2 C5.4,3.6 8.6,3.6 12,7.6 C15.4,11.6 18.6,11.6 21.2,6 M2.8,18 C5.4,12.4 8.6,12.4 12,16.4 C15.4,20.4 18.6,20.4 21.2,14.8", 2.6)),
        ["wheel"] = new(Fill("M12.65,2.2 A4.6,4.6 0 0 1 12.65,11.4 Z M21.8,12.65 A4.6,4.6 0 0 1 12.6,12.65 Z M11.35,21.8 A4.6,4.6 0 0 1 11.35,12.6 Z M2.2,11.35 A4.6,4.6 0 0 1 11.4,11.35 Z")),
        ["ripple"] = new(Join(Dot(12, 12, 2.4), Ring(Dot(12, 12, 5.9), 2.1), Ring(Dot(12, 12, 9.8), 1.5))),
        ["scanner"] = new(Box(10.6, 1.8, 2.8, 20.4, 1.4),
            Line("M7.4,4.6 H5.2 A2,2 0 0 0 3.2,6.6 V8.8 M16.6,4.6 H18.8 A2,2 0 0 1 20.8,6.6 V8.8 M20.8,15.2 V17.4 A2,2 0 0 1 18.8,19.4 H16.6 M7.4,19.4 H5.2 A2,2 0 0 1 3.2,17.4 V15.2")),
        ["rain"] = new(Join(Drop(6, 2.2, 1.12), Drop(17.8, 4.8, 1.12), Drop(11.7, 12.6, 1.12))),
        ["starlight"] = new(Join(Fill("M9.9,4.2 L12.13,9.33 L17.7,9.87 L13.51,13.57 L14.72,19.03 L9.9,16.2 L5.08,19.03 L6.29,13.57 L2.1,9.87 L7.67,9.33 Z", 1.1), Dot(19.3, 4.6, 1.8), Dot(20.2, 18.9, 1.3))),
        ["fire"] = new(Fill("M12.6,2.2 C13.2,5.8 19,8.4 19,14.6 A7,7 0 0 1 5,14.6 C5,11.7 6.5,9.9 7.9,8.2 C8.1,9.8 8.8,10.7 9.8,11.1 C9.3,7.6 10.3,4.4 12.6,2.2 Z " +
                            "M12.3,12.6 C12.8,14 14.9,15 14.9,17.3 A2.9,2.9 0 0 1 9.1,17.3 C9.1,15.4 11.3,14.4 12.3,12.6 Z")),
        ["plasma"] = new(Fill("M9.2,5.7 H14.8 L17.6,14 C17.8,14.8 17.6,15.4 17.1,16 L16.6,16.6 H7.4 L6.9,16 C6.4,15.4 6.2,14.8 6.4,14 Z M12.7,6.85 A1.15,1.15 0 1 1 12.69,6.85 Z " +
                              "M10.9,9.65 A1.45,1.45 0 1 1 10.89,9.65 Z M10.6,16.6 C11.4,14.9 11.7,13.3 13.5,13.1 C15.4,13 15.9,15 14.9,16.6 Z"),
            Fill("M10.2,2 H13.8 L14.5,4.2 H9.5 Z M8.2,18.1 H15.8 L17.6,22 H6.4 Z", .5)),
        ["aurora"] = new(Fill("M2.4,8 C5,2.8 8.4,2.4 11.2,4.6 C14,6.8 17.4,6.4 21.6,2 V7.4 C17.6,11.8 13.6,12 10.8,9.8 C8,7.6 5,8 2.4,12.2 Z", .7),
            Fill("M2.2,21 L8,14.6 L11.2,18 L15.2,13.6 L21.8,21 Z", .7)),
        ["reactive"] = new(Box(8.9, 4.6, 6.2, 6.2, 1.5), Grid(3, 1, (c, _) => Ring(Box(2.6 + c * 7.05, 13.5, 4.7, 4.7, 1), 1.6))),
        ["key-ripple"] = new(Join(Box(8.9, 8.9, 6.2, 6.2, 1.6), Ring(Box(5.3, 5.3, 13.4, 13.4, 3.3), 2.1), Ring(Box(1.9, 1.9, 20.2, 20.2, 5.4), 1.5))),
        ["audio-meter"] = new(Meter((c, i) => i < MeterRest[c]), Meter((c, i) => i >= MeterRest[c])),
        ["ambient"] = new(Drop(12, 5.8, .95), Line("M5,3.4 H19 A2.2,2.2 0 0 1 21.2,5.6 V14.4 A2.2,2.2 0 0 1 19,16.6 H5 A2.2,2.2 0 0 1 2.8,14.4 V5.6 A2.2,2.2 0 0 1 5,3.4 Z M8.6,20.6 H15.4")),
        ["screen-mirror"] = new(Grid(4, 2, (c, r) => Dot(4.8 + c * 4.8, 16.9 + r * 4.1, r == 0 ? 1.55 : .95)), Ring(Box(3.2, 2.8, 17.6, 10, 2), 2.1)),
        ["lightning"] = new(Fill("M13.6,8.6 L7.6,16 H11.2 L9.4,22 L16.4,13.8 H12.6 L14.9,8.6 Z"), Line("M6.2,12.6 A4,4 0 0 1 6.6,4.8 A5.6,5.6 0 0 1 17,5.4 A3.7,3.7 0 0 1 18.4,12.4", 2)),
        ["ocean"] = new(Line("M2.6,7 C4.9,4.4 7.1,4.4 9.4,7 C11.7,9.6 13.9,9.6 16.2,7 C17.9,5 19.7,4.5 21.4,5.6 M2.6,13 C4.9,10.4 7.1,10.4 9.4,13 C11.7,15.6 13.9,15.6 16.2,13 C17.9,11 19.7,10.5 21.4,11.6 M2.6,19 C4.9,16.4 7.1,16.4 9.4,19 C11.7,21.6 13.9,21.6 16.2,19 C17.9,17 19.7,16.5 21.4,17.6", 2)),
        ["lava"] = new(Join(Dot(10.4, 9, 2.1), Dot(13.3, 13.6, 2.7)), Line("M9.2,3 H14.8 L18,16.6 H6 Z M8,20.9 H16", 2)),
        ["fireflies"] = new(Join(Dot(6.4, 8, 2.5), Dot(17, 5.4, 1.7), Dot(15.4, 14.6, 3), Dot(6.6, 18, 1.5), Dot(20.6, 20.2, 1.2))),
        ["meteor"] = new(Dot(16.8, 16.8, 3.6), Line("M3.4,3.4 L11.6,11.6 M10.8,3.6 L16.4,9.2 M3.6,10.8 L9.2,16.4", 2)),
        ["fireworks"] = new(Line("M12,8.6 V2.8 M12,15.4 V21.2 M8.6,12 H2.8 M15.4,12 H21.2 M9.6,9.6 L5.5,5.5 M14.4,14.4 L18.5,18.5 M14.4,9.6 L18.5,5.5 M9.6,14.4 L5.5,18.5", 2)),
        ["spiral"] = new(Line("M12.2,12 C12.2,10.6 14.4,10.8 14.4,12.8 C14.4,15.2 9,15.6 8.6,11.8 C8.2,7.6 17.6,6.4 18,13 C18.4,20 5,20.6 4.4,11.8 C4,6.4 9,2.8 14.6,3.4", 2)),
        ["mosaic"] = new(Join(Box(2.8, 2.8, 8.2, 8.2, 1.4), Box(13, 13, 8.2, 8.2, 1.4)), Join(Box(13, 2.8, 8.2, 8.2, 1.4), Box(2.8, 13, 8.2, 8.2, 1.4))),
        ["heartbeat"] = new(Line("M2.4,12.6 H7 L9.4,5.6 L13.6,19 L16,12.6 H21.6", 2.2)),
        ["chase"] = new(Line("M4,5.4 L10,12 L4,18.6 M13,5.4 L19,12 L13,18.6", 2.6)),
        ["radar"] = new(Fill("M12,12 L12,3.4 A8.6,8.6 0 0 1 20.6,12 Z"), Ring(Dot(12, 12, 9.6), 1.8)),
        ["key-cross"] = new(Box(8.9, 8.9, 6.2, 6.2, 1.6), Join(Box(1.8, 10.6, 5, 2.8, 1), Box(17.2, 10.6, 5, 2.8, 1), Box(10.6, 1.8, 2.8, 5, 1), Box(10.6, 17.2, 2.8, 5, 1))),
        ["audio-pulse"] = new(Dot(12, 12, 4), Join(Ring(Dot(12, 12, 7.2), 1.6), Ring(Dot(12, 12, 10.4), 1.4))),
        ["video"] = new(Fill("M10,8.6 L15.8,12 L10,15.4 Z"), Ring(Box(2.8, 4.8, 18.4, 14.4, 2.6), 2.1)),
        ["paint"] = new(Fill("M10.2,13.2 C7.6,12.6 5.3,13.9 4.9,16.5 C4.6,18.6 3.7,19.7 2.4,20.3 C5.2,21.8 9.6,21.6 11.3,18.9 C12.5,17 12,14.5 10.2,13.2 Z"), Line("M20,3.9 L13,11.8", 3.4)),
    };

    public static EffectMark Effect(string id) => _effects.TryGetValue(id, out var m) ? m : _effects["static"];

    static Geometry Kept(Geometry g) { g.Freeze(); return g; }

    static Geometry Fill(string data, double soft = 0)
    {
        var g = Geometry.Parse(data);
        return soft == 0 ? Kept(g) : Kept(Geometry.Combine(g, Line(data, soft), GeometryCombineMode.Union, null, .01, ToleranceType.Absolute));
    }

    static Geometry Line(string data, double width = 2) => Ring(Geometry.Parse(data), width);

    static Geometry Ring(Geometry g, double width)
    {
        var pen = new Pen(Brushes.Black, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        return Kept(g.GetWidenedPathGeometry(pen, .01, ToleranceType.Absolute).GetOutlinedPathGeometry(.01, ToleranceType.Absolute));
    }

    static Geometry Dot(double x, double y, double r) => Kept(new EllipseGeometry(new Point(x, y), r, r));
    static Geometry Box(double x, double y, double w, double h, double r) => Kept(new RectangleGeometry(new Rect(x, y, w, h), r, r));

    static Geometry Drop(double x, double y, double k) =>
        Kept(new PathGeometry(PathGeometry.CreateFromGeometry(Geometry.Parse("M0,0 C.4,1.1 2.7,3.5 2.7,5.2 A2.7,2.7 0 0 1 -2.7,5.2 C-2.7,3.5 -.4,1.1 0,0 Z")).Figures) { Transform = new MatrixTransform(k, 0, 0, k, x, y) });

    static Geometry Join(params Geometry[] parts) => Kept(new GeometryGroup { Children = new GeometryCollection(parts) });
    static Geometry Grid(int columns, int rows, Func<int, int, Geometry> at) => Join((from c in Enumerable.Range(0, columns) from r in Enumerable.Range(0, rows) select at(c, r)).ToArray());
    static Geometry Meter(Func<int, int, bool> take) =>
        Join((from c in Enumerable.Range(0, 4) from i in Enumerable.Range(0, 5) where take(c, i) select Box(3 + c * 4.8, 18.3 - i * 3.5, 3.6, 2.2, .7)).ToArray());

    // menüde tek renk: sönük kısım soluk
    public static FrameworkElement EffectWithText(string id, string text)
    {
        var m = Effect(id);
        var g = new DrawingGroup { Children = { new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))), new GeometryDrawing(Res("Text"), null, m.Lit) } };
        if (m.Dim != null) g.Children.Add(new GeometryDrawing(Res("Hint"), null, m.Dim));
        return new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            Children =
            {
                new System.Windows.Controls.Image { Source = new DrawingImage(g), Width = 18, Height = 18 },
                new System.Windows.Controls.TextBlock { Text = text, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center },
            },
        };
    }

    static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
}
