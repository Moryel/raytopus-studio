using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RaytopusStudio.Core.Discovery;

namespace RaytopusStudio;

public partial class MainWindow
{
    async void DeviceReport_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.IsEnabled = false;
        try
        {
            var coverage = CurrentCoverage();
            var devices = await Task.Run(() => DeviceReport.Scan(coverage));
            if (devices.Count == 0) { Note(T("No USB device or graphics card was found."), warn: true); return; }
            string text = "";
            if (!Dialogs.Custom(this, T("Device report"), ReportBody(devices, t => text = t), T("Copy and open GitHub"), 780)) return;
            Clipboard.SetDataObject(text, copy: true);
            Note(T("The report was copied. Paste it into your reply on GitHub."));
            OpenOutside(Core.About.MissingDevice);
        }
        catch (Exception ex)
        {
            Core.Diagnostics.Log.Error("Device report", "could not be prepared", ex);
            Note(T("The device report could not be prepared: ") + ex.Message, warn: true);
        }
        finally { button.IsEnabled = true; }
    }

    internal UIElement ReportBody(IReadOnlyList<ReportedDevice> devices, Action<string> chosen)
    {
        var text = new TextBlock { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, LineHeight = 17 };
        var rows = new StackPanel();
        void Choose(int at)
        {
            text.Text = DeviceReport.Text(devices[at], Core.About.Version, Environment.OSVersion.Version);
            chosen(text.Text);
            for (int i = 0; i < rows.Children.Count; i++) ((Button)rows.Children[i]).Background = i == at ? Res("SelBg") : Brushes.Transparent;
        }
        for (int i = 0; i < devices.Count; i++)
        {
            int at = i;
            var d = devices[i];
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = d.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            label.Children.Add(new TextBlock { Text = d.Id, FontSize = 12, Foreground = Res("Muted") });
            var row = new Button { Content = label, Style = (Style)FindResource("GhostButton"), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 4, 8, 4), ToolTip = d.Name };
            row.Click += (_, _) => Choose(at);
            rows.Children.Add(row);
        }
        Choose(0);

        var body = new DockPanel();
        var note = new TextBlock
        {
            Text = T("Pick the device that is missing or not working right. The report has its IDs and USB interfaces, no serial number. Nothing is sent: it is copied, and you paste it on GitHub, where everyone can see it."),
            TextWrapping = TextWrapping.Wrap, Foreground = Res("Muted"), LineHeight = 19, Margin = new Thickness(0, 0, 0, 16),
        };
        DockPanel.SetDock(note, Dock.Top);
        body.Children.Add(note);
        var list = new ScrollViewer { Content = rows, Width = 240, Height = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 16, 0) };
        DockPanel.SetDock(list, Dock.Left);
        body.Children.Add(list);
        body.Children.Add(new Border
        {
            Background = Res("Bg"), CornerRadius = new CornerRadius(4), Padding = new Thickness(12, 8, 4, 8), Height = 300,
            Child = new ScrollViewer { Content = text, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto },
        });
        return body;
    }
}
