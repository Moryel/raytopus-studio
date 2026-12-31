using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Lighting;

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
            var lights = IsLive ? _manager.Devices : Array.Empty<RgbDevice>();
            var devices = await Task.Run(() => DeviceReport.Scan(coverage, lights));
            if (devices.Count == 0) { Note(T("No USB device or graphics card was found."), warn: true); return; }
            string text = "";
            if (!Dialogs.Custom(this, T("Device report"), ReportBody(devices, t => text = t, TestableLight), T("Copy and open GitHub"), 820)) return;
            Clipboard.SetDataObject(text, copy: true);
            Note(T("The report was copied. Paste it into your reply on GitHub."));
            OpenOutside(Core.About.MissingDevice);
        }
        catch (Exception ex)
        {
            Core.Diagnostics.Log.Error("Device report", "could not be prepared", ex);
            Note(T("The device report could not be prepared: ") + ex.Message, warn: true);
        }
        finally
        {
            _loop.Hold(null);
            button.IsEnabled = true;
        }
    }

    // yalnızca Raytopus'un kendi sürdüğü cihaz denenir, kalıcı hafızasına kaydedenlere dokunulmaz
    LoopDevice? TestableLight(ReportedDevice d) => !IsLive ? null : _views.FirstOrDefault(v =>
        v.Device is { Backend: DeviceBackend.Native, ColorCount: > 0 } && (v.Device.UsbId == d.Id || d.Kind == DeviceType.Gpu && v.Device.BackendId.EndsWith("#" + d.Id, StringComparison.OrdinalIgnoreCase))
        && v.Decision is { Sends: true, Permanent: false, Via: null })?.Loop;

    internal UIElement ReportBody(IReadOnlyList<ReportedDevice> devices, Action<string> chosen, Func<ReportedDevice, LoopDevice?> testable)
    {
        var text = new TextBlock { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, LineHeight = 17 };
        StackPanel rows = new(), questions = new() { Margin = new Thickness(0, 0, 0, 12) };
        var answers = devices.Select(_ => new ReportAnswers()).ToArray();
        LightTest? test = null;
        int chosenAt = 0;

        void Write()
        {
            text.Text = DeviceReport.Text(devices[chosenAt], Core.About.Version, Environment.OSVersion.Version, answers[chosenAt]);
            chosen(text.Text);
        }
        void Set(ReportAnswers a)
        {
            answers[chosenAt] = a;
            Write();
            Ask();
        }
        void Choose(int at)
        {
            (chosenAt, test) = (at, null);
            _loop.Hold(null);
            for (int i = 0; i < rows.Children.Count; i++) ((Button)rows.Children[i]).Background = i == at ? Res("SelBg") : Brushes.Transparent;
            Write();
            Ask();
        }
        void Ask()
        {
            questions.Children.Clear();
            var a = answers[chosenAt];
            var light = testable(devices[chosenAt]);
            if (test != null && light != null)
            {
                Row(test.Step switch
                {
                    LightStep.White => T("Are all of its lights on?"),
                    LightStep.OneByOne => T("Its lights turn on one after another. How do they move?"),
                    _ => T("What color is the device now?"),
                }, test.Options, null, x =>
                {
                    test.Answer(x);
                    var result = test.Summary();
                    if (test.Done) test = null;
                    _loop.Hold(test == null ? null : light.Device.Key, test?.Color);
                    Set(a with { Test = result });
                });
                Action(T("Stop"), () => { test = null; _loop.Hold(null); Ask(); });
                return;
            }
            if (light == null) Row(T("Does it have lights?"), ReportAnswers.Lights, a.Light, x => Set(a with { Light = x }));
            if (light == null) Row(T("What controls its lights now?"), ReportAnswers.Controls, a.Control, x => Set(a with { Control = x }));
            Row(T("Would you try a test version?"), ReportAnswers.YesNo, a.Build, x => Set(a with { Build = x }));
            if (light != null)
                Action(a.Test == null ? T("Test its lights") : T("Test its lights again"), () =>
                {
                    test = new LightTest(light.Device.RealLeds);
                    _loop.Hold(light.Device.Key, test.Color);
                    Ask();
                });
        }
        void Row(string question, string[] options, string? selected, Action<string> pick)
        {
            questions.Children.Add(new TextBlock { Text = question, FontSize = 12, Foreground = Res("Muted"), Margin = new Thickness(0, 0, 0, 4) });
            var line = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            foreach (var o in options)
            {
                var b = new Button { Content = Localized(o), Padding = new Thickness(12, 0, 12, 0), Height = 28, Margin = new Thickness(0, 0, 4, 4) };
                if (o == selected) (b.Background, b.BorderBrush) = (Res("SelBg"), Res("Accent"));
                b.Click += (_, _) => pick(o);
                line.Children.Add(b);
            }
            questions.Children.Add(line);
        }
        void Action(string label, Action run)
        {
            var b = new Button { Content = label, Height = 28, Padding = new Thickness(12, 0, 12, 0), HorizontalAlignment = HorizontalAlignment.Left };
            b.Click += (_, _) => run();
            questions.Children.Add(b);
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

        var body = new DockPanel { Height = 440 };
        var note = new TextBlock
        {
            Text = T("Pick the device that is missing or not working right. The report has its IDs and USB interfaces, no serial number. Nothing is sent: it is copied, and you paste it on GitHub, where everyone can see it."),
            TextWrapping = TextWrapping.Wrap, Foreground = Res("Muted"), LineHeight = 19, Margin = new Thickness(0, 0, 0, 16),
        };
        DockPanel.SetDock(note, Dock.Top);
        body.Children.Add(note);
        var list = new ScrollViewer { Content = rows, Width = 240, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 16, 0) };
        DockPanel.SetDock(list, Dock.Left);
        body.Children.Add(list);
        DockPanel.SetDock(questions, Dock.Top);
        body.Children.Add(questions);
        body.Children.Add(new Border
        {
            Background = Res("Bg"), CornerRadius = new CornerRadius(4), Padding = new Thickness(12, 8, 4, 8),
            Child = new ScrollViewer { Content = text, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto },
        });
        return body;
    }

    // raporda İngilizce kalan cevapların düğmedeki karşılığı
    static string Localized(string answer) => answer switch
    {
        "Yes" => T("Yes"), "No" => T("No"), "Not sure" => T("Not sure"), "Its maker's software" => T("Its maker's software"), "OpenRGB" => "OpenRGB", "Another program" => T("Another program"), "Nothing" => T("Nothing"),
        "Red" => T("Red"), "Green" => T("Green"), "Blue" => T("Blue"), "No light" => T("It does not light up"), "Other" => T("Another color"), "All" => T("All of them"), "Some stay dark" => T("Some stay dark"),
        "In order" => T("In order"), "Wrong place" => T("Jumping around"), _ => answer,
    };
}
