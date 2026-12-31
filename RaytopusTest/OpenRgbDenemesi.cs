using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Discovery;

// openrgb dene | fps | renk RRGGBB; Raytopus ve OpenRGB kapalıyken
// yalnızca ekran kartının ışığına, geçici renk yazar
static class OpenRgbDenemesi
{
    static readonly Stopwatch Clock = new();
    static void Say(string s) => Console.WriteLine($"{Clock.Elapsed.TotalSeconds,6:0.0} sn  {s}");

    public static async Task<int> Run(string[] args)
    {
        Rgb? color = args is ["renk", { Length: 6 } hex] && uint.TryParse(hex, NumberStyles.HexNumber, null, out uint v) ? new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v) : null;
        if (color == null && args is not (["dene"] or ["fps"])) { Console.WriteLine("openrgb dene | fps | renk RRGGBB"); return 1; }
        foreach (var name in new[] { "RaytopusStudio", OpenRgbInstall.ProcessName })
            if (Process.GetProcessesByName(name).Length > 0) { Console.WriteLine($"{name} açık: deneme yapılmadı"); return 1; }

        Clock.Start();
        var usb = UsbScanner.Scan();
        var parts = InternalParts.Scan();
        var apps = VendorSoftware.Running();
        var targets = OpenRgbEngine.Targets(usb, parts, apps);
        string before = UserFolder();
        using var frames = args[0] == "fps" ? new KareSuresi() : null;
        frames?.Run(2000); // kart hızını toplasın
        void Frames(string when) { if (frames != null) Say($"{when,-13} {KareSuresi.Summary(frames.Run(5000))}"); }
        Frames("OpenRGB yok");

        using var engine = new OpenRgbEngine { Mode = EngineMode.On };
        using var client = new OpenRgbClient();
        if (await Open(engine, client, targets, OpenRgbEngine.OffFor(usb, parts, apps)) is not { } list) return 1;
        if (args[0] == "dene") await Describe(engine, list, targets);
        if (list.FirstOrDefault(d => d.Type == DeviceType.Gpu) is not { } gpu) { Say("Ekran kartı listede yok"); return 1; }

        var decision = DeviceRules.Decide(gpu, ControlOverride.Auto, false, apps);
        Say($"{gpu.Name}: {decision.Label}");
        using (var router = new DeviceRouter(client))
        {
            router.SetTargets(new[] { (gpu, decision) });
            void Send(Rgb c) => router.Submit(gpu.Index, Enumerable.Repeat(c, gpu.ColorCount).ToArray());
            if (color == null)
            {
                Frames("boşta");
                using var stop = new CancellationTokenSource();
                var pump = Task.Run(async () =>
                {
                    for (int i = 0; !stop.IsCancellationRequested; i++)
                    {
                        byte c = (byte)(127 + 127 * Math.Sin(i / 15.0));
                        Send(new Rgb((byte)(255 - c), 0, c));
                        await Task.Delay(33);
                    }
                });
                if (frames == null) Say("Yük, renk akarken: " + await Load(engine.ProcessId, 8000));
                Frames("renk akarken");
                stop.Cancel();
                await pump;
                await Task.Delay(200);
            }
            Send(color ??= new Rgb(0, 255, 0));
            await Task.Delay(500);
        }
        await client.FlushAsync();
        client.Dispose();
        engine.Stop();
        Frames("kapandı");
        Say($"Kartta kalan renk: {color} · çalışan OpenRGB: {Process.GetProcessesByName(OpenRgbInstall.ProcessName).Length}");
        Say("Kullanıcının OpenRGB klasörü: " + (UserFolder() == before ? "dokunulmadı" : "DEĞİŞTİ"));
        return 0;
    }

    static async Task<List<RgbDevice>?> Open(OpenRgbEngine engine, OpenRgbClient client, List<EngineTarget> targets, EngineOff off)
    {
        var sw = Stopwatch.StartNew();
        var step = engine.Plan(targets, off, false);
        int port = step == EngineStep.Start ? engine.Start(off) : 0;
        if (port == 0) { Say($"Açılmadı: {step}, {engine.State}, {engine.Error}"); return null; }
        while (sw.ElapsedMilliseconds < 15000 && !Listening(port).Any()) await Task.Delay(50);
        long listening = sw.ElapsedMilliseconds;
        try { await client.ConnectAsync("127.0.0.1", port, "Raytopus Studio", TimeSpan.FromSeconds(3)); }
        catch (Exception ex) { Say("Bağlanılamadı: " + ex.Message); return null; }
        // liste 2,5 sn değişmeyince tarama bitmiştir
        var list = await client.GetDevicesAsync();
        long changed = sw.ElapsedMilliseconds;
        while (sw.ElapsedMilliseconds - changed < 2500 && sw.ElapsedMilliseconds < 25000)
        {
            await Task.Delay(250);
            var now = await client.GetDevicesAsync();
            if (now.Count != list.Count) changed = sw.ElapsedMilliseconds;
            list = now;
        }
        engine.Report(list, targets);
        Say($"Açıldı: sunucu {listening} ms, liste {changed} ms · {list.Count} cihaz · protokol v{client.ServerProtocol} · dinlediği adres {string.Join(", ", Listening(port))}");
        return list;
    }

    static async Task Describe(OpenRgbEngine engine, List<RgbDevice> list, List<EngineTarget> targets)
    {
        Say($"Pencereleri: {Windows(engine.ProcessId)}");
        foreach (var d in list)
        {
            Say($"[{d.Index}] {d.Name} | {d.Vendor} | {RgbDevice.TypeLabel(d.Type)} | {d.ColorCount} LED | {d.Location}");
            Say($"      modlar: {string.Join(", ", d.Modes.Select((m, i) => (i == d.ActiveMode ? ">" : "") + m.Name + (m.IsDirect ? "*" : "") + (m.AutoSaves ? " (kaydeder!)" : "")))}");
        }
        foreach (var t in targets) Say($"soruldu: {t.Name} → {(OpenRgbEngine.Finds(list, t) ? "tanıyor" : "tanımıyor")}");
        Say($"Yük, boşta: {await Load(engine.ProcessId, 8000)} · zamanlayıcı {TimerResolution()}");
    }

    static IEnumerable<System.Net.IPEndPoint> Listening(int port) => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(e => e.Port == port);

    // denemeden önce ve sonra aynı olmalı
    static string UserFolder()
    {
        string folder = Path.GetDirectoryName(OpenRgbInstall.UserConfig)!;
        return !Directory.Exists(folder) ? "yok" : string.Join("|", new DirectoryInfo(folder).EnumerateFileSystemInfos("*", SearchOption.AllDirectories).Select(f => f.FullName + f.LastWriteTimeUtc.Ticks).Order());
    }

    static async Task<string> Load(int pid, int ms)
    {
        using var p = Process.GetProcessById(pid);
        var (cpu, kernel) = (p.TotalProcessorTime, p.PrivilegedProcessorTime);
        var sw = Stopwatch.StartNew();
        await Task.Delay(ms);
        p.Refresh();
        double Share(TimeSpan before, TimeSpan now) => (now - before).TotalMilliseconds / sw.Elapsed.TotalMilliseconds * 100;
        return $"bir çekirdeğin %{Share(cpu, p.TotalProcessorTime):0.00}'i (çekirdek kipi %{Share(kernel, p.PrivilegedProcessorTime):0.00}) · {p.WorkingSet64 / 1048576} MB · {p.Threads.Count} iş parçacığı · öncelik {p.PriorityClass}";
    }

    static string TimerResolution()
    {
        NtQueryTimerResolution(out _, out _, out uint current);
        return $"{current / 10000.0:0.0} ms";
    }

    static string Windows(int pid)
    {
        var found = new List<string>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out uint owner);
            if (owner != pid) return true;
            var name = new StringBuilder(256);
            GetClassName(h, name, 256);
            found.Add($"{name}{(IsWindowVisible(h) ? " (GÖRÜNÜR)" : "")}");
            return true;
        }, IntPtr.Zero);
        return found.Count == 0 ? "yok" : string.Join(", ", found);
    }

    delegate bool EnumProc(IntPtr hwnd, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("ntdll.dll")] static extern int NtQueryTimerResolution(out uint min, out uint max, out uint current);
}
