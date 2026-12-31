using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using RaytopusStudio.Core.Cooling;
using RaytopusStudio.Core.Kraken;

namespace RaytopusStudio;

public sealed class CoolingView : UserControl
{
    static readonly Color[] SeriesColors =
    {
        Color.FromRgb(0x4C, 0x9B, 0xE8), Color.FromRgb(0xE3, 0xA8, 0x4A), Color.FromRgb(0x5C, 0xC9, 0x8A),
        Color.FromRgb(0xC4, 0x8F, 0xD8), Color.FromRgb(0xA0, 0xA4, 0xAE), Color.FromRgb(0xE5, 0x7D, 0x6A),
    };

    public static string SwitchName => T("Cooling control");
    public static string OffResult => T("You can turn it off whenever you like: the graphics card and motherboard go back to their previous values. The Kraken does not report its previous curve, so it is given a safe one.");

    public static string Untried => T("Not tried on real fans and pumps yet. We recommend leaving it off for now; if you turn it on, keep an eye on the temperatures.");

    readonly CoolingService _svc;
    readonly CoolingSwitch _switch;
    readonly Func<bool, Task> _turn;
    readonly CheckBox _toggle = new() { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(24, 1, 0, 0) };
    readonly StackPanel _control = new();
    string _controlShape = "";
    readonly Action<CoolingDevice> _openSettings;
    readonly Action _elevate;
    readonly StackPanel _devices = new();
    readonly StackPanel _sources = new();
    readonly Canvas _chart = new() { Height = 190, ClipToBounds = true };
    readonly WrapPanel _legend = new() { Margin = new Thickness(0, 8, 0, 0) };
    readonly Grid _overview = new();
    bool _built;

    Brush Res(string key) => (Brush)FindResource(key);

    public CoolingView(CoolingService svc, CoolingSwitch sw, Func<bool, Task> turn, Action<CoolingDevice> openSettings, Action elevate)
    {
        (_svc, _switch, _turn) = (svc, sw, turn);
        (_openSettings, _elevate) = (openSettings, elevate);
        Content = _overview;
        Loaded += (_, _) => { Build(); Refresh(); };
        _svc.Updated += () => Dispatcher.BeginInvoke(() => { if (IsVisible) Refresh(); });
        _switch.Changed += () => Dispatcher.BeginInvoke(() => { if (IsVisible) Refresh(); });
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
        _chart.SizeChanged += (_, _) => DrawChart();
    }

    void Build()
    {
        if (_built) return;
        _built = true;
        _overview.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _overview.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });

        var left = new StackPanel { Margin = new Thickness(32, 22, 28, 32) };
        left.Children.Add(new TextBlock { Text = T("Cooling"), Style = (Style)FindResource("PageHeading"), Margin = new Thickness(0, 0, 0, 22) });
        left.Children.Add(ControlCard());

        var chartCard = new StackPanel();
        var chartHead = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        chartHead.Children.Add(new TextBlock { Text = T("Temperatures over the last 3 minutes"), FontWeight = FontWeights.SemiBold });
        chartCard.Children.Add(chartHead);
        chartCard.Children.Add(_chart);
        chartCard.Children.Add(_legend);
        left.Children.Add(new Border { BorderBrush = Res("Line"), BorderThickness = new Thickness(1), Background = Res("Panel"), CornerRadius = new CornerRadius(8), Padding = new Thickness(18, 16, 18, 14), Margin = new Thickness(0, 14, 0, 0), Child = chartCard });
        left.Children.Add(_devices);
        var scroll = new ScrollViewer { Content = left, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _overview.Children.Add(scroll);

        var right = new StackPanel { Margin = new Thickness(18, 26, 20, 20) };
        right.Children.Add(SectionLabel(T("Sources"), 0));
        right.Children.Add(_sources);
        var side = new Border { Background = Res("Panel"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1, 0, 0, 0), Child = new ScrollViewer { Content = right, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        Grid.SetColumn(side, 1);
        _overview.Children.Add(side);
    }

    TextBlock SectionLabel(string text, double top = 22) =>
        new() { Text = text, Style = (Style)FindResource("SectionLabel"), Margin = new Thickness(0, top, 0, 4) };

    Border ControlCard()
    {
        _toggle.Style = (Style)FindResource("Switch");
        AutomationProperties.SetName(_toggle, SwitchName);
        _toggle.Click += async (_, _) =>
        {
            bool on = _toggle.IsChecked == true;
            _toggle.IsEnabled = false;
            try { await _turn(on); }
            finally
            {
                _toggle.IsEnabled = true;
                RenderControl();
            }
        };
        var row = new DockPanel();
        DockPanel.SetDock(_toggle, Dock.Right);
        row.Children.Add(_toggle);
        row.Children.Add(_control);
        return new Border { BorderBrush = Res("Line"), BorderThickness = new Thickness(1), Background = Res("Panel"), CornerRadius = new CornerRadius(8), Padding = new Thickness(18, 16, 18, 16), Child = row };
    }

    void RenderControl()
    {
        bool on = _switch.On;
        if (_toggle.IsEnabled) _toggle.IsChecked = on; // onaydan vazgeçilmiş olabilir
        var (debts, waiting, outcome) = (_switch.Debts, _switch.Waiting, _switch.Outcome);
        string shape = $"{on}|{string.Join("|", debts)}|{string.Join("|", waiting)}|{outcome}";
        if (shape == _controlShape) return;
        _controlShape = shape;
        _control.Children.Clear();
        _control.Children.Add(new TextBlock { Text = SwitchName, FontWeight = FontWeights.SemiBold });
        Line(on
            ? T($"On: speeds follow the settings you chose on the product pages; the PC decides for the rest. Speeds set by Raytopus never drop below the safety limit (graphics card {GpuControl.Floor}%, pump {KrakenProfiles.PumpFloor}%, radiator fan {KrakenProfiles.FanFloor}%, motherboard {BoardFans.Floor}%) and rise to 100% as temperatures climb.")
            : T("Off: the PC itself decides the fan and pump speeds and the graphics card's power and temperature limits. Raytopus only watches and warns you if something is dangerous."), Res("Text"), 13);
        Line(Untried, Res("Warn"));
        if (on) Line(OffResult, Res("Muted"));
        if (waiting.Count > 0) Line(T($"Your saved choices: {string.Join("; ", waiting)}. They are applied when you turn on control."), Res("Muted"));
        if (outcome is { } o) Line(o.Text, o.Bad ? Res("Warn") : Res("Ok"));
        foreach (var d in debts)
        {
            Line(d.Text, Res("Warn"));
            if (!d.NeedsAdmin) continue;
            var b = new Button { Content = T("Restart as administrator"), Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            b.Click += (_, _) => _elevate();
            _control.Children.Add(b);
        }

        void Line(string text, Brush color, double size = 12) => _control.Children.Add(new TextBlock
        {
            Text = text, Foreground = color, FontSize = size, TextWrapping = TextWrapping.Wrap, LineHeight = size + 6, Margin = new Thickness(0, 6, 0, 0),
        });
    }

    void Refresh()
    {
        if (!_built) return;
        RenderControl();
        var devices = _svc.Devices;
        RenderDevices(devices);
        RenderSources();
        DrawChart();
    }

    void RenderDevices(IReadOnlyList<CoolingDevice> devices)
    {
        _devices.Children.Clear();
        if (devices.Count == 0)
        {
            _devices.Children.Add(new TextBlock { Text = _svc.Started ? T("No readable cooling source yet. The list on the right shows the state of each source.")
                : T("Raytopus opened in safe start: temperatures, fans and pump are not read. Fans and pump are running on their own settings."), Foreground = Res("Muted"), Margin = new Thickness(0, 16, 0, 0), TextWrapping = TextWrapping.Wrap });
            return;
        }
        foreach (var d in devices)
        {
            var card = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            {
                var moreRow = new StackPanel { Orientation = Orientation.Horizontal };
                moreRow.Children.Add(new TextBlock { Text = T("Settings"), VerticalAlignment = VerticalAlignment.Center });
                var chev = Icons.Make("M10,7 L15,12 L10,17", Res("Muted"), 13);
                chev.Margin = new Thickness(6, 0, 0, 0);
                moreRow.Children.Add(chev);
                var more = new Button { Content = moreRow, Padding = new Thickness(12, 0, 10, 0), Height = 30, MinHeight = 30, FontSize = 12, VerticalAlignment = VerticalAlignment.Top };
                more.Click += (_, _) => _openSettings(d);
                DockPanel.SetDock(more, Dock.Right);
                head.Children.Add(more);
            }
            var title = new StackPanel();
            var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
            nameRow.Children.Add(new TextBlock { Text = d.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            if (d.Tier != SafetyTier.Safe) nameRow.Children.Add(new TextBlock { Text = T("uses a kernel driver"), FontSize = 12, Foreground = Res("Warn"), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = T("May clash with anti-cheat software") });
            title.Children.Add(nameRow);
            title.Children.Add(new TextBlock { Text = d.Source + (d.Note != null ? ". " + d.Note : ""), FontSize = 12, Foreground = Res("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            head.Children.Add(title);
            card.Children.Add(head);

            var table = new Grid();
            foreach (var w in new[] { 1.5, 1.0, 2.0, 1.5 })
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
            int row = 0;
            void Cell(string text, int col, bool strong = false, Brush? fg = null, double size = 13)
            {
                var t = new TextBlock { Text = text, FontSize = size, Margin = new Thickness(0, 9, 12, 9), FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, Foreground = fg ?? Res("Text"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                if (strong) (t.FontFamily, t.FontWeight) = ((FontFamily)FindResource("Display"), FontWeights.Normal);
                Grid.SetRow(t, row); Grid.SetColumn(t, col);
                table.Children.Add(t);
            }
            void NewRow()
            {
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                if (row > 0)
                {
                    var line = new Border { BorderBrush = Res("Line"), BorderThickness = new Thickness(0, 1, 0, 0) };
                    Grid.SetRow(line, row); Grid.SetColumnSpan(line, 4);
                    table.Children.Add(line);
                }
            }
            foreach (var s in d.Sensors)
            {
                NewRow();
                Cell(s.Name + T(" temperature"), 0, fg: Res("Muted"));
                Cell(s.Text, 1, strong: true, size: 15);
                AddBar(table, row, Math.Clamp((s.Value - 20) / 80.0, 0, 1), SeriesColorFor(d.Id + "/" + s.Id));
                Cell(T("Sensor"), 3, fg: Res("Hint"), size: 12);
                row++;
            }
            foreach (var c in d.Channels)
            {
                NewRow();
                Cell(c.IsPump && !c.Name.Contains(T("Pump")) ? T("Pump (") + c.Name + ")" : c.Name, 0, fg: Res("Muted"));
                Cell((c.Rpm is { } r ? $"{r:0} RPM" : "–") + (c.Duty is { } du ? ", " + Percent(du) : ""), 1, strong: true, size: 15);
                if (c.Curve is { } curve) AddCurve(table, row, curve);
                else AddBar(table, row, (c.Duty ?? 0) / 100.0, Color.FromRgb(0xA0, 0xA4, 0xAE));
                Cell(c.Control, 3, fg: Res("Hint"), size: 12);
                row++;
            }
            card.Children.Add(table);
            _devices.Children.Add(new Border
            {
                Background = Res("Panel"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(18, 16, 18, 8), Margin = new Thickness(0, 14, 0, 0), Child = card,
            });
        }
    }

    static void AddBar(Grid table, int row, double frac, Color color)
    {
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromRgb(0x26, 0x28, 0x2D)), VerticalAlignment = VerticalAlignment.Center };
        var fill = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(color), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        var g = new Grid { Margin = new Thickness(0, 0, 18, 0) };
        g.Children.Add(track);
        g.Children.Add(fill);
        g.SizeChanged += (_, e) => fill.Width = Math.Max(frac > 0 ? 6 : 0, e.NewSize.Width * frac);
        Grid.SetRow(g, row); Grid.SetColumn(g, 2);
        table.Children.Add(g);
    }

    static void AddCurve(Grid table, int row, IReadOnlyList<(double Temp, double Duty)> curve)
    {
        var c = new Canvas { Height = 26, Margin = new Thickness(0, 4, 18, 4), ClipToBounds = true };
        c.SizeChanged += (_, e) =>
        {
            c.Children.Clear();
            double w = e.NewSize.Width, h = e.NewSize.Height;
            var pts = new PointCollection { new(0, h - curve[0].Duty / 100 * h) };
            foreach (var (t, d) in curve) pts.Add(new Point(Math.Clamp((t - 20) / 80, 0, 1) * w, h - d / 100 * h));
            pts.Add(new Point(w, h - curve[^1].Duty / 100 * h));
            c.Children.Add(new Polyline { Points = pts, Stroke = Brushes.Silver, StrokeThickness = 1.5 });
        };
        Grid.SetRow(c, row); Grid.SetColumn(c, 2);
        table.Children.Add(c);
    }

    void RenderSources()
    {
        _sources.Children.Clear();
        foreach (var p in _svc.Providers)
        {
            var box = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            string status = _svc.Started ? p.Status : T("Not connected");
            bool ok = _svc.Reads(p);
            var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
            nameRow.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = ok ? Res("Ok") : Res("Warn"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            nameRow.Children.Add(new TextBlock { Text = p.Name, FontSize = 13, FontWeight = FontWeights.SemiBold });
            box.Children.Add(nameRow);
            box.Children.Add(new TextBlock { Text = status.Replace(" · ", ", "), FontSize = 12, Foreground = Res("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            if (p is AsusBiosCooling && p.Status.Contains(T("administrator"), StringComparison.OrdinalIgnoreCase))
            {
                var btn = new Button { Content = T("Restart as administrator"), Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(8, 5, 8, 5), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left,
                    ToolTip = T("The motherboard's BIOS fan interface needs administrator rights. Raytopus reopens as administrator; Windows asks for your approval.") };
                btn.Click += (_, _) => _elevate();
                box.Children.Add(btn);
            }
            _sources.Children.Add(box);
        }
        _sources.Children.Add(SectionLabel(T("Known limitation"), 28));
        _sources.Children.Add(new TextBlock
        {
            Text = T("CPU temperature and motherboard fan speeds can't be read without a kernel driver. Raytopus doesn't install one so it won't clash with games. Your fans are still safe: the motherboard keeps running its own curve based on CPU temperature."),
            FontSize = 12, Foreground = Res("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
        });
    }

    readonly Dictionary<string, Color> _seriesColor = new();

    Color SeriesColorFor(string key)
    {
        if (!_seriesColor.TryGetValue(key, out var c)) _seriesColor[key] = c = SeriesColors[_seriesColor.Count % SeriesColors.Length];
        return c;
    }

    void DrawChart()
    {
        _chart.Children.Clear();
        _legend.Children.Clear();
        double w = _chart.ActualWidth, h = _chart.ActualHeight;
        if (w < 10 || h < 10) return;
        var series = _svc.Devices.SelectMany(d => d.Sensors.Where(s => s.Kind == SensorKind.Temperature)
            .Select(s => (Key: d.Id + "/" + s.Id, Label: $"{Short(d.Name)} {s.Name}", Data: _svc.History(d.Id + "/" + s.Id)))).Where(x => x.Data.Length > 0).ToList();
        if (series.Count == 0) return;
        double lo = Math.Floor((series.Min(x => x.Data.Min()) - 3) / 10) * 10, hi = Math.Ceiling((series.Max(x => x.Data.Max()) + 3) / 10) * 10;
        if (hi - lo < 20) hi = lo + 20;
        for (double v = lo; v <= hi; v += 10)
        {
            double y = h - (v - lo) / (hi - lo) * (h - 4) - 2;
            _chart.Children.Add(new Line { X1 = 30, X2 = w, Y1 = y, Y2 = y, Stroke = new SolidColorBrush(Color.FromRgb(0x2A, 0x2C, 0x32)), StrokeThickness = 1 });
            var t = new TextBlock { Text = $"{v:0}°", FontSize = 11, Foreground = Res("Hint") };
            Canvas.SetLeft(t, 0); Canvas.SetTop(t, Math.Clamp(y - 8, 0, h - 16));
            _chart.Children.Add(t);
        }
        foreach (var s in series)
        {
            var color = SeriesColorFor(s.Key);
            var pts = new PointCollection();
            int n = s.Data.Length;
            for (int i = 0; i < n; i++)
            {
                double x = 30 + (w - 30) * (CoolingService.HistorySeconds - n + i) / (CoolingService.HistorySeconds - 1.0);
                pts.Add(new Point(x, h - (s.Data[i] - lo) / (hi - lo) * (h - 4) - 2));
            }
            _chart.Children.Add(new Polyline { Points = pts, Stroke = new SolidColorBrush(color), StrokeThickness = 1.6 });
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 0) };
            item.Children.Add(new Rectangle { Width = 10, Height = 3, Fill = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            item.Children.Add(new TextBlock { Text = $"{s.Label} {s.Data[^1]:0.0}°", FontSize = 12, Foreground = Res("Muted") });
            _legend.Children.Add(item);
        }
    }

    static string Short(string name) => name.Replace("NVIDIA GeForce ", "").Replace("NZXT ", "");
}
