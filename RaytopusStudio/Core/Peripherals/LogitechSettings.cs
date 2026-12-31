namespace RaytopusStudio.Core.Peripherals;

// fare bunları kapanınca unutuyor, her bağlanışta yeniden yazılır
public sealed class LogitechSettings : ISettingsSource
{
    static string Sense => T("Sensitivity");
    static string Wheel => T("Wheel");
    static string Haptics => T("Haptics");
    const byte Freewheel = 1, Ratchet = 2, AlwaysRatchet = 0xFF;
    const int MaxShift = 50;

    readonly LogitechHidpp _ch;
    readonly byte _slot;
    DpiRange? _range;
    int _shift = 16; // SmartShift yeniden açılınca kullanılacak eşik

    public LogitechSettings(LogitechHidpp ch, byte slot) { _ch = ch; _slot = slot; }

    byte[]? Ask(ushort feature, byte function, params byte[] args) =>
        _ch.FeatureIndex(_slot, feature) is { } i ? _ch.Request(_slot, i, function, args) : null;

    static byte Hi(int v) => (byte)(v >> 8);

    public IReadOnlyList<DeviceOption> Read()
    {
        var list = new List<DeviceOption>();
        ReadDpi(list);
        ReadWheel(list);
        ReadHaptics(list);
        return list;
    }

    // aralık (min, max, adım) ya da liste
    public sealed record DpiRange(int Min, int Max, int Step, IReadOnlyList<int> Values);

    // 2 baytlık değerler; en üst üç biti dolu olan adımdır (200, adım 50, 8000), 0 bitirir
    public static DpiRange? ParseDpiList(ReadOnlySpan<byte> b)
    {
        var values = new List<int>();
        int step = 0;
        for (int i = 0; i + 1 < b.Length; i += 2)
        {
            int v = (b[i] << 8) | b[i + 1];
            if (v == 0) break;
            if (v >> 13 == 0b111) step = v & 0x1FFF; else values.Add(v);
        }
        if (values.Count == 0) return null;
        return new DpiRange(values.Min(), values.Max(), step, values);
    }

    bool Extended => _ch.FeatureIndex(_slot, LogitechHidpp.FeatureExtendedDpi) != null;

    DpiRange? Range()
    {
        if (_range != null) return _range;
        if (!Extended) return _range = Ask(LogitechHidpp.FeatureAdjustableDpi, 1, 0) is { } r ? ParseDpiList(r.AsSpan(1)) : null;
        var all = new List<byte>();
        for (byte part = 0; part < 8; part++)
        {
            if (Ask(LogitechHidpp.FeatureExtendedDpi, 2, 0, 0, part) is not { } p) return null;
            all.AddRange(p.AsSpan(3, 12).ToArray());
            if (all[^1] == 0 && all[^2] == 0) break;
        }
        return _range = ParseDpiList(all.ToArray());
    }

    void ReadDpi(List<DeviceOption> list)
    {
        if (Range() is not { } range) return;
        var r = Extended ? Ask(LogitechHidpp.FeatureExtendedDpi, 5, 0) : Ask(LogitechHidpp.FeatureAdjustableDpi, 2, 0);
        if (r == null) return;
        int now = (r[1] << 8) | r[2];
        if (now == 0) now = (r[3] << 8) | r[4]; // ayarlanmamış, varsayılan geçerli
        list.Add(range.Step > 0
            ? new DeviceOption
            {
                Id = "dpi", Group = Sense, Name = "DPI", Kind = OptionKind.Number, Value = new[] { now }, Min = range.Min, Max = range.Max, Step = range.Step, Unit = "DPI",
                Presets = new[] { 400, 800, 1000, 1600, 3200, 6400 }.Where(p => p >= range.Min && p <= range.Max && (p - range.Min) % range.Step == 0).ToArray(),
            }
            : new DeviceOption
            {
                Id = "dpi", Group = Sense, Name = "DPI", Kind = OptionKind.Choice, Value = new[] { now }, Unit = "DPI",
                Choices = range.Values.Append(now).Distinct().Order().Select(v => new OptionChoice(v, $"{v}")).ToArray(),
            });
    }

    bool WriteDpi(int dpi)
    {
        if (!Extended) return Ask(LogitechHidpp.FeatureAdjustableDpi, 3, 0, Hi(dpi), (byte)dpi) != null;
        if (Ask(LogitechHidpp.FeatureExtendedDpi, 5, 0) is not { } old) return false;
        return Ask(LogitechHidpp.FeatureExtendedDpi, 6, 0, Hi(dpi), (byte)dpi, Hi(dpi), (byte)dpi, old[9]) != null; // algılama yüksekliği aynı kalır
    }

    // 0x2111 kademe sertliğini de ayarlıyor, işlev numaraları bir kaymış
    (ushort Feature, byte Get, byte Set)? Shift =>
        _ch.FeatureIndex(_slot, LogitechHidpp.FeatureSmartShiftTorque) != null ? (LogitechHidpp.FeatureSmartShiftTorque, 1, 2)
        : _ch.FeatureIndex(_slot, LogitechHidpp.FeatureSmartShift) != null ? (LogitechHidpp.FeatureSmartShift, 0, 1) : null;

    void ReadWheel(List<DeviceOption> list)
    {
        if (Shift is { } f && Ask(f.Feature, f.Get) is { } s)
        {
            // [0] 1 serbest, 2 kademeli [1] serbest kalma eşiği (FF: hiç) [2] kademe sertliği
            bool auto = s[1] != AlwaysRatchet;
            if (auto) _shift = Math.Clamp((int)s[1], 1, MaxShift);
            list.Add(new DeviceOption
            {
                Id = "wheel.mode", Group = Wheel, Name = T("Scrolling"), Kind = OptionKind.Choice, Value = new[] { s[0] == Freewheel ? 1 : 0 }, Momentary = true,
                Choices = new OptionChoice[] { new(0, T("Ratchet")), new(1, T("Free spin")) }, Help = T("The button behind the wheel changes this too."),
            });
            list.Add(new DeviceOption
            {
                Id = "wheel.shift", Group = Wheel, Name = T("Free spin when scrolled fast"), Kind = OptionKind.Switch, Value = new[] { auto ? 1 : 0 },
                Help = T("Goes back to ratchet when it slows down (SmartShift)."),
            });
            if (auto)
                list.Add(new DeviceOption
                {
                    Id = "wheel.speed", Group = Wheel, Name = T("Release speed"), Kind = OptionKind.Number, Value = new[] { _shift }, Min = 1, Max = MaxShift,
                    Help = T("At a low value a light push is enough, at a high value you need to scroll fast."),
                });
            if (f.Feature == LogitechHidpp.FeatureSmartShiftTorque && s[2] is >= 1 and <= 100)
                list.Add(new DeviceOption
                {
                    Id = "wheel.force", Group = Wheel, Name = T("Ratchet force"), Kind = OptionKind.Number, Value = new[] { (int)s[2] }, Min = 1, Max = 100, Unit = "%",
                });
        }
        if (Ask(LogitechHidpp.FeatureHiResWheel, 1) is { } w)
            list.Add(new DeviceOption
            {
                Id = "wheel.invert", Group = Wheel, Name = T("Reverse scroll direction"), Kind = OptionKind.Switch, Value = new[] { (w[0] & Invert) != 0 ? 1 : 0 },
            });
        if (Ask(LogitechHidpp.FeatureThumbWheel, 1) is { } t)
            list.Add(new DeviceOption
            {
                Id = "thumb.invert", Group = Wheel, Name = T("Reverse the thumb wheel"), Kind = OptionKind.Switch, Value = new[] { t[1] & 1 },
            });
    }

    const byte Invert = 0x04;

    // üç değer birlikte yazılıyor
    bool WriteShift(int index, byte value)
    {
        if (Shift is not { } f || Ask(f.Feature, f.Get) is not { } s) return false;
        s[index] = value;
        if (Ask(f.Feature, f.Set, s[0], s[1], s[2]) == null) return false;
        if (index == 1 && value != AlwaysRatchet) _shift = value;
        return true;
    }

    void ReadHaptics(List<DeviceOption> list)
    {
        if (Ask(LogitechHidpp.FeatureHaptic, 1) is not { } r) return;
        int level = (r[0] & 1) == 0 ? 0 : r[1];
        var choices = new List<OptionChoice> { new(0, T("Off")), new(25, T("Light", "strength")), new(50, T("Medium")), new(75, T("Strong")), new(100, T("Strongest")) };
        if (choices.All(c => c.Value != level)) choices.Add(new(level, Percent(level)));
        list.Add(new DeviceOption
        {
            Id = "haptic", Group = Haptics, Name = T("Haptics"), Kind = OptionKind.Choice, Value = new[] { level }, Choices = choices.OrderBy(c => c.Value).ToArray(),
            Help = T("How strong the vibration from the button under your thumb and from Windows is."),
        });
    }

    public string? Write(DeviceOption o, IReadOnlyList<int> v)
    {
        bool ok = o.Id switch
        {
            "dpi" => WriteDpi(v[0]),
            "wheel.mode" => WriteShift(0, v[0] == 1 ? Freewheel : Ratchet),
            "wheel.shift" => WriteShift(1, v[0] == 0 ? AlwaysRatchet : (byte)_shift),
            "wheel.speed" => WriteShift(1, (byte)v[0]),
            "wheel.force" => WriteShift(2, (byte)v[0]),
            // öteki bayraklar olduğu gibi kalır
            "wheel.invert" => Ask(LogitechHidpp.FeatureHiResWheel, 1) is { } w
                && Ask(LogitechHidpp.FeatureHiResWheel, 2, (byte)(v[0] == 1 ? w[0] | Invert : w[0] & ~Invert)) != null,
            "thumb.invert" => Ask(LogitechHidpp.FeatureThumbWheel, 1) is { } t && Ask(LogitechHidpp.FeatureThumbWheel, 2, t[0], (byte)v[0]) != null,
            "haptic" => Ask(LogitechHidpp.FeatureHaptic, 2, (byte)(v[0] == 0 ? 0 : 1), (byte)(v[0] == 0 ? 50 : v[0])) != null,
            _ => false,
        };
        return ok ? null : T("The mouse did not accept the command or went to sleep, try again");
    }
}
