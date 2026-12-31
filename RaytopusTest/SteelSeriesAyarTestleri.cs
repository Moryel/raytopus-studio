using RaytopusStudio.Core;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Native;
using RaytopusStudio.Core.Peripherals;

static class SteelSeriesAyarTestleri
{
    const string Key = "steel|1038:1836";

    static string Hex(byte[] b, int n) => Convert.ToHexString(b, 0, n);

    // beklenenler rivalcfg'nin testlerinden
    static SahteRapor Awake(SteelSeriesModel m) => new() { Answer = b => m.Settings!.Battery != 0 && b[0] == m.Settings.Battery ? [new byte[] { b[0], 15 }] : [] };

    static void Packets(Action<bool, string> Check)
    {
        (ushort Pid, string Id, int[] Value, string Expected)[] known =
        [
            (0x1850, "stages", [1, 200, 200, 400, 400, 800, 800, 1600, 1600], "2D040002040912"), (0x183C, "stages", [1, 18000, 18000], "2D0100D6"), (0x1850, "polling", [1000], "2B01"),
            (0x183A, "stages", [2, 200, 200, 400, 400], "2D02010204"), (0x183A, "polling", [125], "2B03"), (0x183A, "polling", [1000], "2B00"),
            (0x1838, "stages", [1, 200, 200, 400, 400, 800, 800, 1600, 1600, 18000, 18000], "6D050002040912D6"), (0x1838, "polling", [250], "6B02"),
            (0x184C, "stages", [1, 200, 200, 400, 400, 800, 800, 1600, 1600], "0B00040104081224"), (0x184C, "polling", [250], "040003"),
            (0x1702, "dpi1", [250], "030108"), (0x1702, "dpi2", [4000], "030201"), (0x1702, "polling", [125], "040004"),
            (0x1729, "dpi1", [4000], "03015C"), (0x1729, "dpi2", [7200], "0302A7"),
            (0x1710, "dpi1", [1000], "030114"), (0x1710, "dpi2", [6500], "030282"), (0x1710, "polling", [500], "040002"),
            (0x1720, "dpi1", [1000], "530001090042"), (0x1722, "dpi2", [12000], "530002770042"), (0x1720, "polling", [1000], "540001"),
            (0x1700, "dpi1", [200], "030001010042"), (0x1700, "polling", [500], "040002"),
            (0x1832, "stages", [1, 200, 200, 400, 400, 800, 800, 18000, 18000], "55000F010400080010006801"), (0x1832, "polling", [500], "540002"),
        ];
        var wrong = new List<string>();
        foreach (var (pid, id, value, expected) in known)
        {
            var port = Awake(SteelSeriesModel.Find(pid)!);
            var s = new SteelSeriesSettings(SteelSeriesModel.Find(pid)!, port, 64);
            var o = s.Read().First(o => o.Id == id);
            string got = o.Validate(value) ?? s.Write(o, value) ?? Hex(port.Sent[^1], 64);
            if (got != expected.PadRight(128, '0')) wrong.Add($"{pid:X4} {id}: {got[..Math.Min(24, got.Length)]}");
        }
        Check(wrong.Count == 0, $"SteelSeries: {known.Length} paket kaynağın örnekleriyle aynı " + string.Join(", ", wrong));

        var mice = SteelSeriesModel.All.Where(m => m.Settings != null).ToList();
        var odd = mice.Where(m =>
        {
            var port = Awake(m);
            var s = new SteelSeriesSettings(m, port, 64);
            var x = m.Settings!.Sensor;
            bool ok = x.Values.Length == x.Codes.Length && x.Values.Zip(x.Values.Skip(1)).All(v => v.First < v.Second) && s.Read().All(o => o.Unknown && o.Validate(o.Value) == null);
            foreach (var o in s.Read()) ok &= s.Write(o, o.Value) == null;
            return !ok || port.Sent.Any(b => b[0] is 0x06 or 0x09 or 0x11 or 0x51 or 0x59);
        }).Select(m => m.Name).ToList();
        Check(mice.Count == 37 && mice.All(m => m.Type == DeviceType.Mouse) && odd.Count == 0, $"SteelSeries: {mice.Count} farenin ayar tablosu tutarlı, kaydet komutu gönderilmiyor " + string.Join(", ", odd));
    }

    public static async Task Run(Action<bool, string> Check)
    {
        var model = SteelSeriesModel.Find(0x1836)!;
        var sensor = model.Settings!.Sensor;
        Check(sensor is { Min: 200, Max: 8500, Step: 100 } && sensor.Codes.Length == 84 && sensor.Codes.Zip(sensor.Codes.Skip(1)).All(c => c.First < c.Second)
              && sensor.Code(400) == 0x08 && sensor.Code(1600) == 0x24 && sensor.Code(8500) == 0xC5, "Aerox 3: DPI tablosu eksiksiz ve artan");

        var port = new SahteRapor();
        var s = new SteelSeriesSettings(model, port, 64);
        DeviceOption Of(string id) => s.Read().First(o => o.Id == id);
        Check(s.Read().All(o => o is { Blind: true, Unknown: true, Stored: false } && o.Validate(o.Value) == null) && port.Sent.Count == 0, "Aerox 3: okurken fareye bir şey gönderilmiyor, değer bilinmiyor diye gösteriliyor");
        // rivalcfg'nin kendi testlerindeki paketler
        s.Write(Of("stages"), [1, 200, 200, 400, 400, 800, 800, 1600, 1600]);
        s.Write(Of("stages"), [1, 200, 200]);
        foreach (int hz in new[] { 125, 250, 500, 1000 }) s.Write(Of("polling"), [hz]);
        var sent = port.Take();
        Check(string.Join(" ", sent.Take(2).Select(b => Hex(b, 7))) == "2D040104081224 2D010104000000" && string.Join(" ", sent.Skip(2).Select(b => Hex(b, 3))) == "2B0400 2B0300 2B0200 2B0100",
            "Aerox 3: DPI ve yoklama hızı paketleri kaynağın örnekleriyle aynı");
        s.Write(Of("stages"), [2, 800, 800, 1600, 1600]);
        Check(Hex(port.Take()[0], 5) == "2D02021224" && Of("stages") is { Unknown: false, First: 2 } && Of("polling").First == 1000, "Aerox 3: etkin kademe gidiyor, son gönderilen gösteriliyor");
        bool bad = new int[][] { [1, 100, 100], [1, 8600, 8600], [1, 850, 850], [3, 800, 800], [1, 800, 800, 900, 900, 1000, 1000, 1100, 1100, 1200, 1200, 1300, 1300] }.All(v => Of("stages").Validate(v) != null);
        Check(bad && Of("polling").Validate([2000]) != null && s.Write(Of("stages"), [1, 800, 900]) != null && port.Sent.Count == 0, "Aerox 3: sınır dışı değer fareye gitmiyor");

        Packets(Check);

        var air = SteelSeriesModel.Find(0x1838)!;
        var sleeping = new SahteRapor();
        var mouse = new SteelSeriesSettings(air, sleeping, 64);
        bool refused = mouse.Battery() == null && mouse.Write(mouse.Read()[0], [1, 800, 800]) != null && sleeping.Sent.All(b => b[0] == 0xD2) && mouse.Read().All(o => o.Unknown);
        byte level = 0;
        var port2 = new SahteRapor { Answer = b => b[0] == 0xD2 ? [new byte[] { 0x61, 9 }, new byte[] { 0xD2, level }] : [] };
        var awake = new SteelSeriesSettings(air, port2, 64);
        bool Reads(byte raw, (int, bool)? expected) { level = raw; return awake.Battery() == expected; }
        Check(refused && Reads(21, (100, false)) && Reads(0x80 | 11, (50, true)) && Reads(1, (0, false)) && Reads(0, null) && Reads(60, null), "Kablosuz Aerox: pili okunuyor, uyuyan fareye ayar yazılmıyor");

        var usb = new List<UsbDeviceInfo> { new("1038", "1836", "SteelSeries", "SteelSeries Aerox 3", "x"), new("1038", "1890", "SteelSeries", "SteelSeries Aerox 3 Wireless Gen 2", "y") };
        var ports = new List<SahteRapor>();
        bool gg = false;
        var saved = new List<string>();
        SahteRapor Last() { lock (ports) return ports[^1]; }
        int Opened() { lock (ports) return ports.Count; }
        PeripheralService Make(bool readOnly = false) => new(() => usb.ToList(), () => Array.Empty<RgbDevice>(), _ => null)
        {
            ReadOnly = readOnly, OpenRazer = (_, _) => null, OpenLogitech = _ => null, Taken = _ => gg,
            OpenSteelSeries = m => { var p = new SahteRapor(); lock (ports) ports.Add(p); return new SteelSeriesSettings(m, p, 64); },
        };
        using (var ps = Make())
        {
            ps.Changed += (key, id, v) => { lock (saved) saved.Add($"{key} {id}={string.Join(",", v)}"); };
            ps.Start();
            PeripheralInfo? Mouse() => ps.Devices.FirstOrDefault(d => d.Key == Key);
            Check(await Bekle.UntilAsync(() => Mouse() != null, 5000) && ps.Devices.Count == 1 && Mouse() is { Dpi: null, PollingRate: null, Note: not null } && Last().Sent.Count == 0,
                "Hizmet: Aerox 3 listede, kendiliğinden bir şey yazılmıyor, ayarı bilinmeyen fareye karışılmıyor");
            // sayfada önerilen değerle aynı olsa da bilinmediği için gönderilir
            Check(ps.Set(Key, "polling", 1000) == null && ps.Set(Key, "stages", 1, 800, 800) == null && Last().Take().Count == 2 && Mouse()!.PollingRate == null
                  && string.Join("|", saved) == Key + " polling=1000|" + Key + " stages=1,800,800", "Hizmet: seçilen değerler gönderiliyor ve saklanıyor");

            async Task<bool> Again(Action change, int opened) { change(); return await Bekle.UntilAsync(() => Opened() == opened && Last().Sent.Count == 2, 5000); }
            var both = usb;
            usb = new();
            ps.Refresh();
            await Bekle.UntilAsync(() => ps.Devices.Count == 0, 5000);
            Check(Last().Disposed && await Again(() => { usb = both; ps.Refresh(); }, 2), "Hizmet: fare yeniden takılınca değerler yeniden gönderiliyor");
            Check(await Again(ps.AfterSleep, 3), "Hizmet: bilgisayar uykudan dönünce değerler yeniden gönderiliyor");

            Last().Broken = true;
            Check(ps.Set(Key, "polling", 500) != null && await Again(() => { }, 4), "Hizmet: yazma hata verince kullanıcıya söyleniyor, kanal yeniden açılıyor");

            gg = true;
            ps.Refresh();
            Check(await Bekle.UntilAsync(() => Mouse()?.Options.All(o => o.Locked != null) == true, 5000), "Hizmet: SteelSeries GG açıkken ayarlar kilitli");
            Last().Take();
            Check(ps.Set(Key, "polling", 500) != null && Last().Sent.Count == 0, "Hizmet: GG açıkken fareye yazılmıyor");
            gg = false;
            ps.Refresh();
            Check(await Bekle.UntilAsync(() => Last().Sent.Count == 2, 5000), "Hizmet: GG kapanınca saklanan değerler geri yazılıyor");
        }
        using (var ps = Make(readOnly: true))
        {
            ps.LoadWanted(new Dictionary<string, Dictionary<string, int[]>> { [Key] = new() { ["polling"] = [500] } });
            ps.Start();
            await Bekle.UntilAsync(() => ps.Devices.Count == 1, 5000);
            Check(ps.Set(Key, "polling", 500) != null && Last().Sent.Count == 0, "Hizmet: deneme çalıştırması SteelSeries fareye yazmıyor");
        }
    }
}
