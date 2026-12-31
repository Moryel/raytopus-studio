using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Cooling;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Kraken;
using RaytopusStudio.Core.Peripherals;
using RaytopusStudio.Imza;

namespace RaytopusStudio;

public partial class MainWindow
{
    string? _pageKey, _pageName;
    string _pageTab = "";
    // değişmedikçe sayfa baştan çizilmez, yoksa kaydırıcı elden kaçıyor
    string _pageShape = "";
    OptionsView? _options;
    ContentControl? _optionsSide;
    bool _optionsBusy;
    Product? _optionsNext;

    KrakenSettings _krakenSettings = null!;
    NvidiaCooling _nvidia = null!;
    BoardFans _boardFans = null!;
    readonly DemoCooling? _demoCooling;
    GpuControl? _demoGpu;

    List<Product> AllProducts()
    {
        var lights = _views.Select(v => v.Device).ToList();
        bool unknown = Environment.GetCommandLineArgs().Contains("--demo-unknown");
        var usb = IsLive ? Coverage.Build(_manager.UsbDevices, _manager.Devices, _kraken.IsConnected, _manager.DirectErrors, _manager.WhyDark)
            : unknown ? new() : Coverage.Build(DemoHardware.UsbDevices, lights, krakenConnected: true);
        var sources = new ProductSources(lights, unknown ? Array.Empty<PeripheralInfo>() : Peripherals?.Devices ?? Array.Empty<PeripheralInfo>(),
            unknown ? Array.Empty<CoolingDevice>() : _cooling?.Devices ?? Array.Empty<CoolingDevice>(), usb,
            IsLive ? _manager.Parts : unknown ? Array.Empty<InternalPart>() : DemoHardware.Parts);
        return Products.Build(IsLive ? sources with { WhyDark = _manager.WhyDark } : sources);
    }

    DeviceView? ViewOf(Product p) => p.Light == null ? null : _views.FirstOrDefault(v => v.Device == p.Light);

    (Color Dot, string Text, string? Tip) StateOf(Product p)
    {
        if (ViewOf(p) is { } v) return (StatusColor(v.Decision), Plain(v.Decision.Label), v.Decision.Reason);
        if (_manager.Held) return (ImzaColors.Cream3, T("Not connected"), null);
        if (p.IsKraken)
            return !_kraken.IsConnected ? (ImzaColors.Cream3, T("Connecting…"), null)
                : !_kraken.CanWrite ? (_coolingSwitch.On ? ImzaColors.Warn : ImzaColors.Ok, T("Monitoring only"), T("While NZXT CAM is open, Windows does not let another program write to the Kraken."))
                : (ImzaColors.Ok, _kraken.Managing ? T($"Managed by Raytopus, {_kraken.Desired!.Name}") : T("Connected"), null);
        if (p.LightNote != null) return (ImzaColors.Cream3, T("Lighting can't be controlled right now"), p.LightNote);
        if (p.Peripheral is { Online: false }) return (ImzaColors.Cream3, T("Asleep or off"), null);
        return (ImzaColors.Ok, T("Connected"), null);
    }

    string Subtitle(Product p)
    {
        var parts = new List<string> { RgbDevice.TypeLabel(p.Type) };
        if (ViewOf(p) is { } v) { parts.Add(T($"{v.Device.RealLeds} LEDs")); parts.Add(SourceLabel(v)); }
        else if (p.Count > 1) parts.Add(T($"{p.Count} modules"));
        else if ((p.Peripheral?.Source ?? p.Cooling?.Source) is { } source) parts.Add(source);
        if (parts.Count == 1 && p.Id != null) parts.Add(p.Id);
        return string.Join(", ", parts.Where(t => t != RgbDevice.TypeLabel(DeviceType.Unknown)));
    }

    static string Readings(Product p)
    {
        var list = new List<string>();
        if (p.Peripheral?.Dpi is { } dpi) list.Add($"{dpi} DPI");
        if (p.Peripheral?.PollingRate is { } hz) list.Add($"{hz} Hz");
        if (p.Cooling is { } c)
        {
            if (c.Temperature is { } t) list.Add($"{t.Value:0} °C");
            if (c.Channels.FirstOrDefault(x => x.IsPump) is { Rpm: { } pump }) list.Add(T($"pump {pump:0} RPM"));
            else if (c.Channels.FirstOrDefault(x => x.Duty != null) is { } fan) list.Add(fan.Rpm is 0 ? T("fan stopped") : T($"fan {fan.Duty:0}%"));
        }
        return string.Join(", ", list);
    }

    // Leds: resimdeki LED'in cihazdaki sırası, -1: ışığı yok
    sealed record Kept(string Shape, Viewbox Box, DeviceArt Art, ProductArt Picture, DeviceView? From, int[] Leds)
    {
        public void Show() => Picture.Show(Array.ConvertAll(Leds, i => i < 0 ? ProductArt.Argb(Unlit) : From!.Shown[i]));
    }

    readonly Dictionary<(string Key, double Height), Kept> _pictures = new();
    static readonly Color Unlit = Color.FromRgb(0x3A, 0x3D, 0x45);

    FrameworkElement Picture(Product p, double maxHeight, bool update = false)
    {
        var lit = ViewOf(p) is { } v && v.Device.ColorCount > 0 ? v : null;
        // bellek stüdyoda üstten, ürün resminde önden görünür
        if (lit != null && p.Type != DeviceType.Dram && DeviceDefinitions.Find(p.Name, p.Id)?.Repeat == null) return Thumbnail(lit, maxHeight);
        string shape = $"{p.Name}|{p.Id}|{p.Count}|{(p.IsKraken ? Radiator : 0)}|{(lit == null ? 0 : lit.Picture!.GetHashCode())}";
        if (!_pictures.TryGetValue((p.Key, maxHeight), out var kept) || kept.Shape != shape)
        {
            var d = DeviceShapes.Picture(p, p.IsKraken ? Radiator : 0);
            var picture = new ProductArt(new ArtGeometry(d), lit == null ? Unlit : null);
            var art = new DeviceArt(picture, maxHeight);
            _pictures[(p.Key, maxHeight)] = kept = new(shape, new Viewbox { Child = art, Stretch = Stretch.Uniform, MaxHeight = maxHeight }, art, picture, lit, lit == null ? Array.Empty<int>() : ModuleLeds(lit, d.ColorCount));
            if (lit != null) kept.Show();
        }
        kept.Art.ScreenText = p.IsKraken && p.Cooling?.Temperature is { } t ? $"{t.Value:0}°" : "";
        if (!update && kept.Box.Parent is Border old) old.Child = null;
        return kept.Box;
    }

    static int[] ModuleLeds(DeviceView v, int leds)
    {
        var modules = v.Device.Groups.Count > 0 ? v.Device.Groups.Select(g => g.Leds).ToList() : new() { Enumerable.Range(0, v.Shown.Length).ToArray() };
        int per = Math.Max(1, leds / modules.Count);
        return Enumerable.Range(0, leds).Select(i => modules[i / per % modules.Count] is var m && m.Length > 0 ? m[i % per * m.Length / per] : -1).ToArray();
    }

    void RenderSupported()
    {
        if (SupportedList.Children.Count > 0) return;
        var untried = SupportedProducts.Untried();
        UntriedTitle.Text = T($"{untried.Count} more products whose lighting should work by itself, not tried on a real one yet");
        UntriedList.Text = string.Join("\n", untried.GroupBy(n => n.StartsWith("Lian Li ") ? "Lian Li" : n.Split(' ')[0]).Select(g => $"{g.Key}: {string.Join(" · ", g.Select(n => n[(g.Key.Length + 1)..]))}"));
        foreach (var s in SupportedProducts.All())
        {
            var d = s.Picture();
            var art = new DeviceArt(new ProductArt(new ArtGeometry(d), Unlit), fit: 84);
            var text = new StackPanel { Margin = new Thickness(2, 8, 2, 0) };
            text.Children.Add(new TextBlock { Text = s.Product.Name, FontSize = 12, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock { Text = s.Manages, FontSize = 11, Foreground = Res("Muted"), TextWrapping = TextWrapping.Wrap, LineHeight = 15, Margin = new Thickness(0, 2, 0, 0) });
            if (s.Untried != null) text.Children.Add(new TextBlock { Text = s.Untried, FontSize = 11, Foreground = Res("Hint"), TextWrapping = TextWrapping.Wrap, LineHeight = 15, Margin = new Thickness(0, 4, 0, 0) });
            var box = new StackPanel();
            box.Children.Add(new Border { Background = Res("Bg"), CornerRadius = new CornerRadius(4), Height = 104, Padding = new Thickness(10), Child = new Viewbox { Child = art, Stretch = Stretch.Uniform } });
            box.Children.Add(text);
            SupportedList.Children.Add(new Border { Background = Res("Panel"), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 8, 8, 10), Margin = new Thickness(0, 0, 8, 8), Child = box });
        }
    }

    // mm, 0: yalnızca pompa
    int Radiator => _settings.DeviceOptions.GetValueOrDefault(Product.KrakenKey)?.GetValueOrDefault("radiator") is [var mm] ? mm : 0;

    void OpenProduct(string key, string? tab = null)
    {
        _pageKey = key;
        _pageTab = tab ?? "";
        _pageShape = "";
        ShowPage(Page.Device);
        RenderProductPage();
        DevicePage.ScrollToTop();
        if (Peripherals is { } per) per.Refresh();
    }

    void RenderProductPage()
    {
        if (_pageKey == null) return;
        _dashDrawn = DateTime.Now;
        var p = AllProducts().FirstOrDefault(x => x.Key == _pageKey);
        if (p == null) { ShowPage(Page.Dashboard); return; } // ürün çıkarılmış
        _pageName = p.Name;

        var tabs = new List<(string Id, string Label)>();
        if (p.Light != null || p.LightNote != null) tabs.Add(("light", T("Lighting")));
        if (HasSettings(p)) tabs.Add(("settings", T("Settings")));
        tabs.Add(("info", T("Info")));
        if (tabs.All(t => t.Id != _pageTab)) _pageTab = p.Light == null && HasSettings(p) ? "settings" : tabs[0].Id;

        string shape = $"{p.Name}|{Subtitle(p)}|{p.Peripheral?.Battery}|{p.Peripheral?.Charging}|{p.Peripheral?.Online}|{string.Join(",", tabs.Select(t => t.Id))}|{_pageTab}";
        if (_pageTab == "settings" && _options?.ProductKey == p.Key && (shape == _pageShape || _options.Editing)) { RefreshOptions(p); return; }
        _pageShape = shape;

        var body = DeviceBody;
        body.Children.Clear();
        var back = new Button { Style = (Style)FindResource("GhostButton"), Padding = new Thickness(6, 2, 10, 2), MinHeight = 28, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 0, 0, 10) };
        var backRow = new StackPanel { Orientation = Orientation.Horizontal };
        backRow.Children.Add(Icons.Make("M14,6 L8,12 L14,18", Res("Muted"), 14));
        backRow.Children.Add(new TextBlock { Text = T("Dashboard"), Foreground = Res("Muted"), Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        back.Content = backRow;
        back.Click += (_, _) => ShowPage(Page.Dashboard);
        body.Children.Add(back);

        var head = new DockPanel();
        if (p.Peripheral?.Battery is { } bat)
        {
            var b = BatteryBadge(p.Peripheral, bat, 1.25);
            b.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(b, Dock.Right);
            head.Children.Add(b);
        }
        var titles = new StackPanel();
        titles.Children.Add(H1(ShownName(p)));
        titles.Children.Add(Sub(Subtitle(p)));
        head.Children.Add(titles);
        body.Children.Add(head);

        var tabRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        foreach (var (id, label) in tabs)
        {
            bool on = id == _pageTab;
            var t = new Border
            {
                Padding = new Thickness(2, 6, 2, 8), Margin = new Thickness(0, 0, 22, 0), BorderThickness = new Thickness(0, 0, 0, 2),
                BorderBrush = on ? Res("Accent") : Brushes.Transparent, Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = new TextBlock { Text = label, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, Foreground = on ? Res("Text") : Res("Muted") },
            };
            t.MouseLeftButtonUp += (_, _) => { _pageTab = id; _pageShape = ""; _options = null; RenderProductPage(); };
            tabRow.Children.Add(t);
        }
        body.Children.Add(tabRow);
        body.Children.Add(new Border { Height = 1, Background = Res("Line"), Margin = new Thickness(0, 0, 0, 20) });

        _options = null;
        body.Children.Add(_pageTab switch
        {
            "settings" => SettingsTab(p),
            "info" => InfoTab(p),
            _ => ViewOf(p) is { } v ? LightTab(v, p) : NoLightTab(p),
        });
    }

    // ışığından başka ayarı olmayanda boş sekme açılmaz
    static bool HasSettings(Product p) => p.Peripheral != null || p.Cooling != null || p.Type is not (DeviceType.Dram or DeviceType.Mousemat or DeviceType.LedStrip);

    static Grid Columns(UIElement left, UIElement right, double sideWidth = 300)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(sideWidth) });
        grid.Children.Add(left);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return grid;
    }

    Border PictureStage(Product p, double height, double pad = 24) => new()
    {
        Padding = new Thickness(pad), Child = Picture(p, height), VerticalAlignment = VerticalAlignment.Top,
    };

    TextBlock Paragraph(string text, double top = 8) => new()
    {
        Text = text, FontSize = 12, Foreground = Res("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0), LineHeight = 17,
    };

    UIElement LightTab(DeviceView v, Product p)
    {
        var d = v.Device;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });

        var stage = new Border { Padding = new Thickness(0, 12, 12, 12), MinHeight = 280 };
        stage.Child = d.ColorCount > 0 ? Picture(p, 320) : new TextBlock { Text = T("This device does not report any LEDs."), Foreground = Res("Muted"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(stage);

        var side = new StackPanel();
        var ctl = new StackPanel();
        ctl.Children.Add(new TextBlock { Text = T("Control"), Style = (Style)FindResource("SectionLabel") });
        ctl.Children.Add(StatusLine(StatusColor(v.Decision), Plain(v.Decision.Label)));
        ctl.Children.Add(new TextBlock { Text = v.Decision.Reason, FontSize = 12, Foreground = Res("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), LineHeight = 17 });
        if (v.Decision.Fps > 0)
            ctl.Children.Add(new TextBlock { Text = T($"Refresh rate: {v.Decision.Fps} FPS"), FontSize = 12, Foreground = Res("Hint"), Margin = new Thickness(0, 8, 0, 0) });
        side.Children.Add(Card(ctl));

        if (d.Zones.Count > 0)
        {
            var zones = new StackPanel();
            zones.Children.Add(new TextBlock { Text = T("Zones"), Style = (Style)FindResource("SectionLabel") });
            foreach (var z in d.Zones)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var n = new TextBlock { Text = T($"{z.LedCount} LEDs"), Foreground = Res("Muted"), FontSize = 12 };
                DockPanel.SetDock(n, Dock.Right);
                row.Children.Add(n);
                row.Children.Add(new TextBlock { Text = z.Name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
                zones.Children.Add(row);
            }
            var zc = Card(zones);
            zc.Margin = new Thickness(0, 12, 0, 0);
            side.Children.Add(zc);
        }

        var actions = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var studio = new Button { Content = T("Edit in Studio"), Style = (Style)FindResource("AccentButton"), Height = 34 };
        studio.Click += (_, _) => ShowPage(Page.Studio);
        actions.Children.Add(studio);
        var edit = new Button { Content = T("Edit layout and LED counts"), Height = 34, Margin = new Thickness(0, 8, 0, 0) };
        edit.Click += (_, _) => { ShowPage(Page.Devices); Select(v); };
        actions.Children.Add(edit);
        side.Children.Add(actions);

        Grid.SetColumn(side, 2);
        grid.Children.Add(side);
        return grid;
    }

    UIElement NoLightTab(Product p)
    {
        var s = new StackPanel();
        s.Children.Add(new TextBlock { Text = T("Lighting"), Style = (Style)FindResource("SectionLabel") });
        s.Children.Add(StatusLine(ImzaColors.Cream3, T("Can't be controlled right now")));
        s.Children.Add(Paragraph(p.LightNote!));
        if (IsLive && _manager.Engine.State == EngineState.Off && p.LightNote!.Contains(OpenRgbInstall.ProcessName))
        {
            var use = new Button { Content = T("Use OpenRGB"), Style = (Style)FindResource("AccentButton"), Height = 34, Margin = new Thickness(0, 14, 0, 0) };
            use.Click += (_, _) => { UseOpenRgb(true); _pageShape = ""; RenderProductPage(); };
            s.Children.Add(use);
        }
        var card = Card(s);
        card.VerticalAlignment = VerticalAlignment.Top;
        return Columns(PictureStage(p, 320, 28), card);
    }

    UIElement SettingsTab(Product p)
    {
        _options = new OptionsView(p.Key, (o, value) => WriteOption(p, o, value)) { VerticalAlignment = VerticalAlignment.Top, Remedy = o => FixButton(p, o) };
        _options.Written += () => RefreshOptions(p, must: true);
        _optionsSide = new ContentControl { Focusable = false, VerticalAlignment = VerticalAlignment.Top };
        var grid = Columns(_options, _optionsSide);
        RefreshOptions(p, must: true);
        return grid;
    }

    async void RefreshOptions(Product p, bool must = false)
    {
        if (_optionsBusy)
        {
            if (must) _optionsNext = p;
            return;
        }
        _optionsBusy = true;
        for (Product? next = p; next is { } now; next = _optionsNext)
        {
            _optionsNext = null;
            try
            {
                var options = await Task.Run(() => ReadOptions(now));
                if (_options is not { } view || view.ProductKey != now.Key || _optionsSide == null) continue;
                view.Show(options, now.Cooling?.Temperature?.Value, options.Count == 0 ? NothingToSet(now) : null);
                _optionsSide.Content = SettingsSide(now, options.Count);
            }
            catch (Exception ex) { Core.Diagnostics.Log.Error("Settings", now.Name + ": could not read settings", ex); }
        }
        _optionsBusy = false;
    }

    IReadOnlyList<DeviceOption> ReadOptions(Product p)
    {
        if (p.IsKraken) return _krakenSettings.Read().Append(RadiatorOption()).ToList();
        if (p.Peripheral is { } per) return Peripherals?.Devices.FirstOrDefault(x => x.Key == per.Key)?.Options ?? per.Options;
        if (p.Cooling is { IsGpu: true } gpu) return _demoGpu?.Read() ?? _nvidia.Options(gpu.Name);
        if (p.Type == DeviceType.Motherboard) return _boardFans.Read();
        return Array.Empty<DeviceOption>();
    }

    DeviceOption RadiatorOption() => new()
    {
        Id = "radiator", Group = T("Appearance"), Name = T("Radiator size"), Kind = OptionKind.Choice, Value = new[] { Radiator }, Stored = true,
        Choices = new OptionChoice[] { new(0, T("Don't draw")), new(240, "240 mm"), new(280, "280 mm"), new(360, "360 mm") },
        Help = T("For the drawing only: the Kraken does not tell the PC how long its radiator is."),
    };

    async Task<(string? Error, string Ok)> WriteOption(Product p, DeviceOption o, int[] value)
    {
        string text = $"{o.Name}: {o.Format(value)}";
        if (p.IsKraken && o.Id == "radiator")
        {
            _settings.SaveDeviceOption(Product.KrakenKey, "radiator", value);
            ScheduleSave();
            _dashDrawn = DateTime.MinValue;
            if (_optionsSide != null) _optionsSide.Content = SettingsSide(p, 1);
            return (null, "");
        }
        if (p.IsKraken)
        {
            string? error = await Task.Run(() => _krakenSettings.Set(o.Id, value));
            return (error, o.Kind == OptionKind.Action ? T("The Kraken accepted the command") : o.Id.StartsWith("lcd.", StringComparison.Ordinal) ? text
                : o.Id == "profile" && value[0] == KrakenSettings.Untouched ? T("Raytopus no longer interferes: the Kraken was left with a safe curve and sets its own speeds.")
                : text + T(". Written to the Kraken. In about 6 seconds it will be checked against the power it reports."));
        }
        if (p.Peripheral is { } per)
        {
            var svc = Peripherals;
            string? error = svc == null ? T("Peripherals are not being read") : await Task.Run(() => svc.Set(per.Key, o.Id, value));
            bool online = svc?.Devices.FirstOrDefault(d => d.Key == per.Key)?.Online ?? per.Online;
            if (o.Blind) return (error, text + T(". Sent. The mouse can't confirm it, check it with the pointer."));
            return (error, online ? text + T(". Confirmed by reading it back from the device.") : text + T(". Saved, it will be written when the device wakes up."));
        }
        if (p.Cooling is { IsGpu: true } gpu)
        {
            string? error = await Task.Run(() => _demoGpu is { } demo ? demo.Write(o, value) : _nvidia.Set(gpu.Name, o.Id, value));
            if (error == null)
            {
                _settings.SaveDeviceOption(NvidiaCooling.SettingsKey(gpu.Name), o.Id, value);
                ScheduleSave();
            }
            return (error, text + T(". Applied."));
        }
        if (p.Type == DeviceType.Motherboard) return (await Task.Run(() => _boardFans.Set(o.Id, value)), T($"{o.Group}: {o.Format(value)}. Confirmed by reading it back from the BIOS."));
        return (T("This product has no such setting"), "");
    }

    static bool IsAsus(Product p) => p.Id?.StartsWith("0B05:", StringComparison.Ordinal) == true || p.Name.Contains("ASUS", StringComparison.OrdinalIgnoreCase);

    static string NothingToSet(Product p)
    {
        bool corsair = p.Id is { } id && Array.Exists(Core.Native.CorsairKeyboardModel.All, m => m.UsbId == id || m.ReceiverUsbId == id);
        if (p.Peripheral is { Online: false } && !corsair) return T("The device is asleep or off. Its settings show up here when it wakes up.");
        if (p.Type == DeviceType.Motherboard)
            return !IsAsus(p) ? T("The BIOS manages the fans on this motherboard. Setting them from Windows needs a kernel driver; Raytopus doesn't use one so it won't clash with anti-cheat software in games.")
                : AsusBiosCooling.IsElevated() ? T("The motherboard's BIOS does not expose fan settings to Windows. Fans keep running on their BIOS curves.")
                : T("The motherboard keeps its fan curves in the BIOS. Windows needs administrator rights even to read them: when Raytopus runs as administrator the curves appear here and can be changed.");
        if (p.Cooling is { IsGpu: true }) return T("The graphics driver does not report any adjustable values for this card.");
        if (corsair)
            return T("Polling rate, sleep time and brightness are stored in the keyboard's own memory; Raytopus leaves them alone. Set the brightness on the keyboard with Fn + F5 and Fn + F6.");
        return p.Type switch
        {
            DeviceType.Dram => T("This memory has no settings besides its lighting. Its speed is set in the BIOS."),
            DeviceType.Mousemat => T("This mousepad has no settings besides its lighting."),
            DeviceType.LedStrip or DeviceType.Cooler when p.Light != null => T("This controller only manages lighting; the motherboard sets the speed of the connected fans."),
            DeviceType.Headset => T("The commands that manage this headset's settings are not public; for now Raytopus only sees that it is plugged in."),
            _ => T("Raytopus doesn't know of any adjustable feature on this product."),
        };
    }

    UIElement SettingsSide(Product p, int options)
    {
        var side = new StackPanel();
        side.Children.Add(PictureStage(p, 190, 20));
        var values = new List<(string, string)>();
        if (p.Peripheral is { } per)
        {
            if (!per.Online) values.Add((T("Status"), T("asleep or off")));
            if (per.Battery is { } pct) values.Add((T("Battery"), Percent(pct) + ", " + (!per.Online ? T("last reading") : per.Charging == true ? T("charging") : T("on battery"))));
            if (per.Dpi is { } dpi) values.Add((T("Sensitivity"), $"{dpi} DPI"));
            if (per.PollingRate is { } hz) values.Add((T("Polling rate"), $"{hz} Hz"));
        }
        foreach (var s in p.Cooling?.Sensors ?? new()) values.Add((s.Name + T(" temperature"), s.Text));
        foreach (var c in p.Cooling?.Channels ?? new()) values.Add((c.Name, (c.Rpm is { } r ? $"{r:0} RPM" : "–") + (c.Duty is { } d ? ", " + Percent(d) : "")));
        if (values.Count > 0)
        {
            var rows = new StackPanel();
            rows.Children.Add(new TextBlock { Text = T("Right now"), Style = (Style)FindResource("SectionLabel") });
            foreach (var (name, value) in values)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var right = new TextBlock { Text = value, FontSize = 12 };
                DockPanel.SetDock(right, Dock.Right);
                row.Children.Add(right);
                row.Children.Add(new TextBlock { Text = name, FontSize = 12, Foreground = Res("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
                rows.Children.Add(row);
            }
            if (p.Peripheral?.Note is { } note) rows.Children.Add(Paragraph(note));
            if (p.IsKraken && _kraken.CurveState is { } state) rows.Children.Add(Paragraph(state));
            Add(rows);
        }
        if (options > 0 && NotesFor(p) is { Count: > 0 } notes)
        {
            var box = new StackPanel();
            box.Children.Add(new TextBlock { Text = T("Good to know"), Style = (Style)FindResource("SectionLabel") });
            foreach (string n in notes) box.Children.Add(Paragraph(n, box.Children.Count == 1 ? 0 : 8));
            Add(box);
        }
        return side;

        void Add(UIElement content)
        {
            var card = Card(content);
            card.Margin = new Thickness(0, 12, 0, 0);
            side.Children.Add(card);
        }
    }

    List<string> NotesFor(Product p)
    {
        var notes = new List<string>();
        if (p.IsKraken)
        {
            notes.Add(T("The curve runs in the Kraken's own memory. If NZXT CAM opens, it writes its own curve; Raytopus reapplies the profile you chose every time the Kraken connects."));
            notes.Add(T("The Kraken does not report its previous curve, so the same one can't be written back. When you choose \"Leave alone\" or turn off cooling control, it gets a safe curve instead: the \"Balanced\" profile, or the power seen before Raytopus if that was higher."));
            return notes;
        }
        if (p.Peripheral is { Source: "Razer" })
        {
            notes.Add(T("Razer devices keep their settings in their own memory. If Synapse is open, it may overwrite them with its own profile."));
            if (p.Type == DeviceType.Mouse && p.Peripheral.Option("polling") is { } hz && hz.Choices.All(c => c.Value != 8000))
                notes.Add(T("This mouse supports up to 1000 Hz; 8000 Hz needs a model with HyperPolling."));
        }
        else if (p.Peripheral?.Source.StartsWith("Logitech", StringComparison.Ordinal) == true)
        {
            notes.Add(T("The mouse forgets these settings when it sleeps. Raytopus remembers the values you change and writes them back when the mouse wakes up."));
            if (_manager.RunningApps.Any(a => a.Contains("Logi", StringComparison.OrdinalIgnoreCase)))
                notes.Add(T("Logi Options+ is open: it can write its own values too. Manage each setting from only one of them."));
        }
        else if (p.Peripheral is { Source: "SteelSeries" or "ASUS" })
        {
            if (p.Peripheral.Note is { } untried) notes.Add(untried);
            notes.Add(T("Raytopus doesn't save these settings to the mouse's own memory. It remembers the values you choose and sends them again every time the mouse is connected."));
        }
        else if (p.Cooling is { IsGpu: true })
            notes.Add(T("The card forgets these settings when the PC restarts. Raytopus remembers them and writes them back if cooling control is on and it has administrator rights. When it closes, it hands the fan back to the card."));
        return notes;
    }

    Button? FixButton(Product p, DeviceOption? o)
    {
        var fix = o?.Fix ?? (p.Type == DeviceType.Motherboard && IsAsus(p) && !AsusBiosCooling.IsElevated() ? OptionFix.Elevate : OptionFix.None);
        return fix switch { OptionFix.Cooling => CoolingButton(), OptionFix.Elevate => ElevateButton(), _ => null };
    }

    Button ElevateButton()
    {
        var b = new Button { Content = T("Restart as administrator"), Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += (_, _) => RestartElevated();
        return b;
    }

    void RestartElevated()
    {
        if (!AppPaths.IsProtected(Environment.ProcessPath!) && !Dialogs.Confirm(this, T("Restart as administrator"),
                T("Raytopus is in a folder that any program on this PC can change. A harmful program could change Raytopus there and gain administrator rights with it. To avoid this, install Raytopus with its setup program, into Program Files."),
                okText: T("Restart anyway"))) return;
        Restart("runas");
    }

    void Restart(string verb = "")
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = verb, Arguments = App.WaitArg });
        }
        catch (System.ComponentModel.Win32Exception) { return; } // izin verilmedi
        ExitApp();
    }

    UIElement InfoTab(Product p)
    {
        var rows = new List<(string, string)> { (T("Name"), p.Name), (T("Type"), RgbDevice.TypeLabel(p.Type)) };
        if (p.Count > 1) rows.Add((T("Count"), T($"{p.Count} modules")));
        if (ViewOf(p) is { } v)
        {
            var d = v.Device;
            if (d.Vendor.Length > 0) rows.Add((T("Manufacturer"), d.Vendor));
            rows.Add((T("Lighting source"), SourceLabel(v)));
            rows.Add((T("LED count"), d.RealLeds.ToString()));
            if (d.Zones.Count > 0) rows.Add((T("Zones"), string.Join(", ", d.Zones.Select(z => $"{z.Name} ({z.LedCount})"))));
            if (d.ShapeName != null) rows.Add((T("Drawing"), d.ShapeName));
            if (d.Serial.Length > 0) rows.Add((T("Serial no."), d.Serial));
            if (d.Location.Length > 0) rows.Add((T("Location"), d.Location));
            rows.Add((T("Control"), $"{Plain(v.Decision.Label)}. {v.Decision.Reason}"));
        }
        else if (p.LightNote != null) rows.Add((T("Lighting"), p.LightNote));
        if (p.Id != null) rows.Add((p.Id.Length > 9 ? T("PCI ID") : T("USB ID"), p.Id));
        if (p.Peripheral is { } per)
        {
            rows.Add((per.Options.Count > 0 ? T("Settings source") : T("Battery source"), per.Source));
            rows.Add((T("Status"), per.State));
            if (per.Firmware != null) rows.Add((T("Firmware"), per.Firmware));
            if (per.Serial != null) rows.Add((T("Serial no. (device)"), per.Serial));
        }
        if (p.Cooling is { } c)
        {
            rows.Add((T("Temperature source"), c.Source));
            if (c.Note != null) rows.Add((T("Note"), c.Note));
        }
        if (p.IsKraken && _kraken.Firmware is { Length: > 0 } fw) rows.Add((T("Firmware"), fw));
        rows.Add((T("Raytopus key"), p.Key));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var k = new TextBlock { Text = rows[i].Item1, Foreground = Res("Muted"), FontSize = 12, Margin = new Thickness(0, 7, 12, 7) };
            var value = new TextBlock { Text = rows[i].Item2, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 7) };
            Grid.SetRow(k, i);
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            grid.Children.Add(k);
            grid.Children.Add(value);
            if (i == rows.Count - 1) continue;
            var line = new Border { Height = 1, Background = Res("Line"), VerticalAlignment = VerticalAlignment.Bottom };
            Grid.SetRow(line, i);
            Grid.SetColumnSpan(line, 2);
            grid.Children.Add(line);
        }
        var card = Card(grid, 20);
        return card;
    }
}
