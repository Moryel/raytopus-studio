using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Input;
using RaytopusStudio.Core.Lighting;
using RaytopusStudio.Imza;

namespace RaytopusStudio;

public partial class MainWindow
{
    enum StudioTool { Select, Pen, Bucket, Move, LedMove }
    enum Gesture { None, Pan, Marquee, Pen, LedDrag }

    static readonly (StudioTool Tool, string Label, Key Key, string Tip)[] ToolDefs =
    {
        (StudioTool.Select, T("Select"), Key.S, T("Select LEDs; drag to select an area. Ctrl: only add to the selection (S)")),
        (StudioTool.Pen, T("Pen"), Key.P, T("Draw the effect onto LEDs. Paints color on a Paint layer; right-click erases (P)")),
        (StudioTool.Bucket, T("Bucket"), Key.B, T("Fill the whole zone you click (B)")),
        (StudioTool.Move, T("Move"), Key.M, T("Move a device to its place on your desk (M)")),
        (StudioTool.LedMove, "LED", Key.L, T("Adjust the position of a single LED; arrow keys fine-tune (L)")),
    };

    readonly HashSet<string> _sel = new();
    readonly KeyInput _keys = new();
    readonly AudioPeak _audio = new();
    readonly ScreenSampler _screen = new();
    readonly Stack<string> _undo = new(), _redo = new();
    readonly DispatcherTimer _historyTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    readonly ProfileLinks _links = new();
    StudioTool _tool = StudioTool.Select;
    Gesture _gesture;
    Point _gestureStart;
    DeviceView? _dragLedView;
    int _dragLed = -1;
    Vector _dragLedOffset;
    string _snapshot = "";
    LightLayer? _clip;
    volatile Action<int>? _keyCapture;
    int _previewMode;
    bool _showNames = true, _rightPainted;

    static string LedLabel(RgbDevice d, int i)
    {
        string n = i < d.LedNames.Length ? d.LedNames[i] : "";
        if (n.StartsWith("Key: ", StringComparison.OrdinalIgnoreCase)) return KeyLegends.Name(n);
        if (GroupOf(d, i) is { } g) return $"{g.Name}, LED {Array.IndexOf(g.Leds, i) + 1}";
        return n.Length > 0 ? n : $"LED {i + 1}";
    }

    static (string Name, int[] Leds)? GroupOf(RgbDevice d, int led)
    {
        foreach (var g in d.Groups) if (g.Leds.Contains(led)) return g;
        return null;
    }

    void InitStudio()
    {
        BuildToolbar();
        SetTool(StudioTool.Select);
        _keys.KeyDown += OnGlobalKey;
        _engine.ScreenAverage = _screen.Average;
        _engine.ScreenGrid = _screen.CopyGrid;
        _historyTimer.Tick += (_, _) => { _historyTimer.Stop(); CommitHistory(); };
        PreviewKeyDown += OnStudioKey;
    }

    static string ToolIcon(StudioTool t) => t switch
    {
        StudioTool.Pen => Icons.Pen,
        StudioTool.Bucket => Icons.Bucket,
        StudioTool.Move => Icons.Move,
        StudioTool.LedMove => Icons.Led,
        _ => Icons.Select,
    };

    void BuildToolbar()
    {
        var quick = new StackPanel { Orientation = Orientation.Horizontal };
        quick.Children.Add(Icons.Make(Icons.Target, 15));
        quick.Children.Add(new TextBlock { Text = T("Quick select"), Margin = new Thickness(7, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        quick.Children.Add(Icons.Make(Icons.ChevronDown, 12));
        QuickButton.Content = quick;
        QuickButton.Foreground = Res("Text");

        ToolButtons.Children.Clear();
        foreach (var t in ToolDefs)
        {
            var b = new Button
            {
                Style = (Style)FindResource("IconButton"), Tag = t.Tool, Width = 34, Margin = new Thickness(1, 0, 1, 0),
                Content = Icons.Make(ToolIcon(t.Tool), 16, fill: t.Tool == StudioTool.Select),
                ToolTip = $"{t.Label}: {t.Tip}",
            };
            var tool = t.Tool;
            b.Click += (_, _) => SetTool(tool);
            ToolButtons.Children.Add(b);
        }
        ClearSelButton.Content = Icons.Make(Icons.Clear, 15);
        UndoButton.Content = Icons.Make(Icons.Undo, 16);
        RedoButton.Content = Icons.Make(Icons.Redo, 16);
        PreviewButton.Content = Icons.Make(Icons.Eye, 16);
        NamesButton.Content = Icons.Make(Icons.Label, 16);
        HelpButton.Content = Icons.Make(Icons.Keyboard, 16);
        ZoomOutButton.Content = Icons.Make(Icons.Minus, 15);
        ZoomInButton.Content = Icons.Make(Icons.Plus, 15);
        FitButton.Content = Icons.Make(Icons.Fit, 15);
    }

    void SetTool(StudioTool tool)
    {
        _tool = tool;
        foreach (Button b in ToolButtons.Children)
        {
            bool on = Equals(b.Tag, tool);
            b.Background = on ? Res("SelBg") : Brushes.Transparent;
            b.BorderBrush = on ? Res("Accent") : Brushes.Transparent;
            b.Foreground = Res(on ? "Text" : "Muted");
        }
        StageHost.Cursor = tool switch { StudioTool.Pen => Cursors.Pen, StudioTool.Bucket => Cursors.Cross, StudioTool.Move => Cursors.SizeAll, StudioTool.LedMove => Cursors.Hand, _ => Cursors.Arrow };
        foreach (var v in _views) v.Container.Cursor = tool == StudioTool.Move ? Cursors.SizeAll : null;
        UpdateHighlight();
    }

    void Overlay_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    void UpdateInputs()
    {
        if (_safeStart) return;
        if (_engine.NeedsKeys || _keyCapture != null) _keys.Start(); else _keys.Stop();
        if (_engine.NeedsScreen) _screen.Start(_engine.NeedsScreenGrid ? 33 : 100); else _screen.Stop();
    }

    void StopInputs()
    {
        _keys.Dispose();
        _screen.Dispose();
    }

    void OnGlobalKey(int key)
    {
        if (_keyCapture == null) _loop.OnKey(key);
        else Dispatcher.BeginInvoke(() =>
        {
            if (_keyCapture is not { } cap) return;
            _keyCapture = null;
            Note(T($"Key added: {KeyNames.Label(key)}"));
            cap(key);
            UpdateInputs();
        });
    }

    void CaptureKey(Action<int> done)
    {
        _keyCapture = done;
        Note(T("Press a key…"));
        UpdateInputs();
    }

    string ProfileJson() => JsonSerializer.Serialize(Profile, AppSettings.JsonOptions);

    void ResetHistory()
    {
        _historyTimer.Stop();
        _undo.Clear();
        _redo.Clear();
        _snapshot = ProfileJson();
        UpdateHistoryButtons();
    }

    void QueueHistory()
    {
        _historyTimer.Stop();
        _historyTimer.Start();
    }

    void CommitHistory()
    {
        var now = ProfileJson();
        if (now == _snapshot) return;
        _undo.Push(_snapshot);
        while (_undo.Count > 100) { var keep = _undo.Reverse().Skip(1).ToArray(); _undo.Clear(); foreach (var s in keep) _undo.Push(s); }
        _redo.Clear();
        _snapshot = now;
        UpdateHistoryButtons();
    }

    void UpdateHistoryButtons()
    {
        UndoButton.IsEnabled = _undo.Count > 0;
        RedoButton.IsEnabled = _redo.Count > 0;
    }

    void Restore(string json)
    {
        var p = JsonSerializer.Deserialize<LightingProfile>(json, AppSettings.JsonOptions);
        if (p == null) return;
        _settings.Profiles[_settings.Profiles.IndexOf(Profile)] = p;
        _settings.ActiveProfile = p.Name;
        _snapshot = json;
        _layerIdx = Math.Clamp(_layerIdx, -1, p.Layers.Count - 1);
        LoadEngine(crossfade: false);
        RenderProfiles();
        RenderLayers();
        ScheduleSave();
        UpdateHistoryButtons();
        UpdateInputs();
    }

    void Undo_Click(object sender, RoutedEventArgs e)
    {
        CommitHistory();
        if (_undo.Count == 0) return;
        _redo.Push(_snapshot);
        Restore(_undo.Pop());
    }

    void Redo_Click(object sender, RoutedEventArgs e)
    {
        CommitHistory();
        if (_redo.Count == 0) return;
        _undo.Push(_snapshot);
        Restore(_redo.Pop());
    }

    void ShowMenu(UIElement at, params (string? Label, Action? Act)[] items) => ShowMenu(at, items, selected: null);

    void ShowMenu(UIElement at, (string? Label, Action? Act)[] items, string? selected)
    {
        var menu = new ContextMenu { PlacementTarget = at, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (label, act) in items)
        {
            if (label == null)
            {
                if (menu.Items.Count > 0 && menu.Items[^1] is not Separator) menu.Items.Add(new Separator());
                continue;
            }
            var mi = new MenuItem { Header = label, IsEnabled = act != null, IsChecked = selected != null && label == selected };
            if (act != null) mi.Click += (_, _) => act();
            menu.Items.Add(mi);
        }
        if (menu.Items.Count > 0 && menu.Items[^1] is Separator) menu.Items.RemoveAt(menu.Items.Count - 1);
        menu.IsOpen = true;
    }

    string? Ask(string title, string initial) => Dialogs.Ask(this, title, initial);

    void NewProfile() => AddProfile(new LightingProfile { Name = UniqueName(T("New profile")), Layers = { new LightLayer { EffectId = "static" } } });

    void ProfileButton_Click(object sender, RoutedEventArgs e) => ShowProfiles(ProfileButton);

    void ShowProfiles(UIElement at) =>
        ShowMenu(at, _settings.Profiles.Select<LightingProfile, (string?, Action?)>(p => (p.Name, () => SwitchProfile(p.Name))).ToArray(), selected: Profile.Name);

    void ProfileMenu_Click(object sender, RoutedEventArgs e)
    {
        const string Filter = "Raytopus (*.raytopus)|*.raytopus", WithOld = Filter + ";*.prizma";
        ShowMenu(ProfileMenuButton,
            (T("New"), NewProfile),
            (T("Import…"), () =>
            {
                var d = new OpenFileDialog { Filter = WithOld };
                if (d.ShowDialog(this) != true) return;
                try
                {
                    var p = LightingProfile.Read(d.FileName);
                    p.Name = UniqueName(string.IsNullOrWhiteSpace(p.Name) ? T("Imported") : p.Name);
                    AddProfile(p);
                }
                catch (Exception ex) { Note(T("Could not read the profile: ") + ex.Message, warn: true); }
            }),
            (null, null),
            (T($"Link to a program… ({Profile.LinkedApps.Count})"), LinkApp),
            (Profile.LinkedApps.Count > 0 ? T("Clear program links") : null, Profile.LinkedApps.Count > 0 ? () => { Profile.LinkedApps.Clear(); ScheduleSave(); } : null),
            (null, null),
            (T("Rename"), () =>
            {
                var n = Ask(T("Profile name"), Profile.Name);
                if (string.IsNullOrWhiteSpace(n) || _settings.Profiles.Any(p => p != Profile && p.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) return;
                _links.Renamed(Profile.Name, n);
                Profile.Name = n;
                _settings.ActiveProfile = n;
                RenderProfiles();
                ProfileEdited(false);
            }),
            (T("Duplicate"), () => AddProfile(Profile.Clone(UniqueName(Profile.Name + T(" copy"))))),
            (T("Export…"), () =>
            {
                var d = new SaveFileDialog { Filter = Filter, FileName = Profile.Name };
                if (d.ShowDialog(this) != true) return;
                try { File.WriteAllText(d.FileName, ProfileJson()); Note(T($"\"{Profile.Name}\" exported.")); }
                catch (Exception ex) { Note(T("Could not write the profile: ") + ex.Message, warn: true); }
            }),
            (null, null),
            (T("Delete"), _settings.Profiles.Count > 1 ? DeleteProfile : null));
    }

    void DeleteProfile()
    {
        if (!Dialogs.Confirm(this, T("Delete profile"), T($"The profile \"{Profile.Name}\" and all its layers will be deleted. This cannot be undone; you can export it from the ··· menu first."),
                okText: T("Delete"), danger: true)) return;
        int i = _settings.Profiles.IndexOf(Profile);
        _settings.Profiles.RemoveAt(i);
        var next = _settings.Profiles[Math.Min(i, _settings.Profiles.Count - 1)];
        _settings.ActiveProfile = "";
        SwitchProfile(next.Name);
    }

    void LinkApp()
    {
        var d = new OpenFileDialog { Filter = T("Program (*.exe)|*.exe"), Title = T("Which program should switch to this profile when it opens?") };
        if (d.ShowDialog(this) != true) return;
        var name = System.IO.Path.GetFileNameWithoutExtension(d.FileName);
        if (!Profile.LinkedApps.Contains(name, StringComparer.OrdinalIgnoreCase)) Profile.LinkedApps.Add(name);
        ScheduleSave();
        Note(T($"When {name} opens, the \"{Profile.Name}\" profile will take over."));
    }

    void CheckLinkedApps()
    {
        if (_links.Check(Profile.Name, _settings.Profiles, _manager.Processes) is { } name) SwitchProfile(name, wake: false);
    }

    void QuickSelect_Click(object sender, RoutedEventArgs e)
    {
        var items = new List<(string?, Action?)> { (T("All LEDs"), () => ApplySelection(AllLeds())) };
        var keyboards = _views.Where(v => v.Surface.KeyMap != null).ToList();
        if (keyboards.Count > 0)
        {
            items.Add((null, null));
            foreach (var (name, match) in KeyNames.Groups)
                items.Add((name, () => ApplySelection(keyboards.SelectMany(v => GroupLeds(v, match)))));
        }
        items.Add((null, null));
        foreach (var v in _views.Where(v => v.Device.ColorCount > 0))
        {
            items.Add((v.Device.Name, () => ApplySelection(DeviceLeds(v))));
            if (v.Device.Zones.Count(z => z.LedCount > 0) > 1)
                foreach (var z in v.Device.Zones.Where(z => z.LedCount > 0))
                    items.Add(($"   {z.Name}", () => ApplySelection(ZoneLeds(v.Device, z))));
            if (v.Device.Groups.Count > 1)
                foreach (var g in v.Device.Groups)
                    items.Add(($"   {g.Name}", () => ApplySelection(g.Leds.Select(i => LightLayer.LedKey(v.Device.Key, i)))));
        }
        ShowMenu(QuickButton, items.ToArray());
    }

    static IEnumerable<string> GroupLeds(DeviceView v, Func<string, bool> match) =>
        v.Device.LedNames.Select((n, i) => (n, i)).Where(x => KeyNames.InGroup(x.n, match)).Select(x => LightLayer.LedKey(v.Device.Key, x.i));

    void Preview_Click(object sender, RoutedEventArgs e)
    {
        _previewMode = (_previewMode + 1) % 3;
        PreviewButton.ToolTip = _previewMode switch { 0 => T("On-screen preview: full"), 1 => T("On-screen preview: low speed"), _ => T("On-screen preview: off") } + T(" (does not affect devices)");
        PreviewButton.Content = Icons.Make(_previewMode == 2 ? Icons.EyeOff : Icons.Eye, 16);
        PreviewButton.Opacity = _previewMode == 1 ? .6 : 1;
        UpdatePreviewState();
    }

    void Names_Click(object sender, RoutedEventArgs e) => ToggleNames();

    void ToggleNames()
    {
        _showNames = !_showNames;
        NamesButton.Foreground = _showNames ? Res("Muted") : Res("Hint");
        NamesButton.Opacity = _showNames ? 1 : .55;
        foreach (var v in _views) v.Title.Visibility = _showNames ? Visibility.Visible : Visibility.Hidden;
    }

    void Shortcuts_Click(object sender, RoutedEventArgs e) => ShowMenu(HelpButton,
        (T("S  Select"), null), (T("P  Pen"), null), (T("B  Bucket"), null), (T("M  Move device"), null), (T("L  Move LED"), null), (null, null),
        (T("Del  Remove selection from layer"), null), (T("Ctrl+Z / Ctrl+Shift+Z  Undo / redo"), null), (T("Ctrl+C / Ctrl+V  Copy / paste effect"), null),
        (T("Ctrl+A  Select all"), null), (T("Ctrl+L  Device names"), null), (T("Wheel  Zoom"), null), (T("Middle button  Pan"), null));

    static IEnumerable<string> DeviceLeds(DeviceView v) => Enumerable.Range(0, v.Device.ColorCount).Where(v.Device.HasLed).Select(i => LightLayer.LedKey(v.Device.Key, i));
    static IEnumerable<string> ZoneLeds(RgbDevice d, RgbZone z) =>
        Enumerable.Range(z.StartIndex, z.LedCount).Where(i => i < d.ColorCount && d.HasLed(i)).Select(i => LightLayer.LedKey(d.Key, i));
    IEnumerable<string> AllLeds() => _views.SelectMany(DeviceLeds);

    void ApplySelection(IEnumerable<string> keys)
    {
        _sel.Clear();
        _sel.UnionWith(keys);
        AssignSelection();
    }

    void AssignSelection()
    {
        if (Layer is { IsPaint: false } && _sel.Count > 0) AddToLayer(Layer, _sel);
        RefreshLedMarks();
    }

    void AddToLayer(LightLayer l, IEnumerable<string> keys)
    {
        var set = l.Targets.ToHashSet();
        bool changed = false;
        foreach (var k in keys)
        {
            LightLayer.TryParseLedKey(k, out var device, out _);
            if (set.Contains(device) || !set.Add(k)) continue;
            l.Targets.Add(k);
            changed = true;
        }
        if (changed) ProfileEdited(true);
    }

    void RemoveFromLayer(LightLayer l, IEnumerable<string> keys)
    {
        var list = keys.ToList();
        if (l.Targets.Count == 0) l.Targets.AddRange(_views.Where(v => v.Device.ColorCount > 0).Select(v => v.Device.Key));
        foreach (var v in _views)
            if (l.Targets.Contains(v.Device.Key) && list.Any(k => k.StartsWith(v.Device.Key + "::", StringComparison.Ordinal)))
            {
                l.Targets.Remove(v.Device.Key);
                l.Targets.AddRange(DeviceLeds(v));
            }
        var rem = list.ToHashSet();
        l.Targets.RemoveAll(rem.Contains);
        ProfileEdited(true);
    }

    void ClearSelection_Click(object sender, RoutedEventArgs e) => ClearSelection();

    void ClearSelection()
    {
        if (Layer is { } l && _sel.Count > 0)
        {
            if (l.IsPaint) { foreach (var k in _sel) l.Paint.Remove(k); ProfileEdited(true); }
            else RemoveFromLayer(l, _sel);
        }
        _sel.Clear();
        RefreshLedMarks();
    }

    void RefreshLedMarks()
    {
        var targets = Layer is { IsPaint: false } l ? l.Targets.ToHashSet() : new HashSet<string>();
        foreach (var v in _views)
        {
            var marks = new LedMark[v.Device.ColorCount];
            for (int i = 0; i < marks.Length; i++)
            {
                var key = LightLayer.LedKey(v.Device.Key, i);
                marks[i] = _sel.Contains(key) ? LedMark.Selected : targets.Contains(key) ? LedMark.Target : LedMark.None;
            }
            v.Art?.Mark(marks, whole: targets.Contains(v.Device.Key));
        }
        UpdateHighlight();
    }

    void UpdateHighlight()
    {
        if (_sel.Count == 0 || _tool != StudioTool.Select || _page != Page.Studio || !IsPreviewVisible) { _loop.SetHighlight(null); return; }
        _loop.SetHighlight(_sel
            .Select(k => (Ok: LightLayer.TryParseLedKey(k, out var device, out int led), Device: device, Led: led))
            .Where(x => x.Ok).GroupBy(x => x.Device).ToDictionary(g => g.Key, g => g.Select(x => x.Led).ToArray()));
    }

    (DeviceView View, int Led)? HitLed(Point p) => Hit(p) is { Led: >= 0 } h ? h : null;

    (DeviceView View, int Led)? Hit(Point p)
    {
        double slack = Math.Clamp(5 / StageScale.ScaleX, 1.5, 8);
        foreach (var v in _views.Where(v => v.Device.ColorCount > 0).OrderByDescending(v => Panel.GetZIndex(v.Container)).ThenByDescending(v => v.Ordinal))
        {
            if (p.X < v.X || p.Y < v.Y || p.X > v.X + v.Container.Width || p.Y > v.Y + v.Container.Height) continue;
            var at = ToDevice(v, p);
            int led = v.Geometry.HitLed(at, slack);
            if (led >= 0 || v.Geometry.HitBody(at)) return (v, led);
        }
        return null;
    }

    static Point ToDevice(DeviceView v, Point p)
    {
        var (x, y) = Unrotate((p.X - v.X - Pad) / Cell, (p.Y - v.Y - LabelH) / Cell, v.Device.Width, v.Device.Height, v.Rotation);
        return new Point(x * Cell, y * Cell);
    }

    DeviceView? _hoverView;

    void ShowHover(Point? stage, Point at)
    {
        var hit = stage is { } p && _drag == null ? Hit(p) : null;
        if (_hoverView != null && _hoverView != hit?.View && _hoverView.Art is { } left) left.Hover = -1;
        _hoverView = hit?.View;
        if (hit is not { } h) { HoverTag.Visibility = Visibility.Collapsed; return; }
        h.View.Art!.Hover = h.Led;
        HoverText.Text = h.Led >= 0 ? LedLabel(h.View.Device, h.Led) : h.View.Device.Name;
        HoverTag.Visibility = Visibility.Visible;
        HoverTag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(HoverTag, Math.Clamp(at.X + 14, 0, Math.Max(0, StageHost.ActualWidth - HoverTag.DesiredSize.Width - 4)));
        Canvas.SetTop(HoverTag, Math.Clamp(at.Y + 20, 0, Math.Max(0, StageHost.ActualHeight - HoverTag.DesiredSize.Height - 4)));
    }

    void StageHost_MouseLeave(object sender, MouseEventArgs e) => ShowHover(null, default);

    Point ToStage(MouseEventArgs e) => e.GetPosition(Stage);

    void StageHost_MouseDown(object sender, MouseButtonEventArgs e)
    {
        Keyboard.ClearFocus();
        _gestureStart = e.GetPosition(StageHost);
        _panOrigin = new Point(StagePan.X, StagePan.Y);
        _panMoved = false;
        _rightPainted = false;
        var hit = HitLed(ToStage(e));
        if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && _tool == StudioTool.Move)) _gesture = Gesture.Pan;
        else if (e.ChangedButton == MouseButton.Right)
        {
            if (_tool == StudioTool.Pen && Layer is { IsPaint: true }) { _gesture = Gesture.Pen; _rightPainted = true; PenAt(ToStage(e), erase: true); }
            else return;
        }
        else if (e.ChangedButton != MouseButton.Left) return;
        else switch (_tool)
        {
            case StudioTool.Select: _gesture = Gesture.Marquee; break;
            case StudioTool.Pen: _gesture = Gesture.Pen; PenAt(ToStage(e), erase: false); break;
            case StudioTool.Bucket: Fill(hit); return;
            case StudioTool.LedMove:
                if (hit is not { } h) return;
                _gesture = Gesture.LedDrag; _dragLedView = h.View; _dragLed = h.Led;
                var (lx, ly) = h.View.Device.LocalPoints[h.Led];
                _dragLedOffset = new Point(lx * Cell, ly * Cell) - ToDevice(h.View, ToStage(e)); // LED imlecin altına sıçramasın
                if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) _sel.Clear();
                _sel.Add(LightLayer.LedKey(h.View.Device.Key, h.Led));
                RefreshLedMarks();
                break;
        }
        StageHost.CaptureMouse();
    }

    void StageHost_MouseMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(StageHost);
        if (_gesture == Gesture.None) { ShowHover(ToStage(e), p); return; }
        ShowHover(null, p);
        if (!_panMoved && (p - _gestureStart).Length >= 4) _panMoved = true;
        switch (_gesture)
        {
            case Gesture.Pan when _panMoved:
                SetView(StageScale.ScaleX, _panOrigin.X + p.X - _gestureStart.X, _panOrigin.Y + p.Y - _gestureStart.Y);
                break;
            case Gesture.Marquee when _panMoved:
                var r = new Rect(_gestureStart, p);
                Canvas.SetLeft(Marquee, r.X); Canvas.SetTop(Marquee, r.Y);
                Marquee.Width = r.Width; Marquee.Height = r.Height;
                Marquee.Visibility = Visibility.Visible;
                break;
            case Gesture.Pen:
                PenAt(ToStage(e), _rightPainted);
                break;
            case Gesture.LedDrag when _panMoved && _dragLedView is { } v:
                var d = v.Device;
                var q = ToDevice(v, ToStage(e)) + _dragLedOffset;
                d.LocalPoints[_dragLed] = (Math.Clamp(Math.Round(q.X / Cell * 8) / 8, .2, d.Width - .2), Math.Clamp(Math.Round(q.Y / Cell * 8) / 8, .2, d.Height - .2));
                PositionLed(v, _dragLed);
                break;
        }
    }

    void StageHost_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var g = _gesture;
        if (g == Gesture.None)
        {
            if (e.ChangedButton == MouseButton.Right) CanvasMenu(Hit(ToStage(e)));
            return;
        }
        _gesture = Gesture.None;
        StageHost.ReleaseMouseCapture();
        Marquee.Visibility = Visibility.Collapsed;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (g == Gesture.Marquee)
        {
            var keys = new List<string>();
            if (_panMoved)
            {
                Point a = StageHost.TranslatePoint(_gestureStart, Stage), b = ToStage(e);
                foreach (var v in _views.Where(v => v.Device.ColorCount > 0))
                    keys.AddRange(v.Geometry.LedsIn(new Rect(ToDevice(v, a), ToDevice(v, b))).Select(i => LightLayer.LedKey(v.Device.Key, i)));
            }
            else if (HitLed(ToStage(e)) is { } h) keys.Add(LightLayer.LedKey(h.View.Device.Key, h.Led));

            if (ctrl) { foreach (var k in keys) if (!_sel.Add(k) && !_panMoved) _sel.Remove(k); RefreshLedMarks(); }
            else ApplySelection(keys);
            if (!_panMoved) Select(Hit(ToStage(e))?.View);
        }
        else if (g == Gesture.LedDrag && _dragLedView is { } v) { if (_panMoved) SaveCustomLayout(v); _dragLedView = null; }
        else if (g == Gesture.Pan && !_panMoved) Select(null);
    }

    void PenAt(Point p, bool erase)
    {
        if (Layer is not { } l || HitLed(p) is not { } h) return;
        var key = LightLayer.LedKey(h.View.Device.Key, h.Led);
        if (l.IsPaint)
        {
            if (erase ? !l.Paint.Remove(key) : l.Paint.TryGetValue(key, out var old) && old == l.Color1) return;
            if (!erase) l.Paint[key] = l.Color1;
            LoadEngine(crossfade: false);
            QueueHistory(); ScheduleSave();
        }
        else if (!l.Targets.Contains(key)) AddToLayer(l, new[] { key });
    }

    void Fill((DeviceView View, int Led)? hit)
    {
        if (hit is not { } h || Layer is not { } l) return;
        var d = h.View.Device;
        var z = d.Zones.FirstOrDefault(z => h.Led >= z.StartIndex && h.Led < z.StartIndex + z.LedCount);
        var keys = (GroupOf(d, h.Led) is { } g ? g.Leds.Select(i => LightLayer.LedKey(d.Key, i)) : z == null ? DeviceLeds(h.View) : ZoneLeds(d, z)).ToList();
        if (l.IsPaint) { foreach (var k in keys) l.Paint[k] = l.Color1; ProfileEdited(true); }
        else AddToLayer(l, keys);
    }

    void CanvasMenu((DeviceView View, int Led)? hit)
    {
        var at = StageHost;
        ShowMenu(at,
            (T("Show order"), hit is { } h ? () => { Select(h.View); Identify_Click(this, new RoutedEventArgs()); } : null),
            (T("Copy effect"), Layer != null ? CopyEffect : null),
            (T("Paste"), _clip != null ? PasteEffect : null),
            (T("Move device"), () => SetTool(StudioTool.Move)),
            (null, null),
            (T("Reset effect to default"), Layer != null ? ResetLayerEffect : null),
            (T("Remove selection from layer"), _sel.Count > 0 ? ClearSelection : null),
            (T("Refresh"), () => Scan_Click(this, new RoutedEventArgs())));
    }

    void CopyEffect() { if (Layer != null) { _clip = Layer.Clone(); Note(T("Effect copied.")); } }

    void PasteEffect()
    {
        if (_clip == null) return;
        var c = _clip.Clone();
        c.Targets = _sel.ToList();
        Profile.Layers.Add(c);
        _layerIdx = Profile.Layers.Count - 1;
        ProfileEdited(true);
    }

    static (double X, double Y) Unrotate(double rx, double ry, double w, double h, int rot) => rot switch
    {
        90 => (ry, h - rx), 180 => (w - rx, h - ry), 270 => (w - ry, rx), _ => (rx, ry),
    };

    void PositionLed(DeviceView v, int i)
    {
        v.Art!.LedMoved(i);
        v.Thumbs.Clear();
        v.Rel[i] = RelativeTo(v, i);
        v.Surface.Xs[i] = v.X + v.Rel[i].X;
        v.Surface.Ys[i] = v.Y + v.Rel[i].Y;
    }

    void SaveCustomLayout(DeviceView v)
    {
        _settings.CustomLayouts[v.Device.Key] = DeviceShapes.Flatten(v.Device.LocalPoints);
        ScheduleSave();
    }

    void ExportDefinition_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        try
        {
            var path = DeviceDefinitions.SaveUser(DeviceDefinitions.FromDevice(_selected.Device));
            Note(T("Definition saved: ") + path);
            System.Diagnostics.Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{path}\"");
        }
        catch (Exception ex)
        {
            Note(T("Could not save the definition: ") + ex.Message, warn: true);
        }
    }

    void ResetLeds_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null || !_settings.CustomLayouts.Remove(_selected.Device.Key)) return;
        _settings.Save();
        ReloadDevices();
    }

    void NudgeLeds(double dx, double dy)
    {
        foreach (var g in _sel.Select(k => { LightLayer.TryParseLedKey(k, out var d, out int i); return (d, i); }).GroupBy(x => x.d))
        {
            if (_views.FirstOrDefault(x => x.Device.Key == g.Key) is not { } v) continue;
            var d = v.Device;
            var (ox, oy) = Unrotate(0, 0, d.Width, d.Height, v.Rotation);
            var (tx, ty) = Unrotate(dx, dy, d.Width, d.Height, v.Rotation);
            foreach (var (_, i) in g)
            {
                var p = d.LocalPoints[i];
                d.LocalPoints[i] = (Math.Clamp(p.X + tx - ox, .2, d.Width - .2), Math.Clamp(p.Y + ty - oy, .2, d.Height - .2));
                PositionLed(v, i);
            }
            SaveCustomLayout(v);
        }
    }

    void OnStudioKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox || LightPage.Visibility != Visibility.Visible) return;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool handled = true;
        if (ctrl && key == Key.Z) { if (shift) Redo_Click(this, e); else Undo_Click(this, e); }
        else if (ctrl && key == Key.Y) Redo_Click(this, e);
        else if (ctrl && key == Key.C) CopyEffect();
        else if (ctrl && key == Key.V) PasteEffect();
        else if (ctrl && key == Key.L) ToggleNames();
        else if (ctrl && key == Key.A) { _sel.Clear(); _sel.UnionWith(AllLeds()); RefreshLedMarks(); }
        else if (key == Key.Delete && _page == Page.Studio && _sel.Count == 0 && Layer != null) RemoveLayer(_layerIdx);
        else if (key is Key.Delete or Key.Back && _page == Page.Studio) ClearSelection();
        else if (key == Key.Escape) { _sel.Clear(); RefreshLedMarks(); }
        else if (!ctrl && ToolDefs.FirstOrDefault(t => t.Key == key) is { Label: not null } t) SetTool(t.Tool);
        else if (_tool == StudioTool.LedMove && _sel.Count > 0 && key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            double s = shift ? 1 : .125;
            NudgeLeds(key == Key.Left ? -s : key == Key.Right ? s : 0, key == Key.Up ? -s : key == Key.Down ? s : 0);
        }
        else handled = false;
        e.Handled = handled;
    }

    string RunStudioSmoke()
    {
        string back = Profile.Name;
        CheckProducts();
        AddProfile(new LightingProfile { Name = UniqueName("__smoke") });
        var surfaces = _views.Select(v => v.Surface).ToList();
        CheckHits();
        foreach (var fx in RaytopusStudio.Core.Effect.All) { AddOrReplaceEffect(fx); _engine.Render(Now, surfaces); }
        CommitHistory();
        foreach (var v in _views.Where(v => v.Surface.KeyMap != null))
            ApplySelection(GroupLeds(v, KeyNames.Groups[1].Match));
        DuplicateLayer(_layerIdx);
        CopyEffect(); PasteEffect();
        NewGroup(); Profile.Layers[0].Group = Profile.Groups[0].Name;
        ProfileEdited(true);
        CommitHistory();
        Undo_Click(this, new RoutedEventArgs());
        Redo_Click(this, new RoutedEventArgs());
        ClearSelection();
        var wheel = Profile.Layers.FindIndex(l => l.EffectId == "wheel");
        SelectLayer(wheel);
        EnsureStops(Layer!, RaytopusStudio.Core.Effect.ById("wheel"));
        ProfileEdited(true);
        ShowEffectMenu(AddEffectButton, false);
        CheckHover();
        Note("Smoke test finished");
        return back;
    }

    void CheckHits()
    {
        int tried = 0;
        var wrong = new List<string>();
        foreach (var v in _views.Where(v => v.Device.ColorCount > 0))
        {
            var (x, y, rot) = (v.X, v.Y, v.Rotation);
            v.X += 100000; // komşular araya girmesin
            for (int r = 0; r < 360; r += 90)
            {
                v.Rotation = r;
                ApplyLayout(v);
                for (int i = 0; i < v.Device.ColorCount; i++)
                {
                    if (!v.Device.HasLed(i)) continue;
                    tried++;
                    // parçalı ışığın ortası boş olabilir
                    var b = v.Geometry.Bounds[i];
                    var p = new Point(v.X + v.Rel[i].X, v.Y + v.Rel[i].Y);
                    bool ok = Hit(p) is { } h && h.View == v && (h.Led == i || h.Led == -1 && b.Width > 4 * Cell);
                    var at = ToDevice(v, p);
                    bool area = v.Geometry.LedsIn(new Rect(at.X - b.Width / 2 - 1, at.Y - b.Height / 2 - 1, b.Width + 2, b.Height + 2)).Contains(i);
                    if (!ok || !area) wrong.Add($"{v.Device.Name} {r}° #{i}{(ok ? " (area)" : "")}");
                }
            }
            (v.X, v.Y, v.Rotation) = (x, y, rot);
            ApplyLayout(v);
        }
        if (wrong.Count == 0) Core.Diagnostics.Log.Info("Smoke test", $"{tried} LED clicks hit the right LED");
        else Core.Diagnostics.Log.Error("Smoke test", $"{wrong.Count}/{tried} clicks went to the wrong LED: {string.Join(", ", wrong.Take(12))}");
    }

    void CheckHover()
    {
        if (_views.FirstOrDefault(v => v.Surface.KeyMap != null) is not { } v) return;
        int led = Array.IndexOf(v.Device.LedNames, "Key: [");
        if (led < 0) return;
        var p = new Point(v.Surface.Xs[led], v.Surface.Ys[led]);
        ShowHover(p, Stage.TranslatePoint(p, StageHost));
        if (HoverTag.Visibility != Visibility.Visible || HoverText.Text != LedLabel(v.Device, led)) Core.Diagnostics.Log.Error("Smoke test", $"wrong name for the key under the pointer: {HoverText.Text}");
    }

    void EndStudioSmoke(string back)
    {
        var tmp = Profile;
        SwitchProfile(back);
        _settings.Profiles.Remove(tmp);
    }
}
