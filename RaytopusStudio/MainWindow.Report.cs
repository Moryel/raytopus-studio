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
            ReportedDevice picked = devices[0];
            if (!Dialogs.Custom(this, T("Device report"), ReportBody(devices, (d, t) => (picked, text) = (d, t), new(TestableLight, ProbeDevice, DeviceProbe.ReadReports)), T("Copy and open GitHub"), 820)) return;
            Clipboard.SetDataObject(text, copy: true);
            var (url, filled) = DeviceReport.Link(picked, text);
            Note(filled ? T("GitHub opens with the report filled in. Look it over and submit it there.") : T("The report was copied. Paste it into the form on GitHub."));
            OpenOutside(url);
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

    IReadOnlyList<string> ProbeDevice(ReportedDevice d)
    {
        var view = _views.FirstOrDefault(v => v.Device.UsbId == d.Id || d.Kind == DeviceType.Gpu && v.Device.BackendId.EndsWith("#" + d.Id, StringComparison.OrdinalIgnoreCase));
        var lines = DeviceProbe.Run(d, view?.Device.Name);
        if (view == null) return lines;
        var sent = _manager.DirectStats().Where(s => s.Device.Key == view.Device.Key).Select(s => $", {s.Frames} frames sent, opened {s.Opens} times").FirstOrDefault();
        lines.Insert(0, $"Lighting: {view.Decision?.Kind.ToString() ?? "none"}, {view.Device.Backend}, {view.Device.RealLeds} LEDs{sent}");
        return lines;
    }

    internal sealed record ReportTools(Func<ReportedDevice, LoopDevice?> Light, Func<ReportedDevice, IReadOnlyList<string>> Probe, Func<ReportedDevice, Dictionary<string, byte[]>> Read);

    internal UIElement ReportBody(IReadOnlyList<ReportedDevice> devices, Action<ReportedDevice, string> chosen, ReportTools tools)
    {
        var text = new TextBlock { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, LineHeight = 17 };
        StackPanel rows = new(), questions = new() { Margin = new Thickness(0, 0, 0, 12) };
        var answers = devices.Select(_ => new ReportAnswers()).ToArray();
        LightTest? test = null;
        List<Dictionary<string, byte[]>>? colors = null;
        bool busy = false;
        int chosenAt = 0;
        var body = new DockPanel { Height = 440 };
        bool closed = false;

        void Write()
        {
            text.Text = DeviceReport.Text(devices[chosenAt], Core.About.Version, Environment.OSVersion.Version, answers[chosenAt]);
            chosen(devices[chosenAt], text.Text);
        }
        void Set(ReportAnswers a)
        {
            answers[chosenAt] = a;
            Write();
            Ask();
        }
        void Choose(int at)
        {
            (chosenAt, test, colors) = (at, null, null);
            _loop.Hold(null);
            for (int i = 0; i < rows.Children.Count; i++) ((Button)rows.Children[i]).Background = i == at ? Res("SelBg") : Brushes.Transparent;
            Write();
            Ask();
        }
        void Ask()
        {
            questions.Children.Clear();
            var a = answers[chosenAt];
            var device = devices[chosenAt];
            var light = tools.Light(device);
            if (busy) { Say(T("Talking to the device…")); return; }
            if (colors != null)
            {
                Say(T("In its maker's software, set the whole device to one plain color and full brightness, then press the button. Raytopus only reads what the device reports and looks for where the color is kept."));
                Action(colors.Count switch { 0 => T("It is red now"), 1 => T("It is green now"), _ => T("It is blue now") }, () => Work(() => tools.Read(device), read =>
                {
                    if (colors == null) return;
                    colors.Add(read);
                    if (colors.Count < 3) return;
                    answers[chosenAt] = answers[chosenAt] with { Colors = DeviceProbe.Compare(colors[0], colors[1], colors[2]) };
                    colors = null;
                }), primary: true);
                Action(T("Stop"), () => { colors = null; Ask(); });
                return;
            }
            if (test != null && light != null)
            {
                Row(test.Step switch
                {
                    LightStep.White => T("Are all of its lights on?"),
                    LightStep.Last => T("Watch the lights turn on one after another. Press when the last one that works is on."),
                    LightStep.OneByOne => T("Its lights turn on one after another. How do they move?"),
                    _ => T("What color is the device now?"),
                }, test.Options, null, x =>
                {
                    test.Answer(x, _loop.HeldLed);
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
            Action(a.Probe == null ? T("Test this device") : T("Test again"), () => Work(() => tools.Probe(device), lines =>
            {
                answers[chosenAt] = answers[chosenAt] with { Probe = lines };
                if (light == null) return;
                test = new LightTest(light.Device.RealLeds);
                _loop.Hold(light.Device.Key, test.Color);
            }), primary: a.Probe == null);
            if (light == null && device.Kind != DeviceType.Gpu && device.Channels.Any(c => c.Feature > 0))
                Action(T("Find where its color is kept"), () => { colors = new(); Ask(); });
        }
        // cevap gelene kadar başka cihaz seçildiyse sonuç atılır
        async void Work<TResult>(Func<TResult> run, Action<TResult> done)
        {
            int at = chosenAt;
            busy = true;
            Ask();
            try
            {
                var result = await Task.Run(run);
                busy = false;
                if (at == chosenAt) done(result);
            }
            catch (Exception ex)
            {
                busy = false;
                Core.Diagnostics.Log.Error("Device report", "the test failed", ex);
                Note(T("The device could not be tested: ") + ex.Message, warn: true);
            }
            if (closed) { _loop.Hold(null); return; }
            Write();
            Ask();
        }
        void Say(string what) => questions.Children.Add(new TextBlock { Text = what, FontSize = 12, Foreground = Res("Muted"), TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 0, 0, 8) });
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
        void Action(string label, Action run, bool primary = false)
        {
            var b = new Button { Content = label, Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 0, 4), HorizontalAlignment = HorizontalAlignment.Left };
            if (primary) b.Style = (Style)FindResource("AccentButton");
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
        body.Unloaded += (_, _) => closed = true;
        Choose(0);

        var note = new TextBlock
        {
            Text = T("Pick the device that is missing or not working right. The report has its IDs, USB interfaces and test results, no serial number. Nothing leaves this computer until you press the button below: GitHub then opens with the report, and you submit it there, where everyone can see it."),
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
        "Last one is on" => T("The last one is on now"),
        "In order" => T("In order"), "Wrong place" => T("Jumping around"), _ => answer,
    };
}
