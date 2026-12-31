using System.Diagnostics;
using System.Text;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Input;
using RaytopusStudio.Core.Lighting;
using RaytopusStudio.Core.Timing;

static class DonguTestleri
{
    public static async Task Run(Action<bool, string> Check)
    {
        Zamanlayici(Check);
        await Dongu(Check);
        Kurallar(Check);
        Tuslar(Check);
        Baglantilar(Check);
        KasaIci(Check);
    }

    static void Zamanlayici(Action<bool, string> Check)
    {
        using var t = new PreciseTimer();
        // öteki test süreçleri beklemeleri uzatabilir, tutana kadar en çok 10 kez
        double Median(double ms, int n)
        {
            var all = new double[n];
            for (int i = 0; i < n; i++) { long s = Stopwatch.GetTimestamp(); t.Wait(ms); all[i] = Stopwatch.GetElapsedTime(s).TotalMilliseconds; }
            Array.Sort(all);
            return all[n / 2];
        }
        double best1 = double.MaxValue, best33 = double.MaxValue;
        for (int deneme = 0; deneme < 10 && (best1 >= 3 || best33 >= 36); deneme++)
        {
            best1 = Math.Min(best1, Median(1, 31));
            best33 = Math.Min(best33, Median(33.3, 7));
        }
        Check(best1 is >= .9 and < 3 && best33 is >= 33 and < 36, $"Zamanlayıcı: kısa beklemeler hassas (1 ms → {best1:0.00}, 33,3 ms → {best33:0.0})");

        using var signal = new AutoResetEvent(false);
        _ = Task.Run(async () => { await Task.Delay(30); signal.Set(); });
        var w = Stopwatch.StartNew();
        Check(t.Wait(5000, signal) && w.ElapsedMilliseconds < 1000, "Zamanlayıcı: işaret gelince beklemeyi keser");
        Check(!t.Wait(5, signal), "Zamanlayıcı: işaret yoksa süre dolunca döner");
        signal.Set();
        Check(t.Wait(0, signal) && !t.Wait(0, signal), "Zamanlayıcı: sıfır bekleme sadece işarete bakar");
    }

    internal static LoopDevice Dev(string name, int leds, DeviceBackend backend = DeviceBackend.Demo)
    {
        var d = new RgbDevice { Name = name, Backend = backend, ColorCount = leds, Location = name };
        d.BuildLayout();
        d.SaveBase();
        return new LoopDevice
        {
            Device = d,
            Surface = new LedSurface { Key = d.Key, Ordinal = 0, Xs = Enumerable.Range(0, leds).Select(i => i * 20.0).ToArray(), Ys = new double[leds], Frame = new Rgb[leds] },
            Decision = new ControlDecision(ControlKind.Live, "", "", 30, 0),
        };
    }

    internal static LightingProfile Prof(string effect, string color = "#FF0000") => new() { Layers = { new LightLayer { EffectId = effect, Color1 = color } } };

    static async Task Dongu(Action<bool, string> Check)
    {
        var engine = new LightingEngine();
        var sent = new List<(string Device, Rgb[] Frame)>();
        double audio = 0;
        bool failSend = false;
        using var loop = new LightingLoop(engine, (d, f) =>
        {
            if (Volatile.Read(ref failSend)) throw new InvalidOperationException("sahte gönderim hatası");
            lock (sent) sent.Add((d.Name, f));
        }, () => audio);
        int changes = 0;
        loop.FrameChanged += () => Interlocked.Increment(ref changes);
        LoopDevice a = Dev("A", 8), b = Dev("B", 3);
        engine.Load(Prof("rainbow-wave"), 0, false);
        loop.SetDevices(new[] { a, b });
        loop.Start();

        await Task.Delay(2300);
        await Bekle.UntilAsync(() => loop.MeasuredFps is > 27 and < 32, 6000); // işlemci doluysa hız sonradan oturur
        Check(loop.MeasuredFps is > 27 and < 32 && !loop.Resting, $"Döngü: hareketli efekt saniyede 30 kare ({loop.MeasuredFps:0.0})");
        lock (sent) Check(sent.Count == 0, "Döngü: canlı değilken (demo) cihazlara hiçbir şey gönderilmiyor");
        var kept = a.Frame;
        var copy = kept.ToArray();
        loop.Live = true;
        await Task.Delay(300);
        Check(!ReferenceEquals(kept, a.Frame) && kept.SequenceEqual(copy), "Döngü: gönderilen karenin içeriği sonradan değişmiyor");
        lock (sent) Check(sent.Any(s => s.Device == "A") && sent.Any(s => s.Device == "B" && s.Frame.Length == 3), "Döngü: her cihaz kendi karesini alıyor");

        engine.Load(Prof("static", "#00FF00"), loop.Now, false);
        loop.Wake();
        await Task.Delay(700);
        int before = Volatile.Read(ref changes);
        lock (sent) sent.Clear();
        await Task.Delay(1000);
        int idleSends; lock (sent) idleSends = sent.Count(s => s.Device == "A");
        Check(loop.Resting && Volatile.Read(ref changes) == before && idleSends <= 4, $"Döngü: durağan görüntüde dinleniyor (1 sn'de {idleSends} bakış), ekran boşuna çizilmiyor");
        var sw = Stopwatch.StartNew();
        engine.Load(Prof("static", "#0000FF"), loop.Now, false);
        loop.Wake();
        bool quick = Bekle.Until(() => a.Frame[0] == new Rgb(0, 0, 255), 500);
        Check(quick && sw.ElapsedMilliseconds < 120, $"Döngü: renk değişince dinlenmeden hemen çıkıyor ({sw.ElapsedMilliseconds} ms)");

        engine.Load(Prof("static", "#FF0000"), loop.Now, crossfade: true);
        loop.Wake();
        bool mid = Bekle.Until(() => a.Frame[0] is { R: > 20 and < 235, B: > 20 }, 600);
        Check(mid && Bekle.Until(() => a.Frame[0] == new Rgb(255, 0, 0), 1500) && Bekle.Until(() => loop.Resting, 1000), "Döngü: profil geçişi yumuşak akıyor, bitince yine dinleniyor");

        Volatile.Write(ref failSend, true);
        loop.Wake();
        Bekle.Until(() => loop.Errors > 0, 1500);
        Volatile.Write(ref failSend, false);
        engine.Load(Prof("static", "#123456"), loop.Now, false);
        loop.Wake();
        Check(loop.Errors > 0 && Bekle.Until(() => a.Frame[0] == new Rgb(0x12, 0x34, 0x56), 1500), $"Döngü: gönderim hatası döngüyü durdurmuyor ({loop.Errors} hata sayıldı)");

        loop.SetHighlight(new Dictionary<string, int[]> { [a.Device.Key] = new[] { 2, 99 } });
        var seen = new HashSet<Rgb>();
        for (int i = 0; i < 40; i++) { seen.Add(a.Frame[2]); await Task.Delay(15); }
        Check(seen.Count > 5 && a.Frame[1] == new Rgb(0x12, 0x34, 0x56) && !loop.Resting, "Döngü: sadece seçili LED yanıp sönüyor, geçersiz numara sorun çıkarmıyor");
        loop.SetHighlight(null);
        Check(Bekle.Until(() => loop.Resting && a.Frame[2] == new Rgb(0x12, 0x34, 0x56), 1500), "Döngü: seçim kalkınca asıl renk geri geliyor");

        loop.Identify(b);
        bool red = Bekle.Until(() => b.Frame[0] == new Rgb(255, 0, 0) && b.Frame[1] != new Rgb(0x12, 0x34, 0x56), 500);
        bool second = Bekle.Until(() => b.Frame[1] == new Rgb(255, 255, 255), 1500);
        Check(red && second && a.Frame[0] == new Rgb(0x12, 0x34, 0x56), "Döngü: LED sırası testi sadece seçilen cihazda, birer birer yanıyor");
        Check(Bekle.Until(() => b.Frame.All(c => c == new Rgb(0x12, 0x34, 0x56)), 4000), "Döngü: LED sırası testi kendiliğinden bitiyor");

        engine.Load(new LightingProfile { Layers = { new LightLayer { EffectId = "static", Color1 = "#000000" }, new LightLayer { EffectId = "static", Color1 = "#FFFFFF", Start = PlaybackStart.AnyKey, End = PlaybackEnd.Count } } }, loop.Now, false);
        loop.Wake();
        Bekle.Until(() => a.Frame[0] == Rgb.Black, 1000);
        loop.OnKey(0x1E);
        Check(Bekle.Until(() => a.Frame[0] != Rgb.Black, 500), "Döngü: tuşa basınca tetiklenen katman hemen başlıyor");
        engine.Load(Prof("rainbow-wave"), loop.Now, false);
        loop.Paused = true;
        await Task.Delay(150);
        lock (sent) sent.Clear();
        await Task.Delay(500);
        lock (sent) Check(sent.Count == 0 && loop.SecondsSinceTick < 1, "Döngü: uyku / kilit sırasında kare üretilmiyor ama döngü yaşıyor");
        loop.Paused = false;
        loop.Wake();
        Check(Bekle.Until(() => { lock (sent) return sent.Count > 5; }, 1000), "Döngü: uyandıktan sonra akış sürüyor");

        for (int i = 0; i < 60; i++)
        {
            loop.SetDevices(i % 2 == 0 ? new[] { a } : new[] { b, a, Dev("C" + i, i % 7) });
            engine.Load(Prof(i % 3 == 0 ? "fire" : "rain"), loop.Now, i % 2 == 0);
            await Task.Delay(8);
        }
        long errors = loop.Errors;
        await Task.Delay(300);
        Check(loop.Errors == errors && loop.SecondsSinceTick < .2, "Döngü: akış sırasında cihaz ve profil değişiklikleri sorunsuz");
        sw.Restart();
        loop.Dispose();
        Check(sw.ElapsedMilliseconds < 500, "Döngü: hemen kapanıyor");
    }

    static void Kurallar(Action<bool, string> Check)
    {
        var engine = new LightingEngine();
        var sent = new List<Rgb>();
        using var loop = new LightingLoop(engine, (_, f) => sent.Add(f[0]), () => 0) { Live = true };
        var d = Dev("RAM", 5);
        d.Decision = new ControlDecision(ControlKind.Static, "", "", 0, 0, MinIntervalSeconds: 2);
        loop.SetDevices(new[] { d });
        engine.Load(Prof("spectrum"), 0, false);
        for (double t = 0; t < 10; t += 1 / 30.0) loop.Tick(t);
        int distinct = sent.Distinct().Count();
        Check(d.Frame.Distinct().Count() == 1 && distinct is >= 3 and <= 6, $"Döngü: sabit renkli cihaz tek renk gösteriyor ve en fazla 2 sn'de bir değişiyor (10 sn'de {distinct} renk)");
        d.Decision = new ControlDecision(ControlKind.Off, "", "");
        sent.Clear();
        loop.Tick(11);
        Check(sent.Count == 0, "Döngü: kapalı cihaza kare gitmiyor");
        engine.Load(Prof("static"), 12, false);
        loop.Tick(12);
        Check(loop.Tick(12.1), "Döngü: değişmeyen görüntüyü kendisi fark ediyor");
        loop.SetDevices(Array.Empty<LoopDevice>());
        Check(loop.Tick(13), "Döngü: cihaz yokken sorunsuz");
    }

    static void Tuslar(Action<bool, string> Check)
    {
        var D = KeyInput.Decode;
        Check(D(0x1E, 0, 0x41) == (0x1E, false) && D(0x1E, 1, 0x41) == (0x1E, true), "Tuş: basma ve bırakma ayrılıyor");
        Check(D(0x1D, 2, 0x11) == (0x11D, false) && D(0x1D, 0, 0x11) == (0x1D, false), "Tuş: sağ ve sol Ctrl ayrılıyor");
        Check(D(0x1C, 2, 0x0D).Key == 0x11C && D(0x48, 2, 0x26).Key == 0x148 && D(0x48, 0, 0x68).Key == 0x48, "Tuş: sayı tuş takımı ile yön tuşları karışmıyor");
        Check(D(0x45, 0, 0x90).Key == 0x145 && D(0x1D, 4, 0x13).Key == 0x45, "Tuş: Num Lock ve Pause doğru");
        Check(D(0x2A, 2, 0xFF).Key == -1 && D(0, 0, 0).Key == -1, "Tuş: klavyenin ürettiği yapay tuşlar yok sayılıyor");
        using var k = new KeyInput();
        k.Start();
        k.Start();
        bool on = k.Active;
        k.Stop();
        k.Stop();
        Check(on && !k.Active, "Tuş: dinleyici açılıp kapanıyor");
    }

    static void Baglantilar(Action<bool, string> Check)
    {
        LightingProfile P(string name, params string[] apps) => new() { Name = name, LinkedApps = apps.ToList() };
        var ps = new[] { P("Benim"), P("Oyun", "cs2"), P("Film", "vlc"), P("Mavi") };
        HashSet<string> none = new(), cs = new(StringComparer.OrdinalIgnoreCase) { "cs2" }, vlc = new(StringComparer.OrdinalIgnoreCase) { "vlc" };

        var l = new ProfileLinks();
        Check(l.Check("Benim", ps, none) == null && l.Check("Benim", ps, cs) == "Oyun" && l.Check("Oyun", ps, cs) == null, "Bağlı profil: program açılınca bir kez geçiliyor");
        Check(l.Own("Oyun") == "Benim" && l.Own("Mavi") == "Mavi", "Bağlı profil: kapanırken kullanıcının kendi profili kaydediliyor");
        Check(l.Check("Oyun", ps, none) == "Benim", "Bağlı profil: program kapanınca öncekine dönülüyor");

        l = new ProfileLinks();
        l.Check("Benim", ps, cs);
        Check(l.Check("Mavi", ps, cs) == null && l.Check("Mavi", ps, none) == null, "Bağlı profil: kullanıcı elle değiştirdiyse seçimi korunuyor");

        l = new ProfileLinks();
        l.Check("Benim", ps, cs);
        Check(l.Check("Oyun", ps, vlc) == "Film" && l.Check("Film", ps, none) == "Benim", "Bağlı profil: bir programdan ötekine geçilse de asıl profile dönülüyor");

        l = new ProfileLinks();
        l.Check("Benim", ps, cs);
        l.Renamed("Benim", "Yeni ad");
        var renamed = new[] { P("Yeni ad"), ps[1], ps[2], ps[3] };
        Check(l.Check("Oyun", renamed, none) == "Yeni ad", "Bağlı profil: ad değişse de dönüş çalışıyor");

        l = new ProfileLinks();
        l.Check("Benim", ps, cs);
        Check(l.Check("Oyun", new[] { ps[1], ps[2] }, none) == null, "Bağlı profil: dönülecek profil silinmişse olduğu yerde kalıyor");
    }

    static void KasaIci(Action<bool, string> Check)
    {
        // tür 4 işlemci, tür 17 iki dolu bir boş yuva, tür 127 son
        var t = new List<byte>();
        void Add(byte type, byte[] body, params string[] texts)
        {
            t.Add(type); t.Add((byte)(body.Length + 4)); t.Add(0); t.Add(0);
            t.AddRange(body);
            foreach (var s in texts) { t.AddRange(Encoding.Latin1.GetBytes(s)); t.Add(0); }
            t.Add(0);
            if (texts.Length == 0) t.Add(0);
        }
        byte[] Ram(ushort mb, byte maker, byte part)
        {
            var b = new byte[0x28 - 4];
            b[0x0C - 4] = (byte)mb; b[0x0D - 4] = (byte)(mb >> 8); b[0x17 - 4] = maker; b[0x1A - 4] = part;
            return b;
        }
        Add(4, new byte[20], "AMD");
        Add(17, Ram(8192, 2, 3), "DIMM_A1", "Corsair", "CMN16GX4M2Z3200C16  ");
        Add(17, Ram(0, 0, 0));
        Add(17, Ram(8192, 2, 3), "DIMM_B1", "Corsair", "CMN16GX4M2Z3200C16");
        Add(127, Array.Empty<byte>());
        t.AddRange(new byte[] { 17, 99 }); // sondan sonra çöp
        var table = t.ToArray();
        var mods = InternalParts.MemoryModules(table);
        Check(mods.Count == 2 && mods[0] == ("Corsair", "CMN16GX4M2Z3200C16"), "Kasa içi: SMBIOS'tan takılı bellekler okunuyor, boş yuva atlanıyor");
        bool safe = true;
        var rnd = new Random(5);
        for (int i = 0; i < 4000 && safe; i++)
        {
            var cut = table[..rnd.Next(table.Length)];
            for (int k = 0; k < 3 && cut.Length > 0; k++) cut[rnd.Next(cut.Length)] = (byte)rnd.Next(256);
            try { InternalParts.MemoryModules(cut); } catch { safe = false; }
        }
        Check(safe, "Kasa içi: bozuk SMBIOS verisi hata çıkarmıyor");
        Check(InternalParts.RgbMemory("Corsair", "CMN16GX4M2Z3200C16") == "Corsair Vengeance RGB RT" && InternalParts.RgbMemory("Corsair", "CMK16GX4M2B3200C16") == null
              && InternalParts.RgbMemory("G Skill Intl", "F4-3600C16-8GTZNC") == "G.Skill Trident Z RGB" && InternalParts.RgbMemory("", "") == null, "Kasa içi: sadece ışıklı bellekler adlandırılıyor");
        Check(InternalParts.BoardName("NVIDIA GeForce RTX 4070 Ti", @"PCI\VEN_10DE&DEV_2782&SUBSYS_51321462&REV_A1") == "MSI GeForce RTX 4070 Ti"
              && InternalParts.BoardName("Microsoft Basic Display Adapter", @"ROOT\BasicDisplay") == null, "Kasa içi: ekran kartının üreticisi alt sistem numarasından bulunuyor");
        foreach (var p in InternalParts.Scan()) Console.WriteLine($"  Bu makinede: {p.Name} · {p.Detail} · {p.Needs}");
    }
}
