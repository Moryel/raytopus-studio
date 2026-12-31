using System.Diagnostics;
using System.IO;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Cooling;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Kraken;
using RaytopusStudio.Core.Peripherals;

static class DenetimTestleri
{
    static int _files;
    static readonly string Folder = Path.Combine(Path.GetTempPath(), "RaytopusTest", "denetim", "p" + Environment.ProcessId);
    static string NewFile() => Path.Combine(Folder, $"sogutma{Interlocked.Increment(ref _files)}.json");

    static string? Put(ISettingsSource s, string id, params int[] v)
    {
        var o = s.Read().First(x => x.Id == id);
        return o.Validate(v) ?? s.Write(o, v) ?? (s.Read().First(x => x.Id == id).Value.SequenceEqual(v) ? null : "geri okunan değer farklı");
    }

    static DeviceOption Raw(string id) => new() { Id = id, Group = "g", Name = id, Kind = OptionKind.Number, Value = new[] { 0 } };

    static readonly Dictionary<string, int[]> Chosen = new()
    {
        ["fan.mode"] = new[] { 1 }, ["fan.level"] = new[] { 45 }, ["fan.curve"] = new[] { 40, 35, 85, 100 }, ["power"] = new[] { 80 }, ["temp"] = new[] { 75 },
    };

    public static async Task Run(Action<bool, string> Check)
    {
        Directory.CreateDirectory(Folder);
        try
        {
            SwitchFile(Check);
            Card(Check);
            Board(Check);
            HandBackCurve(Check);
            // beklemekle geçenler birlikte, işlemciyi dolduranlar sonra
            await Task.WhenAll(Closed(Check), Pump(Check), PumpChaos(Check), SlowSource(Check), Removal(Check));
            Chaos(Check);
        }
        finally { try { Directory.Delete(Folder, recursive: true); } catch (IOException) { } }
        Race(Check);
        LastAct(Check);
        var names = new List<string>();
        for (int i = 0; i < 3; i++) names.Add(NvidiaCooling.Unique("RTX 4070", names));
        Check(string.Join(",", names) == "RTX 4070,RTX 4070 (2),RTX 4070 (3)", $"Aynı modelden kartlar ayrı adla anılıyor, ayarları karışmıyor ({string.Join(", ", names)})");
    }

    sealed class Driver(Action poll, Action? close = null) : ICoolingProvider
    {
        public string Name => "Deneme";
        public string Status => "";
        public double IntervalSeconds => 1;
        public IReadOnlyList<CoolingDevice> Poll() { poll(); return Array.Empty<CoolingDevice>(); }
        public void Dispose() => close?.Invoke();
    }

    static async Task Removal(Action<bool, string> Check)
    {
        var file = NewFile();
        var card = new Card1();
        var bios = new DemoBios();
        var plug = new Plug();
        var dev = plug.Dev!;
        var quiet = KrakenProfiles.Presets[0];
        int[] factory = bios.Fans[0].Curve!.ToArray(), mine = { 35, 40, 60, 70, 75, 100 };
        bool Curve(int[] c) => bios.Fans[0].Curve!.SequenceEqual(c);

        // üçünü de değiştirmiş, düzgün kapanamamış
        var sw = new CoolingSwitch(file);
        sw.Set(true);
        var gpu = new GpuControl(card, sw);
        gpu.Load(Chosen);
        gpu.Tick(50);
        bool set = new BoardFans(bios, sw).Set("fan.0", mine) == null;
        using (var k = new KrakenService(sw) { OpenDevice = plug.Open, PollMs = 5, VerifyMs = 20 })
        {
            k.Start();
            set &= await Bekle.UntilAsync(() => k.Status != null, 5000);
            k.ApplyPreset(quiet);
        }
        set &= !card.Original && Curve(mine) && Has(dev, quiet);

        int opened = 0;
        CoolingHandBack.Part[] Parts(bool plugged) => new CoolingHandBack.Part[]
        {
            new("gpu|", s => { opened++; var g = new GpuControl(card, s); return new Driver(() => g.Tick(50)); }, "kart"),
            new("board|", s => { opened++; _ = new BoardFans(bios, s); return new Driver(bios.Poll); }, "anakart"),
            new("kraken|", s =>
            {
                opened++;
                var k = new KrakenService(s) { OpenDevice = plugged ? plug.Open : () => null, PollMs = 5, VerifyMs = 20 };
                k.Start();
                return new Driver(() => { }, k.Dispose);
            }, "kraken"),
        };
        var left = CoolingHandBack.Leave(new CoolingSwitch(file), Parts(plugged: false), limitMs: 500, pollMs: 10);
        Check(set && left is ["kraken"] && card.Original && Curve(factory) && Has(dev, quiet) && !new CoolingSwitch(file).On,
            "Kaldırma: denetim kapanıyor, kart ve anakart eski hâline dönüyor; bağlı olmayan Kraken'in kaldığı söyleniyor");
        left = CoolingHandBack.Leave(new CoolingSwitch(file), Parts(plugged: true), limitMs: 5000, pollMs: 10);
        Check(left.Count == 0 && Has(dev, KrakenProfiles.HandBack(new[] { 32, 80, 50 })), "Kaldırma: Kraken bağlanınca ona da güvenli eğri bırakılıyor");
        opened = 0;
        left = CoolingHandBack.Leave(new CoolingSwitch(file), Parts(plugged: true), limitMs: 5000, pollMs: 10);
        Check(left.Count == 0 && opened == 0, "Kaldırma: geri alınacak bir şey yoksa donanıma hiç bakılmıyor");
    }

    static void SwitchFile(Action<bool, string> Check)
    {
        var file = NewFile();
        var sw = new CoolingSwitch(file);
        Check(!sw.On && sw.Outcome == null && !File.Exists(file), "Anahtar: ilk açılışta kapalı");
        int turned = 0;
        sw.Changed += () => turned++;
        bool opened = sw.Set(true) == null && sw.On && new CoolingSwitch(file).On && sw.Set(true) == null && turned == 1;
        bool kept = sw.Keep("a", new(new[] { 1 }, new[] { 2 })) && new CoolingSwitch(file).Change("a") is { Active: true, Before: [1], Written: [2] };
        bool closed = sw.Set(false) == null && !sw.On && !new CoolingSwitch(file).On && turned == 2 && new CoolingSwitch(file).Change("a") != null;
        sw.Drop("a");
        Check(opened && kept && closed && new CoolingSwitch(file).Change("a") == null, "Anahtar: durumu ve eski değerler diske geçiyor, sonraki açılışta aynı");

        File.WriteAllText(file, "{ \"On\": true, \"Changes\": {");
        bool off = !new CoolingSwitch(file).On && File.Exists(file + ".bozuk");
        File.WriteAllText(file, "{\"On\":true,\"Changes\":{\"a\":null,\"b\":{\"Before\":null,\"Written\":[1]},\"c\":{\"Before\":[3],\"Written\":[4]}}}");
        var half = new CoolingSwitch(file);
        Check(off && half.On && half.Change("a") == null && half.Change("b") == null && half.Change("c") is { Active: true, Before: [3] },
            "Anahtar: dosya bozuksa kapalı sayılıyor ve kopyası saklanıyor, bozuk kayıt atlanıyor");

        var before = File.ReadAllText(file);
        var ro = new CoolingSwitch(file, readOnly: true);
        bool sees = ro.On && ro.Change("c") == null;
        ro.Set(false);
        ro.Keep("x", new(new[] { 1 }, new[] { 2 }));
        ro.Drop("x");
        Check(sees && File.ReadAllText(file) == before, "Anahtar: ekran görüntüsü ve deneme çalıştırması dosyaya dokunmuyor");

        // diske yazılamıyor
        bool full = true;
        long now = 0;
        int tries = 0;
        file = NewFile();
        var stuck = new CoolingSwitch(file)
        {
            Clock = () => now,
            WriteFile = (f, t) => { tries++; if (full) throw new IOException("disk dolu"); File.WriteAllText(f, t); },
        };
        var card = new Card1();
        var gpu = new GpuControl(card, stuck) { Clock = () => now };
        stuck.Attach(gpu);
        var bios = new DemoBios();
        var fans = new BoardFans(bios, stuck) { Clock = () => now };
        Check(stuck.Set(true) is { } no && no.Contains("açılmadı") && !stuck.On && stuck.Outcome is { Bad: true }, "Anahtar: eski değerler saklanamayacaksa açılmıyor, nedeni söyleniyor");
        full = false;
        bool ok = stuck.Set(true) == null;
        gpu.Tick(50);
        full = true;
        var said = new[] { Put(gpu, "fan.mode", 1), Put(gpu, "power", 80), Put(gpu, "temp", 75), fans.Set("fan.0", new[] { 35, 40, 60, 70, 75, 100 }) };
        Check(ok && said.All(s => s?.Contains("diske kaydedilemedi") == true) && card.Calls == 0 && bios.Writes.Count == 0, "Anahtar: eski değer diske geçmeden donanıma hiçbir şey yazılmıyor");
        tries = 0;
        for (int i = 0; i < 30; i++) { now += 1000; stuck.Retry(); }
        Check(tries is >= 2 and <= 4, $"Anahtar: yazılamayan disk 30 saniyede {tries} kez deneniyor, sürekli zorlanmıyor");
        bool warned = stuck.Set(false) is { } note && note.Contains("kaydedilemedi") && !stuck.On && stuck.Outcome is { Bad: true } && new CoolingSwitch(file).On;
        full = false;
        now += 11_000;
        stuck.Retry();
        Check(warned && !new CoolingSwitch(file).On, "Anahtar: disk doluyken de kapanıyor, disk açılınca kapalı olduğu kendiliğinden kaydediliyor");
    }

    sealed class Card1 : IGpu
    {
        readonly object _lock = new();
        int _calls;
        public int DelayMs;
        public int? Fan;
        public int PowerNow = 100, TempNow = 83, Status;
        public int Calls => Volatile.Read(ref _calls);
        public bool Original { get { lock (_lock) return Fan == null && PowerNow == 100 && TempNow == 83; } }

        int Do(Action set)
        {
            Interlocked.Increment(ref _calls);
            if (DelayMs > 0) Thread.Sleep(DelayMs);
            if (Status == 0) lock (_lock) set();
            return Status;
        }
        public string Name => "NVIDIA Deneme";
        public (int Min, int Max)? FanRange => (30, 100);
        public bool? FanManual => Fan != null;
        public int SetFan(int? p) => Do(() => Fan = p);
        public GpuLimit? Power() => new(50, 100, 111, PowerNow);
        public int SetPower(int p) => Do(() => PowerNow = p);
        public GpuLimit? TempLimit() => new(65, 83, 88, TempNow);
        public int SetTempLimit(int c) => Do(() => TempNow = c);
    }

    static async Task Closed(Action<bool, string> Check)
    {
        long now = 0;
        var sw = new CoolingSwitch();
        var card = new Card1();
        var gpu = new GpuControl(card, sw) { Clock = () => now };
        gpu.Load(Chosen);
        void Pass(double? t) { now += 60_000; gpu.Tick(t); }
        foreach (var t in new double?[] { 30, 74, 86, 99, null, null, null, null, 50 }) Pass(t);
        var direct = Chosen.Select(c => gpu.Write(Raw(c.Key), c.Value)).ToList();
        gpu.Settle(); gpu.Release(); gpu.Resume(); Pass(90); gpu.Release();
        Check(card.Calls == 0 && direct.All(x => x == CoolingSwitch.OffText), "Kapalı: ekran kartına hiçbir yoldan yazılmıyor (saklı seçim, 99 °C, sensör kaybı, uyku ve doğrudan istek dahil)");
        var list = gpu.Read();
        Check(list.Count == 3 && list.All(o => o.Locked != null && o.Fix == OptionFix.Cooling) && list[0].First == 0 && list[0].Locked!.Contains("saklı") && gpu.Waiting?.Contains("%45") == true,
            $"Kapalı: kart ayarları gerçek değeriyle ve nedeniyle kilitli, saklı seçim söyleniyor ({gpu.Waiting})");
        card.Fan = 70; // başka program sabitlemiş
        Pass(60); Pass(90);
        Check(card.Calls == 0 && gpu.Debt == null && gpu.Read()[0].First == 1, "Kapalı: başka bir programın sabitlediği fana dokunulmuyor, sabit olduğu görünüyor");

        var bios = new DemoBios();
        var fans = new BoardFans(bios, sw);
        var asked = new[] { fans.Set("fan.0", new[] { 35, 40, 60, 70, 75, 100 }), fans.Write(Raw("fan.1"), new[] { 35, 40, 60, 70, 75, 100 }) };
        fans.Settle(); bios.Poll();
        Check(bios.Writes.Count == 0 && asked.All(a => a != null) && fans.Read().All(o => o.Locked != null && o.Fix == OptionFix.Cooling), "Kapalı: anakarta yazılmıyor, soketler nedeniyle kilitli");

        var dev = new DemoKraken();
        using var k = new KrakenService(sw) { OpenDevice = () => dev, PollMs = 5, VerifyMs = 20 };
        var alerts = new List<KrakenAlert>();
        int polls = 0;
        k.Alert += a => { lock (alerts) alerts.Add(a); };
        k.Updated += () => Interlocked.Increment(ref polls);
        Task<bool> Polls(int n) { int end = Volatile.Read(ref polls) + n; return Bekle.UntilAsync(() => Volatile.Read(ref polls) >= end, 5000); }
        k.LoadDesired(KrakenProfiles.Presets[0]);
        k.Start();
        await Polls(8);
        string refused = "";
        try { k.ApplyPreset(KrakenProfiles.Presets[2]); } catch (InvalidOperationException ex) { refused = ex.Message; }
        k.Reapply(); k.Settle();
        dev.Fault = true;
        await Polls(8);
        bool told; lock (alerts) told = alerts.Any(a => a.Kind == KrakenAlertKind.SensorFault && a.Message.Contains("dokunulmadı"));
        dev.Fault = false;
        k.SetCamRunning(true); dev.CanWrite = false;
        await Polls(6);
        dev.CanWrite = true; k.SetCamRunning(false);
        await Bekle.UntilAsync(() => k.CanWrite, 3000);
        await Polls(6);
        bool idle = dev.Written == 0 && k.Desired?.Id == KrakenProfiles.Presets[0].Id && k.Waiting != null && !k.Managing && k.Debt == null;
        k.Forget();
        await Polls(4);
        Check(idle && dev.Written == 0 && refused == CoolingSwitch.OffText && told, "Kapalı: Kraken'e eğri yazılmıyor (saklı profil, CAM kapanınca, sensör arızasında ve \"Karışma\"da da); arızada yalnızca uyarılıyor");
        var ks = new KrakenSettings(k);
        var speeds = ks.Read().Where(o => o.Id is "profile" or "pump.curve" or "fan.curve").ToList();
        Check(speeds.Count == 1 && speeds.All(o => o.Locked != null && o.Fix == OptionFix.Cooling) && ks.Set("lcd.turn", new[] { 90 }) == null && dev.Lcd!.Orientation == 90 && dev.Written == 0,
            "Kapalı: Kraken'in ekranı yine ayarlanabiliyor, yalnızca hızlar kilitli");
    }

    static void Card(Action<bool, string> Check)
    {
        long now = 0;
        var file = NewFile();
        var card = new Card1();
        bool admin = true;
        CoolingSwitch sw = null!;
        GpuControl gpu = null!;
        void Open(bool load = false)
        {
            sw = new CoolingSwitch(file) { Clock = () => now };
            gpu = new GpuControl(card, sw) { Clock = () => now, Allowed = () => admin };
            sw.Attach(gpu);
            if (load) gpu.Load(Chosen);
        }
        void Pass(double? t = 50) { now += 11_000; gpu.Tick(t); }

        Open();
        sw.Set(true);
        Pass();
        bool chosen = Put(gpu, "fan.mode", 1) == null && Put(gpu, "fan.level", 45) == null && Put(gpu, "power", 80) == null && Put(gpu, "temp", 75) == null && (card.Fan, card.PowerNow, card.TempNow) == (45, 80, 75);
        bool off = sw.Set(false) == null && card.Original && sw.Debts.Count == 0;
        string text = sw.Outcome?.Text ?? "";
        Check(chosen && off && text.Contains("fanı") && text.Contains("güç") && text.Contains("sıcaklık"), $"Ekran kartı: kapatınca fan, güç ve sıcaklık sınırı hemen eski hâlinde ({text})");
        int calls = card.Calls;
        for (int i = 0; i < 20; i++) Pass(40 + 3 * i);
        bool quiet = card.Calls == calls;
        sw.Set(true);
        Check(quiet && (card.Fan, card.PowerNow, card.TempNow) == (100, 80, 75), $"Ekran kartı: yeniden açınca seçtiklerin geri geliyor, 97 °C'de fan %100 (fan %{card.Fan}, güç %{card.PowerNow}, {card.TempNow} °C)");

        Open();
        Pass();
        Check(card.Fan == null && card.PowerNow == 80, "Ekran kartı: yarıda kapanan Raytopus'un bıraktığı fan sonraki açılışta karta dönüyor");
        sw.Set(false);
        bool all = card.Original;
        sw.Set(true); Pass();
        Put(gpu, "power", 80);
        card.PowerNow = 71; // başka program
        sw.Set(false);
        Check(all && card.PowerNow == 71 && sw.Change("gpu|NVIDIA Deneme|power") == null, "Ekran kartı: sonradan başka bir programın verdiği sınıra dokunulmuyor");
        sw.Set(true); Pass();
        bool from71 = Put(gpu, "power", 90) == null && sw.Set(false) == null && card.PowerNow == 71;
        card.PowerNow = 100;
        Check(from71, "Ekran kartı: eski değer, Raytopus yazmadan hemen önceki değerdir (%71 → %90 → %71)");

        sw.Set(true); Pass();
        Put(gpu, "fan.mode", 1); Put(gpu, "power", 80);
        admin = false;
        Open(load: true);
        calls = card.Calls;
        Pass();
        sw.Set(false);
        bool owed = sw.Debts is [{ NeedsAdmin: true } d] && d.Text.Contains("fanı") && d.Text.Contains("%80") && d.Text.Contains("%100") && card.Calls == calls;
        admin = true;
        Pass();
        Check(owed && card.Original && sw.Debts.Count == 0, "Ekran kartı: izin yokken yazılmıyor, ne kaldığı ve çözümü söyleniyor; izin gelince geri alınıyor");

        sw.Set(true); Pass();
        Put(gpu, "power", 70);
        card.Status = -1;
        sw.Set(false);
        bool why = sw.Debts is [{ NeedsAdmin: false } e] && e.Text.Contains("kod -1");
        calls = card.Calls;
        for (int i = 0; i < 9; i++) { now += 1000; gpu.Tick(50); }
        bool patient = card.Calls == calls;
        card.Status = 0;
        Pass();
        Check(why && patient && card.Original && sw.Debts.Count == 0, "Ekran kartı: sürücü geri almayı reddederse nedeni söyleniyor, 10 saniyede bir yeniden deneniyor");

        sw.Set(true); Pass();
        Put(gpu, "fan.mode", 1); Put(gpu, "temp", 70);
        (card.Fan, card.PowerNow, card.TempNow) = (null, 100, 83);
        Open();
        calls = card.Calls;
        sw.Set(false); Pass();
        Check(card.Calls == calls && !sw.Any("gpu|", active: true), "Ekran kartı: bilgisayar yeniden açıldıysa kart zaten eski hâlinde, boşuna yazılmıyor");
    }

    static void Board(Action<bool, string> Check)
    {
        long now = 0;
        var file = NewFile();
        bool admin = true;
        var bios = new DemoBios();
        CoolingSwitch sw = null!;
        BoardFans fans = null!;
        void Open()
        {
            sw = new CoolingSwitch(file) { Clock = () => now };
            fans = new BoardFans(bios, sw) { Clock = () => now, Allowed = () => admin };
        }
        string Curve(int i) => string.Join(",", bios.Fans[i].Curve!);
        const string Own = "30,40,60,65,75,100", Mine = "35,30,60,55,75,100", Other = "25,45,55,60,75,100";
        int[] P(string s) => s.Split(',').Select(int.Parse).ToArray();

        Open();
        sw.Set(true);
        bool written = fans.Set("fan.0", P(Mine)) == null && Curve(0) == Mine;
        bool back = sw.Set(false) == null && Curve(0) == Own && fans.Waiting != null;
        Open();
        int n = bios.Writes.Count;
        bios.Poll();
        bool quiet = bios.Writes.Count == n;
        bool again = sw.Set(true) == null && Curve(0) == Mine && sw.Set(false) == null && Curve(0) == Own;
        Check(written && back && quiet && again, "Anakart: kapatınca BIOS'taki eski eğri, açınca Raytopus'taki eğri; Raytopus yeniden açılsa da");

        sw.Set(true);
        bios.SetCurve(bios.Fans[0], P(Other));
        sw.Set(false);
        bool left = Curve(0) == Other;
        sw.Set(true);
        fans.Set("fan.0", P(Mine));
        sw.Set(false);
        bool toOther = Curve(0) == Other;
        bios.SetCurve(bios.Fans[0], P(Own));
        sw.Set(true);
        Check(left && toOther && Curve(0) == Own, "Anakart: eğri sonradan BIOS'ta değiştirildiyse karar kullanıcının, Raytopus'unki üstüne yazılmıyor");

        fans.Set("fan.0", P(Mine));
        bios.Refuse = 5;
        sw.Set(false);
        bool why = Curve(0) == Mine && sw.Debts is [{ NeedsAdmin: false } d] && d.Text.Contains("kod 5");
        bios.Refuse = 0;
        now += 10_000; bios.Poll();
        bool early = Curve(0) == Mine;
        now += 25_000; bios.Poll();
        Check(why && early && Curve(0) == Own && sw.Debts.Count == 0, "Anakart: BIOS geri yazmayı reddederse nedeni söyleniyor, 30 saniye sonra yeniden deneniyor");

        sw.Set(true);
        fans.Set("fan.0", P(Mine));
        admin = false;
        sw.Set(false);
        bool owed = Curve(0) == Mine && sw.Debts is [{ NeedsAdmin: true }];
        admin = true;
        bios.Poll();
        Check(owed && Curve(0) == Own && sw.Debts.Count == 0, "Anakart: izin yoksa borç söyleniyor, izin gelince eski eğri dönüyor");
    }

    static void HandBackCurve(Action<bool, string> Check)
    {
        var b = KrakenProfiles.Presets[1];
        int tried = 0;
        string? bad = null;
        for (int t = 15; t <= 62; t += 3)
            for (int pump = 0; pump <= 100; pump += 10)
                for (int fan = 0; fan <= 100; fan += 10)
                {
                    var c = KrakenProfiles.HandBack(new[] { t, pump, fan });
                    tried++;
                    if (KrakenProfiles.Validate(c.Pump, c.Fan) is { } err) bad ??= $"{t}/{pump}/{fan}: {err}";
                    if (KrakenProfiles.DutyAt(c.Pump, t) < pump || KrakenProfiles.DutyAt(c.Fan, t) < fan) bad ??= $"{t}/{pump}/{fan}: görülenden zayıf";
                    if (c.Pump.Zip(b.Pump).Any(x => x.First < x.Second) || c.Fan.Zip(b.Fan).Any(x => x.First < x.Second)) bad ??= $"{t}/{pump}/{fan}: Dengeli'den zayıf";
                }
        Check(bad == null && KrakenProfiles.HandBack(Array.Empty<int>()).Pump.SequenceEqual(b.Pump), $"Kraken: bırakılan eğri {tried} durumda da güvenlik kurallarına uyuyor, görülen güçten ve \"Dengeli\"den zayıf değil ({bad})");
    }

    // fişi çekilen Kraken eğrisini unutur
    sealed class Plug
    {
        volatile DemoKraken? _dev = new();
        public DemoKraken? Dev { get => _dev; set => _dev = value; }
        public int DelayMs;
        public volatile ManualResetEventSlim? Hold;
        public Action<int[]>? Writing;
        public IKraken? Open() => _dev is { } d ? new Port(this, d) : null;

        sealed class Port(Plug p, DemoKraken d) : IKraken
        {
            DemoKraken Live => p._dev == d ? d : throw new IOException("Kraken söküldü");
            public string Model => d.Model;
            public string Firmware => d.Firmware;
            public bool CanWrite { get; } = d.CanWrite;
            public KrakenLcd? Lcd => d.Lcd;
            public KrakenStatus GetStatus()
            {
                var s = Live.GetStatus();
                p.Hold?.Wait(5000);
                return s;
            }
            public void SetCurve(KrakenDevice.Channel channel, IReadOnlyList<int> duties)
            {
                if (p.DelayMs > 0) Thread.Sleep(p.DelayMs);
                p.Writing?.Invoke(duties.ToArray());
                Live.SetCurve(channel, duties);
            }
            public void SetLcd(int brightness, int orientation) => Live.SetLcd(brightness, orientation);
            public bool SetLcdLiquidMode() => Live.SetLcdLiquidMode();
            public void Dispose() { }
        }
    }

    static bool Has(DemoKraken d, CoolingPreset p) => d.Curves.Pump.SequenceEqual(p.Pump) && d.Curves.Fan.SequenceEqual(p.Fan);

    static async Task Pump(Action<bool, string> Check)
    {
        var (quiet, balanced) = (KrakenProfiles.Presets[0], KrakenProfiles.Presets[1]);
        var file = NewFile();
        var plug = new Plug();
        var dev = plug.Dev!;
        var sw = new CoolingSwitch(file);
        using var k = new KrakenService(sw) { OpenDevice = plug.Open, PollMs = 5, VerifyMs = 20 };
        int polls = 0;
        k.Updated += () => Interlocked.Increment(ref polls);
        Task<bool> Polls(int n) { int end = Volatile.Read(ref polls) + n; return Bekle.UntilAsync(() => Volatile.Read(ref polls) >= end, 5000); }
        Task<bool> Until(Func<bool> done) => Bekle.UntilAsync(done, 5000);

        sw.Set(true);
        k.Start();
        await Until(() => k.Status != null);
        await Polls(6);
        Check(dev.Written == 0 && !k.Managing, "Kraken: denetim açıkken de profil seçilmeden bir şey yazılmıyor");
        k.ApplyPreset(quiet);
        bool wrote = Has(dev, quiet) && k.Managing;
        bool verified = await Until(() => k.CurveState?.Contains("doğrulandı") == true);
        bool off = sw.Set(false) == null && Has(dev, KrakenProfiles.HandBack(new[] { 32, 80, 50 })) && !k.Managing && sw.Debts.Count == 0;
        int n = dev.Written;
        await Polls(10);
        Check(wrote && verified && off && dev.Written == n, $"Kraken: profil yazılıp doğrulanıyor; kapatınca güvenli eğri bırakılıyor, sonra hiç yazılmıyor ({sw.Outcome?.Text})");
        Check(sw.Set(true) == null && Has(dev, quiet) && k.Desired == quiet, "Kraken: yeniden açınca seçilen profil geri geliyor");

        foreach (double t in new[] { 24.0, 45, 21, 38, 28 })
        {
            dev.Liquid = t;
            await Polls(3);
            sw.Set(!sw.On);
        }
        for (int i = 0; i < 9; i++) sw.Set(!sw.On); // iki okuma arasında aç kapa
        if (sw.On) sw.Set(false);
        Check(Has(dev, KrakenProfiles.HandBack(new[] { 32, 80, 50 })), "Kraken: denetim defalarca açılıp kapansa da bırakılan eğri, Raytopus'tan önce görülen güçten zayıf kalmıyor");
        dev.Liquid = 32.6;

        sw.Set(true);
        await Polls(3);
        using (var hold = new ManualResetEventSlim())
        {
            plug.Hold = hold;
            await Task.Delay(30);
            sw.Set(false);
            await Task.Delay(60);
            sw.Set(true); // elde hâlâ kapatmadan önceki ölçüm var
            plug.Hold = null;
            hold.Set();
            sw.Set(false);
        }
        Check(Has(dev, KrakenProfiles.HandBack(new[] { 32, 80, 50 })), "Kraken: okuma takılıyken aç kapa yapılınca da bırakılan eğri zayıflamıyor");

        sw.Set(true);
        dev.Fault = true;
        bool full = await Until(() => Has(dev, KrakenProfiles.FailSafe));
        sw.Set(false);
        await Polls(5);
        bool held = Has(dev, KrakenProfiles.FailSafe) && sw.Debts is [{ NeedsAdmin: false }];
        dev.Fault = false;
        bool healed = await Until(() => Has(dev, KrakenProfiles.HandBack(new[] { 32, 80, 50 })) && sw.Debts.Count == 0);
        Check(full && held && healed, "Kraken: sensör arızasında tam hız; o sırada kapatılırsa sensör düzelene kadar tam hızda, sonra güvenli eğride");
        sw.Set(true);
        dev.Fault = true;
        await Until(() => Has(dev, KrakenProfiles.FailSafe));
        dev.Fault = false;
        Check(await Until(() => Has(dev, quiet)), "Kraken: sensör düzelince seçilen profil dönüyor");

        dev.Broken = true;
        sw.Set(false);
        bool owed = Has(dev, quiet) && !sw.On;
        dev.Broken = false;
        bool later = await Until(() => Has(dev, KrakenProfiles.HandBack(new[] { 32, 80, 50 })) && sw.Debts.Count == 0);
        Check(owed && later, "Kraken: kapatırken USB yazamazsa bağlantı düzelince güvenli eğri bırakılıyor");

        sw.Set(true);
        await Until(() => Has(dev, quiet));
        dev.CanWrite = false;
        dev.Foreign(100, 90);
        k.SetCamRunning(true);
        await Until(() => k.IsConnected && !k.CanWrite);
        await Polls(3);
        sw.Set(false);
        dev.CanWrite = true;
        k.SetCamRunning(false);
        await Until(() => k.CanWrite);
        n = dev.Written;
        await Polls(6);
        Check(dev.Written == n && dev.Curves.Pump[0] == 100 && sw.Debts.Count == 0, "Kraken: CAM kendi eğrisini yazdıysa geri alınacak bir şey yok, üstüne yazılmıyor");
        sw.Set(true);
        await Until(() => Has(dev, quiet));
        k.Forget();
        Check(Has(dev, KrakenProfiles.HandBack(new[] { 32, 100, 90 })) && k.Desired == null && !k.Managing, "Kraken: \"Karışma\" seçilince de güvenli eğri bırakılıyor, CAM'den kalan güçten zayıf değil");

        // Raytopus öldü
        k.ApplyPreset(quiet);
        k.Dispose();
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"On\": true", "\"On\": false"));
        var sw2 = new CoolingSwitch(file);
        using var k2 = new KrakenService(sw2) { OpenDevice = plug.Open, PollMs = 5, VerifyMs = 20 };
        k2.LoadDesired(quiet);
        k2.Start();
        Check(!sw2.On && await Until(() => Has(dev, KrakenProfiles.HandBack(new[] { 32, 100, 90 }))), "Kraken: Raytopus kapalıyken denetim kapatıldıysa sonraki açılış güvenli eğriyi bırakıyor");
    }

    // Raytopus her yazmanın önünde ya da arkasında ölebilir, sonrası dışarı ulaşmaz
    sealed class Pc
    {
        // bizim değerlerle dışarıdan gelenler ayrık olsun
        static readonly int[] OurPower = { 70, 80, 90, 111 }, OtherPower = { 61, 71, 91, 105 }, OurTemp = { 70, 75, 80, 88 }, OtherTemp = { 68, 77, 85 };
        static readonly int[][] GpuCurves = { new[] { 40, 30, 60, 45, 70, 60, 80, 85, 85, 100 }, new[] { 30, 35, 80, 100 }, new[] { 45, 50, 85, 100 } },
            OurCurves = { new[] { 35, 30, 60, 55, 75, 100 }, new[] { 30, 25, 50, 50, 70, 100 }, new[] { 40, 20, 65, 70, 75, 100 } },
            // kullanıcının BIOS eğrisi bizim sınırlara uymak zorunda değil
            OtherCurves = { new[] { 25, 45, 55, 60, 75, 100 }, new[] { 20, 10, 50, 40, 80, 100 }, new[] { 20, 0, 60, 30, 90, 85 } };

        readonly Random _r;
        readonly string _file = NewFile();
        // null: kart yönetiyor
        int? _fan;
        int _power = 100, _temp = 83, _ownPower = 100, _ownTemp = 83;
        readonly int[][] _curves = { OtherCurves[0], OtherCurves[1] }, _ownCurves = { OtherCurves[0], OtherCurves[1] };
        bool _admin = true, _refuse, _full, _dead, _before;
        int _until = -1;
        double? _heat;
        long _now;
        readonly Dictionary<string, int[]> _saved = new(); // ayarlar.json

        CoolingSwitch _sw = null!;
        GpuControl _gpu = null!;
        BoardFans _board = null!;
        Bios _bios = null!;

        public int Writes, Deaths, Turns, Owed;
        public string? Wrong;

        public Pc(int seed) { _r = new(seed); Start(admin: true); }

        void Fault(string what) => Wrong ??= what;

        void Step(Action effect)
        {
            if (_dead) return;
            bool dies = _until >= 0 && _until-- == 0;
            if (dies) Deaths++;
            if (dies && _before) { _dead = true; return; }
            effect();
            _dead = dies;
        }

        int Hardware(bool own, string what, Action effect)
        {
            if (_dead) return 0;
            Writes++;
            if (!_admin) Fault("izinsiz yazma: " + what);
            if (!_sw.On && !own) Fault("kapalıyken yazma: " + what);
            if (_refuse) return -1;
            Step(effect);
            return 0;
        }

        sealed class Card(Pc pc) : IGpu
        {
            public string Name => "NVIDIA Deneme";
            public (int Min, int Max)? FanRange => (30, 100);
            public bool? FanManual => pc._fan != null;
            public int SetFan(int? p)
            {
                if (p is { } v && (pc._heat is not { } t || v < 30 || t >= 85 && v < 100 || t >= 75 && v < 60)) pc.Fault($"tehlikeli fan hızı %{v}, {pc._heat} °C");
                return pc.Hardware(p == null, $"fan {p}", () => pc._fan = p);
            }
            public GpuLimit? Power() => new(50, 100, 111, pc._power);
            public int SetPower(int p) => pc.Hardware(p == pc._ownPower, $"güç {p}", () => pc._power = p);
            public GpuLimit? TempLimit() => new(65, 83, 88, pc._temp);
            public int SetTempLimit(int c) => pc.Hardware(c == pc._ownTemp, $"sıcaklık {c}", () => pc._temp = c);
        }

        sealed class Bios(Pc pc) : IFanBios
        {
            // izin yokken BIOS okunamıyor da
            public IReadOnlyList<BoardFan> Fans => pc._admin ? pc._curves.Select((c, i) => new BoardFan((byte)i, "PWM", "MANUAL", c)).ToList() : Array.Empty<BoardFan>();
            public event Action? Polled;
            public void Poll() => Polled?.Invoke();
            public uint SetCurve(BoardFan fan, IReadOnlyList<int> points)
            {
                var p = points.ToArray();
                return (uint)-pc.Hardware(p.SequenceEqual(pc._ownCurves[fan.Socket]), $"soket {fan.Socket} {string.Join(",", p)}", () => pc._curves[fan.Socket] = p);
            }
        }

        void Start(bool admin)
        {
            (_admin, _dead, _heat, _until) = (admin, false, null, -1);
            _sw = new CoolingSwitch(_file)
            {
                Clock = () => _now,
                WriteFile = (f, text) =>
                {
                    if (_full) throw new IOException("disk dolu");
                    Step(() => File.WriteAllText(f, text));
                },
            };
            _gpu = new GpuControl(new Card(this), _sw) { Allowed = () => _admin, Clock = () => _now };
            _sw.Attach(_gpu);
            _gpu.Load(_saved.ToDictionary());
            _bios = new Bios(this);
            _board = new BoardFans(_bios, _sw) { Allowed = () => _admin, Clock = () => _now };
        }

        void Pass(int ms, double? heat)
        {
            _now += ms;
            _gpu.Tick(_heat = heat);
            _bios.Poll();
            _sw.Retry();
        }

        void Turn()
        {
            Turns++;
            bool on = !_sw.On;
            _sw.Set(on);
            if (_dead) return;
            if (!on && _admin && !_refuse && Left() is { } left) Fault("kapatınca hemen dönmedi: " + left);
            if (!on && Left() != null && _sw.Debts.Count == 0) Fault("dönmeyen değişiklik söylenmedi: " + Left());
            if (_sw.Debts.Count > 0) Owed++;
        }

        string? Left() => _fan != null ? $"fan %{_fan}" : _power != _ownPower ? $"güç {_power}, öncesi {_ownPower}" : _temp != _ownTemp ? $"sıcaklık {_temp}, öncesi {_ownTemp}"
            : Enumerable.Range(0, 2).Where(i => !_curves[i].SequenceEqual(_ownCurves[i])).Select(i => $"soket {i}: {string.Join(",", _curves[i])}, öncesi {string.Join(",", _ownCurves[i])}").FirstOrDefault();

        int One(int[] of) => of[_r.Next(of.Length)];
        // başka programın değeri geçerliyken seçilmez: kimden kaldığı bilinemez
        int One(int[] of, int own, int factory) => own == factory && _r.Next(5) == 0 ? factory : One(of);

        void Choose()
        {
            var (id, v) = _r.Next(8) switch
            {
                0 or 1 => ("fan.mode", new[] { _r.Next(3) }),
                2 => ("fan.level", new[] { _r.Next(30, 101) }),
                3 => ("fan.curve", GpuCurves[_r.Next(3)]),
                4 => ("power", new[] { One(OurPower, _ownPower, 100) }),
                5 => ("temp", new[] { One(OurTemp, _ownTemp, 83) }),
                6 => ("fan.0", OurCurves[_r.Next(3)]),
                _ => ("fan.1", OurCurves[_r.Next(3)]),
            };
            // arayüz yanılsa da yazan sınıf reddetmeli
            ISettingsSource s = id is "fan.0" or "fan.1" ? _board : _gpu;
            bool on = _sw.On;
            string? no = s.Write(Raw(id), v);
            if (!on && no == null) Fault("kapalıyken kabul edildi: " + id);
            if (no == null && !_dead && s == _gpu) _saved[id] = v;
        }

        void Stranger()
        {
            switch (_r.Next(3))
            {
                case 0: _power = _ownPower = One(OtherPower); break;
                case 1: _temp = _ownTemp = One(OtherTemp); break;
                default:
                    int i = _r.Next(2);
                    _curves[i] = _ownCurves[i] = OtherCurves[_r.Next(3)];
                    Reboot();
                    break;
            }
        }

        void Reboot()
        {
            (_fan, _power, _temp, _ownPower, _ownTemp) = (null, 100, 83, 100, 83);
            Start(_r.Next(3) > 0);
        }

        public void Op(bool turns = true)
        {
            if (turns && _r.Next(3) == 0) (_until, _before) = (_r.Next(3), _r.Next(2) == 0);
            switch (_r.Next(16))
            {
                case 0 or 1 or 2 when turns: Turn(); break;
                case 3 or 4 or 5 or 6: Choose(); break;
                case 7 or 8 or 9: Pass(_r.Next(1000, 15_000), _r.Next(8) == 0 ? null : _r.Next(35, 96)); break;
                case 10: _gpu.Release(); if (!_dead) Start(_r.Next(3) > 0); break; // düzgün çıkış, yeniden açılış
                case 11: Start(_r.Next(3) > 0); break;                             // Görev Yöneticisi'nden öldürüldü
                case 12: _gpu.Release(); _gpu.Resume(); _heat = null; break;       // uyku
                case 13: Stranger(); break;
                case 14: Reboot(); break;
                case 15 when turns: (_refuse, _full) = (_r.Next(3) == 0, _r.Next(3) == 0); break;
            }
            _until = -1;
            if (_dead) Start(_r.Next(3) > 0);
        }

        public void Finish()
        {
            (_refuse, _full) = (false, false);
            Start(admin: true);
            for (int i = 0; i < 3; i++) Pass(60_000, 50);
            if (_sw.On) Turn();
            for (int i = 0; i < 2; i++) Pass(60_000, 50);
            if (Left() is { } left) Fault("sonunda dönmedi: " + left);
            if (_sw.Debts.Count > 0 || _sw.Any("", active: true)) Fault("defterde geçerli iz kaldı");
            if (new CoolingSwitch(_file).On) Fault("diskte açık kalmış");

            int writes = Writes;
            for (int i = 0; i < 12; i++) Op(turns: false);
            if (Writes != writes) Fault("kapalıyken donanıma yazıldı");
            if (Left() is { } l2) Fault("kapalıyken değişti: " + l2);

            Start(admin: true);
            var mine = Enumerable.Range(0, 2).Select(i => _sw.Change($"board|fan.{i}") is { Active: false } c && c.Before.SequenceEqual(_curves[i]) ? c.Written.Take(6).ToArray() : _curves[i]).ToArray();
            Turn();
            for (int i = 0; i < 2; i++) Pass(60_000, 50);
            if (_saved.GetValueOrDefault("power") is { } p && _power != p[0] || _saved.GetValueOrDefault("temp") is { } t && _temp != t[0]
                || (_saved.GetValueOrDefault("fan.mode")?[0] ?? 0) != 0 != (_fan != null) || !_curves.Zip(mine).All(x => x.First.SequenceEqual(x.Second)))
                Fault("yeniden açınca seçilenler dönmedi");
            Turn();
            if (Left() is { } l3) Fault("ikinci kapatmada dönmedi: " + l3);
        }
    }

    static void Chaos(Action<bool, string> Check)
    {
        const int Worlds = 400, Ops = 60;
        int writes = 0, deaths = 0, turns = 0, owed = 0;
        string? wrong = null;
        var gate = new object();
        var clock = Stopwatch.StartNew();
        Parallel.For(0, Worlds, new ParallelOptions { MaxDegreeOfParallelism = 4 }, seed =>
        {
            var pc = new Pc(seed);
            for (int i = 0; i < Ops && pc.Wrong == null; i++) pc.Op();
            if (pc.Wrong == null) pc.Finish();
            lock (gate)
            {
                (writes, deaths, turns, owed) = (writes + pc.Writes, deaths + pc.Deaths, turns + pc.Turns, owed + pc.Owed);
                if (pc.Wrong != null) wrong ??= $"tohum {seed}: {pc.Wrong}";
            }
        });
        Check(wrong == null, $"Rastgele: {Worlds} sahte bilgisayarda {Worlds * Ops:N0} olay; denetim kapanınca her seferinde eski hâl ({wrong})");
        Check(deaths > 300 && writes > 2000 && turns > 2000 && owed > 50, $"Rastgele: {turns:N0} çevirme, {writes:N0} donanım yazması, yazmanın tam önünde / arkasında {deaths:N0} ölüm, {owed} kez söylenen engel ({clock.Elapsed.TotalSeconds:0.0} sn)");
    }

    static async Task PumpChaos(Action<bool, string> Check)
    {
        int writes = 0, runs = 0;
        async Task<string?> World(int seed)
        {
            var r = new Random(seed);
            var file = NewFile();
            var plug = new Plug();
            string? wrong = null;
            CoolingPreset? chosen = null;
            bool cam = false;
            Flag closed = new() { Value = true };
            CoolingSwitch sw = null!;
            KrakenService k = null!;
            plug.Writing = d =>
            {
                Interlocked.Increment(ref writes);
                // Performans'ın pompası da tam hız
                var (quiet, fast) = (KrakenProfiles.Presets[0], KrakenProfiles.Presets[2]);
                if (closed.Value && (d.SequenceEqual(quiet.Pump) || d.SequenceEqual(quiet.Fan) || d.SequenceEqual(fast.Fan))) wrong ??= $"kapalıyken profil yazıldı ({k.CurveState})";
            };
            void Begin()
            {
                sw = new CoolingSwitch(file) { WriteFile = File.WriteAllText };
                closed.Value = !sw.On;
                k = new KrakenService(sw) { OpenDevice = plug.Open, PollMs = 2, VerifyMs = 10 };
                k.LoadDesired(chosen);
                k.DesiredChanged += p => chosen = p;
                k.SetCamRunning(cam);
                k.Start();
            }
            void Turn(bool on)
            {
                if (on) closed.Value = false;
                sw.Set(on);
                if (!on) closed.Value = true;
            }
            Begin();
            for (int i = 0; i < 60; i++)
            {
                var dev = plug.Dev!;
                switch (r.Next(12))
                {
                    case 0 or 1 or 2: Turn(!sw.On); break;
                    case 3 or 4: try { k.ApplyPreset(KrakenProfiles.Presets[r.Next(3)]); } catch (Exception ex) when (ex is InvalidOperationException or IOException) { } break;
                    case 5: k.Forget(); break;
                    case 6: dev.Liquid = r.Next(22, 50); break;
                    case 7: dev.Fault = !dev.Fault; break;
                    case 8: dev.Broken = !dev.Broken; break;
                    case 9:
                        cam = !cam;
                        dev.CanWrite = !cam;
                        if (cam) dev.Foreign(100, 90);
                        k.SetCamRunning(cam);
                        break;
                    case 10: plug.Dev = new DemoKraken { CanWrite = !cam }; break; // fişi çekildi
                    case 11: k.Dispose(); Begin(); break;
                }
                await Task.Delay(r.Next(20));
            }
            (plug.Dev!.Fault, plug.Dev.Broken, plug.Dev.CanWrite) = (false, false, true);
            k.SetCamRunning(cam = false);
            Turn(false);
            bool settled = await Bekle.UntilAsync(() => k.CanWrite && !sw.Any("kraken|", active: true), 5000);
            var (pump, fan) = plug.Dev.Curves;
            var b = KrakenProfiles.Presets[1];
            bool untouched = pump.Distinct().Count() == 1 && fan.Distinct().Count() == 1 && (pump[0], fan[0]) is (80, 50) or (100, 90);
            if (!settled) wrong ??= "eğri bırakılmadı";
            else if (!untouched && (KrakenProfiles.Validate(pump, fan) != null || pump.Zip(b.Pump).Any(x => x.First < x.Second) || fan.Zip(b.Fan).Any(x => x.First < x.Second)))
                wrong ??= $"Kraken'de zayıf eğri kaldı (pompa {string.Join(",", pump.Where((_, i) => i % 8 == 0))})";
            int n = plug.Dev.Written;
            await Task.Delay(60);
            if (plug.Dev.Written != n) wrong ??= "kapalıyken yazıldı";
            k.Dispose();
            Interlocked.Increment(ref runs);
            return wrong == null ? null : $"tohum {seed}: {wrong}";
        }
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(s => Task.Run(() => World(s))));
        var bad = results.FirstOrDefault(x => x != null);
        Check(bad == null && runs == 12 && writes > 100, $"Rastgele: çalışan Kraken hizmetinde {runs * 60} olay (CAM, kopan USB, arızalı sensör, çekilen fiş); kapanınca güvenli eğri ({writes} yazma) {bad}");
    }

    sealed class Flag { volatile bool _v; public bool Value { get => _v; set => _v = value; } }

    static void Race(Action<bool, string> Check)
    {
        int late = 0, during = 0;
        for (int round = 0; round < 12; round++)
        {
            var card = new Card1 { DelayMs = 2 };
            var plug = new Plug { DelayMs = 2 };
            var sw = new CoolingSwitch(on: true);
            var gpu = new GpuControl(card, sw);
            sw.Attach(gpu);
            using var k = new KrakenService(sw) { OpenDevice = plug.Open, PollMs = 1, VerifyMs = 5 };
            k.Start();
            bool stop = false;
            var r = new Random(round);
            var work = new[]
            {
                new Thread(() => { int i = 0; while (!Volatile.Read(ref stop)) gpu.Tick(40 + i++ * 7 % 50); }),
                new Thread(() => { int i = 0; while (!Volatile.Read(ref stop)) { gpu.Write(Raw("fan.mode"), new[] { 1 + i % 2 }); gpu.Write(Raw("power"), new[] { 70 + i++ % 20 }); } }),
                new Thread(() => { int i = 0; while (!Volatile.Read(ref stop)) try { k.ApplyPreset(KrakenProfiles.Presets[i++ % 3]); } catch { Thread.Sleep(1); } }),
            };
            foreach (var t in work) t.Start();
            Thread.Sleep(15 + r.Next(15));
            sw.Set(false);
            int calls = card.Calls, written = plug.Dev!.Written;
            during += calls + written;
            bool back = card.Original;
            Thread.Sleep(20);
            if (!back || card.Calls != calls || plug.Dev.Written != written || !card.Original) late++;
            Volatile.Write(ref stop, true);
            foreach (var t in work) t.Join();
        }
        Check(late == 0 && during > 60, $"Eşzamanlılık: üç iş parçacığı durmadan yazarken kapatıldı; kapatma döndükten sonra hiçbir yazma yok ({during} yazma, {late} sızma)");
    }

    sealed class Source(bool slow, int delayMs) : ICoolingProvider
    {
        public int Polls;
        public ThreadPriority Seen;
        public string Name => slow ? "yavaş" : "hızlı";
        public string Status => "tamam";
        public double IntervalSeconds => 0.5;
        public bool Slow => slow;
        public bool Driving { get; init; }
        public IReadOnlyList<CoolingDevice> Poll()
        {
            Interlocked.Increment(ref Polls);
            Seen = Thread.CurrentThread.Priority;
            Thread.Sleep(delayMs);
            return new[] { new CoolingDevice { Id = Name, Name = Name, Source = "test" } };
        }
        public void Dispose() { }
    }

    static async Task SlowSource(Action<bool, string> Check)
    {
        var (slow, fast) = (new Source(true, 2600), new Source(false, 0) { Driving = true });
        using var svc = new CoolingService(new ICoolingProvider[] { slow, fast });
        svc.Start();
        await Task.Delay(2400);
        Check(fast.Polls >= 2 && slow.Polls == 1 && fast.Seen == ThreadPriority.AboveNormal,
            $"Soğutma döngüsü: BIOS yavaş cevap verirken ekran kartının fanı bekletilmiyor (2,4 sn'de {fast.Polls} tur); fan Raytopus'tayken öncelikli çalışıyor");
        Check(await Bekle.UntilAsync(() => svc.Devices.Count == 2, 3000), "Soğutma döngüsü: yavaş kaynağın okuduğu da listeye giriyor");
    }

    static void LastAct(Action<bool, string> Check)
    {
        bool ran = false;
        CrashGuard.LastAct = () => ran = true;
        bool done = CrashGuard.RunLastAct(1000);
        CrashGuard.LastAct = () => throw new InvalidOperationException("deneme");
        bool threw = !CrashGuard.RunLastAct(1000);
        CrashGuard.LastAct = () => Thread.Sleep(3000);
        var clock = Stopwatch.StartNew();
        bool late = !CrashGuard.RunLastAct(150);
        CrashGuard.LastAct = null;
        Check(ran && done && threw && late && clock.ElapsedMilliseconds < 1500 && CrashGuard.RunLastAct(), "Çökme: kapanmadan önce fan karta veriliyor; kart cevap vermezse çıkış bekletilmiyor");
    }
}
