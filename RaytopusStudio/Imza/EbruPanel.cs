using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RaytopusStudio.Imza;

// kenar içeriğin üstüne çizilir, alanı daraltmaz
public sealed class Glass : Decorator
{
    Thickness _padding;

    public Thickness Padding { get => _padding; set { _padding = value; InvalidateMeasure(); } }

    protected override Size MeasureOverride(Size available)
    {
        double w = _padding.Left + _padding.Right, h = _padding.Top + _padding.Bottom;
        if (Child == null) return new Size(w, h);
        Child.Measure(new Size(Math.Max(0, available.Width - w), Math.Max(0, available.Height - h)));
        return new Size(Child.DesiredSize.Width + w, Child.DesiredSize.Height + h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        Child?.Arrange(new Rect(_padding.Left, _padding.Top,
            Math.Max(0, final.Width - _padding.Left - _padding.Right), Math.Max(0, final.Height - _padding.Top - _padding.Bottom)));
        return final;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (RenderSize.Width < 1 || RenderSize.Height < 1) return;
        var pen = new Pen(ImzaColors.Brush(ImzaColors.Line), 1);
        pen.Freeze();
        dc.DrawRectangle(ImzaColors.Brush(ImzaColors.Ink), pen, new Rect(.5, .5, RenderSize.Width - 1, RenderSize.Height - 1));
    }
}

public sealed class PanelTitle : TextBlock
{
    public PanelTitle()
    {
        FontSize = 13;
        FontWeight = FontWeights.SemiBold;
        TextTrimming = TextTrimming.CharacterEllipsis;
        VerticalAlignment = VerticalAlignment.Center;
        Margin = new Thickness(0, 0, 0, 8);
        Foreground = ImzaColors.Brush(ImzaColors.Cream);
    }
}
