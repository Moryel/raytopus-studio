using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RaytopusStudio;

public static partial class Icons
{
    public const string Select = "M6,3.5 L6,19 L10,15 L12.8,20.8 L15.2,19.7 L12.5,14 L18,14 Z";
    public const string Pen = "M4,20 L5,15.8 L15.6,5.2 A2,2 0 0 1 18.4,5.2 L18.8,5.6 A2,2 0 0 1 18.8,8.4 L8.2,19 Z M13.8,7 L17,10.2";
    public const string Bucket = "M4.5,11.5 L11,5 L18,12 L11.5,18.5 A2,2 0 0 1 8.7,18.5 L4.5,14.3 A2,2 0 0 1 4.5,11.5 Z M4.6,12.5 L17.6,12.5 M9,2.5 L11,5 M20.5,15 C20.5,15 22.3,17.3 22.3,18.4 A1.8,1.8 0 0 1 18.7,18.4 C18.7,17.3 20.5,15 20.5,15 Z";
    public const string Move = "M12,3 L12,21 M3,12 L21,12 M9.2,5.8 L12,3 L14.8,5.8 M9.2,18.2 L12,21 L14.8,18.2 M5.8,9.2 L3,12 L5.8,14.8 M18.2,9.2 L21,12 L18.2,14.8";
    public const string Led = "M12,8.5 A3.5,3.5 0 1 1 11.99,8.5 Z M12,2.5 L12,5 M12,19 L12,21.5 M2.5,12 L5,12 M19,12 L21.5,12";
    public const string Clear = "M7,7 L17,17 M17,7 L7,17";
    public const string Undo = "M8.5,4.5 L4,9 L8.5,13.5 M4,9 L14.5,9 A5.5,5.5 0 0 1 14.5,20 L9,20";
    public const string Redo = "M15.5,4.5 L20,9 L15.5,13.5 M20,9 L9.5,9 A5.5,5.5 0 0 0 9.5,20 L15,20";
    public const string Eye = "M2.5,12 C5.5,6.5 18.5,6.5 21.5,12 C18.5,17.5 5.5,17.5 2.5,12 Z M12,9.3 A2.7,2.7 0 1 1 11.99,9.3 Z";
    public const string EyeOff = "M2.5,12 C5.5,6.5 18.5,6.5 21.5,12 C18.5,17.5 5.5,17.5 2.5,12 Z M4,4 L20,20";
    public const string Solo = "M12,4 A8,8 0 1 1 11.99,4 Z M12,9.5 A2.5,2.5 0 1 1 11.99,9.5 Z";
    public const string Up = "M7,14.5 L12,9.5 L17,14.5";
    public const string Down = "M7,9.5 L12,14.5 L17,9.5";
    public const string ChevronDown = "M7,10 L12,15 L17,10";
    public const string ChevronRight = "M10,7 L15,12 L10,17";
    public const string Plus = "M12,5 L12,19 M5,12 L19,12";
    public const string Minus = "M5,12 L19,12";
    public const string More = "M5.5,12 A1.2,1.2 0 1 1 5.49,12 Z M12,12 A1.2,1.2 0 1 1 11.99,12 Z M18.5,12 A1.2,1.2 0 1 1 18.49,12 Z";
    public const string Fit = "M4,9 L4,4 L9,4 M15,4 L20,4 L20,9 M20,15 L20,20 L15,20 M9,20 L4,20 L4,15";
    public const string Folder = "M3,6.5 A1.5,1.5 0 0 1 4.5,5 L9.5,5 L11.5,7 L19.5,7 A1.5,1.5 0 0 1 21,8.5 L21,17.5 A1.5,1.5 0 0 1 19.5,19 L4.5,19 A1.5,1.5 0 0 1 3,17.5 Z M12,10.5 L12,15.5 M9.5,13 L14.5,13";
    public const string Label = "M4,7 L4,5 L14,5 L14,7 M9,5 L9,19 M7,19 L11,19 M15,12 L15,11 L21,11 L21,12 M18,11 L18,19 M16.5,19 L19.5,19";
    public const string Keyboard = "M3,7 A1.5,1.5 0 0 1 4.5,5.5 L19.5,5.5 A1.5,1.5 0 0 1 21,7 L21,17 A1.5,1.5 0 0 1 19.5,18.5 L4.5,18.5 A1.5,1.5 0 0 1 3,17 Z M6.5,9 L7.5,9 M10,9 L11,9 M13.5,9 L14.5,9 M17,9 L18,9 M6.5,12 L7.5,12 M10,12 L11,12 M13.5,12 L14.5,12 M17,12 L18,12 M8,15 L16,15";
    public const string Reset = "M4.5,12 A7.5,7.5 0 1 0 7,6.4 M4,3.5 L4,8 L8.5,8";
    public const string Target = "M12,3 L12,7 M12,17 L12,21 M3,12 L7,12 M17,12 L21,12 M12,7 A5,5 0 1 1 11.99,7 Z";
    public const string Swap = "M4,8.5 L19,8.5 M15.5,5 L19,8.5 L15.5,12 M20,15.5 L5,15.5 M8.5,12 L5,15.5 L8.5,19";
    public const string Bolt = "M13.5,2.5 L5.5,13.5 L11,13.5 L10,21.5 L18.5,10 L12.5,10 Z";

    public static FrameworkElement Make(string data, double size = 16, double stroke = 1.6, bool fill = false)
    {
        var path = new Path
        {
            Data = Geometry.Parse(data),
            StrokeThickness = stroke,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
        var color = new System.Windows.Data.Binding(nameof(Control.Foreground))
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Control), 1),
            FallbackValue = Application.Current?.TryFindResource("Muted") as Brush ?? Brushes.Gray,
        };
        path.SetBinding(fill ? Shape.FillProperty : Shape.StrokeProperty, color);
        if (fill) path.StrokeThickness = 0;
        return new Viewbox { Width = size, Height = size, Child = new Canvas { Width = 24, Height = 24, Children = { path } }, IsHitTestVisible = false };
    }

    public static StackPanel WithText(string icon, string text, double size = 14) => new()
    {
        Orientation = Orientation.Horizontal,
        Children = { Make(icon, size), new TextBlock { Text = text, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center } },
    };

    public static FrameworkElement Make(string data, Brush brush, double size = 16, double stroke = 1.6, bool fill = false)
    {
        var v = (Viewbox)Make(data, size, stroke, fill);
        var path = (Path)((Canvas)v.Child).Children[0];
        System.Windows.Data.BindingOperations.ClearAllBindings(path);
        if (fill) path.Fill = brush; else path.Stroke = brush;
        return v;
    }
}
