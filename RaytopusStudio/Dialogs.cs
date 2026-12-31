using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace RaytopusStudio;

public static class Dialogs
{
    static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    public static bool? Answer { get; set; }

    public static bool Confirm(Window? owner, string title, string message, string? okText = null, bool danger = false)
    {
        if (Answer is { } answer) return answer;
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Res("Muted"), LineHeight = 19 });
        return Show(owner, title, body, okText ?? T("Continue"), T("Cancel"), danger, focus: null) == true;
    }

    public static string? Ask(Window? owner, string title, string initial)
    {
        var box = new TextBox { Text = initial, Height = 34 };
        var ok = Show(owner, title, box, T("OK"), T("Cancel"), false, focus: box);
        return ok == true ? box.Text.Trim() : null;
    }

    public static bool Custom(Window? owner, string title, UIElement content, string okText, double width) =>
        Answer ?? Show(owner, title, content, okText, T("Close"), false, focus: null, width) == true;

    static bool? Show(Window? owner, string title, UIElement content, string okText, string cancelText, bool danger, TextBox? focus, double width = 460)
    {
        var okButton = new Button
        {
            // silme Enter'la onaylanmasın
            Content = okText, IsDefault = !danger, Height = 34, MinWidth = 96, Padding = new Thickness(16, 0, 16, 0),
            Style = (Style)Application.Current.FindResource(danger ? "DangerButton" : "AccentButton"),
        };
        var cancel = new Button { Content = cancelText, IsCancel = true, Height = 34, MinWidth = 96, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(okButton);

        var stack = new StackPanel();
        var head = new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12), FontFamily = (FontFamily)Application.Current.FindResource("Pixel") };
        stack.Children.Add(head);
        stack.Children.Add(content);
        stack.Children.Add(buttons);

        var card = new Border
        {
            Background = Res("Panel"), BorderBrush = Res("LineStrong"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(24, 20, 24, 20), Margin = new Thickness(18), Child = stack,
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = .45, Color = Colors.Black },
        };
        var w = new Window
        {
            Owner = owner is { IsVisible: true } ? owner : null, Title = title, Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = owner is not { IsVisible: true },
            WindowStartupLocation = owner is { IsVisible: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Foreground = Res("Text"), FontFamily = (FontFamily)Application.Current.FindResource("Mono"), FontSize = 13, Content = card,
        };
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
        head.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) w.DragMove(); };
        okButton.Click += (_, _) => w.DialogResult = true;
        w.Loaded += (_, _) =>
        {
            if (focus != null) { focus.Focus(); focus.SelectAll(); }
            else cancel.Focus();
        };
        return w.ShowDialog();
    }
}
