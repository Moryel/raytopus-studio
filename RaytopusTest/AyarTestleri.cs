using RaytopusStudio.Core;
using RaytopusStudio.Core.Cooling;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Kraken;
using RaytopusStudio.Core.Native;
using RaytopusStudio.Core.Peripherals;

static class AyarTestleri
{
    public static async Task Run(Action<bool, string> Check)
    {
        Model(Check);
        Razer(Check);
        Logitech(Check);
        await Service(Check);
        await SteelSeriesAyarTestleri.Run(Check);
        await Trial(Check);
        Gpu(Check);
        Kraken(Check);
        Board(Check);
        ProductList(Check);
    }

    static string Hex(IEnumerable<byte> b) => string.Join(" ", b.Select(x => x.ToString("X2")));
    static string Ids(IEnumerable<DeviceOption> o) => string.Join(",", o.Select(x => x.Id));

    static string? Put(ISettingsSource s, string id, params int[] v)
    {
        var o = s.Read().First(x => x.Id == id);
        if (o.Validate(v) is { } bad) return bad;
        if (s.Write(o, v) is { } refused) return refused;
        return s.Read().First(x => x.Id == id).Value.SequenceEqual(v) ? null : "geri okunan değer farklı";
    }

    static void Model(Action<bool, string> Check)
    {
        var dpi = new DeviceOption { Id = "dpi", Group = "g", Name = "DPI", Kind = OptionKind.Number, Value = new[] { 800 }, Min = 100, Max = 26000, Step = 50, Unit = "DPI" };
        Check(dpi.Validate(new[] { 1600 }) == null && dpi.Validate(new[] { 26000 }) == null && dpi.Validate(new[] { 26050 }) != null && dpi.Validate(new[] { 50 }) != null
              && dpi.Validate(new[] { 1610 }) != null && dpi.Validate(new[] { 800, 800 }) != null && dpi.Validate(Array.Empty<int>()) != null,
            "Ayar: DPI sınırları (100 – en yüksek, 50'nin katı)");
        var stages = dpi with { Kind = OptionKind.Stages };
        Check(stages.Validate(new[] { 2, 400, 400, 800, 800 }) == null && stages.Validate(new[] { 3, 400, 400, 800, 800 }) != null && stages.Validate(new[] { 1 }) != null
              && stages.Validate(new[] { 1, 400, 400, 800 }) != null && stages.Validate(new[] { 1, 400, 27000 }) != null
              && stages.Validate(Enumerable.Repeat(400, 12).Prepend(1).ToArray()) != null,
            "Ayar: DPI kademeleri en çok 5, etkin kademe listede, her değer sınırlarda");
        var rate = new DeviceOption { Id = "polling", Group = "g", Name = "Hız", Kind = OptionKind.Choice, Value = new[] { 1000 }, Choices = new OptionChoice[] { new(125, "125 Hz"), new(500, "500 Hz"), new(1000, "1000 Hz") } };
        Check(rate.Validate(new[] { 500 }) == null && rate.Validate(new[] { 8000 }) != null && rate.Validate(new[] { 750 }) != null, "Ayar: listede olmayan yoklama hızı reddediliyor");
        Check((rate with { Locked = "kapalı" }).Validate(new[] { 500 }) == "kapalı", "Ayar: kilitli ayar nedenini söylüyor");
        var curve = new DeviceOption { Id = "c", Group = "g", Name = "Eğri", Kind = OptionKind.Curve, Value = new[] { 40, 30, 85, 100 }, Min = 30, FullFrom = 85, MaxCount = 4 };
        Check(curve.Validate(new[] { 40, 30, 85, 100 }) == null && curve.Validate(new[] { 40, 20, 85, 100 }) != null && curve.Validate(new[] { 40, 60, 60, 50, 85, 100 }) != null
              && curve.Validate(new[] { 40, 30, 90, 100 }) != null && curve.Validate(new[] { 60, 30, 40, 40, 85, 100 }) != null && curve.Validate(new[] { 40, 30 }) != null
              && curve.Validate(new[] { 10, 30, 20, 30, 30, 30, 40, 30, 85, 100 }) != null,
            "Ayar: eğride alt sınır, düşüş yasağı, tam hız sıcaklığı, sıra ve nokta sayısı denetleniyor");
        Check(DeviceOption.CurveAt(new[] { 40, 30, 80, 100 }, 60) == 65 && DeviceOption.CurveAt(new[] { 40, 30, 80, 100 }, 20) == 30 && DeviceOption.CurveAt(new[] { 40, 30, 80, 100 }, 95) == 100,
            "Ayar: eğri noktalar arasında doğrusal, dışında sabit");
        Check(dpi.Text == "800 DPI" && rate.Text == "1000 Hz" && stages.Format(new[] { 2, 400, 400, 800, 1600 }) == "400 / 800×1600 · etkin 2" && (dpi with { Unit = "%" }).Format(new[] { 40 }) == "%40",
            "Ayar: okunur değer metinleri");
    }

    static void Razer(Action<bool, string> Check)
    {
        var port = DemoRazer.Mouse();
        var mouse = new RazerSettings(new RazerHid(port, 0x1F), 26000, keyboard: false);
        var list = mouse.Read();
        Check(Ids(list) == "dpi,stages,polling,wheel.mode,wheel.reel,wheel.accel", $"Razer: farenin ayarları cihaza sorularak bulunuyor ({Ids(list)})");
        Check(port.Writes.Count == 0, "Razer: okumak hiçbir şey yazmıyor");
        Check(list.First(o => o.Id == "polling").Choices.All(c => c.Value <= 1000), "Razer: 8000 Hz yalnızca destekleyen farede sunuluyor");

        Check(Put(mouse, "dpi", 1600) == null && port.Writes is [(0x04, 0x05, { } d)] && Hex(d) == "01 06 40 06 40 00 00", $"Razer: DPI komutu ({Hex(port.Writes[^1].Args)})");
        port.Writes.Clear();
        Check(Put(mouse, "stages", 3, 400, 400, 800, 800, 3200, 1600) == null && port.Writes is [(0x04, 0x06, { } t), (0x04, 0x05, { } a)]
              && Hex(t.Take(24)) == "01 03 03 01 01 90 01 90 00 00 02 03 20 03 20 00 00 03 0C 80 06 40 00 00" && t.Length == 0x26 && t.Skip(24).All(b => b == 0)
              && Hex(a) == "01 0C 80 06 40 00 00",
            "Razer: DPI kademeleri tek komutta yazılıyor, etkin kademe hemen geçerli oluyor");
        port.Writes.Clear();
        Check(Put(mouse, "polling", 500) == null && port.Writes is [(0x00, 0x05, [0x02])], "Razer: yoklama hızı 500 Hz");
        port.Writes.Clear();
        Check(Put(mouse, "wheel.mode", 1) == null && Put(mouse, "wheel.reel", 0) == null && Put(mouse, "wheel.accel", 1) == null
              && string.Join("|", port.Writes.Select(w => $"{w.Class:X2}{w.Command:X2} {Hex(w.Args)}")) == "0214 01 01|0217 01 00|0216 01 01",
            "Razer: tekerleğin dönüşü, kendiliğinden serbest kalması ve ivmesi");
        port.Deaf = true;
        Check(Put(mouse, "dpi", 800) == "geri okunan değer farklı", "Razer: cihaz \"tamam\" deyip uygulamazsa geri okuma yakalıyor");
        port.Deaf = false;

        var fastPort = DemoRazer.Mouse(hyper: true, battery: 60);
        var fast = new RazerSettings(new RazerHid(fastPort, 0x1F), 30000, keyboard: false);
        list = fast.Read();
        Check(list.First(o => o.Id == "polling").Choices.Any(c => c.Value == 8000) && list.Any(o => o.Id == "idle") && fast.Battery() is { Percent: 60, Charging: false },
            "Razer: HyperPolling destekleyen kablosuz farede 8000 Hz, uyku süresi ve pil");
        Check(Put(fast, "polling", 8000) == null && string.Join("|", fastPort.Writes.Select(w => $"{w.Class:X2}{w.Command:X2} {Hex(w.Args)}")) == "0040 00 01|0040 01 01",
            "Razer: 8000 Hz hem fareye hem alıcısına yazılıyor");
        fastPort.Writes.Clear();
        Check(Put(fast, "idle", 10) == null && fastPort.Writes is [(0x07, 0x03, [0x02, 0x58])], "Razer: uyku süresi dakikadan saniyeye çevriliyor");

        fastPort.Writes.Clear();
        Check(list.First(o => o.Id == "battery.low") is { First: 15 } && Put(fast, "battery.low", 20) == null && fastPort.Writes is [(0x07, 0x01, [0x33])]
              && Put(fast, "battery.low", 30) != null && Put(fast, "battery.low", 12) != null && fastPort.Writes.Count == 1, "Razer: düşük pil uyarısı %5 ile %25 arasında yazılıyor");
        var steps = new[] { 5, 10, 15, 20, 25 };
        Check(steps.All(p => Put(fast, "battery.low", p) == null) && string.Join(" ", fastPort.Writes.Skip(1).Select(w => Hex(w.Args))) == "0C 19 26 33 3F", "Razer: pil uyarısının her adımı aynen geri okunuyor");

        var mice = RazerModel.All.Where(m => m.Type == DeviceType.Mouse).ToList();
        var unlimited = mice.Where(m => RazerModel.MaxDpi(m.Pid) == null).Select(m => m.Name).ToList();
        Check(unlimited is ["Razer Mamba Hyperflux (Wired)", "Razer Naga Classic"] && mice.All(m => RazerModel.MaxDpi(m.Pid) is null or >= 5000 and <= 50000), $"Razer: {mice.Count} farenin DPI sınırı biliniyor, bilinmeyen: {string.Join(", ", unlimited)}");
        Check(RazerModel.MaxDpi(0x0099) == 26000 && RazerModel.MaxDpi(0x00C1) == 35000 && RazerModel.MaxDpi(0x0071) == 6400 && RazerModel.MaxDpi(0x0FFF) == null, "Razer: DPI sınırı modele göre değişiyor");

        var keys = DemoRazer.Keyboard();
        var keyboard = new RazerSettings(new RazerHid(keys, 0x1F), 0, keyboard: true);
        Check(Ids(keyboard.Read()) == "game" && Put(keyboard, "game", 1) == null && keys.Writes is [(0x03, 0x00, [0x01, 0x08, 0x01])], "Razer: klavyede yalnızca oyun kipi");
    }

    static void Logitech(Action<bool, string> Check)
    {
        var range = LogitechSettings.ParseDpiList(new byte[] { 0x00, 0xC8, 0xE0, 0x32, 0x1F, 0x40, 0, 0, 9, 9 });
        var fixedList = LogitechSettings.ParseDpiList(new byte[] { 0x01, 0x90, 0x03, 0x20, 0x06, 0x40, 0, 0 });
        Check(range is { Min: 200, Max: 8000, Step: 50 } && fixedList is { Step: 0 } && fixedList.Values.SequenceEqual(new[] { 400, 800, 1600 }) && LogitechSettings.ParseDpiList(new byte[4]) == null,
            "Logitech: DPI aralığı ve tek tek DPI listesi okunuyor");
        var mx = new DemoLogitech();
        using var ch = mx.Open();
        var s = new LogitechSettings(ch, 1);
        var list = s.Read();
        Check(Ids(list) == "dpi,wheel.mode,wheel.shift,wheel.speed,wheel.force,wheel.invert,thumb.invert,haptic", $"Logitech: MX Master'ın ayarları ({Ids(list)})");
        Check(mx.Writes.Count == 0, "Logitech: okumak hiçbir şey yazmıyor");
        Check(Put(s, "dpi", 1600) == null && mx.Dpi == 1600 && s.Read().First(o => o.Id == "dpi").Validate(new[] { 1625 }) != null, "Logitech: DPI yazıldı, adım dışı değer reddedildi");
        Check(Put(s, "wheel.shift", 0) == null && mx.Shift[1] == 0xFF && s.Read().All(o => o.Id != "wheel.speed") && Put(s, "wheel.shift", 1) == null && mx.Shift[1] == 16,
            "Logitech: SmartShift kapanıp açılınca eski hızına dönüyor");
        Check(Put(s, "wheel.speed", 30) == null && Put(s, "wheel.force", 80) == null && Put(s, "wheel.mode", 1) == null && mx.Shift is [1, 30, 80], "Logitech: tekerleğin değerleri birbirini bozmuyor");
        mx.Writes.Clear();
        Check(Put(s, "wheel.invert", 1) == null && Hex(mx.Writes[^1].Args) == "0C" && Put(s, "wheel.invert", 0) == null && Hex(mx.Writes[^1].Args) == "08",
            "Logitech: yön ters çevrilirken tekerleğin öteki bayrakları korunuyor");
        Check(Put(s, "thumb.invert", 1) == null && Put(s, "haptic", 0) == null && Hex(mx.Writes[^1].Args) == "00 32" && Put(s, "haptic", 75) == null && Hex(mx.Writes[^1].Args) == "01 4B",
            "Logitech: yan tekerlek yönü ve titreşim gücü");
    }

    static async Task Service(Action<bool, string> Check)
    {
        var pro = new UsbDeviceInfo("1532", "00C1", "Razer", "Razer Viper V3 Pro", "x");
        var old = new UsbDeviceInfo("1532", "0071", "Razer", "Razer DeathAdder Essential", "y");
        var asked = new List<DemoRazer>();
        using (var other = new PeripheralService(() => new[] { pro, old }, () => Array.Empty<RgbDevice>(), _ => null)
               { OpenRazer = (pid, tid) => { var m = DemoRazer.Mouse(battery: pid == 0x00C1 ? 60 : null); lock (asked) asked.Add(m); return new RazerHid(m, tid); }, OpenLogitech = _ => null })
        {
            other.Start();
            PeripheralInfo? Of(UsbDeviceInfo u) => other.Devices.FirstOrDefault(d => d.Key == "razer|" + u.Id);
            Check(await Bekle.UntilAsync(() => other.Devices.Count == 2, 5000) && Of(pro)?.Option("dpi")?.Max == 35000 && Of(old)?.Option("dpi")?.Max == 6400 && Of(pro)!.Note != null,
                "Hizmet: denenmemiş farede modelin kendi DPI sınırı ve denenmedi notu var");
            Check(other.Set("razer|" + old.Id, "dpi", 8000) != null && other.Set("razer|" + pro.Id, "dpi", 30000) == null, "Hizmet: aynı DPI birinde reddediliyor, ötekine yazılıyor");
            lock (asked) Check(asked.Sum(m => m.Writes.Count) == 1, "Hizmet: denenmemiş fareye kendiliğinden hiçbir şey yazılmıyor");
        }

        var usb = DemoHardware.UsbDevices.Where(u => u.Id is "1532:0099" or "046D:C548").ToList();
        var razer = DemoRazer.Mouse();
        var mx = new DemoLogitech();
        PeripheralService Make(bool readOnly = false) => new(() => usb, () => Array.Empty<RgbDevice>(), _ => null)
        {
            ReadOnly = readOnly, OpenRazer = (_, tid) => new RazerHid(razer, tid), OpenLogitech = _ => mx.Open(),
        };
        const string Basilisk = "razer|1532:0099", Mx = "logi|046D:C548|1";
        var saved = new List<string>();
        using (var ps = Make())
        {
            ps.Changed += (key, id, v) => { lock (saved) saved.Add($"{key} {id}={string.Join(",", v)}"); };
            ps.Start();
            PeripheralInfo? Mouse(string key) => ps.Devices.FirstOrDefault(d => d.Key == key);
            Check(await Bekle.UntilAsync(() => ps.Devices.Count == 2, 5000) && Mouse(Mx) is { Name: "MX Master 4", Battery: 80, Dpi: 1000 } && Mouse(Basilisk) is { Summary: "800 DPI · 1000 Hz", Note: null },
                $"Hizmet: iki farenin ayarları okundu ({string.Join(" | ", ps.Devices.Select(d => d.Name + " " + d.Summary))})");
            Check(ps.Set(Basilisk, "dpi", 1600) == null && Mouse(Basilisk)!.Dpi == 1600 && ps.Set(Basilisk, "polling", 8000) != null && ps.Set(Basilisk, "dpi", 30000) != null
                  && ps.Set("yok", "dpi", 800) != null && ps.Set(Basilisk, "yok", 1) != null,
                "Hizmet: geçerli değer yazıldı, geçersiz değer ve bilinmeyen cihaz reddedildi");
            razer.Deaf = true;
            Check(ps.Set(Basilisk, "dpi", 3200)?.Contains("1600 DPI") == true, "Hizmet: uygulanmayan ayar kullanıcıya bildiriliyor");
            razer.Deaf = false;
            Check(ps.Set(Mx, "dpi", 1600) == null && ps.Set(Mx, "wheel.mode", 1) == null && ps.Set(Mx, "wheel.speed", 25) == null && mx.Dpi == 1600,
                "Hizmet: MX Master'a DPI ve tekerlek ayarı yazıldı");
            lock (saved) Check(string.Join("|", saved) == "logi|MX Master 4 dpi=1600|logi|MX Master 4 wheel.speed=25",
                $"Hizmet: yalnızca cihazın unuttuğu ayarlar saklanıyor ({string.Join("|", saved)})");

            mx.Sleep();
            ps.Refresh();
            Check(await Bekle.UntilAsync(() => Mouse(Mx) is { Online: false }, 5000) && Mouse(Mx)!.Dpi == 1600, "Hizmet: uykudaki farenin son ayarları görünmeye devam ediyor");
            Check(ps.Set(Mx, "dpi", 2400) == null && Mouse(Mx)!.Dpi == 2400 && ps.Set(Mx, "wheel.mode", 0) != null, "Hizmet: fare uykudayken seçilen DPI saklanıyor, anlık durum değiştirilemiyor");
            mx.Wake();
            Check(await Bekle.UntilAsync(() => mx.Dpi == 2400 && mx.Shift[1] == 25, 5000), $"Hizmet: fare uyanınca saklanan ayarlar kendiliğinden yazıldı (DPI {mx.Dpi}, eşik {mx.Shift[1]})");
            Check(await Bekle.UntilAsync(() => Mouse(Mx) is { Online: true, Dpi: 2400 }, 5000), "Hizmet: uyanan fare yeniden çevrimiçi");

            usb = new();
            ps.Refresh();
            Check(await Bekle.UntilAsync(() => ps.Devices.Count == 0 && razer.Disposed, 5000), "Hizmet: çıkarılan cihaz listeden düşüyor, kanalı kapanıyor");
        }

        usb = DemoHardware.UsbDevices.Where(u => u.Id == "046D:C548").ToList();
        mx = new DemoLogitech();
        var wanted = new Dictionary<string, Dictionary<string, int[]>> { ["logi|MX Master 4"] = new() { ["dpi"] = new[] { 3200 }, ["wheel.shift"] = new[] { 0 }, ["wheel.speed"] = new[] { 40 }, ["haptic"] = new[] { 999 } } };
        using (var ps = Make())
        {
            ps.LoadWanted(wanted);
            ps.Start();
            Check(await Bekle.UntilAsync(() => mx.Dpi == 3200 && mx.Shift[1] == 0xFF, 5000) && mx.Writes.All(w => w.Feature != LogitechHidpp.FeatureHaptic),
                "Hizmet: Raytopus açılınca saklanan ayarlar geri yazılıyor, geçersiz kayıt yok sayılıyor");
        }
        mx = new DemoLogitech();
        using (var ps = Make(readOnly: true))
        {
            ps.LoadWanted(wanted);
            ps.Start();
            await Bekle.UntilAsync(() => ps.Devices.Count == 1, 5000);
            Check(ps.Set(Mx, "dpi", 800) != null && mx.Writes.Count == 0 && ps.Devices.Count == 1, "Hizmet: deneme çalıştırması hiçbir cihaza yazmıyor");
        }

        // tarama okuduktan sonra, yayımlamadan önce ayar değişir
        (razer, mx) = (DemoRazer.Mouse(), new DemoLogitech());
        usb = DemoHardware.UsbDevices.Where(u => u.Id is "1532:0099" or "046D:C548").ToList();
        Action? during = null;
        using (var ps = new PeripheralService(() => usb, () => { Interlocked.Exchange(ref during, null)?.Invoke(); return Array.Empty<RgbDevice>(); }, _ => null)
               { OpenRazer = (_, tid) => new RazerHid(razer, tid), OpenLogitech = _ => mx.Open() })
        {
            ps.Start();
            await Bekle.UntilAsync(() => ps.Devices.Count == 2, 5000);
            var before = ps.Devices;
            string? first = "yazılmadı", second = "yazılmadı";
            during = () => { first = ps.Set(Basilisk, "dpi", 2400); second = ps.Set(Mx, "dpi", 2400); };
            ps.Refresh();
            bool published = await Bekle.UntilAsync(() => ps.Devices != before, 5000);
            Check(published && first == null && second == null && ps.Devices.Count == 2 && ps.Devices.All(d => d.Dpi == 2400),
                $"Hizmet: okuma sürerken yazılan ayar, okuma bitince eski değerine dönmüyor ({string.Join(" | ", ps.Devices.Select(d => d.Summary))})");
        }
    }

    static async Task Trial(Action<bool, string> Check)
    {
        using var ps = DemoHardware.Peripherals();
        ps.Start();
        await Bekle.UntilAsync(() => ps.Devices.Count >= 3, 5000);
        var said = new List<string>();
        bool all = true;
        foreach (var d in ps.Devices.ToList())
            all &= AyarDenemesi.Run(d.Name, () => ps.Devices.First(x => x.Key == d.Key).Options, (id, v) => ps.Set(d.Key, id, v), said.Add);
        int tried = said.Count(s => s.Contains("yazıldı, geri okundu"));
        Check(all && tried >= 12 && said.All(s => s.EndsWith("değerinde")), $"Deneme: örnek farelerde ve klavyede {tried} ayar değiştirildi, hepsi eski değerine döndü ({said.FirstOrDefault(s => !s.EndsWith("değerinde"))})");

        var card = new GpuControl(new DemoGpu(), new(on: true));
        card.Tick(50);
        said.Clear();
        var tops = card.Read().Where(o => o.Kind == OptionKind.Number).ToDictionary(o => o.Id, o => o.First);
        bool raised = false;
        Check(AyarDenemesi.Run("Kart", card.Read, (id, v) => { raised |= tops.TryGetValue(id, out int top) && v[0] > top; return card.Write(card.Read().First(o => o.Id == id), v); }, said.Add)
              && said.Count(s => s.Contains("yazıldı")) == 4 && tops.Count == 2 && !raised,
            $"Deneme: örnek ekran kartında fan, güç ve sıcaklık sınırı; hiçbir sınır yükseltilmedi ({said.Count} satır)");

        said.Clear();
        var noRight = new GpuControl(new DemoGpu(), new(on: true)) { Allowed = () => false };
        Check(!AyarDenemesi.Run("Kart", noRight.Read, (id, v) => throw new InvalidOperationException("yazılmamalıydı"), said.Add) && said is [var only] && only.Contains("denenmedi"),
            "Deneme: kilitli cihazda hiçbir şey yazılmıyor, nedeni söyleniyor");

        int[] a = { 0 }, b = { 0 };
        int writes = 0;
        DeviceOption Of(string id, int[] v) => new() { Id = id, Group = "g", Name = id, Kind = OptionKind.Switch, Value = v.ToArray() };
        said.Clear();
        bool ok = AyarDenemesi.Run("Bozuk", () => new[] { Of("a", a), Of("b", b) }, (id, v) =>
        {
            if (++writes > 1) return "reddetti";
            (id == "a" ? a : b)[0] = v[0];
            return null;
        }, said.Add);
        Check(!ok && b[0] == 0 && said.Count == 1 && said[0].EndsWith("DÖNMEDİ"), "Deneme: geri dönmeyen ayar bildiriliyor ve deneme orada duruyor");
    }

    static void Gpu(Action<bool, string> Check)
    {
        long now = 0;
        var card = new DemoGpu();
        var gpu = new GpuControl(card, new(on: true)) { Clock = () => now };
        void Tick(double? t, int ms = 1000) { now += ms; gpu.Tick(t); }
        string Fans() => string.Join(",", card.Fans.Select(f => f?.ToString() ?? "kart"));

        Tick(50);
        Check(Ids(gpu.Read()) == "fan.mode,power,temp" && card.Fans.Count == 0, "Ekran kartı: Raytopus dokunulmadıkça fana karışmıyor");
        Check(Put(gpu, "fan.mode", 1) == null && Put(gpu, "fan.level", 40) == null && card.Fans[^1] == 40 && Put(gpu, "fan.level", 20) != null, $"Ekran kartı: sabit hız, %30'un altı reddediliyor ({Fans()})");
        Tick(80);
        int warm = card.Fans[^1]!.Value;
        Tick(86);
        Check(warm == 80 && card.Fans[^1] == 100, $"Ekran kartı: sabit hız seçiliyken bile 75 °C'den sonra hızlanıyor, 85 °C'de %100 ({Fans()})");
        int writes = card.Fans.Count;
        Tick(60);
        bool held = card.Fans.Count == writes;
        Tick(60, 5000);
        Check(held && card.Fans[^1] == 40, $"Ekran kartı: soğuyunca fan hemen değil, 5 sn sonra yavaşlıyor ({Fans()})");
        writes = card.Fans.Count;
        for (int i = 0; i < 30; i++) Tick(60 + i % 2);
        Check(card.Fans.Count == writes, "Ekran kartı: sıcaklık oynarken karta boşuna yazılmıyor");
        Tick(null); Tick(null);
        bool still = card.Fans[^1] == 40;
        Tick(null);
        Check(still && card.Fans[^1] == null, "Ekran kartı: sıcaklık okunamazsa fan karta geri veriliyor");
        Tick(60);
        Check(card.Fans[^1] == 40, "Ekran kartı: sıcaklık geri gelince ayar sürüyor");
        card.FanManual = false; // sürücü sıfırlandı
        writes = card.Fans.Count;
        Tick(60, 11_000);
        Check(card.Fans.Count == writes + 1 && card.Fans[^1] == 40, "Ekran kartı: sürücü sıfırlanınca fan ayarı yeniden yazılıyor");

        Check(Put(gpu, "fan.mode", 2) == null && Put(gpu, "fan.curve", 40, 35, 85, 100) == null && gpu.Target(40) == 35 && gpu.Target(85) == 100 && Put(gpu, "fan.curve", 40, 35, 80, 60) != null,
            "Ekran kartı: kendi eğrisi çalışıyor, 85 °C'de %100 olmayan eğri reddediliyor");
        gpu.Release();
        bool given = card.Fans[^1] == null;
        writes = card.Fans.Count;
        Tick(90);
        bool quiet = card.Fans.Count == writes;
        gpu.Resume();
        Tick(50);
        Check(given && quiet && card.Fans[^1] is >= 35, "Ekran kartı: uykuda ve çıkışta fan kartın, uyanınca ayar geri geliyor");
        Check(Put(gpu, "fan.mode", 0) == null && card.Fans[^1] == null, "Ekran kartı: \"Kart yönetir\" seçilince kontrol hemen karta dönüyor");
        Check(Put(gpu, "power", 80) == null && Put(gpu, "temp", 75) == null && Put(gpu, "power", 120) != null && Put(gpu, "temp", 95) != null, "Ekran kartı: güç ve sıcaklık sınırı kartın izin verdiği aralıkta");

        card.Refuse = GpuControl.NeedsAdminStatus;
        var refused = Put(gpu, "fan.mode", 1);
        Check(refused?.Contains("yönetici") == true && gpu.NeedsAdmin && gpu.Read().First(o => o.Id == "fan.mode").First == 0, "Ekran kartı: izin yoksa nedeni söyleniyor, ayar eski hâlinde kalıyor");

        bool admin = false;
        var plain = new DemoGpu();
        var shut = new GpuControl(plain, new(on: true)) { Allowed = () => admin, Clock = () => now };
        string Why() => shut.Read()[0].Locked ?? "";
        shut.Tick(45);
        bool clean = shut.NeedsAdmin && Why().Contains("yönetici") && !Why().Contains("saklı") && !Why().Contains("sabit hızda");
        shut.Load(new Dictionary<string, int[]> { ["fan.mode"] = new[] { 1 }, ["fan.level"] = new[] { 45 }, ["power"] = new[] { 85 } });
        shut.Tick(45);
        Check(clean && plain.Fans.Count == 0 && plain.Power()!.Value.Now == 100 && Ids(shut.Read()) == "fan.mode,power,temp" && shut.Read().All(o => o.Locked != null)
              && shut.Read()[0].First == 0 && Why().Contains("saklı") && Put(shut, "power", 90)?.Contains("yönetici") == true,
            "Ekran kartı: yönetici izni yokken karta yazılmıyor, ayarlar nedeniyle birlikte kilitli");
        plain.FanManual = true;
        Check(shut.Read()[0].First == 1 && Why().Contains("sabit hızda"), "Ekran kartı: izin yokken fan sabit hızda kalmışsa sayfa bunu söylüyor");
        plain.FanManual = false;
        admin = true;
        shut.Tick(45);
        Check(plain.Fans is [45] && plain.Power()!.Value.Now == 85 && !shut.NeedsAdmin && shut.Read().All(o => o.Locked == null), "Ekran kartı: izin gelince saklanan ayarlar kendiliğinden uygulanıyor");

        var fresh = new DemoGpu();
        var again = new GpuControl(fresh, new(on: true));
        again.Load(new Dictionary<string, int[]> { ["fan.mode"] = new[] { 1 }, ["fan.level"] = new[] { 45 }, ["power"] = new[] { 85 }, ["temp"] = new[] { 200 }, ["fan.curve"] = new[] { 40, 5 } });
        again.Tick(45);
        Check(fresh.Fans is [45] && fresh.Power()!.Value.Now == 85 && fresh.TempLimit()!.Value.Now == 83, "Ekran kartı: saklanan ayarlar açılışta uygulanıyor, sınır dışı kayıt yok sayılıyor");
        var passive = new GpuControl(new DemoGpu { FanRange = null }, new(on: true));
        Check(Ids(passive.Read()) == "power,temp", "Ekran kartı: fanı yönetilemeyen kartta fan ayarı görünmüyor");
    }

    static void Kraken(Action<bool, string> Check)
    {
        using var svc = new KrakenService(new(on: true)) { MonitorOnly = true };
        var s = new KrakenSettings(svc);
        Check(s.Read().All(o => o.Locked != null) && s.Set("profile", new[] { 1 }) == "Kraken bağlı değil.", "Kraken: bağlı değilken ayarlar kilitli ve nedeni yazıyor");
        var open = KrakenSettings.List(KrakenSettings.Custom, new[] { 30, 70, 50, 100 }, new[] { 30, 35, 50, 100 }, new KrakenLcd(80, 90), null);
        Check(Ids(open) == "profile,pump.curve,fan.curve,lcd.brightness,lcd.turn,lcd.liquid", $"Kraken: ayar listesi ({Ids(open)})");
        var (pump, fan) = (open[1], open[2]);
        Check(pump.Validate(new[] { 30, 40, 50, 100 }) != null && pump.Validate(new[] { 30, 50, 55, 100 }) == null && fan.Validate(new[] { 30, 20, 50, 100 }) != null
              && fan.Validate(new[] { 30, 25, 58, 100 }) != null && fan.Validate(new[] { 30, 25, 40, 60, 45, 50, 55, 100 }) != null,
            "Kraken: pompa en az %50, fan en az %25, 55 °C'de %100, düşen eğri reddediliyor");
        bool same = new[] { new[] { 20, 50, 55, 100 }, new[] { 25, 60, 40, 80, 50, 100 } }
            .All(c => pump.Validate(c) == null && KrakenProfiles.Custom(DeviceOption.Pairs(c), DeviceOption.Pairs(new[] { 30, 35, 50, 100 })).Error == null);
        Check(same, "Kraken: arayüzün kabul ettiği eğri sürücünün güvenlik denetiminden de geçiyor");
        Check(open[0].NoConfirm == KrakenSettings.Untouched && open[0].Confirm != null && pump.Confirm != null, "Kraken: hızları değiştiren ayarlar onay istiyor, karışmamak istemiyor");
        s.Load(new Dictionary<string, int[]> { ["pump.curve"] = new[] { 30, 10, 50, 100 }, ["fan.curve"] = new[] { 25, 30, 50, 100 } });
        var demo = new DemoKraken();
        using var real = new KrakenService(new(on: true)) { OpenDevice = () => demo, PollMs = 10, VerifyMs = 50 };
        real.Start();
        Bekle.Until(() => real.IsConnected && real.Status != null, 5000);
        var r = new KrakenSettings(real);
        var said = new[] { r.Set("profile", new[] { 4 }), r.Set("pump.curve", new[] { 25, 60, 50, 100 }), r.Set("lcd.turn", new[] { 180 }) };
        Check(said.All(x => x == null) && demo.Curves.Pump[0] == 60 && demo.Curves.Pump[30] == 100 && demo.Lcd!.Orientation == 180,
            $"Kraken: ayarlar cihaza gidiyor ve geri okunuyor ({string.Join(" | ", said)}; pompa {demo.Curves.Pump[0]}…{demo.Curves.Pump[30]}, yön {demo.Lcd!.Orientation}°)");
    }

    static void Board(Action<bool, string> Check)
    {
        var bios = new DemoBios();
        var fans = new BoardFans(bios, new(on: true));
        var list = fans.Read();
        Check(Ids(list) == "fan.0,fan.1,fan.2" && list[0].Locked == null && list[2].Locked?.Contains("STANDARD") == true, "Anakart: yalnızca BIOS'ta Manual olan soketin eğrisi değiştirilebiliyor");
        Check(fans.Set("fan.1", new[] { 35, 30, 60, 55, 75, 100 }) == null && bios.Writes is [(1, [35, 30, 60, 55, 75, 100])], "Anakart: eğri yazılıp geri okunuyor");
        bios.Writes.Clear();
        Check(fans.Set("fan.1", new[] { 35, 10, 60, 55, 75, 100 }) != null && fans.Set("fan.1", new[] { 35, 30, 60, 55, 85, 100 }) != null && fans.Set("fan.1", new[] { 35, 30, 60, 20, 75, 100 }) != null
              && fans.Set("fan.1", new[] { 35, 30, 75, 100 }) != null && fans.Set("fan.2", new[] { 35, 30, 60, 55, 75, 100 }) != null && bios.Writes.Count == 0,
            "Anakart: %20'nin altı, 75 °C'de %100 olmayan, düşen ya da eksik noktalı eğri ve kilitli soket BIOS'a hiç gitmiyor");
        bios.Refuse = 5;
        Check(fans.Set("fan.0", new[] { 35, 40, 60, 70, 75, 100 })?.Contains("kod 5") == true, "Anakart: BIOS'un reddi kullanıcıya bildiriliyor");
        bios.Refuse = 0;
        Check(new BoardFans(bios, new(on: true)) { ReadOnly = true }.Set("fan.0", new[] { 35, 40, 60, 70, 75, 100 }) != null && bios.Writes.Count == 0, "Anakart: deneme çalıştırması BIOS'a yazmıyor");
    }

    static void ProductList(Action<bool, string> Check)
    {
        var lights = DemoDevices.Create();
        using var ps = DemoHardware.Peripherals();
        ps.Start();
        Bekle.Until(() => ps.Devices.Count >= 3, 5000);
        CoolingDevice[] cooling =
        {
            new() { Id = "nv:0", Name = "NVIDIA GeForce RTX 4070 Ti", Source = "NVAPI" }, new() { Id = "kraken", Name = "NZXT Kraken 2023", Source = "USB" },
            new() { Id = "asus-bios", Name = "ASUS BIOS", Source = "WMI" },
        };
        List<Product> Build(IReadOnlyList<RgbDevice> l, IReadOnlyList<UsbDeviceInfo> usb) =>
            Products.Build(new(l, ps.Devices, cooling, Coverage.Build(usb, l, true, null), DemoHardware.Parts));

        var all = Build(lights, DemoHardware.UsbDevices);
        foreach (var p in all) Console.WriteLine($"  {p.Type,-12} {p.Name} · {p.Key}{(p.Light != null ? " · ışık" : "")}{(p.Peripheral != null ? " · ayar" : "")}{(p.Cooling != null ? " · soğutma" : "")}{(p.LightNote != null ? " · " + p.LightNote : "")}");
        Product One(string name) => all.Single(p => p.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        Check(all.Count == 11 && all.Select(p => p.Key).Distinct().Count() == 11, $"Ürünler: bu bilgisayarın 11 ürünü, hiçbiri iki kez değil ({all.Count})");
        Check(One("Basilisk") is { Light: not null, Peripheral.Dpi: 800 } && One("Cynosa").Peripheral?.Option("game") != null && One("MX Master 4") is { Light: null, Type: DeviceType.Mouse },
            "Ürünler: farenin ışığı ve ayarları tek üründe birleşiyor");
        Check(One("4070 Ti") is { Light: not null, Cooling.IsGpu: true } && One("B550-F").Cooling?.IsBoard == true && One("Kraken") is { IsKraken: true, Cooling: not null, Type: DeviceType.Cooler },
            "Ürünler: ekran kartı, anakart ve Kraken sıcaklıklarıyla birleşiyor");

        var now = lights.Where(d => d.Type != DeviceType.Dram && d.Type != DeviceType.Gpu && !d.Name.Contains("K65")).ToList();
        var usbNow = DemoHardware.UsbDevices.Where(u => u.Id != "1B1C:2B11").Append(new UsbDeviceInfo("1B1C", "2B07", "Corsair", "CORSAIR SLIPSTREAM WIRELESS USB Receiver", "x")).ToList();
        all = Build(now, usbNow);
        var k65 = One("K65");
        Check(all.Count == 11 && k65 is { Light: null, LightNote: not null, Type: DeviceType.Keyboard } && k65.Key == lights.First(d => d.Name.Contains("K65")).Key.Replace("|HID: demo", "|USB 1B1C:2B11:MI01"),
            $"Ürünler: kablosuz K65 listede, ışığının neden sürülemediği yazıyor ({k65.LightNote})");
        Check(One("Vengeance") is { Count: 4, LightNote: not null } && One("4070 Ti") is { Light: null, Cooling: not null, LightNote: not null, Id: "10DE:2782:1462:5132" },
            "Ürünler: ışığı sürülemeyen RAM ve ekran kartı nedeniyle birlikte listede");

        var strange = Products.Build(new(Array.Empty<RgbDevice>(), Array.Empty<PeripheralInfo>(), Array.Empty<CoolingDevice>(),
            Coverage.Build(new[] { new UsbDeviceInfo("1532", "0FFF", "Razer", "Razer BlackWidow V9", "x") }, Array.Empty<RgbDevice>(), false, null), Array.Empty<InternalPart>()));
        Check(strange is [{ Type: DeviceType.Keyboard, LightNote: not null }], "Ürünler: tanınmayan model de türü ve nedeniyle listede");
        Check(Products.SameGpu("NVIDIA GeForce RTX 4070 Ti", "MSI GeForce RTX 4070 Ti Gaming X Trio") && !Products.SameGpu("NVIDIA GeForce RTX 4070", "MSI GeForce RTX 4070 Ti Gaming X Trio")
              && !Products.SameGpu("NVIDIA GeForce RTX 4070 Ti SUPER", "NVIDIA GeForce RTX 4070 Ti"), "Ürünler: benzer adlı ekran kartları karışmıyor");

        var missing = new List<string>();
        foreach (var p in all.Concat(strange))
        {
            var d = DeviceShapes.Picture(p, p.IsKraken ? 240 : 0);
            if (d.Outline.Count == 0 || d.ShapeName == null) missing.Add(p.Name);
        }
        Check(missing.Count == 0, $"Ürünler: ışığı olmayanlar dahil her ürünün çizimi var ({string.Join(", ", missing)})");
    }
}
