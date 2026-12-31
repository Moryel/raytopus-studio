using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using RaytopusStudio.Core.Peripherals;

namespace RaytopusStudio;

public sealed class OptionsView : UserControl
{
    public delegate Task<(string? Error, string Ok)> Writer(DeviceOption option, int[] value);

    sealed class Row
    {
        public required DeviceOption Option;
        public Action<DeviceOption> Show = _ => { };
        public Action? Mark;
        public bool Editing;
        public required TextBlock Message;
    }

    readonly Writer _write;
    readonly StackPanel _panel = new();
    readonly Dictionary<string, Row> _rows = new();
    string _shape = "";
    IReadOnlyList<DeviceOption>? _waiting;

    public string ProductKey { get; }
    public event Action? Written;
    public Func<DeviceOption?, FrameworkElement?> Remedy { get; init; } = _ => null;
    public double? Temperature { get; private set; }

    public bool Editing => _rows.Values.Any(r => r.Editing) || IsKeyboardFocusWithin && Keyboard.FocusedElement is TextBox;

    public OptionsView(string key, Writer write)
    {
        ProductKey = key;
        _write = write;
        Content = _panel;
    }

    Brush Res(string key) => (Brush)FindResource(key);

    static string Shape(IEnumerable<DeviceOption> options) => string.Join("|", options.Select(o =>
        $"{o.Id}·{o.Kind}·{o.Name}·{o.Min}·{o.Max}·{o.Step}·{o.Locked}·{string.Join(",", o.Choices.Select(c => c.Value))}"));

    public void Show(IReadOnlyList<DeviceOption> options, double? temperature = null, string? empty = null)
    {
        Temperature = temperature;
        string shape = Shape(options) + empty;
        if (shape != _shape)
        {
            if (Editing && _rows.Count > 0) { _waiting = options; return; }
            Build(options);
            _shape = shape;
            if (options.Count == 0 && empty != null) _panel.Children.Add(Reason(empty, Res("Muted"), null));
        }
        _waiting = null;
        foreach (var o in options)
        {
            var row = _rows[o.Id];
            row.Option = o;
            if (!row.Editing) row.Show(o);
            row.Mark?.Invoke();
        }
    }

    void Build(IReadOnlyList<DeviceOption> options)
    {
        var messages = _rows.ToDictionary(r => r.Key, r => (r.Value.Message.Text, r.Value.Message.Foreground));
        _rows.Clear();
        _panel.Children.Clear();
        var reasons = options.Select(o => o.Locked).OfType<string>().ToList();
        string? common = reasons.Count > 1 && reasons.Distinct().Count() == 1 ? reasons[0] : null;
        if (common != null) _panel.Children.Add(Reason(common, Res("Text"), options.First(o => o.Locked == common)));
        foreach (var group in options.GroupBy(o => o.Group))
        {
            var card = new StackPanel();
            if (group.Any(o => o.Name != group.Key)) card.Children.Add(new TextBlock { Text = group.Key, Style = (Style)FindResource("SectionLabel"), Margin = new Thickness(0, 0, 0, 12) });
            bool first = true;
            foreach (var o in group)
            {
                if (!first) card.Children.Add(new Border { Height = 1, Background = Res("Line"), Margin = new Thickness(0, 14, 0, 14) });
                first = false;
                var row = new Row { Option = o, Message = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed } };
                _rows[o.Id] = row;
                var view = o.Kind switch
                {
                    OptionKind.Number => NumberRow(row),
                    OptionKind.Choice => ChoiceRow(row),
                    OptionKind.Switch => SwitchRow(row),
                    OptionKind.Stages => StagesRow(row),
                    OptionKind.Action => ActionRow(row),
                    _ => CurveRow(row),
                };
                view.Tag = o.Id;
                view.IsEnabled = o.Locked == null;
                view.Opacity = o.Locked == null ? 1 : .45;
                card.Children.Add(view);
                if (o.Locked != null && o.Locked != common)
                {
                    card.Children.Add(new TextBlock { Text = o.Locked, FontSize = 12, Foreground = Res("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
                    if (Remedy(o) is { } button) card.Children.Add(button);
                }
                card.Children.Add(row.Message);
                // yapı az önce yazdığımız değer yüzünden değişmiş olabilir
                if (messages.TryGetValue(o.Id, out var old) && old.Text.Length > 0) Say(row, old.Text, old.Foreground);
            }
            _panel.Children.Add(Box(card));
        }
    }

    Border Reason(string text, Brush color, DeviceOption? locked)
    {
        var s = new StackPanel();
        s.Children.Add(new TextBlock { Text = text, Foreground = color, TextWrapping = TextWrapping.Wrap, LineHeight = 19 });
        if (Remedy(locked) is { } button) s.Children.Add(button);
        return Box(s);
    }

    Border Box(UIElement content) => new()
    {
        Background = Res("Panel"), CornerRadius = new CornerRadius(8), BorderBrush = Res("Line"), BorderThickness = new Thickness(1),
        Padding = new Thickness(20, 18, 20, 18), Margin = new Thickness(0, _panel.Children.Count == 0 ? 0 : 12, 0, 0), Child = content,
    };

    static void Say(Row row, string text, Brush color)
    {
        row.Message.Text = text;
        row.Message.Foreground = color;
        row.Message.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task<bool> Write(Row row, int[] value)
    {
        var o = row.Option;
        if (!o.Unknown && o.Value.SequenceEqual(value)) { Finish(row); return true; }
        string? error = o.Validate(value);
        string ok = "";
        if (error == null && o.Confirm is { } question && !(value.Length == 1 && value[0] == o.NoConfirm) && !Dialogs.Confirm(Window.GetWindow(this), o.Name + T(": change it?"), $"{o.Format(value)}\n\n{question}", okText: T("Apply")))
        {
            Finish(row);
            return false;
        }
        if (error == null)
        {
            row.Editing = true;
            Say(row, T("Writing…"), Res("Muted"));
            try { (error, ok) = await _write(o, value); }
            catch (Exception ex) { error = ex.Message; }
            if (error == null) row.Option = row.Option with { Value = value, Unknown = false };
        }
        Say(row, error ?? ok, error == null ? Res("Ok") : Res("Err"));
        Finish(row);
        Written?.Invoke();
        return error == null;
    }

    void Finish(Row row)
    {
        row.Editing = false;
        row.Show(row.Option);
        if (_waiting is { } next) Show(next, Temperature);
    }

    TextBlock Label(DeviceOption o) => new() { Text = o.Name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };

    void AddHelp(StackPanel to, DeviceOption o, double top = 4)
    {
        if (o.Help != null) to.Children.Add(new TextBlock { Text = o.Help, FontSize = 12, Foreground = Res("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0), LineHeight = 17 });
    }

    // geniş aralıkta (DPI) kaydırıcının ilk yarısı düşük değerlere ayrılır
    (Slider Slider, TextBox Box, Action<int> Set) NumberPair(DeviceOption o, Action<int> changed)
    {
        bool wide = o.Min > 0 && o.Max / o.Min > 40;
        double span = o.Max - o.Min;
        double ToPos(int v) => span <= 0 ? 0 : wide ? Math.Sqrt((v - o.Min) / span) : (v - o.Min) / span;
        int FromPos(double p) => Snap(o, o.Min + (wide ? p * p : p) * span);

        var slider = new Slider { Minimum = 0, Maximum = 1, LargeChange = .1 };
        var box = new TextBox { Width = 74, Height = 30, HorizontalContentAlignment = HorizontalAlignment.Right, ToolTip = T("Type a value, Enter") };
        bool sync = false;
        int now = o.Min;
        void Set(int v)
        {
            now = Math.Clamp(v, o.Min, o.Max);
            sync = true;
            slider.Value = ToPos(now);
            sync = false;
            if (!box.IsKeyboardFocused) box.Text = now.ToString();
        }
        void Change(int v)
        {
            v = Snap(o, v);
            if (v == now) { Set(v); return; }
            Set(v);
            box.Text = v.ToString();
            changed(v);
        }
        slider.ValueChanged += (_, e) => { if (!sync) Change(FromPos(e.NewValue)); };
        slider.PreviewKeyDown += (_, e) =>
        {
            int dir = e.Key is Key.Right or Key.Up ? 1 : e.Key is Key.Left or Key.Down ? -1 : 0;
            if (dir == 0) return;
            Change(now + dir * o.Step);
            e.Handled = true;
        };
        void FromBox()
        {
            if (int.TryParse(box.Text.Trim(), out int n)) Change(n);
            box.Text = now.ToString();
        }
        box.LostKeyboardFocus += (_, _) => FromBox();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { FromBox(); Keyboard.ClearFocus(); }
            else if (e.Key is Key.Up or Key.Down) { Change(now + (e.Key == Key.Up ? o.Step : -o.Step)); box.Text = now.ToString(); e.Handled = true; }
        };
        return (slider, box, Set);
    }

    static int Snap(DeviceOption o, double v) => (int)Math.Clamp(o.Min + Math.Round((v - o.Min) / o.Step) * o.Step, o.Min, o.Max);

    TextBlock Unit(string text, double width = 0) => new()
    {
        Text = text, FontSize = 12, Foreground = Res("Hint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), MinWidth = width,
    };

    FrameworkElement NumberRow(Row row)
    {
        var o = row.Option;
        var panel = new StackPanel();
        int target = o.First;
        var settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        Slider? slider = null;
        settle.Tick += (_, _) =>
        {
            if (Mouse.LeftButton == MouseButtonState.Pressed && slider!.IsMouseCaptureWithin) return;
            settle.Stop();
            _ = Write(row, new[] { target });
        };
        (slider, var box, var set) = NumberPair(o, v => { target = v; row.Editing = true; settle.Stop(); settle.Start(); });

        var head = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(box);
        if (o.Unit.Length > 0) right.Children.Add(Unit(o.Unit));
        DockPanel.SetDock(right, Dock.Right);
        head.Children.Add(right);
        head.Children.Add(Label(o));
        panel.Children.Add(head);
        slider.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(slider);

        var scale = new DockPanel();
        var hi = new TextBlock { Text = $"{o.Max}", FontSize = 11, Foreground = Res("Hint") };
        DockPanel.SetDock(hi, Dock.Right);
        scale.Children.Add(hi);
        scale.Children.Add(new TextBlock { Text = $"{o.Min}", FontSize = 11, Foreground = Res("Hint") });
        panel.Children.Add(scale);

        if (o.Presets.Count > 0)
        {
            var presets = new WrapPanel { Margin = new Thickness(0, 10, 0, -6) };
            foreach (int v in o.Presets)
            {
                var chip = new Button { Content = $"{v}", Padding = new Thickness(12, 0, 12, 0), Height = 28, MinHeight = 28, FontSize = 12, Margin = new Thickness(0, 0, 6, 6) };
                chip.Click += (_, _) => { settle.Stop(); set(v); _ = Write(row, new[] { v }); };
                presets.Children.Add(chip);
            }
            panel.Children.Add(presets);
        }
        AddHelp(panel, o, 8);
        row.Show = x => set(x.First);
        return panel;
    }

    FrameworkElement ChoiceRow(Row row)
    {
        var o = row.Option;
        var panel = new StackPanel();
        panel.Children.Add(Label(o));
        AddHelp(panel, o);
        var buttons = new UniformGrid { Columns = Math.Min(o.Choices.Count, 6), Margin = new Thickness(0, 10, -4, -4) };
        void Paint(int value)
        {
            foreach (Button b in buttons.Children)
            {
                bool on = (int)b.Tag == value;
                b.Background = on ? Res("SelBg") : Res("Raised");
                b.BorderBrush = on ? Res("Accent") : Res("Raised");
                b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        foreach (var c in o.Choices)
        {
            var b = new Button { Content = c.Text, Tag = c.Value, Height = 34, Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(0, 0, 4, 4) };
            b.Click += (_, _) =>
            {
                if (row.Editing || !row.Option.Unknown && row.Option.First == c.Value) return;
                Paint(c.Value);
                _ = Write(row, new[] { c.Value });
            };
            buttons.Children.Add(b);
        }
        panel.Children.Add(buttons);
        row.Show = x => Paint(x.Unknown ? int.MinValue : x.First);
        return panel;
    }

    FrameworkElement SwitchRow(Row row)
    {
        var o = row.Option;
        var dock = new DockPanel();
        var toggle = new CheckBox { Style = (Style)FindResource("Switch"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(toggle, o.Name);
        toggle.Click += (_, _) =>
        {
            if (row.Editing) { toggle.IsChecked = !toggle.IsChecked; return; }
            _ = Write(row, new[] { toggle.IsChecked == true ? 1 : 0 });
        };
        DockPanel.SetDock(toggle, Dock.Right);
        dock.Children.Add(toggle);
        var text = new StackPanel();
        text.Children.Add(Label(o));
        AddHelp(text, o);
        dock.Children.Add(text);
        row.Show = x => toggle.IsChecked = x.First != 0;
        return dock;
    }

    FrameworkElement ActionRow(Row row)
    {
        var o = row.Option;
        var dock = new DockPanel();
        var button = new Button { Content = o.Button, Height = 32, Padding = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        button.Click += async (_, _) =>
        {
            if (row.Editing) return;
            button.IsEnabled = false;
            await Write(row, new[] { o.First == 0 ? 1 : 0 }); // düğmenin değeri yok, değişmiş sayılsın
            button.IsEnabled = true;
        };
        DockPanel.SetDock(button, Dock.Right);
        dock.Children.Add(button);
        var text = new StackPanel();
        text.Children.Add(Label(o));
        AddHelp(text, o);
        dock.Children.Add(text);
        return dock;
    }

    (StackPanel Panel, Action<bool> Dirty) ApplyBar(Row row, Func<int[]> value)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        var apply = new Button { Content = T("Apply"), Style = (Style)FindResource("AccentButton"), Width = 96, Height = 32 };
        var cancel = new Button { Content = T("Cancel"), Style = (Style)FindResource("GhostButton"), Height = 32, Margin = new Thickness(6, 0, 0, 0), Foreground = Res("Muted") };
        void Dirty(bool on)
        {
            row.Editing = on;
            apply.IsEnabled = on || row.Option.Unknown;
            cancel.Visibility = on ? Visibility.Visible : Visibility.Hidden;
        }
        apply.Click += async (_, _) =>
        {
            var v = value();
            if (row.Option.Validate(v) is { } bad) { Say(row, bad, Res("Err")); return; }
            await Write(row, v);
        };
        cancel.Click += (_, _) => { Say(row, "", Res("Muted")); Finish(row); };
        bar.Children.Add(apply);
        bar.Children.Add(cancel);
        Dirty(false);
        return (bar, Dirty);
    }

    FrameworkElement StagesRow(Row row)
    {
        var o = row.Option;
        var panel = new StackPanel();
        panel.Children.Add(Label(o));
        AddHelp(panel, o);
        var list = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(list);
        int active = 1;
        var stages = new List<(int X, int Y)>();
        int[] Value() => stages.SelectMany(s => new[] { s.X, s.Y }).Prepend(active).ToArray();
        var (bar, dirty) = ApplyBar(row, Value);
        void Changed() => dirty(!Value().SequenceEqual(row.Option.Value));

        var add = new Button { Content = T("Add stage"), Height = 32, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0) };
        void Render()
        {
            list.Children.Clear();
            for (int i = 0; i < stages.Count; i++)
            {
                int n = i;
                var line = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                bool on = active == n + 1;
                var pick = new Button
                {
                    Content = $"{n + 1}", Width = 30, Height = 30, Padding = new Thickness(0), Margin = new Thickness(0, 0, 12, 0), FontWeight = FontWeights.SemiBold,
                    Background = on ? Res("SelBg") : Res("Raised"), BorderBrush = on ? Res("Accent") : Res("Raised"),
                    ToolTip = on ? T("Active stage") : T("Make this stage active"),
                };
                pick.Click += (_, _) => { active = n + 1; Render(); Changed(); };
                line.Children.Add(pick);
                var remove = new Button { Style = (Style)FindResource("IconButton"), Content = Icons.Make(Icons.Clear, Res("Muted"), 14), ToolTip = T("Delete stage"), IsEnabled = stages.Count > 1, Margin = new Thickness(4, 0, 0, 0) };
                remove.Click += (_, _) =>
                {
                    stages.RemoveAt(n);
                    if (active > n + 1 || active > stages.Count) active = Math.Max(1, active - 1);
                    Render();
                    Changed();
                };
                DockPanel.SetDock(remove, Dock.Right);
                line.Children.Add(remove);
                var (slider, box, set) = NumberPair(o, v => { stages[n] = (v, v); Changed(); });
                var unit = Unit(o.Unit);
                DockPanel.SetDock(unit, Dock.Right);
                DockPanel.SetDock(box, Dock.Right);
                line.Children.Add(unit);
                line.Children.Add(box);
                slider.Margin = new Thickness(0, 0, 14, 0);
                slider.VerticalAlignment = VerticalAlignment.Center;
                line.Children.Add(slider);
                set(stages[n].X);
                list.Children.Add(line);
            }
            add.IsEnabled = stages.Count < o.MaxCount;
        }
        add.Click += (_, _) =>
        {
            int next = Snap(o, Math.Min(o.Max, stages[^1].X * 2));
            stages.Add((next, next));
            Render();
            Changed();
        };
        bar.Children.Insert(0, add);
        bar.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(bar);
        row.Show = x =>
        {
            var now = DeviceOption.StageList(x.Value);
            if (active != x.First || !now.SequenceEqual(stages)) { active = x.First; stages = now; Render(); }
            dirty(false);
        };
        return panel;
    }

    FrameworkElement CurveRow(Row row)
    {
        var o = row.Option;
        var panel = new StackPanel();
        panel.Children.Add(Label(o));
        AddHelp(panel, o);
        var editor = new CurveEditor(o) { Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(editor);
        var (bar, dirty) = ApplyBar(row, () => editor.Value);
        bar.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(bar);
        editor.Changed += () => dirty(!editor.Value.SequenceEqual(row.Option.Value));
        row.Show = x => { editor.Value = x.Value.ToArray(); dirty(false); };
        row.Mark = () => editor.Temperature = Temperature;
        return panel;
    }
}

// çift tık nokta ekler, sağ tık siler
public sealed class CurveEditor : UserControl
{
    const double Left = 40, Bottom = 22, Top = 8, Side = 10;
    const int From = 20;
    int To => _o.TempMax;
    readonly DeviceOption _o;
    readonly Canvas _canvas = new() { Height = 200, Background = Brushes.Transparent, ClipToBounds = false };
    readonly WrapPanel _boxes = new() { Margin = new Thickness(0, 8, 0, -6) };
    List<(int T, int D)> _points = new();
    int _drag = -1;
    double? _temperature;

    public event Action? Changed;

    public int[] Value
    {
        get => _points.SelectMany(p => new[] { p.T, p.D }).ToArray();
        set { _points = DeviceOption.Pairs(value); Draw(); Boxes(); }
    }

    public double? Temperature { get => _temperature; set { _temperature = value; Draw(); } }

    Brush Res(string key) => (Brush)FindResource(key);

    public CurveEditor(DeviceOption o)
    {
        _o = o;
        var panel = new StackPanel();
        panel.Children.Add(new Border { Background = Res("Bg"), CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 6, 6, 4), Child = _canvas });
        panel.Children.Add(_boxes);
        Content = panel;
        _canvas.SizeChanged += (_, _) => Draw();
        _canvas.MouseLeftButtonDown += Down;
        _canvas.MouseMove += Move;
        _canvas.MouseLeftButtonUp += (_, _) => { if (_drag >= 0) { _drag = -1; _canvas.ReleaseMouseCapture(); Boxes(); } };
        _canvas.MouseRightButtonDown += (_, e) => { if (Hit(e.GetPosition(_canvas)) is >= 0 and var i) Remove(i); };
    }

    double W => Math.Max(1, _canvas.ActualWidth - Left - Side);
    double H => _canvas.Height - Bottom - Top;
    double X(double t) => Left + Math.Clamp((t - From) / (To - From), 0, 1) * W;
    int Temp(double x) => (int)Math.Round(From + (x - Left) / W * (To - From));
    double Y(double d) => Top + (1 - Math.Clamp(d, 0, 100) / 100) * H;

    int Hit(Point p)
    {
        for (int i = 0; i < _points.Count; i++)
            if (Math.Abs(p.X - X(_points[i].T)) < 14 && Math.Abs(p.Y - Y(_points[i].D)) < 14) return i;
        return -1;
    }

    void Down(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(_canvas);
        _drag = Hit(p);
        if (_drag < 0 && e.ClickCount == 2 && _points.Count < _o.MaxCount)
        {
            int t = Temp(p.X);
            if (_points.All(q => Math.Abs(q.T - t) >= 2) && t >= From && t <= To)
            {
                _points.Add((t, (int)Math.Round(DeviceOption.CurveAt(Value, t))));
                _points = _points.OrderBy(q => q.T).ToList();
                _drag = _points.FindIndex(q => q.T == t);
                After();
            }
        }
        if (_drag >= 0) _canvas.CaptureMouse();
    }

    void Move(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(_canvas);
        if (_drag < 0) { _canvas.Cursor = Hit(p) >= 0 ? Cursors.SizeAll : null; return; }
        Place(_drag, Temp(p.X), (int)Math.Round((1 - (p.Y - Top) / H) * 100));
        Draw();
    }

    // öncekinin altına inemez, sonrakileri yukarı iter
    void Place(int i, int t, int d)
    {
        t = Math.Clamp(t, i == 0 ? From : _points[i - 1].T + 1, i == _points.Count - 1 ? To : _points[i + 1].T - 1);
        d = Math.Clamp(d, Math.Max(_o.Min, i == 0 ? 0 : _points[i - 1].D), _o.Max);
        if (_o.FullFrom > 0 && i == _points.Count - 1) (t, d) = (Math.Min(t, _o.FullFrom), 100);
        if (_points[i] == (t, d)) return;
        _points[i] = (t, d);
        for (int k = i + 1; k < _points.Count; k++) if (_points[k].D < d) _points[k] = (_points[k].T, d);
        Changed?.Invoke();
    }

    void Remove(int i)
    {
        // son nokta (%100) silinmez
        if (_points.Count <= _o.MinCount || i == _points.Count - 1 && _o.FullFrom > 0) return;
        _points.RemoveAt(i);
        After();
    }

    void After() { Draw(); Boxes(); Changed?.Invoke(); }

    void Draw()
    {
        _canvas.Children.Clear();
        if (_canvas.ActualWidth < 80 || _points.Count == 0) return;
        void Text(string s, double x, double y, HorizontalAlignment align)
        {
            var t = new TextBlock { Text = s, FontSize = 11, Foreground = Res("Hint") };
            t.Measure(new Size(200, 40));
            Canvas.SetLeft(t, align == HorizontalAlignment.Right ? x - t.DesiredSize.Width : x - t.DesiredSize.Width / 2);
            Canvas.SetTop(t, y);
            _canvas.Children.Add(t);
        }
        for (int d = 0; d <= 100; d += 25)
        {
            _canvas.Children.Add(new Line { X1 = Left, X2 = Left + W, Y1 = Y(d), Y2 = Y(d), Stroke = Res("Line"), StrokeThickness = 1 });
            Text(Percent(d), Left - 8, Y(d) - 8, HorizontalAlignment.Right);
        }
        for (int t = From; t <= To; t += To - From > 50 ? 20 : 10) Text($"{t} °C", X(t), Top + H + 4, HorizontalAlignment.Center);
        if (_o.Min > 0)
        {
            var low = new Rectangle { Width = W, Height = Math.Max(0, Y(0) - Y(_o.Min)), Fill = Res("Raised"), Opacity = .5 };
            Canvas.SetLeft(low, Left);
            Canvas.SetTop(low, Y(_o.Min));
            _canvas.Children.Add(low);
        }
        var line = new PointCollection { new(X(From), Y(_points[0].D)) };
        foreach (var (t, d) in _points) line.Add(new Point(X(t), Y(d)));
        line.Add(new Point(X(To), Y(_points[^1].D)));
        _canvas.Children.Add(new Polyline { Points = line, Stroke = Res("Accent"), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round });
        if (_temperature is { } now)
        {
            double x = X(now);
            _canvas.Children.Add(new Line { X1 = x, X2 = x, Y1 = Top, Y2 = Top + H, Stroke = Res("Muted"), StrokeDashArray = new DoubleCollection { 3, 3 } });
            Text(T($"now {now:0}°"), Math.Clamp(x, Left + 34, Left + W - 34), Top - 4, HorizontalAlignment.Center);
        }
        foreach (var (t, d) in _points)
        {
            var dot = new Ellipse { Width = 12, Height = 12, Fill = Res("Text"), Stroke = Res("Accent"), StrokeThickness = 2 };
            Canvas.SetLeft(dot, X(t) - 6);
            Canvas.SetTop(dot, Y(d) - 6);
            _canvas.Children.Add(dot);
        }
    }

    void Boxes()
    {
        _boxes.Children.Clear();
        for (int i = 0; i < _points.Count; i++)
        {
            int n = i;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 6) };
            TextBox Box(int value, bool temp)
            {
                var b = new TextBox { Text = $"{value}", Width = 44, Height = 28, MinHeight = 28, FontSize = 12, HorizontalContentAlignment = HorizontalAlignment.Right, ToolTip = temp ? T("Temperature") : T("Power") };
                void Commit()
                {
                    if (int.TryParse(b.Text.Trim(), out int v) && n < _points.Count)
                    {
                        var before = _points[n];
                        Place(n, temp ? v : before.T, temp ? before.D : v);
                        if (_points[n] != before) { Draw(); Boxes(); return; }
                    }
                    b.Text = $"{value}";
                }
                b.LostKeyboardFocus += (_, _) => Commit();
                b.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); } };
                return b;
            }
            row.Children.Add(Box(_points[n].T, true));
            row.Children.Add(new TextBlock { Text = "°C", FontSize = 11, Foreground = Res("Hint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0) });
            row.Children.Add(Box(_points[n].D, false));
            row.Children.Add(new TextBlock { Text = "%", FontSize = 11, Foreground = Res("Hint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
            _boxes.Children.Add(row);
        }
    }
}
