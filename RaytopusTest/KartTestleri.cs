using System.IO;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Lighting;
using RaytopusStudio.Core.Native;

// sahte ekran kartı: gelen yazmaları tutar, yazılan yazmacı geri okutur
sealed class SahteKart : ICardBus
{
    public readonly List<(byte At, int Register, byte[] Data)> Writes = new();
    public readonly Dictionary<(byte At, int Register), byte[]> Answers = new();
    public byte[]? Zones;
    public bool Refuses;
    public int Waited;

    public void Write(byte address, int register, ReadOnlySpan<byte> data)
    {
        if (Refuses) throw new IOException("reddetti");
        Writes.Add((address, register, data.ToArray()));
        if (register >= 0 && data.Length == 1) Answers[(address, register)] = data.ToArray();
    }

    readonly Dictionary<byte, int> _at = new();
    public byte[] Read(byte address, int register, int count)
    {
        if (Refuses) throw new IOException("reddetti");
        var all = Answers.GetValueOrDefault((address, register)) ?? [];
        // yazmaçsız okuma kaldığı yerden sürer
        int from = register < 0 && count == 1 ? _at.GetValueOrDefault(address) : 0;
        if (register < 0 && count == 1) _at[address] = from + 1;
        var back = new byte[count];
        all.Skip(from).Take(count).ToArray().CopyTo(back, 0);
        return back;
    }

    public byte[]? ReadZones() => (byte[]?)Zones?.Clone();
    public void WriteZones(byte[] zones) { if (Refuses) throw new IOException("reddetti"); Zones = (byte[])zones.Clone(); }
    public void Wait(int ms) => Waited += ms;

    public string Text => string.Join(" ", Writes.Select(w => (w.Register < 0 ? "" : $"{w.Register:X2}:") + Convert.ToHexString(w.Data).TrimEnd('0').PadRight(2, '0')));
}

static class KartTestleri
{
    static readonly Rgb A = new(0x11, 0x22, 0x33), B = new(0x44, 0x55, 0x66);

    static SahteKart Card(CardWay way)
    {
        var k = new SahteKart();
        byte at = way.Address;
        void Says(int register, params byte[] data) => k.Answers[(at, register)] = data;
        switch (way.Family)
        {
            case CardFamily.Aura: Says(0x20, 0x15); Says(0x21, 0x89); break;
            case CardFamily.Palit: for (int i = 0; i < 5; i++) Says(7 + i, (byte)"PALIT"[i]); break;
            case CardFamily.PalitTwo: Says(0, 0); Says(0xE0, 3); break;
            case CardFamily.Galax: Says(0, 0x27); Says(1, 0x10); break;
            case CardFamily.GalaxTwo: Says(0, at == 0x51 ? (byte)0x80 : (byte)1); Says(1, 8); break;
            case CardFamily.Colorful or CardFamily.ColorfulTwo: Says(-1, 0xAA, 0xEF, 0x81); break;
            case CardFamily.Fusion: Says(-1, 0xAB, 0x12, 0, 0); break;
            case CardFamily.FusionTwo: Says(-1, 0xAB, 0x11, 0x52, 0x03); break;
            case CardFamily.EvgaAmpere: Says(0xB1, 5, 0, 0, 0, 1, 2); Says(0xC0, 9, 1, 1, 1, 1, 3, 0, 12, 0, 1); break;
            case CardFamily.Nvidia or CardFamily.NvidiaRgb:
                k.Zones = CardZones.Empty();
                k.Zones[8] = 3;
                (k.Zones[76], k.Zones[276], k.Zones[476]) = (1, 3, 4);
                (k.Zones[84], k.Zones[87]) = (9, 40);
                break;
            case >= CardFamily.FusionSingle and <= CardFamily.FusionIce: Says(-1, 1, 1, 1, 0x10); break;
        }
        return k;
    }

    static CardModel Model(CardFamily f) => CardModel.All.First(m => m.Ways[0].Family == f);

    // iki kare: ilki tam, ikincide yalnızca ilk LED değişir
    static (string First, string Second, SahteKart Card, CardLayout Layout) Run(CardFamily f)
    {
        var m = Model(f);
        var k = Card(m.Ways[0]);
        var l = CardLight.Probe(k, m)!;
        k.Writes.Clear();
        using var drv = CardLight.Open(k, m, l);
        var frame = Enumerable.Repeat(A, l.LedCount).ToArray();
        drv.Begin();
        drv.Send(frame, full: true);
        string first = k.Text;
        k.Writes.Clear();
        frame[0] = B;
        drv.Send(frame, full: false);
        return (first, k.Text, k, l);
    }

    public static void Run(Action<bool, string> Check)
    {
        var all = CardModel.All;
        Check(all.Length > 600 && all.All(m => m.UsbId.StartsWith("10DE:") && m.UsbId.Length == 19 && m.Name.Length > 0 && m.Ways.Length > 0)
              && all.All(m => m.Ways.All(w => w.Family is CardFamily.Nvidia or CardFamily.NvidiaRgb ? w.Address == 0 : w.Address is >= 8 and < 0x78)), $"Ekran kartı: {all.Length} kartın kimliği ve adresi geçerli");
        Check(!all.Any(m => m.UsbId.Contains(":19DA:") || m.Name.StartsWith("Zotac", StringComparison.OrdinalIgnoreCase)) && Enum.GetValues<CardFamily>().All(f => all.Any(m => m.Ways.Any(w => w.Family == f))),
            "Ekran kartı: rengini kendisi kaydeden Zotac listede yok, tanımlı her komut ailesinin kartı var");
        Check(NvidiaCards.PciId(0x278210DE, 0x51321462) == "10DE:2782:1462:5132", "Ekran kartı: sürücünün verdiği sayılar PCI kimliğine çevriliyor");

        var expected = new Dictionary<CardFamily, (string First, string Second)>
        {
            [CardFamily.Msi] = ("26:00 30:11 31:22 32:33 36:64 22:13", "26:00 30:44 31:55 32:66"),
            [CardFamily.MsiTwo] = ("2E:00 22:1C 30:11 31:22 32:33 36:64 22:13", "2E:00 22:1C 30:44 31:55 32:66 36:64 22:13"),
            [CardFamily.MsiLed] = (string.Join(" ", Enumerable.Repeat("2D:00 46:01 22:1C 29:0000FF 27:0000FF 28:0000FF 36:14 38:04 22:08", 2)) + " 2E:01 49:" + string.Concat(Enumerable.Repeat("33221100", 34)), "49:66554400" + string.Concat(Enumerable.Repeat("33221100", 33))),
            [CardFamily.Aura] = ("04:11 05:22 06:33 07:01", "04:44 05:55 06:66"),
            [CardFamily.Palit] = ("03:11 04:22 05:33 06:FF", "03:44 04:55 05:66 06:FF"),
            [CardFamily.PalitTwo] = ("E0:00 60:01 6C:11 6D:22 6E:33 6F:FF", "6C:44 6D:55 6E:66"),
            [CardFamily.Galax] = ("02:11 03:22 04:33 05:00 06:01", "02:44 03:55 04:66"),
            [CardFamily.GalaxTwo] = ("02:11 03:22 04:33 27:00 30:01 2D:FF", "02:44 03:55 04:66"),
            [CardFamily.Pny] = ("02:06FF0000112233 02:06FF0100112233 02:06FF0200112233", "02:06FF0000445566"),
            [CardFamily.Colorful] = ("AAEF120301FF1122331403", "AAEF120301FF445566AD03"),
            [CardFamily.EvgaPascal] = ("09:11 0A:22 0B:33 0C:01", "09:44 0A:55 0B:66"),
            [CardFamily.EvgaTuring] = ("0E:E5 0E:E9 0E:F5 0E:F9 60:01 6C:11 6D:22 6E:33 6F:64 08:01 0E:F0 0E:E0".Replace("F0", "F").Replace("E0", "E"), "0E:E5 0E:E9 0E:F5 0E:F9 6C:44 6D:55 6E:66 6F:64 08:01 0E:F 0E:E"),
            [CardFamily.EvgaAmpere] = ("B2:04C6EBEA15 C1:04FF112233 C3:04FF112233 C0:0901FF01FFFFFFFFFF", "C1:04FF445566"),
            [CardFamily.FusionTwo] = ("88010263000 B001112233112233 880102630002 B001112233112233 880102630003 B101112233 880102630004 4011223304".Replace("88010263000 ", "880102630001 "), "B001445566112233"),
            [CardFamily.FusionSingle] = ("160100030A112233", "160100030A445566"),
        };
        var wrong = new List<string>();
        foreach (var (f, e) in expected)
        {
            var r = Run(f);
            if (r.First != e.First.Replace(":F ", ":F0 ").Replace(":E ", ":E0 ") && Trim(r.First) != Trim(e.First) || Trim(r.Second) != Trim(e.Second)) wrong.Add($"{f}: {r.First} | {r.Second}");
        }
        Check(wrong.Count == 0, $"Ekran kartı: {expected.Count} ailenin komutları beklenen baytlarla gidiyor, ikinci karede yalnızca değişen yazılıyor {string.Join(" ‖ ", wrong)}");

        // kalıcı kaydeden yazmaç ya da paket hiçbir ailede geçmez
        bool Saves(CardFamily f, (byte At, int Register, byte[] Data) w) => f switch
        {
            CardFamily.Msi or CardFamily.MsiTwo or CardFamily.MsiLed => w.Register == 0x3F,
            CardFamily.Aura => w.Register == 0x0E,
            CardFamily.GalaxTwo => w.Register == 0x40,
            CardFamily.EvgaPascal or CardFamily.EvgaTuring => w.Register is 0x1F or 0x23,
            CardFamily.EvgaAmpere => w.Register == 0x90,
            CardFamily.Fusion or CardFamily.FusionTwo => w.Data[0] == 0xAA,
            >= CardFamily.FusionSingle and <= CardFamily.FusionIce => w.Data[0] == 0x13,
            _ => false,
        };
        var saved = new List<string>();
        foreach (var f in Enum.GetValues<CardFamily>())
        {
            var m = all.First(x => x.Ways.Any(w => w.Family == f));
            var one = m with { Ways = [m.Ways.First(w => w.Family == f)] };
            var k = Card(one.Ways[0]);
            if (CardLight.Probe(k, one) is not { } l) { saved.Add($"{f} tanınmadı"); continue; }
            var d = one.Describe("nvapi#0#x", 0, l);
            using var drv = CardLight.Open(k, one, l);
            drv.Begin();
            var r = new Random(5);
            for (int i = 0; i < 40; i++) drv.Send(Enumerable.Range(0, l.LedCount).Select(_ => new Rgb((byte)r.Next(256), (byte)r.Next(256), (byte)r.Next(256))).ToArray(), full: i % 7 == 0);
            drv.Restore();
            if (k.Writes.Any(w => Saves(f, w) && !(f == CardFamily.Fusion && w.Data.Length == 1))) saved.Add($"{f} kaydediyor");
            if (k.Writes.Any(w => w.At != one.Ways[0].Address || w.Data.Length is 0 or > 136)) saved.Add($"{f} başka adrese yazıyor");
            if (d.ColorCount != l.LedCount || d.LedNames.Length != l.LedCount || d.Zones.Sum(z => z.LedCount) != l.LedCount || d.LedNames.Distinct().Count() != l.LedCount) saved.Add($"{f} LED sayısı tutmuyor");
            if (d.MaxFps is < 1 or > 30 || drv.MaxFps != d.MaxFps) saved.Add($"{f} hız sınırı");
        }
        Check(saved.Count == 0, $"Ekran kartı: {Enum.GetValues<CardFamily>().Length} ailenin hiçbiri kalıcı kaydetmiyor, yalnızca kendi adresine yazıyor {string.Join(", ", saved)}");

        // eski Fusion paketi bayt bayt; her paket 88 ya da 40 ile başlar
        var fusion = Run(CardFamily.Fusion);
        int size = Model(CardFamily.Fusion).Ways[0].Address == 0x62 ? 8 : 4;
        Check(fusion.Second.StartsWith("40 44 55 66") && fusion.First.StartsWith("88 01 05 63") && fusion.First.Split(' ').Length == size * 2, "Ekran kartı: eski Gigabyte paketi bayt bayt gidiyor");

        var msi = Run(CardFamily.MsiTwo);
        Check(msi.Card.Waited == 2 * 7 * 20, "Ekran kartı: MSI'da her yazmadan sonra 20 ms bekleniyor");

        Layouts(Check);
        Nvidia(Check);
        Handover(Check);
        Report(Check);
    }

    static string Trim(string s) => string.Join(" ", s.Split(' ').Select(x => x.TrimEnd('0')));

    static void Layouts(Action<bool, string> Check)
    {
        CardLight Drive(CardFamily f, out SahteKart k, out CardLayout l)
        {
            var m = CardModel.All.First(x => x.Ways.Any(w => w.Family == f));
            m = m with { Ways = [m.Ways.First(w => w.Family == f)] };
            l = CardLight.Probe(k = Card(m.Ways[0]), m)!;
            k.Writes.Clear();
            return CardLight.Open(k, m, l);
        }

        var master = Drive(CardFamily.FusionMaster, out var k1, out var l1);
        var f1 = new Rgb[l1.LedCount];
        f1[8] = A; // sol fanın ilk LED'i
        f1[25] = B; // üst logo
        master.Send(f1, full: true);
        Check(l1.LedCount == 26 && k1.Writes.Count == 6 && k1.Writes.All(w => w.Data.Length == 64) && k1.Writes.Select(w => (int)w.Data[9]).SequenceEqual([0, 1, 2, 3, 4, 5])
              && k1.Writes[0].Data[10] == 0 && k1.Writes[1].Data[10] == 8 && k1.Writes[1].Data[11..14] is [0x11, 0x22, 0x33] && k1.Writes[4].Data[5] == 0x44 && k1.Writes[5].Data[5] == 0x44,
            "Ekran kartı: AORUS Master'ın fan LED'leri tek tek, üst logosu iki yuvaya birden yazılıyor");

        var gaming = Drive(CardFamily.FusionGaming, out var k2, out var l2);
        gaming.Send([A, B, A, B], full: true);
        Check(l2.LedCount == 4 && k2.Writes.Count == 6 && k2.Writes[5].Data[5] == 0x44 && k2.Writes[2].Data[5] == 0x11, "Ekran kartı: bölge sayısından çok paket bekleyen kartta artan paketler son rengi alıyor");

        var water = Drive(CardFamily.FusionAorusWater, out var k3, out _);
        water.Send([A, A, A, B], full: true);
        Check(k3.Writes.Select(w => (int)w.Data[9]).SequenceEqual([1, 2, 3, 4]) && k3.Writes[3].Data[5] == 0x44, "Ekran kartı: AORUS Waterforce'ta sıfırıncı yuva atlanıyor");

        var epic = Drive(CardFamily.EpicXLarge, out var k4, out var l4);
        var f4 = new Rgb[l4.LedCount];
        epic.Send(f4, full: true);
        int full = k4.Writes.Count;
        k4.Writes.Clear();
        (f4[0], f4[4], f4[24], f4[43]) = (A, A, A, A);
        epic.Send(f4, full: false);
        Check(l4.LedCount == 44 && full == 47 && k4.Writes.Select(w => (w.Register, (int)w.Data[2])).SequenceEqual([(4, 20), (4, 0), (2, 0), (0x0F, 0)]), "Ekran kartı: PNY Epic-X'te yalnızca değişen LED'ler, kendi bölgesine yazılıyor");

        var ampere = Drive(CardFamily.EvgaAmpere, out _, out var l5);
        Check(l5.Zones.Select(z => z.Name).SequenceEqual(["Front Logo", "Back Logo"]) && l5.Slots.SequenceEqual([0, 2]), "Ekran kartı: EVGA'da yalnızca LED'i olan bölgeler çıkıyor");
    }

    static void Nvidia(Action<bool, string> Check)
    {
        var m = Model(CardFamily.Nvidia);
        var k = Card(m.Ways[0]);
        var before = (byte[])k.Zones!.Clone();
        var l = CardLight.Probe(k, m)!;
        using var drv = CardLight.Open(k, m, l);
        drv.Begin();
        drv.Send([A, new(200, 200, 200), new(1, 0, 0)], full: true);
        var z = k.Zones;
        Check(BitConverter.ToInt32(z, 0) == 72012 && z[84..88] is [0x11, 0x22, 0x33, 100] && z[284..289] is [0, 0, 0, 200, 100] && z[484] == 100, "Ekran kartı: NVIDIA'nın bölgelerinde gri beyaz kanaldan, tek renkli bölge parlaklıkla yanıyor");
        drv.Send([Rgb.Black, A, Rgb.Black], full: false);
        Check(k.Zones[484] == 0 && k.Zones[284..289] is [0x11, 0x22, 0x33, 0, 100], "Ekran kartı: NVIDIA'da siyah bölge söndürülüyor, renkli bölge beyaz kanalı kullanmıyor");
        drv.Restore();
        Check(k.Zones.SequenceEqual(before), "Ekran kartı: NVIDIA'da kartın önceki ışığı aynen geri veriliyor");

        var aura = Model(CardFamily.Aura);
        var a = Card(aura.Ways[0]);
        byte at = aura.Ways[0].Address;
        foreach (var (r, v) in new (int, byte)[] { (4, 1), (5, 2), (6, 3), (7, 5) }) a.Answers[(at, r)] = [v];
        using var ad = CardLight.Open(a, aura, CardLight.Probe(a, aura)!);
        ad.Begin();
        ad.Send([A], full: true);
        ad.Restore();
        Check(a.Answers[(at, 4)][0] == 1 && a.Answers[(at, 6)][0] == 3 && a.Answers[(at, 7)][0] == 5, "Ekran kartı: ASUS'ta önceki renk ve kip geri yazılıyor");
    }

    static void Handover(Action<bool, string> Check)
    {
        var m = Model(CardFamily.MsiTwo);
        var k = new SahteKart();
        CardSlot[] slots = [new(0, m.UsbId, () => k), new(1, "10DE:2803:19DA:2717", () => throw new IOException("sorulmamalı"))];
        var found = new NativeScanner(() => slots).Scan().Found.Where(c => c.Path.StartsWith("nvapi#")).ToList();
        var d = found.Single().Describe(null);
        Check(d.Type == DeviceType.Gpu && d.UsbId == null && d.Location == "I2C: Nvidia NvAPI I2C on GPU 0, address 0x68" && d.Key == $"{m.Name}|{d.Location}" && k.Writes.Count == 0,
            "Ekran kartı: kimliği OpenRGB'dekiyle aynı, tarama karta renk yazmıyor, tanınmayan karta hiç dokunulmuyor");
        var part = new InternalPart(DeviceType.Gpu, m.Name, "ekran kartı", "OpenRGB", Id: m.UsbId);
        Check(OpenRgbEngine.Targets([], [part], new HashSet<string>()).All(t => t.Id != m.UsbId) && OpenRgbEngine.OffFor([], [part], new HashSet<string>()).Covers(m.Name), "Ekran kartı: Raytopus'un sürdüğü kart için OpenRGB açılmıyor");

        var dec = DeviceRules.Decide(d, ControlOverride.Auto, false, new HashSet<string>());
        var busy = DeviceRules.Decide(d, ControlOverride.Auto, false, new HashSet<string> { "MSI Center" });
        var asked = DeviceRules.Decide(d, ControlOverride.Live, false, new HashSet<string>());
        Check(dec is { Kind: ControlKind.Static, MinIntervalSeconds: 10, Permanent: false } && asked is { Kind: ControlKind.Live, Fps: 5 } && busy.Kind == ControlKind.Paused, "Ekran kartı: her renkte yeniden başlayan MSI kart sabit renkte, canlı istenirse saniyede 5 kare; MSI Center açıkken yazılmıyor");

        var aura2 = Model(CardFamily.Aura);
        var smooth = DeviceRules.Decide(aura2.Describe("nvapi#0#x", 0, CardLight.Probe(Card(aura2.Ways[0]), aura2)!), ControlOverride.Auto, false, new HashSet<string>());
        Check(smooth is { Kind: ControlKind.Live, Fps: 10 }, "Ekran kartı: öteki kartlarda efekt canlı akıyor");
        Hold(Check, dec);

        var led = CardModel.Find("10DE:2782:1462:5132")!;
        var flowing = led.Describe("nvapi#0#x", 0, CardLight.Probe(Card(led.Ways[0]), led)!);
        Check(flowing.ColorCount == 34 && DeviceRules.Decide(flowing, ControlOverride.Auto, false, new HashSet<string>()) is { Kind: ControlKind.Live, Fps: 20 }, "Ekran kartı: LED LED sürülen MSI kart 34 LED'le saniyede 20 kare akıyor");
        var settings = new AppSettings { Version = 2, Profiles = { new LightingProfile { Name = "x", Layers = { new LightLayer { Targets = { flowing.Key + "::0", "Fare|USB 1532:0099::0" } } } } } };
        settings.Upgrade();
        settings.Upgrade();
        var targets = settings.Profiles[0].Layers[0].Targets;
        Check(targets.Count == 35 && targets.Distinct().Count() == 35 && targets.Contains(flowing.Key + "::33"), "Ekran kartı: kartın tek LED'ini seçen katman bütün LED'lerini seçiyor");

        var fresh = CardModel.All.Last(x => x.Ways[0].Family == CardFamily.Msi);
        k.Refuses = true;
        using (var drv = CardLight.Open(k, fresh, CardLight.Probe(k, fresh)!))
        {
            bool threw = false;
            try { drv.Begin(); drv.Send([A], full: true); } catch (IOException) { threw = true; }
            Check(threw && LightModels.IsRefused(fresh.UsbId) && !OpenRgbEngine.IsOwnModel(fresh.UsbId) && !LightModels.OwnDetectors().Contains(fresh.Name), "Ekran kartı: komutu hiç kabul etmeyen kart OpenRGB'ye bırakılıyor");
            LightModels.Forgive(fresh.UsbId);
        }
        k.Refuses = false;
        using (var drv = CardLight.Open(k, fresh, CardLight.Probe(k, fresh)!))
        {
            drv.Begin();
            drv.Send([A], full: true);
            k.Refuses = true;
            try { drv.Send([B], full: false); } catch (IOException) { }
            Check(!LightModels.IsRefused(fresh.UsbId), "Ekran kartı: çalışan kartın geçici hatası onu OpenRGB'ye bırakmıyor");
            k.Refuses = false;
        }

        var aura = Model(CardFamily.Aura);
        var other = new SahteKart();
        var none = new NativeScanner(() => [new(0, aura.UsbId, () => other)]).Scan().Found.Any(c => c.Path.StartsWith("nvapi#"));
        Check(!none && other.Writes.Count == 0 && LightModels.IsRefused(aura.UsbId), "Ekran kartı: kimlik sorusuna beklenen cevabı vermeyen karta hiç yazılmıyor");
        LightModels.Forgive(aura.UsbId);
        LightModels.Seen(new HashSet<string>(), new HashSet<string>());

        // aynı kimlikle satılan iki ayrı denetleyici
        var two = CardModel.All.First(x => x.Ways.Length > 1 && x.Ways[0].Family == CardFamily.FusionGaming);
        var second = CardLight.Probe(Card(two.Ways[1]), two);
        Check(second?.Way == two.Ways[1], "Ekran kartı: ilk adresten cevap gelmeyince ikinci yol deneniyor");
    }

    static void Hold(Action<bool, string> Check, ControlDecision dec)
    {
        var sent = new List<(double At, Rgb Color)>();
        double now = 0;
        var engine = new LightingEngine();
        using var loop = new LightingLoop(engine, (_, f) => { if (sent.Count == 0 || sent[^1].Color != f[0]) sent.Add((now, f[0])); }, () => 0) { Live = true };
        var d = DonguTestleri.Dev("Kart", 1);
        d.Decision = dec;
        loop.SetDevices(new[] { d });
        void Run(double seconds) { for (double end = now + seconds; now < end; now += 1 / 30.0) loop.Tick(now); }
        engine.Load(LightingProfile.Presets().First(x => x.Layers.Any(l => l.EffectId != "static" && l.Enabled)), 0, false);
        Run(65);
        int moving = sent.Count;
        double closest = sent.Zip(sent.Skip(1), (a, b) => b.At - a.At).DefaultIfEmpty(0).Min();
        engine.Load(DonguTestleri.Prof("static", "#0040FF"), now, false);
        double from = now;
        Run(4);
        Check(moving is >= 3 and <= 7 && closest > 9.9, $"Ekran kartı: akan efektte MSI'ın rengi 10 saniyeden sık değişmiyor (65 sn'de {moving} renk)");
        Check(sent[^1].Color == new Rgb(0, 0x40, 0xFF) && sent[^1].At - from < 3, $"Ekran kartı: seçilen duran renk MSI'a {sent[^1].At - from:0.0} saniyede gidiyor");
    }

    static void Report(Action<bool, string> Check)
    {
        var version = new Version(10, 0);
        var m = Model(CardFamily.Msi);
        var light = m.Describe("nvapi#0#" + m.UsbId, 0, CardLight.Probe(new SahteKart(), m)!);
        Check(light.BackendId.EndsWith("#" + m.UsbId) && DeviceReport.Text(new(m.Name, m.UsbId, DeviceType.Gpu, Control: "NVIDIA driver"), "1.0.5", version).Contains("Controlled by Raytopus: yes, NVIDIA driver\n"), "Cihaz raporu: ekran kartını Raytopus'un sürüp sürmediği yazıyor");
    }
}
