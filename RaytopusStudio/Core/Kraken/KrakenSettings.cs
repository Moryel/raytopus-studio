using RaytopusStudio.Core.Peripherals;

namespace RaytopusStudio.Core.Kraken;

// her eğri KrakenProfiles'tan geçer, uygulandığını KrakenService doğrular
public sealed class KrakenSettings : ISettingsSource
{
    // 0 karışma, 1-3 hazır, 4 kullanıcının eğrisi
    public const int Untouched = 0, Custom = 4;
    static string Cooling => T("Cooling");
    static string Screen => T("LCD screen");

    readonly KrakenService _svc;
    // Dengeli profilin noktaları, eğri çizmeye buradan başlanır
    int[] _pump = { 30, 70, 50, 100 }, _fan = { 30, 35, 50, 100 };

    public KrakenSettings(KrakenService svc) => _svc = svc;

    public event Action<string, int[]>? Changed;

    public void Load(IReadOnlyDictionary<string, int[]> saved)
    {
        if (saved.TryGetValue("pump.curve", out var p) && PumpCurve(p, null).Validate(p) == null) _pump = p;
        if (saved.TryGetValue("fan.curve", out var f) && FanCurve(f, null).Validate(f) == null) _fan = f;
    }

    string? Locked => !_svc.IsConnected ? T("The Kraken is not connected.")
        : !_svc.CanWrite ? T("NZXT CAM is open: while it is, Windows doesn't let another program write to the Kraken. Raytopus is only monitoring right now. Close CAM from its tray icon too and these settings unlock within a few seconds.")
        : _svc.MonitorOnly ? T("A test run does not write to the Kraken.") : null;

    // ekran ayarları soğutmaya dokunmuyor, kilitlenmez
    string? CoolingLocked => _svc.Enabled ? null
        : T("Cooling control is off: the Kraken itself or NZXT CAM decides the pump and fan speeds. Raytopus is only monitoring.")
          + (_svc.Desired is { } d ? T($" The \"{d.Name}\" profile you chose is saved; it is applied again when you turn on control.") : "");

    // denetim kapalıyken saklanan seçim değil, gerçek durum
    int Profile => !_svc.Enabled || _svc.Desired is not { } d ? Untouched : Array.FindIndex(KrakenProfiles.Presets, p => p.Id == d.Id) is >= 0 and var i ? i + 1 : Custom;

    public IReadOnlyList<DeviceOption> Read() => List(Profile, _pump, _fan, _svc.Lcd, Locked, CoolingLocked);

    // coolingLocked yalnızca hızları kilitler
    public static IReadOnlyList<DeviceOption> List(int profile, int[] pump, int[] fan, KrakenLcd? lcd, string? locked, string? coolingLocked = null)
    {
        string? speed = coolingLocked ?? locked;
        var fix = coolingLocked != null ? OptionFix.Cooling : OptionFix.None;
        var list = new List<DeviceOption>
        {
            new()
            {
                Id = "profile", Group = Cooling, Name = T("Cooling profile"), Kind = OptionKind.Choice, Value = new[] { profile }, Locked = speed, Fix = fix,
                Choices = KrakenProfiles.Presets.Select((p, i) => new OptionChoice(i + 1, p.Name)).Prepend(new(Untouched, T("Leave alone"))).Append(new(Custom, T("My own curve"))).ToArray(),
                Help = profile switch
                {
                    Untouched => T("Raytopus leaves the pump and fan alone: the Kraken runs on the curve in its own memory.") +
                                 (coolingLocked == null ? T(" Only if the liquid sensor fails do both go to full speed.") : ""),
                    Custom => T("The pump and fan follow the curves below."),
                    _ => KrakenProfiles.Presets[profile - 1].Description + ".",
                },
                Confirm = T($"The pump and fan speeds will change with the liquid temperature. Safety limits always apply: pump at least {KrakenProfiles.PumpFloor}%, fan at least {KrakenProfiles.FanFloor}%, both 100% at {KrakenProfiles.FullSpeedFrom} °C and above."),
                NoConfirm = Untouched,
            },
        };
        if (profile == Custom)
        {
            list.Add(PumpCurve(pump, speed));
            list.Add(FanCurve(fan, speed));
        }
        if (lcd != null)
        {
            list.Add(new DeviceOption
            {
                Id = "lcd.brightness", Group = Screen, Name = T("Brightness"), Kind = OptionKind.Number, Value = new[] { lcd.Brightness }, Max = 100, Unit = "%", Stored = true, Locked = locked,
            });
            list.Add(new DeviceOption
            {
                Id = "lcd.turn", Group = Screen, Name = T("Orientation"), Kind = OptionKind.Choice, Value = new[] { lcd.Orientation }, Stored = true, Locked = locked,
                Choices = new[] { 0, 90, 180, 270 }.Select(d => new OptionChoice(d, $"{d}°")).ToArray(),
            });
            list.Add(new DeviceOption
            {
                Id = "lcd.liquid", Group = Screen, Name = T("Show liquid temperature"), Kind = OptionKind.Action, Value = new[] { 0 }, Button = T("Show"), Locked = locked,
                Help = T("Switches the screen to the Kraken's own temperature display."),
            });
        }
        return list;
    }

    static DeviceOption PumpCurve(int[] value, string? locked) => Curve("pump.curve", T("Pump curve"), value, KrakenProfiles.PumpFloor, locked);
    static DeviceOption FanCurve(int[] value, string? locked) => Curve("fan.curve", T("Fan curve"), value, KrakenProfiles.FanFloor, locked);

    static DeviceOption Curve(string id, string name, int[] value, int floor, string? locked) => new()
    {
        Id = id, Group = Cooling, Name = name, Kind = OptionKind.Curve, Value = value, Min = floor, MaxCount = 7, FullFrom = KrakenProfiles.FullSpeedFrom, TempMax = 60, Locked = locked,
        Help = T($"Power by liquid temperature. At least {floor}%, always 100% at {KrakenProfiles.FullSpeedFrom} °C and above."),
        Confirm = T("The curve will be written to the Kraken and the speeds will change within a few seconds."),
    };

    public string? Write(DeviceOption o, IReadOnlyList<int> v)
    {
        try
        {
            switch (o.Id)
            {
                case "profile" when v[0] == Untouched: _svc.Forget(); return null;
                case "profile" when v[0] == Custom: return Apply(_pump, _fan);
                case "profile": _svc.ApplyPreset(KrakenProfiles.Presets[v[0] - 1]); return null;
                case "pump.curve": return Apply(v.ToArray(), _fan);
                case "fan.curve": return Apply(_pump, v.ToArray());
                case "lcd.brightness": _svc.SetLcd(v[0], _svc.Lcd?.Orientation ?? 0); return null;
                case "lcd.turn": _svc.SetLcd(_svc.Lcd?.Brightness ?? 80, v[0]); return null;
                case "lcd.liquid": return _svc.ShowLiquidOnLcd() ? null : T("The Kraken did not confirm the command");
                default: return T("The Kraken has no such setting");
            }
        }
        catch (Exception ex) { return ex.Message; }
    }

    string? Apply(int[] pump, int[] fan)
    {
        var (preset, error) = KrakenProfiles.Custom(DeviceOption.Pairs(pump), DeviceOption.Pairs(fan));
        if (preset == null) return error;
        _svc.ApplyPreset(preset);
        bool newPump = !pump.SequenceEqual(_pump), newFan = !fan.SequenceEqual(_fan);
        (_pump, _fan) = (pump, fan);
        if (newPump) Changed?.Invoke("pump.curve", pump);
        if (newFan) Changed?.Invoke("fan.curve", fan);
        return null;
    }

    public string? Set(string id, int[] value)
    {
        if (Read().FirstOrDefault(o => o.Id == id) is not { } o) return T("This setting can't be used right now");
        if (o.Validate(value) is { } bad) return bad;
        if (Write(o, value) is { } refused) return refused;
        if (o.Kind == OptionKind.Action) return null;
        var back = Read().FirstOrDefault(x => x.Id == id);
        return back == null || !back.Value.SequenceEqual(value) ? T($"Written, but the Kraken reports \"{back?.Text ?? "?"}\"") : null;
    }
}
