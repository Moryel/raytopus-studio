using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Icue;
using RaytopusStudio.Core.Input;
using RaytopusStudio.Core.Kraken;
using RaytopusStudio.Core.Lamps;
using RaytopusStudio.Core.Lighting;
using RaytopusStudio.Core.Peripherals;
using RaytopusStudio.Core.Razer;
using static Yardimci;
static class KuralTestleri
{
    public static async Task Run(Action<bool, string> Check)
    {
        await Task.CompletedTask;
        var none = new HashSet<string>();
        var synapse = new HashSet<string> { "Razer Synapse" };
        var broken = new RgbDevice { Name = "ASUS Anakart (adsız)", Vendor = "ASUS", Modes = { new RgbMode { Name = "Direct", Flags = PerLed } } };
        var brokenDec = DeviceRules.Decide(broken, ControlOverride.Auto, false, new HashSet<string> { "Armoury Crate" });
        Check(brokenDec.Kind == ControlKind.Unsupported && brokenDec.Label == "Algılama eksik" && brokenDec.Reason.Contains("LightingService"),
            "bölgesiz ASUS → 'Algılama eksik', Armoury Crate / LightingService açıklaması");
        var header = new RgbDevice
        {
            Name = "Lighting Node", Vendor = "Corsair", Modes = { new RgbMode { Name = "Direct", Flags = PerLed } },
            Zones = { new RgbZone { Name = "Header 1", LedsMin = 0, LedsMax = 204 } },
        };
        Check(DeviceRules.Decide(header, ControlOverride.Auto, false, none).Label == "0 LED · boyut gir", "0 LED'li ARGB kanalı → 'boyut gir'");

        {
            var kb = new RgbDevice { Name = "Razer Cynosa Chroma", Vendor = "Razer", Type = DeviceType.Keyboard, ColorCount = 132,
                Zones = { new RgbZone { Name = "Keyboard", LedCount = 132 } } };
            kb.BuildLayout();
            var km = ChromaMap.Build(kb)!;
            Check(km.Kind == ChromaKind.Keyboard && km.Src[20] == 20 && km.Src[131] == 131, "Chroma: 132 LED'lik klavye 6×22 ızgaraya birebir");
            var mx = new uint[132]; for (int i = 0; i < 132; i++) mx[i] = i % 3 == 0 ? 0xFFFFFFFF : (uint)(i / 3);
            var kb2 = new RgbDevice { Name = "Razer X", Vendor = "Razer", Type = DeviceType.Keyboard, ColorCount = 44,
                Zones = { new RgbZone { Name = "Keyboard", LedCount = 44, MatrixWidth = 22, MatrixHeight = 6, Matrix = mx } } };
            kb2.BuildLayout();
            var km2 = ChromaMap.Build(kb2)!;
            Check(km2.Src[0] == -1 && km2.Src[1] == 0 && km2.Src[131] == 43, "Chroma: klavye OpenRGB matrisinden eşleniyor, boş hücreler boş");
            var ms = new RgbDevice { Name = "Razer Basilisk V3", Vendor = "Razer", Type = DeviceType.Mouse, ColorCount = 11,
                LedNames = new[] { "Logo", "Scroll Wheel" }.Concat(Enumerable.Range(1, 9).Select(i => $"LED Strip LED {i}")).ToArray(),
                Zones = { new RgbZone { Name = "x", LedCount = 11 } } };
            ms.BuildLayout();
            var mm = ChromaMap.Build(ms)!;
            var stripUsed = mm.Src.Where(x => x >= 2).Distinct().Count();
            Check(mm.Src[7 * 7 + 3] == 0 && mm.Src[2 * 7 + 3] == 1 && stripUsed == 9, "Chroma: fare logo/tekerlek adla, 9 LED'lik şerit halkaya yayılıyor");
            // Basilisk V3'ün alt ışığı: Chroma ızgarasında satır, sütun
            var ring = new[] { (2, 0), (4, 0), (6, 0), (8, 1), (8, 3), (8, 5), (6, 6), (4, 6), (2, 6) };
            Check(ring.Select((c, i) => mm.Src[c.Item1 * 7 + c.Item2] == i + 2).All(x => x), "Chroma: Basilisk V3 alt ışığı doğru hücrelerde");
            var pad = new RgbDevice { Name = "Razer Firefly V2", Vendor = "Razer", Type = DeviceType.Mousemat, ColorCount = 19, Zones = { new RgbZone { Name = "s", LedCount = 19 } },
                Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor } } };
            pad.BuildLayout();
            var pm = ChromaMap.Build(pad)!;
            Check(pm.Src.Length == 20 && Enumerable.Range(0, 19).All(k => pm.Src[k] == ((16 - k) % 19 + 19) % 19) && pm.Src[19] == -1,
                "Chroma: Firefly V2'nin 19 LED'i ters yönde dönen 20 yuvaya doğru eşleniyor");
            var plain = new RgbDevice { Name = "Razer Goliathus", Vendor = "Razer", Type = DeviceType.Mousemat, ColorCount = 15, Zones = { new RgbZone { Name = "s", LedCount = 15 } } };
            plain.BuildLayout();
            Check(ChromaMap.Build(plain)!.Src is var ps && ps[0] == 0 && ps[14] == 14 && ps[15] == -1, "Chroma: sırası bilinmeyen mousepad sırayla eşleniyor");
            Check(ChromaMap.Build(new RgbDevice { Type = DeviceType.Gpu, ColorCount = 3 }) == null, "Chroma: desteklenmeyen tür eşlenmiyor");

            var synApps = synapse;
            var dChroma = DeviceRules.Decide(pad, ControlOverride.Auto, false, synApps, null, chroma: true);
            var dPause = DeviceRules.Decide(pad, ControlOverride.Auto, false, synApps, null, chroma: false);
            var dFree = DeviceRules.Decide(pad, ControlOverride.Auto, false, new HashSet<string>(), null, chroma: true);
            Check(dChroma.Kind == ControlKind.Live && dChroma.Via == ControlDecision.ViaChroma && dPause.Kind == ControlKind.Paused,
                "kural: Synapse açıkken Razer cihazı Chroma ile canlı, Chroma yoksa duraklatılır");
            Check(dFree.Via == null && dFree.Kind == ControlKind.Live, "kural: Synapse kapalıyken Razer cihazı OpenRGB'den sürülür");
        }

        {
            var lampDev = new RgbDevice { Backend = DeviceBackend.Lamp, BackendId = "x1", Name = "Lamba", ColorCount = 10, Zones = { new RgbZone { Name = "l", LedCount = 10 } } };
            var lOn = DeviceRules.Decide(lampDev, ControlOverride.Auto, false, new HashSet<string>(), null, false, lampAvailable: true);
            var lOff = DeviceRules.Decide(lampDev, ControlOverride.Auto, false, new HashSet<string>(), null, false, lampAvailable: false);
            Check(lOn.Kind == ControlKind.Live && lOff.Kind == ControlKind.Paused && lampDev.Key == "lamp|x1" && lampDev.HasSdkLayout,
                "Dinamik Aydınlatma: Windows kontrol verince canlı, vermezse beklemede");
            var lb = new LampBackend();
            var done = new TaskCompletionSource();
            lb.DevicesChanged += () => done.TrySetResult();
            lb.Start();
            var finished = await Task.WhenAny(done.Task, Task.Delay(5000)) == done.Task;
            Console.WriteLine($"  {lb.Status}");
            Check(finished && lb.Status.StartsWith("Dinamik Aydınlatma ·"), "Dinamik Aydınlatma: cihaz taraması tamamlanıyor (gerçek Windows)");
            lb.Dispose();
        }

        {
            RgbDevice Orgb(string name, string loc, int index = 0, string serial = "") =>
                new() { Backend = DeviceBackend.OpenRgb, Index = index, Name = name, Location = loc, Serial = serial, ColorCount = 132 };
            var port1 = Orgb("Razer Cynosa Chroma", @"HID: \\?\HID#VID_1532&PID_022A&MI_02#8&2a2a2a2a&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");
            var port2 = Orgb("Razer Cynosa Chroma", @"HID: \\?\HID#VID_1532&PID_022A&MI_02#9&1b1b1b1b&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");
            Check(port1.Key == port2.Key && port1.Key == "Razer Cynosa Chroma|USB 1532:022A:MI02",
                $"Kimlik: klavye başka USB portuna takılınca aynı cihaz olarak kalıyor ({port1.Key})");
            var ramDev = Orgb("Corsair Vengeance", "I2C: PIIX4 0x58");
            Check(ramDev.Key == "Corsair Vengeance|I2C: PIIX4 0x58", "Kimlik: SMBus cihazının adresi kimlikte kalıyor");

            var twinA = Orgb("Razer Basilisk V3", @"HID: \\?\HID#VID_1532&PID_0099&MI_00#8&aaa&0&0000#x", 0, "PM2222");
            var twinB = Orgb("Razer Basilisk V3", @"HID: \\?\HID#VID_1532&PID_0099&MI_00#8&bbb&0&0000#x", 1, "PM1111");
            RgbDevice.AssignDuplicates(new[] { twinA, twinB });
            Check(twinA.Key != twinB.Key && twinB.Key.EndsWith("V3|USB 1532:0099:MI00") && twinA.Key.EndsWith("#2"),
                "Kimlik: aynı modelden iki fare seri numarasıyla ayrılıyor (takılma sırasından bağımsız)");

            var st = new AppSettings();
            string oldKey = port1.LegacyKey;
            st.CustomLayouts[oldKey] = new double[] { 1, 2 };
            st.ZoneSizes[oldKey] = new() { ["z"] = 5 };
            st.Devices[oldKey] = new DevicePlacement { X = 10 };
            st.Profiles.Add(new LightingProfile { Layers = { new LightLayer { Targets = { oldKey, oldKey + "::7" }, Paint = { [oldKey + "::3"] = "#FF0000" } } } });
            var moved = st.MigrateDevices(new[] { port2 });
            var layer = st.Profiles[0].Layers[0];
            Check(moved.Count == 1 && st.CustomLayouts.ContainsKey(port2.Key) && st.ZoneSizes.ContainsKey(port2.Key) && st.Devices[port2.Key].X == 10 &&
                  !st.CustomLayouts.ContainsKey(oldKey) && layer.Targets.SequenceEqual(new[] { port2.Key, port2.Key + "::7" }) &&
                  layer.Paint.ContainsKey(port2.Key + "::3"),
                "Kimlik: eski porta bağlı kayıtlar (yerleşim, LED sayısı, konum, profil hedefleri, boya) yeni kimliğe taşınıyor");
            Check(st.MigrateDevices(new[] { port2 }).Count == 0, "Kimlik: taşıma bir kez yapılıyor");

            var st2 = new AppSettings();
            st2.CustomLayouts[twinA.LegacyKey.Replace("aaa", "zzz")] = new double[] { 1 };
            Check(st2.MigrateDevices(new[] { twinA, twinB }).Count == 0, "Kimlik: aynı modelden iki cihaz varken başka porttaki eski kayıt tahminle taşınmıyor");
        }

        {
            UsbDeviceInfo U(string vid, string pid, string vendor, string product, bool lamp = false) =>
                new(vid, pid, vendor, product, "USB\\x") { HasLampArray = lamp };
            var usbList = new[]
            {
                U("1532", "022A", "Razer", "Razer Cynosa Chroma"),
                U("1B1C", "2B07", "Corsair", "K65 PLUS Wireless Receiver"),
                U("1B1C", "0C1A", "Corsair", "CORSAIR Lighting Node CORE"),
                U("1532", "053A", "Razer", "Razer Barracuda Pro 2.4"),
                U("046D", "C548", "Logitech", "USB Receiver"),
                U("1E71", "300E", "NZXT", "NZXT Kraken Base"),
                U("ABCD", "0001", "Üretici ABCD", "Fancy Keyboard", lamp: true),
                U("1038", "1234", "SteelSeries", "Mystery Mouse"),
            };
            var srcDevices = new List<RgbDevice>
            {
                new() { Backend = DeviceBackend.OpenRgb, Name = "Razer Cynosa Chroma", Location = @"HID: \\?\HID#VID_1532&PID_022A&MI_02#8&1#x", ColorCount = 132 },
                new() { Backend = DeviceBackend.OpenRgb, Name = "Corsair Lighting Node Core", Location = @"HID: \\?\HID#VID_1B1C&PID_0C1A#8&1#x", ColorCount = 0 },
                new() { Backend = DeviceBackend.Icue, BackendId = "a", Name = "K65 PLUS WIRELESS", ColorCount = 90 },
                new() { Backend = DeviceBackend.Icue, BackendId = "b", Name = "Lighting Node CORE", ColorCount = 204 },
            };
            var cov = Coverage.Build(usbList, srcDevices, krakenConnected: true).ToDictionary(c => c.Usb.Id);
            var K = CoverageKind.Controlled;
            Check(cov["1532:022A"] is { Kind: var k1, Source: "OpenRGB" } && k1 == K, "Kapsam: Cynosa → OpenRGB");
            Check(cov["1B1C:2B07"].Source == "iCUE" && cov["1B1C:0C1A"].Source == "iCUE" && cov["1B1C:0C1A"].Kind == K,
                "Kapsam: K65 alıcısı ve 0 LED'li OpenRGB kopyası olan Lighting Node → iCUE");
            Check(cov["1532:053A"].Kind == CoverageKind.NoLighting && cov["046D:C548"].Kind == CoverageKind.NoLighting,
                "Kapsam: Barracuda kulaklık ve Logitech alıcı 'ışık yok' (tanınmıyor değil)");
            Check(cov["1E71:300E"].Kind == CoverageKind.Managed, "Kapsam: Kraken → Kraken eklentisi");
            Check(cov["ABCD:0001"].Kind == CoverageKind.Unsupported && cov["ABCD:0001"].Source == "Dinamik Aydınlatma",
                "Kapsam: bilinmeyen markanın LampArray cihazı görünüyor, neden sürülemediği söyleniyor");
            Check(cov["1038:1234"].Kind == CoverageKind.Unsupported, "Kapsam: hiçbir kaynağın tanımadığı cihaz 'tanınmıyor'");

            var receiver = U("1B1C", "2B07", "Corsair", "K65 PLUS Wireless Receiver");
            var cable = U("1B1C", "2B11", "Corsair", "K65 PLUS WIRELESS");
            var kb = RaytopusStudio.Core.Native.CorsairKeyboardModel.Find(0x2B11)!.Describe(@"\\?\hid#vid_1b1c&pid_2b11&mi_01#9&1&0&0000#{x}", iso: true);
            var wired = Coverage.Build(new[] { receiver, cable }, new[] { kb }, false);
            var air = Coverage.Build(new[] { receiver }, Array.Empty<RgbDevice>(), false);
            Check(wired[1] is { Kind: CoverageKind.Controlled, Source: Coverage.Direct } && wired[0] is { Kind: CoverageKind.NoLighting } && wired[0].Detail.Contains("kabloyla bağlı"),
                "Kapsam: kablolu K65 doğrudan sürülüyor, boşta kalan alıcısı sorun sayılmıyor");
            Check(air[0] is { Kind: CoverageKind.Unsupported } && air[0].Detail.Contains("USB kablosunu takınca"), "Kapsam: K65 kablosuzken ışığın nasıl geleceği söyleniyor");
            Check(DeviceRules.Decide(kb, ControlOverride.Auto, false, new HashSet<string>()) is { Kind: ControlKind.Live, Fps: 30 } live && live.Reason.Contains("ses düğmesini"),
                "Kural: kablolu K65 canlı sürülüyor, ses düğmesini Raytopus'un çalıştırdığı yazıyor");
            Check(DeviceRules.Decide(kb, ControlOverride.Auto, false, new HashSet<string> { "iCUE" }).Kind == ControlKind.Paused, "Kural: iCUE açıkken klavyeye doğrudan yazılmıyor");

            Check(UsbScanner.IsCandidate("ABCD", true) && !UsbScanner.IsCandidate("ABCD", false) &&
                  UsbScanner.IsCandidate("31E3", false) && UsbScanner.IsCandidate("ABCD", false, DeviceType.Mouse) &&
                  UsbScanner.IsLampArrayHardwareId(new[] { "HID_DEVICE_SYSTEM_LIGHTING", "HID_DEVICE_UP:0059_U:0001" }),
                "USB: LampArray bildiren her marka, bilinen RGB üreticileri ve markası bilinmeyen klavye / fareler taranıyor");

            // fare klavye arayüzü de bildiriyor, klavye fare arayüzü de
            (string, string[]) H(string interfaceId, string usage) => (@"HID\VID_1532&PID_0099&" + interfaceId + @"\9&1&0&0000", new[] { "HID_DEVICE", "HID_DEVICE_UP:" + usage });
            Check(UsbScanner.KindOf(new[] { H("MI_01&Col01", "0001_U:0006"), H("MI_00", "0001_U:0002"), H("MI_02", "FF00_U:0001") }) == DeviceType.Mouse &&
                  UsbScanner.KindOf(new[] { H("MI_01&Col02", "0001_U:0002"), H("MI_00", "0001_U:0006") }) == DeviceType.Keyboard &&
                  UsbScanner.KindOf(new[] { H("MI_03", "000C_U:0001"), H("MI_03&Col02", "000B_U:0005") }) == DeviceType.Headset &&
                  UsbScanner.KindOf(new[] { H("MI_00", "FF72_U:00A1") }) == null, "USB: markası bilinmeyen cihazın türü en küçük numaralı arayüzünden anlaşılıyor");
            foreach (var u in UsbScanner.Scan()) Console.WriteLine($"  Bu makinede: {u.Vendor} {u.Id} {u.Product} · {u.Kind?.ToString() ?? "tür bildirmiyor"}");
        }

        {
            var orgb = new HashSet<string> { "1532:0099", "1B1C:0C1A" };
            var N = DeviceManager.NeedsOpenRgbRescan;
            Check(!N(new[] { "1B1C:2B11" }, Array.Empty<string>(), orgb, true) && !N(Array.Empty<string>(), new[] { "1B1C:2B11" }, orgb, true),
                "USB: iCUE'nun yönettiği Corsair alıcısı kopup gelince OpenRGB taranmıyor (ışıklar kesilmiyor)");
            Check(N(new[] { "1532:0100" }, Array.Empty<string>(), orgb, true), "USB: yeni Razer cihazı takılınca OpenRGB taranıyor");
            Check(N(Array.Empty<string>(), new[] { "1532:0099" }, orgb, true), "USB: OpenRGB'deki cihaz çıkarılınca OpenRGB taranıyor");
            Check(N(new[] { "1B1C:2B11" }, Array.Empty<string>(), orgb, false), "USB: iCUE kapalıyken yeni Corsair cihazı için OpenRGB taranıyor");
        }

        {
            var R = ChromaBackend.ShouldReinit;
            Check(!R(TimeSpan.FromSeconds(2), TimeSpan.MaxValue) && R(TimeSpan.FromSeconds(6), TimeSpan.MaxValue) && !R(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(3)),
                "Chroma: 5 sn kesintisiz hata → oturum yeniden açılır, en fazla 10 sn'de bir");
        }
    }
}
