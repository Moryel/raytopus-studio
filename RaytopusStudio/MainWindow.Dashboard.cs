using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Lighting;
using RaytopusStudio.Imza;

namespace RaytopusStudio;

public partial class MainWindow
{
    DateTime _dashDrawn = DateTime.MinValue;

    TextBlock H1(string t) => new() { Text = t, Style = (Style)FindResource("PageHeading"), TextWrapping = TextWrapping.Wrap };
    TextBlock Sub(string t) => new() { Text = t, Foreground = Res("Muted"), Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };

    Border Card(UIElement child, double pad = 16) => new()
    {
        Background = Res("Panel"), CornerRadius = new CornerRadius(8), BorderBrush = Res("Line"), BorderThickness = new Thickness(1),
        Padding = new Thickness(pad), Child = child,
    };

    static string SourceLabel(DeviceView v) =>
        v.Decision.Via == ControlDecision.ViaChroma ? "Razer Chroma" : v.Device.Backend switch
        {
            DeviceBackend.Native => v.Device.Type == DeviceType.Gpu ? T("NVIDIA driver") : T("direct USB"),
            DeviceBackend.Icue => "iCUE",
            DeviceBackend.Lamp => T("Dynamic Lighting"),
            DeviceBackend.Demo => T("sample device"),
            _ => v.Device.IsSlowBus ? "OpenRGB (SMBus)" : "OpenRGB",
        };

    FrameworkElement Thumbnail(DeviceView v, double maxHeight)
    {
        if (!v.Thumbs.TryGetValue(maxHeight, out var box))
            v.Thumbs[maxHeight] = box = new Viewbox { Child = new DeviceArt(v.Picture!), Stretch = Stretch.Uniform, MaxHeight = maxHeight };
        if (box.Parent is Border old) old.Child = null;
        return box;
    }

    FrameworkElement BatteryBadge(Core.Peripherals.PeripheralInfo p, int pct, double scale)
    {
        var color = pct <= 15 ? Res("Err") : pct <= 30 ? Res("Warn") : Res("Ok");
        var shell = new Grid { Width = 22 * scale, Height = 11 * scale, VerticalAlignment = VerticalAlignment.Center };
        shell.Children.Add(new Border { BorderBrush = Res("Muted"), BorderThickness = new Thickness(1.2), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 2 * scale, 0) });
        shell.Children.Add(new Border { Width = 2 * scale, Height = 5 * scale, HorizontalAlignment = HorizontalAlignment.Right, Background = Res("Muted"), CornerRadius = new CornerRadius(0, 1, 1, 0) });
        shell.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2 * scale, 2 * scale, 0, 2 * scale), CornerRadius = new CornerRadius(1),
            Width = Math.Max(1, (18 * scale - 4 * scale) * Math.Clamp(pct, 0, 100) / 100.0), Background = color,
        });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(shell);
        row.Children.Add(new TextBlock { Text = Percent(pct), FontSize = 12 * scale, Margin = new Thickness(6 * scale, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        if (!p.Online) (row.Opacity, row.ToolTip) = (.5, T("The device is asleep or off; last battery reading"));
        if (p.Charging == true)
        {
            var bolt = Icons.Make(Icons.Bolt, Res("Ok"), 12 * scale, fill: true);
            bolt.Margin = new Thickness(3 * scale, 0, 0, 0);
            row.Children.Add(bolt);
        }
        return row;
    }

    FrameworkElement StatusLine(Color dot, string text)
    {
        var row = new DockPanel();
        row.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = ImzaColors.Brush(dot), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = Res("Muted"), Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        return row;
    }

    static Color StatusColor(ControlDecision d) => d.Faulted ? ImzaColors.Warn : KindColor(d.Kind);

    void RefreshInfoPages()
    {
        if (!IsPreviewVisible || (DateTime.Now - _dashDrawn).TotalSeconds < 1) return;
        if (_page == Page.Dashboard) RenderDashboard();
        else if (_page == Page.Device) RenderProductPage();
    }

    void Dashboard_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_page == Page.Dashboard) RenderDashboard();
    }

    const double LightsHeight = 36;
    // değişmedikçe yalnızca değerler yazılır, yoksa kaydırıcı elden kaçıyor
    string _dashShape = "";
    readonly Dictionary<string, Action<Product>> _partLabels = new();
    CheckBox? _lightsSwitch;

    void RenderDashboard()
    {
        if (_manager == null || DashboardBody == null || !IsPreviewVisible) return;
        _dashDrawn = DateTime.Now;
        var products = AllProducts();
        if (DateTime.Now > _noteUntil) (FooterNote.Text, FooterNote.Foreground) = (Overview(products), Res("Hint"));

        double w = Math.Max(600, DashboardPage.ActualWidth - 64), h = Math.Max(400, DashboardPage.ActualHeight - 42);
        var debts = _coolingSwitch.Debts;
        string shape = $"{w:0}x{h:0}|{_manager.Held}|{_manager.HasScanned}|{Radiator}|{string.Join("~", debts)}|{Profile.Name}|" +
            string.Join("~", products.Select(p => $"{p.Key},{p.Name},{p.Count},{ViewOf(p)?.Geometry.GetHashCode()}")) + "|" +
            string.Join("~", _settings.Profiles.Select(p => p.Name + (Lead(p) is { } l ? $",{l.EffectId},{l.Color1},{l.Color2},{string.Join(",", l.Stops.Select(x => $"{x.Pos:0.00}{x.Color}"))}" : "")));
        if (shape != _dashShape || DashboardBody.Children.Count == 0)
        {
            _dashShape = shape;
            _partLabels.Clear();
            var body = DashboardBody;
            body.Children.Clear();
            if (_manager.Held) body.Children.Add(SafeStartCard());
            if (debts.Count > 0) body.Children.Add(CoolingDebtCard(debts));
            body.Children.Add(LightBar());
            body.Children.Add(Lights(w));
            body.Children.Add(products.Count > 0 ? Bench(products, w, h - 44 - 20 - LightsHeight - 24) : new TextBlock
            {
                Text = _manager.Held ? T("No devices were connected.") : _manager.HasScanned ? T("No devices found. One will show up here on its own when you plug it in.") : T("Looking for devices…"),
                Foreground = Res("Muted"), Margin = new Thickness(0, 24, 0, 0),
            });
        }
        foreach (var p in products) if (_partLabels.TryGetValue(p.Key, out var write)) write(p);
        if (_lightsSwitch != null) _lightsSwitch.IsChecked = _lightsOn;
    }

    static bool InCase(DeviceType t) => t is DeviceType.Motherboard or DeviceType.Dram or DeviceType.Gpu or DeviceType.Cooler or DeviceType.LedStrip or DeviceType.Storage or DeviceType.Case;

    static readonly DeviceType[] BenchOrder =
    {
        DeviceType.Keyboard, DeviceType.Keypad, DeviceType.Mousemat, DeviceType.Mouse, DeviceType.Gamepad, DeviceType.Headset, DeviceType.Speaker, DeviceType.Microphone,
        DeviceType.Motherboard, DeviceType.Dram, DeviceType.Cooler, DeviceType.Gpu, DeviceType.LedStrip,
    };

    sealed record BenchPart(Product Product, Viewbox Box, FrameworkElement Label, Size Size, double Least);

    FrameworkElement Bench(List<Product> products, double width, double height)
    {
        const double Gap = 32, Label = 50, Widest = 210, Smallest = .55;
        var rows = products.GroupBy(p => InCase(p.Type)).OrderBy(g => g.Key)
            .Select(g => g.OrderBy(p => Array.IndexOf(BenchOrder, p.Type) is var i && i < 0 ? 99 : i).Select(p =>
            {
                var box = (Viewbox)Picture(p, 4000);
                var art = (FrameworkElement)box.Child;
                var label = PartLabel(p);
                foreach (var e in new[] { art, label }) e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                return new BenchPart(p, box, label, art.DesiredSize, Math.Min(Widest, label.DesiredSize.Width + 4));
            }).ToList()).ToList();

        // fare varsa matın üstünde durur
        var mouse = rows.SelectMany(r => r).FirstOrDefault(x => x.Product.Type == DeviceType.Mouse);
        var mat = rows.SelectMany(r => r).FirstOrDefault(x => x.Product.Type == DeviceType.Mousemat);
        if (mouse != null && mat != null) foreach (var r in rows) r.Remove(mouse); else mouse = null;

        double Wide(BenchPart x, double f) => Math.Max(x == mat && mouse != null ? x.Least + mouse.Least + 16 : x.Least, x.Size.Width * f);
        double Tall(double f) => rows.Sum(r => r.Max(x => x.Size.Height) * f + Label);
        double f = 1.3;
        while (f > Smallest && (rows.Any(r => r.Sum(x => Wide(x, f)) + Gap * (r.Count - 1) > width) || Tall(f) + 28 * (rows.Count - 1) > height)) f -= .01;
        // en küçük boyda da sığmayan sıra bölünür, sayfa kayar
        rows = rows.SelectMany(r =>
        {
            var lines = new List<List<BenchPart>> { new() };
            double used = 0;
            foreach (var x in r)
            {
                if (used > 0 && used + Wide(x, f) > width + 1) { lines.Add(new()); used = 0; }
                lines[^1].Add(x);
                used += Wide(x, f) + Gap;
            }
            return lines;
        }).ToList();

        double spare = Math.Clamp(height - Tall(f), 28, 64);
        var bench = new StackPanel();
        foreach (var r in rows)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, r == rows[^1] ? 0 : spare) };
            double tall = r.Max(x => x.Size.Height) * f;
            foreach (var x in r)
            {
                double wide = Wide(x, f);
                var cell = new Grid
                {
                    Width = wide, Margin = new Thickness(0, 0, x == r[^1] ? 0 : Gap, 0), VerticalAlignment = VerticalAlignment.Top,
                    RowDefinitions = { new() { Height = new GridLength(tall) }, new() { Height = GridLength.Auto } },
                };
                double second = x == mat && mouse != null ? Math.Max(x.Least + 16, Math.Min(x.Size.Width * f * .5, wide - mouse.Least)) : 0;
                cell.Children.Add(Part(x, 0, 0, second > 0 ? wide - second : 0));
                if (second > 0) cell.Children.Add(Part(mouse!, x.Size.Width * f * .58, x.Size.Height * f * .2, second, over: true));
                line.Children.Add(cell);
            }
            bench.Children.Add(line);

            Grid Part(BenchPart x, double left, double bottom, double edge, bool over = false)
            {
                x.Box.Width = x.Size.Width * f;
                (x.Box.HorizontalAlignment, x.Box.VerticalAlignment, x.Box.Margin) = (HorizontalAlignment.Left, VerticalAlignment.Bottom, new Thickness());
                // resmin kutusu kalıcı, eski sahnesinden çıkarılmadan yenisine konamaz
                var picture = new Border { Child = x.Box, Background = Brushes.Transparent, Cursor = Cursors.Hand, Height = over ? double.NaN : tall, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(left, 0, 0, bottom) };
                var label = new Border { Child = x.Label, Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = over ? new Thickness(edge, 0, 0, 0) : new Thickness(0, 0, edge, 0) };
                Grid.SetRow(label, 1);
                foreach (var part in new[] { picture, label }) part.MouseLeftButtonUp += (_, _) => OpenProduct(x.Product.Key);
                var both = new Grid { RowDefinitions = { new() { Height = new GridLength(tall) }, new() { Height = GridLength.Auto } }, Children = { picture, label } };
                Grid.SetRowSpan(both, 2);
                return both;
            }
        }
        return bench;
    }

    static string ShownName(Product p) => DeviceDefinitions.Find(p.Name, p.Id)?.Name ?? p.Name;

    FrameworkElement PartLabel(Product p)
    {
        string name = ShownName(p);
        var box = new StackPanel { Margin = new Thickness(0, 10, 0, 0), Height = 40 };
        // pencereye girmeden ölçülüyor, yazı kipi farklı kalırsa ad kırpılır
        TextOptions.SetTextFormattingMode(box, TextOptions.GetTextFormattingMode(this));
        box.Children.Add(new TextBlock { Text = name, FontFamily = FontFamily, FontSize = 13, Foreground = Res("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
        var line = new TextBlock { FontFamily = (FontFamily)FindResource("Display"), FontSize = 15, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        System.Windows.Documents.Typography.SetNumeralAlignment(line, FontNumeralAlignment.Tabular);
        box.Children.Add(line);
        _partLabels[p.Key] = Write;
        Write(p);
        return box;

        void Write(Product now)
        {
            var (dot, state, tip) = StateOf(now);
            bool bad = dot == ImzaColors.Warn || dot == ImzaColors.Err, asleep = now.Peripheral is { Online: false };
            var values = new[] { asleep ? "" : Readings(now), now.Peripheral?.Battery is { } pct ? T($"battery {pct}%") : "" }.Where(t => t.Length > 0).ToList();
            bool state1st = bad || asleep || values.Count == 0 && dot == ImzaColors.Cream3;
            line.Text = _manager.Held ? "" : bad ? state : string.Join(", ", state1st ? values.Prepend(state) : values);
            line.Foreground = Res(bad ? "Warn" : state1st ? "Muted" : "Text");
            box.ToolTip = tip ?? name;
            if (now.IsKraken) Picture(now, 4000, update: true);
        }
    }

    FrameworkElement LightBar()
    {
        var layer = Lead(Profile);
        var fx = layer == null ? null : RaytopusStudio.Core.Effect.ById(layer.EffectId);
        var bar = new DockPanel { Height = 44, LastChildFill = false };

        bar.Children.Add(Docked(new TextBlock { Text = Profile.Name, FontFamily = (FontFamily)FindResource("Display"), FontSize = 28, MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }, Dock.Left));

        var edit = new Button { Content = T("Edit in Studio"), Style = (Style)FindResource("AccentButton"), Padding = new Thickness(16, 0, 16, 0), Height = 34, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(26, 0, 0, 0) };
        edit.Click += (_, _) => ShowPage(Page.Studio);
        bar.Children.Add(Docked(edit, Dock.Right));

        TextBlock Say(string t, double left, double right) => new() { Text = t, Foreground = Res("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(left, 0, right, 0) };
        _lightsSwitch = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = _lightsOn, VerticalAlignment = VerticalAlignment.Center, ToolTip = T("Turn the lights of all devices on or off") };
        System.Windows.Automation.AutomationProperties.SetName(_lightsSwitch, T("Lights"));
        _lightsSwitch.Click += (sender, _) => SetLights(((CheckBox)sender).IsChecked == true);
        bar.Children.Add(Docked(_lightsSwitch, Dock.Right));
        bar.Children.Add(Docked(Say(T("Lights"), 26, 10), Dock.Right));
        var level = new TextBlock { Text = Percent(Profile.Brightness * 100), FontFamily = (FontFamily)FindResource("Display"), FontSize = 15, Width = 40, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 3, 0, 0) };
        bar.Children.Add(Docked(level, Dock.Right));
        var slider = new Slider { Width = 150, Minimum = 0, Maximum = 100, Value = Profile.Brightness * 100, SmallChange = 1, LargeChange = 10, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(slider, T("Brightness"));
        slider.ValueChanged += (_, e) =>
        {
            BrightSlider.Value = e.NewValue;
            level.Text = Percent(e.NewValue);
            _lightsSwitch.IsChecked = _lightsOn;
        };
        bar.Children.Add(Docked(slider, Dock.Right));
        bar.Children.Add(Docked(Say(T("Brightness"), 26, 12), Dock.Right));
        if (layer != null && fx != null && Colours(layer, fx) is { } colours) bar.Children.Add(Docked(colours, Dock.Right));
        return bar;
    }

    FrameworkElement Lights(double width)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Height = LightsHeight, Margin = new Thickness(-8, 20, 0, 24) };
        double left = width - 230;
        var shown = new List<FrameworkElement>();
        foreach (var p in _settings.Profiles.OrderByDescending(p => p == Profile))
        {
            var item = LightChoice(p);
            item.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if ((left -= item.DesiredSize.Width) < 0) break;
            shown.Add(item);
        }
        foreach (var item in shown.OrderBy(i => _settings.Profiles.IndexOf((LightingProfile)i.Tag))) row.Children.Add(item);

        int more = _settings.Profiles.Count - shown.Count;
        if (more > 0) row.Children.Add(Link(T($"{more} more profiles"), null, at => ShowProfiles(at)));
        row.Children.Add(Link(T("New profile"), Icons.Plus, _ => { NewProfile(); ShowPage(Page.Studio); }));
        return row;

        Button Link(string text, string? icon, Action<UIElement> act)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            if (icon != null)
            {
                var mark = Icons.Make(icon, Res("Muted"), 13);
                mark.Margin = new Thickness(0, 0, 6, 0);
                content.Children.Add(mark);
            }
            content.Children.Add(new TextBlock { Text = text, FontSize = 13, Foreground = Res("Muted"), VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Style = (Style)FindResource("GhostButton"), Content = content, Padding = new Thickness(8, 0, 8, 0), Height = 28, MinHeight = 28, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            b.Click += (_, _) => act(b);
            return b;
        }
    }

    // öne çıkan efektin simgesi, profilin kendi renkleriyle
    FrameworkElement LightChoice(LightingProfile p)
    {
        bool active = p == Profile;
        var layer = Lead(p) ?? new LightLayer { EffectId = "static", Color1 = "#000000" };
        var icon = new EffectIcon(RaytopusStudio.Core.Effect.ById(layer.EffectId), layer, LightsHeight, 20, colored: active);
        var name = new TextBlock
        {
            Text = p.Name, FontSize = 13, FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Res(active ? "Text" : "Muted"),
            MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0),
        };
        var item = new StackPanel { Orientation = Orientation.Horizontal, Tag = p, Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = active ? T("Edit in Studio") : null, Margin = new Thickness(0, 0, 24, 0), Children = { icon, name } };
        item.MouseEnter += (_, _) => { icon.Alive = true; name.Foreground = Res("Text"); };
        item.MouseLeave += (_, _) => { icon.Alive = icon.Down = false; name.Foreground = Res(active ? "Text" : "Muted"); };
        item.MouseLeftButtonDown += (_, _) => icon.Down = true;
        item.MouseLeftButtonUp += (_, _) => 
        {
            icon.Down = false;
            if (active) { ShowPage(Page.Studio); return; }
            SwitchProfile(p.Name);
            RenderDashboard();
        };
        return item;
    }

    string Overview(List<Product> products)
    {
        if (_manager.Held) return T("No devices were connected");
        if (IsLive && products.Count == 0) return _manager.HasScanned ? T("No devices found") : T("Looking for devices…");
        int bad = products.Count(p => StateOf(p).Dot is var c && (c == ImzaColors.Warn || c == ImzaColors.Err));
        return T($"{products.Count} devices connected, ") + (bad == 0 ? T("all working") : bad == 1 ? T("1 needs attention") : T($"{bad} need attention"));
    }

    static T Docked<T>(T e, Dock side) where T : UIElement { DockPanel.SetDock(e, side); return e; }

    static LightLayer? Lead(LightingProfile p) => p.Layers.FirstOrDefault(l => l.Enabled && l.EffectId != "static") ?? p.Layers.FirstOrDefault(l => l.Enabled);

    FrameworkElement? Colours(LightLayer l, RaytopusStudio.Core.Effect fx)
    {
        if (fx.Colors is not (ColorKind.Single or ColorKind.Two or ColorKind.Stops)) return null;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(32, 0, 0, 0) };
        row.Children.Add(new TextBlock { Text = T("Color"), Foreground = Res("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        if (fx.Colors == ColorKind.Stops)
        {
            var g = (LinearGradientBrush)LayerSwatch(l, fx);
            (g.StartPoint, g.EndPoint) = (new Point(0, 0), new Point(1, 0));
            Box(g, 92, T("Edit the gradient in Studio")).MouseLeftButtonUp += (_, _) =>
            {
                _layerIdx = Profile.Layers.IndexOf(l);
                RenderLayers();
                ShowPage(Page.Studio);
            };
            return row;
        }
        One(l.Color1, hex => l.Color1 = hex);
        if (fx.Colors == ColorKind.Two) One(l.Color2, hex => l.Color2 = hex);
        return row;

        void One(string hex, Action<string> set)
        {
            var box = Box(ImzaColors.Brush(Rgb.TryParseHex(hex, out var c) ? Color.FromRgb(c.R, c.G, c.B) : Colors.Gray), 28, T("Change color"));
            box.MouseLeftButtonUp += (_, _) => PickColour(box, hex, picked =>
            {
                set(picked);
                ProfileEdited(structure: true);
                RenderDashboard();
            });
        }

        Border Box(Brush b, double w, string tip)
        {
            var box = new Border { Width = w, Height = 28, CornerRadius = new CornerRadius(4), Background = b, BorderBrush = Res("LineStrong"), BorderThickness = new Thickness(1), Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand, ToolTip = tip };
            row.Children.Add(box);
            return box;
        }
    }

    void PickColour(UIElement at, string now, Action<string> picked)
    {
        var popup = new Popup { PlacementTarget = at, Placement = PlacementMode.Bottom, VerticalOffset = 6, StaysOpen = false, AllowsTransparency = true };
        void Take(string hex)
        {
            if (!Rgb.TryParseHex(hex, out var c)) return;
            popup.IsOpen = false;
            picked(c.ToHex());
        }
        var swatches = new WrapPanel { Width = 7 * 30 };
        foreach (string hex in SwatchColors)
        {
            Rgb.TryParseHex(hex, out var c);
            var sw = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 4, 4), Background = ImzaColors.Brush(Color.FromRgb(c.R, c.G, c.B)), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), Cursor = Cursors.Hand, ToolTip = hex };
            sw.MouseLeftButtonUp += (_, _) => Take(hex);
            swatches.Children.Add(sw);
        }
        var box = new TextBox { Text = now, Height = 30, Margin = new Thickness(0, 6, 4, 0), ToolTip = T("Type a color code, Enter") };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Take(box.Text.Trim()); };
        popup.Child = new Border { Background = Res("Raised"), BorderBrush = Res("LineStrong"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 12, 8, 12), Child = new StackPanel { Children = { swatches, box } } };
        popup.IsOpen = true;
    }

    Border SafeStartCard()
    {
        var text = new StackPanel { MaxWidth = 760 };
        text.Children.Add(StatusLine(ImzaColors.Warn, T("Safe start")));
        text.Children.Add(new TextBlock
        {
            Text = (_startGuard.Unfinished >= Core.Diagnostics.StartGuard.Limit
                       ? T($"The last {_startGuard.Unfinished} starts of Raytopus did not finish: the PC may have frozen or shut down suddenly, or Raytopus may have crashed. A device could be the cause, so this time none were connected.")
                       : T("Raytopus was opened in safe start as requested: no devices were connected.")) +
                   (_coolingSwitch.Any("gpu|", active: true)
                       ? T(" The graphics card fan may still be at a fixed speed from the last run: it goes back to the card when devices are connected or the PC restarts.")
                       : T(" Lights, fans and pump are running on their own settings.")) +
                   (_coolingClosed ? T(" Cooling control was also turned off for safety; once the problem is solved you can turn it back on from the Cooling page.") : ""),
            Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, LineHeight = 20,
        });
        text.Children.Add(new TextBlock
        {
            Text = T("If the PC freezes again after connecting, Raytopus will open in safe start next time as well."),
            FontSize = 12, Foreground = Res("Muted"), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
        });
        var connect = new Button { Content = T("Connect devices"), Style = (Style)FindResource("AccentButton"), Padding = new Thickness(16, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 0, 0) };
        connect.Click += (_, _) => _ = RescanAsync();
        var row = new DockPanel();
        DockPanel.SetDock(connect, Dock.Right);
        row.Children.Add(connect);
        row.Children.Add(text);
        text.HorizontalAlignment = HorizontalAlignment.Left;
        var card = Card(row, 20);
        card.Margin = new Thickness(0, 0, 0, 20);
        card.BorderBrush = Res("Warn");
        return card;
    }
}
