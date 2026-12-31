using System.IO;
using System.Text.Json;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Lighting;

static class VeriTestleri
{
    public static void Run(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "raytopus-veri-" + Guid.NewGuid().ToString("N"));
        string oldData = AppPaths.Data;
        bool oldReadOnly = AppSettings.ReadOnly;
        try
        {
            AppSettings.ReadOnly = false;
            SaveAndLoad(check, NewData(root, "kaydet"));
            ProductOptions(check, NewData(root, "urun-ayar"));
            Corrupt(check, NewData(root, "bozuk"));
            Locked(check, NewData(root, "kilitli"));
            ReadOnlyRuns(check, NewData(root, "salt-okunur"));
            NullsAndGarbage(check);
            Upgrade(check, NewData(root, "surum"));
            OldLocations(check, root);
            Renamed(check, root);
            Redirection(check, root);
            Crashes(check, root);
            UnfinishedStarts(check, root);
            UserName(check, root);
            RepeatedErrors(check, root);
            Parallel(check, NewData(root, "kosut"));
        }
        finally
        {
            AppPaths.Data = oldData;
            AppSettings.ReadOnly = oldReadOnly;
            try { Directory.Delete(root, true); } catch { }
        }
    }

    static void ProductOptions(Action<bool, string> check, string dir)
    {
        var s = Fresh("Ateş");
        s.SaveDeviceOption("logi|MX Master 4", "dpi", new[] { 1600 });
        s.SaveDeviceOption("gpu|RTX", "fan.curve", new[] { 40, 30, 85, 100 });
        s.SaveDeviceOption("gecici", "x", new[] { 1 });
        s.SaveDeviceOption("gecici", "x", null);
        s.Save();
        var back = AppSettings.Load();
        check(back.DeviceOptions.Count == 2 && back.DeviceOptions["logi|MX Master 4"]["dpi"].SequenceEqual(new[] { 1600 }) && back.DeviceOptions["gpu|RTX"]["fan.curve"].Length == 4,
            "Ayarlar: ürün ayarları dosyaya yazılıp geri okunuyor, silinen ayar kalmıyor");
    }

    static string NewData(string root, string name)
    {
        var d = Path.Combine(root, name);
        Directory.CreateDirectory(d);
        AppPaths.Data = d;
        return d;
    }

    // Load() boş klasörde gerçek AppData'daki eski ayarları alıyor
    static AppSettings Fresh(string activeProfile)
    {
        var s = new AppSettings();
        s.Normalize();
        s.EnsureProfiles();
        s.ActiveProfile = activeProfile;
        return s;
    }

    static void SaveAndLoad(Action<bool, string> check, string dir)
    {
        var s = Fresh("Ateş");
        s.Devices["Cihaz|USB 1532:022A"] = new DevicePlacement { X = 120, Y = 48, Rotation = 90 };
        s.Save();
        var back = AppSettings.Load();
        check(back.ActiveProfile == "Ateş" && back.Devices["Cihaz|USB 1532:022A"] is { X: 120, Y: 48, Rotation: 90 },
            "Ayarlar: kaydedilen her şey aynen geri okunuyor");
        check(!File.Exists(AppPaths.Settings + ".tmp"), "Ayarlar: yazma bitince geçici dosya kalmıyor");
        check(Directory.GetFiles(AppPaths.Backups, "ayarlar-*.json").Length == 1, "Ayarlar: günün ilk açılışında yedek alınıyor");

        var stamp = File.GetLastWriteTimeUtc(AppPaths.Settings);
        Thread.Sleep(30);
        back.Save();
        var afterFirst = File.GetLastWriteTimeUtc(AppPaths.Settings);
        Thread.Sleep(30);
        back.Save();
        check(File.GetLastWriteTimeUtc(AppPaths.Settings) == afterFirst && afterFirst >= stamp, "Ayarlar: değişiklik yoksa diske yazılmıyor");

        for (int i = 0; i < 15; i++) File.WriteAllText(Path.Combine(AppPaths.Backups, $"ayarlar-202601{i + 10}.json"), "{}");
        File.Delete(Path.Combine(AppPaths.Backups, $"ayarlar-{DateTime.Now:yyyyMMdd}.json"));
        AppSettings.Load();
        check(Directory.GetFiles(AppPaths.Backups, "ayarlar-*.json").Length == AppSettings.KeepBackups, $"Ayarlar: en çok {AppSettings.KeepBackups} yedek tutuluyor");
    }

    static void Corrupt(Action<bool, string> check, string dir)
    {
        var s = Fresh("Sakin Mavi");
        s.Save();
        AppSettings.Load(); // günlük yedek
        foreach (var (label, content) in new (string, byte[])[]
        {
            ("yarım kalmış", File.ReadAllBytes(AppPaths.Settings)[..200]),
            ("boş", Array.Empty<byte>()),
            ("sıfırlarla dolu (elektrik kesintisi)", new byte[4096]),
        })
        {
            File.WriteAllBytes(AppPaths.Settings, content);
            var back = AppSettings.Load();
            check(back.ActiveProfile == "Sakin Mavi", $"Ayarlar: {label} dosyada yedeğe dönülüyor");
        }
        check(Directory.GetFiles(dir, "ayarlar-bozuk-*.json").Length >= 1, "Ayarlar: bozuk dosya silinmiyor, yanına ayrıca saklanıyor");

        foreach (var b in Directory.GetFiles(AppPaths.Backups)) File.Delete(b);
        File.WriteAllText(AppPaths.Settings, "{ bozuk");
        var none = AppSettings.Load();
        check(none.Profiles.Count > 0 && none.Active != null, "Ayarlar: yedek de yoksa varsayılanlarla açılıyor");
    }

    static void Locked(Action<bool, string> check, string dir)
    {
        var s = Fresh("Tarayıcı");
        s.Save();
        string before = File.ReadAllText(AppPaths.Settings);
        AppSettings loaded;
        using (new FileStream(AppPaths.Settings, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            loaded = AppSettings.Load();
            loaded.ActiveProfile = "Gökkuşağı";
            loaded.Save();
        }
        check(File.ReadAllText(AppPaths.Settings) == before, "Ayarlar: dosya başka programca kilitliyken sağlam ayarların üzerine yazılmıyor");
        loaded.Save();
        var kept = Directory.GetFiles(dir, "ayarlar-bozuk-*.json");
        check(kept.Length == 1 && File.ReadAllText(kept[0]) == before && File.ReadAllText(AppPaths.Settings) != before,
            "Ayarlar: kilit kalkınca önce eskisi saklanıyor, sonra yazılıyor");
    }

    static void ReadOnlyRuns(Action<bool, string> check, string dir)
    {
        Fresh("Ateş").Save();
        string before = File.ReadAllText(AppPaths.Settings);
        AppSettings.ReadOnly = true;
        var s = AppSettings.Load();
        s.ActiveProfile = "Gökkuşağı";
        s.Save();
        AppSettings.ReadOnly = false;
        check(File.ReadAllText(AppPaths.Settings) == before && !Directory.Exists(AppPaths.Backups),
            "Ayarlar: ekran görüntüsü / demo çalıştırması kullanıcının ayarlarını değiştirmiyor");
    }

    static void NullsAndGarbage(Action<bool, string> check)
    {
        const string json = """
        {
          "Host": null, "Profiles": [ null, { "Name": null }, { "Name": "Bozuk", "Brightness": 7,
             "Layers": [ null, { "EffectId": null, "Stops": [ null, { "Pos": 0.5, "Color": null } ], "Targets": null, "Paint": null,
                                 "Params": null, "StartKeys": null, "Speed": 99, "Opacity": -4, "Blend": "GelecekSürümünModu", "Start": 42 } ],
             "Groups": null, "LinkedApps": [ null, " " ] } ],
          "ActiveProfile": "Olmayan", "OnExit": "Bilinmeyen",
          "Devices": { "a": null, "b": { "X": -50, "Y": 1e9, "Rotation": 97, "Override": null } },
          "ZoneSizes": { "a": null }, "CustomLayouts": { "a": null, "b": [1, 2, 3], "c": [1, 2] }, "ZoneFans": null
        }
        """;
        AppSettings? s = null;
        string? error = null;
        try { s = AppSettings.Parse(json); s!.Normalize(); s.EnsureProfiles(); }
        catch (Exception ex) { error = ex.Message; }
        var l = s?.Profiles.FirstOrDefault()?.Layers.FirstOrDefault();
        check(error == null && s!.Profiles.Count == 1 && s.ActiveProfile == "Bozuk" && l != null && l.EffectId == "rainbow-wave" && l.Stops.Count == 0 &&
              l.Speed == 3 && l.Opacity == 0 && l.Blend == BlendMode.Normal && l.Start == PlaybackStart.Always && s.Profiles[0].Brightness == 1,
            "Ayarlar: eksik, sınır dışı ve tanınmayan değerler düzeltiliyor, dosyanın geri kalanı korunuyor" + (error != null ? $" ({error})" : ""));
        check(s != null && s.Devices.Count == 1 && s.Devices["b"] is { X: 0, Y: 50000, Rotation: 90, Override: "Auto" } &&
              s.ZoneSizes.Count == 0 && s.CustomLayouts.Count == 1 && s.OnExit == ExitBehavior.Restore,
            "Ayarlar: bozuk cihaz kayıtları ayıklanıyor");
        string? engineError = null;
        try
        {
            var surface = new LedSurface { Key = "b", Ordinal = 0, Xs = new double[] { 0, 10 }, Ys = new double[] { 0, 0 }, Frame = new Rgb[2] };
            var e = new LightingEngine();
            e.Load(s!.Active, 0, crossfade: false);
            for (int i = 0; i < 5; i++) e.Render(i * .1, new[] { surface });
        }
        catch (Exception ex) { engineError = ex.Message; }
        check(engineError == null, "Ayarlar: düzeltilen profil ışık motorunu düşürmüyor" + (engineError != null ? $" ({engineError})" : ""));
    }

    // eski sürümde 0 LED kanalın bilinmediği anlamına geliyordu
    static void Upgrade(Action<bool, string> check, string dir)
    {
        File.WriteAllText(AppPaths.Settings, """
        { "ActiveProfile": "Benim", "Profiles": [ { "Name": "Benim", "Layers": [ { "EffectId": "static" } ] } ],
          "Devices": { "kart": { "X": 16, "Y": 1112 } }, "ZoneFans": { "node": { "Kanal 1": 2 } },
          "ZoneSizes": { "node": { "Kanal 1": 0, "Kanal 2": 0 }, "asus": { "Kanal 1": 8, "Kanal 2": 0 } }, "CustomLayouts": { "fare": [1, 2, 3, 4] } }
        """);
        var s = AppSettings.Load();
        check(s.Version == AppSettings.CurrentVersion && !s.ZoneSizes.ContainsKey("node") && s.ZoneSizes["asus"] is { Count: 1 } z && z["Kanal 1"] == 8 && s.CustomLayouts.Count == 0 &&
              s.OldLayouts?["fare"].Length == 4 && s.Devices["kart"].Y == 1112 && s.ZoneFans["node"]["Kanal 1"] == 2 && s.ActiveProfile == "Benim",
            "Ayarlar: eski sürümün dosyası yükseltiliyor (yerleşim, profil ve LED sayıları korunuyor, eski LED yerleri kenara konuyor)");
        s.CustomLayouts["fare"] = new double[] { 5, 6, 7, 8 };
        s.ZoneSizes["asus"]["Kanal 2"] = 0;
        s.Save();
        var again = AppSettings.Load();
        check(again.CustomLayouts["fare"][0] == 5 && again.OldLayouts?["fare"][0] == 1 && again.ZoneSizes["asus"].ContainsKey("Kanal 2"), "Ayarlar: yükseltme bir kez yapılıyor, sonraki değişikliklere dokunmuyor");
    }

    static void OldLocations(Action<bool, string> check, string root)
    {
        // gerçek konumda eski, paketin özel klasöründe yeni dosya
        string roaming = Path.Combine(root, "sahte", "Roaming"), local = Path.Combine(root, "sahte", "Local");
        string real = Path.Combine(roaming, "PrizmaStudio", "ayarlar.json");
        string pkg = Path.Combine(local, "Packages", "Ornek_abc", "LocalCache", "Roaming", "PrizmaStudio", "ayarlar.json");
        foreach (var f in new[] { real, pkg }) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, "{}"); }
        File.SetLastWriteTimeUtc(real, DateTime.UtcNow.AddDays(-5));
        File.SetLastWriteTimeUtc(pkg, DateTime.UtcNow.AddDays(-1));
        var found = AppPaths.OldSettingsFiles(roaming, local);
        check(found.Count == 2 && found[0] == pkg && found[1] == real, "Ayarlar: eski konumlar (gerçek ve paketli AppData) bulunuyor, en yenisi önce");
        check(AppPaths.OldSettingsFiles(Path.Combine(root, "yok"), Path.Combine(root, "yok2")).Count == 0, "Ayarlar: eski konum yoksa hata vermiyor");
    }

    // 1.0.1'e kadar veri klasörü .prizma'ydı
    static void Renamed(Action<bool, string> check, string root)
    {
        string Home(string name, params string[] folders)
        {
            var home = Path.Combine(root, "ad", name);
            Directory.CreateDirectory(home);
            foreach (var f in folders)
            {
                Directory.CreateDirectory(Path.Combine(home, f, "logs"));
                File.WriteAllText(Path.Combine(home, f, "sogutma.json"), f);
            }
            return home;
        }
        bool Uses(string home, string folder, string ledger) => AppPaths.DataIn(home) == Path.Combine(home, folder) && File.ReadAllText(Path.Combine(home, folder, "sogutma.json")) == ledger;

        string plain = Home("eski", ".prizma");
        bool before = Uses(plain, ".prizma", ".prizma"), moved = AppPaths.MoveOldData(plain);
        check(before && moved && Uses(plain, ".raytopus", ".prizma") && !Directory.Exists(Path.Combine(plain, ".prizma")) && !AppPaths.MoveOldData(plain),
            "Yeni ad: eski veri klasörü bir kez taşınıyor, içindekiler değişmiyor");

        string busy = Home("acik", ".prizma");
        bool stayed;
        using (new FileStream(Path.Combine(busy, ".prizma", "sogutma.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            stayed = !AppPaths.MoveOldData(busy, attempts: 2) && AppPaths.DataIn(busy) == Path.Combine(busy, ".prizma") && !Directory.Exists(Path.Combine(busy, ".raytopus"));
        check(stayed && AppPaths.MoveOldData(busy) && Uses(busy, ".raytopus", ".prizma"), "Yeni ad: klasör o an taşınamıyorsa eskisi kullanılıyor, sonraki açılışta taşınıyor");

        string both = Home("ikisi", ".prizma", ".raytopus");
        check(!AppPaths.MoveOldData(both) && Uses(both, ".raytopus", ".raytopus") && File.ReadAllText(Path.Combine(both, ".prizma", "sogutma.json")) == ".prizma",
            "Yeni ad: iki klasör de varsa yenisi kullanılıyor, eskisine dokunulmuyor");
        check(AppPaths.DataFolders(both).All(Directory.Exists), "Yeni ad: kaldırırken soğutmanın eski değerleri iki klasörde de aranıyor");

        string none = Home("yeni");
        check(!AppPaths.MoveOldData(none) && AppPaths.DataIn(none) == Path.Combine(none, ".raytopus") && Directory.GetFileSystemEntries(none).Length == 0, "Yeni ad: ilk kurulumda taşınacak bir şey yok");
    }

    static void Redirection(Action<bool, string> check, string root)
    {
        check(AppPaths.IsPackagePath(@"\\?\C:\Users\x\AppData\Local\Packages\Ornek_abc\LocalCache\Roaming\RaytopusStudio\a.tmp") &&
              !AppPaths.IsPackagePath(@"\\?\C:\Users\x\AppData\Roaming\RaytopusStudio\a.tmp"), "Yönlendirme: paket klasörü yolu tanınıyor");
        check(!AppPaths.DetectRedirected(root), "Yönlendirme: normal klasörde yönlendirme görünmüyor");
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        check(!AppPaths.DetectRedirected(home), "Yönlendirme: kullanıcı klasörünün kökü yönlendirilmiyor (.raytopus her başlatmada aynı yerde)");
        Console.WriteLine($"  Bu süreç paketli bir programın içinden mi: {AppPaths.IsVirtualized}");
    }

    static void Crashes(Action<bool, string> check, string root)
    {
        string f = Path.Combine(root, "cokme", "cokmeler.txt");
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        bool a = CrashGuard.Allow(f, t), b = CrashGuard.Allow(f, t.AddSeconds(20)), c = CrashGuard.Allow(f, t.AddSeconds(40)), d = CrashGuard.Allow(f, t.AddSeconds(60));
        bool later = CrashGuard.Allow(f, t.AddMinutes(30));
        check(a && b && c && !d && later, $"Çökme: 10 dakikada en çok {CrashGuard.MaxRestarts} kez yeniden başlatılıyor, süre geçince sayaç sıfırlanıyor");
        File.WriteAllText(f, "çöp\nveri\n");
        check(CrashGuard.Allow(f, t), "Çökme: sayaç dosyası bozuksa da çalışıyor");
    }

    // her StartGuard bir açılış; Finish çağrılmayan, donan açılış
    static void UnfinishedStarts(Action<bool, string> check, string root)
    {
        string f = Path.Combine(root, "acilis", "acilis.txt");
        long ms = 0;
        StartGuard Start(string version = "1") => new(f, version, () => ms);
        void Settle(StartGuard g) { ms += (long)StartGuard.SettleAfter.TotalMilliseconds; g.Tick(scanned: true); }

        var normal = Start();
        bool ok = normal.Begin() && File.Exists(f);
        ms += (long)StartGuard.SettleAfter.TotalMilliseconds - 1;
        normal.Tick(scanned: true);
        bool early = File.Exists(f);
        ms += 1;
        normal.Tick(scanned: false);
        bool unscanned = File.Exists(f);
        normal.Tick(scanned: true);
        check(ok && early && unscanned && !File.Exists(f), "Korumalı açılış: iz, donanıma dokunmadan önce konuyor; tarama bitip 2 dakika geçince siliniyor");

        var closed = Start();
        closed.Begin();
        closed.Finish();
        check(!File.Exists(f), "Korumalı açılış: hemen düzgün kapatılan Raytopus yarım açılış sayılmıyor");

        bool first = Start().Begin(), second = Start().Begin();
        var third = Start();
        bool held = !third.Begin();
        check(first && second && held && third.Unfinished == 2, "Korumalı açılış: iki açılış üst üste yarım kalınca üçüncüsü donanıma dokunmuyor");
        Settle(third);
        third.Finish();
        check(!Start().Begin(), "Korumalı açılış: cihazlara bağlanılmadan kapatılınca sonraki açılış da korumalı");

        var retry = Start();
        retry.Begin();
        retry.Retry();
        var again = Start();
        check(!again.Begin() && again.Unfinished == 3, "Korumalı açılış: yeniden deneme de donarsa bir sonraki açılış yine korumalı");
        again.Retry();
        Settle(again);
        check(!File.Exists(f) && Start().Begin(), "Korumalı açılış: yeniden deneme sorunsuz geçince her şey eskisine dönüyor");

        Start().Begin();
        check(!Start().Begin() && Start("2").Begin(), "Korumalı açılış: yeni sürüm kurulunca sayım baştan başlıyor");

        bool garbage = true;
        foreach (var text in new[] { "", "çöp", "1", "1 x", "1 -5", "1 2 3", "1 99999999999999" })
        {
            File.WriteAllText(f, text);
            garbage &= Start().Begin();
        }
        check(garbage, "Korumalı açılış: iz dosyası bozuksa Raytopus normal açılıyor");

        File.Delete(f);
        var locked = Start();
        locked.Begin();
        using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None)) Settle(locked);
        bool stays = File.Exists(f);
        locked.Tick(scanned: true);
        check(stays && !File.Exists(f), "Korumalı açılış: dosya o an kilitliyse silme sonra yeniden deneniyor");
        var nowhere = new StartGuard(Path.Combine(root, "acilis", "olmaz<>|", "a.txt"), "1", () => ms);
        check(nowhere.Begin(), "Korumalı açılış: iz yazılamıyorsa Raytopus yine de açılıyor");
        nowhere.Finish();
    }

    // günlükte kullanıcı adı olmamalı
    static void UserName(Action<bool, string> check, string root)
    {
        string home = Path.Combine(root, "Uzun Kullanıcı Adı");
        Directory.CreateDirectory(home);
        var forms = AppPaths.Spellings(home);
        string Hide(string s) => AppPaths.HideUser(s, forms);
        check(Hide($@"açılamadı: '{home}\.raytopus\a.json'") == @"açılamadı: '%USERPROFILE%\.raytopus\a.json'" &&
              Hide(home.ToUpperInvariant() + "/x") == "%USERPROFILE%/x" &&
              Hide(home.Replace('\\', '/') + "/b.txt") == "%USERPROFILE%/b.txt" &&
              Hide(home.Replace(@"\", @"\\") + @"\\c") == @"%USERPROFILE%\\c", "Günlük: kullanıcı klasörü her yazılışıyla gizleniyor");
        check(forms.All(x => Hide(x) == "%USERPROFILE%") && AppPaths.Spellings(@"C:\").Length == 0, $"Günlük: kısa (8.3) yol da gizleniyor, sürücü kökü yolları bozmuyor ({forms.Length} yazılış)");

        var old = Log.Folder;
        try
        {
            Log.Folder = Path.Combine(root, "adsiz");
            string mine = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Log.Info("Test", $@"başladı · {mine}\Desktop\Raytopus.exe");
            Log.Error("Test", "okunamadı", new IOException($"Could not find file '{mine}\\x.json'"));
            string text = File.ReadAllText(Log.TodayPath);
            check(!text.Contains(mine, StringComparison.OrdinalIgnoreCase) && text.Contains(@"%USERPROFILE%\Desktop\Raytopus.exe") && text.Contains(@"%USERPROFILE%\x.json"),
                "Günlük: bilgi ve hata satırlarında kullanıcı adı geçmiyor");
        }
        finally { Log.Folder = old; }

        // derlenen dosyada bu bilgisayarın yolu kalmamalı
        var dll = File.ReadAllBytes(typeof(StartGuard).Assembly.Location);
        string name = Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        bool Has(System.Text.Encoding e) => dll.AsSpan().IndexOf(e.GetBytes($@"\{name}\")) >= 0;
        check(!Has(System.Text.Encoding.UTF8) && !Has(System.Text.Encoding.Unicode), "Derleme: RaytopusStudio.dll içinde kullanıcı klasörünün yolu yok");
    }

    static void RepeatedErrors(Action<bool, string> check, string root)
    {
        var old = Log.Folder;
        try
        {
            Log.Folder = Path.Combine(root, "gunluk");
            int before = Log.ErrorCount;
            for (int i = 0; i < 1000; i++) Log.Error("Test", "aynı hata", new IOException("cihaz yok"));
            Log.Error("Test", "başka hata");
            var lines = File.ReadAllLines(Log.TodayPath);
            check(lines.Count(l => l.Contains("aynı hata")) == 1 && lines.Any(l => l.Contains("başka hata")) && Log.ErrorCount - before == 1001,
                "Günlük: saniyede yüzlerce kez tekrarlanan hata günlüğü doldurmuyor ama sayılıyor");
        }
        finally { Log.Folder = old; }
    }

    static void Parallel(Action<bool, string> check, string dir)
    {
        // dışarıdan okuyan yarım dosya görmemeli
        var s = Fresh("Ateş");
        s.Save();
        int bad = 0, reads = 0;
        using var stop = new CancellationTokenSource();
        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
                try
                {
                    using var fs = new FileStream(AppPaths.Settings, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var sr = new StreamReader(fs);
                    var json = sr.ReadToEnd();
                    Interlocked.Increment(ref reads);
                    if (JsonSerializer.Deserialize<AppSettings>(json, AppSettings.JsonOptions) == null) bad++;
                }
                catch (JsonException) { bad++; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        });
        // yeterince okuma yapılana kadar kaydedilir
        int saves = 0;
        for (var w = System.Diagnostics.Stopwatch.StartNew(); saves < 60 || Volatile.Read(ref reads) < 30 && w.Elapsed.TotalSeconds < 10; saves++)
        {
            s.Devices["x"] = new DevicePlacement { X = saves };
            s.Save();
        }
        stop.Cancel();
        reader.Wait();
        check(bad == 0 && reads >= 30 && AppSettings.Load().Devices["x"].X == saves - 1, $"Ayarlar: art arda {saves} kayıtta {reads} okumanın hiçbirinde yarım dosya görülmedi");
    }
}
