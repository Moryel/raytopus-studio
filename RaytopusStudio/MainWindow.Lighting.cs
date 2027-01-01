using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Input;
using RaytopusStudio.Core.Lighting;
using RaytopusStudio.Imza;
using LightEffect = RaytopusStudio.Core.Effect;

namespace RaytopusStudio;

public partial class MainWindow
{
    static readonly (BlendMode Mode, string Label, string Hint)[] BlendOptions =
    {
        (BlendMode.Normal, T("Normal", "blend"), T("Paints over the layers below.")),
        (BlendMode.Add, T("Add"), T("Adds the colors together and brightens what's below.")),
        (BlendMode.Lighten, T("Lighten"), T("Takes the brighter value in each channel.")),
        (BlendMode.Screen, T("Screen"), T("A soft brightening.")),
        (BlendMode.Multiply, T("Multiply"), T("Tints or masks the layer below.")),
    };

    static readonly (ExitBehavior Value, string Label, string Hint)[] ExitOptions =
    {
        (ExitBehavior.Restore, T("Previous mode"), T("Devices go back to the mode they were in before Raytopus opened.")),
        (ExitBehavior.Keep, T("Last color"), T("The last colors stay on the devices.")),
        (ExitBehavior.Off, T("Turn off"), T("The lights are switched off.")),
    };

    readonly LightingEngine _engine = new();
    DispatcherTimer? _saveTimer;
    int _layerIdx;
    bool _syncing;
    int _colorSlot = 1, _stopIdx;

    LightingProfile Profile => _settings.Active;
    LightLayer? Layer => _layerIdx >= 0 && _layerIdx < Profile.Layers.Count ? Profile.Layers[_layerIdx] : null;
    double Now => _loop.Now;

    bool _lightsOn = true;

    void LoadEngine(bool crossfade)
    {
        var p = Profile;
        if (!_lightsOn) (p = p.Clone(p.Name)).Brightness = 0;
        _engine.Load(p, Now, crossfade);
        _loop.Wake();
    }

    void SetLights(bool on)
    {
        _lightsOn = on;
        LoadEngine(crossfade: true);
        Core.Diagnostics.Log.Info("Lighting", on ? "Lights turned on" : "Lights turned off");
    }

    void InitLighting()
    {
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); _settings.Save(); };

        BuildOptionButtons(SideTabs, new[] { ((object)0, T("Lighting")), ((object)1, T("Layout")) }, v => SetSide((int)v));
        BuildSwatches();
        BuildOptionButtons(BlendButtons, BlendOptions.Select(b => ((object)b.Mode, b.Label)), v =>
        {
            if (Layer == null) return;
            Layer.Blend = (BlendMode)v;
            RenderBlend();
            ProfileEdited(structure: false);
        });
        BuildOptionButtons(ExitButtons, ExitOptions.Select(b => ((object)b.Value, b.Label)), v =>
        {
            _settings.OnExit = (ExitBehavior)v;
            RenderExit();
            ScheduleSave();
        });
        StopCanvas.SizeChanged += (_, _) => PositionStops();
        ProfileMenuButton.Content = Icons.Make(Icons.More, 16, fill: true);
        AddGroupButton.Content = Icons.Make(Icons.Folder, 15);
        AddEffectButton.Content = Icons.Make(Icons.Plus, 15);
        PropResetButton.Content = Icons.Make(Icons.Reset, 15);
        PropTitle.FontSize = 15;
        BuildEffectGrid();
        StudioSide.SizeChanged += (_, e) => EffectScroll.Height = Math.Min(404, Math.Max(e.NewSize.Height - 406, e.NewSize.Height * .4));
        InitStudio();
        DarkOnSleepBox.IsChecked = _settings.DarkOnSleep;
        _layerIdx = Profile.Layers.Count - 1;
        LoadEngine(crossfade: false);
        SetSide(0);
        RenderProfiles();
        RenderLayers();
        RenderExit();
        ResetHistory();
        UpdateInputs();
    }

    void SetSide(int side)
    {
        if (_page is Page.Studio or Page.Devices && _page != (side == 1 ? Page.Devices : Page.Studio))
        {
            ShowPage(side == 1 ? Page.Devices : Page.Studio);
            return;
        }
        HighlightOptions(SideTabs, side);
        StudioSide.Visibility = side == 0 ? Visibility.Visible : Visibility.Collapsed;
        DeviceSide.Visibility = side == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ScheduleSave()
    {
        _saveTimer!.Stop();
        _saveTimer.Start();
    }

    void ProfileEdited(bool structure)
    {
        _lightsOn = true; // değişikliğin sonucu görünsün
        LoadEngine(crossfade: false);
        if (structure) RenderLayers();
        else RenderLayerRows();
        ScheduleSave();
        QueueHistory();
        UpdateInputs();
    }

    void RenderProfiles()
    {
        var pd = new DockPanel();
        var chev = Icons.Make(Icons.ChevronDown, Res("Muted"), 14);
        DockPanel.SetDock(chev, Dock.Right);
        pd.Children.Add(chev);
        pd.Children.Add(new TextBlock { Text = Profile.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        ProfileButton.Content = pd;
        _syncing = true;
        BrightSlider.Value = Profile.Brightness * 100;
        _syncing = false;
        ImzaText.SetBar(BrightValue, Profile.Brightness * 100, 20, Percent(Profile.Brightness * 100));
    }

    void SwitchProfile(string name, bool wake = true)
    {
        if (name == _settings.ActiveProfile) return;
        _lightsOn |= wake;
        _settings.ActiveProfile = name;
        _layerIdx = Profile.Layers.Count - 1;
        _sel.Clear();
        LoadEngine(crossfade: true);
        RenderProfiles();
        RenderLayers();
        ScheduleSave();
        ResetHistory();
        UpdateInputs();
    }

    string UniqueName(string baseName)
    {
        string name = baseName;
        for (int i = 2; _settings.Profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); i++) name = $"{baseName} {i}";
        return name;
    }

    void AddProfile(LightingProfile p)
    {
        _settings.Profiles.Add(p);
        SwitchProfile(p.Name);
    }

    void Bright_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BrightValue != null) ImzaText.SetBar(BrightValue, e.NewValue, 20, Percent(e.NewValue));
        if (_syncing || _saveTimer == null) return;
        Profile.Brightness = e.NewValue / 100;
        ProfileEdited(structure: false);
    }

    void RenderLayers()
    {
        RenderLayerRows();
        RenderProps();
        RefreshLedMarks();
    }

    static string LayerName(LightLayer l) => string.IsNullOrWhiteSpace(l.Name) ? LightEffect.ById(l.EffectId).Name : l.Name!;

    string TargetSummary(LightLayer l)
    {
        if (l.IsPaint) return T($"{l.Paint.Count} LEDs painted");
        if (l.Targets.Count == 0) return T("All LEDs");
        int whole = 0, leds = 0;
        var devices = new HashSet<string>();
        foreach (var t in l.Targets)
        {
            if (LightLayer.TryParseLedKey(t, out var k, out _)) { leds++; devices.Add(k); }
            else { whole++; devices.Add(t); }
        }
        if (whole > 0 && leds == 0) return T($"{whole} devices");
        return devices.Count == 1 ? T($"{leds} LEDs") : T($"{devices.Count} devices, {leds} LEDs");
    }

    void RenderLayerRows()
    {
        LayerList.Children.Clear();
        var shown = new HashSet<string>();
        foreach (var g in Profile.Groups.Where(g => Profile.Layers.All(l => l.Group != g.Name)))
            LayerList.Children.Add(GroupRow(g));
        for (int i = Profile.Layers.Count - 1; i >= 0; i--)
        {
            var l = Profile.Layers[i];
            var group = l.Group == null ? null : Profile.Groups.FirstOrDefault(g => g.Name == l.Group);
            if (group != null && shown.Add(group.Name)) LayerList.Children.Add(GroupRow(group));
            if (group is { Collapsed: true }) continue;
            LayerList.Children.Add(LayerRow(i, l, group != null));
        }
        if (LayerList.Children.Count == 0)
            LayerList.Children.Add(new TextBlock { Text = T("Add an effect from below."), FontSize = 12, Foreground = Res("Muted"), Margin = new Thickness(2, 6, 0, 0) });
    }

    Border GroupRow(LightGroup g)
    {
        var dock = new DockPanel();
        var eye = SmallButton(g.Visible ? Icons.Eye : Icons.EyeOff, T("Show / hide group"), true, () => { g.Visible = !g.Visible; ProfileEdited(true); });
        DockPanel.SetDock(eye, Dock.Right);
        dock.Children.Add(eye);
        var chevron = Icons.Make(g.Collapsed ? Icons.ChevronRight : Icons.ChevronDown, Res("Muted"), 14);
        chevron.Margin = new Thickness(0, 0, 6, 0);
        DockPanel.SetDock(chevron, Dock.Left);
        dock.Children.Add(chevron);
        var folder = Icons.Make(Icons.Folder, Res("Muted"), 15);
        folder.Margin = new Thickness(0, 0, 7, 0);
        DockPanel.SetDock(folder, Dock.Left);
        dock.Children.Add(folder);
        dock.Children.Add(new TextBlock { Text = g.Name, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Opacity = g.Visible ? 1 : .45 });
        var row = new Border { Padding = new Thickness(6, 3, 4, 3), Margin = new Thickness(0, 2, 0, 3), CornerRadius = new CornerRadius(5), Background = Res("Raised"), Child = dock, Cursor = Cursors.Hand };
        row.MouseLeftButtonUp += (_, _) => { g.Collapsed = !g.Collapsed; RenderLayerRows(); ScheduleSave(); };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowMenu(row,
                (T("Rename"), () => RenameGroup(g)),
                (T("Duplicate"), () => DuplicateGroup(g)),
                (null, null),
                (T("Delete group (layers stay)"), () => { foreach (var l in Profile.Layers.Where(l => l.Group == g.Name)) l.Group = null; Profile.Groups.Remove(g); ProfileEdited(true); }));
        };
        return row;
    }

    void RenameGroup(LightGroup g)
    {
        var n = Ask(T("Group name"), g.Name);
        if (string.IsNullOrWhiteSpace(n) || Profile.Groups.Any(x => x != g && x.Name == n)) return;
        foreach (var l in Profile.Layers.Where(l => l.Group == g.Name)) l.Group = n;
        g.Name = n;
        ProfileEdited(true);
    }

    void DuplicateGroup(LightGroup g)
    {
        string name = g.Name + T(" copy");
        Profile.Groups.Add(new LightGroup { Name = name, Visible = g.Visible });
        foreach (var l in Profile.Layers.Where(l => l.Group == g.Name).ToList())
        {
            var c = l.Clone();
            c.Group = name;
            Profile.Layers.Add(c);
        }
        _layerIdx = Profile.Layers.Count - 1;
        ProfileEdited(true);
    }

    Border LayerRow(int idx, LightLayer l, bool indented)
    {
        bool sel = idx == _layerIdx;
        var fx = LightEffect.ById(l.EffectId);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(SmallButton(Icons.Up, T("Move up (the top layer shows in front)"), idx < Profile.Layers.Count - 1, () => MoveLayer(idx, 1)));
        buttons.Children.Add(SmallButton(Icons.Down, T("Move down"), idx > 0, () => MoveLayer(idx, -1)));
        var eye = new StackPanel { Orientation = Orientation.Horizontal };
        eye.Children.Add(Toggle(Icons.Solo, T("Solo: show only this layer"), l.Solo, () => { l.Solo = !l.Solo; ProfileEdited(true); }));
        eye.Children.Add(Toggle(l.Enabled ? Icons.Eye : Icons.EyeOff, l.Enabled ? T("Hide layer") : T("Show layer"), !l.Enabled, () => { l.Enabled = !l.Enabled; ProfileEdited(true); }, off: true));
        eye.Children.Add(SmallButton(Icons.Clear, T("Delete layer (Delete)"), true, () => RemoveLayer(idx)));
        var icon = new EffectIcon(fx, l, 32, 18, colored: true) { Margin = new Thickness(0, 0, 4, 0), Opacity = l.Enabled ? 1 : .4 };
        var text = new StackPanel { Margin = new Thickness(0, 0, 4, 0), Opacity = l.Enabled ? 1 : .4, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = LayerName(l), FontSize = 13, FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = TargetSummary(l), FontSize = 11, Foreground = Res("Muted"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) });
        var dock = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left); DockPanel.SetDock(eye, Dock.Right); DockPanel.SetDock(buttons, Dock.Right);
        dock.Children.Add(icon); dock.Children.Add(eye); dock.Children.Add(buttons); dock.Children.Add(text);
        var row = new Border
        {
            CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 6, 4, 6), Margin = new Thickness(indented ? 14 : 0, 0, 0, 3),
            BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Child = dock,
            Background = sel ? Res("SelBg") : Brushes.Transparent, BorderBrush = sel ? Res("Accent") : Brushes.Transparent,
        };
        buttons.Visibility = sel ? Visibility.Visible : Visibility.Collapsed;
        if (!sel)
        {
            row.MouseEnter += (_, _) => { buttons.Visibility = Visibility.Visible; row.Background = Res("Raised"); };
            row.MouseLeave += (_, _) => { buttons.Visibility = Visibility.Collapsed; row.Background = Brushes.Transparent; };
        }
        row.MouseEnter += (_, _) => icon.Alive = true;
        row.MouseLeave += (_, _) => icon.Alive = false;
        row.MouseLeftButtonUp += (_, _) => SelectLayer(idx);
        row.MouseRightButtonUp += (_, e) => { e.Handled = true; SelectLayer(idx); LayerMenu(row, idx, l); };
        return row;
    }

    Border Toggle(string icon, string tip, bool on, Action click, bool off = false)
    {
        var color = on ? (off ? Res("Hint") : Res("Accent")) : Res("Muted");
        var b = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(4), Cursor = Cursors.Hand, ToolTip = tip,
            Background = on && !off ? Res("AccentSoft") : Brushes.Transparent,
            Child = Icons.Make(icon, color, 15),
        };
        b.MouseEnter += (_, _) => { if (!(on && !off)) b.Background = Res("RaisedHover"); };
        b.MouseLeave += (_, _) => b.Background = on && !off ? Res("AccentSoft") : Brushes.Transparent;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    Brush LayerSwatch(LightLayer l, LightEffect fx)
    {
        Color C(string hex) => Rgb.TryParseHex(hex, out var c) ? Color.FromRgb(c.R, c.G, c.B) : Colors.Gray;
        if (l.IsPaint) return Res("Raised");
        switch (fx.Colors)
        {
            case ColorKind.Stops:
                var stops = l.Stops.Count >= 2 ? l.Stops.Select(s => (s.Pos, s.Color)).ToList()
                    : fx.DefaultStops.Select((c, i) => (i / (double)(fx.DefaultStops.Count - 1), c)).ToList();
                var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                foreach (var (p, c) in stops.OrderBy(s => s.Item1)) g.GradientStops.Add(new GradientStop(C(c), p));
                return g;
            case ColorKind.Two:
                bool second = !fx.Params.Any(p => p.Key == "colors") || ParamValue(l, fx.Params.First(p => p.Key == "colors")) >= .5;
                if (!second) return new SolidColorBrush(C(l.Color1));
                return new LinearGradientBrush(new GradientStopCollection
                {
                    new(C(l.Color1), 0), new(C(l.Color1), .5), new(C(l.Color2), .5), new(C(l.Color2), 1),
                }, new Point(0, 0), new Point(1, 1));
            case ColorKind.Single:
                return new SolidColorBrush(C(l.Color1));
            default:
                return Res("Raised");
        }
    }

    Brush LayerColor(LightLayer l, LightEffect fx)
    {
        string? hex = fx.Colors switch
        {
            ColorKind.Stops => l.Stops.Count > 0 ? l.Stops[0].Color : fx.DefaultStops[0],
            ColorKind.Single or ColorKind.Two => l.Color1,
            _ => null,
        };
        if (hex == null || !Rgb.TryParseHex(hex, out var c)) return Res("LineStrong");
        return new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
    }

    void BuildEffectGrid()
    {
        EffectGrid.Children.Clear();
        foreach (var row in EffectGroups.SelectMany(g => g.Ids).Chunk(4))
        {
            var line = new UniformGrid { Columns = 4 };
            foreach (var id in row) line.Children.Add(EffectTile(LightEffect.ById(id)));
            EffectGrid.Children.Add(line);
        }
    }

    Border EffectTile(LightEffect fx)
    {
        var icon = new EffectIcon(fx, NewLayer(fx), 48, 26) { HorizontalAlignment = HorizontalAlignment.Center };
        var name = new TextBlock
        {
            Text = fx.Name, FontSize = 12, Foreground = Res("Muted"), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0), LineHeight = 14, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        };
        var tile = new Border
        {
            Padding = new Thickness(0, 2, 0, 4), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = fx.Description,
            Child = new StackPanel { Children = { icon, name } },
        };
        tile.MouseEnter += (_, _) => { icon.Alive = true; name.Foreground = Res("Text"); };
        tile.MouseLeave += (_, _) => { icon.Alive = icon.Down = false; name.Foreground = Res("Muted"); };
        tile.MouseLeftButtonDown += (_, _) => icon.Down = true;
        tile.MouseLeftButtonUp += (_, _) => { icon.Down = false; PickEffect(fx); };
        return tile;
    }

    void SelectLayer(int idx)
    {
        _layerIdx = idx;
        _stopIdx = 0;
        _colorSlot = 1;
        RenderLayers();
    }

    void LayerMenu(UIElement at, int idx, LightLayer l)
    {
        var items = new List<(string?, Action?)>
        {
            (T("Rename"), () => { var n = Ask(T("Layer name"), LayerName(l)); if (n != null) { l.Name = n.Trim().Length == 0 ? null : n.Trim(); ProfileEdited(true); } }),
            (T("Duplicate"), () => DuplicateLayer(idx)),
            (T("Change effect…"), () => ShowEffectMenu(at, true)),
            (null, null),
        };
        foreach (var g in Profile.Groups.Where(g => g.Name != l.Group))
            items.Add((T($"Move to group: {g.Name}"), () => { l.Group = g.Name; ProfileEdited(true); }));
        if (l.Group != null) items.Add((T("Remove from group"), () => { l.Group = null; ProfileEdited(true); }));
        items.Add((T("Move to a new group"), () => { var g = NewGroup(); l.Group = g.Name; ProfileEdited(true); }));
        items.Add((null, null));
        items.Add((T("Delete"), () => RemoveLayer(idx)));
        ShowMenu(at, items.ToArray());
    }

    LightGroup NewGroup()
    {
        string name = T("Group");
        for (int i = 2; Profile.Groups.Any(g => g.Name == name); i++) name = T($"Group {i}");
        var g = new LightGroup { Name = name };
        Profile.Groups.Add(g);
        return g;
    }

    void AddGroup_Click(object sender, RoutedEventArgs e) { NewGroup(); ProfileEdited(true); }

    Border SmallButton(string icon, string tip, bool enabled, Action click)
    {
        var b = new Border
        {
            Width = 24, Height = 26, CornerRadius = new CornerRadius(4), Background = Brushes.Transparent,
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow, ToolTip = tip, Opacity = enabled ? 1 : .25,
            Child = Icons.Make(icon, Res("Muted"), 15),
        };
        if (enabled)
        {
            b.MouseEnter += (_, _) => b.Background = Res("RaisedHover");
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        }
        return b;
    }

    void MoveLayer(int idx, int dir)
    {
        int to = idx + dir;
        if (to < 0 || to >= Profile.Layers.Count) return;
        (Profile.Layers[idx], Profile.Layers[to]) = (Profile.Layers[to], Profile.Layers[idx]);
        _layerIdx = to;
        ProfileEdited(true);
    }

    void DuplicateLayer(int idx)
    {
        var c = Profile.Layers[idx].Clone();
        if (c.Name != null) c.Name += T(" copy");
        Profile.Layers.Insert(idx + 1, c);
        _layerIdx = idx + 1;
        ProfileEdited(true);
    }

    void RemoveLayer(int idx)
    {
        string name = LayerName(Profile.Layers[idx]);
        Profile.Layers.RemoveAt(idx);
        if (idx < _layerIdx) _layerIdx--;
        _layerIdx = Math.Min(_layerIdx, Profile.Layers.Count - 1);
        ProfileEdited(true);
        Note(T($"{name} deleted. Press Ctrl+Z to undo."));
    }

    static readonly (string Title, string[] Ids)[] EffectGroups =
    {
        (T("Basic"), new[] { "static", "gradient", "breathing", "spectrum" }),
        (T("Motion"), new[] { "rainbow-wave", "color-wave", "wheel", "ripple", "spiral", "scanner", "chase", "radar", "heartbeat", "mosaic", "plasma" }),
        (T("Nature"), new[] { "rain", "lightning", "ocean", "aurora", "fire", "lava", "starlight", "fireflies", "meteor", "fireworks" }),
        (T("Reactive"), new[] { "reactive", "key-ripple", "key-cross", "audio-meter", "audio-pulse", "ambient", RaytopusStudio.Core.ScreenMirrorEffect.EffectId }),
        (T("Your own"), new[] { RaytopusStudio.Core.VideoEffect.EffectId, "paint" }),
    };

    void ShowEffectMenu(UIElement at, bool replace)
    {
        var menu = new ContextMenu { PlacementTarget = at, Placement = PlacementMode.Bottom };
        foreach (var (title, ids) in EffectGroups)
        {
            menu.Items.Add(new MenuItem { Header = title, IsEnabled = false });
            foreach (var id in ids)
            {
                var fx = LightEffect.ById(id);
                var item = new MenuItem { Header = Icons.EffectWithText(fx.Id, fx.Name) };
                item.Click += (_, _) => AddOrReplaceEffect(fx, replace);
                menu.Items.Add(item);
            }
        }
        menu.IsOpen = true;
    }

    void AddEffect_Click(object sender, RoutedEventArgs e) => ShowEffectMenu(AddEffectButton, false);

    void Section_Click(object sender, MouseButtonEventArgs e)
    {
        var header = (Border)sender;
        if (FindName((string)header.Tag) is not FrameworkElement body) return;
        bool open = body.Visibility != Visibility.Visible;
        body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ((TextBlock)((DockPanel)header.Child).Children[0]).Text = open ? "−" : "+";
    }

    static LightLayer NewLayer(LightEffect fx)
    {
        var l = new LightLayer { EffectId = fx.Id };
        if (fx.Id == "starlight") (l.Color1, l.Color2, l.Blend) = ("#FFFFFF", "#000000", BlendMode.Add);
        if (fx.Id is "reactive" or "key-cross") l.Color1 = "#FFFFFF";
        if (fx.Id == "lightning") (l.Color1, l.Color2) = ("#E6F0FF", "#3040A0");
        if (fx.Id == "meteor") (l.Color1, l.Color2) = ("#FFFFFF", "#3060FF");
        if (fx.Id == "fireflies") l.Color1 = "#D2FF3C";
        if (fx.Id == "heartbeat") l.Color1 = "#FF1428";
        if (fx.Id == "radar") l.Color1 = "#00FF50";
        return l;
    }

    // başka LED'ler seçiliyse efekt onlara ayrı katman olarak gider
    void PickEffect(LightEffect fx)
    {
        bool replace = Layer != null && (_sel.Count == 0 || _sel.SetEquals(Layer.Targets));
        if (!replace || Layer!.EffectId != fx.Id) AddOrReplaceEffect(fx, replace);
    }

    void AddOrReplaceEffect(LightEffect fx, bool replace = false)
    {
        if (replace && Layer != null)
        {
            // kullanıcı rengi değiştirmediyse yeni efekt kendi renkleriyle gelir; yıldız ışığının siyahı ve karışımı öteki efektleri karartır
            var old = NewLayer(LightEffect.ById(Layer.EffectId));
            if (fx.Id == "starlight" || Layer.EffectId == "starlight" || (Layer.Color1, Layer.Color2) == (old.Color1, old.Color2))
            {
                var fresh = NewLayer(fx);
                (Layer.Color1, Layer.Color2) = (fresh.Color1, fresh.Color2);
                if (fx.Id == "starlight" || Layer.EffectId == "starlight") Layer.Blend = fresh.Blend;
            }
            Layer.EffectId = fx.Id;
            Layer.Params.Clear();
            Layer.Stops.Clear();
            Layer.Name = null;
        }
        else
        {
            var l = NewLayer(fx);
            l.Targets = _sel.ToList();
            _layerIdx = Profile.Add(l);
        }
        _stopIdx = 0;
        _colorSlot = 1;
        ProfileEdited(true);
        if (IsRealRun && fx.Id == RaytopusStudio.Core.VideoEffect.EffectId && Layer is { Clip: null } added) PickClip(added);
    }

    async void PickClip(LightLayer l)
    {
        var d = new OpenFileDialog
        {
            Title = T("Choose a video, GIF or picture"),
            Filter = T("Video and pictures") + "|*.mp4;*.m4v;*.mov;*.mkv;*.webm;*.avi;*.wmv;*.gif;*.png;*.jpg;*.jpeg;*.bmp|" + T("All files") + "|*.*",
        };
        if (d.ShowDialog(this) != true) return;
        string name = System.IO.Path.GetFileName(d.FileName);
        Note(T($"Reading the colors of {name}…"));
        try
        {
            string id = await Task.Run(() => ClipReader.Read(d.FileName).Save());
            if (!Profile.Layers.Contains(l)) return;
            (l.Clip, l.ClipName) = (id, name);
            ProfileEdited(true);
            Note(T($"{name} is ready. Raytopus keeps only its colors; you can move or delete the file."));
        }
        catch (Exception ex)
        {
            Log.Warn("Studio", "Could not read the video: " + ex.Message);
            Note(T($"Could not read {name}: {ex.Message}"));
        }
    }

    FrameworkElement ClipPicker(LightLayer l)
    {
        bool lost = l.Clip != null && LightClip.Find(l.Clip) == null;
        var box = new StackPanel { Margin = new Thickness(0, 8, 0, 4) };
        box.Children.Add(new TextBlock
        {
            Text = lost ? T("This video is not on this PC. Choose it again.") : l.Clip == null ? T("No video chosen yet") : l.ClipName ?? T("Video"),
            FontSize = 12, Foreground = Res(lost ? "Warn" : "Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
        });
        var pick = new Button { Content = T("Choose video…"), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = T("The first 60 seconds are used, without sound") };
        pick.Click += (_, _) => PickClip(l);
        box.Children.Add(pick);
        return box;
    }

    void BuildSwatches()
    {
        foreach (var hex in SwatchColors)
        {
            Rgb.TryParseHex(hex, out var c);
            var sw = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 2, 2),
                Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)), Cursor = Cursors.Hand, ToolTip = hex,
                BorderBrush = Res("Line"), BorderThickness = new Thickness(1),
            };
            sw.MouseLeftButtonUp += (_, _) => SetColor(c);
            Swatches1.Children.Add(sw);
        }
    }

    public void BuildOptionButtons(UniformGrid grid, IEnumerable<(object Value, string Label)> options, Action<object> click)
    {
        foreach (var (value, label) in options)
        {
            var b = new Border
            {
                Tag = value, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
                Padding = new Thickness(2, 5, 2, 5), MinHeight = 30, Cursor = Cursors.Hand,
                Child = new TextBlock { Text = label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
            };
            b.MouseLeftButtonUp += (_, _) => click(value);
            grid.Children.Add(b);
        }
    }

    void HighlightOptions(UniformGrid grid, object selected)
    {
        foreach (Border b in grid.Children)
        {
            bool sel = Equals(b.Tag, selected);
            b.Background = sel ? Res("SelBg") : Res("Raised");
            b.BorderBrush = sel ? Res("Accent") : Res("Raised");
            b.Margin = new Thickness(0, 0, 2, 2);
            ((TextBlock)b.Child).FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    TextBlock SectionTitle(string t) => new() { Text = t, FontSize = 12, Foreground = Res("Muted"), Margin = new Thickness(0, 10, 0, 4) };

    void RenderProps()
    {
        var l = Layer;
        PropBody.Visibility = l != null ? Visibility.Visible : Visibility.Collapsed;
        NoLayerHint.Visibility = l != null ? Visibility.Collapsed : Visibility.Visible;
        PropTitle.Text = l == null ? T("Effect") : LayerName(l);
        if (l == null) return;
        var fx = LightEffect.ById(l.EffectId);
        PropDesc.Text = fx.Description;
        RenderColors(l, fx);
        RenderParams(l, fx);
        RenderPlayback(l, fx);

        _syncing = true;
        OpacitySlider.Value = l.Opacity * 100;
        _syncing = false;
        ImzaText.SetBar(OpacityValue, l.Opacity * 100, 20, Percent(l.Opacity * 100));
        RenderBlend();
        TargetInfo.Text = TargetSummary(l);
        TargetAll.Visibility = l.Targets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void RenderBlend()
    {
        if (Layer == null) return;
        HighlightOptions(BlendButtons, Layer.Blend);
        BlendHint.Text = BlendOptions.First(b => b.Mode == Layer.Blend).Hint;
    }

    void TargetAll_Click(object sender, RoutedEventArgs e)
    {
        if (Layer == null) return;
        Layer.Targets.Clear();
        ProfileEdited(true);
    }

    void Opacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityValue != null) ImzaText.SetBar(OpacityValue, e.NewValue, 20, Percent(e.NewValue));
        if (_syncing || Layer == null || _saveTimer == null) return;
        Layer.Opacity = e.NewValue / 100;
        ProfileEdited(false);
    }

    void PropReset_Click(object sender, RoutedEventArgs e) => ResetLayerEffect();

    void ResetLayerEffect()
    {
        if (Layer == null) return;
        Layer.Params.Clear();
        Layer.Stops.Clear();
        Layer.Speed = 1;
        Layer.RandomColors = false;
        Layer.Start = PlaybackStart.Always;
        Layer.End = PlaybackEnd.Loop;
        ProfileEdited(true);
    }

    void RenderColors(LightLayer l, LightEffect fx)
    {
        ColorPanel.Visibility = fx.Colors == ColorKind.None ? Visibility.Collapsed : Visibility.Visible;
        StopEditor.Visibility = fx.Colors == ColorKind.Stops ? Visibility.Visible : Visibility.Collapsed;
        ColorSlots.Children.Clear();
        RandomRow.Visibility = fx.SupportsRandom ? Visibility.Visible : Visibility.Collapsed;
        RandomBox.IsChecked = l.RandomColors;
        ColorPick.Visibility = l.RandomColors ? Visibility.Collapsed : Visibility.Visible;
        if (fx.Colors == ColorKind.Two)
        {
            bool second = !fx.Params.Any(p => p.Key == "colors") || ParamValue(l, fx.Params.First(p => p.Key == "colors")) >= .5;
            if (!second) _colorSlot = 1;
            ColorSlots.Children.Add(SlotChip(1, l.Color1));
            if (second) ColorSlots.Children.Add(SlotChip(2, l.Color2));
        }
        if (fx.Colors == ColorKind.Stops) RenderStops(l, fx);
        UpdateColorUi();
    }

    Border SlotChip(int slot, string hex)
    {
        Rgb.TryParseHex(hex, out var c);
        var chip = new Border
        {
            Width = 40, Height = 24, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand,
            Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)), BorderThickness = new Thickness(_colorSlot == slot ? 2 : 1),
            BorderBrush = _colorSlot == slot ? Res("Text") : Res("Line"), ToolTip = T($"Color {slot}"),
        };
        chip.MouseLeftButtonUp += (_, _) => { _colorSlot = slot; if (Layer != null) RenderColors(Layer, LightEffect.ById(Layer.EffectId)); };
        return chip;
    }

    void EnsureStops(LightLayer l, LightEffect fx)
    {
        if (l.Stops.Count >= 2) return;
        var src = fx.DefaultStops;
        l.Stops = src.Select((c, i) => new ColorStop { Pos = i / (double)(src.Count - 1), Color = c }).ToList();
    }

    void RenderStops(LightLayer l, LightEffect fx)
    {
        var shown = l.Stops.Count >= 2 ? l.Stops : fx.DefaultStops.Select((c, i) => new ColorStop { Pos = i / (double)(fx.DefaultStops.Count - 1), Color = c }).ToList();
        var grad = new LinearGradientBrush { StartPoint = new Point(0, .5), EndPoint = new Point(1, .5) };
        foreach (var s in shown.OrderBy(s => s.Pos))
        {
            Rgb.TryParseHex(s.Color, out var c);
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(c.R, c.G, c.B), s.Pos));
        }
        StopBar.Background = grad;
        StopCanvas.Children.Clear();
        _stopIdx = Math.Clamp(_stopIdx, 0, Math.Max(0, l.Stops.Count - 1));
        for (int i = 0; i < l.Stops.Count; i++)
        {
            int idx = i;
            var s = l.Stops[i];
            Rgb.TryParseHex(s.Color, out var c);
            var h = new Border
            {
                Width = 16, Height = 30, CornerRadius = new CornerRadius(4), Cursor = Cursors.SizeWE,
                Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)),
                BorderBrush = i == _stopIdx ? Res("Text") : Res("Bg"), BorderThickness = new Thickness(2),
            };
            h.Tag = s;
            h.MouseLeftButtonDown += (_, e) => { _stopIdx = idx; h.CaptureMouse(); e.Handled = true; UpdateColorUi(); };
            h.MouseMove += (_, e) =>
            {
                if (!h.IsMouseCaptured) return;
                s.Pos = Math.Clamp(e.GetPosition(StopCanvas).X / Math.Max(1, StopCanvas.ActualWidth), 0, 1);
                Canvas.SetLeft(h, s.Pos * StopCanvas.ActualWidth - 8);
                LoadEngine(crossfade: false);
            };
            h.MouseLeftButtonUp += (_, e) => { h.ReleaseMouseCapture(); e.Handled = true; ProfileEdited(true); };
            StopCanvas.Children.Add(h);
        }
        PositionStops();
        StopDelete.IsEnabled = l.Stops.Count > 2;
        StopReset.IsEnabled = l.Stops.Count > 0;
    }

    void PositionStops()
    {
        foreach (Border h in StopCanvas.Children)
            if (h.Tag is ColorStop s) Canvas.SetLeft(h, s.Pos * StopCanvas.ActualWidth - 8);
    }

    void StopBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var l = Layer;
        if (l == null) return;
        var fx = LightEffect.ById(l.EffectId);
        EnsureStops(l, fx);
        double pos = Math.Clamp(e.GetPosition(StopCanvas).X / Math.Max(1, StopCanvas.ActualWidth), 0, 1);
        var lut = LightingEngine.BuildLut(l.Stops, false);
        l.Stops.Add(new ColorStop { Pos = pos, Color = lut[(int)(pos * 255)].ToHex() });
        _stopIdx = l.Stops.Count - 1;
        ProfileEdited(true);
    }

    void StopDelete_Click(object sender, RoutedEventArgs e)
    {
        if (Layer is not { } l || l.Stops.Count <= 2) return;
        l.Stops.RemoveAt(Math.Clamp(_stopIdx, 0, l.Stops.Count - 1));
        _stopIdx = 0;
        ProfileEdited(true);
    }

    void StopReset_Click(object sender, RoutedEventArgs e)
    {
        if (Layer == null) return;
        Layer.Stops.Clear();
        ProfileEdited(true);
    }

    void Random_Click(object sender, RoutedEventArgs e)
    {
        if (Layer == null) return;
        Layer.RandomColors = RandomBox.IsChecked == true;
        ProfileEdited(true);
    }

    string CurrentColor(LightLayer l)
    {
        var fx = LightEffect.ById(l.EffectId);
        if (fx.Colors == ColorKind.Stops) return l.Stops.Count > _stopIdx ? l.Stops[_stopIdx].Color : fx.DefaultStops[0];
        return _colorSlot == 2 ? l.Color2 : l.Color1;
    }

    void SetColor(Rgb c)
    {
        if (Layer is not { } l) return;
        var fx = LightEffect.ById(l.EffectId);
        if (fx.Colors == ColorKind.Stops)
        {
            EnsureStops(l, fx);
            l.Stops[Math.Clamp(_stopIdx, 0, l.Stops.Count - 1)].Color = c.ToHex();
        }
        else if (_colorSlot == 2) l.Color2 = c.ToHex();
        else l.Color1 = c.ToHex();
        ProfileEdited(true);
    }

    void UpdateColorUi()
    {
        if (Layer is not { } l) return;
        Rgb.TryParseHex(CurrentColor(l), out var c);
        Preview1.Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
        Hex1.Text = c.ToHex();
    }

    void Hex_Changed(object sender, RoutedEventArgs e)
    {
        if (Layer is { } l && Rgb.TryParseHex(Hex1.Text, out var c))
        {
            Rgb.TryParseHex(CurrentColor(l), out var cur);
            if (c != cur) SetColor(c);
        }
        else UpdateColorUi();
    }

    void Hex_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        Hex_Changed(sender, e);
        Keyboard.ClearFocus();
    }

    static double ParamValue(LightLayer l, ParamDef p) =>
        l.Params.TryGetValue(p.Key, out var v) ? v : p.Key == "speed" ? l.Speed : p.Default;

    void SetParam(LightLayer l, ParamDef p, double v)
    {
        l.Params[p.Key] = v;
        if (p.Key == "speed") l.Speed = v;
    }

    void RenderParams(LightLayer l, LightEffect fx)
    {
        ParamList.Children.Clear();
        ParamPanel.Visibility = fx.Params.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (fx.Id == RaytopusStudio.Core.VideoEffect.EffectId) ParamList.Children.Add(ClipPicker(l));
        foreach (var p in fx.Params)
        {
            if (fx.Id == "ambient" && p.Key is "rx" or "ry" or "rw" or "rh" && ParamValue(l, fx.Params[0]) < 5.5) continue;
            if (p.Options == null)
            {
                ParamList.Children.Add(ParamSlider(l, p));
                continue;
            }
            var plabel = new TextBlock { Text = p.Label, FontSize = 12, Foreground = Res("Muted"), Margin = new Thickness(0, 10, 0, 5) };
            ParamList.Children.Add(plabel);
            if (p.Options != null)
            {
                var grid = new UniformGrid { Columns = Math.Min(4, p.Options.Length) };
                BuildOptionButtons(grid, p.Options.Select((o, i) => ((object)i, o)), v =>
                {
                    SetParam(l, p, (int)v);
                    ProfileEdited(true);
                });
                HighlightOptions(grid, (int)Math.Round(ParamValue(l, p)));
                ParamList.Children.Add(grid);
            }
        }
    }

    FrameworkElement ParamSlider(LightLayer l, ParamDef p)
    {
        double ToPct(double v) => (v - p.Min) / (p.Max - p.Min) * 100;
        double FromPct(double pct) => p.Min + Math.Clamp(pct, 0, 100) / 100 * (p.Max - p.Min);
        bool angle = p.Key == "angle";

        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 2) };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        var box = new TextBox { Width = 54, MinHeight = 24, Height = 24, FontSize = 12, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Right, ToolTip = T("Type a value, Enter") };
        var unit = new TextBlock { Text = angle ? "°" : "%", FontSize = 12, Foreground = Res("Hint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), Width = 12 };
        DockPanel.SetDock(unit, Dock.Right);
        DockPanel.SetDock(box, Dock.Right);
        head.Children.Add(unit);
        head.Children.Add(box);
        head.Children.Add(new TextBlock { Text = p.Label, FontSize = 12, Foreground = Res("Muted"), VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(head);

        var slider = new Slider { Minimum = p.Min, Maximum = p.Max, Value = Math.Clamp(ParamValue(l, p), p.Min, p.Max) };
        void Show(double v) => box.Text = angle ? $"{v:0}" : $"{ToPct(v):0}";
        Show(slider.Value);
        slider.ValueChanged += (_, e) => { SetParam(l, p, e.NewValue); if (!box.IsKeyboardFocused) Show(e.NewValue); ProfileEdited(false); };
        void Commit()
        {
            var txt = box.Text.Replace("%", "").Replace("°", "").Trim().Replace(',', '.');
            if (double.TryParse(txt, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n))
                slider.Value = angle ? Math.Clamp(n, p.Min, p.Max) : FromPct(n);
            Show(slider.Value);
        }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); }
            else if (e.Key is Key.Up or Key.Down)
            {
                double step = (e.Key == Key.Up ? 1 : -1) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1);
                slider.Value = angle ? Math.Clamp(slider.Value + step, p.Min, p.Max) : FromPct(ToPct(slider.Value) + step);
                Show(slider.Value);
                e.Handled = true;
            }
        };
        panel.Children.Add(slider);

        if (p.Low != null || p.High != null)
        {
            var scale = new DockPanel();
            var hi = new TextBlock { Text = p.High ?? "", FontSize = 11, Foreground = Res("Hint") };
            DockPanel.SetDock(hi, Dock.Right);
            scale.Children.Add(hi);
            scale.Children.Add(new TextBlock { Text = p.Low ?? "", FontSize = 11, Foreground = Res("Hint") });
            panel.Children.Add(scale);
        }
        return panel;
    }

    void RenderPlayback(LightLayer l, LightEffect fx)
    {
        PlaybackPanel.Visibility = fx.SupportsPlayback ? Visibility.Visible : Visibility.Collapsed;
        if (!fx.SupportsPlayback) return;
        PlaybackList.Children.Clear();
        PlaybackList.Children.Add(new TextBlock { Text = T("Start"), FontSize = 12, Margin = new Thickness(0, 0, 0, 3) });
        var start = new UniformGrid { Columns = 2 };
        BuildOptionButtons(start, new[] { ((object)PlaybackStart.Always, T("Continuous")), (PlaybackStart.Random, T("Random")), (PlaybackStart.AnyKey, T("Any key")), (PlaybackStart.SelectedKeys, T("Selected key")) },
            v => { l.Start = (PlaybackStart)v; ProfileEdited(true); });
        HighlightOptions(start, l.Start);
        PlaybackList.Children.Add(start);
        if (l.Start == PlaybackStart.SelectedKeys) PlaybackList.Children.Add(KeyPicker(l.StartKeys));
        if (l.Start == PlaybackStart.Always) return;

        PlaybackList.Children.Add(new TextBlock { Text = T("End"), FontSize = 12, Margin = new Thickness(0, 6, 0, 3) });
        var end = new UniformGrid { Columns = 3 };
        BuildOptionButtons(end, new[] { ((object)PlaybackEnd.Loop, T("Endless")), (PlaybackEnd.Count, T("Times")), (PlaybackEnd.SelectedKeys, T("By key")) },
            v => { l.End = (PlaybackEnd)v; ProfileEdited(true); });
        HighlightOptions(end, l.End);
        PlaybackList.Children.Add(end);
        if (l.End == PlaybackEnd.SelectedKeys) PlaybackList.Children.Add(KeyPicker(l.EndKeys));
        if (l.End == PlaybackEnd.Count)
        {
            var label = new TextBlock { Text = T($"{l.Count} times"), FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
            var s = new Slider { Minimum = 1, Maximum = 20, Value = l.Count, IsSnapToTickEnabled = true, TickFrequency = 1 };
            s.ValueChanged += (_, e) => { l.Count = (int)e.NewValue; label.Text = T($"{l.Count} times"); ProfileEdited(false); };
            PlaybackList.Children.Add(label);
            PlaybackList.Children.Add(s);
        }
    }

    UIElement KeyPicker(List<int> keys)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 2, 0, 4) };
        var b = new Button { Content = T("Add key"), Padding = new Thickness(10, 4, 10, 4), FontSize = 12 };
        b.Click += (_, _) => CaptureKey(k => { if (!keys.Contains(k)) keys.Add(k); ProfileEdited(true); });
        DockPanel.SetDock(b, Dock.Right);
        dock.Children.Add(b);
        var txt = new TextBlock { Text = keys.Count == 0 ? T("No keys selected") : string.Join(" ", keys.Select(KeyNames.Label)), FontSize = 12, Foreground = Res("Muted"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Cursor = Cursors.Hand, ToolTip = T("Click to clear the list") };
        txt.MouseLeftButtonUp += (_, _) => { keys.Clear(); ProfileEdited(true); };
        dock.Children.Add(txt);
        return dock;
    }

    void RenderExit()
    {
        HighlightOptions(ExitButtons, _settings.OnExit);
        ExitHint.Text = ExitOptions.First(o => o.Value == _settings.OnExit).Hint + T(" Devices controlled through iCUE go back to iCUE, and the Corsair keyboard goes back to its own lighting.");
    }

    void DarkOnSleep_Click(object sender, RoutedEventArgs e)
    {
        _settings.DarkOnSleep = DarkOnSleepBox.IsChecked == true;
        ScheduleSave();
    }
}
