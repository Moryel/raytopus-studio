using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Peripherals;

namespace RaytopusStudio;

public partial class MainWindow
{
    void CheckProducts()
    {
        if (IsLive) return;
        var was = _page;
        int pages = 0, changes = 0;
        var wrong = new List<string>();
        Dialogs.Answer = true;
        try
        {
            wrong.AddRange(CheckCoolingOff());
            foreach (var p in AllProducts())
            {
                foreach (string tab in new[] { "light", "info", "settings" })
                {
                    OpenProduct(p.Key, tab);
                    WaitFor(() => !_optionsBusy);
                    Root.UpdateLayout();
                    pages++;
                    if (_page != Page.Device || _pageName != p.Name || DeviceBody.ActualHeight < 200) wrong.Add($"{p.Name}: {tab} tab did not open");
                }
                // bir ayar başkasını açabilir, liste her adımda yeniden okunur
                var done = new HashSet<string>();
                while (ReadOptions(p).FirstOrDefault(o => o.Locked == null && !done.Contains(o.Id)) is { } option)
                {
                    done.Add(option.Id);
                    foreach (int[] value in OtherValues(option))
                    {
                        changes++;
                        if (UseControl(p, option, value) is { } problem) wrong.Add($"{p.Name} · {option.Group} · {option.Name} → {option.Format(value)}: {problem}");
                    }
                }
            }
            if (UseCoolingSwitch(false) is { } stuck) wrong.Add(stuck);
            WaitFor(() => _demoCooling!.NotRestored() == null);
            if (_demoCooling!.NotRestored() is { } left) wrong.Add($"{left} did not go back to its old state when cooling control was turned off");
            ShowPage(Page.Settings);
            Root.UpdateLayout();
            if (SupportedList.Children.Count != SupportedProducts.All().Count) wrong.Add("The supported products list is incomplete");
            wrong.AddRange(CheckOpenRgb());
            if (CheckReport() is { } report) wrong.Add(report);
        }
        finally
        {
            Dialogs.Answer = null;
            ShowPage(was);
        }
        if (wrong.Count == 0) Core.Diagnostics.Log.Info("Smoke test", $"{pages} product tabs opened, {changes} settings changed from the UI and read back");
        else Core.Diagnostics.Log.Error("Smoke test", $"{wrong.Count} problems on product pages: {string.Join(" | ", wrong.Take(12))}");
    }

    IEnumerable<string> CheckCoolingOff()
    {
        if (_coolingSwitch.On) yield return "cooling control was on at the start";
        WaitFor(() => _kraken.IsConnected && _cooling is { Devices.Count: > 0 });
        var cooled = AllProducts().Where(p => ReadOptions(p).Any(o => o.Fix == OptionFix.Cooling)).ToList();
        if (cooled.Count < 2) yield return $"{cooled.Count} products with cooling settings found";
        foreach (var p in cooled)
        {
            OpenProduct(p.Key, "settings");
            WaitFor(() => !_optionsBusy);
            Root.UpdateLayout();
            if (ReadOptions(p).Any(o => o.Confirm != null && o.Locked == null)) yield return $"{p.Name}: speed setting is not locked while control is off";
            if (TurnOn() == null) yield return $"{p.Name}: no button to turn on control";
        }
        if (_demoCooling is not { } demo || demo.Kraken.Written + demo.Gpu.Fans.Count + demo.Bios.Writes.Count > 0) yield return "cooling was written to while control was off";
        if (TurnOn() is { } button)
        {
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            WaitFor(() => _coolingSwitch.On && TurnOn() == null);
            if (!_coolingSwitch.On || TurnOn() != null) yield return "the button on the product page did not turn on cooling control";
        }
        foreach (bool on in new[] { false, true })
            if (UseCoolingSwitch(on) is { } problem) yield return problem;

        Button? TurnOn() => _options == null ? null : Below<Button>(_options).FirstOrDefault(b => Equals(b.Content, T("Turn on cooling control")));
    }

    string? UseCoolingSwitch(bool on)
    {
        ShowPage(Page.Cooling);
        CheckBox? Find() => Below<CheckBox>(KrakenPage).FirstOrDefault(c => AutomationProperties.GetName(c) == CoolingView.SwitchName);
        WaitFor(() => Find() != null);
        if (Find() is not { } toggle) return "No control switch on the Cooling page";
        if (toggle.IsChecked == on) return $"the switch already looked {(on ? "on" : "off")} before it was clicked";
        toggle.IsChecked = on;
        toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        WaitFor(() => _coolingSwitch.On == on && toggle.IsEnabled);
        return _coolingSwitch.On != on ? $"The switch on the Cooling page did not turn control {(on ? "on" : "off")}" : toggle.IsChecked != on ? "the switch does not show the real state" : null;
    }

    void CheckSafeStart()
    {
        var wrong = new List<string>();
        void Check(bool ok, string problem) { if (!ok) wrong.Add(problem); }
        Button? Connect() => Below<Button>(DashboardPage).FirstOrDefault(b => Equals(b.Content, T("Connect devices")));
        ShowPage(Page.Dashboard);
        Root.UpdateLayout();
        Check(_manager is { Held: true, Devices.Count: 0 } && _cooling is not { Started: true } && Peripherals == null, "a hardware layer was running before connecting");
        if (Connect() is not { } button) wrong.Add("No connect button on the Dashboard");
        else
        {
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            for (int i = 0; i < 4; i++) WaitFor(() => _manager is { Held: false, HasScanned: true, Devices.Count: > 0 } && Peripherals?.Devices.Count > 0 && Connect() == null);
            Root.UpdateLayout();
            Check(!_safeStart && !_manager.Held && Connect() == null, "clicking the button did not leave safe start");
            Check(_manager.Devices.Count > 0, "no devices found");
            Check(_cooling is { Started: true }, "cooling did not start");
            Check(Peripherals?.Devices.Count > 0, "mouse and keyboard settings were not read");
        }
        if (wrong.Count == 0) Core.Diagnostics.Log.Info("Smoke test", $"left safe start: {_manager.Devices.Count} devices, {Peripherals!.Devices.Count} peripherals");
        else Core.Diagnostics.Log.Error("Smoke test", $"leaving safe start: {string.Join(" | ", wrong)}");
    }

    string? CheckReport()
    {
        string text = "";
        int reads = 0;
        var body = ReportBody(new Core.Discovery.ReportedDevice[] { new("Sample mouse", "1532:0099", DeviceType.Mouse), new("Sample headset", "1532:0FFF", DeviceType.Headset) { Channels = [new("MI_00", 1, 2, 9, 0, 4)] } }, (_, t) => text = t, new(d => d.Kind == DeviceType.Mouse ? _views.FirstOrDefault(v => v.Device.RealLeds > 1)?.Loop : null, _ => ["Other programs open: none"], _ => new() { ["MI_00 report 07"] = [7, reads == 0 ? (byte)255 : (byte)0, reads == 1 ? (byte)255 : (byte)0, reads++ == 2 ? (byte)255 : (byte)0] }));
        if (!text.Contains("1532:0099")) return "The device report did not open with the first device selected";
        void Press(string label) => Buttons(body).First(b => Equals(b.Content, label)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        void Start(string label, string next) { Press(label); WaitFor(() => Buttons(body).Any(b => Equals(b.Content, next))); }
        Start(T("Test this device"), T("Red"));
        foreach (var label in new[] { T("Red"), T("Blue"), T("Blue"), T("All of them"), T("In order"), T("Yes") }) Press(label);
        if (!text.Contains("red ok, green looked blue, blue ok · lit together: all · one by one: in order\n") || !text.Contains("Other programs open: none\n") || !text.Contains("- Can you test a build: Yes\n")) return "The light test did not reach the device report";
        Buttons(body).First(b => Equals(b.ToolTip, "Sample headset")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Press(T("Find where its color is kept"));
        Start(T("It is red now"), T("It is green now"));
        Start(T("It is green now"), T("It is blue now"));
        Start(T("It is blue now"), T("Test this device"));
        return text.Contains("- Color comparison: MI_00 report 07 (4 bytes): RGB at byte 1, 1 in all\n") ? null : "The color comparison did not reach the device report";
    }

    static IEnumerable<Button> Buttons(DependencyObject root) =>
        LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().SelectMany(c => c is Button b ? [b] : Buttons(c));

    IEnumerable<string> CheckOpenRgb()
    {
        WaitFor(() => _openRgb != null);
        if (_openRgb is not { } info) { yield return "The OpenRGB section is empty"; yield break; }
        foreach (bool on in new[] { true, false })
        {
            OpenRgbBox.IsChecked = on;
            OpenRgbBox.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            if (_settings.OpenRgb != (on ? EngineMode.On : EngineMode.Off) || _manager.Engine.Mode != _settings.OpenRgb) yield return "The OpenRGB switch did not change the setting";
        }
        if (info.Rows.Count > 0)
        {
            string name = info.Rows[info.Rows.Count / 2].Name;
            CatalogSearch.Text = name.ToUpperInvariant();
            if (CatalogList.Items.Count == 0 || CatalogList.Items.Cast<CatalogRow>().All(r => r.Name != name)) yield return $"\"{name}\" was not found when searched in the OpenRGB list";
        }
        CatalogSearch.Text = "no such product";
        if (CatalogEmpty.Visibility != Visibility.Visible || CatalogList.Items.Count != 0) yield return "No explanation for a product missing from the OpenRGB list";
        CatalogSearch.Text = "";
        if (CatalogList.Items.Count != info.Rows.Count) yield return "The OpenRGB list did not go back to normal when the search was cleared";
    }

    static IEnumerable<int[]> OtherValues(DeviceOption o)
    {
        int Next(int x) => x + o.Step <= o.Max ? x + o.Step : x - o.Step;
        int[] v = o.Value.ToArray();
        switch (o.Kind)
        {
            case OptionKind.Choice:
                foreach (var c in o.Choices.Where(c => c.Value != o.First)) yield return new[] { c.Value };
                break;
            case OptionKind.Switch:
                yield return new[] { 1 - o.First };
                yield return new[] { o.First };
                break;
            case OptionKind.Number:
                yield return new[] { Next(o.First) };
                break;
            case OptionKind.Stages:
                v[1] = v[2] = Next(v[1]);
                yield return v;
                break;
            case OptionKind.Curve when v[1] < 100:
                v[1]++;
                for (int i = 3; i < v.Length; i += 2) v[i] = Math.Max(v[i], v[1]);
                yield return v;
                break;
            case OptionKind.Action:
                yield return v;
                break;
        }
    }

    string? UseControl(Product p, DeviceOption o, int[] value)
    {
        WaitFor(() => !_optionsBusy && _options is { Editing: false });
        Root.UpdateLayout();
        if (_options == null || Below<FrameworkElement>(_options).FirstOrDefault(e => o.Id.Equals(e.Tag)) is not { } row) return "has no row";
        Button? apply = null;
        switch (o.Kind)
        {
            case OptionKind.Choice:
                Click(Below<Button>(row).First(b => value[0].Equals(b.Tag)));
                break;
            case OptionKind.Switch:
                var toggle = Below<CheckBox>(row).First();
                toggle.IsChecked = value[0] != 0;
                Click(toggle);
                break;
            case OptionKind.Action:
                Click(Below<Button>(row).First());
                WaitFor(() => !_optionsBusy && _options is { Editing: false });
                return null; // değeri yok
            case OptionKind.Number:
                Type(Below<TextBox>(row).First(), value[0]);
                break;
            case OptionKind.Stages:
            case OptionKind.Curve:
                Type(Below<TextBox>(row).ElementAt(o.Kind == OptionKind.Curve ? 1 : 0), value[1]);
                apply = Below<Button>(row).First(b => Equals(b.Content, T("Apply")));
                if (!apply.IsEnabled) return "The Apply button was not enabled";
                Click(apply);
                break;
        }
        IReadOnlyList<int>? Now() => ReadOptions(p).FirstOrDefault(x => x.Id == o.Id)?.Value;
        WaitFor(() => Now()?.SequenceEqual(value) == true);
        return Now() is not { } now ? "the setting disappeared" : now.SequenceEqual(value) ? null
            : $"{o.Format(now)} on the device, \"{string.Join(" ", Below<TextBlock>(_options).Where(t => t.Foreground == Res("Err")).Select(t => t.Text))}\" on screen";

        static void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        static void Type(TextBox box, int v)
        {
            box.Text = v.ToString();
            box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
        }
    }

    static IEnumerable<T> Below<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var deeper in Below<T>(child)) yield return deeper;
        }
    }
}
