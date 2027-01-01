using System.Net.NetworkInformation;
using System.Windows.Threading;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Icue;
using RaytopusStudio.Core.Lamps;
using RaytopusStudio.Core.Native;
using RaytopusStudio.Core.Razer;

namespace RaytopusStudio.Core.Control;

public enum StatusLevel
{
    Ok, Warn, Error,
    Idle,
}

[Flags]
public enum PauseReason { None = 0, Lock = 1, Sleep = 2 }

public sealed record SourceStatus(string Name, string Text, StatusLevel Level);

public sealed record HardwareScan(IReadOnlyList<UsbDeviceInfo> Usb, NativeScan Native)
{
    public IReadOnlyList<InternalPart> Parts { get; init; } = Array.Empty<InternalPart>();
}

// arayüz iş parçacığında yaşar, dışarıdan yalnızca Submit çağrılabilir
public sealed class DeviceManager : IDisposable
{
    const int ScanEveryMs = 60_000, IcueRetryMs = 10_000;

    readonly Dispatcher _ui;
    readonly DispatcherTimer _tick, _usbDebounce, _listDebounce, _icueReload;
    readonly NativeScanner _scanner = new();
    readonly NativeBackend _native = new();
    readonly IcueBackend _icue = new();
    readonly ChromaBackend _chroma = new();
    readonly LampBackend _lamps = new();
    readonly MemoryGuard _memory = new();
    OpenRgbClient? _client;
    // sunucu Raytopus'un açtığı OpenRGB
    bool _viaEngine;
    volatile DeviceRouter? _router;
    IReadOnlyList<RgbDevice> _openRgbDevices = Array.Empty<RgbDevice>();
    IReadOnlyList<RgbDevice> _lampDevices = Array.Empty<RgbDevice>();
    // iCUE'da da görünen, doğrudan sürülebilen cihazlar
    readonly HashSet<string> _paired = new();

    bool _autoConnect, _closing;
    bool _ticking, _scanning, _scanAgain, _connecting, _engineModeChanged, _icueStarted, _icueBusy, _icueLoading, _icueLoadAgain;
    int _scanFails, _remoteFails, _icueReloads;
    long _nextScan, _nextRemoteTry, _nextIcueTry, _usbFirst;
    string _openRgbText = T("waiting");
    StatusLevel _openRgbLevel = StatusLevel.Idle;

    // karartmadan sonra renkli kare gitmesin
    readonly object _gate = new();
    volatile bool _suspended;
    PauseReason _pause;
    bool _dark;
    long _sleptAt;

    readonly Dictionary<string, (int Index, RgbMode Mode)> _original = new();
    readonly HashSet<string> _zoneAutoApplied = new();

    public Func<RgbDevice, IReadOnlyDictionary<string, int>?>? SavedZoneSizes { get; set; }
    public Action<IReadOnlyList<RgbDevice>>? DevicesIdentified { get; set; }
    // anahtar, bölge, LED sayısı
    public Action<string, string, int>? ZoneSizeLearned { get; set; }

    public OpenRgbEngine Engine { get; init; } = new();
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 6742;

    // testler bunların yerine sahtesini koyuyor
    // false: cihazlara bağlanma (demo, korumalı açılış)
    public Func<bool, HardwareScan>? ScanHardware { get; set; }
    public Func<IReadOnlySet<string>> ReadProcesses { get; set; } = VendorSoftware.Processes;
    public Func<bool?> IsSessionLocked { get; set; } = SessionState.IsLocked;
    public Func<long> UserIdleMs { get; set; } = SessionState.IdleMs;

    // korumalı açılış: hiçbir cihaza bağlanılmaz, ilk RescanAsync kaldırır
    public bool Held { get; set; }
    public LampBackend Lamps => _lamps;
    public ChromaBackend Chroma => _chroma;
    public bool IsSuspended => _suspended;
    public bool IsOpenRgbConnected => _client != null;
    public bool IsIcueConnected => _icue.IsConnected;
    public bool HasScanned { get; private set; }
    public bool HasRealDevices => Devices.Count > 0;

    public IReadOnlyList<RgbDevice> Devices { get; private set; } = Array.Empty<RgbDevice>();
    public IReadOnlyList<RgbDevice> IcueDevices => _icue.Devices;
    public int? ReadIcueBattery(RgbDevice d) => _icue.ReadBattery(d);
    public IReadOnlyList<(RgbDevice Device, BatteryReading Battery)> DirectBatteries() => _native.Batteries;
    public event Action? DirectBatteryRead { add => _native.BatteryRead += value; remove => _native.BatteryRead -= value; }
    public IReadOnlyList<UsbDeviceInfo> UsbDevices { get; private set; } = Array.Empty<UsbDeviceInfo>();
    public IReadOnlyList<InternalPart> Parts { get; private set; } = Array.Empty<InternalPart>();
    // USB kimliği, neden
    public IReadOnlyDictionary<string, string> DirectErrors { get; private set; } = NativeScan.Empty.Failed;
    public IReadOnlySet<string> RunningApps { get; private set; } = new HashSet<string>();
    public IReadOnlySet<string> Processes { get; private set; } = new HashSet<string>();
    public string Status { get; private set; } = T("Starting…");
    public StatusLevel Level { get; private set; } = StatusLevel.Warn;
    public IReadOnlyList<SourceStatus> Sources { get; private set; } = Array.Empty<SourceStatus>();
    public IEnumerable<(RgbDevice Device, long Frames, long Opens)> DirectStats() => _native.Stats();

    public event Action? DevicesChanged;
    public event Action? UsbChanged;
    public event Action? AppsChanged;
    public event Action? StatusChanged;
    public event Action? ProcessesRead;
    public event Action<string>? Warning;
    // liste aynı ama kararlar yeniden verilmeli
    public event Action? TargetsInvalidated;

    public DeviceManager(Dispatcher ui)
    {
        _ui = ui;
        DispatcherTimer Timer(double seconds, Action tick)
        {
            var t = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromSeconds(seconds) };
            t.Tick += (_, _) => tick();
            return t;
        }
        _tick = Timer(3, OnTick);
        _usbDebounce = Timer(1.5, () => { _usbDebounce!.Stop(); _ = ScanAsync(); });
        _listDebounce = Timer(1, () => { _listDebounce!.Stop(); _ = RefreshDevicesAsync(); });
        _icueReload = Timer(3, () =>
        {
            if (++_icueReloads >= 3) _icueReload!.Stop();
            if (_icue.IsConnected) _ = LoadIcueAsync();
        });

        _native.FaultChanged += (d, why) => Post(() => OnFault(d, why));
        _native.NoticeChanged += (d, text) => Post(() => OnNotice(d, text));
        _icue.StateChanged += () => Post(() => { Log.State("iCUE", _icue.Status); _ = LoadIcueAsync(); });
        _icue.SendError += msg => Post(() => Warn("iCUE", msg));
        _chroma.StateChanged += () => Post(() => { Log.State("Chroma", _chroma.Status); UpdateStatus(); Raise(TargetsInvalidated); });
        _chroma.SendError += msg => Post(() => Warn("Chroma", msg));
        _lamps.DevicesChanged += () => Post(() =>
        {
            Log.State("Dynamic Lighting", _lamps.Devices.Count == 0 ? "no devices" : $"{_lamps.Devices.Count} devices: {string.Join(", ", _lamps.Devices.Select(d => d.Name))}");
            Combine();
        });
        _lamps.AvailabilityChanged += () => Post(() => Raise(TargetsInvalidated));
        _lamps.SendError += msg => Post(() => Warn(T("Dynamic Lighting"), msg));
    }

    void Post(Action a)
    {
        try { _ui.BeginInvoke(() => { if (!_closing) a(); }); }
        catch (Exception) when (_ui.HasShutdownStarted) { }
    }

    void Warn(string source, string msg)
    {
        Log.Warn(source, msg);
        Warning?.Invoke(msg);
    }

    // birindeki hata ötekileri durdurmasın
    static void Raise(Action? listeners)
    {
        if (listeners == null) return;
        foreach (var l in listeners.GetInvocationList())
            try { ((Action)l)(); }
            catch (Exception ex) { Log.Error("UI", "Could not process the device change", ex); }
    }

    // false: demo
    public void Start(bool autoConnect)
    {
        _autoConnect = autoConnect && !Held;
        UpdateStatus();
        _ = BeginAsync();
    }

    async Task BeginAsync()
    {
        _ticking = true;
        try
        {
            // Synapse açıksa Razer'a bir an bile doğrudan yazılmasın
            var processes = await Task.Run(ReadProcesses);
            if (_closing) return;
            SetApps(processes, force: true);
            if (_autoConnect) _lamps.Start();
            await ScanAsync();
            if (!_autoConnect || _closing) return;
            await KeepIcueAsync();
            await KeepOpenRgbAsync();
        }
        catch (Exception ex) { Log.Error("Devices", "The startup scan did not finish", ex); }
        finally
        {
            _ticking = false;
            if (!_closing) _tick.Start();
        }
    }

    async void OnTick()
    {
        if (_ticking || _closing) return;
        _ticking = true;
        try
        {
            var processes = await Task.Run(ReadProcesses);
            if (_closing) return;
            SetApps(processes, force: false);
            if (!_autoConnect) return;
            CheckPause();
            if (_pause.HasFlag(PauseReason.Sleep)) return;
            if (Environment.TickCount64 >= _nextScan) await ScanAsync();
            await KeepIcueAsync();
            await KeepOpenRgbAsync();
        }
        catch (Exception ex) { Log.Error("Devices", "The check did not finish", ex); }
        finally { _ticking = false; }
    }

    public async Task RescanAsync()
    {
        _autoConnect = true;
        if (Held) Held = HasScanned = false;
        UpdateStatus();
        Log.Info("Devices", "Manual rescan");
        Engine.Forget();
        _memory.ForgetAll();
        _chroma.ResetError();
        _scanner.Forget();
        _partsRead = false;
        _nextRemoteTry = _nextIcueTry = 0;
        try
        {
            var processes = await Task.Run(ReadProcesses);
            if (_closing) return;
            SetApps(processes, force: false);
            _lamps.Start();
            await ScanAsync();
            if (_icue.IsConnected) await LoadIcueAsync(); else await KeepIcueAsync();
            if (_client != null) { await RescanOpenRgbAsync(); await RefreshDevicesAsync(); }
            await KeepOpenRgbAsync();
        }
        catch (Exception ex) { Log.Error("Devices", "The scan did not finish", ex); }
        UpdateStatus();
    }

    void SetApps(IReadOnlySet<string> processes, bool force)
    {
        Processes = processes;
        var now = VendorSoftware.Running(processes);
        if (force || !now.SetEquals(RunningApps))
        {
            bool synapse = now.Contains("Razer Synapse");
            if (synapse && !_chroma.SynapseRunning) _chroma.ResetError();
            _chroma.SynapseRunning = synapse;
            RunningApps = now;
            Log.State("Vendor software", now.Count == 0 ? "none" : string.Join(", ", now.Order()));
            UpdateStatus();
            Raise(AppsChanged);
        }
        Raise(ProcessesRead);
    }

    // bildirimler peş peşe geliyor, en fazla 5 sn beklenir
    public void NotifyHardwareChanged()
    {
        long now = Environment.TickCount64;
        if (!_usbDebounce.IsEnabled) _usbFirst = now;
        else if (now - _usbFirst > 5000) return;
        _usbDebounce.Stop();
        _usbDebounce.Start();
    }

    bool _partsRead;

    async Task ScanAsync()
    {
        if (_scanning) { _scanAgain = true; return; }
        _scanning = true;
        try
        {
            do
            {
                _scanAgain = false;
                bool direct = _autoConnect;
                var parts = _partsRead ? Parts : null; // çalışırken değişmez
                var scan = await Task.Run(() => ScanHardware?.Invoke(direct) ?? new HardwareScan(UsbScanner.Scan(), direct ? _scanner.Scan() : NativeScan.Empty) { Parts = parts ?? InternalParts.Scan() });
                if (_closing) return;
                _partsRead = true;
                ApplyScan(scan);
            }
            while (_scanAgain);
        }
        catch (Exception ex)
        {
            Log.Error("USB", "The scan did not finish", ex);
            _nextScan = Environment.TickCount64 + 5000;
        }
        finally { _scanning = false; }
    }

    void ApplyScan(HardwareScan scan)
    {
        var before = UsbDevices.Select(u => u.Id).ToList();
        var after = scan.Usb.Select(u => u.Id).ToList();
        bool first = !HasScanned, usbChanged = !after.SequenceEqual(before);
        bool errorsChanged = !scan.Native.Failed.OrderBy(e => e.Key).SequenceEqual(DirectErrors.OrderBy(e => e.Key));
        UsbDevices = scan.Usb;
        Parts = scan.Parts;
        DirectErrors = scan.Native.Failed;
        HasScanned = true;
        if (Parts.Count > 0) Log.State("Internal parts", string.Join(", ", Parts.Select(p => $"{p.Name} ({p.Detail})")));
        if (usbChanged) Log.State("USB", string.Join(", ", scan.Usb.Select(u => $"{u.Vendor} {u.Id}")));

        // açılamayan cihaz (yeni takıldı, başka program tutuyor) yeniden denenir
        _scanFails = scan.Native.Failed.Count > 0 ? _scanFails + 1 : 0;
        _nextScan = Environment.TickCount64 + (_scanFails > 0 ? (long)Math.Min(ScanEveryMs, 3000 * Math.Pow(2, _scanFails - 1)) : ScanEveryMs);

        if (_native.Apply(scan.Native.Found, SavedZoneSizes, Identify) || first) Combine();
        else UpdateStatus();
        if (usbChanged || errorsChanged || first) Raise(UsbChanged);
        if (usbChanged && !first) OnUsbPlugged(after.Except(before).ToList(), before.Except(after).ToList());
    }

    void Identify(IReadOnlyList<RgbDevice> list)
    {
        try { DevicesIdentified?.Invoke(list); }
        catch (Exception ex) { Log.Error("Devices", "Could not move saved settings", ex); }
    }

    void OnFault(RgbDevice d, string? why)
    {
        if (d.Fault == why) return;
        d.Fault = why;
        if (why != null) Log.Warn("Direct USB", $"{d.Name} is not responding, trying again: {why}");
        else Log.Info("Direct USB", $"{d.Name} is responding again");
        if (why != null) _nextScan = Math.Min(_nextScan, Environment.TickCount64 + 2000);
        UpdateStatus();
        Raise(TargetsInvalidated);
    }

    void OnNotice(RgbDevice d, string? text)
    {
        if (d.Notice == text) return;
        d.Notice = text;
        if (text != null) Log.Warn("Direct USB", $"{d.Name}: {text}");
        Raise(TargetsInvalidated);
    }

    // iCUE yeni cihazı birkaç saniyede tanıyor, 3, 6 ve 9. saniyede yeniden okunur
    void OnUsbPlugged(IReadOnlyList<string> added, IReadOnlyList<string> removed)
    {
        if (!_autoConnect || _suspended) return;
        var known = _openRgbDevices.Select(d => d.UsbId).OfType<string>().ToHashSet();
        var direct = _native.Devices.Select(d => d.UsbId).OfType<string>().ToHashSet();
        bool rescan = _client != null && NeedsOpenRgbRescan(added.Where(id => !direct.Contains(id) && !OpenRgbEngine.IsOwnModel(id)), removed, known, _icue.IsConnected);
        if (_client != null && !rescan) Log.Info("USB", $"The change does not concern OpenRGB, no rescan (plugged in: {string.Join(" ", added)} · removed: {string.Join(" ", removed)})");
        _icueReloads = 0;
        _icueReload.Stop();
        _icueReload.Start();
        _ = AskOpenRgbAsync(rescan);
    }

    async Task AskOpenRgbAsync(bool rescan)
    {
        if (rescan) await RescanOpenRgbAsync();
        await KeepOpenRgbAsync();
    }

    // yeniden tarama bütün ışıkları birkaç saniye kesiyor, yalnızca gerekince
    public static bool NeedsOpenRgbRescan(IEnumerable<string> added, IEnumerable<string> removed, IReadOnlySet<string> openRgbUsbIds, bool icueConnected) =>
        removed.Any(openRgbUsbIds.Contains) ||
        added.Any(id => !openRgbUsbIds.Contains(id) && !(icueConnected && id.StartsWith("1B1C:", StringComparison.OrdinalIgnoreCase)));

    public void SetTargets(IEnumerable<(RgbDevice Device, ControlDecision Decision)> targets)
    {
        if (_suspended || _closing) return;
        var list = targets.ToList();
        _router?.SetTargets(list.Where(t => t.Device.Backend == DeviceBackend.OpenRgb && t.Decision.Via == null));
        _native.SetTargets(list);
        _icue.SetTargets(list);
        _chroma.SetTargets(list);
        _lamps.SetTargets(list);
    }

    public void Submit(RgbDevice d, Rgb[] frame)
    {
        lock (_gate)
        {
            if (_suspended) return;
            switch (d.Backend)
            {
                // hedefi olmayan katman kareyi yok sayar
                case DeviceBackend.Native: _native.Submit(d, frame); _chroma.Submit(d, frame); break;
                case DeviceBackend.OpenRgb when d.Index >= 0: _router?.Submit(d.Index, frame); _chroma.Submit(d, frame); break;
                case DeviceBackend.Icue: _icue.Submit(d, frame); break;
                case DeviceBackend.Lamp: _lamps.Submit(d, frame); break;
            }
        }
    }

    public void ResizeZone(RgbDevice d, int zoneIndex, int size)
    {
        if (zoneIndex < 0 || zoneIndex >= d.Zones.Count) return;
        if (d.Backend == DeviceBackend.Native)
        {
            if (_native.ApplySizes(SavedZoneSizes)) Combine();
            return;
        }
        if (_client == null || d.Backend != DeviceBackend.OpenRgb) return;
        var z = d.Zones[zoneIndex];
        size = Math.Clamp(size, z.LedsMin, z.LedsMax);
        _router?.Pause();
        try { _client.ResizeZone(d.Index, zoneIndex, size); }
        catch (Exception ex) { OnLost(_client, ex); return; }
        _listDebounce.Stop();
        _listDebounce.Start();
    }

    public void Suspend(PauseReason reason, bool dark)
    {
        if (_closing || reason == PauseReason.None) return;
        bool already = _pause != PauseReason.None;
        _pause |= reason;
        if (reason.HasFlag(PauseReason.Sleep)) _sleptAt = Environment.TickCount64;
        if (already && (_dark || !dark)) return;
        Log.Info("Devices", $"{(reason.HasFlag(PauseReason.Sleep) ? "Sleep" : "Lock screen")}: lights {(dark ? "dimmed" : "left as they are")}");
        lock (_gate) _suspended = true;
        _dark = dark;
        _router?.Finish(dark ? ExitBehavior.Off : ExitBehavior.Keep, _ => null, brief: true);
        if (dark)
        {
            _chroma.Blackout();
            _lamps.Blackout();
            _icue.Blackout(); // iCUE'yu bırakırsak kendi ışığını yakıyor
            _native.Blackout();
        }
        UpdateStatus();
    }

    public async void Resume(PauseReason reason)
    {
        if ((_pause & reason) == 0 || _closing) return;
        _pause &= ~reason;
        bool woke = reason.HasFlag(PauseReason.Sleep);
        if (woke) _native.Reopen(); // eski kanallar uykuda ölmüş olabilir
        if (_pause == PauseReason.None)
        {
            Log.Info("Devices", woke ? "Woke up from sleep: lights are coming back" : "Unlocked: lights are coming back");
            lock (_gate) _suspended = false;
            _dark = false;
            UpdateStatus();
            Raise(TargetsInvalidated);
        }
        if (!woke) return;
        try
        {
            await Task.Delay(3000); // USB, iCUE ve OpenRGB kendine gelsin
            if (_closing || _pause.HasFlag(PauseReason.Sleep)) return;
            if (_client is { } c) DropClient(c, T("back from sleep, reconnecting"), StatusLevel.Warn);
            await Task.Run(Engine.Stop); // kanalları uykuda ölmüş olabilir, birazdan yeniden açılır
            if (_icue.IsConnected) await RestartIcueAsync();
            await ScanAsync();
            await KeepOpenRgbAsync();
        }
        catch (Exception ex) { Log.Error("Devices", "Could not connect after waking up", ex); }
    }

    // Windows "uyandı" ya da "kilit açıldı" demeyi atlayabiliyor
    void CheckPause()
    {
        if (_pause.HasFlag(PauseReason.Lock) && IsSessionLocked() == false)
        {
            Log.Warn("Devices", "Unlocked but no notification arrived");
            Resume(PauseReason.Lock);
        }
        if (_pause.HasFlag(PauseReason.Sleep))
        {
            long since = Environment.TickCount64 - _sleptAt;
            if (since > 10_000 && UserIdleMs() < since - 5000)
            {
                Log.Warn("Devices", "The PC is awake but no wake notification arrived");
                Resume(PauseReason.Sleep);
            }
        }
    }

    public void Shutdown(ExitBehavior behavior)
    {
        if (_closing) return;
        StopTimers();
        lock (_gate) _suspended = true;
        _closing = true;
        void Try(Action a) { try { a(); } catch (Exception ex) { Log.Error("Devices", "A source could not be released on exit", ex); } }
        Try(() => _router?.Finish(behavior, Original));
        Try(() => { if (behavior == ExitBehavior.Off) _icue.Blackout(); });
        Try(() => _native.Shutdown(behavior));
        Try(_chroma.ReleaseAll); // Synapse kendi efektine döner
        Try(() => { if (behavior == ExitBehavior.Off) { _lamps.Blackout(); Thread.Sleep(60); } });
        Try(_lamps.ReleaseAll);
        Try(_icue.ReleaseAll); // kontrol her durumda iCUE'ya döner
        Try(() => { if (_viaEngine && _client is { } c) Task.Run(c.FlushAsync).Wait(800); }); // son renkler yazılmadan kapanmasın
        Try(Engine.Dispose);
    }

    (int Index, RgbMode Mode)? Original(RgbDevice d) => _original.TryGetValue(d.Key, out var o) ? o : null;

    async Task KeepIcueAsync()
    {
        if (_icueBusy || _closing || _icue.IsConnected || !RunningApps.Contains("iCUE") || IcueSdk.FindDll() == null) return;
        if (_icue.State == IcueSdk.SessionState.Connecting || Environment.TickCount64 < _nextIcueTry) return;
        _nextIcueTry = Environment.TickCount64 + IcueRetryMs;
        await RestartIcueAsync();
    }

    async Task RestartIcueAsync()
    {
        if (_icueBusy) return;
        _icueBusy = true;
        try
        {
            if (_icueStarted) await Task.Run(_icue.Restart);
            else { _icueStarted = true; await Task.Run(_icue.Start); }
        }
        finally { _icueBusy = false; }
        if (!_closing) UpdateStatus();
    }

    async Task LoadIcueAsync()
    {
        if (_icueLoading) { _icueLoadAgain = true; return; }
        _icueLoading = true;
        try
        {
            do
            {
                _icueLoadAgain = false;
                await Task.Run(_icue.LoadDevices);
                if (_closing) return;
            }
            while (_icueLoadAgain);
            Combine();
        }
        catch (Exception ex) { Log.Error("iCUE", "Could not read the device list", ex); }
        finally { _icueLoading = false; }
    }

    bool IsLocalServer => Host is "127.0.0.1" or "localhost" or "::1";

    static bool IsListening(int port)
    {
        try { return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port); }
        catch { return true; } // sorulamıyorsa bağlanmayı dene
    }

    // eski sürüm yeniden taramayı bilmiyor, kapatılıp açılır
    async Task RescanOpenRgbAsync()
    {
        if (_client is not { } c) return;
        try
        {
            if (c.CanRescan) { c.RequestRescan(); SetOpenRgb(T("rescanning devices…"), StatusLevel.Warn); }
            else if (_viaEngine) { await LeaveServerAsync(); await Task.Run(Engine.Stop); }
        }
        catch (Exception ex) { OnLost(c, ex); }
    }

    public void SetEngineMode(EngineMode mode)
    {
        Engine.Mode = mode;
        _engineModeChanged = true; // tur sürüyorsa bitince yinelenir
        _ = KeepOpenRgbAsync();
    }

    // kullanıcının kendi açtığı OpenRGB öncelikli
    async Task KeepOpenRgbAsync()
    {
        if (_connecting || _closing || !_autoConnect || !HasScanned || _pause.HasFlag(PauseReason.Sleep)) return;
        _connecting = true;
        try
        {
            do
            {
                _engineModeChanged = false;
                await KeepEngineAsync();
                if (_closing) return;
                if (Engine.Mode == EngineMode.Off && _client != null) await LeaveServerAsync();
                if (_client == null && !_closing) await ConnectOpenRgbAsync();
            }
            while (_engineModeChanged && !_closing);
        }
        catch (Exception ex) { Log.Error("OpenRGB", "The check did not finish", ex); }
        finally { _connecting = false; }
    }

    List<EngineTarget> EngineTargets() => IsLocalServer ? OpenRgbEngine.Targets(UsbDevices, Parts, RunningApps) : new();

    async Task KeepEngineAsync()
    {
        var targets = EngineTargets();
        var off = OpenRgbEngine.OffFor(UsbDevices, Parts, RunningApps);
        bool seen = Processes.Contains(OpenRgbInstall.ProcessName);
        if (_client != null && _viaEngine) Engine.Report(_openRgbDevices, targets);
        var step = await Task.Run(() => Engine.Plan(targets, off, seen));
        if (step == EngineStep.Stop && !_closing)
        {
            if (_viaEngine) await LeaveServerAsync();
            step = await Task.Run(() => { Engine.Stop(); return Engine.Plan(targets, off, seen); });
        }
        if (step != EngineStep.Start || _closing) return;
        SetOpenRgb(T("opening in the background…"), StatusLevel.Warn);
        await Task.Run(() =>
        {
            int port = Engine.Start(off);
            for (int i = 0; port != 0 && i < 12 && !IsListening(port); i++) Thread.Sleep(250);
        });
    }

    async Task LeaveServerAsync()
    {
        if (_client is not { } c) return;
        _router?.Finish(ExitBehavior.Restore, Original);
        await c.FlushAsync();
        DropClient(c, T("released"), StatusLevel.Idle);
    }

    async Task ConnectOpenRgbAsync()
    {
        bool local = IsLocalServer, engine = local && Engine.IsRunning;
        if (Engine.Mode == EngineMode.Off) { ShowEngine(); return; }
        string host = engine ? "127.0.0.1" : Host;
        int port = engine ? Engine.Port : Port;
        // kapalı porta bağlanmayı denemek 2 sn sürüyor
        if (local && !await Task.Run(() => IsListening(port))) { ShowEngine(); return; }
        if (!local && Environment.TickCount64 < _nextRemoteTry) return;
        if (_closing) return;

        var c = new OpenRgbClient();
        try { await c.ConnectAsync(host, port, "Raytopus Studio", TimeSpan.FromSeconds(2)); }
        catch (Exception ex)
        {
            c.Dispose();
            if (_closing) return;
            if (local) { ShowEngine(); return; }
            _nextRemoteTry = Environment.TickCount64 + (long)Math.Min(60_000, 3000 * Math.Pow(2, _remoteFails++));
            SetOpenRgb(T($"could not reach {host}:{port} ({ex.Message})"), StatusLevel.Warn);
            return;
        }
        if (_closing) { c.Dispose(); return; }
        _remoteFails = 0;
        Log.Info("OpenRGB", $"Connected · {(engine ? "background program" : $"{host}:{port}")} · server protocol v{c.ServerProtocol}");
        if (local && !engine && await Task.Run(OpenRgbInstall.RunningPath) is { } path) Engine.RememberedPath = path;
        if (_closing) { c.Dispose(); return; }

        c.DeviceListUpdated += () => Post(() => { _listDebounce.Stop(); _listDebounce.Start(); });
        c.Disconnected += ex => Post(() => OnLost(c, ex));
        (_client, _viaEngine) = (c, engine);
        var router = new DeviceRouter(c, _memory);
        router.Failed += ex => Post(() => OnLost(c, ex));
        _router = router;
        await RefreshDevicesAsync();
    }

    void ShowEngine()
    {
        var (text, level) = Engine.State switch
        {
            EngineState.Off => (Engine.OffByService ? T("off (its service is disabled)") : T("off (in Settings)"), StatusLevel.Idle),
            EngineState.NotNeeded => (T("not needed"), StatusLevel.Idle),
            EngineState.NotInstalled => (T("not installed"), StatusLevel.Idle),
            EngineState.Own => (T("open, but its SDK server is off (start it from the SDK Server tab in OpenRGB)"), StatusLevel.Warn),
            EngineState.Failed => (T("could not be run: ") + Engine.Error, StatusLevel.Warn),
            EngineState.Waiting => (T("closed, reopening shortly"), StatusLevel.Warn),
            _ => (T("opening in the background…"), StatusLevel.Warn),
        };
        SetOpenRgb(text, level);
    }

    // OpenRGB'nin listesindeki ürünün ışığı vardır, adı kulaklık da olsa
    public (CoverageKind Kind, string Detail) WhyDark(UsbDeviceInfo u)
    {
        if (!Engine.Knows(u.Product))
        {
            if (Coverage.NoLighting(u.Product) is { } reason) return (CoverageKind.NoLighting, reason);
            if (UsbScanner.VendorName(u.Vid) == null) return (CoverageKind.NoLighting, T("Not a brand known for products with lighting; if it has any, Raytopus doesn't know it"));
        }
        return (CoverageKind.Unsupported, OpenRgbEngine.Blocker(u.Vendor, u.Product, RunningApps) switch
        {
            null => Engine.Explain(u.Id, u.Product) + (u.Vid == "1B1C" ? T(". While iCUE is open it can also be controlled through it") : ""),
            "iCUE" => T("iCUE is open but does not report this product to Raytopus"),
            var app => T($"{app} is open and manages this brand's lighting; Raytopus will try when it closes"),
        });
    }

    public string WhyDark(InternalPart p)
    {
        if (Held) return T("Safe start: no devices were connected");
        if (p.Needs == "iCUE") return RunningApps.Contains("iCUE") ? T("iCUE is open but does not report this part to Raytopus") : T("Its lighting is controlled through iCUE; iCUE is closed right now");
        if (p.Type == DeviceType.Dram)
            return T("Memory lighting can only be reached with a kernel driver. Raytopus doesn't use one because it clashes with anti-cheat software such as FACEIT and Vanguard");
        if (OpenRgbEngine.Blocker("", p.Name, RunningApps) is { } app) return T($"{app} is open and manages this brand's lighting; Raytopus will try when it closes");
        return Engine.Explain(p.Id ?? p.Name, DeviceDefinitions.Find(p.Name, p.Id)?.Name ?? p.Name);
    }

    async Task RefreshDevicesAsync()
    {
        var c = _client;
        if (c == null) return;
        _router?.Pause(); // cihaz numaraları değişebilir
        try
        {
            var list = await c.GetDevicesAsync();
            if (_client != c || _closing) return;
            foreach (var (i, err) in c.SkippedDevices) Log.Warn("OpenRGB", $"Device #{i} could not be read, skipped: {err}");
            RgbDevice.AssignDuplicates(list);
            Identify(list);
            Log.State("OpenRGB devices", string.Join(", ", list.Select(d => $"#{d.Index} {d.Name} ({d.ColorCount} LED)")));
            foreach (var d in list)
                if (d.ActiveMode >= 0 && d.ActiveMode < d.Modes.Count && !IsGuess(d))
                    _original.TryAdd(d.Key, (d.ActiveMode, d.Modes[d.ActiveMode]));
            if (ApplySavedZoneSizes(c, list)) return; // boyut değişti, liste yeniden okunacak
            _openRgbDevices = list;
            if (_viaEngine) Engine.Report(list, EngineTargets());
            SetOpenRgb(T($"{(_viaEngine ? T("running in the background") : T("connected"))} · {list.Count} devices · protocol v{c.ProtocolVersion}"), StatusLevel.Ok);
            Combine();
        }
        catch (Exception ex)
        {
            OnLost(c, ex);
        }
    }

    // OpenRGB modunu okuyamadığı cihaz için ilk modu bildiriyor; ilki Off ise sönük mü bilinmez
    static bool IsGuess(RgbDevice d) => d.ActiveMode == 0 && d.Modes[0].Name.Equals("Off", StringComparison.OrdinalIgnoreCase);

    bool ApplySavedZoneSizes(OpenRgbClient c, List<RgbDevice> list)
    {
        if (SavedZoneSizes == null) return false;
        var direct = _native.Devices.Select(d => d.UsbId).OfType<string>().ToHashSet();
        bool changed = false;
        foreach (var d in list)
        {
            if (d.UsbId is { } usb && direct.Contains(usb)) continue; // Raytopus kendisi sürüyor
            if (SavedZoneSizes(d) is not { Count: > 0 } sizes || !_zoneAutoApplied.Add(d.Key)) continue;
            for (int i = 0; i < d.Zones.Count; i++)
            {
                var z = d.Zones[i];
                if (!z.IsResizable || !sizes.TryGetValue(z.Name, out int want)) continue;
                want = Math.Clamp(want, z.LedsMin, z.LedsMax);
                if (want == z.LedCount) continue;
                c.ResizeZone(d.Index, i, want);
                changed = true;
            }
        }
        if (changed) { _listDebounce.Stop(); _listDebounce.Start(); }
        return changed;
    }

    void OnLost(OpenRgbClient c, Exception ex)
    {
        if (_client != c) return;
        Log.Warn("OpenRGB", $"Connection lost: {ex.GetType().Name}: {ex.Message}");
        if (_viaEngine) Engine.Lost();
        DropClient(c, T("connection lost, trying again"), StatusLevel.Warn);
    }

    void DropClient(OpenRgbClient c, string status, StatusLevel level)
    {
        if (_client != c) return;
        (_client, _viaEngine) = (null, false);
        var router = _router;
        _router = null;
        router?.Dispose();
        c.Dispose();
        _openRgbDevices = Array.Empty<RgbDevice>();
        _zoneAutoApplied.Clear();
        SetOpenRgb(status, level);
        Combine();
    }

    void Combine()
    {
        var icue = _icue.Devices;
        var list = new List<RgbDevice>();
        var usb = new HashSet<string>();
        var pairs = new List<(RgbDevice Direct, RgbDevice Icue)>();
        foreach (var n in _native.Devices)
        {
            if (n.UsbId is { } id) usb.Add(id);
            var twin = n.Vendor == "Corsair" ? icue.FirstOrDefault(i => Coverage.SameProduct(n.Name, i.Name)) : null;
            if (twin == null) list.Add(n);
            else pairs.Add((n, twin));
        }
        if (ShareKeys(pairs, icue) is { Count: > 0 } adopted) Identify(adopted);
        foreach (var (direct, twin) in pairs)
            if (direct.Zones is [{ IsResizable: true }] && twin.ColorCount > 0 && _paired.Add($"{direct.Key}|{twin.ColorCount}"))
                ZoneSizeLearned?.Invoke(direct.Key, direct.Zones[0].Name, twin.ColorCount);

        var cards = list.Where(d => d.Type == DeviceType.Gpu).ToList();
        list.AddRange(_openRgbDevices.Where(d => (d.UsbId is not { } id || !usb.Contains(id)) && !(d.Type == DeviceType.Gpu && cards.Any(c => c.Key == d.Key || Products.SameGpu(c.Name, d.Name)))));
        foreach (var d in _openRgbDevices) if (d.UsbId is { } id) usb.Add(id);
        list.AddRange(icue);
        _lampDevices = _lamps.Devices.Where(l =>
            !(l.UsbId is { } id && usb.Contains(id)) &&
            !(l.UsbId?.StartsWith("1B1C:") == true && icue.Any(i => i.Type == l.Type))).ToList();
        list.AddRange(_lampDevices);

        bool changed = !list.SequenceEqual(Devices);
        Devices = list;
        UpdateStatus();
        Raise(changed ? DevicesChanged : TargetsInvalidated);
    }

    // doğrudan da sürülebilen iCUE cihazı aynı kimliği alır, kaynak değişince yerleşim kaybolmaz
    public static List<RgbDevice> ShareKeys(IEnumerable<(RgbDevice Direct, RgbDevice Icue)> pairs, IReadOnlyList<RgbDevice> icue)
    {
        var changed = new List<RgbDevice>();
        void Use(RgbDevice d, string key)
        {
            if (d.KeyOverride == key) return;
            d.KeyOverride = key;
            changed.Add(d);
        }
        foreach (var (direct, twin) in pairs) Use(twin, direct.Key);
        var used = icue.Select(d => d.Key).ToHashSet();
        foreach (var d in icue)
            if (d is { KeyOverride: null, Type: DeviceType.Keyboard } && CorsairKeyboardModel.Find(d.Name) is { } model && used.Add(model.Key)) Use(d, model.Key);
        return changed;
    }

    void SetOpenRgb(string text, StatusLevel level)
    {
        _openRgbText = text;
        _openRgbLevel = level;
        Log.State("OpenRGB", text);
        UpdateStatus();
    }

    void UpdateStatus()
    {
        int total = Devices.Count, faulted = Devices.Count(d => d.Fault != null);
        var (text, level) =
            Held ? (T("Safe start"), StatusLevel.Warn)
            : !_autoConnect ? ("Demo", StatusLevel.Idle)
            : !HasScanned ? (T("Looking for devices…"), StatusLevel.Warn)
            : total == 0 ? (T("No devices found"), StatusLevel.Warn)
            : faulted > 0 ? (T($"{total} devices · {faulted} not responding"), StatusLevel.Warn)
            : (T($"{total} devices"), StatusLevel.Ok);

        int direct = Devices.Count(d => d.Backend == DeviceBackend.Native);
        bool icueOpen = RunningApps.Contains("iCUE");
        var sources = new List<SourceStatus>
        {
            new(T("Direct"), direct > 0 ? T($"{direct} devices") : DirectErrors.Count > 0 ? T($"{DirectErrors.Count} devices could not be opened, will try again") : T("no devices"),
                DirectErrors.Count > 0 ? StatusLevel.Warn : direct > 0 ? StatusLevel.Ok : StatusLevel.Idle),
            new("Razer Chroma", _chroma.Status.Replace("Razer Chroma · ", "").Replace("Razer Chroma ", ""),
                _chroma.IsInitialized ? StatusLevel.Ok : _chroma is { SynapseRunning: true, InitError: not null } ? StatusLevel.Warn : StatusLevel.Idle),
            new("iCUE", _icue.IsConnected ? T($"connected · {_icue.Devices.Count} devices") : icueOpen ? _icue.Status : T("closed"),
                _icue.IsConnected ? StatusLevel.Ok : icueOpen ? StatusLevel.Warn : StatusLevel.Idle),
            new("OpenRGB", _openRgbText, _openRgbLevel),
            new(T("Dynamic Lighting"), _lampDevices.Count > 0 ? T($"{_lampDevices.Count} devices") : T("no devices"), _lampDevices.Count > 0 ? StatusLevel.Ok : StatusLevel.Idle),
        };
        if (text == Status && level == Level && sources.SequenceEqual(Sources)) return;
        if (text != Status) Log.State("Devices", text);
        (Status, Level, Sources) = (text, level, sources);
        Raise(StatusChanged);
    }

    void StopTimers()
    {
        _tick.Stop();
        _usbDebounce.Stop();
        _listDebounce.Stop();
        _icueReload.Stop();
    }

    public void Dispose()
    {
        _closing = true;
        lock (_gate) _suspended = true;
        StopTimers();
        _router?.Dispose();
        _client?.Dispose();
        _router = null;
        _client = null;
        Engine.Dispose();
        _native.Dispose();
        _icue.Dispose();
        _chroma.Dispose();
        _lamps.Dispose();
    }
}
