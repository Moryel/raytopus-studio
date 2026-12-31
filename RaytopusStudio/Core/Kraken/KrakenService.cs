using RaytopusStudio.Core.Cooling;

namespace RaytopusStudio.Core.Kraken;

// olaylar arka plandan gelir
// denetim kapalıyken eğri hiç yazılmaz, sensör arızasında bile
public sealed class KrakenService : IDisposable, ICoolingWriter
{
    public const int HistorySeconds = 120;

    // kaydı etkinse Kraken'de bizim eğrimiz, değilse bıraktığımız güvenli eğri duruyor
    const string Key = "kraken|curve";

    readonly CoolingSwitch _switch;
    readonly object _lock = new();
    // eğri yazan her yol bu kilidi alır
    readonly object _curve = new();
    readonly Queue<double> _history = new();
    readonly Thread _thread;
    volatile bool _stop;
    volatile bool _camRunning;
    volatile bool _camKnown;
    long _nextUpgrade;
    IKraken? _dev;

    public KrakenStatus? Status { get; private set; }
    public string? Model { get; private set; }
    public string Firmware { get; private set; } = "?";
    public KrakenLcd? Lcd { get; private set; }
    public bool IsConnected { get; private set; }
    public bool CanWrite { get; private set; }
    public string State { get; private set; } = T("Looking for the Kraken…");
    public string? AppliedPreset { get; private set; }

    public event Action? Updated;

    // Kraken eğriyi elektrik kesilince unutuyor, her bağlantıda yeniden yazılır

    volatile CoolingPreset? _desired;
    volatile bool _desiredApplied;
    volatile bool _failSafe;
    long _verifyAt;
    int _verifyTries;
    long _recordAt;  // kaydedilemeyen eski durum yeniden denenecek
    long _wroteAt = long.MinValue / 2;
    readonly KrakenWatchdog _watch = new();

    // null: Kraken'e dokunma
    public CoolingPreset? Desired => _desired;
    // kapalıyken seçim saklı durur, uygulanmaz
    public bool Enabled => _switch.On;
    bool Ours => _switch.Change(Key) is { Active: true };
    public bool Managing => _switch.On && _desired != null && IsConnected && CanWrite && !MonitorOnly;
    public string? CurveState { get; private set; }
    // çağıran iş parçacığından
    public event Action<CoolingPreset?>? DesiredChanged;
    // arka plandan
    public event Action<KrakenAlert>? Alert;

    public void LoadDesired(CoolingPreset? p)
    {
        if (p != null && KrakenProfiles.Validate(p.Pump, p.Fan) != null) p = null;
        _desired = p;
        _desiredApplied = false;
        AppliedPreset = null;
    }

    public void Reapply() { _desiredApplied = false; }

    void SetCurveState(string? s)
    {
        if (CurveState == s) return;
        CurveState = s;
        if (s != null) Diagnostics.Log.State("Kraken curve", s);
    }

    void AfterStatus(IKraken dev, KrakenStatus s)
    {
        // denetim kapalı olsa da bizim eğrimiz duruyorsa sorumluluk bizde
        bool acts = dev.CanWrite && !MonitorOnly && (_switch.On || Ours);
        foreach (var a in _watch.Feed(s))
        {
            var alert = a.Kind != KrakenAlertKind.SensorFault ? a : a with
            {
                Message = a.Message + (acts ? T(" The pump and fan are going to full speed for safety.")
                    : T(" Raytopus is not in charge of the speeds, so nothing was changed: check your PC's temperature.")),
            };
            Diagnostics.Log.Warn("Kraken", alert.Message);
            try { Alert?.Invoke(alert); } catch { }
        }
        if (MonitorOnly) return;
        lock (_curve) Drive(dev, s);
    }

    // _curve kilidi altında
    void Drive(IKraken dev, KrakenStatus s)
    {
        if (!dev.CanWrite)
        {
            // CAM açılınca kendi eğrisini yazıyor, geri alınacak bir şey kalmaz
            if (_camKnown && _camRunning) _switch.Drop(Key);
            SetCurveState(_switch.On && _desired is { } d ? T($"NZXT CAM is open: the \"{d.Name}\" profile will be applied when CAM closes") : null);
            return;
        }
        bool fault = _watch.Active.Contains(KrakenAlertKind.SensorFault);
        // bizim eğrimiz duruyorsa bırakılır, sonra yazılmaz
        if (!_switch.On || _desired == null && !fault)
        {
            HandBack(dev, s);
            return;
        }

        // cihaz sıcaklığı bilmeden eğri uygulayamıyor, tam hız
        if (fault)
        {
            if (_failSafe) return;
            Record(s); // kaydedilemese de tam hız önce gelir
            WriteCurve(dev, KrakenProfiles.FailSafe);
            (_failSafe, _desiredApplied, _verifyAt) = (true, false, 0);
            SetCurveState(T("Sensor fault: emergency profile (full speed)"));
            return;
        }
        _failSafe = false;

        if (_desired is { } want && !_desiredApplied)
        {
            if (Environment.TickCount64 < _recordAt) return;
            if (!Record(s))
            {
                _recordAt = Environment.TickCount64 + 30_000;
                SetCurveState(T($"\"{want.Name}\" was not applied: the Kraken's previous state can't be saved to disk"));
                return;
            }
            WriteCurve(dev, want);
            _desiredApplied = true;
            _verifyAt = Environment.TickCount64 + VerifyMs;
            SetCurveState(T($"\"{want.Name}\" profile written, checking…"));
            _switch.Did(T($"\"{want.Name}\" profile written to the Kraken"), log: false);
        }
        else if (_desired is { } check && _verifyAt != 0 && s.At >= _verifyAt)
        {
            if (KrakenWatchdog.MatchesCurve(check, s))
            {
                _verifyAt = 0;
                _verifyTries = 0;
                SetCurveState(T($"\"{check.Name}\" profile applied and confirmed"));
            }
            else if (++_verifyTries <= 2)
            {
                _desiredApplied = false;
                Diagnostics.Log.Warn("Kraken", $"The curve could not be confirmed (liquid {s.LiquidTemp:0.0} °C, pump {s.PumpDuty}%, fan {s.FanDuty}%); writing it again");
            }
            else
            {
                _verifyAt = 0;
                _verifyTries = 0;
                SetCurveState(T($"\"{check.Name}\" was written but the device reports a different power (pump {s.PumpDuty}%, fan {s.FanDuty}%)"));
            }
        }
    }

    // eğri bildirilmediği için o an görülen sıcaklık ve güç saklanır
    bool Record(KrakenStatus? seen)
    {
        var old = _switch.Change(Key);
        if (old is { Active: true }) return true;
        int[] now = seen is { FirmwareFault: false } s && !double.IsNaN(s.LiquidTemp) ? new[] { (int)s.LiquidTemp, s.PumpDuty, s.FanDuty } : Array.Empty<int>();
        // yazmadan önce okunmuşsa ya da bıraktığımız eğriyi gösteriyorsa eski hâl defterdedir, aç kapa yapıldıkça zayıflamasın
        if (old != null && (now.Length == 0 || seen!.At - _wroteAt < VerifyMs || KrakenWatchdog.MatchesCurve(KrakenProfiles.HandBack(old.Before), seen)))
            now = old.Before;
        return _switch.Keep(Key, new(now, new[] { 1 }));
    }

    // hiç yazılmadıysa bir şey yapmaz
    void HandBack(IKraken dev, KrakenStatus s)
    {
        (_desiredApplied, _verifyAt, _verifyTries) = (false, 0, 0);
        if (_switch.Change(Key) is not { Active: true } c) return;
        if (s.FirmwareFault)
        {
            // sıcaklığını okuyamayan Kraken tam hızda kalır, sensör düzelince bırakılır
            if (!_failSafe) WriteCurve(dev, KrakenProfiles.FailSafe);
            _failSafe = true;
            SetCurveState(T("Sensor fault: the Kraken was left at full speed, it will go back to the safe curve when the sensor recovers"));
            return;
        }
        _failSafe = false;
        WriteCurve(dev, KrakenProfiles.HandBack(c.Before));
        AppliedPreset = null;
        _switch.Follow(Key, c with { Active = false });
        SetCurveState(T("Raytopus is not interfering: the Kraken runs on its own with the safe curve it was given"));
        _switch.Did(T("The Kraken was given a safe curve and now decides its own speeds"));
    }

    void WriteCurve(IKraken dev, CoolingPreset p)
    {
        try
        {
            dev.SetCurve(KrakenDevice.Channel.Pump, p.Pump);
            dev.SetCurve(KrakenDevice.Channel.Fan, p.Fan);
        }
        finally { _wroteAt = Environment.TickCount64; }
        AppliedPreset = p.Id;
        Diagnostics.Log.Info("Kraken", $"Curve written: {p.Name} (pump {string.Join(",", p.Pump.Where((_, i) => i % 5 == 0))} · fan {string.Join(",", p.Fan.Where((_, i) => i % 5 == 0))}, every 5 °C)");
    }

    // ekran görüntüsü ve demo gerçek soğutucuya dokunmasın
    public bool MonitorOnly { get; init; }

    // null: takılı değil
    public Func<IKraken?> OpenDevice { get; init; } = KrakenDevice.Open;
    // ms; yeniden arama 5, hatadan sonra bekleme 3, tam erişime geçme 10 okuma
    public int PollMs { get; init; } = 1000;
    public int VerifyMs { get; init; } = 6000;

    public KrakenService(CoolingSwitch sw)
    {
        _switch = sw;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Kraken" };
        sw.Attach(this);
    }

    // kayıtlı profil önce LoadDesired ile verilir
    public void Start()
    {
        if (_thread.ThreadState.HasFlag(ThreadState.Unstarted)) _thread.Start();
    }

    // dinleyicinin hatası soğutmayı durdurmasın
    void Notify()
    {
        try { Updated?.Invoke(); }
        catch (Exception ex) { Diagnostics.Log.Error("Kraken", "Could not process the notification", ex); }
    }

    public void SetCamRunning(bool running)
    {
        _camRunning = running;
        _camKnown = true;
    }

    public double[] History()
    {
        lock (_lock) return _history.ToArray();
    }

    void Loop()
    {
        long nextOpen = 0;
        while (!_stop)
        {
            try
            {
                IKraken? dev;
                lock (_lock) dev = _dev;

                // CAM açıldıysa bırak, yoksa CAM cihazı açamıyor; geçiş en fazla 10 sn'de bir
                bool camKnown = _camKnown;
                bool release = dev != null && dev.CanWrite && _camRunning;
                bool upgrade = dev != null && !dev.CanWrite && camKnown && !_camRunning && Environment.TickCount64 >= _nextUpgrade;
                if (release || upgrade)
                {
                    if (upgrade) _nextUpgrade = Environment.TickCount64 + 10 * PollMs;
                    Close(release ? T("NZXT CAM opened · switching to listening mode") : T("NZXT CAM closed · switching to full access"));
                    dev = null;
                    nextOpen = 0;
                }

                if (dev == null)
                {
                    if (Environment.TickCount64 < nextOpen) { Thread.Sleep(Math.Min(200, PollMs)); continue; }
                    nextOpen = Environment.TickCount64 + 5 * PollMs;
                    dev = OpenDevice();
                    if (dev == null) { SetState(T("Kraken not found"), connected: false); continue; }
                    lock (_lock) _dev = dev;
                    Model = dev.Model;
                    Lcd = dev.Lcd;
                    CanWrite = dev.CanWrite;
                    SetState(dev.CanWrite ? T("Connected · full access") : T("Connected · monitoring only (NZXT CAM is open)"), connected: true);
                }

                long at = Environment.TickCount64;
                var s = dev.GetStatus() with { At = at };
                Firmware = dev.Firmware;
                Status = s;
                lock (_lock)
                {
                    if (!double.IsNaN(s.LiquidTemp)) _history.Enqueue(s.LiquidTemp);
                    while (_history.Count > HistorySeconds) _history.Dequeue();
                }
                AfterStatus(dev, s);
                Notify();
                Thread.Sleep(PollMs);
            }
            catch (Exception ex)
            {
                Close(T("Kraken connection error: ") + ex.Message);
                nextOpen = Environment.TickCount64 + 3 * PollMs;
            }
        }
    }

    void Close(string state)
    {
        lock (_lock)
        {
            _dev?.Dispose();
            _dev = null;
        }
        CanWrite = false;
        _desiredApplied = false; // yeniden bağlanınca profil tekrar yazılır
        _failSafe = false;
        _verifyAt = 0;
        SetState(state, connected: false);
    }

    void SetState(string state, bool connected)
    {
        State = state;
        IsConnected = connected;
        Diagnostics.Log.State("Kraken", state);
        Notify();
    }

    IKraken WritableDevice()
    {
        lock (_lock)
        {
            if (MonitorOnly) throw new InvalidOperationException(T("This run is monitoring only"));
            if (_dev == null) throw new InvalidOperationException(T("The Kraken is not connected"));
            if (!_dev.CanWrite) throw new InvalidOperationException(T("Can't write while NZXT CAM is open. Close CAM completely (exit it from the system tray too)."));
            return _dev;
        }
    }

    public void ApplyPreset(CoolingPreset preset)
    {
        var err = KrakenProfiles.Validate(preset.Pump, preset.Fan);
        if (err != null) throw new InvalidOperationException(T("Safety check: ") + err);
        lock (_curve)
        {
            if (!_switch.On) throw new InvalidOperationException(CoolingSwitch.OffText);
            var dev = WritableDevice();
            if (!Record(Status)) throw new InvalidOperationException(T("The Kraken's previous state could not be saved to disk, so the speeds were not changed"));
            // sonraki bağlantılarda da yazılır
            var old = _desired;
            (_desired, _desiredApplied, _verifyTries, _recordAt) = (preset, false, 0, 0);
            try { Drive(dev, Status ?? new KrakenStatus(double.NaN, 0, 0, 0, 0, false)); }
            catch
            {
                (_desired, _desiredApplied) = (old, false); // yazılamadı, eski seçim geçerli
                throw;
            }
        }
        DesiredChanged?.Invoke(preset);
        Notify();
    }

    // Kraken'e güvenli eğri bırakılır, sonra karışılmaz
    public void Forget()
    {
        _desired = null;
        try { Settle(); }
        catch (Exception ex) { Diagnostics.Log.Warn("Kraken", "The curve could not be released right away, will try again: " + ex.Message); }
        DesiredChanged?.Invoke(null);
        Notify();
    }

    public void Settle()
    {
        if (MonitorOnly) return;
        lock (_curve)
        {
            _recordAt = 0;
            IKraken? dev;
            lock (_lock) dev = _dev;
            if (dev != null && Status is { } s) Drive(dev, s);
        }
        Notify();
    }

    public CoolingDebt? Debt => _switch.On || !IsConnected || _camRunning || !Ours ? null
        : new(_failSafe ? T("The Kraken can't read the liquid temperature, so it was left at full speed. It goes back to the safe curve when the sensor recovers.")
            : T("The Kraken still has the curve Raytopus wrote and it can't be changed right now. A safe curve will replace it as soon as possible."), false);

    public string? Waiting => !_switch.On && _desired is { } d ? T($"Kraken: {d.Name} profile") : null;

    public void SetLcd(int brightness, int orientation)
    {
        var dev = WritableDevice();
        dev.SetLcd(brightness, orientation);
        Lcd = dev.Lcd;
        Notify();
    }

    public bool ShowLiquidOnLcd() => WritableDevice().SetLcdLiquidMode();

    public void Dispose()
    {
        _stop = true;
        if (!_thread.ThreadState.HasFlag(ThreadState.Unstarted)) _thread.Join(1500);
        lock (_lock)
        {
            _dev?.Dispose();
            _dev = null;
        }
    }
}
