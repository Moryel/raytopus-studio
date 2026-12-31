namespace RaytopusStudio.Core.Peripherals;

public enum OptionKind
{
    Number,
    Choice,
    // 1 / 0
    Switch,
    // etkin kademe (1'den), sonra her kademe için x ve y
    Stages,
    Curve,
    Action,
}

public sealed record OptionChoice(int Value, string Text);

public enum OptionFix
{
    None,
    Cooling,
    Elevate,
}

// arayüz ayar sayfasını bu listeden çizer
public sealed record DeviceOption
{
    public required string Id { get; init; }
    public required string Group { get; init; }
    public required string Name { get; init; }
    public required OptionKind Kind { get; init; }
    public required IReadOnlyList<int> Value { get; init; }
    public string? Help { get; init; }

    public int Min { get; init; }
    public int Max { get; init; } = 100;
    public int Step { get; init; } = 1;
    public string Unit { get; init; } = "";
    public IReadOnlyList<int> Presets { get; init; } = Array.Empty<int>();
    public IReadOnlyList<OptionChoice> Choices { get; init; } = Array.Empty<OptionChoice>();
    public int MaxCount { get; init; } = 5;
    public int MinCount { get; init; } = 2;
    // 0: kural yok
    public int FullFrom { get; init; }
    public int TempMax { get; init; } = 100;
    public string Button { get; init; } = "";
    // yazmadan önce sorulur
    public string? Confirm { get; init; }
    public int? NoConfirm { get; init; }

    // cihaz kendi hafızasında tutuyor; tutmuyorsa her bağlanışta yeniden yazılır
    public bool Stored { get; init; }
    // üründeki düğmeyle de değişir, saklanmaz
    public bool Momentary { get; init; }
    public string? Locked { get; init; }
    // cihaz değerini söylemiyor: Value son gönderilen, Unknown ise henüz gönderilmedi
    public bool Blind { get; init; }
    public bool Unknown { get; init; }
    public OptionFix Fix { get; init; }

    public int First => Value.Count > 0 ? Value[0] : 0;

    public string Text => Unknown ? T("Unknown") : Format(Value);

    public string Format(IReadOnlyList<int> v) => Kind switch
    {
        OptionKind.Number => Unit == "%" ? Percent(v[0]) : Unit.Length > 0 ? $"{v[0]} {Unit}" : $"{v[0]}",
        OptionKind.Choice => Choices.FirstOrDefault(c => c.Value == v[0])?.Text ?? $"{v[0]}",
        OptionKind.Switch => v[0] != 0 ? T("On") : T("Off"),
        OptionKind.Action => Button,
        OptionKind.Stages => string.Join(" / ", StageList(v).Select(s => s.X == s.Y ? $"{s.X}" : $"{s.X}×{s.Y}")) + T($" · active {v[0]}"),
        _ => string.Join(" ", Pairs(v).Select(p => $"{p.A}°→{Percent(p.B)}")),
    };

    public static List<(int X, int Y)> StageList(IReadOnlyList<int> v) => Pairs(v.Skip(1).ToList());

    public static List<(int A, int B)> Pairs(IReadOnlyList<int> v) =>
        Enumerable.Range(0, v.Count / 2).Select(i => (v[i * 2], v[i * 2 + 1])).ToList();

    // null: geçerli; cihaza giden her değer buradan geçer
    public string? Validate(IReadOnlyList<int> v)
    {
        if (Locked != null) return Locked;
        switch (Kind)
        {
            case OptionKind.Number:
                return v.Count != 1 ? T("A single value is needed") : Range(v[0]);
            case OptionKind.Choice:
                return v.Count == 1 && Choices.Any(c => c.Value == v[0]) ? null
                    : T($"{Name}: choose from {string.Join(", ", Choices.Select(c => c.Text))}");
            case OptionKind.Action:
                return null;
            case OptionKind.Switch:
                return v.Count == 1 && v[0] is 0 or 1 ? null : T("Must be on or off");
            case OptionKind.Stages:
            {
                if (v.Count < 3 || v.Count % 2 == 0) return T("At least one stage is needed");
                var stages = StageList(v);
                if (stages.Count > MaxCount) return T($"There can be at most {MaxCount} stages");
                if (v[0] < 1 || v[0] > stages.Count) return T("The active stage is not in the list");
                return stages.SelectMany(s => new[] { s.X, s.Y }).Select(Range).FirstOrDefault(e => e != null);
            }
            default:
                return ValidateCurve(v);
        }
    }

    string? Range(int v)
    {
        string unit = Unit.Length > 0 && Unit != "%" ? " " + Unit : "";
        if (v < Min || v > Max) return T($"{Name} must be between {Min} and {Max}{unit}");
        return (v - Min) % Step != 0 && v % Step != 0 ? T($"{Name} changes in steps of {Step}") : null;
    }

    string? ValidateCurve(IReadOnlyList<int> v)
    {
        if (v.Count < 2 * MinCount || v.Count % 2 != 0) return T($"The curve needs at least {MinCount} points");
        var p = Pairs(v);
        if (p.Count > MaxCount) return T($"The curve can have at most {MaxCount} points");
        for (int i = 0; i < p.Count; i++)
        {
            if (p[i].A < 0 || p[i].A > TempMax) return T($"The temperature must be between 0 and {TempMax} °C");
            if (p[i].B < Min) return T($"{p[i].B}% at {p[i].A} °C: the minimum is {Min}%");
            if (p[i].B > Max) return T($"{p[i].B}% at {p[i].A} °C: the maximum is {Max}%");
            if (i > 0 && p[i].A <= p[i - 1].A) return T("The temperatures of the points must rise from left to right");
            if (i > 0 && p[i].B < p[i - 1].B) return T($"The curve drops at {p[i].A} °C: power can't fall as the temperature rises");
        }
        if (FullFrom > 0 && CurveAt(v, FullFrom) < 100) return T($"It must be 100% at {FullFrom} °C and above");
        return null;
    }

    // noktalar arası doğrusal
    public static double CurveAt(IReadOnlyList<int> curve, double temp)
    {
        var p = Pairs(curve);
        if (temp <= p[0].A) return p[0].B;
        for (int i = 1; i < p.Count; i++)
            if (temp <= p[i].A) return p[i - 1].B + (p[i].B - p[i - 1].B) * (temp - p[i - 1].A) / (p[i].A - p[i - 1].A);
        return p[^1].B;
    }
}

// geri okuyup karşılaştırmak çağıranın işi
public interface ISettingsSource
{
    IReadOnlyList<DeviceOption> Read();
    // null: yazıldı
    string? Write(DeviceOption option, IReadOnlyList<int> value);
}
