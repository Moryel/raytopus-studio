using RaytopusStudio.Core;
using RaytopusStudio.Core.Cooling;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Peripherals;

// her ayarı bir adım değiştirir, geri okur, eskisine döndürür; Raytopus kapalıyken
static class AyarDenemesi
{
    // bir ayar geri dönmezse durulur
    public static bool Run(string device, Func<IReadOnlyList<DeviceOption>> read, Func<string, int[], string?> set, Action<string> say, Func<DeviceOption, string>? observe = null)
    {
        var every = read();
        if (every.Count > 0 && every.All(o => o.Locked != null)) { say($"{device} · denenmedi: {every[0].Locked}"); return false; }
        var start = every.Where(o => o.Locked == null && o.Kind != OptionKind.Action).ToList();
        int tried = 0, accepted = 0;
        int[]? Now(string id) => read().FirstOrDefault(x => x.Id == id)?.Value.ToArray();
        string? Try(string id, int[] v) { try { return set(id, v); } catch (Exception ex) { return ex.Message; } }
        foreach (var o in start)
        {
            int[] old = o.Value.ToArray();
            foreach (int[] value in Others(o))
            {
                string? error = Try(o.Id, value);
                tried++;
                if (error == null) accepted++;
                string seen = error == null ? observe?.Invoke(o) ?? "" : "";
                bool back = false;
                for (int i = 0; i < 4 && !back; i++)
                {
                    if (i > 0) Thread.Sleep(250);
                    back = Now(o.Id)?.SequenceEqual(old) == true || Try(o.Id, old) == null && Now(o.Id)?.SequenceEqual(old) == true;
                }
                say($"{device} · {o.Name}: {o.Format(old)} → {o.Format(value)} · {error ?? "yazıldı, geri okundu"}{(seen.Length > 0 ? " · " + seen : "")} · {(back ? "eski değerinde" : "ESKİ DEĞERİNE DÖNMEDİ")}");
                if (!back) return false;
            }
        }
        // bir ayar başkasını da değiştirebilir (kademe ve DPI)
        var moved = start.Where(o => Now(o.Id)?.SequenceEqual(o.Value) != true).Select(o => o.Name).ToList();
        say($"{device} · kabul edilen {accepted}/{tried} · {(moved.Count == 0 ? "bütün ayarlar başlangıçtaki değerinde" : "başlangıçtan farklı kalan: " + string.Join(", ", moved))}");
        return moved.Count == 0;
    }

    static IEnumerable<int[]> Others(DeviceOption o)
    {
        int Next(int x) => x - o.Step >= o.Min ? x - o.Step : x + o.Step; // sınırlar yükseltilerek denenmez
        int[] v = o.Value.ToArray();
        switch (o.Kind)
        {
            case OptionKind.Choice: return o.Choices.Where(c => c.Value != o.First).Select(c => new[] { c.Value });
            case OptionKind.Switch: return new[] { new[] { 1 - o.First } };
            case OptionKind.Number: return new[] { new[] { Next(o.First) } };
            case OptionKind.Stages: v[1] = v[2] = Next(v[1]); return new[] { v };
            default: return Array.Empty<int[]>();
        }
    }

    public static async Task<int> Real(string which)
    {
        string? name = which switch { "fare" => "Basilisk", "klavye" => "Cynosa", "mx" => "MX Master", "kart" => "", _ => null };
        if (name == null) { Console.WriteLine("Hangi cihaz: fare, klavye, mx ya da kart"); return 1; }
        if (System.Diagnostics.Process.GetProcessesByName("RaytopusStudio").Length > 0) { Console.WriteLine("Önce Raytopus'u kapat (RaytopusStudio.exe --quit): ikisi aynı cihaza yazmasın"); return 1; }
        if (which == "kart")
        {
            var nv = new NvidiaCooling(new CoolingSwitch(on: true)); // Raytopus'un kendi anahtarına dokunmaz
            if (nv.Poll().FirstOrDefault() is not { } card) { Console.WriteLine("Ekran kartı okunamadı: " + nv.Status); return 1; }
            string Fans() => string.Join(", ", nv.Poll().First().Channels.Select(c => $"{c.Rpm:0} RPM %{c.Duty:0}"));
            try
            {
                return Run(card.Name, () => nv.Options(card.Name), (id, v) => nv.Set(card.Name, id, v), Console.WriteLine, o =>
                {
                    for (int i = 0; i < (o.Id == "fan.mode" ? 6 : 1); i++) { Thread.Sleep(1000); nv.Poll(); } // fan devri birkaç saniyede oturuyor
                    return Fans();
                }) ? 0 : 1;
            }
            finally { nv.Control(card.Name)?.Release(); } // ne olursa olsun fan karta döner
        }
        using var ps = new PeripheralService(UsbScanner.Scan, () => Array.Empty<RgbDevice>(), _ => null);
        ps.Start();
        await Bekle.UntilAsync(() => ps.Devices.Count > 0, 20000);
        if (ps.Devices.FirstOrDefault(d => d.Name.Contains(name, StringComparison.OrdinalIgnoreCase)) is not { } p) { Console.WriteLine("Cihaz bulunamadı"); return 1; }
        if (!p.Online) { Console.WriteLine($"{p.Name} uykuda ya da kapalı; denenmedi"); return 1; }
        return Run(p.Name, () => ps.Devices.First(d => d.Key == p.Key).Options, (id, v) => ps.Set(p.Key, id, v), Console.WriteLine, _ => { Thread.Sleep(400); return ""; }) ? 0 : 1;
    }
}
