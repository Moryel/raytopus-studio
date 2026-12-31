using System.Globalization;

namespace RaytopusStudio.Core.Maps;

// 1 = 19,05 mm; IsoEnter üstte 1,5, altta 1,25 birim
public readonly record struct KeySlot(string[] Names, double X, double Y, double W, double H, bool IsoEnter = false)
{
    public double Cx => X + W / 2;
    public double Cy => Y + H / 2;
}

// "Ad:2" iki birim geniş, "Ad:1:2" iki satır yüksek, "Enter:iso" ters L Enter, sayı boşluk, "A|B" bunlardan biri
public static class KeyboardPlan
{
    public readonly record struct Row(double X, double Y, IReadOnlyList<object> Keys);

    public static List<KeySlot> Build(IEnumerable<Row> rows)
    {
        var list = new List<KeySlot>();
        foreach (var row in rows)
        {
            double x = row.X;
            foreach (var k in row.Keys)
            {
                if (k is not string s) { x += Convert.ToDouble(k, CultureInfo.InvariantCulture); continue; }
                var parts = s.Split(':');
                var names = parts[0].Split('|');
                if (parts.Length > 1 && parts[1] == "iso")
                {
                    list.Add(new KeySlot(names, x, row.Y, 1.5, 2, IsoEnter: true));
                    x += 1.5;
                    continue;
                }
                double Part(int i) => parts.Length <= i ? 1
                    : double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v is > 0 and <= 20 ? v
                    : throw new FormatException($"could not read the key width: {s}");
                double w = Part(1);
                list.Add(new KeySlot(names, x, row.Y, w, Part(2)));
                x += w;
            }
        }
        return list;
    }

    static object[] Keys(params object[] k) => k;
    static IEnumerable<object> Letters(string s) => s.Select(c => (object)c.ToString());
    static IEnumerable<object> F(int from, int to) => Enumerable.Range(from, to - from + 1).Select(i => (object)$"F{i}");

    static IEnumerable<Row> MainBlock(double y, bool iso, string first, object[] r1, object[] r2, object[] r3, object[] r4, object[] r5) => new[]
    {
        new Row(0, y, Keys(first).Concat(Letters("1234567890-=")).Append("Backspace:2").Concat(r1).ToArray()),
        new Row(0, y + 1, Keys("Tab:1.5").Concat(Letters("QWERTYUIOP[]")).Append(iso ? "Enter|Enter (ISO):iso" : "\\ (ANSI):1.5").Concat(r2).ToArray()),
        new Row(0, y + 2, Keys("Caps Lock:1.75").Concat(Letters("ASDFGHJKL;'")).Concat(iso ? Keys("# (ISO)|#", 1.25) : Keys("Enter:2.25")).Concat(r3).ToArray()),
        new Row(0, y + 3, (iso ? Keys("Left Shift:1.25", "\\ (ISO)") : Keys("Left Shift:2.25")).Concat(Letters("ZXCVBNM,./")).Concat(r4).ToArray()),
        new Row(0, y + 4, Keys("Left Control:1.25", "Left Windows:1.25", "Left Alt:1.25", "Space:6.25").Concat(r5).ToArray()),
    };

    // numpad yoksa 87 / 88 tuş
    public static List<KeySlot> Full(bool iso, bool numpad = true)
    {
        object[] Pad(params object[] k) => numpad ? new object[] { .25 }.Concat(k).ToArray() : Array.Empty<object>();
        var top = new Row(0, 0, Keys("Escape", 1d).Concat(F(1, 4)).Append(.5).Concat(F(5, 8)).Append(.5).Concat(F(9, 12))
            .Concat(Keys(.25, "Print Screen", "Scroll Lock", "Pause/Break")).ToArray());
        return Build(MainBlock(1.25, iso, "`",
            Keys(.25, "Insert", "Home", "Page Up").Concat(Pad("Num Lock", "Number Pad /", "Number Pad *", "Number Pad -")).ToArray(),
            Keys(.25, "Delete", "End", "Page Down").Concat(Pad("Number Pad 7", "Number Pad 8", "Number Pad 9", "Number Pad +:1:2")).ToArray(),
            Keys(3.25).Concat(Pad("Number Pad 4", "Number Pad 5", "Number Pad 6")).ToArray(),
            Keys("Right Shift:2.75", 1.25, "Up Arrow", 1d).Concat(Pad("Number Pad 1", "Number Pad 2", "Number Pad 3", "Number Pad Enter:1:2")).ToArray(),
            Keys("Right Alt:1.25", "Right Windows|Right Fn|Fn:1.25", "Menu:1.25", "Right Control:1.25", .25, "Left Arrow", "Down Arrow", "Right Arrow")
                .Concat(Pad("Number Pad 0:2", "Number Pad .")).ToArray()).Prepend(top));
    }

    public static List<KeySlot> Compact75(bool iso)
    {
        var top = new Row(0, 0, Keys("Escape", .25).Concat(F(1, 4)).Append(.25).Concat(F(5, 8)).Append(.25).Concat(F(9, 12)).Concat(Keys(.25, "Delete|Print Screen|Insert")).ToArray());
        return Build(MainBlock(1.2, iso, "`", Keys(.25, "Home|Delete"), Keys(.25, "Page Up"), Keys(.25, "Page Down"), Keys("Right Shift:1.75"),
                Keys("Right Alt", "Fn|Right Fn|Right Windows|Menu", "Right Control"))
            .Prepend(top).Append(new Row(14.25, 4.4, Keys("Up Arrow"))).Append(new Row(13.25, 5.4, Keys("Left Arrow", "Down Arrow", "Right Arrow"))));
    }

    public static List<KeySlot> Compact60(bool iso) => Build(MainBlock(0, iso, "Escape|`", Keys(), Keys(), Keys(), Keys("Right Shift:2.75"),
        Keys("Right Alt:1.25", "Right Windows|Menu:1.25", "Menu|Fn|Right Fn:1.25", "Right Control:1.25")));

    // yalnızca bir düzende bulunan tuşlar
    public static readonly HashSet<string> LayoutOnly = new(StringComparer.OrdinalIgnoreCase) { "\\ (ANSI)", "# (ISO)", "#", "\\ (ISO)", "Enter (ISO)" };

    public static string Clean(string led) => led.StartsWith("Key: ", StringComparison.OrdinalIgnoreCase) ? led[5..] : led;

    // LED adları iki düzeni de sayıyorsa Windows'un düzenine bakılır
    public static bool IsIso(IReadOnlyCollection<string> keys)
    {
        bool iso = keys.Contains("# (ISO)") || keys.Contains("#") || keys.Contains("\\ (ISO)"), ansi = keys.Contains("\\ (ANSI)");
        return iso == ansi ? WindowsLayoutIsIso() : iso;
    }

    [System.Runtime.InteropServices.DllImport("user32")] static extern IntPtr GetKeyboardLayout(uint thread);

    public static bool WindowsLayoutIsIso()
    {
        int lang = (int)((long)GetKeyboardLayout(0) & 0xFFFF), primary = lang & 0x3FF;
        // İngilizce (İngiltere ve İrlanda hariç), Çince, Japonca, Korece, Tayca, Vietnamca, Hintçe
        return primary is 0x04 or 0x11 or 0x12 or 0x1E or 0x2A or 0x39 ? false : primary != 0x09 || lang is 0x0809 or 0x1809;
    }

    // null: tanınan bir klavye değil
    public static List<KeySlot>? For(IReadOnlyList<string> ledNames)
    {
        var keys = ledNames.Where(n => n.StartsWith("Key: ", StringComparison.OrdinalIgnoreCase)).Select(Clean).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keys.Count < 40) return null;
        bool iso = IsIso(keys);
        var plan = keys.Contains("Number Pad 5") ? Full(iso)
            : keys.Contains("Insert") && keys.Contains("End") && keys.Contains("F5") ? Full(iso, numpad: false)
            : keys.Contains("F5") ? Compact75(iso) : Compact60(iso);
        int found = plan.Count(s => s.Names.Any(keys.Contains));
        return found >= keys.Count * .8 ? plan : null;
    }

    // -1: planda yeri yok
    public static int[] Match(IReadOnlyList<KeySlot> plan, IReadOnlyList<string> ledNames, int leds, IReadOnlyList<(double X, double Y)>? points)
    {
        // bir tuş birden çok yerde olabilir (%75'te Delete), herkese yer kalacak şekilde dağıtılır
        var places = plan.SelectMany((p, s) => p.Names.Select((n, rank) => (Name: n, Rank: rank, Slot: s)))
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (Main: g.Any(p => p.Rank == 0), Slots: g.OrderBy(p => p.Rank).Select(p => p.Slot).ToArray()), StringComparer.OrdinalIgnoreCase);
        var wants = new int[leds][];
        var owner = new int[plan.Count];
        Array.Fill(owner, -1);
        bool Give(int led, bool[] seen)
        {
            foreach (int s in wants[led])
            {
                if (seen[s]) continue;
                seen[s] = true;
                if (owner[s] < 0 || Give(owner[s], seen)) { owner[s] = led; return true; }
            }
            return false;
        }
        var named = new List<(int Led, bool Main)>();
        for (int i = 0; i < leds; i++)
            if (i < ledNames.Count && ledNames[i].Length > 0 && places.TryGetValue(Clean(ledNames[i]), out var at)) { wants[i] = at.Slots; named.Add((i, at.Main)); }
        foreach (var (led, _) in named.OrderBy(x => x.Main ? 0 : 1)) Give(led, new bool[plan.Count]);

        var slot = new int[leds];
        Array.Fill(slot, -1);
        for (int s = 0; s < plan.Count; s++) if (owner[s] >= 0) slot[owner[s]] = s;
        var used = owner.Select(o => o >= 0).ToArray();
        int hits = slot.Count(s => s >= 0);
        if (points == null || hits < 10) return slot;

        double dx = 0, dy = 0;
        for (int i = 0; i < leds; i++) if (slot[i] >= 0) { dx += plan[slot[i]].Cx - points[i].X; dy += plan[slot[i]].Cy - points[i].Y; }
        dx /= hits; dy /= hits;
        for (int i = 0; i < leds; i++)
        {
            if (slot[i] >= 0 || (i < ledNames.Count && ledNames[i].Length > 0)) continue;
            int best = -1; double bd = .8;
            for (int s = 0; s < plan.Count; s++)
            {
                if (used[s]) continue;
                double ex = plan[s].Cx - points[i].X - dx, ey = plan[s].Cy - points[i].Y - dy, d = Math.Sqrt(ex * ex + ey * ey);
                if (d < bd) { bd = d; best = s; }
            }
            if (best >= 0) { slot[i] = best; used[best] = true; }
        }
        return slot;
    }
}
