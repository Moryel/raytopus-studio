using System.Globalization;
using System.IO;
using RaytopusStudio;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Input;
using RaytopusStudio.Core.Maps;
using RaytopusStudio.Core.Native;
using static Yardimci;

static class CizimTestleri
{
    public static void Run(Action<bool, string> check)
    {
        Products(check);
        Pictures(check);
        Keyboards(check);
        Attached(check);
        Unknown(check);
        Forms(check);
        Files(check);
        Paths(check);
        Legends(check);
        AnyDevice(check);
    }

    static RgbDevice Shaped(RgbDevice d, ShapeOptions? opt = null) { DeviceShapes.Apply(d, opt); return d; }
    static RgbDevice Razer(ushort pid) => Shaped(RazerModel.Find(pid)!.Describe("test"));
    static double Mm(double cells) => cells * DeviceShapes.CellMm;
    static IEnumerable<int> Real(RgbDevice d) => Enumerable.Range(0, d.ColorCount).Where(d.HasLed);

    static (double X0, double Y0, double X1, double Y1) Area(RgbDevice d, int led)
    {
        var (x, y) = d.LocalPoints[led];
        var s = d.LedShapes[led];
        if (s.Path is not { } p) return (x - s.W / 2, y - s.H / 2, x + s.W / 2, y + s.H / 2);
        var b = VectorPath.Parse(p).Bounds();
        double e = s.Form == LedForm.Stroke ? s.W / 2 : 0;
        return (x + b.X - e, y + b.Y - e, x + b.X + b.W + e, y + b.Y + b.H + e);
    }

    static bool Fits(RgbDevice d, double slack = .02) => Real(d).All(i =>
        Area(d, i) is var a && a.X0 >= -slack && a.Y0 >= -slack && a.X1 <= d.Width + slack && a.Y1 <= d.Height + slack);

    static bool Overlap((double X0, double Y0, double X1, double Y1) a, (double X0, double Y0, double X1, double Y1) b) =>
        Math.Min(a.X1, b.X1) - Math.Max(a.X0, b.X0) > .001 && Math.Min(a.Y1, b.Y1) - Math.Max(a.Y0, b.Y0) > .001;

    static IEnumerable<(double, double, double, double)> KeyRects(RgbDevice d, int led)
    {
        var a = Area(d, led);
        if (d.LedShapes[led].Form != LedForm.Path) return new[] { a };
        double mid = (a.Y0 + a.Y1) / 2;
        return new[] { (a.X0, a.Y0, a.X1, mid), (a.X0 + .25, mid, a.X1, a.Y1) };
    }

    static List<string> Colliding(RgbDevice d)
    {
        var keys = Real(d).Where(i => d.LedShapes[i].IsKey).Select(i => (Led: i, Rects: KeyRects(d, i).ToList())).ToList();
        return (from a in keys from b in keys where a.Led < b.Led && a.Rects.Any(x => b.Rects.Any(y => Overlap(x, y))) select $"{d.LedNames[a.Led]} / {d.LedNames[b.Led]}").ToList();
    }

    static int Led(RgbDevice d, string name) => Array.IndexOf(d.LedNames, name);
    static double KeyWidth(RgbDevice d, string name) => Math.Round((d.LedShapes[Led(d, "Key: " + name)].W + .075) * 100) / 100;

    static void Products(Action<bool, string> check)
    {
        check(DeviceDefinitions.Errors.Count == 0 && DeviceDefinitions.All.Count(d => d.SourcePath!.StartsWith(DeviceDefinitions.BuiltInFolder, StringComparison.OrdinalIgnoreCase)) >= 6,
            $"tanımlar: {DeviceDefinitions.All.Count} hazır dosyanın hepsi okunuyor" + (DeviceDefinitions.Errors.Count > 0 ? " · " + string.Join("; ", DeviceDefinitions.Errors) : ""));

        var demo = DemoDevices.Create();
        demo.ForEach(d => DeviceShapes.Apply(d));
        check(demo.Count == 8 && demo.All(d => d.ShapeName != null && !d.ShapeName.Contains("tanımsız") && !d.ShapeName.Contains("genel")),
            "ürünler: 8 cihazın hepsi kendi haritasıyla çiziliyor (" + string.Join(", ", demo.Select(d => d.ShapeName)) + ")");
        check(demo.All(d => Fits(d) && Inside(d)), "ürünler: hiçbir LED'in ışığı ürünün dışına taşmıyor");
        check(demo.All(d => Real(d).Select(i => (Math.Round(d.LocalPoints[i].X, 2), Math.Round(d.LocalPoints[i].Y, 2))).Distinct().Count() == d.RealLeds), "ürünler: iki LED aynı yerde durmuyor");
        check(demo.All(d => d.Outline.Any(o => o.Style is PartStyle.Body or PartStyle.Metal) && d.Outline.All(o => o.X >= -.05 && o.Y >= -.05 && o.X + o.W <= d.Width + .05 && o.Y + o.H <= d.Height + .05)),
            "ürünler: gövde çizimleri kartın içinde");

        // örnek cihazlar gerçeğiyle aynı olmalı
        var real = new[] { RazerModel.Find(0x022A)!.Describe("a"), RazerModel.Find(0x0C04)!.Describe("a"), RazerModel.Find(0x0099)!.Describe("a"), LightingNodeModel.Find(0x0C1A)!.Describe("a", null) };
        check(real.All(r => demo.Any(d => d.Name == r.Name && d.ColorCount == r.ColorCount && d.LedNames.SequenceEqual(r.LedNames) && d.Zones.Select(z => (z.Name, z.LedCount)).SequenceEqual(r.Zones.Select(z => (z.Name, z.LedCount))))),
            "ürünler: örnek cihazların LED adları ve sırası sürücülerin bildirdiğiyle aynı");

        var firefly = Razer(0x0C04);
        double w = firefly.Width, h = firefly.Height;
        var p = firefly.LocalPoints;
        check(Math.Abs(Mm(w) - 355) < 1 && Math.Abs(Mm(h) - 255) < 1 && firefly.RealLeds == 19 &&
              p.Count(q => q.Y < .5) >= 4 && p.Count(q => q.Y > h - .5) >= 5 && p.Count(q => q.X < .5) >= 3 && p.Count(q => q.X > w - .5) >= 3,
            $"Firefly V2: 355×255 mm, 19 LED dört kenarda");
        check(Real(firefly).Select(i => Area(firefly, i)).Where(a => a.Y0 < .5 && a.Y1 < 1).All(a => Mm(a.X1) < 30 || Mm(a.X0) > 104), "Firefly V2: kablo kutusunun altında ışık yok");
        double turn = Enumerable.Range(0, 19).Sum(i => p[i].X * p[(i + 1) % 19].Y - p[(i + 1) % 19].X * p[i].Y);
        check(turn < 0 && Math.Abs(p[0].X - w / 2) < .5 && p[0].Y < .5, "Firefly V2: LED sırası üst ortadan başlayıp saat yönünün tersine dönüyor");
        var first = p[0];
        DeviceShapes.Apply(firefly, new ShapeOptions { Reverse = true });
        check(firefly.LocalPoints[18] == first && DeviceShapes.CanReverse(firefly), "Firefly V2: sıra ters çevrilebiliyor");

        var basilisk = Razer(0x0099);
        var b = basilisk.LocalPoints;
        check(Math.Abs(Mm(basilisk.Width) - 75) < 1 && Math.Abs(Mm(basilisk.Height) - 130) < 1 && b[1].Y < b[0].Y && Math.Abs(b[1].X - b[0].X) < .2 &&
              b[2].X < b[1].X && b[10].X > b[1].X && b[6].Y > b[0].Y && b[2].Y < b[4].Y && b[10].Y < b[8].Y,
            "Basilisk V3: 75×130 mm, tekerlek önde, logo avuçta, alt şerit sol önden arkaya ve sağ öne");

        var gpu = demo.Single(d => d.Type == DeviceType.Gpu);
        check(gpu.ColorCount == 1 && VectorPath.Parse(gpu.LedShapes[0].Path!).Flatten().Count == 6, "RTX 4070 Ti Gaming X Trio: tek LED altı çubuğun hepsini birden yakıyor");
        check(gpu.Outline.Count(o => o.Style == PartStyle.Recess && o.Kind == OutlineKind.Circle && Math.Abs(Mm(o.W) - 94) < .5) == 3, "RTX 4070 Ti Gaming X Trio: 94 mm üç fan");

        var custom = DeviceShapes.Flatten(basilisk.LocalPoints);
        custom[0] = 1.5; custom[1] = 2.25;
        DeviceShapes.Apply(basilisk, new ShapeOptions { Custom = custom });
        check(basilisk.LocalPoints[0] == (1.5, 2.25) && basilisk.ShapeName!.Contains("elle") && basilisk.LedShapes[0].Form == LedForm.Ellipse, "elle taşınan LED yeni yerinde, şekli değişmeden");
        DeviceShapes.Apply(basilisk, new ShapeOptions { Custom = new double[] { 1, 2 } });
        check(basilisk.LocalPoints[0] == b[0], "LED sayısı tutmayan eski düzen yok sayılıyor");
    }

    static void Pictures(Action<bool, string> check)
    {
        static bool Tidy(RgbDevice d, double slack = .02) => Fits(d, slack) && d.Outline.Any(o => o.Style is PartStyle.Body or PartStyle.Metal)
            && d.Outline.All(o => o.X >= -.05 && o.Y >= -.05 && o.X + o.W <= d.Width + .05 && o.Y + o.H <= d.Height + .05);
        static OutlinePart Screen(RgbDevice d) => d.Outline.Last(o => o.Style == PartStyle.Screen);

        var all = SupportedProducts.All();
        var pictures = all.ToDictionary(s => s.Product.Name, s => s.Picture());
        var generic = pictures.Where(p => p.Value.ShapeName is not { } n || n.Contains("genel") || n.Contains("tanımsız")).Select(p => p.Key).ToList();
        check(generic.Count == 0, $"resimler: desteklenen {all.Count} ürünün hepsinin kendi çizimi var" + (generic.Count > 0 ? " · eksik: " + string.Join(", ", generic) : ""));
        var drawn = RazerModel.All.Select(m => m.Describe("test")).Concat(SteelSeriesModel.All.Select(m => m.Describe("test"))).Concat(CorsairMatModel.All.Select(m => m.Describe("test")))
            .Concat(LightingNodeModel.All.Select(m => m.Describe("test", null))).Concat(HyperXModel.All.Select(m => m.Describe("test"))).Concat(SinowealthModel.All.Select(m => m.Describe("test"))).Concat(RogMouseModel.All.Select(m => m.Describe("test"))).Concat(RogKeyboardModel.All.Select(m => m.Describe("test"))).Concat(CoolerMasterModel.All.Select(m => m.Describe("test"))).Concat(RoccatModel.All.Select(m => m.Describe("test"))).Concat(RoccatModel.Keyboards.Select(m => m.Describe("test"))).Concat(NzxtModel.All.Select(m => m.Describe("test", m.Accessories(NzxtTestleri.Reply((0, [0x13, 0x17]), (1, [0x04, 0x0B]))))))
            .Concat(LogitechModel.All.Select(m => m.Describe("test", LogitechLights.Read(SahteLogitech.For(m).Link(), m)!))).ToList();
        var broken = drawn.Select(d => Shaped(d)).Where(d => !Tidy(d, d.Type == DeviceType.Microphone ? .3 : .02) || d.RealLeds < d.LedNames.Count(n => n.Length > 0) * .9).Select(d => $"{d.Name} {d.RealLeds}/{d.LedNames.Count(n => n.Length > 0)}").ToList();
        check(broken.Count == 0, $"resimler: {drawn.Count} modelin ışıkları gövdenin içinde görünüyor" + (broken.Count > 0 ? " · " + string.Join(", ", broken) : ""));
        var untidy = pictures.Where(p => !Tidy(p.Value)).Select(p => p.Key).ToList();
        check(untidy.Count == 0, "resimler: hiçbiri kendi sınırlarından taşmıyor" + (untidy.Count > 0 ? " · " + string.Join(", ", untidy) : ""));
        var known = RazerModel.All.Where(m => m.Tried).Select(m => m.Name).Concat(LightingNodeModel.All.Where(n => n.Pid is 0x0C1A or 0x0C0B).Select(m => m.Name)).Concat(CorsairKeyboardModel.All.Select(m => m.Name))
            .Concat(RaytopusStudio.Core.Kraken.KrakenDevice.Models.Values);
        check(known.All(pictures.ContainsKey) && all.All(s => s.Manages.Length > 0) && all.Select(s => s.Product.Name).Distinct().Count() == all.Count,
            "resimler: sürücüsü olan her model listede, hepsinin yanında ne yönetilebildiği yazıyor");
        int files = DeviceDefinitions.All.Count(d => d.SourcePath!.StartsWith(DeviceDefinitions.BuiltInFolder, StringComparison.OrdinalIgnoreCase));
        check(all.Count == files + 1, $"resimler: {files} hazır tanımın hepsi ve kodda çizilen QL120 listede");
        check(SupportedProducts.Untried() is { Count: > 140 } untried && !untried.Any(pictures.ContainsKey), "resimler: denenmemiş modeller kart olarak değil, ayrı listede");

        double Cap(string name) => Mm(pictures[name].Outline.First(o => o.Kind == OutlineKind.Circle).W);
        double Lcd(string name) => Screen(pictures[name]) is var s && s.Kind == OutlineKind.Circle ? Mm(s.W) : Mm(Math.Sqrt(s.W * s.W + s.H * s.H)) / 25.4;
        check(Math.Abs(Cap("NZXT Kraken 2023") - 74.7) < .1 && Math.Abs(Cap("NZXT Kraken 2023 Elite") - 81.9) < .1 && Math.Abs(Cap("NZXT Kraken Z (Z53/Z63/Z73)") - 79) < .1 &&
              Math.Abs(Cap("NZXT Kraken 2024 Elite RGB") - 93.5) < .1 && Math.Abs(Cap("NZXT Kraken 2024 Plus") - 72.95) < .1 &&
              Math.Abs(Lcd("NZXT Kraken 2023") - 1.54) < .01 && Math.Abs(Lcd("NZXT Kraken 2023 Elite") - 60) < .1 && Math.Abs(Lcd("NZXT Kraken 2024 Elite RGB") - 69) < .1,
            "resimler: beş Kraken ailesinin kapağı ve ekranı gerçek ölçüsünde");
        var mx = pictures["Logitech MX Master 4"];
        check(Math.Abs(Mm(mx.Width) - 88.4) < .1 && Math.Abs(Mm(mx.Height) - 128.2) < .1 && mx.ColorCount == 0 && mx.Outline[0] is var body && Mm(body.W) > 87.5 && Mm(body.H) > 127.5,
            "resimler: MX Master 4 88,4 × 128,2 mm, ışıksız");

        var kraken = all.First(s => s.Product.Name == "NZXT Kraken 2023").Product;
        var sizes = new[] { (240, 275), (280, 315), (360, 394) };
        check(sizes.All(x => DeviceShapes.Picture(kraken, x.Item1) is var d && Tidy(d) && Math.Abs(Mm(d.Height) - x.Item2) < 2 && d.Outline.Any(o => o.Style == PartStyle.Screen)),
            "resimler: Kraken 240, 280 ve 360 mm radyatörle de çiziliyor");

        var ram = all.First(s => s.Product.Type == DeviceType.Dram).Product;
        var four = DeviceShapes.Picture(ram with { Count = 4 });
        bool order = Enumerable.Range(0, 3).All(k => four.LocalPoints[(k + 1) * 10 + 5].Y < four.LocalPoints[k * 10 + 5].Y && four.LocalPoints[k * 10].X < four.LocalPoints[k * 10 + 9].X);
        check(four.ColorCount == 40 && four.RealLeds == 40 && Tidy(four) && order && Math.Abs(Mm(four.Width) - 138.3 - 27) < .1, "resimler: dört bellek modülü arka arkaya, 40 LED'in hepsi görünür");
        var studio = DemoDevices.Create().First(d => d.Type == DeviceType.Dram);
        DeviceShapes.Apply(studio);
        check(studio.ShapeName == "RAM × 4" && studio.Groups.Count == 4 && DeviceShapes.Picture(ram with { Light = studio }).ColorCount == 40, "resimler: stüdyodaki bellek kasadaki duruşuyla kalıyor");

        var other = DeviceShapes.Picture(new Product { Key = "x", Name = "Razer DeathAdder V3", Type = DeviceType.Mouse, Id = "1532:00B2" });
        check(other.ShapeName!.Contains("genel") && Tidy(other), "resimler: tanımı olmayan model genel çizimle görünüyor");
    }

    static void Keyboards(Action<bool, string> check)
    {
        bool iso = KeyboardPlan.WindowsLayoutIsIso();
        var cynosa = Razer(0x022A);
        check(cynosa.ColorCount == 132 && cynosa.RealLeds == (iso ? 106 : 105) && cynosa.HasLed(Led(cynosa, "Key: \\ (ANSI)")) == !iso && cynosa.HasLed(Led(cynosa, "Key: # (ISO)")) == iso,
            $"Cynosa Chroma: ızgaranın 132 hücresinden {cynosa.RealLeds} gerçek LED, {(iso ? "Avrupa" : "ABD")} düzeni");
        check(Colliding(cynosa) is { Count: 0 } && cynosa.LedNames.Count(n => n.StartsWith("Key: ")) >= 104, "Cynosa Chroma: tuşlar birbirine binmiyor");
        check(KeyWidth(cynosa, "Space") == 6.25 && KeyWidth(cynosa, "Tab") == 1.5 && KeyWidth(cynosa, "Number Pad 0") == 2 && KeyWidth(cynosa, "A") == 1 && (!iso || KeyWidth(cynosa, "Left Shift") == 1.25),
            "Cynosa Chroma: tuş genişlikleri gerçek (boşluk 6,25, Tab 1,5, sayı takımı 0 iki birim)");
        double Y(string k) => cynosa.LocalPoints[Led(cynosa, "Key: " + k)].Y;
        double X(string k) => cynosa.LocalPoints[Led(cynosa, "Key: " + k)].X;
        check(Y("F1") < Y("1") && Y("1") < Y("Q") && Y("Q") < Y("A") && Y("A") < Y("Z") && Y("Z") < Y("Space") &&
              Math.Abs(X("Q") - X("1") - .5) < 1e-6 && Math.Abs(X("A") - X("Q") - .25) < 1e-6 && Math.Abs(X("Z") - X("A") - .5) < 1e-6, "Cynosa Chroma: satırlar gerçek klavyedeki kadar kayık");

        // iCUE gibi: karışık sıra, kendi cetveli, Fn'in adı yok
        var plan = KeyboardPlan.Compact75(iso: true);
        var order = Enumerable.Range(0, plan.Count).OrderBy(i => (i * 37 + 11) % 83).ToArray();
        var k65 = new RgbDevice
        {
            Backend = DeviceBackend.Icue, BackendId = "k", Name = "Corsair K65 PLUS WIRELESS", Vendor = "Corsair", Type = DeviceType.Keyboard, ColorCount = plan.Count,
            LedNames = order.Select(i => plan[i].Names[0] == "Fn" ? "" : "Key: " + plan[i].Names[0]).ToArray(), Zones = { new RgbZone { Name = "LED'ler", LedCount = plan.Count } },
        };
        k65.SetShape(order.Select(i => (plan[i].Cx + .7 + i % 3 * .03, plan[i].Cy + .9 - i % 2 * .04)).ToArray(), 17, 8);
        k65.SaveBase();
        DeviceShapes.Apply(k65);
        check(k65.RealLeds == 82 && k65.LedShapes.All(s => s.IsKey) && k65.LedNames.Contains("Key: Fn") && Colliding(k65).Count == 0 && Fits(k65),
            "K65 Plus: 82 tuşun hepsi yerinde, adı bildirilmeyen Fn yerinden tanınıyor");
        var again = (LedShape[])k65.LedShapes.Clone();
        var points = k65.LocalPoints.ToArray();
        DeviceShapes.Apply(k65);
        check(points.SequenceEqual(k65.LocalPoints) && again.SequenceEqual(k65.LedShapes), "harita yeniden uygulanınca aynı sonucu veriyor");

        check(KeyboardPlan.Full(iso: true).Count == 105 && KeyboardPlan.Full(iso: false).Count == 104 && KeyboardPlan.Full(true, numpad: false).Count == 88 && KeyboardPlan.Full(false, numpad: false).Count == 87 &&
              KeyboardPlan.Compact75(true).Count == 82 && KeyboardPlan.Compact75(false).Count == 81 && KeyboardPlan.Compact60(true).Count == 62 && KeyboardPlan.Compact60(false).Count == 61,
            "tuş planları: tam boy 104/105, %80 87/88, %75 81/82, %60 61/62 tuş");
        foreach (var (name, slots) in new (string, List<KeySlot>)[]
        {
            ("tam boy", KeyboardPlan.Full(false)), ("tam boy (Avrupa)", KeyboardPlan.Full(true)), ("%80", KeyboardPlan.Full(false, false)), ("%80 (Avrupa)", KeyboardPlan.Full(true, false)),
            ("%75", KeyboardPlan.Compact75(false)), ("%75 (Avrupa)", KeyboardPlan.Compact75(true)), ("%60", KeyboardPlan.Compact60(false)), ("%60 (Avrupa)", KeyboardPlan.Compact60(true)),
        })
        {
            var names = slots.Select(s => "Key: " + s.Names[0]).ToArray();
            var kb = Shaped(new RgbDevice { Name = "Bilinmeyen klavye", Type = DeviceType.Keyboard, ColorCount = names.Length, LedNames = names, Zones = { new RgbZone { Name = "Keyboard", LedCount = names.Length } } });
            var bad = Colliding(kb);
            check(kb.RealLeds == names.Length && bad.Count == 0 && Fits(kb) && kb.LedShapes.All(s => s.IsKey), $"modeli bilinmeyen {name} klavye: {names.Length} tuş adından yerleşiyor" + (bad.Count > 0 ? " · çakışan: " + bad[0] : ""));
        }
        var other = KeyboardPlan.Compact75(false).Select(s => "Key: " + s.Names[0]).ToList();
        other[other.IndexOf("Key: Delete")] = "Key: Print Screen";
        other[other.IndexOf("Key: Home")] = "Key: Delete";
        var kb75 = Shaped(new RgbDevice { Name = "Başka %75", Type = DeviceType.Keyboard, ColorCount = other.Count, LedNames = other.ToArray(), Zones = { new RgbZone { Name = "Keyboard", LedCount = other.Count } } });
        check(kb75.LedShapes.All(s => s.IsKey) && kb75.LocalPoints[Led(kb75, "Key: Print Screen")].Y < kb75.LocalPoints[Led(kb75, "Key: Delete")].Y && Colliding(kb75).Count == 0, "%75 klavye: Delete ve Print Screen modele göre yer değiştirebiliyor");
        check(KeyboardPlan.For(Enumerable.Range(0, 104).Select(i => $"LED {i}").ToArray()) == null && KeyboardPlan.For(new[] { "Key: A" }) == null, "tuş adları bilinmeyen klavyeye plan uydurulmuyor");
        var unnamed = Shaped(new RgbDevice { Name = "Adsız klavye", Type = DeviceType.Keyboard, ColorCount = 6, Zones = { new RgbZone { Name = "k", LedCount = 6, MatrixWidth = 3, MatrixHeight = 2, Matrix = new uint[] { 0, 1, 2, 3, 4, 5 } } } });
        check(unnamed.RealLeds == 6 && Math.Abs(unnamed.LocalPoints[4].X - unnamed.LocalPoints[3].X - 1) < 1e-6 && Math.Abs(unnamed.LocalPoints[4].Y - unnamed.LocalPoints[1].Y - 1) < 1e-6 && Math.Abs(Mm(unnamed.Width) - 3 * 19.05 - 20) < .01 && Fits(unnamed),
            "adsız klavye: ızgarası bildirildiği gibi, kasasının içinde");
    }

    static void Attached(Action<bool, string> check)
    {
        RgbDevice Node() => LightingNodeModel.Find(0x0C1A)!.Describe("test", null);
        var node = Shaped(Node());
        string channel = node.Zones[0].Name;
        check(node.ColorCount == 204 && node.ShapeName == "QL120 fan × 6" && node.Groups.Count == 6 && node.Groups.All(g => g.Leds.Length == 34) &&
              node.Groups.SelectMany(g => g.Leds).SequenceEqual(Enumerable.Range(0, 204)) && node.Groups[1].Name == "Fan 2" && Fits(node),
            "Lighting Node: 204 LED altı QL120 fanı, her fan ayrı seçilebiliyor");
        bool rings = true, order = true;
        foreach (var g in node.Groups)
        {
            double cx = g.Leds.Take(4).Average(i => node.LocalPoints[i].X), cy = g.Leds.Take(4).Average(i => node.LocalPoints[i].Y);
            double R(int i) => Mm(Math.Sqrt(Math.Pow(node.LocalPoints[g.Leds[i]].X - cx, 2) + Math.Pow(node.LocalPoints[g.Leds[i]].Y - cy, 2)));
            double A(int i) => Math.Atan2(node.LocalPoints[g.Leds[i]].Y - cy, node.LocalPoints[g.Leds[i]].X - cx) * 180 / Math.PI;
            double Step(int i) => ((A(i + 1) - A(i)) % 360 + 540) % 360 - 180;
            rings &= Enumerable.Range(0, 34).All(i => Math.Abs(R(i) - (i < 4 ? 14 : i < 10 ? 26 : i < 22 ? 51.5 : 43)) < .1);
            order &= Math.Abs(Step(0) + 90) < .1 && Math.Abs(Step(4) - 60) < .1 && Math.Abs(Step(10) - 30) < .1 && Math.Abs(Step(22) - 30) < .1;
        }
        check(rings, "QL120: göbekte 4, arka iç halkada 6, ön ve arka dış halkalarda 12'şer LED");
        check(order, "QL120: göbek saat yönünün tersine, halkalar saat yönünde");

        var opt = new ShapeOptions { ZoneFans = new Dictionary<string, int> { [channel] = 0 } };
        check(DeviceShapes.FansIn(node, new ShapeOptions(), node.Zones[0]) == 6 && DeviceShapes.FansIn(node, opt, node.Zones[0]) == 0 &&
              Shaped(Node(), opt) is { ShapeName: "204 LED'lik şerit", Groups.Count: 0 } && Shaped(Node(), new ShapeOptions { ZoneFans = new Dictionary<string, int> { [channel] = 5 } }).Groups.Count == 5,
            "fan sayısı: kendiliğinden bulunuyor; elle girilen kazanıyor, 0 = şerit");
        var reversed = Shaped(Node(), new ShapeOptions { Reverse = true });
        check(reversed.LocalPoints[0] == node.LocalPoints[170] && reversed.LocalPoints[170] == node.LocalPoints[0], "fan zinciri: ters çevirince fanların sırası dönüyor, halkalar bozulmuyor");

        var icueNode = Shaped(new RgbDevice { Backend = DeviceBackend.Icue, BackendId = "n", Name = "Corsair LIGHTING NODE CORE", Vendor = "Corsair", Type = DeviceType.LedStrip, ColorCount = 204, Zones = { new RgbZone { Name = "LED'ler", LedCount = 204 } } });
        check(icueNode.ShapeName == "QL120 fan × 6" && icueNode.LocalPoints.SequenceEqual(node.LocalPoints), "Lighting Node iCUE üzerinden gelince de aynı harita");

        RgbDevice Board(int leds) => AuraLight.Describe("test", new AuraConfig("test", 5, 2, new[] { 120 }, 0, 1), new Dictionary<string, int> { [AuraLight.ArgbZone(0)] = leds }, "ASUS ROG STRIX B550-F GAMING");
        var board = Shaped(Board(8));
        double edge = board.Outline[0].Y + board.Outline[0].H;
        check(board.RealLeds == 13 && board.ShapeName!.EndsWith("8 LED'lik şerit") && board.LocalPoints.Take(5).All(p => p.Y < edge) && board.LocalPoints.Skip(5).All(p => p.Y > edge) && Fits(board),
            "B550-F: 5 LED kartın üstünde, ARGB kanalındaki 8 LED altında şerit");
        var fans = Shaped(Board(24), new ShapeOptions { ZoneFans = new Dictionary<string, int> { [AuraLight.ArgbZone(0)] = 3 } });
        check(fans.ShapeName!.EndsWith("120 mm fan × 3") && fans.Groups.Count == 3 && fans.LocalPoints.Skip(5).All(p => p.Y > edge) && Fits(fans), "B550-F: kanaldaki 24 LED üç fan olarak çizilebiliyor");
        var one = Shaped(Board(8), new ShapeOptions { ZoneFans = new Dictionary<string, int> { [AuraLight.ArgbZone(0)] = 1 } });
        check(one.Groups is [{ Name: "Fan 1", Leds.Length: 8 }] && Fits(one), "B550-F: 8 LED tek fan");
        var revBoard = Shaped(Board(8), new ShapeOptions { Reverse = true });
        check(revBoard.LocalPoints.Take(5).SequenceEqual(board.LocalPoints.Take(5)) && revBoard.LocalPoints[5] == board.LocalPoints[12], "ters çevirme kart üstü LED'lere dokunmuyor, sadece ARGB şeridini çeviriyor");
        check(Shaped(Board(0)) is { ColorCount: 5, RealLeds: 5 } && Shaped(Board(120)) is { RealLeds: 125 } full && Fits(full), "B550-F: kanal boşken ve doluyken (120 LED) de çiziliyor");

        var ram = new RgbDevice { Backend = DeviceBackend.Icue, BackendId = "r", Name = "Corsair VENGEANCE RGB RT", Vendor = "Corsair", Type = DeviceType.Dram, ColorCount = 40, Zones = { new RgbZone { Name = "LED'ler", LedCount = 40 } } };
        ram.SetShape(Enumerable.Range(0, 40).Select(i => (.5 + i / 10 * .8, 9.5 - i % 10)).ToArray(), 4, 10);
        ram.SaveBase();
        DeviceShapes.Apply(ram);
        check(ram.ShapeName == "RAM × 4" && ram.Groups.Count == 4 && ram.Groups.All(g => g.Leds.Length == 10 && g.Leds.Select(i => ram.LocalPoints[i].X).Distinct().Count() == 1) && ram.Groups[0].Leds.Contains(0) &&
              ram.LocalPoints[0].Y > ram.LocalPoints[9].Y && Math.Abs(Mm(ram.Height) - 133) < .5 && Fits(ram), "RAM: 4 modül, her biri 10 LED'lik ayrı sütun, LED yönü korunuyor");
        var stick = Shaped(new RgbDevice { Name = "Corsair Vengeance", Type = DeviceType.Dram, ColorCount = 10, Zones = { new RgbZone { Name = "RAM", Type = 1, LedCount = 10, LedsMin = 10, LedsMax = 10 } } });
        check(stick is { ShapeName: "RAM modülü", Groups.Count: 0, RealLeds: 10 } && Fits(stick), "RAM: OpenRGB'nin tek tek bildirdiği modül");
    }

    static void Unknown(Action<bool, string> check)
    {
        RgbDevice Dev(DeviceType t, params (string Name, int Leds, bool Resizable)[] zones) => Shaped(new RgbDevice
        {
            Name = "Bilinmeyen", Vendor = "X", Type = t, ColorCount = zones.Sum(z => z.Leds), LedNames = zones.SelectMany(z => Enumerable.Range(1, z.Leds).Select(i => $"{z.Name} LED {i}")).ToArray(),
            Zones = zones.Select(z => new RgbZone { Name = z.Name, Type = 1, LedCount = z.Leds, LedsMin = z.Resizable ? 0 : z.Leds, LedsMax = z.Resizable ? 200 : z.Leds }).ToList(),
        });
        var cases = new[]
        {
            Dev(DeviceType.Mouse, ("Logo", 1, false), ("Scroll Wheel", 1, false), ("Underglow", 12, false)), Dev(DeviceType.Mouse, ("Logo", 1, false)), Dev(DeviceType.Mouse, ("Zone", 3, false)),
            Dev(DeviceType.Mousemat, ("Strip", 15, false)), Dev(DeviceType.Gpu, ("GPU", 1, false)), Dev(DeviceType.Gpu, ("GPU", 30, false)),
            Dev(DeviceType.Motherboard, ("Aura Mainboard", 7, false), ("Header 1", 60, true)), Dev(DeviceType.Cooler, ("Ring", 24, false), ("Logo", 1, false)),
            Dev(DeviceType.LedStrip, ("Strip", 90, true)), Dev(DeviceType.Headset, ("Left", 1, false), ("Right", 1, false)), Dev(DeviceType.Headset, ("Sol", 9, false), ("Sağ", 9, false)), Dev(DeviceType.Headset, ("Headset", 5, false)),
            Dev(DeviceType.Headset, ("Logo", 1, false)), Dev(DeviceType.Microphone, ("Mic", 1, false)), Dev(DeviceType.HeadsetStand, ("Base", 8, false), ("Logo", 1, false)), Dev(DeviceType.Unknown, ("Zone", 17, false)),
            Dev(DeviceType.Microphone, ("Ring", 24, false)), Dev(DeviceType.Speaker, ("Bar", 1, false)), Dev(DeviceType.Speaker, ("Bar", 24, false)), Dev(DeviceType.Speaker, ("Bar", 40, false)),
        };
        var bad = cases.FirstOrDefault(d => d.RealLeds != d.ColorCount || !Inside(d) || !Fits(d, .3) || Distinct(d) != d.ColorCount || d.Outline.Count == 0);
        check(bad == null, $"modeli bilinmeyen {cases.Length} cihaz türüne göre genel çizimle geliyor, LED'leri üst üste binmiyor" + (bad != null ? $" · {bad.Type} {bad.ColorCount} LED" : ""));
        var stereo = cases.First(d => d.Type == DeviceType.Headset && d.ColorCount == 18);
        check(stereo.LocalPoints.Take(9).All(p => p.X < stereo.Width / 2) && stereo.LocalPoints.Skip(9).All(p => p.X > stereo.Width / 2), "genel çizim: kulaklığın sol ve sağ LED'leri kendi tarafında");
        check(cases[7].Groups.Count == 0 && cases[6].ShapeName == "anakart (genel çizim) + 60 LED'lik şerit", "genel çizim: kanaldaki şerit gövdenin altına ekleniyor");
        (DeviceType Type, string Name)[] bodies =
        {
            (DeviceType.Microphone, T("microphone (generic drawing)")), (DeviceType.Speaker, T("speaker (generic drawing)")), (DeviceType.Gamepad, T("gamepad (generic drawing)")), (DeviceType.Case, T("PC case (generic drawing)")),
            (DeviceType.HeadsetStand, T("headset stand (generic drawing)")), (DeviceType.Storage, T("drive (generic drawing)")), (DeviceType.Unknown, T("device (generic drawing)")), (DeviceType.Accessory, T("device (generic drawing)")),
        };
        foreach (var (type, name) in bodies)
        {
            var many = new[] { 1, 2, 3, 8, 24, 80 }.Select(n => Dev(type, ("Zone", n, false))).ToList();
            var wrong = many.FirstOrDefault(d => d.ShapeName != name || d.RealLeds != d.ColorCount || !Inside(d) || Distinct(d) != d.ColorCount || d.LocalPoints.Any(p => !double.IsFinite(p.X + p.Y)));
            check(wrong == null && (type == DeviceType.Accessory || DeviceShapes.Picture(new Product { Key = "x", Name = "x", Type = type }).ShapeName == name), $"genel çizim: {name}, 0-80 LED gövdenin içinde ve ayrı yerlerde" + (wrong != null ? $" · {wrong.ColorCount} LED, {wrong.ShapeName}" : ""));
            check(Dev(type, ("Zone", 81, false)) is { RealLeds: 81 } more && Fits(more, .3), $"genel çizim: {name}, 80'den fazla LED de çiziliyor");
        }
        check(Dev(DeviceType.Light, ("Bulb", 1, false)).ShapeName == T("light (generic drawing)") && Dev(DeviceType.Light, ("Strip", 14, false)) is { RealLeds: 14 } lamp && Distinct(lamp) == 14, "genel çizim: tek LED'li lamba ampul, çok LED'li lamba şerit");
        check(Dev(DeviceType.Gpu, ("GPU", 60, false)) is { RealLeds: 60 } gpu && gpu.ShapeName == T("graphics card (generic drawing)") && Fits(gpu) && Distinct(gpu) == 60, "genel çizim: 60 LED'li ekran kartı kendi gövdesinde");
        check(new[] { 1, 3 }.All(n => Dev(DeviceType.Cooler, ("Logo", n, false)) is { } c && c.ShapeName == T("cooler (generic drawing)") && Distinct(c) == n), "genel çizim: halkası olmayan soğutucu");
        var stand = Dev(DeviceType.HeadsetStand, ("Base", 8, false), ("Logo", 1, false));
        check(stand.LocalPoints.Take(8).Zip(stand.LocalPoints.Skip(1).Take(7)).All(p => p.Second.X > p.First.X) && stand.LocalPoints[8].Y < stand.LocalPoints[0].Y, "genel çizim: standın LED'leri soldan sağa, logo üstte");
    }

    // modeli bilinmeyen ürünün adından beklenen biçim; son satırlar adı bir şey söylemeyenler
    static readonly (DeviceType Type, string Name, string File)[] Known =
    {
        (DeviceType.Mouse, "Razer Naga Trinity", "genel-fare-cok"), (DeviceType.Mouse, "SteelSeries Aerox 3", "genel-fare-delikli"), (DeviceType.Mouse, "Kensington Expert Trackball", "genel-fare-bilye"),
        (DeviceType.Mouse, "Razer Viper", "genel-fare"), (DeviceType.Mousemat, "Razer Strider Chroma", "genel-mousepad-genis"),
        (DeviceType.Gpu, "EK FC RTX 4090", "genel-ekran-karti-blok"), (DeviceType.Gpu, "EVGA RTX 3090 Kingpin Hybrid", "genel-ekran-karti-sivi"), (DeviceType.Gpu, "ASUS ROG Strix RTX 4090 White", "genel-ekran-karti-beyaz"),
        (DeviceType.Gpu, "Gigabyte AORUS RTX 4090 Master", "genel-ekran-karti-halka"), (DeviceType.Gpu, "ASUS Dual RTX 3060", "genel-ekran-karti-cift"), (DeviceType.Gpu, "MSI RTX 4090 Suprim X", "genel-ekran-karti"),
        (DeviceType.Motherboard, "ASUS ROG STRIX B550-I GAMING", "genel-anakart-itx"), (DeviceType.Motherboard, "ASUS TUF GAMING B550M-PLUS", "genel-anakart-matx"), (DeviceType.Motherboard, "ASRock X870 Steel Legend", "genel-anakart-beyaz"),
        (DeviceType.Dram, "G.Skill Trident Z RGB", "genel-ram-tarak"), (DeviceType.Dram, "T-Force Delta White", "genel-ram-beyaz"),
        (DeviceType.Cooler, "Thermaltake Riing Trio", "genel-fan"), (DeviceType.Cooler, "Corsair H100i", "genel-sogutucu-kare"), (DeviceType.Cooler, "Deepcool Assassin", "genel-sogutucu-cift"),
        (DeviceType.Cooler, "Cooler Master Hyper 212", "genel-sogutucu-kule"), (DeviceType.Cooler, "AMD Wraith Prism", "genel-sogutucu-alcak"),
        (DeviceType.Headset, "Razer Kraken Kitty", "genel-kulaklik-kedi"), (DeviceType.Headset, "SteelSeries Arctis Nova", "genel-kulaklik-aski"),
        (DeviceType.Microphone, "HyperX QuadCast S", "genel-mikrofon-govde"), (DeviceType.Microphone, "Razer Seiren Emote", "genel-mikrofon-top"),
        (DeviceType.Speaker, "Razer Leviathan V2", "genel-hoparlor-cubuk"), (DeviceType.Speaker, "Logitech G560", "genel-hoparlor-ikili"),
        (DeviceType.Case, "Lian Li O11 Dynamic", "genel-kasa-cam"), (DeviceType.Case, "NZXT H1", "genel-kasa-kup"), (DeviceType.Case, "HP Omen", "genel-kasa-cizgi"), (DeviceType.Unknown, "Alienware AW3423DW", "genel-monitor"),
        (DeviceType.Mouse, "X", "genel-fare-sag"), (DeviceType.Mousemat, "X", "genel-mousepad"), (DeviceType.Gpu, "X", "genel-ekran-karti"), (DeviceType.Motherboard, "X", "genel-anakart"), (DeviceType.Dram, "X", "genel-ram"),
        (DeviceType.Cooler, "X", "genel-sogutucu"), (DeviceType.Headset, "X", "genel-kulaklik"), (DeviceType.Microphone, "X", "genel-mikrofon"), (DeviceType.Speaker, "X", "genel-hoparlor"), (DeviceType.Case, "X", "genel-kasa"),
        (DeviceType.Gamepad, "X", "genel-oyun-kolu"), (DeviceType.HeadsetStand, "X", "genel-stand"), (DeviceType.Light, "X", "genel-ampul"), (DeviceType.Storage, "X", "genel-disk"), (DeviceType.Accessory, "X", "genel-alici"), (DeviceType.Unknown, "X", "genel-aygit"),
    };

    static RgbDevice Model(DeviceType type, string name, params string[] leds) => Shaped(new RgbDevice
    {
        Name = name, Type = type, ColorCount = leds.Length, LedNames = leds,
        Zones = leds.Length == 0 ? new() : new() { new RgbZone { Name = "Zone", Type = 1, LedCount = leds.Length, LedsMin = leds.Length, LedsMax = leds.Length } },
    });

    static string[] Unnamed(int leds) => Enumerable.Range(1, leds).Select(i => $"LED {i}").ToArray();

    static void Forms(Action<bool, string> check)
    {
        static GenericForm Form(DeviceType type, string name) => GenericForms.For(new RgbDevice { Name = name, Type = type });
        var wrong = Known.Where(k => Form(k.Type, k.Name).File != k.File).Select(k => $"{k.Name}: {Form(k.Type, k.Name).File}").ToList();
        check(wrong.Count == 0, $"genel biçim: ürünün adı {Known.Length} örnekte doğru biçimi seçiyor" + (wrong.Count > 0 ? " · " + string.Join(", ", wrong) : ""));
        var unused = GenericForms.All.Select(f => f.File).Except(Known.Select(k => k.File)).ToList();
        check(unused.Count == 0 && GenericForms.All.GroupBy(f => f.Type).All(g => g.Last().Hint == null && g.SkipLast(1).All(f => f.Hint != null)),
            "genel biçim: hepsi örneklerde var, her türün sonuncusu adı bir şey söylemeyenler için" + (unused.Count > 0 ? " · " + string.Join(", ", unused) : ""));

        string folder = Path.Combine(AppContext.BaseDirectory, "urunler");
        var missing = GenericForms.All.SelectMany(f => new[] { f.File }.Concat(f.Lights.Length > 0 ? new[] { f.File + "-isik" } : Array.Empty<string>()).Concat(f.Type == DeviceType.Dram ? new[] { f.File + "-ust", f.File + "-ust-isik" } : Array.Empty<string>()))
            .Distinct().Where(f => !File.Exists(Path.Combine(folder, f + ".png"))).ToList();
        check(missing.Count == 0, "genel biçim: hepsinin resmi ve ışık katmanı pakette" + (missing.Count > 0 ? " · eksik: " + string.Join(", ", missing) : ""));

        var bad = new List<string>();
        var dark = new List<string>();
        int drawn = 0;
        foreach (var (type, name, file) in Known.Where(k => k.Type is not (DeviceType.Dram or DeviceType.Accessory)))
            foreach (int n in new[] { 1, 2, 3, 5, 8, 13, 24, 40 })
            {
                if (type == DeviceType.Light && n > 1) continue;
                var one = Model(type, name, Unnamed(n));
                var two = Model(type, name, Unnamed(n));
                drawn++;
                if (one.ShapeName != Form(type, name).Title || one.RealLeds != n || !Inside(one) || Distinct(one) != n) bad.Add($"{name}, {n} LED: {one.ShapeName ?? "gövdesiz"}");
                else if (!one.LocalPoints.SequenceEqual(two.LocalPoints) || !one.LedShapes.SequenceEqual(two.LedShapes)) bad.Add($"{name}, {n} LED: iki açılışta farklı");
                else if (ProductImages.For(new ArtGeometry(one)) is not { } image || Form(type, name).Lights.Length > 0 && image.DrawnLeds.Count > 0) bad.Add($"{name}, {n} LED: ışık resimdeki açıklığa denk gelmiyor");
                var art = new ProductArt(new ArtGeometry(one));
                var lost = Enumerable.Range(0, n).Where(i => !art.Lights.Any(l => l.Has(i))).ToList();
                if (lost.Count > 0) dark.Add($"{name}, {n} LED: {string.Join(" ", lost)}");
            }
        check(dark.Count == 0, $"genel biçim: {drawn} cihazda her LED ekranda kendi rengini gösteriyor" + (dark.Count > 0 ? " · " + string.Join(", ", dark) : ""));
        check(bad.Count == 0, $"genel biçim: {drawn} cihazda LED'ler gövdenin içinde, resmin ışık geçiren yerinde ve her açılışta aynı" + (bad.Count > 0 ? " · " + string.Join(", ", bad) : ""));

        RgbDevice Sticks(string name, int count, int leds) => Shaped(new RgbDevice
        {
            Name = name, Type = DeviceType.Dram, ColorCount = count * leds,
            Zones = Enumerable.Range(1, count).Select(i => new RgbZone { Name = $"DIMM {i}", Type = 1, LedCount = leds, LedsMin = leds, LedsMax = leds }).ToList(),
        });
        var ram = (from k in Known where k.Type == DeviceType.Dram from count in new[] { 1, 2, 4 } from leds in new[] { 5, 8, 10 } select Sticks(k.Name, count, leds)).ToList();
        check(ram.All(x => x.RealLeds == x.ColorCount && Fits(x) && ProductImages.For(new ArtGeometry(x)) is { DrawnLeds.Count: 0 }), "genel biçim: üç bellek de 1, 2 ve 4 modülle, 5-10 LED'le resimli");
        var front = Known.Where(k => k.Type == DeviceType.Dram).Select(k => DeviceShapes.Picture(new Product { Key = "x", Name = k.Name, Type = k.Type, Count = 4 })).ToList();
        check(front.All(x => x.RealLeds == 40 && Mm(x.Width) > Mm(x.Height) && x.Groups.Count == 0 | x.Groups.Count == 4 && ProductImages.For(new ArtGeometry(x)) is { DrawnLeds.Count: 0 }), "genel biçim: ürün sayfasında bellekler önden, dördü arka arkaya");

        static double Side(RgbDevice d, int led) => d.LocalPoints[led].X / d.Width;
        var single = Model(DeviceType.Headset, "X", "LED 1");
        var logos = Model(DeviceType.Headset, "X", "Logo 1", "Logo 2", "Logo 3", "Logo 4", "Logo 5");
        check(Area(single, 0) is var both && both.X0 < single.Width * .3 && both.X1 > single.Width * .7 && logos.LocalPoints.Count(p => p.X < logos.Width / 2) is 2 or 3 && Distinct(logos) == 5,
            "genel biçim: tek LED'li kulaklıkta iki yan birden yanıyor, çok LED'lide yanlara bölünüyor");
        var named = Model(DeviceType.Headset, "X", "Right Logo", "Left Logo", "Right Ring", "Left Ring");
        check(Side(named, 0) > .5 && Side(named, 1) < .5 && Side(named, 2) > .5 && Side(named, 3) < .5, "genel biçim: kulaklıkta yanı adında yazan LED o yanda");
        var mouse = Model(DeviceType.Mouse, "X", "Logo", "Scroll Wheel", "Underglow 1", "Underglow 2");
        var pad = Model(DeviceType.Gamepad, "Sony DualSense", "Lightbar");
        check(mouse.LocalPoints[1].Y < mouse.Height * .4 && mouse.LocalPoints[0].Y > mouse.Height * .6 && mouse.LedShapes[2].Form == LedForm.Stroke && pad.LedShapes[0].Form == LedForm.Stroke, "genel biçim: tekerlek, logo ve ışık çubuğu adındaki yerde");

        (string Name, KeyboardLook Look, double Width, int Keys)[] boards =
        {
            ("Razer Huntsman Elite", KeyboardLook.Dark, 22.5, 104), ("Ducky One 2 White", KeyboardLook.Light, 22.5, 104), ("Logitech G815", KeyboardLook.Slim, 22.5, 104), ("Logitech G915 TKL", KeyboardLook.Slim, 18.25, 87),
            ("Keychron Q1 75%", KeyboardLook.TwoTone, 16.25, 81), ("Keychron K6 65%", KeyboardLook.TwoTone, 16, 68), ("Razer Huntsman Mini Mercury", KeyboardLook.Light, 15, 61), ("Lenovo Legion 5", KeyboardLook.Slim, 22.5, 104),
        };
        static KeyboardForm Board(string name, DeviceType type, int leds) => KeyboardForm.For(new RgbDevice { Name = name, Type = type, ColorCount = leds, LedNames = Unnamed(leds) })!;
        var off = boards.Select(b => (b, Form: Board(b.Name, DeviceType.Keyboard, 0))).Where(x => x.Form.Look != x.b.Look || Math.Abs(x.Form.Keys.Max(k => k.X + k.W) - x.Form.Keys.Min(k => k.X) - x.b.Width) > .01 || x.Form.Keys.Count - x.b.Keys is not (0 or 1))
            .Select(x => $"{x.b.Name}: {x.Form.Look}, {x.Form.Keys.Count} tuş").ToList();
        check(off.Count == 0, "genel klavye: boyu ve görünüşü adından seçiliyor" + (off.Count > 0 ? " · " + string.Join(", ", off) : ""));
        var zones = (from b in boards from n in new[] { 1, 3, 5, 24 } select (Device: Model(DeviceType.Keyboard, b.Name, Unnamed(n)), Count: n)).ToList();
        check(zones.All(z => z.Device.RealLeds == z.Count && Inside(z.Device) && Distinct(z.Device) == z.Count && ProductImages.For(new ArtGeometry(z.Device)) is { DrawnLeds.Count: 0, Caps.Count: > 50 }), "genel klavye: tuş bildirmeyen klavyede LED'ler soldan sağa bölgelere dağılıyor, resmi var");
        var extra = KeyboardPlan.Full(false).Select(k => "Key: " + k.Names[0]).Concat(new[] { "Key: G1", "Key: G2", "Key: Media Mute", "Key: Media Play/Pause", "Key: Media Next", "Logo", "Light Bar 1" }).ToArray();
        var full = Model(DeviceType.Keyboard, "Corsair K95 RGB", extra);
        check(full.RealLeds == extra.Length && full.LedShapes.Take(109).All(s => s.IsKey) && full.LedShapes.Skip(109).All(s => !s.IsKey) && Colliding(full).Count == 0 && Fits(full) && full.LocalPoints[104].Y < full.LocalPoints[Led(full, "Key: 1")].Y,
            "genel klavye: dizilimde olmayan tuş gerçek tuş, logo ince ışık olarak üstte");
        check(KeyboardForm.For(full)!.Parts.All(p => p.File != "genel-medya") && Board("Corsair K95 RGB", DeviceType.Keyboard, 0).Parts.Any(p => p.File == "genel-medya"), "genel klavye: ortam tuşlarını kendisi bildirende ikinci takım çizilmiyor");
        var laptop = Model(DeviceType.Unknown, "Razer Blade 15", KeyboardPlan.Full(false, false).Select(k => "Key: " + k.Names[0]).ToArray());
        var tartarus = Model(DeviceType.Keypad, "Razer Tartarus V2", "Zone");
        check(laptop.ShapeName == T("laptop (generic drawing)") && laptop.RealLeds == 87 && tartarus.ShapeName == T("keypad (generic drawing)") && KeyboardForm.For(tartarus) is { Keys.Count: 19, Rest: > 0 } &&
              DeviceShapes.Picture(new Product { Key = "x", Name = "X", Type = DeviceType.Keyboard }) is { ShapeName: { } plain } && plain == T("keyboard (generic drawing)"), "genel klavye: dizüstü, tuş takımı ve ışığı bilinmeyen klavye");
    }

    static void Files(Action<bool, string> check)
    {
        var def = DeviceDefinitions.Parse("""
        { "name": "Test şeridi", "match": { "usb": ["1532:0c04"], "name": "Test" },
          "widthMm": 190.5, "heightMm": 38.1,
          // yorum satırı desteklenir
          "leds": [[19.05, 19.05], [38.1, 19.05], [57.15, 19.05]],
          "outline": [{ "kind": "rect", "x": 0, "y": 0, "w": 190.5, "h": 38.1, "r": 5 }], }
        """);
        const string pad = @"HID: \\?\HID#VID_1532&PID_0C04&MI_00#x";
        var dev = new RgbDevice { Name = "Test Pad", Location = pad, ColorCount = 4, Zones = { new RgbZone { Name = "s", LedCount = 4 } } };
        dev.BuildLayout();
        check(def.Match.Usb[0] == "1532:0C04" && DeviceDefinitions.Matches(def, dev), "tanım: USB kimliği ve ad ile eşleşiyor");
        check(!DeviceDefinitions.Matches(def, new RgbDevice { Name = "Başka", Location = pad, ColorCount = 4 }), "tanım: ad tutmazsa eşleşmiyor");
        check(DeviceDefinitions.Apply(def, dev) && dev.LocalPoints[1] == (2.0, 1.0) && Math.Abs(dev.Width - 10) < 1e-9 && dev.Outline.Count == 1 &&
              dev.ShapeName!.Contains("1 LED tanımsız") && dev.LocalPoints[3].Y > 2, "tanım: mm → hücre, tanımsız LED altta bir sıraya");

        var rich = DeviceDefinitions.Parse("""
        { "name": "Zengin", "match": { "name": "Zengin" }, "widthMm": 200, "heightMm": 100,
          "leds": [ { "x": 20, "y": 20, "kind": "circle", "w": 10 }, { "x": 50, "y": 20, "w": 20, "h": 10, "r": 2 }, { "d": "M80,10 H100 V30 H80 Z" }, { "d": "M110,20 H140", "width": 4 } ],
          "ledsByName": { "Logo": { "x": 180, "y": 80, "kind": "circle", "w": 8 } },
          "strips": [ { "zone": "Şerit", "d": "M10,90 H110", "width": 5, "gap": 2 } ],
          "outline": [ { "w": 200, "h": 100, "r": 6 }, { "kind": "fan", "x": 60, "y": 35, "w": 40 }, { "kind": "path", "d": "M0,50 H200", "style": "detail" } ] }
        """);
        var rd = new RgbDevice
        {
            Name = "Zengin cihaz", ColorCount = 10, LedNames = Enumerable.Range(0, 10).Select(i => i == 4 ? "Logo" : $"LED {i}").ToArray(),
            Zones = { new RgbZone { Name = "Üst", LedCount = 5 }, new RgbZone { Name = "Şerit 1", LedCount = 5 } },
        };
        rd.BuildLayout();
        bool ok = DeviceDefinitions.Apply(rich, rd);
        var s = rd.LedShapes;
        check(ok && rd.ShapeName == "Zengin" && s[0].Form == LedForm.Ellipse && s[1].Form == LedForm.Rect && s[2].Form == LedForm.Path && s[3].Form == LedForm.Stroke && Math.Abs(Mm(s[3].W) - 4) < .01 &&
              Math.Abs(Mm(rd.LocalPoints[2].X) - 90) < .01 && Math.Abs(Mm(rd.LocalPoints[4].X) - 180) < .01, "tanım: daire, dikdörtgen, yol, çizgi ve ada göre LED");
        check(Math.Abs(Mm(rd.LocalPoints[5].X) - 20) < .01 && Math.Abs(Mm(rd.LocalPoints[9].X) - 100) < .01 && s.Skip(5).All(x => x.Form == LedForm.Stroke) && !Overlap(Area(rd, 5), (Area(rd, 6).X0 + .2, 0, 99, 99)),
            "tanım: şeritteki 5 LED yol boyunca eşit aralıkla");
        check(rd.Outline.Count > 10 && rd.Outline.Any(o => o is { Kind: OutlineKind.Circle, Style: PartStyle.Recess } && Math.Abs(Mm(o.W) - 40) < .01) && rd.Outline.Count(o => o.Style == PartStyle.Detail) >= 11,
            "tanım: \"fan\" parçası kanatlarıyla çiziliyor");

        var lost = new List<string>();
        foreach (var (a, b) in DemoDevices.Create().Zip(DemoDevices.Create()))
        {
            DeviceShapes.Apply(a);
            bool applied = DeviceDefinitions.Apply(DeviceDefinitions.Parse(DeviceDefinitions.Serialize(DeviceDefinitions.FromDevice(a))), b);
            bool same = applied && a.RealLeds == b.RealLeds && Math.Abs(a.Width - b.Width) < .01 && Real(a).All(i =>
                Math.Abs(a.LocalPoints[i].X - b.LocalPoints[i].X) < .01 && Math.Abs(a.LocalPoints[i].Y - b.LocalPoints[i].Y) < .01 && a.LedShapes[i].Form == b.LedShapes[i].Form &&
                a.LedShapes[i].IsKey == b.LedShapes[i].IsKey && Area(a, i) is var x && Area(b, i) is var y && Math.Abs(x.X0 - y.X0) < .02 && Math.Abs(x.Y1 - y.Y1) < .02) && a.Outline.Count == b.Outline.Count;
            if (!same) lost.Add(a.Name);
        }
        check(lost.Count == 0, "tanım: 8 ürünün haritası dosyaya yazılıp geri okununca aynı kalıyor" + (lost.Count > 0 ? " · " + string.Join(", ", lost) : ""));

        var wrong = new[]
        {
            """{ "name": "x", "widthMm": 0, "heightMm": 1, "match": { "name": "x" }, "leds": [[1,1]] }""",
            """{ "name": "x", "widthMm": 9, "heightMm": 9, "match": { }, "leds": [[1,1]] }""",
            """{ "name": "x", "widthMm": 9, "heightMm": 9, "match": { "name": "x" } }""",
            """{ "name": "x", "widthMm": 9, "heightMm": 9, "match": { "name": "x" }, "leds": [[1]] }""",
            """{ "name": "x", "widthMm": 9, "heightMm": 9, "match": { "name": "x" }, "leds": [{ "kind": "circle", "w": 3 }] }""",
            """{ "name": "x", "widthMm": 9, "heightMm": 9, "match": { "name": "x" }, "leds": [{ "x": 1, "y": 1, "kind": "yıldız", "w": 3 }] }""",
            """{ "name": "x", "widthMm": 9, "heightMm": 9, "match": { "name": "x" }, "leds": [{ "d": "10,10 L5" }] }""",
            """{ "name": "x", "widthMm": 9, "heightMm": 9, "match": { "name": "x" }, "strips": [{ "d": "" }] }""",
            """{ "name": "x", "widthMm": 9, "heightMm": 9, "match": { "name": "x" }, "leds": [[1,1]], "outline": [{ "kind": "küp" }] }""",
            """{ "name": "x", "widthMm": 9, "heightMm": 9, "match": { "name": "x" }, "leds": [[1,1]], "outline": [{ "w": 3, "h": 3, "style": "altın" }] }""",
            """{ "name": "x", "widthMm": 9, "heightMm": 9, "match": { "name": "x" }, "keyboard": { "rows": [{ "keys": ["A:geniş"] }] } }""",
            """{ "name": "x", """, "[]", "null", "",
        };
        int rejected = wrong.Count(json => { try { DeviceDefinitions.Parse(json); return false; } catch (Exception) { return true; } });
        check(rejected == wrong.Length, $"tanım: {wrong.Length} hatalı dosyanın hepsi okunurken reddediliyor" + (rejected < wrong.Length ? $" ({rejected})" : ""));

        // kullanıcının dosyası hazır olanın yerine geçer
        string old = AppPaths.Data, dir = Path.Combine(Path.GetTempPath(), "raytopus-tanim-" + Guid.NewGuid().ToString("N"));
        try
        {
            AppPaths.Data = dir;
            Directory.CreateDirectory(DeviceDefinitions.UserFolder);
            File.WriteAllText(Path.Combine(DeviceDefinitions.UserFolder, "bozuk.json"), "{ bozuk");
            var mine = DeviceDefinitions.FromDevice(Razer(0x0C04));
            mine.Name = "Benim: Firefly?";
            var path = DeviceDefinitions.SaveUser(mine);
            check(File.Exists(path) && Path.GetFileName(path) == "Benim_ Firefly_.json" && Razer(0x0C04).ShapeName == "Benim: Firefly?" && DeviceDefinitions.Errors.Count == 1 && Razer(0x0099).ShapeName == "Razer Basilisk V3",
                "tanım: kullanıcının dosyası hazır olanın yerine geçiyor, bozuk dosya ötekileri engellemiyor");
            check(DeviceDefinitions.ChromaSlots(Razer(0x0C04)) is { Length: 20 }, "tanım: kullanıcının dosyasında Chroma sırası yoksa hazır tanımdaki kullanılıyor");
        }
        finally
        {
            AppPaths.Data = old;
            DeviceDefinitions.Reload();
            try { Directory.Delete(dir, true); } catch { }
        }
        // arayüz ve Chroma aynı anda sorunca
        int counts = 0;
        for (int round = 0; round < 10; round++)
        {
            DeviceDefinitions.Reload();
            var seen = new int[8];
            System.Threading.Tasks.Parallel.For(0, 8, i => seen[i] = DeviceDefinitions.All.Count);
            if (seen.Distinct().Count() == 1 && seen[0] >= 6) counts++;
        }
        check(counts == 10, "tanım: aynı anda okuyan iş parçacıkları hep tam listeyi görüyor");
    }

    static void Paths(Action<bool, string> check)
    {
        bool Near(double a, double b, double e = .001) => Math.Abs(a - b) < e;
        var box = VectorPath.Parse("M10,20 h5 v-5 l-5,0 z").Bounds();
        var circle = VectorPath.Parse("M0,10 A10,10 0 0 1 20,10 A10,10 0 0 1 0,10 Z");
        var cb = circle.Bounds();
        check(Near(box.X, 10) && Near(box.Y, 15) && Near(box.W, 5) && Near(box.H, 5), "yol: göreli komutlar");
        check(Near(cb.W, 20, .02) && Near(cb.H, 20, .1) && Near(circle.Flatten()[0].Length, 2 * Math.PI * 10, .1) && circle.Flatten()[0].Closed, "yol: yaylar gerçek daireye uyuyor");
        var moved = VectorPath.Parse("M1,1 C1,3 3,3 3,1 L5,1").Map(2, 10, -1);
        var again = VectorPath.Parse(moved.ToString());
        check(moved.Bounds() is var m && again.Bounds() is var n && Near(m.X, 12) && Near(m.Y, 1) && Near(m.W, 8) && Near(n.W, m.W) && Near(n.H, m.H), "yol: ölçekleme, kaydırma, metne çevirme");

        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var t = VectorPath.Parse("M1.5,2.5 L3.25-4");
            check(Near(t.Bounds().W, 1.75) && t.ToString() == "M1.5,2.5 L3.25,-4", "yol: ondalık ayırıcı Windows dilinden etkilenmiyor");
        }
        finally { CultureInfo.CurrentCulture = culture; }

        var wrong = new[] { "", "   ", "10,20", "M10", "M0,0 X5", "M0,0 L1,abc", "M0,0 L1,1 Z 5", "M0,0", "L1,1", "M0,0 A5,5 0 2 1 9,9", "M1e999,0 L1,1" };
        int caught = wrong.Count(p => { try { VectorPath.Parse(p); return false; } catch (FormatException) { return true; } });
        check(caught == wrong.Length, "yol: hatalı yazım anlaşılır hatayla reddediliyor");

        var square = VectorPath.Parse("M0,0 H10 V10 H0 Z").Flatten()[0];
        var corner = square.Slice(35, 45);
        check(Near(square.Length, 40) && corner[0] == (0, 5) && corner[^1] == (5, 0) && corner.Contains((0, 0)) && square.PointAt(-5) == square.PointAt(35) && Near(square.Project((10, 4)), 14) && Near(square.Project((99, 99)), 20),
            "yol: kapalı çizgide başlangıcın üzerinden geçen parça, en yakın nokta");
        var line = VectorPath.Parse("M0,0 H10").Flatten()[0];
        check(!line.Closed && line.PointAt(50) == (10, 0) && line.Slice(-5, 50) is [(0, 0), (10, 0)], "yol: açık çizgi uçta duruyor");
    }

    static void Legends(Action<bool, string> check)
    {
        check(KeyLegends.Name("Key: Space") == "Boşluk" && KeyLegends.Cap("Key: Space") == "" && KeyLegends.Name("Key: Left Shift") == "Sol Shift" && KeyLegends.Cap("Key: Left Shift") == "Shift" &&
              KeyLegends.Name("Key: Number Pad 7") == "Sayı takımı 7" && KeyLegends.Cap("Key: Number Pad 7") == "7" && KeyLegends.Cap("Key: Backspace") == KeyLegends.Back && KeyLegends.Cap("Key: F11") == "F11",
            "tuş yazıları: özel tuşlar Türkçe adlarıyla");
        string expected = System.Globalization.CultureInfo.CurrentCulture.Name;
        string g = KeyLegends.Cap("Key: ["), a = KeyLegends.Cap("Key: Q");
        check(a.Length == 1 && a == a.ToUpperInvariant() && g.Length >= 1 && KeyLegends.Name("Key: [") == g, $"tuş yazıları: harfler etkin Windows düzeninden ([ tuşu: {g}, Q tuşu: {a}, dil: {expected})");
        var all = KeyboardPlan.Full(true).Concat(KeyboardPlan.Full(false)).SelectMany(s => s.Names).Distinct().ToList();
        check(all.All(n => KeyLegends.Cap(n) is { Length: <= 6 } && KeyLegends.Name(n).Length > 0), $"tuş yazıları: {all.Count} tuş adının hepsinin yazısı var ve tuşa sığıyor");
        check(KeyLegends.Cap("") == "" && KeyLegends.Name("Key: Bilinmeyen Tuş") == "Bilinmeyen Tuş" && KeyLegends.Cap("Key: Bilinmeyen Tuş") == "Bili", "tuş yazıları: tanınmayan ad olduğu gibi");
    }

    // rastgele cihazlarla çizim düşmemeli
    static void AnyDevice(Action<bool, string> check)
    {
        const int rounds = 3000;
        var rnd = new Random(20261224);
        var types = Enum.GetValues<DeviceType>();
        string[] pool = { "", "Logo", "Scroll Wheel", "Key: A", "Key: Enter", "Key: \\ (ANSI)", "Header 1", "LED", "Key: Fn", "Strip" };
        string[] brands = { "", "Corsair", "Razer", "ASUS", "MSI" }, models = Known.Select(k => k.Name).Concat(new[] { "SteelSeries Apex Pro", "Logitech G815", "Razer Blade 15", "Razer Tartarus", "Keychron K6 65%", "Corsair K70 White" }).ToArray();
        string? broken = null;
        for (int r = 0; r < rounds && broken == null; r++)
        {
            int zoneCount = rnd.Next(0, 5);
            var zones = Enumerable.Range(0, zoneCount).Select(z =>
            {
                int n = rnd.Next(5) switch { 0 => 0, 1 => 1, 2 => rnd.Next(2, 12), 3 => 34 * rnd.Next(1, 4), _ => rnd.Next(1, 140) };
                bool matrix = n > 0 && rnd.Next(4) == 0, resizable = !matrix && rnd.Next(3) == 0;
                int mw = matrix ? rnd.Next(1, 24) : 0, mh = matrix ? n / mw + 1 : 0;
                return new RgbZone
                {
                    Name = $"{pool[rnd.Next(pool.Length)]} {z}", Type = rnd.Next(3), LedCount = n, LedsMin = resizable ? 0 : n, LedsMax = resizable ? 200 : n, MatrixWidth = mw, MatrixHeight = mh,
                    Matrix = matrix ? Enumerable.Range(0, mw * mh).Select(i => rnd.Next(6) == 0 ? 0xFFFFFFFF : (uint)rnd.Next(n + 2)).ToArray() : null,
                };
            }).ToList();
            int total = Math.Max(0, zones.Sum(z => z.LedCount) + rnd.Next(4) switch { 0 => rnd.Next(-3, 4), _ => 0 }); // bölge toplamı LED sayısını tutmayabilir
            var backend = rnd.Next(3) == 0 ? DeviceBackend.Icue : DeviceBackend.OpenRgb;
            var d = new RgbDevice
            {
                Backend = backend, Name = rnd.Next(2) == 0 ? models[rnd.Next(models.Length)] : brands[rnd.Next(brands.Length)] + " cihaz", Vendor = brands[rnd.Next(brands.Length)], Type = types[rnd.Next(types.Length)], ColorCount = total, Zones = zones,
                LedNames = rnd.Next(3) == 0 ? Array.Empty<string>() : Enumerable.Range(0, Math.Max(0, total + rnd.Next(-2, 3))).Select(_ => pool[rnd.Next(pool.Length)]).ToArray(),
            };
            if (backend == DeviceBackend.Icue)
            {
                d.SetShape(Enumerable.Range(0, total).Select(_ => (rnd.NextDouble() * 20, rnd.NextDouble() * 8)).ToArray(), 20, 8);
                d.SaveBase();
            }
            var opt = new ShapeOptions
            {
                Reverse = rnd.Next(2) == 0, ZoneFans = rnd.Next(2) == 0 ? null : zones.GroupBy(z => z.Name).ToDictionary(z => z.Key, _ => rnd.Next(0, 13)),
                Custom = rnd.Next(6) == 0 ? Enumerable.Range(0, rnd.Next(2) == 0 ? total * 2 : 3).Select(_ => rnd.NextDouble() * 10).ToArray() : null,
            };
            try
            {
                DeviceShapes.Apply(d, opt);
                var used = d.Groups.SelectMany(g => g.Leds).ToList();
                bool good = d.LocalPoints.Length == total && d.LedShapes.Length == (total == 0 ? d.LedShapes.Length : total) && double.IsFinite(d.Width + d.Height) && d.Width < 500 && d.Height < 500 &&
                            d.LocalPoints.All(p => p.X >= -.001 && p.Y >= -.001 && p.X <= d.Width + .001 && p.Y <= d.Height + .001) &&
                            d.LedShapes.All(s => s.Path == null || VectorPath.Parse(s.Path).Flatten().Count > 0) && used.Distinct().Count() == used.Count && used.All(i => i >= 0 && i < total);
                if (good && total > 0) DeviceDefinitions.Parse(DeviceDefinitions.Serialize(DeviceDefinitions.FromDevice(d)));
                if (!good) broken = $"{d.Type}, {backend}, {total} LED, bölgeler {string.Join("+", zones.Select(z => z.LedCount))}, tur {r}";
            }
            catch (Exception ex) { broken = $"{d.Type}, {backend}, {total} LED, tur {r}: {ex.GetType().Name} {ex.Message} {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}"; }
        }
        check(broken == null, $"rastgele {rounds} cihaz: harita hiç hata vermiyor, LED'ler sınır içinde" + (broken != null ? " · " + broken : ""));
    }
}
