using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Lighting;
using RaytopusStudio.Core.Maps;
using RaytopusStudio.Imza;

namespace RaytopusStudio;

public partial class MainWindow : Window
{
    const double Cell = ArtGeometry.Cell, Pad = 12, LabelH = 28, MinCardWidth = 80, Snap = 8;

    sealed class DeviceView
    {
        public required RgbDevice Device;
        public required int Ordinal;
        public Grid Container = null!;
        // pencere kapalıyken yok
        public ProductArt? Picture;
        public DeviceArt? Art;
        public ArtGeometry Geometry => Picture!.Geometry;
        public readonly Dictionary<double, Viewbox> Thumbs = new();
        public int[] Shown = Array.Empty<int>();
        public readonly SolidColorBrush Dot = new(Colors.Black);
        public Point[] Rel = Array.Empty<Point>();
        public LoopDevice Loop = null!;
        public LedSurface Surface => Loop.Surface;
        public ControlDecision Decision { get => Loop.Decision; set => Loop.Decision = value; }
        public Rgb[]? Drawn;
        public TextBlock Title = null!;
        public bool Reverse;
        public Border Row = null!;
        public TextBlock RowInfo = null!;
        public Ellipse ChipDot = null!;
        public TextBlock ChipText = null!;
        public double X, Y;
        public int Rotation;
        public ControlOverride Override = ControlOverride.Auto;
        public bool IgnoreConflict;
    }

    static readonly string[] SwatchColors =
    {
        "#FF1E1E", "#FF6A00", "#FFC800", "#7CFF00", "#00FF6A", "#00DCFF", "#0070FF",
        "#6A00FF", "#C000FF", "#FF00A0", "#FFB070", "#FFFFFF", "#000000",
    };

    static readonly (ControlOverride Value, string Label)[] OverrideOptions =
    {
        (ControlOverride.Auto, T("Automatic")), (ControlOverride.Live, T("Live")),
        (ControlOverride.Static, T("Static")), (ControlOverride.Off, T("Off")),
    };

    readonly AppSettings _settings = AppSettings.Load();
    readonly List<DeviceView> _views = new();
    readonly LightingLoop _loop;
    readonly DeviceManager _manager;
    readonly Core.Kraken.KrakenService _kraken;
    Core.Cooling.CoolingService? _cooling;
    bool _shutDown;

    DeviceView? _selected, _drag;
    Point _dragOffset;
    int _z = 10;

    readonly string? _screenshotPath;
    readonly string? _screenshotSelect;

    Brush Res(string key) => (Brush)FindResource(key);

    public MainWindow()
    {
        InitializeComponent();

        var args = Environment.GetCommandLineArgs();
        int si = Array.IndexOf(args, "--screenshot");
        if (si >= 0 && si + 1 < args.Length) _screenshotPath = args[si + 1];
        int ss = Array.IndexOf(args, "--select");
        if (ss >= 0 && ss + 1 < args.Length) _screenshotSelect = args[ss + 1];
        _forceDemo = args.Contains("--demo") || (_screenshotPath != null && !args.Contains("--live"));
        if (_screenshotPath != null)
        {
            // görüntü alırken pencere ekranların dışında açılır
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top) = (SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 100, SystemParameters.VirtualScreenTop);
            (ShowActivated, ShowInTaskbar) = (false, false);
        }
        int size = Array.IndexOf(args, "--size"); // 1180x660
        if (size >= 0 && size + 1 < args.Length && args[size + 1].Split('x') is [var sw, var sh] && int.TryParse(sw, out int pw) && int.TryParse(sh, out int ph)) (Width, Height) = (pw, ph);

        // donanıma dokunan ilk satırdan önce
        _safeStart = args.Contains(Core.Diagnostics.StartGuard.SafeArg) || IsRealRun && !_startGuard.Begin();

        _loop = new LightingLoop(_engine, (d, frame) => _manager!.Submit(d, frame), _audio.Read);
        _loop.FrameChanged += OnFrameChanged;
        _coolingSwitch = _forceDemo ? new(args.Contains("--cooling-on")) : new(Core.Cooling.CoolingSwitch.DefaultFile, readOnly: !IsRealRun);
        if (IsRealRun && _startGuard.Unfinished >= Core.Diagnostics.StartGuard.Limit && _coolingSwitch.On)
        {
            _coolingClosed = true;
            _coolingSwitch.Set(false, T("Turned off for safety because Raytopus did not finish starting the last few times."));
        }
        if (_forceDemo) _demoCooling = new();
        _kraken = _demoCooling is { } demo ? new(_coolingSwitch) { OpenDevice = () => demo.Kraken, PollMs = 250, VerifyMs = 500 } : new(_coolingSwitch) { MonitorOnly = !IsRealRun };

        HostBox.Text = _settings.Host;
        BuildTabs();
        BuildModeButtons();
        InitLighting();

        _manager = new DeviceManager(Dispatcher)
        {
            Held = _safeStart,
            Engine = new OpenRgbEngine { Mode = _settings.OpenRgb, RememberedPath = _settings.OpenRgbPath },
            SavedZoneSizes = d => _settings.ZoneSizes.TryGetValue(d.Key, out var z) ? z : null,
            DevicesIdentified = OnDevicesIdentified,
            ZoneSizeLearned = (key, zone, leds) =>
            {
                if (!_settings.LearnZoneSize(key, zone, leds)) return;
                Core.Diagnostics.Log.Info("Settings", $"LED count learned: {key} · {zone} = {leds}");
                ScheduleSave();
            },
        };
        _manager.Engine.Load(_settings.OpenRgbUnknown, _settings.OpenRgbStamp);
        _manager.Engine.MemoryChanged += (unknown, stamp) => Dispatcher.BeginInvoke(() =>
        {
            (_settings.OpenRgbUnknown, _settings.OpenRgbStamp) = (unknown, stamp);
            ScheduleSave();
            RenderUsbList();
        });
        ApplyHost();
        _manager.DevicesChanged += ReloadDevices;
        _manager.AppsChanged += ApplyDecisions;
        if (IsLive) _manager.AppsChanged += () => _kraken.SetCamRunning(_manager.RunningApps.Contains("NZXT CAM"));
        _manager.TargetsInvalidated += ApplyDecisions;
        _manager.ProcessesRead += CheckLinkedApps;
        (bool, bool) krakenShown = default;
        _kraken.Updated += () =>
        {
            var now = (_kraken.IsConnected, _kraken.CanWrite);
            if (now == krakenShown) return;
            krakenShown = now;
            Dispatcher.BeginInvoke(RenderUsbList);
        };
        _kraken.LoadDesired(_settings.LoadKrakenPreset());
        _kraken.DesiredChanged += p => Dispatcher.BeginInvoke(() => { _settings.SaveKrakenPreset(p); _settings.Save(); });
        _kraken.Alert += a => Dispatcher.BeginInvoke(() =>
        {
            if (a.Critical || a.Kind == Core.Kraken.KrakenAlertKind.LiquidHot) _tray?.ShowHint(a.Critical ? T("Kraken: attention") : "Kraken", a.Message);
            Note("Kraken: " + a.Message, warn: a.Critical);
        });
        if (!_safeStart) _kraken.Start();
        _nvidia = new Core.Cooling.NvidiaCooling(_coolingSwitch)
        {
            Saved = _settings.DeviceOptions, ReadOnly = !IsRealRun, Guard = IsRealRun ? new Core.Cooling.FanGuard() : null,
        };
        if (IsRealRun) Core.Diagnostics.CrashGuard.LastAct = _nvidia.Suspend; // çökerse fan karta dönsün
        var bios = new Core.Cooling.AsusBiosCooling();
        _boardFans = _demoCooling != null ? new Core.Cooling.BoardFans(_demoCooling.Bios, _coolingSwitch)
            : new Core.Cooling.BoardFans(bios, _coolingSwitch) { ReadOnly = !IsRealRun, Allowed = Core.Cooling.AsusBiosCooling.IsElevated };
        _cooling = new Core.Cooling.CoolingService(new Core.Cooling.ICoolingProvider[] { _nvidia, new Core.Cooling.KrakenCooling(_kraken), bios });
        _krakenSettings = new Core.Kraken.KrakenSettings(_kraken);
        if (_settings.DeviceOptions.TryGetValue(Product.KrakenKey, out var krakenSaved)) _krakenSettings.Load(krakenSaved);
        _krakenSettings.Changed += (id, value) => Dispatcher.BeginInvoke(() => { _settings.SaveDeviceOption(Product.KrakenKey, id, value); ScheduleSave(); });
        if (_demoCooling != null)
        {
            _demoGpu = new Core.Cooling.GpuControl(_demoCooling.Gpu, _coolingSwitch);
            _coolingSwitch.Attach(_demoGpu);
            _cooling.Updated += () => _demoGpu.Tick(52);
        }
        _coolingSwitch.Changed += () => Dispatcher.BeginInvoke(OnCoolingTurned);
        KrakenHost.Content = new CoolingView(_cooling, _coolingSwitch, TurnCooling,
            d => { if (AllProducts().FirstOrDefault(p => p.Cooling?.Id == d.Id) is { } p) OpenProduct(p.Key, "settings"); }, RestartElevated);
        DateTime coolDrawn = DateTime.MinValue;
        _cooling.Updated += () => Dispatcher.BeginInvoke(() =>
        {
            if (_page == Page.Device) { if (_pageTab == "settings") RefreshInfoPages(); return; }
            if (_page != Page.Dashboard || (DateTime.Now - coolDrawn).TotalSeconds < 5) return;
            coolDrawn = DateTime.Now;
            RefreshInfoPages();
        });
        if (!_safeStart) _cooling.Start();
        NavDashboard.Click += (_, _) => { if (_page == Page.Device) ShowPage(Page.Dashboard); };
        _manager.UsbChanged += RenderUsbList;
        _manager.StatusChanged += RenderStatus;
        _manager.StatusChanged += () => { if (_page == Page.Settings) RenderOpenRgb(); };
        _manager.Warning += msg => Note(msg, warn: true);

        _lowPreview.Tick += (_, _) => { _lowPreview.Stop(); DrawPreview(); };
        _secondTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _secondTimer.Tick += (_, _) => EverySecond();
        IsVisibleChanged += (_, _) => OnShown();
        ReloadDevices();
        _loop.Start();
        _secondTimer.Start();

        Loaded += (_, _) =>
        {
            StartRuntime();
            FitStage();
            if (_screenshotPath != null) ScheduleScreenshot();
        };
        Closing += OnClosing;
    }

    public Core.Peripherals.PeripheralService? Peripherals { get; private set; }
    readonly HashSet<string> _lowBatteryWarned = new();

    void StartPeripherals()
    {
        Peripherals = _forceDemo ? DemoHardware.Peripherals()
            : new Core.Peripherals.PeripheralService(() => _manager.UsbDevices, () => _manager.IcueDevices, _manager.ReadIcueBattery)
            {
                ReadOnly = !IsRealRun, DirectBatteries = _manager.DirectBatteries,
                Taken = u => Core.Discovery.VendorSoftware.ConflictFor(u.Vendor, u.Product, _manager.RunningApps) != null,
            };
        Peripherals.LoadWanted(_forceDemo ? new() : _settings.DeviceOptions);
        Peripherals.Changed += (key, id, value) => Dispatcher.BeginInvoke(() => { _settings.SaveDeviceOption(key, id, value); ScheduleSave(); });
        Peripherals.Updated += () => Dispatcher.BeginInvoke(() =>
        {
            foreach (var p in Peripherals.Devices)
            {
                // %30'u geçince yeniden uyarır
                if (p.Battery is { } b && b <= 15 && p.Charging != true && _lowBatteryWarned.Add(p.Key))
                    _tray?.ShowHint(T("Battery low"), $"{p.Name}: {Percent(b)}");
                else if (p.Battery is > 30) _lowBatteryWarned.Remove(p.Key);
            }
            RefreshInfoPages();
        });
        _manager.UsbChanged += Peripherals.Refresh;
        _manager.DevicesChanged += Peripherals.Refresh;
        _manager.DirectBatteryRead += Peripherals.Refresh;
        _manager.AppsChanged += Peripherals.Refresh;
        Peripherals.Start();
    }

    readonly bool _forceDemo;
    readonly DispatcherTimer _secondTimer;
    TrayIcon? _tray;
    HardwareEvents? _hardware;
    bool _runtimeStarted, _exiting, _sessionEnding;

    readonly Core.Diagnostics.StartGuard _startGuard = new();
    bool _safeStart;

    bool IsRealRun => _screenshotPath == null && !_forceDemo && !Environment.GetCommandLineArgs().Contains("--smoke");

    bool IsPreviewVisible => IsVisible && WindowState != WindowState.Minimized;

    public void StartRuntime()
    {
        if (_runtimeStarted) return;
        _runtimeStarted = true;
        _hardware = new HardwareEvents(_manager.NotifyHardwareChanged);
        _manager.Start(autoConnect: !_forceDemo);
        SystemEvents.PowerModeChanged += OnPowerMode;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        Application.Current.SessionEnding += (_, e) =>
        {
            Core.Diagnostics.Log.Info("App", e.ReasonSessionEnding == ReasonSessionEnding.Logoff ? "Windows session is ending" : "Windows asked to close");
            _sessionEnding = true;
            ShutdownDevices();
        };
        int pi = Array.IndexOf(Environment.GetCommandLineArgs(), "--profile");
        if (pi > 0) SwitchProfile(Environment.GetCommandLineArgs()[pi + 1]);

        if (!_safeStart) StartPeripherals();
        StartUpdates();
        if (IsRealRun)
        {
            if (Environment.ProcessPath is { } exe) Core.Autostart.Sync(_settings.StartWithWindows, exe);
            _tray = new TrayIcon(
                open: ShowFromTray,
                rescan: () => _ = RescanAsync(),
                autostartOn: () => Core.Autostart.State() == Core.AutostartState.On,
                setAutostart: on =>
                {
                    _settings.StartWithWindows = on;
                    _settings.Save();
                    if (Environment.ProcessPath is { } exe) Core.Autostart.Sync(on, exe);
                },
                exit: ExitApp);
            _tray.SetStatus(_manager.Status);
            if (_safeStart) _tray.ShowHint(T("Raytopus opened in safe start"), T("The last few starts did not finish, so no devices were connected. Open Raytopus to connect."));
        }
    }

    async Task RescanAsync()
    {
        if (_safeStart)
        {
            _safeStart = false;
            if (IsRealRun) _startGuard.Retry();
            Core.Diagnostics.Log.Info("App", "Left safe start: connecting to devices");
            _kraken.Start();
            _cooling?.Start();
            StartPeripherals();
            UpdateInputs();
        }
        await _manager.RescanAsync();
    }

    public void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    void OnShown()
    {
        if (IsPreviewVisible) DrawDevices();
        UpdatePreviewState();
        if (!IsPreviewVisible) return;
        _dashDrawn = DateTime.MinValue;
        RefreshInfoPages();
        if (_page == Page.Settings) { RenderAutostart(); RenderSupported(); }
    }

    public void ExitApp()
    {
        _exiting = true;
        Core.Diagnostics.Log.Info("App", "Exit requested");
        Close();
        ShutdownDevices();
        Application.Current.Shutdown();
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_tray != null && _settings.CloseToTray && !_exiting && !_sessionEnding)
        {
            e.Cancel = true;
            Hide();
            if (!_settings.TrayHintShown)
            {
                _settings.TrayHintShown = true;
                _settings.Save();
                _tray.ShowHint(T("Raytopus is running in the background"), T("Your lights keep running. Use the tray icon to open or exit."));
            }
            return;
        }
        ShutdownDevices();
    }

    void ShutdownDevices()
    {
        if (_shutDown) return;
        _shutDown = true;
        _startGuard.Finish();
        _nvidia.Suspend(); // önce fan: Windows kapanışı yarıda kesebilir
        _secondTimer.Stop();
        _loop.Dispose();
        Peripherals?.Dispose();
        _updateTimer.Stop();
        _updater?.Dispose();
        _tray?.Dispose();
        _tray = null;
        _hardware?.DestroyHandle();
        SystemEvents.PowerModeChanged -= OnPowerMode;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _settings.Host = HostBox.Text.Trim();
        _settings.OpenRgbPath = _manager.Engine.RememberedPath;
        _settings.ActiveProfile = _links.Own(_settings.ActiveProfile);
        _settings.Save();
        try { _manager.Shutdown(_settings.OnExit); }
        catch (Exception ex) { Core.Diagnostics.Log.Error("App", "Could not bring devices to their exit state", ex); }
        StopInputs();
        _manager.Dispose();
        _cooling?.Dispose();
        _kraken.Dispose();
    }

    // uykuya geçmeden bitmeli, bu yüzden Invoke
    void OnPowerMode(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is PowerModes.Suspend or PowerModes.Resume) Core.Diagnostics.Log.Info("Power", e.Mode == PowerModes.Suspend ? "Going to sleep" : "Woke up from sleep");
        if (e.Mode == PowerModes.Suspend)
        {
            _nvidia.Suspend();
            BeforeDark(() => { _manager.Suspend(PauseReason.Sleep, _settings.DarkOnSleep); _loop.Paused = true; });
        }
        else if (e.Mode == PowerModes.Resume)
            Dispatcher.BeginInvoke(() =>
            {
                Note(T("Back from sleep, reconnecting devices…"));
                _manager.Resume(PauseReason.Sleep);
                _kraken.Reapply();
                _nvidia.Resume();
                Peripherals?.AfterSleep();
            });
    }

    // Windows en çok 2 sn bekletilir
    void BeforeDark(Action a)
    {
        try { Dispatcher.Invoke(a, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(2)); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { Core.Diagnostics.Log.Warn("Power", "Could not dim the lights before sleep: the UI is busy"); }
    }

    void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock && _settings.DarkOnSleep)
            BeforeDark(() => { _manager.Suspend(PauseReason.Lock, dark: true); _loop.Paused = true; });
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
            Dispatcher.BeginInvoke(() => _manager.Resume(PauseReason.Lock));
    }

    enum Page { Studio, Cooling, Devices, Settings, Dashboard, Device }

    Page _page = Page.Studio;
    bool _navigating;

    void BuildTabs()
    {
        StartWithWindowsBox.IsChecked = _settings.StartWithWindows;
        CloseToTrayBox.IsChecked = _settings.CloseToTray;
        BuildOptionButtons(LanguageButtons, Core.Language.All.Select(l => ((object)l.Code, l.Name)), v => ChangeLanguage((string)v));
        HighlightOptions(LanguageButtons, Core.Language.Current);
        LogPathText.Text = T("Settings and logs: ") + Core.AppPaths.HideUser(Core.AppPaths.Data);
        AboutVersion.Text = "Raytopus Studio " + Core.About.Version;
        AboutCopyright.Text = Core.About.Copyright;
        AboutThanks.Text = string.Join(", ", Core.About.Thanks[..^1]) + T(" and ") + Core.About.Thanks[^1] + T(". Their open source code taught us which commands devices understand.");
        StateChanged += (_, _) => { FitMaximized(); OnShown(); };
        DeviceSide.SizeChanged += (_, _) => SelectedScroll.MaxHeight = Math.Max(160, DeviceSide.ActualHeight * .58 - 40);
        bool tool = Environment.GetCommandLineArgs().Any(a => a is "--screenshot" or "--smoke");
        ShowPage(tool ? Page.Studio : Page.Dashboard);
    }

    void ShowPage(Page page)
    {
        _page = page;
        var nav = page switch
        {
            Page.Cooling => NavCooling, Page.Settings => NavSettings,
            Page.Dashboard or Page.Device => NavDashboard, _ => NavStudio,
        };
        _navigating = true; // Nav_Checked bir daha tetiklenmesin
        nav.IsChecked = true;
        _navigating = false;
        bool light = page is Page.Studio or Page.Devices;
        LightPage.Visibility = light ? Visibility.Visible : Visibility.Collapsed;
        KrakenPage.Visibility = page == Page.Cooling ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == Page.Settings ? Visibility.Visible : Visibility.Collapsed;
        DashboardPage.Visibility = page == Page.Dashboard ? Visibility.Visible : Visibility.Collapsed;
        FooterStats.Visibility = light ? Visibility.Visible : Visibility.Collapsed;
        DevicePage.Visibility = page == Page.Device ? Visibility.Visible : Visibility.Collapsed;
        if (light)
        {
            SetSide(page == Page.Devices ? 1 : 0);
            // tuval gizliyken boyutlanmış olabilir
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (StageHost.ActualWidth > 0 && !ContentFits()) FitStage(); });
        }
        if (page == Page.Dashboard) RenderDashboard();
        if (page == Page.Settings) { RenderAutostart(); RenderOpenRgb(reload: true); RenderSupported(); }
        UpdatePreviewState();
        if (page == Page.Studio && !_lightsOn) Note(T("Lights are off. They turn back on when you change a color or an effect."), warn: true);
    }

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || LightPage == null || _navigating) return;
        var page = sender == NavCooling ? Page.Cooling : sender == NavSettings ? Page.Settings
            : sender == NavDashboard ? Page.Dashboard : Page.Studio;
        if (page == Page.Dashboard && _page == Page.Device) { ShowPage(Page.Dashboard); return; }
        if (page != _page || LightPage.Visibility != (page is Page.Studio or Page.Devices ? Visibility.Visible : Visibility.Collapsed)) ShowPage(page);
    }

    void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Max_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    // WindowChrome'da büyütülen pencere ekrandan taşıyor
    void FitMaximized()
    {
        bool max = WindowState == WindowState.Maximized;
        Root.Margin = max ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        MaxButton.Content = max ? "" : "";
        MaxButton.ToolTip = max ? T("Restore") : T("Maximize");
    }

    void StartWithWindows_Click(object sender, RoutedEventArgs e)
    {
        _settings.StartWithWindows = StartWithWindowsBox.IsChecked == true;
        _settings.Save();
        if (IsRealRun && Environment.ProcessPath is { } exe) Core.Autostart.Sync(_settings.StartWithWindows, exe);
        RenderAutostart();
    }

    void RenderAutostart()
    {
        string? note = !_settings.StartWithWindows ? null : Core.Autostart.State() switch
        {
            Core.AutostartState.Unavailable => T("Raytopus is currently running from inside another program, so Windows cannot see its startup entry. Open Raytopus once from its own shortcut and it will register itself."),
            Core.AutostartState.DisabledInTaskManager => T("Turned off in Task Manager > Startup apps. You need to turn it on there."),
            _ => null,
        };
        AutostartNote.Text = note ?? "";
        AutostartNote.Visibility = note != null ? Visibility.Visible : Visibility.Collapsed;
        if (StartWithWindowsBox.IsChecked != _settings.StartWithWindows) StartWithWindowsBox.IsChecked = _settings.StartWithWindows;
    }
    void ChangeLanguage(string code)
    {
        if (code == Core.Language.Current || !IsRealRun) return;
        if (!Dialogs.Confirm(this, T("Change the language?"), T("Raytopus will close and open again in the new language. Your lights pause for a few seconds."), okText: T("Change"))) return;
        _settings.Language = code;
        _settings.Save();
        Restart();
    }

    void CloseToTray_Click(object sender, RoutedEventArgs e)
    {
        _settings.CloseToTray = CloseToTrayBox.IsChecked == true;
        _settings.Save();
    }

    bool IsLive => !_forceDemo;

    void Note(string text, bool warn = false)
    {
        FooterNote.Text = text;
        FooterNote.Foreground = Res(warn ? "Warn" : "Hint");
        _noteUntil = DateTime.Now.AddSeconds(warn ? 30 : 10);
    }
    DateTime _noteUntil;

    void OnDevicesIdentified(IReadOnlyList<RgbDevice> list)
    {
        var moved = _settings.MigrateDevices(list);
        if (moved.Count == 0) return;
        foreach (var (o, n) in moved) Core.Diagnostics.Log.Info("Settings", $"Device key moved: {o} → {n}");
        _settings.Save();
        LoadEngine(crossfade: false);
        ResetHistory();
    }

    static bool SameProduct(string a, string b) => Core.Discovery.Coverage.SameProduct(a, b);

    void ReloadDevices()
    {
        var devices = IsLive ? _manager.Devices.ToList() : Environment.GetCommandLineArgs().Contains("--demo-unknown") ? DemoDevices.Unknown() : DemoDevices.Create();
        string? selectedKey = _selected?.Device.Key;
        LoadDevices(devices);
        if (selectedKey != null) Select(_views.FirstOrDefault(v => v.Device.Key == selectedKey));
        ApplyDecisions();
        RenderLayers();
        RenderStatus();
        _dashDrawn = DateTime.MinValue;
        RefreshInfoPages();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (!ContentFits()) FitStage(); });
    }

    void RenderStatus()
    {
        StatusText.Text = _manager.Status;
        StatusDot.Fill = LevelBrush(_manager.Level);
        StatusPill.ToolTip = SourceList();
        _tray?.SetStatus(_manager.Status);

        bool empty = _views.All(v => v.Device.ColorCount == 0), searching = IsLive && !_manager.HasScanned;
        StageEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        StageEmptyTitle.Text = _manager.Held ? T("Safe start") : searching ? T("Looking for devices…") : T("No lit devices found");
        StageEmptyText.Text = _manager.Held ? T("No devices were connected. Press “Rescan” above to connect.")
            : searching ? T("This takes a few seconds.") : T("A device with lighting will show up here on its own when you plug it in.");
        if (_heldShown != _manager.Held)
        {
            _heldShown = _manager.Held;
            _dashDrawn = DateTime.MinValue;
            RefreshInfoPages();
        }
    }
    bool _heldShown;

    static Brush LevelBrush(StatusLevel l) => ImzaColors.Brush(l switch
    {
        StatusLevel.Ok => ImzaColors.Ok, StatusLevel.Warn => ImzaColors.Warn, StatusLevel.Error => ImzaColors.Err, _ => ImzaColors.Cream3,
    });

    UIElement SourceList()
    {
        var panel = new StackPanel();
        foreach (var s in _manager.Sources)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
            row.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = LevelBrush(s.Level), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = s.Name, Width = 128, Margin = new Thickness(8, 0, 0, 0) });
            row.Children.Add(new TextBlock { Text = s.Text, Foreground = Res("Muted"), MaxWidth = 220 });
            panel.Children.Add(row);
        }
        return panel;
    }

    async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (!IsLive) { Note(T("Real devices are not searched for in demo mode.")); return; }
        ScanButton.IsEnabled = false;
        try
        {
            ApplyHost();
            await RescanAsync();
        }
        finally
        {
            ScanButton.IsEnabled = true;
        }
    }

    void ApplyHost()
    {
        var parts = HostBox.Text.Trim().Split(':');
        if (parts[0].Length > 0) _manager.Host = parts[0];
        if (parts.Length == 2 && int.TryParse(parts[1], out int port)) _manager.Port = port;
        _settings.Host = HostBox.Text.Trim();
    }

    static readonly HashSet<string> NoApps = new();
    IReadOnlySet<string> Apps => IsLive ? _manager.RunningApps : NoApps;

    void ApplyDecisions()
    {
        var apps = Apps;
        var icueDevices = _manager.IcueDevices;
        foreach (var v in _views)
        {
            string? managedBy = v.Device.Backend == DeviceBackend.OpenRgb && v.Device.Vendor.Contains("Corsair", StringComparison.OrdinalIgnoreCase)
                                && icueDevices.Any(i => SameProduct(i.Name, v.Device.Name))
                ? T("the iCUE plugin") : null;
            bool chroma = IsLive && _manager.Chroma.CanDrive(v.Device);
            bool lampOk = v.Device.Backend == DeviceBackend.Lamp && _manager.Lamps.IsAvailable(v.Device);
            var dec = DeviceRules.Decide(v.Device, v.Override, v.IgnoreConflict, apps, managedBy, chroma, lampOk);
            v.Decision = dec;
            v.Surface.InBounds = dec.Sends;
            UpdateChip(v);
            if (v.Art != null) v.Art.Opacity = dec.Sends ? 1 : .45;
        }
        _loop.Live = IsLive;
        _loop.Paused = _manager.IsSuspended;
        _manager.SetTargets(IsLive ? _views.Select(v => (v.Device, v.Decision)) : Enumerable.Empty<(RgbDevice, ControlDecision)>());
        _loop.Wake();
        if (_selected != null) RenderSelection();
        RenderUsbList();

        int paused = _views.Count(v => v.Decision.Kind == ControlKind.Paused);
        string note = paused == 0 ? "" : T($"{string.Join(", ", apps.Order())} is open: {paused} conflicting devices paused so they don't flicker.");
        if (note != _appsNote) Note(_appsNote = note, warn: paused > 0);
    }
    string _appsNote = "";

    List<CoverageEntry> CurrentCoverage() =>
        Core.Discovery.Coverage.Build(_manager.UsbDevices, IsLive ? _manager.Devices : Array.Empty<RgbDevice>(), _kraken.IsConnected, _manager.DirectErrors, _manager.WhyDark);

    void RenderUsbList()
    {
        UsbList.Children.Clear();
        var usb = _manager.UsbDevices;
        var coverage = CurrentCoverage();
        if (IsLive && !_safeStart)
            Core.Diagnostics.Log.State("Coverage", string.Join(" · ", coverage.Select(c =>
                $"{c.Usb.Id} {c.Usb.Product}: {c.Kind}{(c.Source.Length > 0 ? " " + c.Source : "")}")));
        UsbCount.Text = T($"{usb.Count} USB devices");
        if (usb.Count == 0)
            UsbList.Children.Add(new TextBlock
            {
                Text = _manager.HasScanned ? T("No USB devices that could have lighting were found.") : T("Scanning…"),
                FontSize = 13, Foreground = Res("Muted"), TextWrapping = TextWrapping.Wrap,
            });
        foreach (var c in coverage)
        {
            var u = c.Usb;
            var view = _views.FirstOrDefault(v => v.Device.UsbId == u.Id);
            bool managed = c.Kind == Core.Discovery.CoverageKind.Controlled, driven = managed && view?.Decision is not ({ Sends: false } or { Faulted: true });
            string state = driven
                ? view?.Decision.Via == ControlDecision.ViaChroma ? T("Controlled through Razer Chroma (Synapse is open)")
                    : c.Source == Core.Discovery.Coverage.Direct ? T("Controlled directly by Raytopus")
                    : T($"Controlled through {c.Source}")
                : managed ? view!.Decision.Label
                : !IsLive ? T("not connected in demo mode")
                : _manager.Held ? T("safe start: not connected")
                : UnmanagedHint(u, c);
            AddUsbRow(u.Product, $"{u.Vendor}, {u.Id}. {state}", driven, u.InstanceId);
        }

        if (!IsLive) return;
        foreach (var part in _manager.Parts)
        {
            var d = _views.FirstOrDefault(v => v.Device.Type == part.Type && v.Device.ColorCount > 0);
            AddUsbRow(part.Name, $"{part.Detail}. " + (d == null ? _manager.WhyDark(part)
                : d.Decision.Sends ? T($"Controlled through {SourceLabel(d)}") : d.Decision.Label), d?.Decision.Sends == true, null);
        }
    }

    void AddUsbRow(string name, string text, bool driven, string? tip)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = tip });
        stack.Children.Add(new TextBlock
        {
            Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0),
            Foreground = driven ? Res("Ok") : Res("Muted"),
        });
        UsbList.Children.Add(new Border { Padding = new Thickness(10, 6, 10, 6), Child = stack });
    }

    string UnmanagedHint(UsbDeviceInfo u, Core.Discovery.CoverageEntry c)
    {
        if (c.Source == "Kraken")
            return !_kraken.IsConnected ? T("connecting…") : !_kraken.CanWrite ? T("monitoring (NZXT CAM is open)") : _kraken.Managing ? T("managed by Raytopus") : T("connected");
        if (u.Vendor == "ASUS" && _views.Any(v => v.Device.Vendor == "ASUS" && v.Decision.Label == T("Detection incomplete")))
            return T("OpenRGB found it but could not read its configuration; see the note in the device list");
        return c.Detail;
    }

    void LoadDevices(List<RgbDevice> devices)
    {
        Stage.Children.Clear();
        DeviceList.Children.Clear();
        _views.Clear();
        _selected = null;
        _drag = null;
        ShowHover(null, default);

        // kayıtlı yeri olanlar
        var unplaced = new List<DeviceView>();
        double bottom = 0;
        for (int i = 0; i < devices.Count; i++)
        {
            var d = devices[i];
            var v = new DeviceView { Device = d, Ordinal = i };
            _settings.Devices.TryGetValue(d.Key, out var saved);
            v.Reverse = saved?.Reverse ?? false;
            DeviceShapes.Apply(d, ShapeOptionsFor(v));

            if (saved is { } p)
            {
                v.X = p.X; v.Y = p.Y; v.Rotation = p.Rotation; v.IgnoreConflict = p.IgnoreConflict;
                v.Override = Enum.TryParse<ControlOverride>(p.Override, out var ov) ? ov : ControlOverride.Auto;
                if (d.ColorCount > 0 && !p.Placed) { unplaced.Add(v); continue; } // LED'i yokken kaydedilmiş
            }
            else if (d.DefaultX is double dx)
            {
                v.X = dx; v.Y = d.DefaultY ?? 40; v.Rotation = d.DefaultRotation;
            }
            else
            {
                unplaced.Add(v);
                continue;
            }
            if (d.ColorCount > 0) bottom = Math.Max(bottom, v.Y + CardSize(d, v.Rotation).H);
            _views.Add(v);
        }

        // yeniler en alta, yan yana
        double autoX = 24, autoY = bottom > 0 ? bottom + 24 : 24, rowH = 0;
        foreach (var v in unplaced)
        {
            if (v.Device.ColorCount > 0)
            {
                var (cw, ch) = CardSize(v.Device, 0);
                if (autoX > 24 && autoX + cw > 900) { autoX = 24; autoY += rowH + 24; rowH = 0; }
                v.X = autoX; v.Y = autoY;
                autoX += cw + 24;
                rowH = Math.Max(rowH, ch);
            }
            _views.Add(v);
        }
        _views.Sort((a, b) => a.Ordinal.CompareTo(b.Ordinal));
        foreach (var v in _views)
        {
            CreateCard(v);
            CreateRow(v);
        }
        _loop.SetDevices(_views.Select(v => v.Loop));

        if (IsPreviewVisible) DrawDevices();
        else SetView(StageScale.ScaleX, StagePan.X, StagePan.Y);
        DeviceCount.Text = T($"{_views.Count} devices, {_views.Sum(v => v.Device.RealLeds)} LEDs");
        Select(null);
    }

    ShapeOptions ShapeOptionsFor(DeviceView v) => new()
    {
        Reverse = v.Reverse,
        ZoneFans = _settings.ZoneFans.TryGetValue(v.Device.Key, out var f) ? f : null,
        Custom = _settings.CustomLayouts.TryGetValue(v.Device.Key, out var c) ? c : null,
    };

    static (double W, double H) RotatedCells(RgbDevice d, int rot) =>
        rot % 180 == 0 ? (d.Width, d.Height) : (d.Height, d.Width);

    static (double W, double H) CardSize(RgbDevice d, int rot)
    {
        var (w, h) = RotatedCells(d, rot);
        return (Math.Max(w * Cell + 2 * Pad, MinCardWidth), LabelH + h * Cell + Pad);
    }

    static (double X, double Y) Rotate((double X, double Y) p, double w, double h, int rot) => rot switch
    {
        90 => (h - p.Y, p.X),
        180 => (w - p.X, h - p.Y),
        270 => (p.Y, w - p.X),
        _ => p,
    };

    void CreateCard(DeviceView v)
    {
        var d = v.Device;
        int n = d.ColorCount;
        v.Shown = new int[n];
        v.Rel = new Point[n];
        v.Loop = new LoopDevice
        {
            Device = d,
            Surface = new LedSurface { Key = d.Key, Ordinal = v.Ordinal, Xs = new double[n], Ys = new double[n], Frame = new Rgb[n], KeyMap = Core.Input.KeyNames.BuildMap(d.LedNames) },
        };

        var title = new TextBlock
        {
            Text = d.Vendor.Length > 0 && d.Name.StartsWith(d.Vendor + " ", StringComparison.OrdinalIgnoreCase) ? d.Name[(d.Vendor.Length + 1)..] : d.Name,
            FontSize = 11, Foreground = Res("Muted"), RenderTransformOrigin = new Point(0, 1), RenderTransform = _labelView,
        };
        Canvas.SetLeft(title, Pad);
        Canvas.SetBottom(title, LabelGap);
        v.Title = title;
        title.Visibility = _showNames ? Visibility.Visible : Visibility.Hidden;
        v.Container = new Grid { Tag = v, Cursor = _tool == StudioTool.Move ? Cursors.SizeAll : null };
        v.Container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(LabelH) });
        v.Container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        v.Container.Children.Add(new Canvas { Children = { title } }); // dar cihazın adı kırpılmasın
        v.Container.MouseLeftButtonDown += Card_MouseDown;
        v.Container.MouseMove += Card_MouseMove;
        v.Container.MouseLeftButtonUp += Card_MouseUp;
        if (n == 0) v.Container.Visibility = Visibility.Collapsed;
        Panel.SetZIndex(v.Container, d.Type switch { DeviceType.Mousemat => 0, DeviceType.Mouse => 2, _ => 1 });
        Stage.Children.Add(v.Container);
        ApplyLayout(v);
    }

    void DrawDevices()
    {
        if (_views.All(v => v.Art != null)) return;
        foreach (var v in _views.Where(v => v.Art == null))
        {
            v.Picture = new ProductArt(new ArtGeometry(v.Device));
            v.Art = new DeviceArt(v.Picture)
            {
                Margin = new Thickness(Pad, 0, Pad, Pad), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                LayoutTransform = new RotateTransform(v.Rotation), Opacity = v.Decision.Sends ? 1 : .45, Framed = v == _selected,
            };
            Grid.SetRow(v.Art, 1);
            v.Container.Children.Add(v.Art);
            v.Drawn = null;
        }
        SetView(StageScale.ScaleX, StagePan.X, StagePan.Y);
        RefreshLedMarks();
    }

    const int RestAfterSeconds = 30;
    int _hiddenSeconds;

    // resimler ve çizimler tepsideyken bellekte durmaz, pencere açılınca yeniden kurulur
    void RestInTray()
    {
        foreach (var v in _views)
        {
            if (v.Art != null) v.Container.Children.Remove(v.Art);
            (v.Art, v.Picture, v.Drawn) = (null, null, null);
            v.Thumbs.Clear();
        }
        _pictures.Clear();
        DashboardBody.Children.Clear();
        SupportedList.Children.Clear();
        if (_options?.Editing != true)
        {
            DeviceBody.Children.Clear();
            (_options, _pageShape) = (null, "");
        }
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    void ApplyLayout(DeviceView v)
    {
        var d = v.Device;
        if (v.Art != null) v.Art.LayoutTransform = new RotateTransform(v.Rotation);
        (v.Container.Width, v.Container.Height) = CardSize(d, v.Rotation);
        for (int i = 0; i < d.ColorCount; i++) v.Rel[i] = RelativeTo(v, i);
        MoveCard(v);
    }

    static Point RelativeTo(DeviceView v, int led)
    {
        var (x, y) = Rotate(v.Device.LocalPoints[led], v.Device.Width, v.Device.Height, v.Rotation);
        return new Point(Pad + x * Cell, LabelH + y * Cell);
    }

    void MoveCard(DeviceView v)
    {
        Canvas.SetLeft(v.Container, v.X);
        Canvas.SetTop(v.Container, v.Y);
        for (int i = 0; i < v.Rel.Length; i++)
        {
            v.Surface.Xs[i] = v.X + v.Rel[i].X;
            v.Surface.Ys[i] = v.Y + v.Rel[i].Y;
        }
        _loop.Wake();
    }

    void CreateRow(DeviceView v)
    {
        var d = v.Device;
        v.ChipDot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        v.ChipText = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(7, 0, 0, 0) };
        var chip = new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0),
            Background = Res("Raised"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { v.ChipDot, v.ChipText } },
        };
        v.RowInfo = new TextBlock { FontSize = 12, Foreground = Res("Muted"), Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };

        var dot = new Ellipse { Width = 10, Height = 10, Fill = v.Shown.Length > 0 ? v.Dot : Res("Line"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = d.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(v.RowInfo);
        text.Children.Add(chip);

        var dock = new DockPanel();
        DockPanel.SetDock(dot, Dock.Right);
        dock.Children.Add(dot);
        dock.Children.Add(text);

        v.Row = new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 4),
            Background = Brushes.Transparent, BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent,
            Child = dock, Cursor = Cursors.Hand,
        };
        v.Row.MouseLeftButtonUp += (_, _) => Select(v);
        DeviceList.Children.Add(v.Row);
    }

    static Color KindColor(ControlKind k) => k switch
    {
        ControlKind.Live => ImzaColors.Ok,
        ControlKind.Static => ImzaColors.Cream,
        ControlKind.Paused => ImzaColors.Warn,
        ControlKind.Unsupported => ImzaColors.Err,
        _ => ImzaColors.Cream2,
    };

    static string Plain(string t) => t.Replace(" · ", ", ");

    void UpdateChip(DeviceView v)
    {
        v.ChipDot.Fill = ImzaColors.Brush(StatusColor(v.Decision));
        v.ChipText.Text = Plain(v.Decision.Label);
        v.RowInfo.Text = T($"{RgbDevice.TypeLabel(v.Device.Type)}, {v.Device.RealLeds} LEDs, {SourceLabel(v)}");
    }

    void Select(DeviceView? v)
    {
        _selected = v;
        foreach (var x in _views)
        {
            bool sel = ReferenceEquals(x, v);
            x.Row.Background = sel ? Res("Raised") : Brushes.Transparent;
            x.Row.BorderBrush = sel ? Res("Line") : Brushes.Transparent;
            if (x.Art != null) x.Art.Framed = sel;
        }
        RenderSelection();
    }

    void RenderSelection()
    {
        var v = _selected;
        RotateButton.IsEnabled = v != null;
        ControlPanel.Visibility = v != null ? Visibility.Visible : Visibility.Collapsed;
        if (v == null)
        {
            SelName.Text = T("Select a device");
            SelInfo.Text = T("Click a device in the list or on the layout.");
            return;
        }
        var d = v.Device;
        SelName.Text = d.Name;
        SelInfo.Text = T($"{RgbDevice.TypeLabel(d.Type)}, {d.RealLeds} LEDs, {SourceLabel(v)}");

        foreach (Border b in ModeButtons.Children)
        {
            bool sel = (ControlOverride)b.Tag == v.Override;
            b.Background = sel ? Res("SelBg") : Brushes.Transparent;
            b.BorderBrush = sel ? Res("Accent") : Res("LineStrong");
        }
        bool hasConflict = VendorSoftware.ConflictFor(d.Vendor, d.Name, Apps) != null;
        ConflictRow.Visibility = hasConflict ? Visibility.Visible : Visibility.Collapsed;
        IgnoreConflictBox.IsChecked = v.IgnoreConflict;
        SelReason.Text = v.Decision.Reason;
        RenderZones(v);
        LayoutPanel.Visibility = d.ColorCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReverseButton.Visibility = DeviceShapes.CanReverse(d) ? Visibility.Visible : Visibility.Collapsed;
        ReverseButton.Content = Icons.WithText(Icons.Swap, v.Reverse ? T("Order: reversed") : T("Order: normal"));
        ShapeInfo.Text = (d.ShapeName != null ? T($"Drawing: {d.ShapeName}. ") : T("Drawing: the layout the device reports. ")) +
                         T("\"Show order\" walks a light through the LEDs one by one: if the screen and the real device run in opposite directions, reverse the order.");
    }

    void BuildModeButtons()
    {
        foreach (var (value, label) in OverrideOptions)
        {
            var b = new Border
            {
                Tag = value, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
                Padding = new Thickness(0, 5, 0, 5), MinHeight = 30, Cursor = Cursors.Hand,
                Child = new TextBlock { Text = label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center },
            };
            b.MouseLeftButtonUp += (_, _) =>
            {
                if (_selected == null) return;
                _selected.Override = value;
                SavePlacement(_selected);
                ApplyDecisions();
            };
            ModeButtons.Children.Add(b);
        }
    }

    void IgnoreConflict_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        _selected.IgnoreConflict = IgnoreConflictBox.IsChecked == true;
        SavePlacement(_selected);
        ApplyDecisions();
    }

    readonly List<(int Zone, TextBox Box, TextBox Fans, int FansShown)> _zoneBoxes = new();

    void RenderZones(DeviceView v)
    {
        var d = v.Device;
        _zoneBoxes.Clear();
        ZoneRows.Children.Clear();
        bool show = IsLive && d.Backend is DeviceBackend.OpenRgb or DeviceBackend.Native && d.Zones.Any(z => z.IsResizable);
        ZonePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        for (int i = 0; i < d.Zones.Count; i++)
        {
            var z = d.Zones[i];
            if (!z.IsResizable) continue;
            var box = new TextBox { Text = z.LedCount.ToString(), Width = 56, HorizontalContentAlignment = HorizontalAlignment.Right, ToolTip = T("Total LEDs") };
            int fanNow = DeviceShapes.FansIn(d, ShapeOptionsFor(v), z);
            var fanBox = new TextBox { Text = fanNow.ToString(), Width = 40, Margin = new Thickness(0, 0, 6, 0), HorizontalContentAlignment = HorizontalAlignment.Right, ToolTip = T("Number of fans on this channel (0 = strip). Only affects the drawing.") };
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(new TextBlock { Text = z.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
            label.Children.Add(new TextBlock { Text = $"{z.LedsMin}–{z.LedsMax} LED", FontSize = 12, Foreground = Res("Muted") });
            var dock = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(box, Dock.Right);
            DockPanel.SetDock(fanBox, Dock.Right);
            dock.Children.Add(box);
            dock.Children.Add(fanBox);
            dock.Children.Add(label);
            ZoneRows.Children.Add(dock);
            _zoneBoxes.Add((i, box, fanBox, fanNow));
        }
        ZoneRows.Children.Add(new TextBlock
        {
            Text = T("The right box is the total number of LEDs on the channel (LEDs per fan × fans), the left box is the number of fans (0 = strip; drawing only). A wrong number does no harm, the effect just shifts."),
            FontSize = 12, Foreground = Res("Muted"), TextWrapping = TextWrapping.Wrap,
        });
    }

    void ZoneApply_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        var d = _selected.Device;
        if (!_settings.ZoneSizes.TryGetValue(d.Key, out var saved)) _settings.ZoneSizes[d.Key] = saved = new();
        var sizes = new List<(int Zone, int Size, int? Fans)>();
        foreach (var (zi, box, fanBox, shown) in _zoneBoxes)
        {
            var z = d.Zones[zi];
            if (!int.TryParse(box.Text.Trim(), out int n) || n < z.LedsMin || n > z.LedsMax)
            {
                Note(T($"{z.Name}: enter a number between {z.LedsMin} and {z.LedsMax}."), warn: true);
                box.Focus();
                return;
            }
            int.TryParse(fanBox.Text.Trim(), out int fans);
            sizes.Add((zi, n, fans == shown ? null : Math.Clamp(fans, 0, 12)));
        }
        if (!_settings.ZoneFans.TryGetValue(d.Key, out var savedFans)) _settings.ZoneFans[d.Key] = savedFans = new();
        bool fansChanged = false;
        foreach (var (zi, n, fans) in sizes)
        {
            saved[d.Zones[zi].Name] = n;
            if (fans is not { } f) continue;
            fansChanged = true;
            savedFans[d.Zones[zi].Name] = f;
        }
        _settings.Save();
        // doğrudan sürülen cihaz bütün bölgeleri kayıttan bir kerede okuyor
        var resize = sizes.Where(s => s.Size != d.Zones[s.Zone].LedCount).ToList();
        int changed = resize.Count;
        foreach (var (zi, n, _) in resize) _manager.ResizeZone(d, zi, n);
        if (changed == 0 && fansChanged) ReloadDevices();
        if (sender is Button done) { var old = done.Content; done.Content = T("Applied"); var tm = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) }; tm.Tick += (_, _) => { tm.Stop(); done.Content = old; }; tm.Start(); }
        Note(changed > 0 ? T($"{d.Name}: LED count changed in {changed} zones.")
            : fansChanged ? T("Fan drawing updated.") : T("The zones already have these sizes."));
    }

    void Identify_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null || _selected.Device.ColorCount == 0) return;
        if (_selected.Decision.Permanent)
        {
            Note(T($"{_selected.Device.Name}: this product saves every color change to its permanent memory, so the order test is not run."), warn: true);
            return;
        }
        _loop.Identify(_selected.Loop);
        Note(T($"{_selected.Device.Name}: LEDs are lighting up in order (red = LED 1). Does it run the same way as on the real device?"));
    }

    void Reverse_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        _selected.Reverse = !_selected.Reverse;
        SavePlacement(_selected);
        var key = _selected.Device.Key;
        ReloadDevices();
        var v = _views.FirstOrDefault(x => x.Device.Key == key);
        Select(v);
        if (v != null) Identify_Click(sender, e);
    }

    void Card_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var v = (DeviceView)((FrameworkElement)sender).Tag;
        if (_tool != StudioTool.Move) return;
        Select(v);
        _drag = v;
        _dragOffset = e.GetPosition(v.Container);
        v.Container.CaptureMouse();
        if (v.Device.Type != DeviceType.Mousemat) Panel.SetZIndex(v.Container, ++_z); // mousepad farenin altında kalsın
        e.Handled = true;
    }

    void Card_MouseMove(object sender, MouseEventArgs e)
    {
        if (_drag == null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(Stage);
        _drag.X = Math.Max(0, Math.Round((p.X - _dragOffset.X) / Snap) * Snap);
        _drag.Y = Math.Max(0, Math.Round((p.Y - _dragOffset.Y) / Snap) * Snap);
        MoveCard(_drag);
    }

    void Card_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag == null) return;
        _drag.Container.ReleaseMouseCapture();
        SavePlacement(_drag);
        _drag = null;
        e.Handled = true;
    }

    void Rotate_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        _selected.Rotation = (_selected.Rotation + 90) % 360;
        ApplyLayout(_selected);
        SavePlacement(_selected);
    }

    void ResetLayout_Click(object sender, RoutedEventArgs e)
    {
        foreach (var v in _views) _settings.Devices.Remove(v.Device.Key);
        _settings.Save();
        ReloadDevices();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, FitStage);
    }

    void SavePlacement(DeviceView v)
    {
        _settings.Devices[v.Device.Key] = new DevicePlacement
        {
            X = v.X, Y = v.Y, Rotation = v.Rotation, Override = v.Override.ToString(), IgnoreConflict = v.IgnoreConflict,
            Placed = v.Device.ColorCount > 0, Reverse = v.Reverse,
        };
        ScheduleSave();
    }

    Point _panOrigin;
    bool _panMoved;

    void ZoomToCard(DeviceView v)
    {
        // altta düzenleyici çubuğu var
        double aw = StageHost.ActualWidth - 2 * ViewSide, ah = StageHost.ActualHeight - ViewTop - 250;
        if (aw < 50 || ah < 50) return;
        double cw = v.Container.Width, ch = v.Container.Height;
        double s = Math.Clamp(Math.Min(aw / cw, ah / ch), 0.2, 4);
        SetView(s, ViewSide + (aw - cw * s) / 2 - v.X * s, ViewTop + (ah - ch * s) / 2 - v.Y * s);
    }

    void Stage_Wheel(object sender, MouseWheelEventArgs e) =>
        ZoomAt(e.GetPosition(StageHost), Math.Pow(1.12, e.Delta / 120.0));

    void ZoomIn_Click(object sender, RoutedEventArgs e) => ZoomAt(new Point(StageHost.ActualWidth / 2, StageHost.ActualHeight / 2), 1.2);
    void ZoomOut_Click(object sender, RoutedEventArgs e) => ZoomAt(new Point(StageHost.ActualWidth / 2, StageHost.ActualHeight / 2), 1 / 1.2);
    void Fit_Click(object sender, RoutedEventArgs e) => FitStage();

    void ZoomAt(Point p, double factor)
    {
        double s1 = StageScale.ScaleX, s2 = Math.Clamp(s1 * factor, 0.2, 4);
        SetView(s2, p.X - (p.X - StagePan.X) * s2 / s1, p.Y - (p.Y - StagePan.Y) * s2 / s1);
    }

    const double LabelGap = 9;
    readonly MatrixTransform _labelView = new();

    void SetView(double scale, double x, double y)
    {
        foreach (var v in _views)
            if (v.Art != null) (v.Art.ShowCaps, v.Art.Zoom) = (scale >= 1.15, scale);
        double label = 1 / Math.Max(scale, .8);
        _labelView.Matrix = new Matrix(label, 0, 0, label, 0, LabelGap * (1 - label));
        StageScale.ScaleX = StageScale.ScaleY = scale;
        StagePan.X = x;
        StagePan.Y = y;
        ZoomText.Text = Percent(scale * 100);
        if (_hoverView != null) ShowHover(StageHost.IsMouseOver ? Mouse.GetPosition(Stage) : null, Mouse.GetPosition(StageHost));
    }

    (double MinX, double MinY, double MaxX, double MaxY)? ContentBounds()
    {
        var vis = _views.Where(v => v.Device.ColorCount > 0).ToList();
        if (vis.Count == 0) return null;
        return (vis.Min(v => v.X), vis.Min(v => v.Y), vis.Max(v => v.X + v.Container.Width), vis.Max(v => v.Y + v.Container.Height));
    }

    const double ViewTop = 60, ViewBottom = 56, ViewSide = 20;

    bool ContentFits()
    {
        if (ContentBounds() is not { } b || StageHost.ActualWidth < 50) return true;
        double s = StageScale.ScaleX;
        return b.MinX * s + StagePan.X >= 0 && b.MinY * s + StagePan.Y >= 0 &&
               b.MaxX * s + StagePan.X <= StageHost.ActualWidth && b.MaxY * s + StagePan.Y <= StageHost.ActualHeight - ViewBottom / 2;
    }

    void FitStage()
    {
        if (ContentBounds() is not { } b || StageHost.ActualWidth < 50) return;
        double aw = StageHost.ActualWidth - 2 * ViewSide, ah = StageHost.ActualHeight - ViewTop - ViewBottom;
        double bw = Math.Max(1, b.MaxX - b.MinX), bh = Math.Max(1, b.MaxY - b.MinY);
        double s = Math.Clamp(Math.Min(aw / bw, ah / bh), 0.2, 1.7);
        SetView(s, ViewSide + (aw - bw * s) / 2 - b.MinX * s, ViewTop + (ah - bh * s) / 2 - b.MinY * s);
    }

    int _previewQueued;
    volatile bool _previewOn;
    readonly DispatcherTimer _lowPreview = new() { Interval = TimeSpan.FromMilliseconds(100) };

    void OnFrameChanged()
    {
        if (!_previewOn || Interlocked.Exchange(ref _previewQueued, 1) != 0) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            Volatile.Write(ref _previewQueued, 0);
            if (_previewMode == 1) { if (!_lowPreview.IsEnabled) _lowPreview.Start(); }
            else DrawPreview();
        });
    }

    void DrawPreview()
    {
        if (!_previewOn) return;
        foreach (var v in _views)
        {
            var frame = v.Loop.Frame;
            if (v.Picture == null || ReferenceEquals(frame, v.Drawn) || frame.Length != v.Shown.Length) continue;
            v.Drawn = frame;
            for (int i = 0; i < frame.Length; i++) v.Shown[i] = ProductArt.Argb(Color.FromRgb(PreviewTone[frame[i].R], PreviewTone[frame[i].G], PreviewTone[frame[i].B]));
            v.Picture.Show(v.Shown);
            foreach (var p in _pictures.Values) if (p.From == v) p.Show();
            if (frame.Length == 0) continue;
            var dot = frame[Math.Max(0, Array.FindIndex(v.Device.LedShapes, s => s.Form != LedForm.None))];
            v.Dot.Color = Color.FromRgb(PreviewTone[dot.R], PreviewTone[dot.G], PreviewTone[dot.B]);
        }
    }

    void UpdatePreviewState()
    {
        _previewOn = IsPreviewVisible && _previewMode != 2 && _page is Page.Studio or Page.Devices or Page.Dashboard or Page.Device;
        DrawPreview();
        UpdateHighlight();
    }

    // sönük LED'ler ekranda da görünsün
    static readonly byte[] PreviewTone = Enumerable.Range(0, 256).Select(v => (byte)Math.Round(24 + 231 * Math.Pow(v / 255.0, .8))).ToArray();

    int _slowSeconds;

    void EverySecond()
    {
        _startGuard.Tick(_manager.HasScanned);
        WatchCoolingDebts();
        if (IsPreviewVisible) _hiddenSeconds = 0;
        else if (++_hiddenSeconds == RestAfterSeconds) RestInTray();
        string mode = !IsLive ? T("preview only") : _manager.Held ? T("safe start") : _manager.IsSuspended ? T("paused (sleep / lock)") : T("sending to devices");
        double fps = _loop.MeasuredFps;
        bool resting = _loop.Resting;
        if (IsPreviewVisible)
        {
            int live = _views.Count(v => v.Decision.Kind == ControlKind.Live), stat = _views.Count(v => v.Decision.Kind == ControlKind.Static);
            FooterStats.Text = T($"{_views.Sum(v => v.Device.RealLeds)} LEDs, {(resting ? T("still image") : $"{fps:0} FPS")}");
            FooterStats.ToolTip = T($"{live} devices live, {stat} devices on a static color\n{char.ToUpper(mode[0])}{mode[1..]}");
            if (_page != Page.Dashboard && DateTime.Now > _noteUntil) FooterNote.Text = "";
        }

        // durağandan çıkarken ilk ölçümler düşük
        _slowSeconds = resting || fps >= LightingLoop.Fps * .7 ? 0 : _slowSeconds + 1;
        string pace = _loop.SecondsSinceTick > 5 ? T("stuck") : _slowSeconds < 4 ? T("smooth") : fps >= 5 ? T("slow") : T("almost stopped");
        Core.Diagnostics.Log.State("Lighting loop", $"{(IsPreviewVisible ? "window open" : "in the background")} · {pace} · {mode}");
    }

    static void WaitFor(Func<bool> done)
    {
        for (int i = 0; i < 60 && !done(); i++)
        {
            var frame = new DispatcherFrame();
            var t = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(50) };
            t.Tick += (_, _) => { t.Stop(); frame.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(frame);
        }
    }

    void ScheduleScreenshot()
    {
        int w = Array.IndexOf(Environment.GetCommandLineArgs(), "--wait") + 1;
        double wait = w > 0 && int.TryParse(Environment.GetCommandLineArgs().ElementAtOrDefault(w), out int s) ? Math.Clamp(s, 1, 86400) : 4;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(wait) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Root.UpdateLayout();
            if (_screenshotSelect != null)
                Select(_views.FirstOrDefault(v => v.Device.Name.Contains(_screenshotSelect, StringComparison.OrdinalIgnoreCase)));
            if (_screenshotSelect != null && _selected != null && Environment.GetCommandLineArgs().Contains("--zoom")) ZoomToCard(_selected);
            if (Environment.GetCommandLineArgs().Contains("--devices")) SetSide(1);
            int at = Array.IndexOf(Environment.GetCommandLineArgs(), "--page") + 1;
            if (at > 0 && Enum.TryParse<Page>(Environment.GetCommandLineArgs().ElementAtOrDefault(at), true, out var page))
                if (page == Page.Settings)
                {
                    int search = Array.IndexOf(Environment.GetCommandLineArgs(), "--search") + 1;
                    if (search > 0) CatalogSearch.Text = Environment.GetCommandLineArgs().ElementAtOrDefault(search) ?? "";
                    ShowPage(page);
                    WaitFor(() => _openRgb != null);
                }
                else if (page != Page.Device) ShowPage(page);
                else if (AllProducts().FirstOrDefault(p => p.Name.Contains(_screenshotSelect ?? "", StringComparison.OrdinalIgnoreCase)) is { } product)
                {
                    int tab = Array.IndexOf(Environment.GetCommandLineArgs(), "--tab") + 1;
                    OpenProduct(product.Key, tab > 0 ? Environment.GetCommandLineArgs().ElementAtOrDefault(tab) : null);
                    WaitFor(() => _options == null || !_optionsBusy);
                }
            int scroll = Array.IndexOf(Environment.GetCommandLineArgs(), "--scroll") + 1;
            if (scroll > 0 && double.TryParse(Environment.GetCommandLineArgs().ElementAtOrDefault(scroll), out double by))
            {
                Root.UpdateLayout();
                foreach (var sv in new object[] { DashboardPage, DevicePage, SettingsPage, KrakenPage }.OfType<ScrollViewer>()) sv.ScrollToVerticalOffset(by);
            }
            string? smokeBack = null;
            if (Environment.GetCommandLineArgs().Contains("--smoke"))
                if (_safeStart) CheckSafeStart();
                else smokeBack = RunStudioSmoke();
            Root.UpdateLayout();
            Thread.Sleep(120);
            DrawPreview();
            var rtb = new RenderTargetBitmap((int)Root.ActualWidth, (int)Root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(Root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(_screenshotPath!)) enc.Save(fs);
            if (smokeBack != null) EndStudioSmoke(smokeBack);
            ShutdownDevices();
            Application.Current.Shutdown();
        };
        timer.Start();
    }
}
