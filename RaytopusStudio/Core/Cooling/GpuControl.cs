using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Peripherals;

namespace RaytopusStudio.Core.Cooling;

public readonly record struct GpuLimit(int Min, int Default, int Max, int Now);

public interface IGpu
{
    string Name { get; }
    (int Min, int Max)? FanRange { get; }
    // null: okunamadı
    bool? FanManual { get; }
    // null: kart yönetsin; dönen NVAPI kodu, 0 tamam
    int SetFan(int? percent);
    GpuLimit? Power();
    int SetPower(int percent);
    GpuLimit? TempLimit();
    int SetTempLimit(int celsius);
}

// fan en az %Floor, WarmFrom'dan sonra hızlanır, FullFrom ve üstünde %100
// sıcaklık okunamazsa, uykuda ve çıkışta fan karta döner
// kart bu ayarları bilgisayar yeniden açılınca unutuyor
public sealed class GpuControl : ISettingsSource, ICoolingWriter
{
    public const int Floor = 30, WarmFrom = 75, FullFrom = 85;
    const int Auto = 0, Fixed = 1, Curve = 2;
    public const int NeedsAdminStatus = -137;
    // yazma kabul edildi ama okunan farklı
    public const int NotApplied = -100_000;
    public const int NotRecorded = -100_001;
    public const int NoGuard = -100_002;
    const int RetryMs = 10_000;
    static readonly int[] DefaultCurve = { 40, 30, 60, 45, 70, 60, 80, 85, 85, 100 };

    readonly IGpu _gpu;
    readonly CoolingSwitch _switch;
    readonly object _lock = new();
    int _mode = Auto, _level = 50;
    int[] _curve = DefaultCurve;
    int? _sent;           // null: kart yönetiyor
    long _sentAt;
    int _blind;           // art arda sıcaklık okunamayan tur
    bool _released;
    int? _power, _temp;
    bool _limitsDue;
    int _lastError;
    bool _refused, _told;
    bool _wasOn = true;
    long _undoAt;         // geri alma bundan önce yeniden denenmez

    // sürücü bu ayarları yalnızca yönetici izniyle kabul ediyor (-137)
    public Func<bool> Allowed { get; init; } = () => true;
    public bool NeedsAdmin => _refused || !Allowed();
    public string Name => _gpu.Name;
    public Func<long> Clock { get; init; } = () => Environment.TickCount64;

    // null: gerekmiyor (örnek kip, testler)
    public IFanGuard? Guard { get; init; }

    public GpuControl(IGpu gpu, CoolingSwitch sw) => (_gpu, _switch) = (gpu, sw);

    int FanMin => Math.Max(Floor, _gpu.FanRange?.Min ?? 0);
    string Key(string what) => $"gpu|{_gpu.Name}|{what}";
    public static string FanKey(string card) => $"gpu|{card}|fan";
    public static bool IsFanKey(string key) => key.StartsWith("gpu|", StringComparison.Ordinal) && key.EndsWith("|fan", StringComparison.Ordinal);
    // önce kart (0), şimdi Raytopus (1)
    public static readonly CoolingChange FanTaken = new(new[] { 0 }, new[] { 1 });
    public bool Driving => _sent != null;
    public bool WantsFan => _mode != Auto && _gpu.FanRange != null && _switch.On && Allowed();
    public CoolingDebt? Debt { get; private set; }

    public string? Waiting
    {
        get
        {
            var list = new List<string>();
            if (_mode != Auto) list.Add(_mode == Fixed ? T($"fan fixed at {Math.Max(_level, FanMin)}%") : T("fan on your own curve"));
            if (_power is { } p) list.Add(T($"power limit {p}%"));
            if (_temp is { } t) list.Add(T($"temperature limit {t} °C"));
            return list.Count == 0 || _switch.On ? null : $"{Name}: {string.Join(", ", list)}";
        }
    }

    public void Load(IReadOnlyDictionary<string, int[]> saved)
    {
        lock (_lock)
        {
            if (saved.TryGetValue("fan.mode", out var m) && m is [>= Auto and <= Curve]) _mode = m[0];
            if (saved.TryGetValue("fan.level", out var l) && l is [>= 0 and <= 100]) _level = l[0];
            if (saved.TryGetValue("fan.curve", out var c) && CurveOption(c).Validate(c) == null) _curve = c;
            if (saved.TryGetValue("power", out var p) && p.Length == 1) _power = p[0];
            if (saved.TryGetValue("temp", out var t) && t.Length == 1) _temp = t[0];
            _limitsDue = _power != null || _temp != null;
        }
    }

    DeviceOption CurveOption(int[] value) => new()
    {
        Id = "fan.curve", Group = "Fan", Name = T("Fan curve"), Kind = OptionKind.Curve, Value = value, Min = FanMin, MaxCount = 7, FullFrom = FullFrom,
        Help = T($"Drag the points or type the values. Double-click an empty spot to add a point, right-click to delete one. At {FullFrom} °C and above the fan is always at 100%."),
    };

    public IReadOnlyList<DeviceOption> Read()
    {
        var list = new List<DeviceOption>();
        bool on = _switch.On, ours = on && Allowed();
        lock (_lock)
        {
            // denetim kapalıyken saklanan seçim değil, fanın gerçek durumu
            int mode = ours ? _mode : _gpu.FanManual == true ? Fixed : Auto;
            if (_gpu.FanRange != null)
            {
                list.Add(new DeviceOption
                {
                    Id = "fan.mode", Group = "Fan", Name = T("Fan control"), Kind = OptionKind.Choice, Value = new[] { mode },
                    Choices = new OptionChoice[] { new(Auto, T("Managed by the card")), new(Fixed, T("Fixed speed")), new(Curve, T("My own curve")) },
                    Help = ours && _mode != Auto && Reason(_lastError) is { } failed ? T($"Can't be applied right now, the card is managing the fan. Reason: {failed}.")
                        : T("When the card is in charge, the fans may stop completely at low temperatures. Control goes back to the card when Raytopus closes."),
                    Confirm = T($"Raytopus will set the fan speed instead of the card: at least {FanMin}%, rising on its own above {WarmFrom} °C, 100% at {FullFrom} °C and above. If Raytopus closes unexpectedly or freezes, the fan goes back to the card on its own."),
                    NoConfirm = Auto,
                });
                if (ours && mode == Fixed)
                    list.Add(new DeviceOption
                    {
                        Id = "fan.level", Group = "Fan", Name = T("Fan speed"), Kind = OptionKind.Number, Value = new[] { Math.Max(_level, FanMin) }, Min = FanMin, Max = 100, Unit = "%",
                        Help = T($"If the card goes above {WarmFrom} °C, the fan rises above this value on its own."),
                    });
                if (mode == Curve) list.Add(CurveOption(_curve));
            }
            if (_gpu.Power() is { } p && p.Max > p.Min)
                list.Add(new DeviceOption
                {
                    Id = "power", Group = T("Limits"), Name = T("Power limit"), Kind = OptionKind.Number, Value = new[] { p.Now }, Min = p.Min, Max = p.Max, Unit = "%",
                    Presets = new[] { 70, 80, 90, p.Default }.Where(v => v >= p.Min && v <= p.Max).Distinct().Order().ToArray(),
                    Help = T($"The most power the card may draw. Lowering it makes the card cooler and quieter; games may run a little slower. The normal value is {p.Default}%."),
                });
            if (_gpu.TempLimit() is { } t && t.Max > t.Min)
                list.Add(new DeviceOption
                {
                    Id = "temp", Group = T("Limits"), Name = T("Temperature limit"), Kind = OptionKind.Number, Value = new[] { t.Now }, Min = t.Min, Max = t.Max, Unit = "°C",
                    Help = T($"The card slows itself down when it reaches this temperature. The normal value is {t.Default} °C."),
                });
            if (ours) return list;
            bool saved = _mode != Auto || _power != null || _temp != null;
            string stuck = Debt != null ? " " + Debt.Text : mode != Fixed ? ""
                : on ? T(" The fan is at a fixed speed right now: another program may have set it, or Raytopus may have closed halfway.")
                : T(" The fan is at a fixed speed right now: another program may have set it.");
            string why = !on
                ? T("Cooling control is off: the graphics card itself decides its fan speed, power and temperature limits. Raytopus is only monitoring.")
                  + (saved ? T(" Your earlier settings are saved; they are applied again when you turn on control.") : "") + stuck
                : T("NVIDIA's driver only lets programs with administrator rights change the fan, power and temperature settings. Raytopus is running without them: it can show the values but not change them.")
                  + (saved ? T(" Your earlier settings are saved; they are applied again once you give permission.") : "") + stuck;
            return list.Select(o => o with { Locked = why, Fix = on ? OptionFix.Elevate : OptionFix.Cooling }).ToList();
        }
    }

    public string? Write(DeviceOption o, IReadOnlyList<int> v)
    {
        lock (_lock)
        {
            if (!_switch.On) return CoolingSwitch.OffText;
            if (!Allowed()) return Explain(NeedsAdminStatus);
            int status = 0;
            switch (o.Id)
            {
                case "fan.mode":
                {
                    int old = _mode;
                    _mode = v[0];
                    status = _mode == Auto ? Give() : Apply(_lastTemp, force: true);
                    if (status != 0) _mode = old;
                    break;
                }
                case "fan.level":
                {
                    int old = _level;
                    _level = v[0];
                    status = Apply(_lastTemp, force: true);
                    if (status != 0) _level = old;
                    break;
                }
                case "fan.curve":
                {
                    var old = _curve;
                    _curve = v.ToArray();
                    status = Apply(_lastTemp, force: true);
                    if (status != 0) _curve = old;
                    break;
                }
                case "power":
                    status = SetLimit("power", v[0], _gpu.Power, _gpu.SetPower);
                    if (status == 0) _power = v[0];
                    break;
                case "temp":
                    status = SetLimit("temp", v[0], _gpu.TempLimit, _gpu.SetTempLimit);
                    if (status == 0) _temp = v[0];
                    break;
                default: return T("This card has no such setting");
            }
            return Explain(status);
        }
    }

    string? Explain(int status)
    {
        _refused = status == NeedsAdminStatus;
        return Reason(status);
    }

    static string? Reason(int status) => status switch
    {
        0 => null,
        NeedsAdminStatus => T("The graphics driver needs administrator rights for this setting"),
        NotApplied => T("The graphics card accepted the setting but did not apply it"),
        NotRecorded => T("The card's previous value could not be saved to disk, so the setting was not changed"),
        NoGuard => T("The guard process that hands the fan back if Raytopus closes could not be started, so the fan was left to the card"),
        _ => T($"The graphics driver did not accept the setting (code {status})"),
    };

    double? _lastTemp;

    // bu sıcaklıktaki en düşük güç
    static double Safety(double temp) => temp < WarmFrom ? 0 : temp >= FullFrom ? 100 : 60 + (temp - WarmFrom) * 40 / (FullFrom - WarmFrom);

    public int Target(double temp)
    {
        double want = _mode == Fixed ? _level : DeviceOption.CurveAt(_curve, temp);
        return (int)Math.Round(Math.Clamp(Math.Max(want, Safety(temp)), FanMin, 100));
    }

    int Apply(double? temp, bool force = false)
    {
        if (temp is not { } t) return Give(); // sıcaklık bilinmeden elle yönetilmez
        var guard = Guard?.Beat() ?? GuardState.Ready;
        if (guard == GuardState.Failed) { Give(); return NoGuard; }
        if (guard == GuardState.Starting && _sent == null) return 0; // birazdan hazır, sonraki turda alınır
        int target = Target(t);
        if (!force && _sent is { } now)
        {
            if (target == now || target < now && (now - target < 3 || Clock() - _sentAt < 5000)) return 0;
        }
        // önce iz: yarıda kapanırsa sonraki açılış geri verir
        if (!_switch.Keep(Key("fan"), FanTaken)) return NotRecorded;
        int st = _gpu.SetFan(target);
        if (st == 0) (_sent, _sentAt, _released) = (target, Clock(), false);
        return st;
    }

    // Raytopus hiç dokunmadıysa bir şey yapmaz
    int Give()
    {
        if (_sent == null && _switch.Change(Key("fan")) == null) return 0;
        int st = _gpu.SetFan(null);
        if (st != 0) return st;
        _sent = null;
        _switch.Drop(Key("fan"));
        return 0;
    }

    // defter kullanıcının klasöründe, bozulmuş ya da değiştirilmiş olabilir
    static bool Fits(CoolingChange c, GpuLimit limit) => c.Before is [var v] && v >= limit.Min && v <= limit.Max;

    int SetLimit(string id, int value, Func<GpuLimit?> read, Func<int, int> write)
    {
        if (read() is not { } limit) return NotApplied;
        string key = Key(id);
        // başka program değiştirdiyse geri dönülecek değer onunki
        var ours = _switch.Change(key) is { } old && old.IsOurs(new[] { limit.Now }) ? old : null;
        int before = ours != null && Fits(ours, limit) ? ours.Before[0] : limit.Now;
        if (!_switch.Keep(key, new(new[] { before }, ours == null ? new[] { value } : new[] { value, limit.Now }))) return NotRecorded;
        int st = write(value);
        int now = read()?.Now ?? value; // kart yuvarlamış olabilir
        _switch.Follow(key, now == before ? null : new(new[] { before }, new[] { now }));
        return st;
    }

    void Undo(bool limits)
    {
        if (Clock() < _undoAt) return;
        var left = new List<Leftover?> { UndoFan() };
        if (limits)
        {
            left.Add(UndoLimit("power", T("power limit"), v => Percent(v), _gpu.Power, _gpu.SetPower));
            left.Add(UndoLimit("temp", T("temperature limit"), v => $"{v} °C", _gpu.TempLimit, _gpu.SetTempLimit));
        }
        var stuck = left.OfType<Leftover>().ToList();
        if (stuck.Count == 0) { Debt = null; return; }
        _undoAt = Clock() + RetryMs;
        bool admin = stuck.Any(x => x.Status == NeedsAdminStatus);
        Debt = new(string.Join(" ", stuck.Select(x => x.Text)) + (admin
            ? T(" To undo it, restart Raytopus as administrator or restart the PC.")
            : T($" It could not be undone, it will be tried again. Reason: {string.Join("; ", stuck.Select(x => Explain(x.Status)).Distinct())}.")), admin);
    }

    sealed record Leftover(string Text, int Status);

    Leftover? UndoFan()
    {
        if (_sent == null)
        {
            if (_switch.Change(Key("fan")) == null) return null;
            if (_gpu.FanManual == false) { _switch.Drop(Key("fan")); return null; }
        }
        if (!Allowed()) return new(T("Raytopus closed halfway earlier, so the graphics card fan stayed at a fixed speed."), NeedsAdminStatus);
        int st = Give();
        if (st != 0) return new(T("The graphics card fan is still at the fixed speed Raytopus set."), st);
        _switch.Did(T("The graphics card fan was handed back to the card"));
        return null;
    }

    Leftover? UndoLimit(string id, string name, Func<int, string> text, Func<GpuLimit?> read, Func<int, int> write)
    {
        string key = Key(id);
        if (_switch.Change(key) is not { } c || read() is not { } limit) return null;
        // kart yeniden başlamış ya da başka program değiştirmiş
        if (!c.IsOurs(new[] { limit.Now })) { _switch.Drop(key); return null; }
        if (!Fits(c, limit))
        {
            Log.Warn("Graphics card", $"{Name}: the saved {id} limit is not valid, it was not written");
            _switch.Drop(key);
            return null;
        }
        string now = T($"The graphics card's {name} is still the {text(limit.Now)} Raytopus set (it was {text(c.Before[0])}).");
        if (!Allowed()) return new(now, NeedsAdminStatus);
        int st = write(c.Before[0]);
        if (st == 0 && read()?.Now != c.Before[0]) st = NotApplied;
        if (st != 0) return new(now, st);
        _switch.Drop(key);
        _switch.Did(T($"The graphics card's {name} went back to its previous value ({text(c.Before[0])})"));
        return null;
    }

    public void Settle()
    {
        lock (_lock)
        {
            _undoAt = 0;
            // sıcaklık daha okunmadıysa fana dokunulmaz
            if (_lastTemp != null || !_switch.On) Tick(_lastTemp);
        }
    }

    public void Tick(double? temperature)
    {
        lock (_lock)
        {
            if (_released) return;
            _lastTemp = temperature;
            if (!_switch.On)
            {
                _wasOn = false;
                Undo(limits: true);
                return;
            }
            if (!_wasOn)
            {
                (_wasOn, _blind, _undoAt) = (true, 0, 0);
                _limitsDue = _power != null || _temp != null;
            }
            if (!Allowed())
            {
                Undo(limits: false); // önceki çalışmadan kalan fan
                if (!_told && (_limitsDue || _mode != Auto)) Log.Warn("Graphics card", $"{Name}: saved settings were not applied · Raytopus is running without administrator rights");
                _told = true;
                return;
            }
            if (_limitsDue)
            {
                _limitsDue = false;
                if (_power is { } p && _gpu.Power() is { } pl && pl.Now != p && p >= pl.Min && p <= pl.Max) Report(T("power limit"), Percent(p), SetLimit("power", p, _gpu.Power, _gpu.SetPower));
                if (_temp is { } t && _gpu.TempLimit() is { } tl && tl.Now != t && t >= tl.Min && t <= tl.Max) Report(T("temperature limit"), $"{t} °C", SetLimit("temp", t, _gpu.TempLimit, _gpu.SetTempLimit));
            }
            if (_mode == Auto || _gpu.FanRange == null)
            {
                Undo(limits: false); // önceki çalışma yarıda kapanmış olabilir
                return;
            }
            Debt = null;
            if (temperature == null)
            {
                if (++_blind >= 3 && _sent != null && Give() == 0) Log.Warn("Graphics card", $"{Name}: the temperature can't be read, the fan was handed back to the card");
                return;
            }
            _blind = 0;
            // sürücü sıfırlanınca kart kontrolü geri alıyor; başka programla çekişmemek için seyrek yazılır
            bool lost = _sent != null && _gpu.FanManual == false && Clock() - _sentAt > 10_000, first = _sent == null;
            int status = Apply(temperature, force: lost);
            if (first && _sent != null) _switch.Did(T($"Raytopus is now in charge of the graphics card fan ({(_mode == Fixed ? T($"fixed at {Math.Max(_level, FanMin)}%") : T("your own curve"))})"));
            if (status != _lastError)
            {
                _lastError = status;
                if (Explain(status) is { } bad) Log.Warn("Graphics card", $"{Name}: the fan setting could not be applied · {bad}");
            }
        }
    }

    void Report(string what, string value, int status)
    {
        if (Explain(status) is { } bad) Log.Warn("Graphics card", $"{Name}: could not apply {what} {value} · {bad}");
        else _switch.Did(T($"The graphics card's {what} was set to {value}"));
    }

    public void Release()
    {
        lock (_lock)
        {
            // geri verilemezse izi kalır, sonraki açılış düzeltir
            if (Allowed() && Give() is var st and not 0) Log.Warn("Graphics card", $"{Name}: the fan could not be handed back to the card · {Explain(st)}");
            _released = true;
        }
    }

    public void Resume()
    {
        lock (_lock)
        {
            _released = false;
            _blind = 0;
            _undoAt = 0;
            _lastTemp = null;
            _limitsDue = _power != null || _temp != null;
        }
    }
}
