using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Cooling;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Lighting;
using RaytopusStudio.Core.Maps;
using RaytopusStudio.Core.Native;
using RaytopusStudio.Core.Peripherals;

// bozuk ya da kötü niyetli girdi: dosyalar, OpenRGB sunucusu, USB cevapları, klasör yönlendirmeleri
static class GuvenlikTestleri
{
    static readonly string Folder = Path.Combine(Path.GetTempPath(), "RaytopusTest", "guvenlik", "p" + Environment.ProcessId);

    public static async Task Run(Action<bool, string> Check)
    {
        Directory.CreateDirectory(Folder);
        try
        {
            Libraries(Check);
            Ledger(Check);
            HandBack(Check);
            Definitions(Check);
            Profiles(Check);
            Settings(Check);
            Controllers(Check);
            Replies(Check);
            Logs(Check);
            Programs(Check);
            Report(Check);
            await Server(Check);
        }
        finally { try { Directory.Delete(Folder, recursive: true); } catch (IOException) { } }
    }

    static void Report(Action<bool, string> Check)
    {
        string dirty = DeviceReport.Clean("Razer", "Razer\r\n```\u202E [x](http://a) @moryel <b>" + new string('A', 500));
        Check(dirty.Length == 80 && dirty.StartsWith("Razer x(http://a) moryel bA") && !dirty.Any(char.IsControl), "Cihaz raporu: cihazın bildirdiği ad metnin biçimini bozamıyor, uzunluğu sınırlı");
        Check(DeviceReport.Clean("Corsair", "K65 PLUS") == "Corsair K65 PLUS" && DeviceReport.Clean(UsbScanner.UnknownVendor, "USB Keyboard") == "USB Keyboard", "Cihaz raporu: ada marka bir kez yazılıyor");

        const string path = @"\\?\HID#VID_1532&PID_0099&MI_01&Col02#8&4544fb8&0&0001#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        Check(DeviceReport.InterfaceOf(path) == "MI_01 COL02" && DeviceReport.InterfaceOf(@"\\?\hid#vid_1532&pid_0099#SERI123#{4d}") == "-" &&
              UsbScanner.RevisionOf(new[] { @"USB\VID_1532&PID_0099&REV_0200", @"USB\VID_1532&PID_0099" }) == "0200" && UsbScanner.RevisionOf(new[] { "USB\\VID_1532" }) == null,
            "Cihaz raporu: yoldan yalnızca arayüz numarası alınıyor");

        var mouse = new ReportedDevice("Razer Basilisk V3", "1532:0099", DeviceType.Mouse, "0200", "direct USB") { Channels = new[] { new ReportChannel("MI_00", 1, 2, 9, 0, 91) } };
        string text = DeviceReport.Text(mouse, "1.0.4", new Version(10, 0, 26300, 0));
        Check(text.Contains("Raytopus 1.0.4, Windows 10.0.26300\n") && text.Contains("\n- Exact model: \n") && text.Contains("USB 1532:0099, revision 0200\n") && text.Contains("Controlled by Raytopus: yes, direct USB\n") && text.Contains("MI_00         0001:0002      9    0       91\n") && !text.Contains('\r'),
            "Cihaz raporu: kimlik, sürüm, durum ve arayüzler yazıyor");
        string card = DeviceReport.Text(new("MSI GeForce RTX 4070 Ti", "10DE:2782:1462:5132", DeviceType.Gpu), "1.0.4", new Version(10, 0));
        Check(card.Contains("PCI 10DE:2782:1462:5132\n") && !card.Contains("Interface"), "Cihaz raporu: ekran kartında PCI kimliği var, USB bölümü yok");

        Probe(Check, mouse);

        var real = DeviceReport.Scan(Array.Empty<CoverageEntry>());
        string all = string.Concat(real.Select(d => DeviceReport.Text(d, "1.0.4", new Version(10, 0))));
        var serials = UsbScanner.Scan(everything: true).Select(u => u.InstanceId.Split('\\')[^1]).Where(s => s.Length >= 5 && !s.Contains('&')).ToList();
        Check(!serials.Any(s => all.Contains(s, StringComparison.OrdinalIgnoreCase)) && !all.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase) && !all.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase),
            $"Cihaz raporu: bu bilgisayardaki {real.Count} cihazın raporunda seri numarası ({serials.Count} cihazda var), kullanıcı ve bilgisayar adı geçmiyor");
    }

    static void Probe(Action<bool, string> Check, ReportedDevice mouse)
    {
        var t = new LightTest(22);
        var steps = new List<LightStep>();
        foreach (var a in new[] { "Red", "bozuk", "Blue", "Green", "All", "In order" }) { steps.Add(t.Step); t.Answer(a); }
        Check(t.Done && steps.SequenceEqual([LightStep.Red, LightStep.Green, LightStep.Green, LightStep.Blue, LightStep.White, LightStep.OneByOne])
              && t.Summary() == "22 LEDs · red ok, green looked blue, blue looked green · lit together: all · one by one: in order", "Işık denemesi: cevaplar sırayla rapora yazılıyor, listede olmayan cevap alınmıyor");
        var dark = new LightTest(4);
        foreach (var _ in Enumerable.Range(0, 3)) dark.Answer("No light");
        var single = new LightTest(1);
        foreach (var a in new[] { "Red", "Green", "Blue", "All" }) single.Answer(a);
        Check(dark.Done && dark.Summary() == "4 LEDs · red no light, green no light, blue no light" && single.Done && single.Summary().StartsWith("1 LED · red ok"), "Işık denemesi: hiç yanmayan cihazda ve tek LED'de kısa sürüyor");

        var version = new Version(10, 0);
        var viper = new ReportedDevice("Razer Viper", "1532:0078", DeviceType.Mouse, Control: "direct USB");
        string driven = DeviceReport.Text(viper, "1.0.5", version, new(Build: "Yes", Test: t.Summary())), plain = DeviceReport.Text(viper with { Control = null }, "1.0.5", version, new("Yes", "OpenRGB", "No"));
        Check(driven.Contains("- Light test: 22 LEDs") && driven.Contains("- Can you test a build: Yes\n") && !driven.Contains("Number of LEDs") && plain.Contains("- Has lights: Yes\n") && plain.Contains("controlled today by: OpenRGB\n") && plain.Contains("Number of LEDs or zones: \n"),
            "Cihaz raporu: cevaplar ve ışık denemesi yazıyor, sürülen cihaza gereksiz satır konmuyor");

        var last = new LightTest(22);
        foreach (var a in new[] { "Red", "Green", "Blue", "Some stay dark", "In order" }) last.Answer(a);
        bool asked = last is { Done: false, Step: LightStep.Last };
        last.Answer("Last one is on", 900);
        Check(asked && last.Done && last.Summary() == "22 LEDs · red ok, green ok, blue ok · lit together: some stay dark · one by one: in order · last one lit: around LED 22", "Işık denemesi: bir kısmı yanmıyorsa son yanan LED de soruluyor, sayı LED sayısını geçmiyor");

        static Dictionary<string, byte[]> Read(params byte[] b) => new() { ["MI_00 report 07"] = b, ["MI_00 report 08"] = [8, 1, 2, 3] };
        string color = DeviceProbe.Compare(Read(7, 0x41, 0, 255, 0, 0, 255, 0), Read(7, 0x42, 255, 0, 0, 255, 0, 0), Read(7, 0x43, 0, 0, 255, 0, 0, 255));
        Check(color == "MI_00 report 07 (8 bytes): GRB at byte 2, 5, 2 in all", "Renk karşılaştırması: rengin yeri, sırası ve kaç kez geçtiği bulunuyor");
        var serial = Read([7, .. "SN4711"u8]);
        Check(DeviceProbe.Compare(serial, Read(new byte[7]), Read(new byte[7])) == "no color found, 1 of 2 reports changed" && DeviceProbe.Compare(new Dictionary<string, byte[]>(), serial, serial) == "the device gives no readable reports",
            "Renk karşılaştırması: okunan değerler rapora yazılmıyor");
        var rnd = new Random(5);
        bool calm = true;
        for (int i = 0; i < 300; i++)
        {
            Dictionary<string, byte[]> Junk() { var b = new byte[rnd.Next(0, 70)]; rnd.NextBytes(b); return Read(b); }
            try { calm &= DeviceProbe.Compare(Junk(), Junk(), Junk()).Length < 2000; } catch (Exception) { calm = false; }
        }
        Check(calm, "Renk karşılaştırması: bozuk ve kısa cevaplar programı düşürmüyor");

        string[] log = [
            "19:46:47.640 STATE [USB] Razer 1532:0099, Razer 1532:022A",
            @"19:46:48.100 STATE [Direct USB · 1532:0099] could not open: \\?\hid#vid_1532#SERI123 `x`",
            "19:46:48.200 ERROR [Kraken] something else",
            "19:46:48.300 STATE [Peripheral · Razer Basilisk V3] connected",
            "    at RaytopusStudio 1532:0099",
        ];
        var lines = DeviceProbe.LogLines(log, mouse.Id, mouse.Name, null).ToList();
        Check(lines.SequenceEqual(["19:46:48 [Direct USB · 1532:0099] could not open: (path) 'x'", "19:46:48 [Peripheral · Razer Basilisk V3] connected"]), "Cihaz testi: günlükten yalnızca o cihazın satırları alınıyor, USB yolu çıkarılıyor");
        Check(DeviceProbe.Programs(new HashSet<string> { "RazerAppEngine", "OpenRGB", "ozel-program" }) == "OpenRGB, Razer Synapse" && DeviceProbe.Programs(new HashSet<string>()) == "none", "Cihaz testi: açık programlardan yalnızca ışık programları yazılıyor");

        var asker = new Asker();
        string razer = DeviceProbe.Razer(asker, 5);
        Check(razer == "answers to 3F · extended light 05 notsupported · standard light 05 ok, brightness 200" && asker.Seen.All(c => (c & 0x80) != 0), "Cihaz testi: Razer'a yalnızca okuma komutu gidiyor (" + razer + ")");

        string text = DeviceReport.Text(mouse, "1.0.5", new Version(10, 0), new(Probe: ["Other programs open: none"], Colors: color));
        var (url, filled) = DeviceReport.Link(mouse, text);
        Check(filled && url.Length <= 2000 && Uri.UnescapeDataString(url.Replace('+', ' ')).EndsWith("&report=" + text) && DeviceReport.Link(mouse, text + new string('x', 3000)) is (var page, false) && !page.Contains("report="),
            "Cihaz raporu: kısa rapor GitHub formuna dolu gidiyor, uzunu yapıştırılıyor");
    }

    sealed class Asker : IFeaturePort
    {
        byte[] _asked = new byte[91];
        public readonly List<byte> Seen = new();
        public string Path => "sahte-razer";
        public int Length => 91;
        public bool Set(byte[] buf) { _asked = (byte[])buf.Clone(); Seen.Add(buf[8]); return true; }
        public byte[]? Get(byte reportId)
        {
            var r = (byte[])_asked.Clone();
            bool known = r[2] == 0x3F && r[7] != 0x0F;
            r[1] = (byte)(known ? RazerHid.Status.Ok : RazerHid.Status.NotSupported);
            if (known) r[11] = 200;
            r[89] = RazerHid.Crc(r.AsSpan(1, RazerHid.ReportSize));
            return r;
        }
        public void Dispose() { }
    }

    static void Libraries(Action<bool, string> Check)
    {
        var app = typeof(AppPaths).Assembly;
        Check(app.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>()?.Paths == DllImportSearchPath.System32,
            "Windows kitaplıkları yalnızca System32'den yükleniyor, programın yanına bırakılan sahtesi çalışmaz");
        // .dev.json asıl dosyayı eziyor, hiç olmamalı
        string config = Path.Combine(AppContext.BaseDirectory, "RaytopusStudio.runtimeconfig");
        using var doc = JsonDocument.Parse(File.ReadAllText(config + ".json"));
        Check(!File.Exists(config + ".dev.json") && doc.RootElement.GetProperty("runtimeOptions").TryGetProperty("configProperties", out var c)
              && c.TryGetProperty("System.StartupHookProvider.IsSupported", out var v) && !v.GetBoolean(),
            "Ortam değişkeniyle programa dışarıdan kod yükletilemiyor (DOTNET_STARTUP_HOOKS)");
    }

    sealed class Bios : IFanBios
    {
        public readonly List<int[]> Written = new();
        public int[] Now = { 40, 30, 60, 60, 75, 100 };
        public IReadOnlyList<BoardFan> Fans => Now is { } now ? new[] { new BoardFan(0, "PWM", "MANUAL", now) } : Array.Empty<BoardFan>();
        public event Action? Polled;
        public void Poll() => Polled?.Invoke();
        public uint SetCurve(BoardFan fan, IReadOnlyList<int> p) { Now = p.ToArray(); Written.Add(Now); return 0; }
    }

    sealed class Card : IGpu
    {
        public int Watts = 80, Limit = 83, Writes;
        public string Name => "NVIDIA Deneme";
        public (int Min, int Max)? FanRange => (30, 100);
        public bool? FanManual => false;
        public int SetFan(int? p) => 0;
        public GpuLimit? Power() => new(50, 100, 111, Watts);
        public int SetPower(int p) { Writes++; Watts = p; return 0; }
        public GpuLimit? TempLimit() => new(65, 83, 88, Limit);
        public int SetTempLimit(int c) { Writes++; Limit = c; return 0; }
    }

    // defter kullanıcının klasöründe, içindeki değer yönetici izniyle donanıma yazılıyor
    static void Ledger(Action<bool, string> Check)
    {
        int[] ours = { 40, 30, 60, 60, 75, 100 };
        var bad = new List<string>();
        foreach (var before in new[]
                 {
                     new[] { 0, 0, 0, 0, 0, 0 }, new[] { 40, 60, 60, 30, 75, 20 }, new[] { 40, 20, 60, 40, 75, 300 }, new[] { 40, 20, 60, 40, 75, -5 },
                     new[] { 75, 20, 60, 40, 40, 100 }, new[] { 40, 20 }, Array.Empty<int>(),
                 })
        {
            var sw = new CoolingSwitch();
            var bios = new Bios();
            _ = new BoardFans(bios, sw);
            sw.Keep("board|fan.0", new(before, ours));
            try { bios.Poll(); } catch (Exception ex) { bad.Add($"[{string.Join(",", before)}] {ex.GetType().Name}"); continue; }
            if (bios.Written.Count > 0) bad.Add($"[{string.Join(",", before)}] yazıldı");
        }
        Check(bad.Count == 0, "Defterdeki bozuk eğri anakarta yazılmıyor" + Note(bad));

        var on = new CoolingSwitch(on: true);
        var board = new Bios();
        _ = new BoardFans(board, on);
        on.Keep("board|fan.0", new(ours, new[] { 40, 0, 60, 0, 75, 0 }, Active: false));
        board.Poll();
        Check(board.Written.Count == 0, "Denetim açılırken güvenlik sınırının altındaki kayıtlı eğri geri gelmiyor" + Note(board.Written.Select(w => string.Join(",", w))));

        bad.Clear();
        foreach (var before in new[] { new[] { 5 }, new[] { 5000 }, new[] { -1 }, Array.Empty<int>() })
        {
            var sw = new CoolingSwitch();
            var card = new Card();
            var gpu = new GpuControl(card, sw);
            sw.Keep("gpu|NVIDIA Deneme|power", new(before, new[] { 80 }));
            try { gpu.Tick(50); } catch (Exception ex) { bad.Add($"[{string.Join(",", before)}] {ex.GetType().Name}"); continue; }
            if (card.Writes > 0) bad.Add($"[{string.Join(",", before)}] yazıldı");
        }
        Check(bad.Count == 0, "Defterdeki bozuk güç sınırı ekran kartına yazılmıyor" + Note(bad));
    }

    // C:\Users\<başkası>\.raytopus, yöneticinin dokunmaması gereken bir klasöre yönlendirilmiş
    static void HandBack(Action<bool, string> Check)
    {
        string other = Path.Combine(Folder, "baska"), target = Path.Combine(Folder, "korunan");
        Directory.CreateDirectory(other);
        Directory.CreateDirectory(target);
        string link = Path.Combine(other, ".raytopus"), ledger = Path.Combine(link, "sogutma.json");
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "mklink", "/J", link, target }, CreateNoWindow = true, RedirectStandardOutput = true })!) p.WaitForExit();
        foreach (var (name, text) in new[]
                 {
                     ("bozuk", "yöneticiye yazdırılmak istenen içerik"),
                     ("geçerli", """{"On":true,"Changes":{"gpu|NVIDIA Deneme|power":{"Before":[100],"Written":[80],"Active":true}}}"""),
                 })
        {
            File.WriteAllText(ledger, text);
            CoolingHandBack.Leave(CoolingHandBack.Open(ledger), Array.Empty<CoolingHandBack.Part>(), limitMs: 0);
            var left = Directory.GetFiles(target).Select(Path.GetFileName).ToList();
            Check(left.Count == 1 && File.ReadAllText(ledger) == text, $"Kaldırma programı başka kullanıcının klasörüne yazmıyor · {name} defter ({string.Join(", ", left)})");
            foreach (var f in Directory.GetFiles(target)) File.Delete(f);
        }
        Directory.Delete(link);
    }

    static string Definition(string rest, string size = "\"widthMm\":100,\"heightMm\":50") => $$"""{"name":"x",{{size}},"match":{"name":"x"},{{rest}}}""";

    static void Definitions(Action<bool, string> Check)
    {
        string leds = "\"leds\":[[1,1]]";
        Check(DeviceDefinitions.Parse(Definition(leds)).Leds.Count == 1, "Sağlam tanım okunuyor");
        var cases = new (string Name, Func<string> Json)[]
        {
            ("sonsuz genişlik", () => Definition(leds, "\"widthMm\":1e999,\"heightMm\":50")),
            ("çok büyük ürün", () => Definition(leds, "\"widthMm\":1e12,\"heightMm\":50")),
            ("sonsuz LED yeri", () => Definition("\"leds\":[[1e999,1]]")),
            ("çok uzak LED", () => Definition("\"leds\":[[1e300,1]]")),
            ("çok büyük LED", () => Definition("\"leds\":[{\"x\":1,\"y\":1,\"w\":1e300}]")),
            ("milyonuncu LED", () => Definition("\"strips\":[{\"d\":\"M0,0 L10,0\",\"leds\":[20000000]}]")),
            ("eksi LED", () => Definition("\"strips\":[{\"d\":\"M0,0 L10,0\",\"leds\":[-1]}]")),
            ("100.000 LED", () => Definition("\"leds\":[" + string.Join(",", Enumerable.Repeat("[1,1]", 100_000)) + "]")),
            ("20.000 tuş", () => Definition("\"keyboard\":{\"x\":0,\"y\":0,\"rows\":[{\"x\":0,\"y\":0,\"keys\":[" + string.Join(",", Enumerable.Repeat("\"A\"", 20_000)) + "]}]}")),
            ("sonsuz yol", () => Definition("\"leds\":[[1,1]],\"outline\":[{\"kind\":\"path\",\"d\":\"M0,0 L1e300,1e300\"}]")),
            ("çok uzun yol", () => Definition("\"leds\":[[1,1]],\"outline\":[{\"kind\":\"path\",\"d\":\"M0,0" + string.Concat(Enumerable.Repeat(" L1,1 L2,2", 200_000)) + "\"}]")),
            ("çok kalın şerit", () => Definition("\"strips\":[{\"d\":\"M0,0 L10,0\",\"width\":1e300,\"leds\":[0]}]")),
        };
        var accepted = new List<string>();
        foreach (var (name, json) in cases)
        {
            try { DeviceDefinitions.Parse(json()); accepted.Add(name); }
            catch (Exception ex) when (ex is InvalidDataException or JsonException) { }
            catch (Exception ex) { accepted.Add($"{name} ({ex.GetType().Name})"); }
        }
        Check(accepted.Count == 0, "Sınırsız sayı içeren cihaz tanımı reddediliyor" + Note(accepted));

        Directory.CreateDirectory(DeviceDefinitions.UserFolder);
        var big = Path.Combine(DeviceDefinitions.UserFolder, "dev.json");
        using (var f = File.Create(big)) f.SetLength(64 * 1024 * 1024);
        DeviceDefinitions.Reload();
        long before = GC.GetTotalAllocatedBytes();
        _ = DeviceDefinitions.All;
        long used = (GC.GetTotalAllocatedBytes() - before) / 1024 / 1024;
        Check(used < 32 && DeviceDefinitions.Errors.Any(e => e.StartsWith("dev.json")), $"64 MB'lık tanım dosyası belleğe alınmıyor ({used} MB ayrıldı)");
        File.Delete(big);

        var saved = new[] { "CON", "nul", "COM1", new string('a', 400), "..\\..\\kacak", "a/b:c", "...", "" }.Select(n =>
        {
            var def = DeviceDefinitions.Parse(Definition(leds));
            def.Name = n;
            try
            {
                var path = DeviceDefinitions.SaveUser(def);
                bool inside = Path.GetDirectoryName(Path.GetFullPath(path)) == Path.GetFullPath(DeviceDefinitions.UserFolder) && File.Exists(path);
                string stem = Path.GetFileNameWithoutExtension(path).ToUpperInvariant();
                return inside && stem is not ("CON" or "NUL" or "COM1") ? null : $"{n} → {Path.GetFileName(path)}";
            }
            catch (Exception ex) { return $"{(n.Length > 20 ? n[..20] + "…" : n)}: {ex.GetType().Name}"; }
        }).OfType<string>().ToList();
        Check(saved.Count == 0, "Cihaz adı ne olursa olsun tanım kendi klasörüne kaydediliyor" + Note(saved));
        Directory.Delete(DeviceDefinitions.UserFolder, recursive: true);
        DeviceDefinitions.Reload();
    }

    static void Profiles(Action<bool, string> Check)
    {
        var file = Path.Combine(Folder, "p.raytopus");
        File.WriteAllText(file, JsonSerializer.Serialize(new LightingProfile { Name = new string('x', 100_000), Layers = Enumerable.Range(0, 20_000).Select(_ => new LightLayer()).ToList() }, AppSettings.JsonOptions));
        var p = LightingProfile.Read(file);
        Check(p.Layers.Count <= 256 && p.Name.Length <= 100, $"İçe aktarılan profil sınırlanıyor ({p.Layers.Count} katman, {p.Name.Length} harflik ad)");

        using (var f = File.Create(file)) f.SetLength(128 * 1024 * 1024);
        long before = GC.GetTotalAllocatedBytes();
        try { LightingProfile.Read(file); } catch (InvalidDataException) { }
        long used = (GC.GetTotalAllocatedBytes() - before) / 1024 / 1024;
        Check(used < 32, $"128 MB'lık profil dosyası belleğe alınmıyor ({used} MB ayrıldı)");
        File.Delete(file);

        // sınır dışı değerler bütün efektlerde
        var points = Enumerable.Range(0, 40).Select(i => (double)i * 16).ToArray();
        var broken = new List<string>();
        foreach (var fx in Effect.All)
            foreach (double v in new[] { double.MaxValue, -double.MaxValue, 0 })
            {
                var layer = new LightLayer { EffectId = fx.Id, Color1 = "", Color2 = "#zzzzzz", Speed = v, Stops = { new() { Pos = v, Color = "x" }, new() { Pos = v, Color = "" } } };
                foreach (var q in fx.Params) layer.Params[q.Key] = v;
                var profile = new LightingProfile { Layers = { layer }, Brightness = v };
                profile.Normalize();
                var watch = Stopwatch.StartNew();
                try { LightingEngine.BuildSettings(layer, fx); new LightingEngine().Load(profile, 0, crossfade: false); }
                catch (Exception ex) { broken.Add($"{fx.Id} {v:g2}: {ex.GetType().Name}"); }
                if (watch.ElapsedMilliseconds > 1000) broken.Add($"{fx.Id} {v:g2}: {watch.ElapsedMilliseconds} ms");
            }
        Check(broken.Count == 0, $"Sınır dışı değerli profil hiçbir efekti bozmuyor ({Effect.All.Length} efekt)" + Note(broken));
    }

    static void Settings(Action<bool, string> Check)
    {
        var s = AppSettings.Parse("""{"CustomLayouts":{"a":[1e300,1],"b":[1,2]},"ZoneSizes":{"a":{"z":2000000000}},"ZoneFans":{"a":{"z":2000000000}},"OpenRgbPath":"\\\\sunucu\\paylasim\\OpenRGB.exe"}""")!;
        s.Normalize();
        Check(!s.CustomLayouts.ContainsKey("a") && s.CustomLayouts.ContainsKey("b") && s.ZoneSizes["a"]["z"] <= 65535 && s.ZoneFans["a"]["z"] <= 65535,
            "Ayar dosyasındaki uçuk sayılar sınırlanıyor");
        var asked = new List<string>();
        OpenRgbInstall.FindExe(s.OpenRgbPath, p => { asked.Add(p); return false; });
        OpenRgbInstall.FindExe("OpenRGB.exe", p => { asked.Add(p); return false; });
        var outside = asked.Where(p => p.StartsWith(@"\\") || !Path.IsPathFullyQualified(p)).ToList();
        Check(outside.Count == 0, "Ağdaki ya da yeri belirsiz OpenRGB.exe'ye bakılmıyor" + Note(outside));
    }

    static byte[] Zone(int leds, int w, int h)
    {
        var d = Yardimci.Controller("Sahte", "Marka", "HID: x", 5, new[] { ("Direct", 32u, 0u, 0u, 1u) }, new[] { ("Bölge", 4, 2, 2) });
        // bölge adından sonra: tür, en az, en çok, sayı, dizilim boyu, yükseklik, genişlik
        int at = d.AsSpan().IndexOf(Encoding.UTF8.GetBytes("Bölge\0")) + 7;
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(at + 12), leds);
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(at + 18), h);
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(at + 22), w);
        return d;
    }

    static void Controllers(Action<bool, string> Check)
    {
        Check(OpenRgbClient.ParseController(0, Zone(4, 2, 2), 3).ColorCount == 4, "Sağlam OpenRGB cihazı okunuyor");
        long before = GC.GetTotalAllocatedBytes();
        try { OpenRgbClient.ParseController(0, Zone(4, 8000, 8000), 3); } catch { }
        long used = (GC.GetTotalAllocatedBytes() - before) / 1024 / 1024;
        Check(used < 16, $"OpenRGB sunucusu küçük bir paketle belleği dolduramıyor ({used} MB ayrıldı)");

        var bad = new List<string>();
        foreach (int leds in new[] { -1, int.MinValue, int.MaxValue, 70_000 })
        {
            try
            {
                var d = OpenRgbClient.ParseController(0, Zone(leds, 2, 2), 3);
                if (d.Zones.Any(z => z.LedCount < 0 || z.StartIndex < 0 || (long)z.StartIndex + z.LedCount > d.ColorCount)) bad.Add($"{leds}: bölge cihazın dışında");
            }
            catch (IOException) { }
            catch (Exception ex) { bad.Add($"{leds}: {ex.GetType().Name}"); }
        }
        Check(bad.Count == 0, "OpenRGB'nin bildirdiği bölge cihazın LED'lerini aşamıyor" + Note(bad));

        // her baytı bozuk paket: ya okunur ya da reddedilir, uçuk değer içeri girmez
        var rnd = new Random(1);
        var good = Zone(4, 2, 2);
        bad.Clear();
        for (int i = 0; i < 20_000; i++)
        {
            var d = (byte[])good.Clone();
            for (int k = rnd.Next(1, 6); k > 0; k--) d[rnd.Next(d.Length)] = (byte)rnd.Next(256);
            if (rnd.Next(4) == 0) d = d[..rnd.Next(d.Length)];
            try
            {
                var dev = OpenRgbClient.ParseController(0, d, 3);
                if (dev.Zones.Any(z => z.LedCount < 0 || (long)z.StartIndex + z.LedCount > dev.ColorCount)) bad.Add($"{i}: bölge");
            }
            catch (IOException) { }
            catch (Exception ex) { bad.Add($"{i}: {ex.GetType().Name}"); }
        }
        Check(bad.Count == 0, "20.000 bozuk OpenRGB paketi" + Note(bad.GroupBy(b => b.Split(": ")[1]).Select(g => $"{g.Key} x{g.Count()}")));
    }

    // sorulan komutu tutan ama gerisi rastgele cevaplar
    sealed class Noise(Random rnd, int size) : IReportPort, IFeaturePort
    {
        byte[] _last = new byte[size];
        public string Path => "gurultu";
        public int Length => 91;
        public void Write(ReadOnlySpan<byte> data, int reportLength) { _last = new byte[Math.Max(size, reportLength)]; data.CopyTo(_last); }
        public byte[]? Read(int reportLength, int timeoutMs)
        {
            if (rnd.Next(8) == 0) return null;
            var r = new byte[rnd.Next(6) == 0 ? rnd.Next(1, reportLength + 1) : reportLength];
            rnd.NextBytes(r);
            for (int i = 0; i < Math.Min(4, r.Length); i++) if (rnd.Next(8) != 0) r[i] = _last[i];
            if (r.Length > 1 && rnd.Next(2) == 0) r[1] = new byte[] { 0x02, 0x30, 0x31 }[rnd.Next(3)];
            return r;
        }
        public void Drain(int max = 64) { }
        public bool Set(byte[] buf) { _last = buf; return true; }
        public byte[]? Get(byte id)
        {
            var r = new byte[91];
            rnd.NextBytes(r);
            (r[1], r[7], r[8]) = (2, _last[7], _last[8]);
            return r;
        }
        public void Dispose() { }
    }

    static void Replies(Action<bool, string> Check)
    {
        var bad = new Dictionary<string, int>();
        void Try(string what, Action act)
        {
            try { act(); }
            catch (Exception ex) when (ex is IOException or TimeoutException) { }
            catch (Exception ex) { bad[$"{what} {ex.GetType().Name}"] = bad.GetValueOrDefault($"{what} {ex.GetType().Name}") + 1; }
        }
        var rnd = new Random(7);
        for (int i = 0; i < 1500; i++)
        {
            Try("ASUS", () => { if (AuraLight.ReadConfig(new Noise(rnd, 65)) is { } c) AuraLight.Describe("x", c, null, "x"); });
            Try("Corsair", () => { var l = new CorsairLink(new Noise(rnd, 64)); l.ReadBattery(); l.ReadMode(); });
            Try("Lighting Node", () => new LightingNodeLight(new Noise(rnd, 64), new[] { 1 }).Firmware());
        }
        for (int i = 0; i < 40; i++)
        {
            Try("Logitech", () =>
            {
                using var l = new LogitechHidpp(new Noise(rnd, 20), new Noise(rnd, 7), "x");
                l.Probe(1); l.Name(1); l.Battery(1); l.PairedName(1);
            });
            Try("Logitech ışığı", () =>
            {
                var m = LogitechModel.All[rnd.Next(LogitechModel.All.Length)];
                using var l = new LogitechHidpp(new Noise(rnd, 20), null, "x", new Noise(rnd, 64), 0x0B);
                if (LogitechLights.Read(l, m) is { } lights) m.Describe("x", lights);
            });
            Try("Razer", () =>
            {
                using var r = new RazerHid(new Noise(rnd, 91), 0x1F);
                r.Serial(); r.Firmware(); r.GetDpiStages(); r.GetPollingRate(); r.GetHyperPollingRate(); r.GetBattery();
            });
        }
        Check(bad.Count == 0, "Bozuk USB cevapları sürücüleri düşürmüyor" + Note(bad.Select(b => $"{b.Key} x{b.Value}")));
    }

    static void Logs(Action<bool, string> Check)
    {
        Log.Folder = Path.Combine(Folder, "gunluk");
        Log.Info("OpenRGB", "Cihaz: Kötü\r\n12:00:00.000 ERROR [App] sahte satır\u0007\u001b[31m\u2028\u202e");
        var lines = File.ReadAllLines(Log.TodayPath);
        Check(!lines.Any(l => l.StartsWith("12:00:00.000 ERROR")) && !File.ReadAllText(Log.TodayPath).Any(c => char.IsControl(c) && c is not ('\r' or '\n') || c is '\u2028' or '\u202e'),
            "Cihaz adı günlüğe sahte satır yazdıramıyor");
        Log.Folder = AppPaths.Logs;
    }

    static void Programs(Action<bool, string> Check)
    {
        var started = 0;
        var engine = new OpenRgbEngine
        {
            Mode = EngineMode.On, FindExe = _ => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenRGB", "OpenRGB.exe"),
            QueryService = () => ServiceState.None, IsOtherRunning = _ => false, ReadNames = _ => new[] { "Razer Blackwidow Chroma Overwatch" }, IsElevated = () => true,
            Launch = (_, _) => { started++; throw new IOException("deneme"); },
        };
        var off = new EngineOff(new HashSet<string>(), new HashSet<string>());
        engine.Plan(new[] { new EngineTarget("1532:0211", "Razer BlackWidow Chroma Overwatch", DeviceType.Keyboard) }, off, seen: false);
        engine.Start(off);
        Check(started == 0, "Raytopus yöneticiyken OpenRGB açılmıyor: ayarları ve eklentileri herkesin yazabildiği klasörde");
    }

    static async Task Server(Action<bool, string> Check)
    {
        // yalnızca başlığı gönderip bekleten sunucu
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serve = Task.Run(() =>
        {
            using var c = listener.AcceptTcpClient();
            var head = new byte[16];
            "ORGB"u8.CopyTo(head);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(8), 40);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), 63 * 1024 * 1024);
            c.GetStream().Write(head);
            Thread.Sleep(1500);
        });
        long before = GC.GetTotalAllocatedBytes();
        using (var client = new OpenRgbClient())
        {
            try { await client.ConnectAsync("127.0.0.1", port, "x", TimeSpan.FromSeconds(2)); } catch { }
            long used = (GC.GetTotalAllocatedBytes() - before) / 1024 / 1024;
            Check(used < 16, $"Yalnızca büyük boyut bildiren sunucu bellek ayırtamıyor ({used} MB ayrıldı)");
        }
        await serve;
        listener.Stop();
    }

    static string Note(IEnumerable<string> bad) => bad.ToList() is { Count: > 0 } b ? $" ({string.Join(" · ", b.Take(12))})" : "";
}
