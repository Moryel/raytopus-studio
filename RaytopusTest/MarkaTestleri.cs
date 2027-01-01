using System.IO;
using System.Text;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Native;

sealed class SahteAyar(int length) : IFeaturePort
{
    public string Path => "sahte-ayar";
    public int Length => length;
    public bool Refuses;
    public readonly List<byte[]> Sent = new();
    public bool Set(byte[] buf) { if (!Refuses) Sent.Add((byte[])buf.Clone()); return !Refuses; }
    public byte[]? Get(byte reportId) => null;
    public void Dispose() { }
    public List<byte[]> Take() { var l = Sent.ToList(); Sent.Clear(); return l; }
}

static class MarkaTestleri
{
    static Rgb[] Frame(int leds) => Enumerable.Range(0, leds).Select(i => new Rgb((byte)(i + 1), (byte)(i + 120), 250)).ToArray();

    static bool Has(byte[] data, int at, Rgb c) => data.Length > at + 2 && data[at] == c.R && data[at + 1] == c.G && data[at + 2] == c.B;

    static IEnumerable<byte[]> Version(byte[] q, string version)
    {
        if (q[0] != 0x90) yield break;
        yield return new byte[64];
        var r = new byte[64];
        r[0] = 0x90;
        Encoding.ASCII.GetBytes(version).CopyTo(r, 1);
        yield return r;
    }

    static (List<byte[]> Out, List<byte[]> Set, List<byte[]> StartOut, List<byte[]> StartSet, SahteRapor Port, SteelSeriesLight Light) Run(SteelSeriesModel m, Rgb[] frame, string version = "1.0.0")
    {
        var port = new SahteRapor { Answer = q => Version(q, version) };
        var set = new SahteAyar(Math.Max(65, m.FeatureBytes));
        var drv = new SteelSeriesLight(m, m.NeedsOutput ? port : null, m.NeedsOutput ? 64 : 0, m.FeatureBytes > 0 ? set : null);
        drv.Begin();
        var (a, b) = (port.Take(), set.Take());
        drv.Send(frame, full: true);
        return (port.Take(), set.Take(), a, b, port, drv);
    }

    // LED'in rengi komutun neresinde beklenir
    static bool Right(SteelSeriesModel m, Rgb[] f, List<byte[]> o, List<byte[]> s) => m.Command switch
    {
        SteelSeriesFamily.Aerox => o.Count == 3 && f.Select((c, i) => o[i][0] == 0x21 && o[i][1] == 1 << i && Has(o[i], 2 + i * 3, c)).All(x => x),
        SteelSeriesFamily.AeroxCable => o.Count == 3 && f.Select((c, i) => o[i][0] == 0x21 && o[i][1] == 1 && o[i][2] == i && Has(o[i], 3, c)).All(x => x),
        SteelSeriesFamily.AeroxAir => o.Count == 3 && f.Select((c, i) => o[i][0] == 0x61 && o[i][1] == 1 && o[i][2] == i && Has(o[i], 3, c)).All(x => x),
        SteelSeriesFamily.Rival3Air => o.Count == 1 && o[0][0] == 0x13 && o[0][1] == 1 && Has(o[0], 2, f[0]),
        SteelSeriesFamily.Rival3 => o.Count == 5 && f.Select((c, i) => o[i][0] == 0x05 && o[i][2] == i + 1 && Has(o[i], 3, c) && o[i][6] == 100).All(x => x) && o[4][0] == 0x06 && o[4][2] == 0x04,
        SteelSeriesFamily.Rival5 => o.Count == 0 && s.Count == 1 && s[0][1] == 0x21 && s[0][2] == 0xFF && s[0][3] == 0x03 && f.Select((c, i) => Has(s[0], 4 + i * 3, c)).All(x => x),
        SteelSeriesFamily.Rival100 => o.Count == 1 && o[0][0] == 0x05 && Has(o[0], 2, f[0]),
        SteelSeriesFamily.Rival300 => o.Count == 2 && f.Select((c, i) => o[i][0] == 0x08 && o[i][1] == i + 1 && Has(o[i], 2, c)).All(x => x),
        SteelSeriesFamily.Rival700 => s.Count == 2 && f.Select((c, i) => s[i][1] == 0x05 && s[i][3] == i && Has(s[i], 4, c) && s[i][12] == i && s[i][13] == 1).All(x => x),
        SteelSeriesFamily.Sensei => o.Count == 2 && f.Select((c, i) => o[i][0] == 0x5B && o[i][2] == i && o[i][0x13] == 1 && o[i][0x1B] == 1 && Has(o[i], 0x1C, c) && Has(o[i], 0x1F, c)).All(x => x),
        SteelSeriesFamily.Qck => s.Count == 1 && s[0][1] == 0x0E && s[0][3] == 0x02 && Has(s[0], 5, f[0]) && s[0][8] == 0xFF && s[0][0x0E] == 1 && Has(s[0], 0x11, f[1]) && s[0][0x14] == 0xFF && s[0][0x19] == 1 && s[0][0x1A] == 1 && s[0][0x1C] == 1 && o.Count == 1 && o[0][0] == 0x0D,
        SteelSeriesFamily.ApexOld => o.Count == 1 && o[0][0] == 0x07 && f.Select((c, i) => Has(o[0], 2 + i * 4, c) && o[0][5 + i * 4] == 8).All(x => x),
        SteelSeriesFamily.ApexTen => o.Count == 2 && o[0][0] == 0x0A && o[0][2] == 100 && o[1][0] == 0x0B && f.Select((c, i) => Has(o[1], 2 + i * 3, c)).All(x => x),
        SteelSeriesFamily.ApexEight => o.Count == 1 && o[0][0] == 0x21 && o[0][1] == 0xFF && f.Select((c, i) => Has(o[0], 2 + i * 3, c)).All(x => x),
        _ => o.Count == 0 && s.Count == 1 && s[0][2] == f.Length && f.Select((c, i) => s[0][3 + i * 4] == m.Codes[i] && Has(s[0], 4 + i * 4, c)).All(x => x),
    };

    public static void Run(Action<bool, string> Check)
    {
        SteelSeries(Check);
        Corsair(Check);
        LogitechTestleri.Run(Check);
        HyperXTestleri.Run(Check);
        SinowealthTestleri.Run(Check);
        RogTestleri.Run(Check);
        RogKlavyeTestleri.Run(Check);
        NzxtTestleri.Run(Check);
        RoccatTestleri.Run(Check);
        CihazListesi.Run(Check);
        CoolerMasterTestleri.Run(Check);

        // SinoWealth'te kimlik ortak, modeli klavye söylüyor
        var ids = LightModels.All.Where(m => m is not SinowealthModel).Select(m => m.UsbId).Append(SinowealthModel.Id).ToList();
        Check(ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() == ids.Count, $"markalar: {ids.Count} modelin USB kimlikleri çakışmıyor");
        Check(LightModels.All.SelectMany(m => m.Detectors).All(OpenRgbEngine.IsOwnName) && ids.All(OpenRgbEngine.IsOwnModel), "markalar: sürülen modeller OpenRGB'ye sorulmuyor");
        Check(OpenRgbEngine.IsOwnName("SteelSeries Rival 300 Black Ops Edition"), "SteelSeries: aynı USB kimliğini paylaşan sürüm de bizim sayılıyor");
        Check(!OpenRgbEngine.IsOwnModel("1038:1724") && !OpenRgbEngine.IsOwnModel("1B1C:1B2D"), "markalar: bilerek bırakılan modeller (Rival 600, K95 Platinum) OpenRGB'ye kalıyor");

        var some = SteelSeriesModel.Find(0x1836)!;
        LightModels.Seen(new HashSet<string> { some.UsbId }, new HashSet<string>());
        bool left = !OpenRgbEngine.IsOwnModel(some.UsbId);
        LightModels.Seen(new HashSet<string> { some.UsbId }, new HashSet<string> { some.UsbId });
        Check(left && OpenRgbEngine.IsOwnModel(some.UsbId), "markalar: komut kanalı bulunamayan ürün OpenRGB'ye bırakılıyor, bulununca geri alınıyor");
        LightModels.Refuse(some.UsbId);
        LightModels.Seen(new HashSet<string> { some.UsbId }, new HashSet<string>());
        bool kept = LightModels.IsRefused(some.UsbId);
        LightModels.Seen(new HashSet<string>(), new HashSet<string>());
        Check(kept && !LightModels.IsRefused(some.UsbId), "markalar: komutu reddeden ürün çıkarılıp takılınca yeniden deneniyor");
        Check(VendorSoftware.ConflictFor("SteelSeries", "SteelSeries Rival 5", VendorSoftware.Running(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SteelSeriesGG" })) == "SteelSeries GG", "SteelSeries: GG açıkken ürüne yazılmıyor");
    }

    static void SteelSeries(Action<bool, string> Check)
    {
        var all = SteelSeriesModel.All;
        List<string> wrong = new(), saves = new(), shape = new();
        foreach (var m in all)
        {
            var f = Frame(m.LedCount);
            var r = Run(m, f);
            if (!Right(m, f, r.Out, r.Set)) wrong.Add(m.Name);
            r.Light.KeepAlive(f);
            r.Light.Send(Frame(m.LedCount).Reverse().ToArray(), full: false);
            r.Light.Restore();
            var sent = r.StartOut.Concat(r.Out).Concat(r.Port.Take()).Select(b => (byte)(b[0] & (m.Command == SteelSeriesFamily.AeroxAir ? 0xBF : 0xFF)))
                .Concat(r.StartSet.Concat(r.Set).Select(b => b[1])).ToList();
            bool save = sent.Any(c => c is 0x09 or 0x11 or 0x59) || m.Command != SteelSeriesFamily.Rival3 && sent.Contains(0x06);
            if (save) saves.Add(m.Name);
            var d = m.Describe("test");
            if (d.ColorCount != m.LedCount || d.LedNames.Length != m.LedCount || d.Zones.Sum(z => z.LedCount) != m.LedCount || m.LedNames.Distinct().Count() != m.LedCount || m.Codes.Distinct().Count() != m.LedCount) shape.Add(m.Name);
        }
        Check(all.Length == 65 && wrong.Count == 0, $"SteelSeries: {all.Length} modelde her LED'in rengi komuttaki kendi yerinde" + (wrong.Count > 0 ? " · " + string.Join(", ", wrong) : ""));
        Check(saves.Count == 0, "SteelSeries: hiçbir modele kaydet komutu gitmiyor" + (saves.Count > 0 ? " · " + string.Join(", ", saves) : ""));
        Check(shape.Count == 0, "SteelSeries: LED adları, numaraları ve bölgeleri tutarlı" + (shape.Count > 0 ? " · " + string.Join(", ", shape) : ""));

        SteelSeriesModel By(ushort pid) => SteelSeriesModel.Find(pid)!;
        byte Kind(ushort pid, string version) => Run(By(pid), Frame(By(pid).LedCount), version).Set[0][1];
        byte Back(ushort pid, string version) { var r = Run(By(pid), Frame(By(pid).LedCount), version); r.Light.Restore(); return r.Port.Take()[^1][0]; }
        Check(Kind(0x1610, "") == 0x3A && Kind(0x1614, "1.19.6") == 0x3A && Kind(0x1614, "1.19.7") == 0x40 && Kind(0x1634, "1.2.0") == 0x40 && Kind(0x1628, "") == 0x40 && Kind(0x1644, "") == 0x61, "SteelSeries: Apex'te paket türü modele ve yazılım sürümüne göre");
        Check(Back(0x1610, "") == 0x3B && Back(0x1614, "1.19.7") == 0x41 && Back(0x1634, "1.2.0") == 0x3B && Back(0x1642, "") == 0x41, "SteelSeries: bırakılan Apex kendi ışığına dönüyor");
        Check(Run(By(0x1642), Frame(By(0x1642).LedCount)).StartSet.Any(b => b[1] == 0x4B) && Run(By(0x1628), Frame(By(0x1628).LedCount)).StartSet.Count == 0, "SteelSeries: hazırlık komutu yalnızca isteyen klavyelere gidiyor");
        Check(By(0x1610).LedNames.Contains("Key: Number Pad 5") && !By(0x1614).LedNames.Contains("Key: Number Pad 5") && !By(0x1620).LedNames.Contains("Key: F5") && By(0x1610).Codes[Array.IndexOf(By(0x1610).LedNames, "Key: W")] == 0x1A,
            "SteelSeries: tam, TKL ve Mini klavyelerin tuşları ayrı");

        var mouse = By(0x1836);
        var run = Run(mouse, Frame(3));
        var next = Frame(3);
        next[1] = new Rgb(9, 9, 9);
        run.Light.Send(next, full: false);
        Check(run.Port.Take() is [{ } one] && one[1] == 2, "SteelSeries: farede yalnızca değişen bölge gönderiliyor");

        Check(all.All(m => m.IsChannel(new("x", 0xFFC0, 1, 65, 65, 645))) && !all.Any(m => m.IsChannel(new("x", 1, 2, 65, 65, 645))) && !all.Any(m => m.IsChannel(new("x", 0xFFC0, 1, 65, 0, 0))),
            "SteelSeries: komutlar farenin ya da klavyenin kendi kanalına değil, üreticinin kanalına gidiyor");

        bool Refused(SteelSeriesModel m)
        {
            using var drv = new SteelSeriesLight(m, new SahteRapor { Broken = true }, 64, new SahteAyar(700) { Refuses = true });
            bool threw = false;
            try { drv.Begin(); drv.Send(Frame(m.LedCount), full: true); } catch (IOException) { threw = true; }
            bool refused = LightModels.IsRefused(m.UsbId);
            LightModels.Forgive(m.UsbId);
            return threw && refused;
        }
        Check(Refused(mouse) && Refused(By(0x1610)) && !Refused(By(0x1838)), "SteelSeries: ilk komutu kabul etmeyen model bırakılıyor, uyuyan kablosuz fare bırakılmıyor");
        run.Port.Broken = true;
        try { run.Light.Send(Frame(3), full: true); } catch (IOException) { }
        Check(!LightModels.IsRefused(mouse.UsbId), "SteelSeries: çalışırken çıkarılan ürün reddetmiş sayılmıyor");
    }

    static void Corsair(Action<bool, string> Check)
    {
        IEnumerable<byte[]> Answer(byte[] q, bool older, bool refuse)
        {
            var r = new byte[64];
            r[1] = q[1];
            if (q[1] == 0x0D && (refuse || older && q[3] == 0x22)) r[2] = 1;
            if (q[1] == 0x02 && q[2] == 0x03) r[3] = _mode;
            if (q[1] == 0x01 && q[2] == 0x03) _mode = q[4];
            yield return r;
        }
        foreach (bool older in new[] { false, true })
        {
            var port = new SahteRapor { Answer = q => Answer(q, older, false) };
            using var drv = new CorsairMatLight(CorsairMatModel.Find(0x1B9B)!, port);
            var f = Frame(3);
            drv.Begin();
            var open = port.Take().Last(b => b[1] == 0x0D);
            drv.Send(f, full: true);
            var sent = port.Take();
            bool ok = sent is [{ } b0] && b0[1] == 0x06 && b0[3] == 9 && f.Select((c, i) => b0[7 + i] == c.R && b0[10 + i] == c.G && b0[13 + i] == c.B).All(x => x);
            drv.Restore();
            Check(ok && open[3] == (older ? 0x01 : 0x22) && _mode == 1, $"Corsair MM700: renkler yerinde, {(older ? "eski" : "yeni")} ışık kanalı açılıyor, bırakılınca kendi kipine dönüyor");
        }
        var bad = new SahteRapor { Answer = q => Answer(q, false, true) };
        var model = CorsairMatModel.Find(0x1BC9)!;
        bool threw = false;
        using (var drv = new CorsairMatLight(model, bad)) try { drv.Begin(); } catch (IOException) { threw = true; }
        Check(threw && LightModels.IsRefused(model.UsbId) && _mode == 1, "Corsair MM700 3XL: ışık kanalını açmayan ürün kendi kipine döndürülüp bırakılıyor");
        LightModels.Forgive(model.UsbId);

        foreach (ushort pid in new ushort[] { 0x1B3B, 0x0A34 })
        {
            var m = CorsairMatModel.Find(pid)!;
            var port = new SahteRapor();
            using var drv = new CorsairMatLight(m, port);
            drv.Begin();
            var start = port.Take();
            var f = Frame(m.LedCount);
            drv.Send(f, full: true);
            var sent = port.Take();
            drv.Restore();
            Check(start.Count == 2 && start[1][1] == 0x05 && start[1][4] == (pid == 0x1B3B ? 4 : 3) && sent is [{ } b] && b[1] == 0x22 && b[2] == f.Length && f.Select((c, i) => Has(b, 4 + m.Places[i] * 3, c)).All(x => x)
                && port.Take() is [{ } end] && end[1] == 0x04 && end[2] == 0x01 && m.Places.Order().SequenceEqual(Enumerable.Range(0, m.LedCount)), $"{m.Name}: {f.Length} LED'in rengi yerinde, bırakılınca kendi kipine dönüyor");
        }
        Check(CorsairMatModel.All.All(m => m.Type is DeviceType.Mousemat or DeviceType.HeadsetStand), "Corsair: denenmemiş fare ve klavyeler bu yolla sürülmüyor, tuşları ölmesin");
        Check(LightingNodeModel.All.Length == 7 && LightingNodeModel.All.All(m => m.Describe("test", null).Zones.Count == m.Channels), "Corsair: Lighting Node ailesinin 7 modeli kanal sayısıyla");
    }

    static byte _mode = 1;
}
