namespace RaytopusStudio.Core.Maps;

public enum KeyboardLook
{
    Dark,
    // harf dışındaki tuşlar gri
    TwoTone,
    Light,
    // alçak tuşlar metal levhada
    Slim,
}

// klavyenin dizilimi ve görünüşü; hücre biriminde, kasanın sol üst köşesine göre
public sealed record KeyboardForm(List<KeySlot> Keys, KeyboardLook Look, double Width, double Height)
{
    const string Laptops = @"razer blade(?!.*optical)|razer book|laptop|notebook|ideapad|legion|strix scar|aorus 1\d|clevo|rog ally|dell g series|nitro \d", LeftHand = @"tartarus|orbweaver|nostromo|\bg13\b";

    public List<(double X, double Y, double W, double H)> Trays { get; } = new();
    public List<(string File, double X, double Y, double W, double H)> Parts { get; } = new();
    // kasanın altındaki bilek desteğinin boyu
    public double Rest { get; private init; }
    // LED'ler tuş değil, klavyenin dikey bölgeleri
    public bool Zones { get; private init; }
    // tuşu olmayan ışıklar: logo, kenar çizgisi
    public List<(int Led, double X, double Y, double W)> Lights { get; } = new();
    public string Title { get; private init; } = "";

    static double Mm(double mm) => mm / DeviceShapes.CellMm;

    // null: tanınan bir klavye değil
    public static KeyboardForm? For(RgbDevice d)
    {
        bool typed = d.Type is DeviceType.Keyboard or DeviceType.Keypad, laptop = GenericForms.Is(d.Name, Laptops) || !typed;
        if (!typed && d.Type is not (DeviceType.Unknown or DeviceType.Virtual)) return null;
        var plan = Plan(d.LedNames);
        bool zones = plan == null;
        if (plan == null)
        {
            // tek tek tuş bildirmeyen klavyenin birkaç LED'i olur
            if (!typed && !GenericForms.Is(d.Name, Laptops) || d.HasSdkLayout || d.ColorCount > 24 || d.Zones.Any(z => z.Matrix != null)) return null;
            plan = BySize(d);
        }

        double pw = plan.Max(k => k.X + k.W), ph = plan.Max(k => k.Y + k.H);
        bool keypad = pw < 8, light = GenericForms.Is(d.Name, "white|quartz|mercury|pnk|pink|snow|silver");
        bool slim = laptop || GenericForms.Is(d.Name, @"g813|g815|g91[35]|low ?profile|deathstalker v2|sk6\d\d|mx 10|nuphy|mx keys|craft|slim");
        bool media = !slim && !keypad && plan.Any(k => k.Names[0] == "Insert") && GenericForms.Is(d.Name, @"k70|k95|k100|k68|strafe|blackwidow (elite|v3 pro|v4 pro)|huntsman (elite|v2|v3 pro)|ornata|apex (7|pro)|alloy elite|flare|vulcan|g910");
        bool knob = !slim && Math.Abs(pw - 16.25) < .01;
        var look = slim ? KeyboardLook.Slim : light ? KeyboardLook.Light : !keypad && pw < 17 ? KeyboardLook.TwoTone : KeyboardLook.Dark;

        var known = plan.SelectMany(s => s.Names).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Other(int i) => i < d.LedNames.Length && KeyboardPlan.Clean(d.LedNames[i]) is { Length: > 0 } name && (zones ? d.ColorCount > 1 && DeviceShapes.Named(d, i, "logo") : !known.Contains(name) && !KeyboardPlan.LayoutOnly.Contains(name));
        bool IsKey(int i) => !zones && d.LedNames[i].StartsWith("Key: ", StringComparison.OrdinalIgnoreCase);
        // dizilimde olmayanlar, önce tuşlar: numpad'in üstündeki boş dört yere, sığmayan kasanın üst bandına
        var more = d.HasSdkLayout ? new() : Enumerable.Range(0, d.ColorCount).Where(Other).OrderBy(i => IsKey(i) ? 0 : 1).ToList();
        int room = pw > 20 ? Math.Min(4, more.Count) : 0, band = more.Count - room, bandKeys = Math.Max(0, more.Count(IsKey) - room);
        // ortam tuşlarını kendi bildiren klavyeye ikinci bir takım çizilmez
        bool screen = media && GenericForms.Is(d.Name, "apex"), strip = media && !more.Any(i => IsKey(i) && d.LedNames[i].Contains("Media ", StringComparison.OrdinalIgnoreCase));

        double side = laptop ? Math.Max(Mm(14), (Mm(330) - pw) / 2) : Mm(10);
        double top = Math.Max(laptop ? Mm(26) : media ? Mm(28) : band > 0 ? Mm(17) : Mm(10), bandKeys > 0 ? Mm(10) + 1.28 : 0);
        double row = bandKeys > 0 && !media ? Mm(10) + .5 : media ? Mm(14.2) : laptop ? Mm(13) : Mm(8.6);
        double w = pw + 2 * side, h = ph + top + (laptop ? Mm(94) : Mm(12)), right = side + pw, end = right - Mm(screen ? 120 : strip ? 76 : media ? 18 : 0);
        bool hand = keypad && GenericForms.Is(d.Name, LeftHand);
        var form = new KeyboardForm(plan.Select(k => k with { X = k.X + side, Y = k.Y + top }).ToList(), look, w, h)
        {
            Zones = zones, Rest = media || hand ? Mm(73) : 0,
            Title = laptop ? T("laptop (generic drawing)") : keypad ? T("keypad (generic drawing)") : T("keyboard (generic drawing)"),
        };
        double step = Math.Min(1, (end - side) / Math.Max(1, band));
        for (int n = 0; n < more.Count; n++)
        {
            var (x, y) = n < room ? (side + 19 + n, top + .5) : (end - (more.Count - n - .5) * step, row);
            if (IsKey(more[n])) form.Keys.Add(new(new[] { KeyboardPlan.Clean(d.LedNames[more[n]]) }, x - .5, y - .5, 1, 1));
            else form.Lights.Add((more[n], x, y, step * .6));
        }
        if (!slim)
        {
            if (knob) form.Trays.Add((side - .14, top - .14, 15.28, 1.6));
            if (bandKeys > 0) form.Trays.Add((end - band * step - .14, row - .64, bandKeys * step + .28, top - row + .9));
            form.Trays.Add((side - .14, top - .14 + (knob ? 1.2 : 0), pw + .28, ph + .28 - (knob ? 1.2 : 0)));
        }
        if (laptop) form.Parts.Add(("genel-dokunmatik", side + pw * .46 - Mm(59), top + ph + Mm(12), Mm(118), Mm(72)));
        if (strip) form.Parts.Add(("genel-medya", right - Mm(72), Mm(9.4), Mm(54.8), Mm(9.6)));
        if (media) form.Parts.Add(("genel-teker", right - Mm(12.8), Mm(6), Mm(12.8), Mm(16)));
        if (screen) form.Parts.Add(("genel-ekran", right - Mm(116), Mm(7.2), Mm(38), Mm(14)));
        if (knob) form.Parts.Add(("genel-dugme", side + 15.63 - Mm(11), top + .54 - Mm(11), Mm(22), Mm(22)));
        if (hand) form.Parts.Add(("genel-teker", side + 4.5 - Mm(6.4), top + 3.5 - Mm(8), Mm(12.8), Mm(16)));
        return form;
    }

    static List<KeySlot>? Plan(IReadOnlyList<string> leds)
    {
        var keys = leds.Where(n => n.StartsWith("Key: ", StringComparison.OrdinalIgnoreCase)).Select(KeyboardPlan.Clean).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var small = keys.Count is >= 12 and < 40 && keys.Contains("Number Pad 5") ? Numpad() : keys.Count >= 40 && !keys.Contains("F5") && keys.Contains("Up Arrow") ? Compact65(KeyboardPlan.IsIso(keys)) : null;
        return small != null && small.Count(s => s.Names.Any(keys.Contains)) >= keys.Count * .8 ? small : KeyboardPlan.For(leds);
    }

    static List<KeySlot> BySize(RgbDevice d)
    {
        bool iso = KeyboardPlan.WindowsLayoutIsIso();
        bool Named(string words) => GenericForms.Is(d.Name, words);
        return Named(LeftHand) ? KeyboardPlan.Build(Enumerable.Range(0, 4).Select(r => new KeyboardPlan.Row(0, r, Enumerable.Repeat((object)"", r < 3 ? 5 : 4).ToArray())))
            : d.Type == DeviceType.Keypad || Named("numpad|keypad") ? Numpad()
            : Named(@"\b60\b|60%|mini(?!.*(tkl|65))|\bpoker") ? KeyboardPlan.Compact60(iso)
            : Named(@"\b6[58]\b|65%|\bsf\b") ? Compact65(iso)
            : Named(@"\b(75|84)\b|75%|azoth|gmmk pro|air75") ? KeyboardPlan.Compact75(iso)
            : KeyboardPlan.Full(iso, numpad: !Named(@"tkl|tenkeyless|compact|\b8[78]\b|k63"));
    }

    static List<KeySlot> Numpad() => KeyboardPlan.Build(new KeyboardPlan.Row[]
    {
        new(0, 0, new object[] { "Num Lock", "Number Pad /", "Number Pad *", "Number Pad -" }), new(0, 1, new object[] { "Number Pad 7", "Number Pad 8", "Number Pad 9", "Number Pad +:1:2" }),
        new(0, 2, new object[] { "Number Pad 4", "Number Pad 5", "Number Pad 6" }), new(0, 3, new object[] { "Number Pad 1", "Number Pad 2", "Number Pad 3", "Number Pad Enter:1:2" }), new(0, 4, new object[] { "Number Pad 0:2", "Number Pad ." }),
    });

    // %60'ın sağına bir sütun ve ok tuşları
    static List<KeySlot> Compact65(bool iso)
    {
        var plan = KeyboardPlan.Compact60(iso).Where(k => k.Y < 3.5 || k.X < 9.5).Select(k => k.Names[0] == "Right Shift" ? k with { W = 1.75 } : k).ToList();
        plan.AddRange(KeyboardPlan.Build(new KeyboardPlan.Row[]
        {
            new(15, 0, new object[] { "Delete|Home|Insert" }), new(15, 1, new object[] { "Page Up|Home" }), new(15, 2, new object[] { "Page Down|End" }), new(14, 3, new object[] { "Up Arrow", "End|Page Down|Insert" }),
            new(10, 4, new object[] { "Right Alt", "Fn|Right Fn|Right Windows|Menu", "Right Control", "Left Arrow", "Down Arrow", "Right Arrow" }),
        }));
        return plan;
    }
}
