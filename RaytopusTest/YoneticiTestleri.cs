using System.Windows.Threading;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Native;

// her senaryonun kendi yöneticisi var, hepsi aynı anda koşar
static class YoneticiTestleri
{
    public static Task Run(Action<bool, string> Check) =>
        RunScenes(Check, TakCikar, Ariza, Acilamayan, UreticiProgrami, UykuKilit, KacanKilit, KacanUyanma, Kimlik, HataliArayuz, Cikis, KorumaliAcilis);

    public static async Task RunScenes(Action<bool, string> Check, params Func<Dispatcher, Action<bool, string>, Task>[] scenes)
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() => { ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); }) { IsBackground = true, Name = "Sahte arayüz" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var ui = await ready.Task;

        var all = scenes.Select(s => ui.InvokeAsync(() => Guarded(s, ui, Check)).Task.Unwrap()).ToList();
        await Task.WhenAll(all);
        ui.InvokeShutdown();
        thread.Join(2000);
    }

    static async Task Guarded(Func<Dispatcher, Action<bool, string>, Task> scene, Dispatcher ui, Action<bool, string> check)
    {
        try { await scene(ui, check); }
        catch (Exception ex) { check(false, $"Yönetici · {scene.Method.Name}: {ex}"); }
    }

    // ışık döngüsü yerine sürekli kare veren bir iş parçacığı
    internal sealed class Sahne : IDisposable
    {
        public readonly DeviceManager M;
        public volatile IReadOnlySet<string> Apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public volatile NativeCandidate[] Plugged;
        public volatile Dictionary<string, string> Failed = new();
        public volatile UsbDeviceInfo[] Usb = Array.Empty<UsbDeviceInfo>();
        public volatile InternalPart[] Parts = Array.Empty<InternalPart>();
        public volatile object Locked = false;
        public long IdleMs;
        public int Scans, Changes, Invalidations;
        public int OpenScans;
        long _color = 0x0A0B0C;
        volatile bool _stop;
        readonly Thread _pump;

        public Rgb Color
        {
            get { long c = Interlocked.Read(ref _color); return new Rgb((byte)(c >> 16), (byte)(c >> 8), (byte)c); }
            set => Interlocked.Exchange(ref _color, value.R << 16 | value.G << 8 | value.B);
        }

        public Sahne(Dispatcher ui, params NativeCandidate[] plugged) : this(ui, new OpenRgbEngine { Mode = EngineMode.Off }, plugged) { }

        public Sahne(Dispatcher ui, OpenRgbEngine engine, params NativeCandidate[] plugged)
        {
            Plugged = plugged;
            M = new DeviceManager(ui)
            {
                Engine = engine, Port = 1,
                ScanHardware = open =>
                {
                    Interlocked.Increment(ref Scans);
                    if (open) Interlocked.Increment(ref OpenScans);
                    var p = Plugged;
                    return new HardwareScan(p.Select(c => new UsbDeviceInfo("1532", Vid(c.Path), "Sahte", c.Path, c.Path)).Concat(Usb).ToList(), open ? new NativeScan(p, Failed) : NativeScan.Empty) { Parts = Parts };
                },
                ReadProcesses = () => Apps,
                IsSessionLocked = () => (bool)Locked,
                UserIdleMs = () => Interlocked.Read(ref IdleMs),
            };
            M.DevicesChanged += () => { Changes++; Decide(); };
            M.TargetsInvalidated += () => { Invalidations++; Decide(); };
            M.AppsChanged += Decide;
            _pump = new Thread(() =>
            {
                while (!_stop)
                {
                    foreach (var d in M.Devices) M.Submit(d, Enumerable.Repeat(Color, d.ColorCount).ToArray());
                    Thread.Sleep(20);
                }
            }) { IsBackground = true };
            _pump.Start();
        }

        static string Vid(string path) { int i = path.IndexOf("pid_", StringComparison.Ordinal); return i < 0 ? "0000" : path.Substring(i + 4, 4).ToUpperInvariant(); }

        public void Decide() => M.SetTargets(M.Devices.Select(d => (d, DeviceRules.Decide(d, ControlOverride.Auto, false, M.RunningApps))));

        public void Plug(params NativeCandidate[] now)
        {
            Plugged = now;
            M.NotifyHardwareChanged();
        }

        public void Dispose()
        {
            _stop = true;
            _pump.Join(500);
            M.Dispose();
        }
    }

    static SahteCihaz Cihaz(string pid, int leds = 6) => new($@"\\?\hid#vid_1532&pid_{pid}&mi_03#9&1&0&0000#{{x}}", leds);
    static bool Shows(SahteCihaz c, Rgb color) => c.Shown is { } f && f[0] == color;

    static async Task TakCikar(Dispatcher ui, Action<bool, string> Check)
    {
        SahteCihaz a = Cihaz("0001"), b = Cihaz("0002", 9);
        using var s = new Sahne(ui, a.Candidate("A"));
        s.M.Start(autoConnect: true);
        Check(s.M is { Devices.Count: 0, Status: "Cihazlar aranıyor…" }, "Yönetici: açılışta aradığını söylüyor, arayüzü bekletmiyor");
        Check(await Bekle.UntilAsync(() => Shows(a, s.Color), 4000), "Yönetici: takılı cihaz bulunup kendiliğinden sürülüyor");
        Check(s.M is { Level: StatusLevel.Ok, Status: "1 cihaz" }, "Yönetici: OpenRGB ve iCUE kapalıyken durum sorunsuz görünüyor");
        string key = s.M.Devices[0].Key;

        s.Plug(a.Candidate("A"), b.Candidate("B"));
        Check(await Bekle.UntilAsync(() => Shows(b, s.Color), 4000) && a.Opens == 1, "Yönetici: yeni takılan cihaz birkaç saniyede sürülüyor, ötekinin ışığı kesilmiyor");

        a.Unplugged = true;
        s.Plug(b.Candidate("B"));
        Check(await Bekle.UntilAsync(() => s.M.Devices.Count == 1, 4000), "Yönetici: çıkarılan cihaz listeden düşüyor");
        a.Unplugged = false;
        a.Clear();
        s.Plug(b.Candidate("B"), a.Candidate("A"));
        Check(await Bekle.UntilAsync(() => Shows(a, s.Color), 4000) && s.M.Devices.Any(d => d.Key == key), "Yönetici: geri takılan cihaz aynı kimlikle ve ışığıyla dönüyor");

        int scans = Volatile.Read(ref s.Scans);
        for (int i = 0; i < 40; i++) { s.M.NotifyHardwareChanged(); await Task.Delay(10); }
        await Task.Delay(1900);
        Check(Volatile.Read(ref s.Scans) - scans <= 2, $"Yönetici: art arda 40 donanım bildirimi {Volatile.Read(ref s.Scans) - scans} taramaya iniyor");
    }

    static async Task Ariza(Dispatcher ui, Action<bool, string> Check)
    {
        var a = Cihaz("0011");
        using var s = new Sahne(ui, a.Candidate("A"));
        s.M.Start(true);
        await Bekle.UntilAsync(() => Shows(a, s.Color), 4000);
        a.Unplugged = true;
        s.Color = new Rgb(50, 0, 0);
        Check(await Bekle.UntilAsync(() => s.M.Devices[0].Fault != null, 4000) && s.M is { Level: StatusLevel.Warn } && s.M.Status.Contains("yanıt vermiyor"), "Yönetici: cevap vermeyen cihaz durumda görünüyor");
        var dec = DeviceRules.Decide(s.M.Devices[0], ControlOverride.Auto, false, s.M.RunningApps);
        Check(dec is { Faulted: true, Kind: ControlKind.Live }, "Yönetici: arızalı cihaz için deneme sürüyor");
        a.Unplugged = false;
        Check(await Bekle.UntilAsync(() => s.M.Devices[0].Fault == null && Shows(a, s.Color), 8000) && s.M.Level == StatusLevel.Ok, "Yönetici: cihaz düzelince uyarı kendiliğinden kalkıyor");

        string Reason() => DeviceRules.Decide(s.M.Devices[0], ControlOverride.Auto, false, s.M.RunningApps).Reason;
        a.Notice = "Ürünün parlaklığı kapalı.";
        s.Color = new Rgb(0, 60, 0);
        Check(await Bekle.UntilAsync(() => s.M.Devices[0].Notice != null, 2000) && Reason().StartsWith("Ürünün parlaklığı kapalı.") && s.M.Level == StatusLevel.Ok, "Yönetici: sürücünün uyarısı cihazın açıklamasında görünüyor, arıza sayılmıyor");
        a.Notice = null;
        s.Color = new Rgb(0, 0, 60);
        Check(await Bekle.UntilAsync(() => s.M.Devices[0].Notice == null, 2000) && !Reason().Contains("kapalı"), "Yönetici: uyarının nedeni geçince açıklama eskisine dönüyor");
    }

    static async Task KorumaliAcilis(Dispatcher ui, Action<bool, string> Check)
    {
        var a = Cihaz("0071");
        using var s = new Sahne(ui, a.Candidate("A")) { Parts = new[] { new InternalPart(DeviceType.Gpu, "Örnek kart", "ekran kartı", "OpenRGB") } };
        s.M.Held = true;
        s.M.Start(autoConnect: true);
        await Bekle.UntilAsync(() => s.M.HasScanned, 3000);
        s.M.NotifyHardwareChanged();
        s.M.Suspend(PauseReason.Sleep, dark: true);
        s.M.Resume(PauseReason.Sleep);
        s.M.SetEngineMode(EngineMode.On);
        await Task.Delay(4500); // takma bildirimi, uyanma ve denetim turu geçsin
        Check(s.M is { Status: "Korumalı açılış", Level: StatusLevel.Warn, Devices.Count: 0 } && s.M.UsbDevices.Count == 1 && s.OpenScans == 0 && a.Opens == 0,
            "Yönetici: korumalı açılışta takılı ürünler listeleniyor ama hiçbirine bağlanılmıyor (takma, uyku ve OpenRGB ayarı da bağlatmıyor)");
        Check(s.M.WhyDark(s.Parts[0]).Contains("Korumalı açılış"), "Yönetici: korumalı açılışta neden bağlanılmadığı söyleniyor");
        s.M.SetEngineMode(EngineMode.Off);
        await s.M.RescanAsync();
        Check(!s.M.Held && await Bekle.UntilAsync(() => Shows(a, s.Color), 4000) && s.M is { Status: "1 cihaz", Level: StatusLevel.Ok }, "Yönetici: kullanıcı isteyince cihazlar bulunup sürülüyor");
    }

    static async Task Acilamayan(Dispatcher ui, Action<bool, string> Check)
    {
        var a = Cihaz("0021");
        using var s = new Sahne(ui) { Failed = new() { ["0B05:1939"] = "başka program tutuyor" } };
        s.M.Start(true);
        await Bekle.UntilAsync(() => s.M.HasScanned, 3000);
        Check(s.M.DirectErrors.ContainsKey("0B05:1939") && s.M.Status == "Cihaz bulunamadı", "Yönetici: açılamayan cihazın nedeni biliniyor");
        s.Failed = new();
        s.Plugged = new[] { a.Candidate("A") };
        // Windows'tan bildirim gelmese de yeniden denenir
        Check(await Bekle.UntilAsync(() => Shows(a, s.Color), 9000) && s.M.DirectErrors.Count == 0, "Yönetici: açılamayan cihaz kendiliğinden yeniden deneniyor");
    }

    static async Task UreticiProgrami(Dispatcher ui, Action<bool, string> Check)
    {
        var a = Cihaz("0031");
        using var s = new Sahne(ui, a.Candidate("Razer A"));
        s.Apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "RazerAppEngine" };
        s.M.Start(true);
        await Bekle.UntilAsync(() => s.M.Devices.Count == 1, 4000);
        await Task.Delay(300);
        Check(s.M.RunningApps.Contains("Razer Synapse") && a.Opens == 0, "Yönetici: Synapse açıkken Razer cihazına bir kare bile doğrudan yazılmıyor");
        s.Apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Check(await Bekle.UntilAsync(() => Shows(a, s.Color), 6000), "Yönetici: üretici programı kapanınca cihazı kendisi sürmeye başlıyor");
        s.Apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "RazerAppEngine" };
        Check(await Bekle.UntilAsync(() => !a.IsOpen, 6000), "Yönetici: üretici programı açılınca kanalı bırakıyor");
    }

    static async Task UykuKilit(Dispatcher ui, Action<bool, string> Check)
    {
        SahteCihaz a = Cihaz("0041"), b = Cihaz("0042");
        using var s = new Sahne(ui, a.Candidate("A"), b.Candidate("B"));
        s.M.Start(true);
        await Bekle.UntilAsync(() => Shows(a, s.Color) && Shows(b, s.Color), 4000);

        s.Locked = true;
        s.M.Suspend(PauseReason.Lock, dark: true);
        Check(Shows(a, Rgb.Black) && Shows(b, Rgb.Black) && s.M.IsSuspended, "Yönetici: kilit ekranında ışıklar sönüyor");
        await Task.Delay(300);
        Check(Shows(a, Rgb.Black), "Yönetici: karartmadan sonra araya renkli kare sızmıyor");

        s.M.Suspend(PauseReason.Sleep, dark: true);
        int opens = a.Opens;
        s.M.Resume(PauseReason.Sleep);
        await Task.Delay(300);
        Check(s.M.IsSuspended && Shows(a, Rgb.Black), "Yönetici: uyanınca kilit açılana kadar karanlık kalıyor");
        s.Locked = false;
        s.M.Resume(PauseReason.Lock);
        Check(await Bekle.UntilAsync(() => Shows(a, s.Color) && Shows(b, s.Color), 2000) && a.Opens > opens && a.Overlaps == 0, "Yönetici: kilit açılınca ışıklar geri geliyor, kanallar yenileniyor");
        s.M.Resume(PauseReason.Lock);
        s.M.Resume(PauseReason.Sleep);
        Check(!s.M.IsSuspended, "Yönetici: fazladan gelen uyanma bildirimi sorun çıkarmıyor");

        s.M.Suspend(PauseReason.Lock, dark: false);
        await Task.Delay(200);
        Check(!Shows(a, Rgb.Black), "Yönetici: 'kilitte söndür' kapalıysa son renkler kalıyor");
        s.M.Resume(PauseReason.Lock);
        for (int i = 0; i < 10; i++) { s.M.Suspend(PauseReason.Lock, true); s.M.Resume(PauseReason.Lock); }
        Check(await Bekle.UntilAsync(() => Shows(a, s.Color) && Shows(b, s.Color), 2000), "Yönetici: hızlı kilitle / aç tekrarı sonunda ışıklar açık");
    }

    static async Task KacanKilit(Dispatcher ui, Action<bool, string> Check)
    {
        var a = Cihaz("0051");
        using var s = new Sahne(ui, a.Candidate("A"));
        s.M.Start(true);
        await Bekle.UntilAsync(() => Shows(a, s.Color), 4000);
        s.Locked = true;
        s.M.Suspend(PauseReason.Lock, true);
        await Task.Delay(4000);
        Check(Shows(a, Rgb.Black), "Yönetici: kilitliyken karanlık kalıyor");
        s.Locked = false; // Windows bildirim göndermedi
        Check(await Bekle.UntilAsync(() => Shows(a, s.Color), 5000), "Yönetici: 'kilit açıldı' bildirimi kaçsa da ışıklar geri geliyor");
    }

    static async Task KacanUyanma(Dispatcher ui, Action<bool, string> Check)
    {
        var a = Cihaz("0061");
        using var s = new Sahne(ui, a.Candidate("A"));
        s.M.Start(true);
        await Bekle.UntilAsync(() => Shows(a, s.Color), 4000);
        Interlocked.Exchange(ref s.IdleMs, 60_000);
        s.M.Suspend(PauseReason.Sleep, true);
        await Task.Delay(13_500);
        Check(Shows(a, Rgb.Black), "Yönetici: bilgisayara dokunulmadıkça uykuda sayılıyor");
        Interlocked.Exchange(ref s.IdleMs, 100); // kullanıcı fareyi oynattı
        Check(await Bekle.UntilAsync(() => Shows(a, s.Color), 5000), "Yönetici: 'uyandı' bildirimi kaçsa da kullanım başlayınca ışıklar geri geliyor");
    }

    static async Task Kimlik(Dispatcher ui, Action<bool, string> Check)
    {
        var a = Cihaz("0071", 10);
        using var s = new Sahne(ui, a.Candidate("A"));
        var order = new List<string>();
        var sizes = new Dictionary<string, int>();
        s.M.DevicesIdentified = l => { order.Add("kimlik"); sizes["Kanal"] = 4; };
        s.M.SavedZoneSizes = _ => { order.Add("boyut"); return sizes; };
        s.M.Start(true);
        await Bekle.UntilAsync(() => s.M.Devices.Count == 1, 4000);
        Check(order is ["kimlik", "boyut", ..] && s.M.Devices[0].ColorCount == 4, "Yönetici: eski kayıtlar, boyutlar uygulanmadan önce taşınıyor");
        await Bekle.UntilAsync(() => a.Shown?.Length == 4, 2000);
        sizes["Kanal"] = 7;
        s.M.ResizeZone(s.M.Devices[0], 0, 7);
        Check(await Bekle.UntilAsync(() => a.Shown?.Length == 7, 3000) && s.M.Devices[0].ColorCount == 7, "Yönetici: LED sayısı elle değişince hemen uygulanıyor");
    }

    static async Task HataliArayuz(Dispatcher ui, Action<bool, string> Check)
    {
        SahteCihaz a = Cihaz("0081"), b = Cihaz("0082");
        using var s = new Sahne(ui, a.Candidate("A"));
        s.M.UsbChanged += () => throw new InvalidOperationException("sahte arayüz hatası");
        s.M.StatusChanged += () => throw new InvalidOperationException("sahte arayüz hatası");
        s.M.ProcessesRead += () => throw new InvalidOperationException("sahte arayüz hatası");
        s.M.DevicesIdentified = _ => throw new InvalidOperationException("sahte kayıt hatası");
        s.M.Start(true);
        bool first = await Bekle.UntilAsync(() => Shows(a, s.Color), 4000);
        s.Plug(a.Candidate("A"), b.Candidate("B"));
        Check(first && await Bekle.UntilAsync(() => Shows(b, s.Color), 5000), "Yönetici: arayüzde hata çıksa da cihazlar algılanıp sürülmeye devam ediyor");
        var scan = s.M.ScanHardware;
        s.M.ScanHardware = _ => throw new InvalidOperationException("sahte tarama hatası");
        s.M.NotifyHardwareChanged();
        await Task.Delay(2200);
        s.M.ScanHardware = scan;
        s.Plugged = new[] { b.Candidate("B") };
        Check(await Bekle.UntilAsync(() => s.M.Devices.Count == 1, 10_000), "Yönetici: tarama bir kez hata verse de sonraki turda sürüyor");
    }

    static async Task Cikis(Dispatcher ui, Action<bool, string> Check)
    {
        SahteCihaz a = Cihaz("0091"), b = Cihaz("0092");
        using (var s = new Sahne(ui, a.Candidate("A")))
        {
            s.M.Start(true);
            await Bekle.UntilAsync(() => Shows(a, s.Color), 4000);
            s.M.Shutdown(ExitBehavior.Off);
            int n = a.SendCount;
            Check(Shows(a, Rgb.Black) && !a.IsOpen, "Yönetici: çıkışta 'kapat' seçiliyse ışıklar sönüyor");
            await Task.Delay(200);
            Check(a.SendCount == n, "Yönetici: çıkıştan sonra cihaza hiçbir şey yazılmıyor");
        }
        using (var s = new Sahne(ui, b.Candidate("B")))
        {
            s.M.Start(true);
            await Bekle.UntilAsync(() => Shows(b, s.Color), 4000);
            s.M.Shutdown(ExitBehavior.Restore);
            Check(b.Restores == 1 && !b.IsOpen, "Yönetici: çıkışta 'geri yükle' seçiliyse cihaz kendi moduna dönüyor");
        }
        var c = Cihaz("0093");
        var slow = new Sahne(ui, c.Candidate("C"));
        var inner = slow.M.ScanHardware!;
        slow.M.ScanHardware = open => { Thread.Sleep(500); return inner(open); };
        slow.M.Start(true);
        await Task.Delay(100);
        slow.M.Shutdown(ExitBehavior.Keep);
        slow.Dispose();
        await Task.Delay(700);
        Check(c.Opens == 0, "Yönetici: tarama sürerken kapatmak güvenli");
    }
}
