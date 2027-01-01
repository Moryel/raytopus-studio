using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.IO;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Lighting;

// kullanıcının ayarlarına ve günlüğüne dokunmasın
Console.OutputEncoding = Encoding.UTF8;
RaytopusStudio.Core.AppPaths.Data = Path.Combine(Path.GetTempPath(), "RaytopusTest");
RaytopusStudio.Core.AppSettings.ReadOnly = true;
Language.Set("tr");

// arka plan testlerinde OpenRGB'nin yerine geçer
if (Array.IndexOf(args, "--server-port") is >= 0 and var serverPort)
{
    // gerçeği gibi önce kendi klasörüne günlük yazar
    string own = Path.Combine(Environment.GetEnvironmentVariable("APPDATA")!, "OpenRGB", "logs");
    Directory.CreateDirectory(own);
    File.WriteAllText(Path.Combine(own, $"raytopus-testi-{args[serverPort + 1]}.log"), "");
    using var fake = new SahteOpenRgb(int.Parse(args[serverPort + 1]), Yardimci.Controllers);
    Thread.Sleep(60_000);
    return 0;
}
// onu açan Raytopus: süreci açar, kapatılmayı bekler
if (args.Length > 1 && args[0] == "arka-sahip")
{
    using var child = new OpenRgbEngine().Launch(Environment.ProcessPath!, OpenRgbEngine.Arguments(int.Parse(args[1]), OpenRgbEngine.Folder));
    Console.WriteLine(child.Id);
    Thread.Sleep(60_000);
    return 0;
}

// bekçi testlerinde bekçinin ve ölecek Raytopus'un yerine geçer
if (RaytopusStudio.Core.Cooling.FanGuardProcess.Handles(args)) return BekciTestleri.Guard(args);
if (args is ["bekci-raytopus", var victimFolder]) return BekciTestleri.Victim(victimFolder);

// ekran kartına geçici renk yazar
if (args is ["openrgb", ..]) return await OpenRgbDenemesi.Run(args[1..]);
if (args is ["kart", "renk"]) return KartDenemesi.Run(0);
if (args is ["kart", "akis", .. var wave]) return KartDenemesi.Run(wave.Length > 0 ? int.Parse(wave[0]) : 20);

if (args.Length > 0 && args[0] == "kraken-raw")
{
    using var h = RaytopusStudio.Core.Hid.HidDevice.Open(0x1E71, 0x300E, 64);
    if (h == null) { Console.WriteLine("açılamadı"); return 1; }
    Console.WriteLine($"salt okunur={h.IsReadOnly} giriş={h.InputLength} çıkış={h.OutputLength}");
    var end = Environment.TickCount64 + 8000;
    var kinds = new Dictionary<string, (int Count, byte[] Sample)>();
    while (Environment.TickCount64 < end)
    {
        var r = h.Read(h.InputLength, 1000);
        if (r == null || r.Length < 2) continue;
        var key = $"{r[0]:X2} {r[1]:X2}";
        kinds[key] = (kinds.TryGetValue(key, out var k) ? k.Count + 1 : 1, r);
    }
    foreach (var (key, v) in kinds.OrderByDescending(x => x.Value.Count))
        Console.WriteLine($"  {key}: {v.Count} adet · örnek: {string.Join(" ", v.Sample.Take(28).Select(b => b.ToString("X2")))}");
    return 0;
}

if (args.Length > 0 && args[0] == "rapor")
{
    // yalnızca okur
    foreach (var d in DeviceReport.Scan([]).Where(d => args.Length < 2 || d.Id.StartsWith(args[1], StringComparison.OrdinalIgnoreCase)))
    {
        Console.WriteLine(DeviceReport.Text(d, RaytopusStudio.Core.About.Version, Environment.OSVersion.Version, new(Probe: DeviceProbe.Run(d))));
        if (d.Kind == RaytopusStudio.Core.DeviceType.Gpu) continue;
        var read = DeviceProbe.ReadReports(d);
        Console.WriteLine($"okunan özellik raporu: {string.Join(", ", read.Select(r => $"{r.Key} ({r.Value.Length})"))} · {DeviceProbe.Compare(read, read, read)}\n");
    }
    return 0;
}

if (args.Length > 0 && args[0] == "hid")
{
    // yalnızca okur
    var vids = args.Skip(1).Select(a => Convert.ToUInt16(a, 16)).ToArray();
    foreach (var vid in vids)
    {
        var paths = RaytopusStudio.Core.Discovery.UsbScanner.Scan().Where(u => Convert.ToUInt16(u.Vid, 16) == vid)
            .SelectMany(u => RaytopusStudio.Core.Hid.HidDevice.FindPaths(vid, Convert.ToUInt16(u.Pid, 16))).Distinct();
        foreach (var p in paths)
        {
            var c = RaytopusStudio.Core.Hid.HidDevice.Describe(p);
            var tag = System.Text.RegularExpressions.Regex.Match(p, @"vid_\w{4}&pid_\w{4}(&mi_\w{2})?(&col\w{2})?", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Value;
            Console.WriteLine(c == null ? $"{tag}: okunamadı" : $"{tag}: sayfa {c.UsagePage:X4} kullanım {c.Usage:X2} · giriş {c.Input} · çıkış {c.Output} · özellik {c.Feature}");
        }
    }
    return 0;
}

if (args.Length > 0 && args[0] == "logi-raw")
{
    var paths = RaytopusStudio.Core.Hid.HidDevice.FindPaths(0x046D, 0xC548)
        .Where(p => RaytopusStudio.Core.Hid.HidDevice.Describe(p) is { UsagePage: 0xFF00 }).ToList();
    var devsRaw = paths.Select(RaytopusStudio.Core.Hid.HidDevice.OpenPath).Where(d => d != null).ToList();
    var shortDev = devsRaw.First(d => d!.OutputLength == 7)!;
    var longDev = devsRaw.First(d => d!.OutputLength == 20)!;
    var seenRaw = new System.Collections.Concurrent.ConcurrentQueue<string>();
    var stopRaw = false;
    foreach (var (d, tag) in new[] { (shortDev, "kısa"), (longDev, "uzun") })
        _ = Task.Run(() => { while (!stopRaw) { var r = d.Read(d.InputLength, 200); if (r != null) seenRaw.Enqueue($"{tag}: {string.Join(" ", r.Select(b => b.ToString("X2")))}"); } });
    for (byte i = 1; i <= 6; i++)
    {
        Console.WriteLine($"-> ping #{i} (uzun)");
        longDev.Write(new byte[] { 0x11, i, 0x00, 0x1A, 0, 0, 0x5A }, 20);
        Thread.Sleep(250);
        Console.WriteLine($"-> ping #{i} (kısa)");
        shortDev.Write(new byte[] { 0x10, i, 0x00, 0x1A, 0, 0, 0x5A }, 7);
        Thread.Sleep(250);
        while (seenRaw.TryDequeue(out var line)) Console.WriteLine("   " + line);
    }
    stopRaw = true;
    Thread.Sleep(300);
    return 0;
}

if (args.Length > 0 && args[0] == "logi")
{
    // yalnızca okur
    using var lg = RaytopusStudio.Core.Peripherals.LogitechHidpp.Open(0xC548);
    if (lg == null) { Console.WriteLine("Logitech HID++ kanalı açılamadı"); return 1; }
    Console.WriteLine($"Kanal: {lg.Path}");
    var connected = RaytopusStudio.Core.Peripherals.LogitechHidpp.ReceiverConnectedCount(0xC548);
    Console.WriteLine($"Alıcıya göre bağlı cihaz sayısı: {connected?.ToString() ?? "alıcı cevap vermedi"}");
    for (byte i = 1; i <= 6; i++)
    {
        var (state, ver) = lg.Probe(i);
        if (state != RaytopusStudio.Core.Peripherals.LogitechHidpp.SlotState.Online) { Console.WriteLine($"  #{i}: {state}"); continue; }
        var bat = lg.Battery(i);
        Console.WriteLine($"  #{i}: HID++ {ver} · {lg.Name(i) ?? "?"} · pil: {(bat == null ? "okunamadı" : $"%{bat.Percent?.ToString() ?? "?"} ({bat.Level}){(bat.Charging ? " şarj oluyor" : "")}")}");
    }
    return 0;
}

if (args.Length > 0 && args[0] == "k65") return CorsairKlavye.Run(args);

if (args.Length > 0 && args[0] == "argb-count")
{
    // 1-8 kırmızı, 9-16 yeşil, 17-24 mavi, 25-32 beyaz, 33-40 sarı, 41-48 mor, 49-56 turkuaz, 57-64 turuncu
    var c = new OpenRgbClient();
    await c.ConnectAsync("127.0.0.1", 6742, "Raytopus ARGB sayacı", TimeSpan.FromSeconds(2));
    var list0 = await c.GetDevicesAsync();
    var mobo = list0.First(d => d.Name.Contains("B550", StringComparison.OrdinalIgnoreCase) || d.Name.StartsWith("ASUS", StringComparison.OrdinalIgnoreCase));
    int zi = mobo.Zones.FindIndex(z => z.IsResizable);
    var zone = mobo.Zones[zi];
    int want = Math.Min(zone.LedsMax, args.Length > 1 ? int.Parse(args[1]) : 64);
    Console.WriteLine($"{mobo.Name} · '{zone.Name}' · şu an {zone.LedCount} LED · izin verilen {zone.LedsMin}–{zone.LedsMax} · ayarlanan {want}");
    if (zone.LedCount != want)
    {
        c.ResizeZone(mobo.Index, zi, want);
        await Task.Delay(1500);
        mobo = (await c.GetDevicesAsync()).First(d => d.Name == mobo.Name);
        zone = mobo.Zones[zi];
    }
    var palette = new[] { new Rgb(255, 0, 0), new Rgb(0, 255, 0), new Rgb(0, 0, 255), new Rgb(255, 255, 255),
                          new Rgb(255, 200, 0), new Rgb(180, 0, 255), new Rgb(0, 220, 220), new Rgb(255, 90, 0) };
    var frame = new Rgb[mobo.ColorCount];
    // ilk 8 LED ayrı renk, sonrası kapalı
    bool single = args.Contains("tek");
    for (int i = 0; i < zone.LedCount; i++)
        frame[zone.StartIndex + i] = single ? (i < palette.Length ? palette[i] : new Rgb(0, 0, 0)) : palette[(i / 8) % palette.Length];
    for (int i = 0; i < zone.StartIndex; i++) frame[i] = new Rgb(40, 40, 40);
    int direct = mobo.Modes.FindIndex(m => m.IsDirect);
    c.UpdateMode(mobo.Index, direct, mobo.Modes[direct].WithPerLed());
    await Task.Delay(200);
    for (int k = 0; k < 3; k++) { c.UpdateLeds(mobo.Index, frame); await Task.Delay(300); }
    Console.WriteLine($"Desen gönderildi: {zone.LedCount} LED (Direct modu). Kart üstü LED'ler sönük gri.");
    c.Dispose();
    return 0;
}

if (args.Length > 0 && args[0] == "ekran")
{
    // yalnızca okur, görüntü kaydedilmez
    using var ss = new RaytopusStudio.Core.Input.ScreenSampler();
    var ssw = System.Diagnostics.Stopwatch.StartNew();
    var cpu0 = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
    ss.Start(33);
    await Task.Delay(3000);
    ss.Stop();
    var cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpu0;
    var grid = new float[RaytopusStudio.Core.Input.ScreenSampler.W * RaytopusStudio.Core.Input.ScreenSampler.H * 3];
    bool ok = ss.CopyGrid(grid);
    Console.WriteLine($"kare: {ss.Frames} / {ssw.Elapsed.TotalSeconds:0.0} sn = {ss.Frames / ssw.Elapsed.TotalSeconds:0} kare/sn · CPU {cpu.TotalMilliseconds / ssw.Elapsed.TotalMilliseconds / Environment.ProcessorCount * 100:0.0}% (tüm çekirdekler)");
    if (!ok) { Console.WriteLine("kare alınamadı"); return 1; }
    string At(double x, double y)
    {
        int i = ((int)(y * (RaytopusStudio.Core.Input.ScreenSampler.H - 1)) * RaytopusStudio.Core.Input.ScreenSampler.W + (int)(x * (RaytopusStudio.Core.Input.ScreenSampler.W - 1))) * 3;
        return $"#{(int)grid[i]:X2}{(int)grid[i + 1]:X2}{(int)grid[i + 2]:X2}";
    }
    Console.WriteLine($"sol üst {At(0, 0)} · sağ üst {At(1, 0)} · orta {At(.5, .5)} · sol alt {At(0, 1)} · sağ alt {At(1, 1)}");
    Console.WriteLine($"ortalama {ss.Average(0, 0, 1, 1)}");
    return 0;
}

if (args.Length > 0 && args[0] == "icue-bat")
{
    var ib = new RaytopusStudio.Core.Icue.IcueBackend();
    var ok = new TaskCompletionSource();
    ib.StateChanged += () => { if (ib.IsConnected) ok.TrySetResult(); };
    ib.Start();
    if (await Task.WhenAny(ok.Task, Task.Delay(5000)) != ok.Task) { Console.WriteLine("iCUE: " + ib.Status); return 1; }
    ib.LoadDevices();
    foreach (var d in ib.Devices)
        Console.WriteLine($"  {d.Name} ({d.Type}): pil {ib.ReadBattery(d)?.ToString() ?? "yok / desteklenmiyor"}");
    ib.Dispose();
    return 0;
}

// gerçek cihaza yazar
if (args.Length > 1 && args[0] == "ayarlar" && args[1] == "dene") return await AyarDenemesi.Real(args.ElementAtOrDefault(2) ?? "");

if (args.Length > 0 && args[0] == "ayarlar")
{
    // yalnızca okur
    static void Show(IEnumerable<RaytopusStudio.Core.Peripherals.DeviceOption> options)
    {
        foreach (var o in options)
            Console.WriteLine($"   {o.Id,-12} {o.Name}: {o.Text}" + o.Kind switch
            {
                RaytopusStudio.Core.Peripherals.OptionKind.Choice => $"  [{string.Join(", ", o.Choices.Select(c => c.Text))}]",
                RaytopusStudio.Core.Peripherals.OptionKind.Switch or RaytopusStudio.Core.Peripherals.OptionKind.Action => "",
                _ => $"  [{o.Min}–{o.Max}, adım {o.Step}]",
            } + (o.Locked != null ? "  (kilitli: " + o.Locked + ")" : ""));
    }
    using var ps = new RaytopusStudio.Core.Peripherals.PeripheralService(UsbScanner.Scan, () => Array.Empty<RgbDevice>(), _ => null) { ReadOnly = true };
    var read = new TaskCompletionSource();
    ps.Updated += () => read.TrySetResult();
    ps.Start();
    await Task.WhenAny(read.Task, Task.Delay(20000));
    foreach (var p in ps.Devices)
    {
        Console.WriteLine($"{p.Name} · {p.Source} · {p.State} · {p.Summary}");
        Show(p.Options);
    }
    // dosyaya yazılmaz
    var cool = new RaytopusStudio.Core.Cooling.CoolingSwitch(RaytopusStudio.Core.Cooling.CoolingSwitch.DefaultFile, readOnly: true);
    Console.WriteLine($"Soğutma denetimi: {(cool.On ? "açık" : "kapalı")}");
    var nv = new RaytopusStudio.Core.Cooling.NvidiaCooling(cool) { ReadOnly = true };
    foreach (var card in nv.Poll())
    {
        Console.WriteLine($"{card.Name} · {card.Temperature?.Text}");
        Show(nv.Options(card.Name));
    }
    var bios = new RaytopusStudio.Core.Cooling.AsusBiosCooling();
    bios.Poll();
    Console.WriteLine(bios.Status);
    Show(new RaytopusStudio.Core.Cooling.BoardFans(bios, cool) { ReadOnly = true }.Read());
    return 0;
}

if (args.Length > 0 && args[0] == "razer")
{
    // yalnızca okur
    using var rz = RaytopusStudio.Core.Peripherals.RazerHid.Open(0x0099, 0x1F);
    if (rz == null) { Console.WriteLine("Basilisk V3 ayar kanalı açılamadı"); return 1; }
    Console.WriteLine($"Kanal: {rz.Path}");
    Console.WriteLine($"Seri: {rz.Serial() ?? "-"} · aygıt yazılımı: {rz.Firmware() ?? "-"}");
    Console.WriteLine($"DPI: {rz.GetDpi()?.ToString() ?? "okunamadı"}");
    Console.WriteLine($"Yoklama hızı: {rz.GetPollingRate()?.ToString() ?? "okunamadı"} Hz");
    Console.WriteLine($"HyperPolling: {rz.GetHyperPollingRate()?.ToString() ?? "desteklenmiyor"}");
    Console.WriteLine($"Pil: {rz.GetBattery()?.ToString() ?? "yok (kablolu)"}");
    foreach (byte tid in new byte[] { 0x1F, 0xFF, 0x3F })
    {
        using var ch = RaytopusStudio.Core.Peripherals.RazerHid.Open(0x0099, tid);
        foreach (byte store in new byte[] { 0x01, 0x00 })
        {
            var (a, st) = ch!.Send(0x04, 0x86, 0x26, new byte[] { store }, attempts: 2);
            Console.WriteLine($"Kademeler ({tid:X2}, alan {store}): {st}{(a == null ? "" : " · " + BitConverter.ToString(a, 0, 40))}");
        }
    }
    return 0;
}

if (args.Length > 0 && args[0] == "kraken")
{
    // yalnızca okur
    foreach (var pid in RaytopusStudio.Core.Kraken.KrakenDevice.Models.Keys)
        foreach (var p in RaytopusStudio.Core.Hid.HidDevice.FindPaths(0x1E71, pid)) Console.WriteLine($"HID yolu: {p}\n   → {RaytopusStudio.Core.Hid.HidDevice.Probe(p)}");
    try
    {
        using var k = RaytopusStudio.Core.Kraken.KrakenDevice.Open();
        if (k == null) { Console.WriteLine("Kraken bulunamadı"); return 1; }
        Console.WriteLine($"Erişim: {(k.CanWrite ? "tam (okuma + yazma)" : "sadece dinleme (NZXT CAM yazmayı kilitliyor)")}");
        Console.WriteLine($"Model: {k.Model} · firmware {k.Firmware} · LCD parlaklık %{k.Lcd?.Brightness} yön {k.Lcd?.Orientation}°");
        for (int i = 0; i < 3; i++)
        {
            var s = k.GetStatus();
            Console.WriteLine($"  sıvı {s.LiquidTemp:0.0} °C · pompa {s.PumpRpm} rpm (%{s.PumpDuty}) · fan {s.FanRpm} rpm (%{s.FanDuty}){(s.FirmwareFault ? " · FIRMWARE HATASI" : "")}");
            Thread.Sleep(700);
        }
    }
    catch (Exception ex) { Console.WriteLine("HATA: " + ex.GetType().Name + ": " + ex.Message); return 1; }
    return 0;
}

if (args.Length > 0 && args[0] == "layout")
{
    try
    {
        var c = new OpenRgbClient();
        await c.ConnectAsync("127.0.0.1", 6742, "Raytopus Yerleşim", TimeSpan.FromSeconds(2));
        foreach (var d in await c.GetDevicesAsync())
        {
            Console.WriteLine($"[OpenRGB] {d.Name} · {d.ColorCount} LED");
            foreach (var z in d.Zones)
                Console.WriteLine($"   bölge '{z.Name}' tip={z.Type} {z.LedCount} LED matris={z.MatrixWidth}x{z.MatrixHeight} başlangıç={z.StartIndex}");
            Console.WriteLine("   LED'ler: " + string.Join(" | ", d.LedNames));
        }
        c.Dispose();
    }
    catch (Exception ex) { Console.WriteLine("OpenRGB: " + ex.Message); }

    var icue = new RaytopusStudio.Core.Icue.IcueBackend();
    if (icue.Start())
    {
        for (int i = 0; i < 50 && !icue.IsConnected; i++) Thread.Sleep(100);
        icue.LoadDevices();
        foreach (var d in icue.Devices)
        {
            var pos = new RaytopusStudio.Core.Icue.IcueSdk.LedPosition[RaytopusStudio.Core.Icue.IcueSdk.LedCountMax];
            RaytopusStudio.Core.Icue.IcueSdk.CorsairGetLedPositions(d.BackendId, pos.Length, pos, out int n);
            Console.WriteLine($"[iCUE] {d.Name} · {n} LED");
            int show = d.Type == DeviceType.Keyboard ? 6 : n;
            for (int i = 0; i < show; i++)
                Console.WriteLine($"   id=0x{pos[i].Id:X8} ({pos[i].Cx:0.0}, {pos[i].Cy:0.0})");
        }
    }
    icue.Dispose();
    return 0;
}

if (args.Length > 0 && args[0] == "cooling")
{
    var providers = new RaytopusStudio.Core.Cooling.ICoolingProvider[] { new RaytopusStudio.Core.Cooling.NvidiaCooling(new()) { ReadOnly = true }, new RaytopusStudio.Core.Cooling.AsusBiosCooling() };
    for (int round = 0; round < 2; round++)
    {
        foreach (var p in providers)
        {
            var cdevs = p.Poll();
            Console.WriteLine($"== {p.Name}: {p.Status}");
            foreach (var d in cdevs)
            {
                Console.WriteLine($"  {d.Name} [{d.Source}] {d.Note}");
                foreach (var sn in d.Sensors) Console.WriteLine($"     {sn.Name}: {sn.Text}");
                foreach (var ch in d.Channels) Console.WriteLine($"     {ch.Name}: {(ch.Rpm is { } r ? $"{r:0} RPM" : "-")} {(ch.Duty is { } du ? $"%{du:0}" : "")} · {ch.Control}" + (ch.Curve is { } cv ? " · eğri " + string.Join(" ", cv.Select(x => $"{x.Temp}°C→%{x.Duty}")) : ""));
            }
        }
        Thread.Sleep(1000);
    }
    return 0;
}

if (args is ["liste"])
{
    File.WriteAllText(CihazListesi.Dosya(), CihazListesi.Yaz());
    Console.WriteLine(CihazListesi.Dosya());
    return 0;
}

if (args is ["guncelleme"])
{
    // gerçek GitHub: son sürümü indirip denetler, çalıştırmadan siler
    using var u = new RaytopusStudio.Core.Updates.Updater(new(1, 0, 3))
    {
        Launch = p => { Console.WriteLine($"denetlendi: {Path.GetFileName(p.FileName)} · {new FileInfo(p.FileName).Length} bayt · {p.Arguments}"); return null; },
    };
    await u.CheckAsync();
    Console.WriteLine($"{u.State} · {u.Newer} · {u.Error}");
    foreach (var n in u.Found?.Notes ?? []) Console.WriteLine("  • " + n);
    var took = System.Diagnostics.Stopwatch.StartNew();
    await u.InstallAsync();
    Console.WriteLine($"{took.Elapsed.TotalSeconds:0.0} sn · klasör silindi: {!Directory.Exists(u.Folder)}");
    return 0;
}

if (args.Length > 0 && args[0] == "lamps")
{
    var infos = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(Windows.Devices.Lights.LampArray.GetDeviceSelector());
    Console.WriteLine($"== LampArray: {infos.Count} cihaz");
    foreach (var di in infos)
    {
        var la = await Windows.Devices.Lights.LampArray.FromIdAsync(di.Id);
        if (la == null) { Console.WriteLine($"  {di.Name}: açılamadı"); continue; }
        var bb = la.BoundingBox;
        Console.WriteLine($"  {di.Name} | {la.LampArrayKind} | {la.LampCount} lamba | {la.HardwareVendorId:X4}:{la.HardwareProductId:X4} | kutu {bb.X * 1000:0}x{bb.Y * 1000:0}x{bb.Z * 1000:0} mm | etkin={la.IsEnabled} kullanılabilir={la.IsAvailable} | min aralık {la.MinUpdateInterval.TotalMilliseconds:0} ms");
        for (int i = 0; i < Math.Min(3, la.LampCount); i++) { var li = la.GetLampInfo(i); Console.WriteLine($"     lamba {i}: {li.Position.X * 1000:0.0},{li.Position.Y * 1000:0.0} mm {li.Purposes}"); }
    }
    return 0;
}

if (args.Length > 0 && args[0] == "chroma")
{
    // OpenRGB'deki Razer cihazlarını 8 sn Chroma'dan sürer
    var c = new OpenRgbClient();
    await c.ConnectAsync("127.0.0.1", 6742, "Raytopus Chroma denemesi", TimeSpan.FromSeconds(2));
    var razer = (await c.GetDevicesAsync()).Where(RaytopusStudio.Core.Razer.ChromaBackend.IsRazer).ToList();
    c.Dispose();
    var ch = new RaytopusStudio.Core.Razer.ChromaBackend { SynapseRunning = VendorSoftware.Running().Contains("Razer Synapse") };
    ch.StateChanged += () => Console.WriteLine("  durum: " + ch.Status);
    ch.SendError += m => Console.WriteLine("  HATA: " + m);
    var dec = new ControlDecision(ControlKind.Live, "", "", 30, -1, 0, ControlDecision.ViaChroma);
    foreach (var d in razer)
    {
        var map = RaytopusStudio.Core.Razer.ChromaMap.Build(d);
        Console.WriteLine($"  {d.Name} ({d.Type}, {d.ColorCount} LED) → {map?.Kind.ToString() ?? "eşleme yok"}, dolu yuva {map?.Src.Count(x => x >= 0) ?? 0}");
    }
    ch.SetTargets(razer.Select(d => (d, dec)));
    var csw = System.Diagnostics.Stopwatch.StartNew();
    while (csw.Elapsed.TotalSeconds < 8)
    {
        double t = csw.Elapsed.TotalSeconds;
        foreach (var d in razer)
        {
            var f = new Rgb[d.ColorCount];
            for (int i = 0; i < f.Length; i++)
            {
                double h = (i / (double)Math.Max(1, f.Length) + t * 0.5) % 1.0;
                f[i] = Hsv(h);
            }
            ch.Submit(d, f);
        }
        await Task.Delay(33);
    }
    Console.WriteLine("  bırakılıyor (Synapse kendi efektine dönmeli)");
    ch.ReleaseAll();
    await Task.Delay(500);
    ch.Dispose();
    return 0;
    static Rgb Hsv(double h)
    {
        double x = h * 6; int i = (int)x; double f = x - i; byte q = (byte)(255 * (1 - f)), u = (byte)(255 * f);
        return (i % 6) switch { 0 => new Rgb(255, u, 0), 1 => new Rgb(q, 255, 0), 2 => new Rgb(0, 255, u), 3 => new Rgb(0, q, 255), 4 => new Rgb(u, 0, 255), _ => new Rgb(255, 0, q) };
    }
}

if (args.Length > 0 && args[0] == "diag")
{
    Console.WriteLine("== USB ==");
    foreach (var u in UsbScanner.Scan()) Console.WriteLine($"  {u.Vendor,-10} {u.Id}  {u.Product}  [{u.InstanceId}]");
    Console.WriteLine("== Üretici programları: " + string.Join(", ", VendorSoftware.Running()));
    // program açılmaz
    {
        var usb = UsbScanner.Scan();
        var parts = InternalParts.Scan();
        var running = VendorSoftware.Running();
        var exe = OpenRgbInstall.FindExe(null);
        var names = OpenRgbInstall.Names(exe);
        var off = OpenRgbEngine.OffFor(usb, parts, running);
        Console.WriteLine($"== OpenRGB: {exe ?? "kurulu değil"} · hizmeti: {OpenRgbInstall.QueryService()} · süreci: {(VendorSoftware.Processes().Contains("OpenRGB") ? "açık" : "kapalı")} · tanıdığı ürün: {names.Count}, kapalı tutulacak: {names.Count(off.Covers)}");
        foreach (var t in OpenRgbEngine.Targets(usb, parts, running))
            Console.WriteLine($"  sorulacak: {t.Name} ({t.Id}) · listedeki adı: {OpenRgbInstall.Match(names, DeviceDefinitions.Find(t.Name, t.Id)?.Name ?? t.Name) ?? "yok"}");
    }
    try
    {
        var open = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(e => e.Port).ToHashSet();
        int port = Enumerable.Range(6742, 10).FirstOrDefault(open.Contains, 6742); // kullanıcınınki ya da Raytopus'un açtığı
        var c = new OpenRgbClient();
        await c.ConnectAsync("127.0.0.1", port, "Raytopus Tanı", TimeSpan.FromSeconds(2));
        var list = await c.GetDevicesAsync();
        Console.WriteLine($"== OpenRGB SDK: bağlandı, protokol v{c.ProtocolVersion}, {list.Count} cihaz");
        var apps = VendorSoftware.Running();
        foreach (var d in list)
        {
            var dec = DeviceRules.Decide(d, ControlOverride.Auto, false, apps);
            Console.WriteLine($"  [{d.Index}] {d.Name} | {d.Vendor} | {d.ColorCount} LED | usb={d.UsbId ?? "-"} | {dec.Label}");
            Console.WriteLine($"       konum: {d.Location}");
            Console.WriteLine($"       modlar: {string.Join(", ", d.Modes.Select(m => m.Name + (m.IsDirect ? "*" : "")))}");
            if (args.Length > 1 && args[1] == "leds") Console.WriteLine($"       ledler: {string.Join(", ", d.LedNames)}");
            Console.WriteLine($"       bölgeler: {string.Join(", ", d.Zones.Select(z => $"{z.Name} [{z.LedCount} LED, {z.LedsMin}-{z.LedsMax}{(z.IsResizable ? ", boyutlanabilir" : "")}]"))}");
        }
        c.Dispose();
    }
    catch (Exception ex) { Console.WriteLine("== OpenRGB SDK: bağlanılamadı: " + ex.Message); }

    var icue = new RaytopusStudio.Core.Icue.IcueBackend();
    Console.WriteLine("== iCUE SDK DLL: " + (RaytopusStudio.Core.Icue.IcueSdk.FindDll() ?? "YOK"));
    if (icue.Start())
    {
        for (int i = 0; i < 50 && !icue.IsConnected && icue.State != RaytopusStudio.Core.Icue.IcueSdk.SessionState.ConnectionRefused; i++) Thread.Sleep(100);
        Console.WriteLine($"== iCUE: {icue.Status} (durum: {icue.State})");
        if (icue.IsConnected)
        {
            icue.LoadDevices();
            var apps = VendorSoftware.Running();
            foreach (var d in icue.Devices)
            {
                var dec = DeviceRules.Decide(d, ControlOverride.Auto, false, apps);
                Console.WriteLine($"  {d.Name} | {RgbDevice.TypeLabel(d.Type)} | {d.ColorCount} LED | yerleşim {d.Width:0}x{d.Height:0} hücre | {dec.Label}");
            }
            if (args.Contains("color"))
            {
                // 2 sn camgöbeği, sonra kontrol iCUE'ya döner
                Console.WriteLine("== Renk testi: 2 sn camgöbeği");
                var targets = icue.Devices.Select(d => (d, DeviceRules.Decide(d, ControlOverride.Auto, false, new HashSet<string>()))).ToList();
                string? err = null;
                icue.SendError += m => err = m;
                icue.SetTargets(targets);
                for (int f = 0; f < 20; f++)
                {
                    foreach (var d in icue.Devices) icue.Submit(d, Enumerable.Repeat(new Rgb(0, (byte)(150 + f * 5), 255), d.ColorCount).ToArray());
                    Thread.Sleep(100);
                }
                Console.WriteLine("== Renk testi " + (err == null ? "hatasız gönderildi" : "HATA: " + err));
            }
        }
    }
    else Console.WriteLine("== iCUE: " + icue.Status);
    icue.Dispose();
    return 0;
}

if (args.Length > 2 && args[1] == "dayanik") DayanikTestleri.Seconds = double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
if (args.Length > 1 && args[0] == "grup") return await TestKosucu.RunGroup(args[1]);
return await TestKosucu.RunAll();
