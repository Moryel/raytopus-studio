namespace RaytopusStudio.Core.Peripherals;

// modele özel liste yok, bilmediği komut bir daha sorulmaz
// değerler cihazın kendi hafızasında
public sealed class RazerSettings : ISettingsSource
{
    readonly RazerHid _ch;
    readonly int _maxDpi;
    readonly bool _keyboard;
    readonly HashSet<string> _missing = new();
    int _firstStage;
    bool _hyper;

    public string? Firmware { get; }
    public string? Serial { get; }

    public RazerSettings(RazerHid ch, int maxDpi, bool keyboard)
    {
        _ch = ch;
        _maxDpi = maxDpi;
        _keyboard = keyboard;
        Firmware = ch.Firmware();
        Serial = ch.Serial();
    }

    // cevap vermeyen (meşgul) cihaza sonra yine sorulur
    T? Ask<T>(string id, Func<T?> get)
    {
        if (_missing.Contains(id)) return default;
        var v = get();
        if (v == null && _ch.LastStatus is RazerHid.Status.NotSupported or RazerHid.Status.Failure) _missing.Add(id);
        return v;
    }

    public IReadOnlyList<DeviceOption> Read()
    {
        var list = new List<DeviceOption>();
        var dpi = Ask("dpi", () => _ch.GetDpi());
        if (dpi is { } d)
        {
            list.Add(Dpi("dpi", "DPI", OptionKind.Number, new[] { d.X }));
            if (Ask("stages", () => _ch.GetDpiStages()) is { } t)
            {
                _firstStage = t.FirstNumber;
                list.Add(Dpi("stages", T("DPI stages"), OptionKind.Stages, t.Stages.SelectMany(s => new[] { s.X, s.Y }).Prepend(t.Active).ToArray(),
                    T("The values the buttons behind the wheel cycle through.")));
            }
        }

        if (Ask("hyper", () => _ch.GetHyperPollingRate()) is { } fast)
        {
            _hyper = true;
            list.Add(Polling(fast, new[] { 125, 500, 1000, 2000, 4000, 8000 }));
        }
        else if (!_hyper && Ask("polling", () => _ch.GetPollingRate()) is { } rate) list.Add(Polling(rate, new[] { 125, 500, 1000 }));

        // tekerlek yalnızca farelere sorulur
        if (dpi != null)
        {
            string wheel = T("Wheel");
            if (Ask("wheel.mode", () => _ch.GetScrollMode()) is { } mode)
                list.Add(new DeviceOption
                {
                    Id = "wheel.mode", Group = wheel, Name = T("Scrolling"), Kind = OptionKind.Choice, Value = new[] { mode }, Momentary = true, Stored = true,
                    Choices = new OptionChoice[] { new(0, T("Ratchet")), new(1, T("Free spin")) }, Help = T("The button behind the wheel changes this too."),
                });
            if (Ask("wheel.reel", () => _ch.GetSmartReel()) is { } reel)
                list.Add(Switch("wheel.reel", wheel, T("Free spin when scrolled fast"), reel, T("Goes back to ratchet when it slows down.")));
            if (Ask("wheel.accel", () => _ch.GetScrollAcceleration()) is { } accel)
                list.Add(Switch("wheel.accel", wheel, T("Scroll acceleration"), accel, T("The faster you scroll, the further the page moves.")));
        }

        if (_keyboard && Ask("game", () => _ch.GetGameMode()) is { } game)
            list.Add(Switch("game", T("Game mode"), T("Turn off the Windows key"), game, T("So you don't drop to the desktop by accident while playing. Fn + F10 on the keyboard does the same.")));

        bool battery = Battery().Percent != null;
        if (battery && Ask("idle", () => _ch.GetIdleSeconds()) is { } idle and >= 60)
            list.Add(new DeviceOption
            {
                Id = "idle", Group = T("Power"), Name = T("Sleep after"), Kind = OptionKind.Number, Value = new[] { idle / 60 }, Min = 1, Max = 15, Unit = T("min"), Stored = true,
                Help = T("The device sleeps after this long without being touched, to save its battery."),
            });
        if (battery && Ask("battery.low", () => _ch.GetLowBattery()) is { } low and >= 5 and <= 25)
            list.Add(new DeviceOption
            {
                Id = "battery.low", Group = T("Power"), Name = T("Low battery warning"), Kind = OptionKind.Number, Value = new[] { low }, Min = 5, Max = 25, Step = 5, Unit = "%", Stored = true,
                Help = T("The device itself warns you once its battery drops below this."),
            });
        return list;
    }

    DeviceOption Dpi(string id, string name, OptionKind kind, int[] value, string? help = null) => new()
    {
        Id = id, Group = T("Sensitivity"), Name = name, Kind = kind, Value = value, Min = 100, Max = _maxDpi, Step = 50, Unit = "DPI", MaxCount = RazerHid.MaxStages,
        Presets = new[] { 400, 800, 1200, 1600, 3200, 6400 }.Where(p => p <= _maxDpi).ToArray(), Help = help, Stored = true,
    };

    static DeviceOption Polling(int value, int[] options) => new()
    {
        Id = "polling", Group = T("Polling rate"), Name = T("Polling rate"), Kind = OptionKind.Choice, Value = new[] { value }, Stored = true,
        Choices = options.Append(value).Distinct().Order().Select(h => new OptionChoice(h, $"{h} Hz")).ToArray(),
        Help = T("How many times a second the mouse reports to the PC. A higher value means a smoother pointer and slightly more CPU load.")
            + (options.Contains(8000) ? "" : T(" This mouse supports up to 1000 Hz.")),
    };

    static DeviceOption Switch(string id, string group, string name, int value, string help) => new()
    {
        Id = id, Group = group, Name = name, Kind = OptionKind.Switch, Value = new[] { value != 0 ? 1 : 0 }, Help = help, Stored = true,
    };

    public (int? Percent, bool? Charging) Battery()
    {
        // kablolu cihaz 0 diyebiliyor
        if (Ask("battery", () => _ch.GetBattery()) is not ({ } b and > 0)) return (null, null);
        return (b, Ask("charging", () => _ch.IsCharging()));
    }

    public string? Write(DeviceOption o, IReadOnlyList<int> v)
    {
        switch (o.Id)
        {
            case "stages":
            {
                var stages = DeviceOption.StageList(v);
                var st = _ch.SetDpiStages(new RazerHid.StageTable(v[0], stages, _firstStage));
                return Explain(st == RazerHid.Status.Ok ? _ch.SetDpi(stages[v[0] - 1].X, stages[v[0] - 1].Y) : st);
            }
            case "polling":
            {
                var st = _hyper ? _ch.SetHyperPollingRate(v[0]) : _ch.SetPollingRate(v[0]);
                Thread.Sleep(100); // yeni hız cihazda otursun
                return Explain(st);
            }
            default:
                return Explain(o.Id switch
                {
                    "dpi" => _ch.SetDpi(v[0], v[0]),
                    "wheel.mode" => _ch.SetScrollMode(v[0]),
                    "wheel.reel" => _ch.SetSmartReel(v[0]),
                    "wheel.accel" => _ch.SetScrollAcceleration(v[0]),
                    "game" => _ch.SetGameMode(v[0]),
                    "idle" => _ch.SetIdleSeconds(v[0] * 60),
                    "battery.low" => _ch.SetLowBattery(v[0]),
                    _ => RazerHid.Status.NotSupported,
                });
        }
    }

    static string? Explain(RazerHid.Status s) => s switch
    {
        RazerHid.Status.Ok => null,
        RazerHid.Status.Busy => T("The device is busy (Razer Synapse may be open), try again"),
        RazerHid.Status.NotSupported => T("This device does not support this setting"),
        RazerHid.Status.Failure => T("The device did not accept this value"),
        _ => T("The device did not answer"),
    };
}
