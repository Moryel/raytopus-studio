using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Discovery;

// gerçek OpenRGB çalıştırılmaz
static class ArkaPlanTestleri
{
    public static async Task Run(Action<bool, string> Check)
    {
        Kararlar(Check);
        Hatirlama(Check);
        Kapanmalar(Check);
        Kapsam(Check);
        AyarDosyasi(Check);
        Surec(Check);
        await YoneticiTestleri.RunScenes(Check, TakilanUrun, EkranKarti, Cokme, KendiOpenRgb, Uyku, KapatAc, AcilirkenKapat, Taninmayan);
    }

    const string Exe = @"C:\Program Files\OpenRGB\OpenRGB.exe";
    static readonly EngineTarget Klavye = new("1532:0211", "Razer BlackWidow Chroma Overwatch", DeviceType.Keyboard), Fare = new("1038:1234", "SteelSeries Fare", DeviceType.Mouse);
    static readonly EngineOff Kapali = Off();
    static EngineOff Off(params string[] brands) => new(new HashSet<string> { "Razer Cynosa Chroma" }, brands.ToHashSet());

    sealed class SahteSurec : IEngineProcess
    {
        public int Id => 4242;
        public bool HasExited { get; set; }
        public bool Killed;
        public void Kill() => Killed = true;
        public void Dispose() { }
    }

    sealed class Duzen
    {
        public long Now = 1000;
        public ServiceState Service;
        public string? Installed = Exe;
        public bool Other, LaunchFails, Elevated;
        public readonly List<(string Exe, IReadOnlyList<string> Args, SahteSurec P)> Started = new();
        public readonly List<(Dictionary<string, int> Unknown, string? Stamp)> Saved = new();
        public readonly OpenRgbEngine E;
        public SahteSurec P => Started[^1].P;

        public Duzen(EngineMode mode = EngineMode.Auto)
        {
            E = new OpenRgbEngine
            {
                Mode = mode, BasePort = 46743, FindExe = _ => Installed, QueryService = () => Service, IsOtherRunning = _ => Other, Clock = () => Now,
                ReadNames = _ => new[] { "Razer Blackwidow Chroma Overwatch", "Razer Cynosa Chroma", "Corsair M65", "ENE SMBus DRAM" }, IsElevated = () => Elevated,
                Launch = (exe, args) =>
                {
                    if (LaunchFails) throw new IOException("dosya bozuk");
                    var p = new SahteSurec();
                    Started.Add((exe, args, p));
                    return p;
                },
            };
            E.MemoryChanged += (m, s) => Saved.Add((m, s));
        }

        public bool Turn(EngineOff off, params EngineTarget[] targets)
        {
            var step = E.Plan(targets, off, Other);
            if (step == EngineStep.Stop) { E.Stop(); step = E.Plan(targets, off, Other); }
            if (step == EngineStep.Start) E.Start(off);
            return E.IsRunning;
        }

        public bool Turn(params EngineTarget[] targets) => Turn(Kapali, targets);
    }

    static RgbDevice Bulunan(EngineTarget t) => new() { Backend = DeviceBackend.OpenRgb, Name = t.Name, Type = t.Type, Location = $@"HID: \\?\hid#vid_{t.Id[..4]}&pid_{t.Id[5..]}&mi_00#x", ColorCount = 5 };

    static void Kararlar(Action<bool, string> Check)
    {
        var d = new Duzen();
        Check(!d.Turn() && d.Started.Count == 0 && d.E.State == EngineState.NotNeeded, "Arka plan: OpenRGB'ye sorulacak ürün yoksa program hiç açılmıyor");
        Check(d.Turn(Klavye) && d.E is { State: EngineState.Running, Port: >= 46743 } && d.Started[0].Exe == Exe, "Arka plan: Raytopus'un süremediği ürün takılınca kendiliğinden açılıyor");
        var args = d.Started[0].Args;
        Check(string.Join(" ", args) == $"--server --server-host 127.0.0.1 --server-port {d.E.Port} --config {OpenRgbEngine.Folder} --noautoconnect",
            "Arka plan: yalnızca bu bilgisayardan erişilen sunucu olarak, penceresiz ve kendi ayar klasörüyle açılıyor");
        d.E.Report(new[] { Bulunan(Klavye) }, new[] { Klavye });
        d.Now += 600_000;
        Check(d.Turn(Klavye) && d.Started.Count == 1 && !d.P.Killed, "Arka plan: tanıdığı ürün takılı oldukça açık kalıyor, yeniden başlatılmıyor");
        Check(d.Turn() && !d.P.Killed, "Arka plan: ürün çıkarılınca hemen kapanmıyor (bir an kopmuş olabilir)");
        d.Now += 31_000;
        Check(!d.Turn() && d.P.Killed && d.E.State == EngineState.NotNeeded, "Arka plan: ürün geri gelmezse kapanıyor");

        var off = new Duzen(EngineMode.Off);
        var auto = new Duzen { Service = ServiceState.Disabled };
        var on = new Duzen(EngineMode.On) { Service = ServiceState.Disabled };
        Check(!off.Turn(Klavye) && off.E is { State: EngineState.Off, OffByService: false }, "Arka plan: kullanıcı kapattıysa açılmıyor");
        Check(!auto.Turn(Klavye) && auto.Started.Count == 0 && auto.E is { State: EngineState.Off, OffByService: true }, "Arka plan: OpenRGB hizmetini devre dışı bırakan kullanıcıya sormadan açılmıyor");
        Check(on.Turn(Klavye), "Arka plan: kullanıcı isterse hizmet devre dışıyken de program açılıyor");
        on.E.Mode = EngineMode.Off;
        Check(!on.Turn(Klavye) && on.P.Killed, "Arka plan: ayar kapatılınca program hemen kapanıyor");

        var none = new Duzen { Installed = null };
        Check(!none.Turn(Klavye) && none.E.State == EngineState.NotInstalled, "Arka plan: OpenRGB kurulu değilse hiçbir şey çalıştırılmıyor");

        var own = new Duzen();
        own.Turn(Klavye);
        own.Other = true;
        Check(!own.Turn(Klavye) && own.P.Killed && own.E.State == EngineState.Own, "Arka plan: kullanıcı kendi OpenRGB'sini açınca Raytopus'unki çekiliyor");
        own.Other = false;
        Check(own.Turn(Klavye) && own.Started.Count == 2, "Arka plan: kullanıcınınki kapanınca yeniden açılıyor");
        var service = new Duzen { Service = ServiceState.Running };
        Check(!service.Turn(Klavye) && service.E.State == EngineState.Own, "Arka plan: OpenRGB hizmeti çalışıyorsa ikinci kopya açılmıyor");

        var brand = new Duzen();
        brand.Turn(Klavye);
        Check(brand.Turn(Off("Corsair"), Klavye) && brand.Started.Count == 2 && brand.Started[0].P.Killed, "Arka plan: iCUE gibi bir program açılınca o markayı bırakmak için yeniden başlatılıyor");

        var admin = new Duzen { Elevated = true };
        Check(!admin.Turn(Klavye) && admin.Started.Count == 0 && admin.E.Error!.Contains("yönetici"), "Arka plan: Raytopus yönetici olarak açıkken OpenRGB açılmıyor, nedeni söyleniyor");

        var closed = new Duzen();
        closed.E.Plan(new[] { Klavye }, Kapali, false);
        closed.E.Dispose();
        Check(closed.E.Start(Kapali) == 0 && closed.Started.Count == 0, "Arka plan: Raytopus kapanırken yeni program açılmıyor");
    }

    static void Hatirlama(Action<bool, string> Check)
    {
        Dictionary<string, int> memory = new();
        string? stamp = null;
        int starts = 0;
        for (int session = 0; session < 5; session++)
        {
            var d = new Duzen();
            d.E.Load(memory, stamp);
            for (int i = 0; i < 20; i++)
            {
                if (d.Turn(Fare)) d.E.Report(Array.Empty<RgbDevice>(), new[] { Fare });
                d.Now += 5000;
            }
            starts += d.Started.Count;
            if (session == 0) Check(d.Started.Count == 1 && d.P.Killed && d.E.IsUnknown(Fare.Id), "Arka plan: tanımadığı ürün için açık kalmıyor, aynı açılışta yeniden denenmiyor");
            if (d.Saved.Count > 0) (memory, stamp) = d.Saved[^1];
        }
        Check(starts == OpenRgbEngine.MaxMisses && memory[Fare.Id] == OpenRgbEngine.MaxMisses, $"Arka plan: tanınmayan ürün {OpenRgbEngine.MaxMisses} açılıştan sonra bir daha sorulmuyor ({starts} açılış)");

        var known = new Duzen();
        known.E.Load(memory, stamp);
        Check(!known.Turn(Fare) && known.Turn(Fare, Klavye), "Arka plan: tanınmayan ürün, yeni takılan başka bir ürünün sorulmasını engellemiyor");
        known.E.Report(new[] { Bulunan(Klavye) }, new[] { Fare, Klavye });
        known.Now += 60_000;
        Check(known.Turn(Fare, Klavye), "Arka plan: ürünlerden birini tanıyorsa açık kalıyor");

        var again = new Duzen();
        again.E.Load(memory, stamp);
        again.Turn(Fare);
        again.E.Forget();
        Check(again.Turn(Fare), "Arka plan: \"Tara\" düğmesi tanınmayan ürünü yeniden sorduruyor");
        var updated = new Duzen();
        updated.E.Load(memory, "eski sürüm");
        Check(updated.Turn(Fare) && updated.Saved[^1].Unknown.Count == 0, "Arka plan: OpenRGB güncellenince tanımadığı ürünler yeniden soruluyor");

        var slow = new Duzen();
        slow.Turn(Fare);
        slow.E.Report(Array.Empty<RgbDevice>(), new[] { Fare });
        slow.Now += 15_000;
        slow.E.Report(new[] { Bulunan(Klavye) }, new[] { Fare });
        slow.Now += 15_000;
        bool open = slow.Turn(Fare);
        slow.E.Report(new[] { Bulunan(Klavye), Bulunan(Fare) }, new[] { Fare });
        slow.Now += 60_000;
        Check(open && slow.Turn(Fare) && slow.Saved.All(s => s.Unknown.Count == 0), "Arka plan: tarama sürerken ürün tanınmıyor sayılmıyor");
    }

    static void Kapanmalar(Action<bool, string> Check)
    {
        var d = new Duzen();
        var gaps = new List<long>();
        for (int i = 0; i < 40 && d.E.State != EngineState.Failed; i++)
        {
            int before = d.Started.Count;
            d.Turn(Klavye);
            if (d.Started.Count > before) { gaps.Add(d.Now); d.P.HasExited = true; }
            d.Now += 1000;
        }
        Check(d.Started.Count == OpenRgbEngine.MaxCrashes && d.E.State == EngineState.Failed && gaps[1] - gaps[0] >= 5000 && gaps[2] - gaps[1] > gaps[1] - gaps[0],
            $"Arka plan: durmadan kapanan program giderek seyrek denenip bırakılıyor ({string.Join(", ", gaps.Select(g => $"{(g - 1000) / 1000}. sn"))})");
        d.Now += 3_600_000;
        Check(!d.Turn(Klavye), "Arka plan: bırakılan program kendi kendine yeniden denenmiyor");
        Check(d.Turn(Klavye, Fare), "Arka plan: yeni bir ürün takılınca bir kez daha deneniyor");

        var once = new Duzen();
        once.Turn(Klavye);
        once.E.Report(new[] { Bulunan(Klavye) }, new[] { Klavye });
        once.Now += 3_600_000;
        once.P.HasExited = true;
        Check(!once.Turn(Klavye) && once.E.State == EngineState.Waiting, "Arka plan: kapanan program bekleniyor");
        once.Now += 5000;
        Check(once.Turn(Klavye), "Arka plan: kapanan program 5 sn sonra yeniden açılıyor");

        var mute = new Duzen();
        mute.Turn(Klavye);
        mute.Now += 31_000;
        Check(!mute.Turn(Klavye) && mute.P.Killed && mute.E.Error!.Contains("cevap vermedi"), "Arka plan: açılıp cevap vermeyen program kapatılıyor");
        var lost = new Duzen();
        lost.Turn(Klavye);
        lost.E.Report(new[] { Bulunan(Klavye) }, new[] { Klavye });
        lost.Now += 100_000;
        lost.E.Lost();
        lost.Now += 10_000;
        bool patient = lost.Turn(Klavye);
        lost.Now += 25_000;
        Check(patient && !lost.Turn(Klavye) && lost.Started[0].P.Killed, "Arka plan: bağlantı kopup geri gelmezse program yeniden başlatılıyor");
        var broken = new Duzen { LaunchFails = true };
        Check(!broken.Turn(Klavye) && broken.E.Error!.Contains("dosya bozuk"), "Arka plan: açılamayan programın nedeni saklanıyor");
    }

    static void Kapsam(Action<bool, string> Check)
    {
        UsbDeviceInfo U(string id, string vendor, string product, DeviceType? kind = null) => new(id[..4], id[5..], vendor, product, "USB\\x") { Kind = kind };
        var mine = new[] { U("1532:022A", "Razer", "Razer Cynosa Chroma"), U("1B1C:0C1A", "Corsair", "Lighting Node CORE"), U("0B05:1939", "ASUS", "AURA LED Controller"), U("1B1C:2B07", "Corsair", "K65 PLUS Wireless Receiver") };
        var elite = U("1532:0211", "Razer", "Razer BlackWidow Chroma Overwatch");
        var m65 = U("1B1C:1B2E", "Corsair", "Corsair M65");
        var gpu = new InternalPart(DeviceType.Gpu, "Zotac GeForce RTX 4060 Ti", "ekran kartı", "OpenRGB", Id: "10DE:2803:19DA:2717");
        var ram = new InternalPart(DeviceType.Dram, "G.Skill Trident Z RGB", "2 modül", "OpenRGB", 2);
        var none = new HashSet<string>();

        string Ids(IEnumerable<UsbDeviceInfo> usb, IReadOnlySet<string> apps, params InternalPart[] parts) =>
            string.Join(" ", OpenRgbEngine.Targets(usb, parts, apps).Where(t => t != EngineTarget.Computer).Select(t => t.Id));
        Check(Ids(mine, none, ram) == "", "Arka plan: Raytopus'un kendi sürdüğü modeller ve bellek için OpenRGB'ye sorulmuyor");
        Check(Ids(mine.Append(elite).Append(m65), none, gpu) == "1532:0211 1B1C:1B2E 10DE:2803:19DA:2717", "Arka plan: sürücüsü olmayan USB ürünleri ve ekran kartı soruluyor");
        Check(Ids(new[] { elite, m65 }, new HashSet<string> { "iCUE", "Razer Synapse" }) == "1532:0211",
            "Arka plan: iCUE açıkken Corsair sorulmuyor; Synapse açıkken Razer sorulur (renkler Chroma'dan gider)");

        Check(!OpenRgbEngine.OffFor(new[] { U("0B05:1845", "ASUS", "ROG Gladius II") }, [], none).Covers("ASUS Aura Motherboard"), "Arka plan: ASUS fare takılıyken anakart algılayıcısı açık kalıyor");
        var off = OpenRgbEngine.OffFor(mine.Append(m65), new[] { gpu }, none);
        Check(off.Covers("Razer Cynosa Chroma") && off.Covers("Corsair Lighting Node Core") && off.Covers("ASUS Aura Motherboard") && off.Covers("Corsair Slipstream Wireless Receiver SW")
              && !off.Covers("Razer Blackwidow Chroma Overwatch") && !off.Covers("Corsair M65") && off.Covers("ASUS ROG Gladius II") && !off.Covers("ASUS ROG Gladius III Wireless 2.4Ghz"), "Arka plan: OpenRGB, Raytopus'un sürdüğü cihazlara dokunmuyor");
        Check(off.Covers("ENE SMBus DRAM") && off.Covers("Corsair Vengeance RGB DRAM") && off.Covers("MSI-RGB") && off.Covers("MSI GeForce RTX 4070 Ti Gaming X Trio") && !off.Covers("ZOTAC GAMING GeForce RTX 4070 Trinity"),
            "Arka plan: çekirdek sürücüsü isteyen ve sürdüğümüz kartın algılayıcıları kapalı, öteki kartlarınki açık");
        UsbDeviceInfo bolt = U("046D:C548", "Logitech", "USB Receiver"), lightspeed = U("046D:C547", "Logitech", "USB Receiver");
        Check(Ids(new[] { bolt }, none) == "" && Ids(new[] { bolt, lightspeed }, none) == "046D:C547"
              && OpenRgbEngine.OffFor(new[] { bolt }, Array.Empty<InternalPart>(), none) is var office && office.Covers("Logitech Lightspeed Receiver") && office.Covers("Logitech HID++ 2.0")
              && !OpenRgbEngine.OffFor(new[] { bolt, lightspeed }, Array.Empty<InternalPart>(), none).Covers("Logitech HID++ 2.0"),
            "Arka plan: OpenRGB, MX Master'ın alıcısını yoklamıyor; oyuncu alıcısı takılıysa ona sorulur");
        var board = OpenRgbEngine.OffFor(new[] { elite }, Array.Empty<InternalPart>(), none);
        Check(!board.Covers("ASUS Aura Motherboard"), "Arka plan: tanınmayan bir ASUS anakartı OpenRGB'ye bırakılıyor");
        var icue = OpenRgbEngine.OffFor(new[] { elite, m65 }, new[] { gpu }, new HashSet<string> { "iCUE", "MSI Center" });
        Check(icue.Covers("Corsair M65") && icue.Covers("MSI GeForce RTX 4070 Ti Gaming X Trio") && !icue.Covers("Razer Blackwidow Chroma Overwatch") && icue.Signature != board.Signature,
            "Arka plan: üretici programı açık olan markanın bütün algılayıcıları kapanıyor");

        var names = new[] { "Razer Blackwidow Chroma Overwatch", "Razer Viper", "Razer DeathAdder V2", "MSI GeForce RTX 4070 Ti Gaming X Trio", "NZXT Kraken 2024 ELITE Series RGB", "Lenovo" };
        string? Match(string p) => OpenRgbInstall.Match(names, p);
        Check(Match("Razer BlackWidow Chroma Overwatch") == names[0] && Match("Razer DeathAdder V2 Gaming Mouse") == names[2] && Match("MSI RTX 4070 Ti Gaming X Trio") == names[3] && Match("NZXT Kraken 2024 Elite RGB") == names[4],
            "Arka plan: ürün, kurulu OpenRGB'nin listesinde farklı yazılışıyla bulunuyor");
        Check(Match("Razer Cynosa Chroma") == null && Match("Lenovo USB Receiver") == null && Match("USB Receiver") == null && Match("") == null, "Arka plan: benzemeyen ad listede varmış gibi gösterilmiyor");
        Check(OpenRgbEngine.Finds(new[] { Bulunan(Klavye) }, Klavye) && !OpenRgbEngine.Finds(new[] { Bulunan(Klavye) }, Fare)
              && OpenRgbEngine.Finds(new[] { new RgbDevice { Type = DeviceType.Gpu, Name = "ZOTAC GAMING GeForce RTX 4060 Ti Twin Edge", Location = "I2C: NVAPI" } }, new("10DE:2782:1462:5132", gpu.Name, DeviceType.Gpu))
              && !OpenRgbEngine.Finds(new[] { Bulunan(Klavye) }, EngineTarget.Computer), "Arka plan: sorulan ürün OpenRGB'nin listesinde kimliğiyle, ekran kartı yongasıyla aranıyor");

        string Why(Duzen d, EngineTarget t) { d.Turn(t); return d.E.Explain(t.Id, t.Name); }
        Check(Why(new Duzen { Service = ServiceState.Disabled }, Klavye).StartsWith("Işığını OpenRGB sürebiliyor, ama kullanımı kapalı") && Why(new Duzen(EngineMode.Off), Fare).Contains("bilinmiyor"),
            "Arka plan: OpenRGB kapalıyken ürünü tanıyıp tanımadığı doğru söyleniyor");
        Check(Why(new Duzen { Installed = null }, Klavye).Contains("OpenRGB kurulursa") && Why(new Duzen(), Klavye).Contains("soruluyor") && Why(new Duzen { Other = true }, Klavye).Contains("açık olan OpenRGB"),
            "Arka plan: kurulu değil / soruluyor / kullanıcınınki açık ayrı ayrı söyleniyor");
    }

    static void AyarDosyasi(Action<bool, string> Check)
    {
        var user = JsonNode.Parse("""{ "PhilipsHueDevices": { "bridges": [ { "ip": "10.0.0.5" } ] }, "DebugDevices": { "devices": [ {} ] }, "Theme": { "theme": "dark" }, "Detectors": { "detectors": { "Razer Viper": false } } }""")!.AsObject();
        var before = JsonNode.Parse("""{ "Kalan": { "a": 1 }, "GoveeDevices": { "devices": [ { "ip": "eski" } ] } }""")!.AsObject();
        var off = new EngineOff(new HashSet<string> { "Razer Cynosa Chroma" }, new HashSet<string> { "NZXT" });
        var c = OpenRgbEngine.BuildConfig(before, user, new[] { "Razer Cynosa Chroma", "Razer Viper", "NZXT Hue 2", "ENE SMBus DRAM" }, off);
        bool On(string name) => (bool)c["Detectors"]!["detectors"]![name]!;
        Check(On("Razer Viper") && !On("Razer Cynosa Chroma") && !On("NZXT Hue 2") && !On("ENE SMBus DRAM"), "Arka plan ayarı: bütün algılayıcılar açık, Raytopus'unkiler ve sürücü isteyenler kapalı");
        Check(!On("Kingston Fury DDR5 DRAM"), "Arka plan ayarı: program hiç çalışmamış olsa da bellek algılayıcıları kapalı yazılıyor");
        Check((string?)c["PhilipsHueDevices"]!["bridges"]![0]!["ip"] == "10.0.0.5" && c["DebugDevices"] == null && c["Theme"] == null && c["GoveeDevices"] == null && c["Kalan"] != null,
            "Arka plan ayarı: kullanıcının OpenRGB'de tanıttığı ağ lambaları alınıyor, öteki ayarları alınmıyor");

        var d = new Duzen();
        d.Turn(Klavye);
        var written = OpenRgbInstall.ReadConfig(OpenRgbEngine.ConfigPath);
        Check(written != null && (bool)written["Detectors"]!["detectors"]!["Razer Blackwidow Chroma Overwatch"]! && OpenRgbEngine.ConfigPath.StartsWith(AppPaths.Data), "Arka plan ayarı: Raytopus'un kendi klasörüne yazılıyor");
        Check(OpenRgbInstall.Detectors(written!).Contains("Corsair M65") && OpenRgbInstall.ReadConfig(@"C:\yok.json") == null, "Arka plan ayarı: ürün listesi ayar dosyasından okunuyor");
        var here = OpenRgbInstall.Names(OpenRgbInstall.FindExe(null));
        Console.WriteLine($"  Bu makinede: {OpenRgbInstall.FindExe(null) ?? "OpenRGB yok"} · tanıdığı ürün: {here.Count}");
    }

    static void Surec(Action<bool, string> Check)
    {
        string self = Environment.ProcessPath!;
        bool Listening(int port) => System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);
        static bool Gone(int pid) { try { using var p = Process.GetProcessById(pid); return p.HasExited; } catch (ArgumentException) { return true; } }
        static bool Until(Func<bool> ok, int ms) { var sw = Stopwatch.StartNew(); while (sw.ElapsedMilliseconds < ms) { if (ok()) return true; Thread.Sleep(50); } return ok(); }

        const string OwnLog = "raytopus-testi-46801.log";
        using (var p = new OpenRgbEngine().Launch(self, OpenRgbEngine.Arguments(46801, OpenRgbEngine.Folder)))
        {
            bool up = Until(() => Listening(46801), 8000);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            Check(up && File.Exists(Path.Combine(OpenRgbEngine.Folder, "logs", OwnLog)) && !File.Exists(Path.Combine(roaming, "OpenRGB", "logs", OwnLog)),
                "Arka plan süreci: programın kendi klasörüne yazdıkları da Raytopus'un klasörüne gidiyor, kullanıcınınkine değil");
            using var seen = Process.GetProcessById(p.Id);
            Check(up && seen.MainWindowHandle == IntPtr.Zero && seen.PriorityClass == ProcessPriorityClass.BelowNormal, "Arka plan süreci: penceresiz ve düşük öncelikle çalışıyor");
            p.Kill();
            Check(p.HasExited && Until(() => !Listening(46801), 2000), "Arka plan süreci: istenince kapanıyor");
        }

        // raytopus çökünce açtığı da kapanmalı
        using var owner = Process.Start(new ProcessStartInfo(self, "arka-sahip 46802") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        int child = int.Parse(owner.StandardOutput.ReadLine() ?? "0");
        bool alive = Until(() => Listening(46802), 8000) && !Gone(child);
        owner.Kill();
        Check(alive && Until(() => Gone(child), 5000), "Arka plan süreci: Raytopus çökse bile arkada sahipsiz program kalmıyor");
    }

    sealed class Kurulum
    {
        public volatile SahteOpenRgb[] Servers = Array.Empty<SahteOpenRgb>();
        public readonly OpenRgbEngine Engine;
        public volatile byte[][] Devices;
        public volatile bool Other, Launching;
        public int LaunchMs;
        public SahteOpenRgb Last => Servers[^1];

        public Kurulum(int port, params byte[][] devices)
        {
            Devices = devices;
            Engine = new OpenRgbEngine
            {
                Mode = EngineMode.On, BasePort = port, SettleMs = 1500, IdleMs = 500, RetryMs = 300, SilentMs = 8000,
                FindExe = _ => Exe, QueryService = () => ServiceState.None, IsOtherRunning = _ => Other, ReadNames = _ => new[] { "Razer Blackwidow Chroma Overwatch" }, IsElevated = () => false,
                Launch = (_, args) =>
                {
                    Launching = true;
                    Thread.Sleep(LaunchMs);
                    var s = new SahteOpenRgb(int.Parse(args[4]), Devices);
                    Servers = Servers.Append(s).ToArray();
                    return s;
                },
            };
        }
    }

    static readonly UsbDeviceInfo Overwatch = new("1532", "0211", "Razer", "Razer BlackWidow Chroma Overwatch", "USB\\x");
    static byte[] KlavyeVerisi => SahteOpenRgb.Device("Razer Blackwidow Chroma Overwatch", "Razer", "1532:0211");

    static async Task TakilanUrun(Dispatcher ui, Action<bool, string> Check)
    {
        var k = new Kurulum(47100, KlavyeVerisi);
        using var s = new YoneticiTestleri.Sahne(ui, k.Engine);
        k.Engine.Load(new Dictionary<string, int> { [EngineTarget.Computer.Id] = OpenRgbEngine.MaxMisses }, OpenRgbInstall.Stamp(Exe));
        s.M.Start(autoConnect: true);
        await Bekle.UntilAsync(() => s.M.HasScanned, 4000);
        await Task.Delay(300);
        Check(k.Servers.Length == 0 && Row(s).Text == "gerekmiyor", "Arka plan + yönetici: gerekmeyince açılmıyor ve durumda \"gerekmiyor\" yazıyor");
        s.Usb = new[] { Overwatch };
        s.M.NotifyHardwareChanged();
        Check(await Bekle.UntilAsync(() => k.Servers.Length == 1 && k.Last.Shown() == s.Color, 9000), "Arka plan + yönetici: takılan BlackWidow Chroma Overwatch kendiliğinden tanınıp sürülüyor");
        var d = s.M.Devices.Single();
        Check(d is { Name: "Razer Blackwidow Chroma Overwatch", UsbId: "1532:0211", Type: DeviceType.Keyboard } && Row(s) is { Level: StatusLevel.Ok } r && r.Text.StartsWith("arka planda çalışıyor · 1 cihaz"),
            $"Arka plan + yönetici: ürün listede ve durum doğru ({Row(s).Text})");
        s.Usb = Array.Empty<UsbDeviceInfo>();
        k.Last.SetDevices();
        s.M.NotifyHardwareChanged();
        Check(await Bekle.UntilAsync(() => k.Last.Killed && s.M.Devices.Count == 0 && Row(s).Text == "gerekmiyor", 12000), "Arka plan + yönetici: ürün çıkarılınca program kapanıyor");
    }

    static async Task EkranKarti(Dispatcher ui, Action<bool, string> Check)
    {
        var k = new Kurulum(47700, SahteOpenRgb.Gpu());
        using var s = new YoneticiTestleri.Sahne(ui, k.Engine) { Parts = new[] { new InternalPart(DeviceType.Gpu, "MSI GeForce RTX 4070 Ti", "ekran kartı", "OpenRGB", Id: "10DE:2782:1462:5132") } };
        s.M.Start(true);
        Check(await Bekle.UntilAsync(() => k.Servers.Length == 1 && k.Last.Shown() == s.Color, 9000) && k.Last.Mode() == 1, "Arka plan + yönetici: ekran kartının ışığı kendiliğinden sürülüyor");
        s.M.Shutdown(ExitBehavior.Restore);
        Check(k.Last.Mode() == 1 && k.Last.Shown() == s.Color && k.Last.Killed, "Arka plan + yönetici: eski modu okunamayan ekran kartı çıkışta karartılmıyor");
    }

    static SourceStatus Row(YoneticiTestleri.Sahne s) => s.M.Sources.First(x => x.Name == "OpenRGB");

    static async Task Cokme(Dispatcher ui, Action<bool, string> Check)
    {
        var k = new Kurulum(47200, KlavyeVerisi);
        using var s = new YoneticiTestleri.Sahne(ui, k.Engine) { Usb = new[] { Overwatch } };
        s.M.Start(true);
        await Bekle.UntilAsync(() => k.Servers.Length == 1 && k.Last.Shown() == s.Color, 9000);
        k.Last.Crash();
        Check(await Bekle.UntilAsync(() => s.M.Devices.Count == 0, 3000), "Arka plan + yönetici: program çökünce cihaz sürülüyormuş gibi görünmüyor");
        s.Color = new Rgb(90, 20, 10);
        Check(await Bekle.UntilAsync(() => k.Servers.Length == 2 && k.Last.Shown() == s.Color, 12000), "Arka plan + yönetici: çöken program yeniden açılıyor, ışık geri geliyor");
        s.M.Shutdown(ExitBehavior.Restore);
        Check(k.Last.Killed && k.Last.Mode() == 1, "Arka plan + yönetici: çıkışta cihaz önce eski moduna dönüyor, sonra program kapanıyor");
    }

    static async Task KendiOpenRgb(Dispatcher ui, Action<bool, string> Check)
    {
        var k = new Kurulum(47300, KlavyeVerisi);
        using var s = new YoneticiTestleri.Sahne(ui, k.Engine) { Usb = new[] { Overwatch } };
        s.M.Port = 47390;
        s.M.Start(true);
        await Bekle.UntilAsync(() => k.Servers.Length == 1 && k.Last.Shown() == s.Color, 9000);
        var own = new SahteOpenRgb(47390, KlavyeVerisi, SahteOpenRgb.Device("Fan", "ASUS", "0B05:18A3"));
        k.Other = true;
        s.Apps = new HashSet<string> { "OpenRGB" };
        Check(await Bekle.UntilAsync(() => own.Shown() == s.Color && k.Last.Killed, 12000) && s.M.Devices.Count == 2, "Arka plan + yönetici: kullanıcı OpenRGB'yi açınca Raytopus onunkine geçiyor");
        s.M.Shutdown(ExitBehavior.Keep);
        Check(!own.HasExited, "Arka plan + yönetici: Raytopus kapanırken kullanıcının OpenRGB'sini kapatmıyor");
        own.Crash();
    }

    static async Task Uyku(Dispatcher ui, Action<bool, string> Check)
    {
        var k = new Kurulum(47400, KlavyeVerisi);
        using var s = new YoneticiTestleri.Sahne(ui, k.Engine) { Usb = new[] { Overwatch } };
        s.M.Start(true);
        await Bekle.UntilAsync(() => k.Servers.Length == 1 && k.Last.Shown() == s.Color, 9000);
        s.M.Suspend(PauseReason.Sleep, dark: true);
        Check(await Bekle.UntilAsync(() => k.Last.Shown() == Rgb.Black, 1000), "Arka plan + yönetici: uykuda ışık kararıyor");
        s.M.Resume(PauseReason.Sleep);
        Check(await Bekle.UntilAsync(() => k.Servers.Length == 2 && k.Servers[0].Killed && k.Last.Shown() == s.Color, 12000), "Arka plan + yönetici: uyanınca program yeniden açılıp ışığı getiriyor");
    }

    static async Task KapatAc(Dispatcher ui, Action<bool, string> Check)
    {
        var k = new Kurulum(47500, KlavyeVerisi);
        using var s = new YoneticiTestleri.Sahne(ui, k.Engine) { Usb = new[] { Overwatch } };
        s.M.Start(true);
        await Bekle.UntilAsync(() => k.Servers.Length == 1 && k.Last.Shown() == s.Color, 9000);
        s.M.SetEngineMode(EngineMode.Off);
        // 3 sn'den kısa: ayar sonraki denetim turunu beklememeli
        Check(await Bekle.UntilAsync(() => k.Last.Killed && s.M.Devices.Count == 0 && Row(s) is { Level: StatusLevel.Idle } r && r.Text.Contains("Ayarlar"), 2500) && k.Last.Mode() == 1,
            "Arka plan + yönetici: ayar kapatılınca cihaz kendi moduna dönüp bırakılıyor");
        Check(s.M.WhyDark(Overwatch) is { Kind: CoverageKind.Unsupported } why && why.Detail.Contains("kullanımı kapalı"), "Arka plan + yönetici: ürünün ışığının neden yanmadığı söyleniyor");
        s.M.SetEngineMode(EngineMode.On);
        Check(await Bekle.UntilAsync(() => k.Servers.Length == 2 && k.Last.Shown() == s.Color, 9000), "Arka plan + yönetici: ayar açılınca ışık hemen geliyor");
    }

    static async Task AcilirkenKapat(Dispatcher ui, Action<bool, string> Check)
    {
        var k = new Kurulum(47800, KlavyeVerisi) { LaunchMs = 400 };
        using var s = new YoneticiTestleri.Sahne(ui, k.Engine) { Usb = new[] { Overwatch } };
        s.M.Start(true);
        bool opening = await Bekle.UntilAsync(() => k.Launching, 9000);
        s.M.SetEngineMode(EngineMode.Off);
        Check(opening && await Bekle.UntilAsync(() => k.Servers.Length == 1 && k.Last.Killed && Row(s).Text.Contains("Ayarlar"), 1800) && s.M.Devices.Count == 0,
            "Arka plan + yönetici: program açılırken ayar kapatılırsa hemen vazgeçiliyor");
    }

    static async Task Taninmayan(Dispatcher ui, Action<bool, string> Check)
    {
        var k = new Kurulum(47600);
        var office = new UsbDeviceInfo("413C", "2113", UsbScanner.UnknownVendor, "USB Keyboard", "USB\\y") { Kind = DeviceType.Keyboard };
        using var s = new YoneticiTestleri.Sahne(ui, k.Engine) { Usb = new[] { office, new("1038", "1234", "SteelSeries", "Mystery Mouse", "USB\\z") } };
        s.M.Start(true);
        Check(await Bekle.UntilAsync(() => k.Servers.Length == 1 && k.Last.Killed, 15000), "Arka plan + yönetici: hiçbir ürünü tanımıyorsa program kapanıyor");
        await Task.Delay(3500);
        Check(k.Servers.Length == 1 && s.M.WhyDark(s.Usb[1]) is { Kind: CoverageKind.Unsupported } a && a.Detail.Contains("OpenRGB de tanımıyor") && s.M.WhyDark(office).Kind == CoverageKind.NoLighting,
            "Arka plan + yönetici: yeniden açılmıyor; tanınmayan ışıklı marka ile sıradan ofis klavyesi ayırt ediliyor");
    }
}
