using System.Net;
using System.Net.Sockets;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Lighting;

static class HafizaTestleri
{
    static readonly HashSet<string> NoApps = new();

    public static async Task Run(Action<bool, string> Check)
    {
        Kural(Check);
        Dongu(Check);
        Bekci(Check);
        await Paketler(Check);
    }

    static RgbMode Mode(string name, uint flags, bool saves) => new()
    {
        Name = name, Flags = flags | (saves ? RgbMode.FlagAutomaticSave : 0), ColorsMin = 1, ColorsMax = 1, Colors = new[] { new Rgb(9, 8, 7) },
    };
    static RgbMode Direct(bool saves) => Mode("Direct", RgbMode.FlagHasPerLedColor, saves);
    static RgbMode Static(bool saves) => Mode("Static", RgbMode.FlagHasModeSpecificColor, saves);

    static RgbDevice Dev(params RgbMode[] modes) => new() { Name = "Kaydeden şerit", Location = "HID: sahte", Index = 0, ColorCount = 6, Modes = modes.ToList() };

    static void Kural(Action<bool, string> Check)
    {
        ControlDecision D(ControlOverride ov, params RgbMode[] modes) => DeviceRules.Decide(Dev(modes), ov, false, NoApps);

        var auto = D(ControlOverride.Auto, Static(true));
        Check(auto is { Kind: ControlKind.Static, Permanent: true, ModeIndex: 0 } && auto.Reason.Contains("kalıcı hafıza"), $"Hafıza: her değişikliği kaydeden ürün tanınıyor ve nedeni söyleniyor ({auto.Label})");
        Check(D(ControlOverride.Live, Static(true)) is { Kind: ControlKind.Static, Permanent: true }, "Hafıza: kullanıcı canlı seçse de kaydeden ürüne hareketli efekt gönderilmiyor");
        Check(D(ControlOverride.Auto, Direct(true)) is { Kind: ControlKind.Static, Permanent: true }, "Hafıza: Direct modu da kaydediyorsa canlı sürülmüyor");
        Check(D(ControlOverride.Auto, Direct(false), Static(true)) is { Kind: ControlKind.Live, Permanent: false, ModeIndex: 0 }, "Hafıza: kaydetmeyen Direct modu varsa ürün canlı sürülüyor");
        Check(D(ControlOverride.Static, Direct(false), Static(true)) is { Permanent: false, ModeIndex: 0 }, "Hafıza: sabit renk seçilince de kaydetmeyen mod kullanılıyor");
        Check(D(ControlOverride.Auto, Static(false)) is { Kind: ControlKind.Static, Permanent: false, MinIntervalSeconds: 2 }, "Hafıza: kaydetmeyen üründe eski kural sürüyor (en fazla 2 sn'de bir)");
        Check(D(ControlOverride.Off, Static(true)).Kind == ControlKind.Off, "Hafıza: kapalı ürüne hiçbir şey gönderilmiyor");
    }

    // aynı karenin yeniden verilmesi yazma sayılmaz
    static void Dongu(Action<bool, string> Check)
    {
        var engine = new LightingEngine();
        var writes = new List<Rgb>();
        Rgb[]? last = null;
        double t = 0;
        bool whole = true;
        using var loop = new LightingLoop(engine, (_, f) =>
        {
            whole &= f.Distinct().Count() == 1;
            if (last == null || !f.AsSpan().SequenceEqual(last)) writes.Add(f[0]);
            last = f;
        }, () => 0) { Live = true };
        var d = DonguTestleri.Dev("Kaydeden şerit", 6);
        d.Decision = new ControlDecision(ControlKind.Static, "", "", 0, 0) { Permanent = true };
        loop.SetDevices(new[] { d });
        void Play(LightingProfile p) => engine.Load(p, t, false);
        void Run(double seconds, double fps = 30) { for (double end = t + seconds; t < end; t += 1 / fps) loop.Tick(t); }

        foreach (var p in LightingProfile.Presets())
        {
            bool still = p.Layers.All(l => l.EffectId == "static" || !l.Enabled);
            if (still) continue;
            Play(p);
            Run(600, 10);
            Check(writes.Count == 0, $"Hafıza: hareketli profil 10 dakikada hiç yazmıyor ({p.Name})");
            writes.Clear();
            last = null;
        }
        Check(d.Frame.All(c => c == Rgb.Black), "Hafıza: önizleme, üründe olmayan bir ışığı göstermiyor");

        Play(DonguTestleri.Prof("static", "#00FF00"));
        Run(LightingLoop.PermanentSettle - .5);
        int early = writes.Count;
        Run(3600, 5);
        Check(early == 0 && writes.SequenceEqual(new[] { new Rgb(0, 255, 0) }) && whole, "Hafıza: duran renk birkaç saniye sonra, tam bir kez yazılıyor (sonraki bir saatte yeniden yazılmıyor)");
        Check(d.Frame.All(c => c == new Rgb(0, 255, 0)), "Hafıza: yazılan renk önizlemede görünüyor");

        // renk seçicide 6 sn sürükleme
        writes.Clear();
        for (int i = 0; i < 60; i++) { Play(DonguTestleri.Prof("static", $"#{i * 4:X2}40FF")); Run(.1); }
        Check(writes.Count == 0, "Hafıza: renk seçerken ara tonlar yazılmıyor");
        Run(5);
        Check(writes.SequenceEqual(new[] { new Rgb(59 * 4, 0x40, 0xFF) }), "Hafıza: seçim bitince yalnızca son renk yazılıyor");

        writes.Clear();
        loop.SetHighlight(new Dictionary<string, int[]> { [d.Device.Key] = new[] { 1, 2 } });
        Run(20);
        bool blinks = d.Frame[1] != d.Frame[0];
        loop.SetHighlight(null);
        loop.Identify(d);
        Run(20);
        Check(blinks && writes.Count == 0, "Hafıza: seçili LED'ler yalnızca ekranda yanıp sönüyor, sıra denemesi yapılmıyor");

        Play(LightingProfile.Presets().First(p => p.Layers.Any(l => l.EffectId != "static" && l.Enabled)));
        Run(120, 10);
        Check(writes.Count == 0 && d.Frame.All(c => c == new Rgb(59 * 4, 0x40, 0xFF)), "Hafıza: hareketli efekte dönülünce üründe son renk kalıyor");
    }

    static void Bekci(Action<bool, string> Check)
    {
        long ms = 0;
        var guard = new MemoryGuard(() => ms);
        RgbDevice a = Dev(Static(true)), b = new() { Name = "Öteki", Location = "HID: öteki", Index = 1, ColorCount = 1 };
        int Burst(RgbDevice d) { int n = 0; while (n < 1000 && guard.Spend(d)) n++; return n; }

        int first = Burst(a), other = Burst(b);
        ms += 3_600_000;
        int hour = Burst(a);
        ms += 30L * 24 * 3_600_000;
        int month = Burst(a);
        Check(first == MemoryGuard.Burst && other == MemoryGuard.Burst && hour == 1 && month == MemoryGuard.Burst, $"Hafıza: art arda en çok {first} yazma, sonra saatte bir; ürünler birbirinin hakkını yemiyor");

        ms = 0;
        guard = new MemoryGuard(() => ms);
        int day = 0;
        for (; ms < 24L * 3_600_000; ms += 1000) if (guard.Spend(a)) day++;
        Check(day <= MemoryGuard.Burst + 24, $"Hafıza: bir hata her saniye yazmak istese bile günde en çok {day} yazma (10.000 yazma {10000 / day} güne yayılır)");

        var red = new Rgb(255, 0, 0);
        bool before = guard.Shows(a, 0, red);
        guard.Written(a, 0, red);
        Check(!before && guard.Shows(a, 0, red) && !guard.Shows(a, 1, red) && !guard.Shows(a, 0, Rgb.Black) && !guard.Shows(b, 0, red), "Hafıza: üründe duran renk ve mod hatırlanıyor");
        guard.Forget(a);
        bool forgot = !guard.Shows(a, 0, red);
        guard.Written(a, 0, red);
        guard.ForgetAll();
        Check(forgot && !guard.Shows(a, 0, red) && Burst(a) < MemoryGuard.Burst, "Hafıza: rengi unutmak yazma hakkını geri vermiyor");
    }

    static async Task Paketler(Action<bool, string> Check)
    {
        const uint saves = RgbMode.FlagAutomaticSave;
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var fake = new SahteOpenRgb(port, Yardimci.Controller("Kaydeden şerit", "Örnek", @"HID: \\?\hid#vid_1234&pid_0001&mi_00#x", 4,
            new[] { ("Static", Yardimci.ModeColor | saves, 1u, 1u, 2u), ("Rainbow", saves, 0u, 0u, 0u) }, new[] { ("Şerit", 6, 0, 0) }));
        // 1050-1052 LED, 1100-1101 mod, 1102 cihaza kaydet
        int Writes() => fake.Packets.Count(p => p.Id >= 1050);
        var memory = new MemoryGuard();
        Rgb[] green = Bekle.Solid(6, 0, 200, 0), blue = Bekle.Solid(6, 0, 0, 200);

        async Task<(OpenRgbClient Client, DeviceRouter Router, RgbDevice Device)> Connect()
        {
            var c = new OpenRgbClient();
            await c.ConnectAsync("127.0.0.1", port, "Test", TimeSpan.FromSeconds(2));
            var device = (await c.GetDevicesAsync())[0];
            return (c, new DeviceRouter(c, memory), device);
        }
        async Task<int> Sent(DeviceRouter r, Rgb[] frame, int ms = 350)
        {
            int before = Writes();
            for (int i = 0; i < ms / 25; i++) { r.Submit(0, (Rgb[])frame.Clone()); await Task.Delay(25); }
            return Writes() - before;
        }

        var (client, router, d) = await Connect();
        var dec = DeviceRules.Decide(d, ControlOverride.Auto, false, NoApps);
        Check(dec is { Permanent: true, Kind: ControlKind.Static }, "Hafıza: OpenRGB'nin 'kendiliğinden kaydeder' bilgisi okunuyor");
        router.SetTargets(new[] { (d, dec) });
        router.Finish(ExitBehavior.Off, _ => null);
        router.SetTargets(new[] { (d, dec) });
        router.Finish(ExitBehavior.Restore, x => (1, x.Modes[1]));
        await Task.Delay(100);
        Check(Writes() == 0, "Hafıza: Raytopus'un hiç yazmadığı ürüne çıkışta da dokunulmuyor");

        router.SetTargets(new[] { (d, dec) });
        int once = await Sent(router, green, 700);
        Check(once == 1 && fake.Packets[^1] is { Id: 1101 } && fake.Mode() == 0, $"Hafıza: aynı renk bir kez yazılıyor ({once} paket)");

        router.Finish(ExitBehavior.Off, _ => null, brief: true);
        router.SetTargets(new[] { (d, dec) });
        Check(await Sent(router, green) == 0, "Hafıza: kilit ekranı ve uyku yazma yaptırmıyor");

        router.Dispose();
        client.Dispose();
        (client, router, d) = await Connect();
        router.SetTargets(new[] { (d, dec) });
        Check(await Sent(router, green) == 0, "Hafıza: OpenRGB'ye yeniden bağlanınca aynı renk yeniden yazılmıyor");
        Check(await Sent(router, blue) == 1, "Hafıza: yeni renk bir kez yazılıyor");

        // üretici programı araya girdi
        router.SetTargets(new[] { (d, new ControlDecision(ControlKind.Paused, "", "")) });
        router.SetTargets(new[] { (d, dec) });
        Check(await Sent(router, blue) == 1, "Hafıza: başka program yazmış olabilirse renk bir kez yenileniyor");

        int n = Writes();
        router.Finish(ExitBehavior.Restore, x => (1, x.Modes[1]));
        await Task.Delay(100);
        Check(Writes() - n == 1 && fake.Mode() == 1, "Hafıza: çıkışta 'eski mod' için bir kez yazılıyor");
        Check(fake.Packets.All(p => p.Id != 1102), "Hafıza: 'cihaza kaydet' komutu hiç gönderilmiyor");

        router.SetTargets(new[] { (d, dec) });
        n = Writes();
        for (int i = 0; i < 150; i++) { router.Submit(0, Bekle.Solid(6, (byte)i, 1, 1)); await Task.Delay(8); }
        await Task.Delay(100);
        Check(Writes() - n is > 5 and <= MemoryGuard.Burst, $"Hafıza: sürekli değişen renk en çok {MemoryGuard.Burst} kez yazılıyor (150 farklı renk verildi, {Writes() - n} yazıldı)");
        router.Dispose();
        client.Dispose();
        fake.Crash();
    }
}
