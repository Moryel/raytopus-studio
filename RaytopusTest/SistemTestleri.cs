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
static class SistemTestleri
{
    static void DonanKopya(Action<bool, string> Check)
    {
        string folder = Directory.CreateTempSubdirectory("raytopus-kopya").FullName, exe = Path.Combine(folder, "RaytopusDeneme.exe"), other = Path.Combine(folder, "baska", "RaytopusDeneme.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        foreach (var to in new[] { exe, other }) File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), to);
        System.Diagnostics.Process Start(string file) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, "-n 60 127.0.0.1") { CreateNoWindow = true })!;
        using var stuck = Start(exe);
        using var apart = Start(other);
        bool ended = SingleInstance.EndCopies(exe, waitMs: 200);
        Check(ended && stuck.HasExited && !apart.HasExited, "Kaldırma: kapanmayan kopya sonlandırılıyor, başka klasördekine dokunulmuyor");
        apart.Kill();
        apart.WaitForExit();
        Directory.Delete(folder, recursive: true);
        Check(SingleInstance.EndCopies(exe), "Kaldırma: açık kopya yoksa beklenmiyor");
    }

    static void TekKopya(Action<bool, string> Check)
    {
        string name = @"Local\RaytopusTest." + Guid.NewGuid().ToString("N");
        int shown = 0;
        // started: ilk kopya olabildi mi
        (Thread Thread, Func<bool> Started) Copy(bool inside, bool show = true, bool wait = false, bool obeys = true)
        {
            bool? started = null;
            using var ready = new ManualResetEventSlim();
            var quit = new ManualResetEventSlim();
            var signal = ready;
            var th = new Thread(() =>
            {
                var me = SingleInstance.Claim(() => Interlocked.Increment(ref shown), () => { if (obeys) quit.Set(); }, show, wait, inside, name, waitMs: 1500);
                started = me != null;
                signal.Set();
                if (me == null) return;
                quit.Wait(8000);
                me.Dispose();
            }) { IsBackground = true };
            th.Start();
            ready.Wait(8000);
            return (th, () => started == true);
        }

        Check(SingleInstance.QuitRunning(name), "Tek kopya: açık Raytopus yokken kapatma komutu sorunsuz");
        var a = Copy(inside: false);
        var b = Copy(inside: false);
        SpinWait.SpinUntil(() => Volatile.Read(ref shown) == 1, 2000);
        var c = Copy(inside: false, show: false);
        Thread.Sleep(50);
        Check(a.Started() && !b.Started() && !c.Started() && shown == 1, "Tek kopya: ikincisi açılmıyor, açık olanın penceresini öne getiriyor; Windows açılışındaki kopya sessizce kapanıyor");
        Check(SingleInstance.QuitRunning(name, 3000) && a.Thread.Join(1000), "Tek kopya: kapatma komutu açık olanı kapatıp bekliyor");

        var inner = Copy(inside: true);
        var inner2 = Copy(inside: true, show: false);
        var outer = Copy(inside: false);
        bool replaced = inner.Started() && !inner2.Started() && outer.Started() && inner.Thread.Join(1000);
        var late = Copy(inside: true, show: false);
        Check(replaced && !late.Started() && outer.Thread.IsAlive, "Tek kopya: kullanıcının açtığı kopya, başka programın içinden açılmış olanın yerine geçiyor; tersi olmuyor");
        SingleInstance.QuitRunning(name, 3000);
        outer.Thread.Join(1000);

        // kısayola iki kez tıklanırsa yalnızca biri geçer
        var middle = Copy(inside: true);
        shown = 0;
        var clicked = System.Diagnostics.Stopwatch.StartNew();
        var twice = Enumerable.Range(0, 2).Select(_ => Task.Run(() => Copy(inside: false))).ToArray();
        Task.WaitAll(twice);
        clicked.Stop();
        SpinWait.SpinUntil(() => Volatile.Read(ref shown) == 1, 2000);
        Check(middle.Started() && twice.Count(x => x.Result.Started()) == 1 && shown == 1 && clicked.ElapsedMilliseconds < 1200 && middle.Thread.Join(1000),
            $"Tek kopya: art arda iki kez açılınca biri yerine geçiyor, öteki beklemiyor ({clicked.ElapsedMilliseconds} ms)");
        SingleInstance.QuitRunning(name, 3000);
        foreach (var x in twice) x.Result.Thread.Join(1000);

        var dead = new Thread(() => _ = new Mutex(true, name + ".Instance", out _)) { IsBackground = true };
        dead.Start();
        dead.Join();
        var afterCrash = Copy(inside: false, show: false, wait: true);
        Check(afterCrash.Started() && SingleInstance.QuitRunning(name, 3000) && afterCrash.Thread.Join(1000), "Tek kopya: çöken kopyanın yerine yenisi geçebiliyor");

        // yönetici olarak açılmış Raytopus'un kilidi
        var closedAcl = new System.Security.AccessControl.MutexSecurity();
        closedAcl.AddAccessRule(new System.Security.AccessControl.MutexAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.MutexRights.FullControl, System.Security.AccessControl.AccessControlType.Deny));
        string locked = name + ".Kilitli";
        using (MutexAcl.Create(false, locked + ".Instance", out _, closedAcl))
        {
            bool quiet;
            try { quiet = SingleInstance.Claim(() => { }, () => { }, show: true, wait: false, inside: false, locked, 200) == null && !SingleInstance.QuitRunning(locked, 200); }
            catch (UnauthorizedAccessException) { quiet = false; }
            Check(quiet, "Tek kopya: yönetici olarak açılmış Raytopus varken ikincisi hata vermeden kapanıyor");
        }

        var stuck = Copy(inside: true, obeys: false);
        shown = 0;
        var second = Copy(inside: false);
        SpinWait.SpinUntil(() => Volatile.Read(ref shown) == 1, 2000);
        Check(stuck.Started() && !second.Started() && shown == 1 && !SingleInstance.QuitRunning(name, 200), "Tek kopya: açık olan yanıt vermiyorsa ikinci kopya açılmıyor (iki kopya aynı anda yazmaz)");
    }

    // MIT metni programın her kopyasında bulunmalı
    static void Hakkinda(Action<bool, string> Check)
    {
        string file = Path.Combine(About.Licenses, "THIRD-PARTY.txt"), text = File.Exists(file) ? File.ReadAllText(file) : "";
        Check(text.Contains("Copyright (c) 2019-2024 Razer, Inc.") && text.Contains("Permission is hereby granted, free of charge") && text.Contains("THE SOFTWARE IS PROVIDED \"AS IS\""),
            "Hakkında: Razer'ın lisans metni programın yanında");
        string gpl = Path.Combine(About.Licenses, "LICENSE.txt");
        Check(File.Exists(gpl) && File.ReadAllText(gpl).Contains("GNU GENERAL PUBLIC LICENSE") && text.Contains("GNU General Public License, version 3 or later"),
            "Hakkında: Raytopus'un kendi lisans metni programın yanında");
        string fan = Path.Combine(About.Licenses, "NvidiaFanTypes.cs");
        Check(new[] { "NVIDIA CORPORATION & AFFILIATES", "2017 arcnmx", "2020 Corsair Memory, Inc.", "NvidiaFanTypes.cs" }.All(text.Contains) && File.Exists(fan) && File.ReadAllText(fan).Contains("Mozilla Public License"),
            "Hakkında: tanımları kullanılan her projenin bildirimi ve MPL'li dosyanın kaynağı programın yanında");
        var missing = About.Thanks.Where(n => !text.Contains("\n" + n + " ")).ToList();
        Check(missing.Count == 0 && text.Contains("OpenRGB is a separate program"),
            "Hakkında: teşekkür edilen projelerin hepsi lisans dosyasında da var" + (missing.Count > 0 ? "; eksik: " + string.Join(", ", missing) : ""));
        Check(new[] { About.Releases, About.Report }.All(u => Uri.TryCreate(u, UriKind.Absolute, out var a) && a.Scheme == "https" && a.Host == "github.com"), "Hakkında: sorun bildirme ve yeni sürüm bağlantıları GitHub'a gidiyor");
        Check(Version.TryParse(About.Version, out _) && About.Copyright.Contains("Yüksel Özge"), $"Hakkında: sürüm ({About.Version}) ve telif satırı programın kendisinden okunuyor");
    }

    public static async Task Run(Action<bool, string> Check)
    {
        await Task.CompletedTask;
        Console.WriteLine("== USB taraması ==");
        foreach (var u in UsbScanner.Scan()) Console.WriteLine($"  {u.Vendor,-12} {u.Id}  {u.Product}");
        using (var me = System.Diagnostics.Process.GetCurrentProcess())
            Check(VendorSoftware.Processes().Contains(me.ProcessName) && VendorSoftware.Processes().Contains("explorer"), "Üretici programları: açık programların listesi okunuyor");
        Console.WriteLine("== Açık üretici programları: " + string.Join(", ", VendorSoftware.Running()));
        Console.WriteLine();

        TekKopya(Check);
        DonanKopya(Check);
        Hakkinda(Check);

        // ayrı bir kayıt anahtarı, gerçek Run anahtarına dokunulmaz
        {
            string testRoot = $@"Software\RaytopusStudioTest\{Environment.ProcessId}", testKey = testRoot + @"\Run"; // aynı anda birden çok kopya koşabilir
            string exe1 = @"C:\Eski\RaytopusStudio.exe", exe2 = @"C:\Yeni Yer\RaytopusStudio.exe";
            string testApproved = testRoot + @"\Approved";
            // testler paketli bir programın içinden de çalışabiliyor
            bool Sync(bool on, string exe) => Autostart.Sync(on, exe, testKey, testApproved, virtualized: false);
            AutostartState State(bool virtualized = false) => Autostart.State(testKey, testApproved, virtualized);
            bool w1 = Sync(true, exe1);
            bool w2 = Sync(true, exe1);
            bool w3 = Sync(true, exe2);
            string? now = Autostart.Current(testKey);
            var stOn = State();
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(testApproved)) k.SetValue(Autostart.ValueName, new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 });
            var stDisabled = State();
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(testApproved)) k.SetValue(Autostart.ValueName, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            var stEnabled = State();
            bool w4 = Sync(false, exe2);
            Check(w1 && !w2 && w3 && now == $"\"{exe2}\" --tray" && w4 && Autostart.Current(testKey) == null,
                "Başlangıç: kayıt yazılıyor, değişmediyse dokunulmuyor, uygulama taşınınca yol güncelleniyor, kapatınca siliniyor");
            Check(stOn == AutostartState.On && stDisabled == AutostartState.DisabledInTaskManager && stEnabled == AutostartState.On && State() == AutostartState.Off,
                "Başlangıç: Görev Yöneticisi'nden kapatılmışsa anlaşılıyor");
            Check(State(virtualized: true) == AutostartState.Unavailable && !Autostart.Sync(true, exe1, testKey, testApproved, virtualized: true) && Autostart.Current(testKey) == null,
                "Başlangıç: paketli programın içinden açılınca işe yaramayan kayıt yazılmıyor, durum açıkça bildiriliyor");

            // 1.0.1'in bıraktığı kayıt; ilk bayt tekse Görev Yöneticisi'nden kapatılmış
            void Old(byte first)
            {
                using var run = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(testKey);
                run.SetValue(Autostart.OldValueName, @"""C:\Eski\PrizmaStudio.exe"" --tray");
                using var approved = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(testApproved);
                approved.SetValue(Autostart.OldValueName, new byte[] { first, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            }
            bool Gone() => Autostart.Current(testKey, Autostart.OldValueName) == null;
            Old(2);
            bool taken = Sync(true, exe2) && Gone() && Autostart.Current(testKey) == Autostart.Command(exe2) && State() == AutostartState.On && !Sync(true, exe2);
            Old(3);
            bool choice = Sync(true, exe2) && Gone() && State() == AutostartState.DisabledInTaskManager;
            Old(2);
            bool off = Sync(false, exe2) && Gone() && State() == AutostartState.Off;
            Check(taken && choice && off, "Başlangıç: eski adla yazılmış kayıt yenisiyle değişiyor, Görev Yöneticisi'ndeki seçim korunuyor");
            try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testRoot, false); } catch { }
        }

        {
            var fakeExe = @"C:\Fake\OpenRGB\OpenRGB.exe";
            Check(OpenRgbInstall.FindExe(fakeExe, p => p == fakeExe) == fakeExe && OpenRgbInstall.FindExe(null, _ => false) == null && OpenRgbInstall.FindExe(@"C:\Fake\baska.exe", p => p.EndsWith("baska.exe")) == null,
                "OpenRGB: hatırlanan yol bulunuyor, başka bir program onun yerine geçmiyor");
            var svcState = OpenRgbInstall.QueryService();
            Console.WriteLine($"  Bu makinede OpenRGB hizmeti: {svcState}");
            // Windows'un kendi aracıyla karşılaştır
            static string Sc(string args)
            {
                using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("sc.exe", args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
                return p.StandardOutput.ReadToEnd();
            }
            string scOut = Sc("query OpenRGB");
            var expected = scOut.Contains("RUNNING") ? ServiceState.Running
                : scOut.Contains("STOPPED") ? Sc("qc OpenRGB").Contains("DISABLED") ? ServiceState.Disabled : ServiceState.Stopped
                : scOut.Contains("PENDING") ? ServiceState.Starting : ServiceState.None;
            Check(svcState == expected, $"OpenRGB: hizmetinin durumu doğru okunuyor (Windows: {expected})");
        }

        {
            var dir = Path.Combine(Path.GetTempPath(), "raytopus-log-test-" + Guid.NewGuid().ToString("N"));
            var oldFolder = Log.Folder;
            Log.Folder = dir;
            var oldFiles = new[] { "raytopus-20000101.log", "prizma-20000101.log" }.Select(f => Path.Combine(dir, f)).ToList();
            Directory.CreateDirectory(dir);
            foreach (var f in oldFiles)
            {
                File.WriteAllText(f, "eski");
                File.SetLastWriteTime(f, DateTime.Now.AddDays(-30));
            }
            for (int i = 0; i < 5; i++) Log.State("Test", "OpenRGB çalışmıyor");
            Log.State("Test", "OpenRGB bağlı");
            Log.Error("Test", "deneme", new InvalidOperationException("x"));
            var lines = File.ReadAllLines(Log.TodayPath);
            Check(lines.Count(l => l.Contains("OpenRGB çalışmıyor")) == 1 && lines.Any(l => l.Contains("OpenRGB bağlı")) && lines.Any(l => l.Contains("ERROR") && l.Contains("InvalidOperationException")),
                "Günlük: aynı durum tekrar yazılmıyor, değişiklikler ve hatalar yazılıyor");
            Check(!oldFiles.Any(File.Exists), "Günlük: 7 günden eski dosyalar siliniyor");
            Log.Folder = oldFolder;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
