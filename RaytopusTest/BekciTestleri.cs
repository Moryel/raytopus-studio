using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Cooling;
using RaytopusStudio.Core.Peripherals;

// gerçek süreçler, sahte kart: kart iki sürecin de gördüğü bir dosya
static class BekciTestleri
{
    const int SilentMs = 1500;
    const string OnCard = "kart", Ours = "60";
    static readonly string Root = Path.Combine(Path.GetTempPath(), "RaytopusTest", "bekci", "p" + Environment.ProcessId);

    sealed class FileGpu(string folder) : IGpu
    {
        readonly string _state = Path.Combine(folder, "fan.txt"), _log = Path.Combine(folder, "yazma.txt");

        static T Shared<T>(Func<T> act)
        {
            for (int i = 0; ; i++)
            {
                try { return act(); }
                catch (IOException) when (i < 100) { Thread.Sleep(10); } // öteki süreç yazıyor olabilir
            }
        }

        public string Name => "NVIDIA Deneme";
        public (int Min, int Max)? FanRange => (30, 100);
        public string Now => Shared(() => File.Exists(_state) ? File.ReadAllText(_state) : OnCard);
        public bool? FanManual => Now != OnCard;
        public int SetFan(int? percent)
        {
            string text = percent?.ToString() ?? OnCard;
            Shared(() => { File.AppendAllText(_log, $"{Environment.ProcessId} {text}\n"); File.WriteAllText(_state, text); return 0; });
            return 0;
        }
        public List<(int Pid, string Text)> Writes =>
            Shared(() => File.Exists(_log) ? File.ReadAllLines(_log) : Array.Empty<string>()).Select(l => l.Split(' ')).Select(p => (int.Parse(p[0]), p[1])).ToList();
        public GpuLimit? Power() => null;
        public int SetPower(int percent) => 0;
        public GpuLimit? TempLimit() => null;
        public int SetTempLimit(int celsius) => 0;
    }

    sealed class FileCards(CoolingSwitch sw, string folder) : ICoolingProvider
    {
        readonly GpuControl _control = new(new FileGpu(folder), sw);
        public string Name => "Deneme";
        public string Status => "";
        public double IntervalSeconds => 1;
        public IReadOnlyList<CoolingDevice> Poll()
        {
            _control.Tick(50);
            return new[] { new CoolingDevice { Id = "d", Name = _control.Name, Source = "Deneme" } };
        }
        public void Dispose() => _control.Release();
    }

    public static int Guard(string[] args)
    {
        string folder = AppPaths.Data = args[Array.IndexOf(args, "--data") + 1];
        if (args.Contains(FanGuardProcess.Stay)) File.AppendAllText(Path.Combine(folder, "bekci.txt"), Environment.ProcessId + "\n");
        return FanGuardProcess.Run(args, SilentMs, why => FanGuardProcess.GiveBack(why, CoolingSwitch.DefaultFile, sw => new FileCards(sw, folder), tries: 20, waitMs: 100));
    }

    // ölecek Raytopus
    public static int Victim(string folder)
    {
        AppPaths.Data = folder;
        var sw = new CoolingSwitch(CoolingSwitch.DefaultFile);
        sw.Set(true);
        var guard = new FanGuard();
        // saat on kat hızlı, test 10 sn beklemesin
        var gpu = new GpuControl(new FileGpu(folder), sw) { Guard = guard, Clock = () => Environment.TickCount64 * 10 };
        gpu.Load(new Dictionary<string, int[]> { ["fan.mode"] = new[] { 1 }, ["fan.level"] = new[] { int.Parse(Ours) } });
        using var stop = new ManualResetEvent(false);
        var loop = new Thread(() => { while (!stop.WaitOne(100)) gpu.Tick(50); }) { IsBackground = true };
        loop.Start();
        Console.ReadLine();
        stop.Set();
        loop.Join();
        gpu.Release();
        guard.Rest();
        return 0;
    }

    sealed class Pair : IDisposable
    {
        public readonly string Folder;
        public readonly FileGpu Card;
        public readonly Process Raytopus;

        public Pair(string name)
        {
            Folder = Path.Combine(Root, name);
            Directory.CreateDirectory(Folder);
            Card = new FileGpu(Folder);
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
            psi.ArgumentList.Add("bekci-raytopus");
            psi.ArgumentList.Add(Folder);
            Raytopus = Process.Start(psi)!;
        }

        public int[] Guards
        {
            get
            {
                try { return File.ReadAllLines(Path.Combine(Folder, "bekci.txt")).Select(int.Parse).ToArray(); }
                catch (IOException) { return Array.Empty<int>(); }
            }
        }
        public string Ledger => Path.Combine(Folder, "sogutma.json");
        public bool Owned => new CoolingSwitch(Ledger, readOnly: false).Change(GpuControl.FanKey(Card.Name)) != null;

        public void Dispose()
        {
            if (!Raytopus.HasExited) Raytopus.Kill();
            foreach (var g in Guards) Kill(g);
            Raytopus.Dispose();
        }
    }

    static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
    }

    // biten sürecin numarası başka sürece verilebiliyor, tutamak hep aynı süreci gösterir
    static Process? Hold(int pid)
    {
        try { var p = Process.GetProcessById(pid); _ = p.SafeHandle; return p; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
    }

    static void Kill(int pid)
    {
        try { using var p = Process.GetProcessById(pid); p.Kill(); p.WaitForExit(2000); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { }
    }

    static async Task<bool> Until(Func<bool> what, int ms)
    {
        for (long end = Environment.TickCount64 + ms; Environment.TickCount64 < end; await Task.Delay(20))
            if (what()) return true;
        return what();
    }

    [DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] static extern int NtResumeProcess(IntPtr process);

    public static async Task Run(Action<bool, string> Check)
    {
        try
        {
            Control(Check);
            await Launching(Check);
            await Task.WhenAll(Watching(Check), Killed(Check), TreeKilled(Check), Frozen(Check), Quit(Check), GuardLost(Check), RealProgram(Check));
        }
        finally { try { Directory.Delete(Root, recursive: true); } catch (IOException) { } }
    }

    static async Task Killed(Action<bool, string> Check)
    {
        using var pc = new Pair("oldur");
        bool taken = await Until(() => pc.Card.Now == Ours, 20_000) && pc.Guards.Length == 1 && pc.Owned;
        int guard = pc.Guards.FirstOrDefault();
        await Task.Delay(SilentMs * 2);
        bool quiet = pc.Card.Now == Ours && Alive(guard);
        var time = Stopwatch.StartNew();
        pc.Raytopus.Kill();
        bool given = await Until(() => pc.Card.Now == OnCard, 10_000);
        time.Stop();
        Check(taken && quiet && given && pc.Card.Writes[^1] == (guard, OnCard), $"Bekçi: Raytopus öldürülünce fan karta dönüyor ({time.ElapsedMilliseconds} ms)");
        bool gone = await Until(() => !Alive(guard), 5_000), noted = pc.Owned;

        var card = new FileGpu(pc.Folder);
        int writes = card.Writes.Count;
        new GpuControl(card, new CoolingSwitch(pc.Ledger)).Tick(50);
        Check(gone && noted && !pc.Owned && card.Writes.Count == writes, "Bekçi: işi bitince kapanıyor, sonraki açılış defteri karta dokunmadan temizliyor");
    }

    static async Task TreeKilled(Action<bool, string> Check)
    {
        using var pc = new Pair("agac");
        bool taken = await Until(() => pc.Card.Now == Ours, 20_000);
        int guard = pc.Guards.FirstOrDefault();
        using (var kill = Process.Start(new ProcessStartInfo("taskkill.exe", $"/T /F /PID {pc.Raytopus.Id}") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
            await kill.WaitForExitAsync();
        Check(taken && await Until(() => pc.Card.Now == OnCard, 10_000) && pc.Card.Writes[^1].Pid == guard, "Bekçi: Raytopus bütün alt süreçleriyle birlikte sonlandırılınca da fan karta dönüyor");
    }

    static async Task Frozen(Action<bool, string> Check)
    {
        using var pc = new Pair("don");
        bool taken = await Until(() => pc.Card.Now == Ours, 20_000);
        int guard = pc.Guards.FirstOrDefault();
        NtSuspendProcess(pc.Raytopus.Handle);
        await Task.Delay(SilentMs / 3);
        bool patient = pc.Card.Now == Ours;
        bool given = await Until(() => pc.Card.Now == OnCard, SilentMs + 10_000) && pc.Card.Writes[^1].Pid == guard;
        int writes = pc.Card.Writes.Count;
        await Task.Delay(SilentMs * 2);
        Check(taken && patient && given && pc.Card.Writes.Count == writes && Alive(guard), "Bekçi: donan Raytopus'un fanı bir süre sonra karta dönüyor, bir kez yazılıyor");
        NtResumeProcess(pc.Raytopus.Handle);
        bool back = await Until(() => pc.Card.Now == Ours, 15_000);
        pc.Raytopus.Kill();
        Check(back && await Until(() => pc.Card.Now == OnCard, 10_000) && pc.Guards.Length == 1, "Bekçi: donma geçince fan yeniden Raytopus'ta, aynı bekçi nöbeti sürdürüyor");
    }

    static async Task Quit(Action<bool, string> Check)
    {
        using var pc = new Pair("cik");
        bool taken = await Until(() => pc.Card.Now == Ours, 20_000);
        using var guard = Hold(pc.Guards.FirstOrDefault());
        var time = Stopwatch.StartNew();
        pc.Raytopus.StandardInput.WriteLine();
        bool left = await Until(() => pc.Raytopus.HasExited, 10_000);
        long first = time.ElapsedMilliseconds;
        left &= guard is { } g && await Until(() => g.HasExited, 10_000);
        Check(taken && left, $"Bekçi: düzgün kapanışta iki süreç de hemen bitiyor (Raytopus {first} ms, bekçi {time.ElapsedMilliseconds} ms)");
        Check(taken && pc.Card.Now == OnCard && !pc.Owned && pc.Card.Writes.All(w => w.Pid == pc.Raytopus.Id), "Bekçi: düzgün kapanışta fanı Raytopus veriyor, bekçi karta dokunmuyor");
    }

    static async Task GuardLost(Action<bool, string> Check)
    {
        using var pc = new Pair("bekcisiz");
        bool taken = await Until(() => pc.Card.Now == Ours, 20_000);
        Kill(pc.Guards.First());
        bool renewed = await Until(() => pc.Guards.Length == 2 && Alive(pc.Guards[1]), 15_000) && pc.Card.Now == Ours;
        await Task.Delay(500);
        pc.Raytopus.Kill();
        Check(taken && renewed && await Until(() => pc.Card.Now == OnCard, 10_000) && pc.Card.Writes[^1].Pid == pc.Guards[1], "Bekçi: kapatılırsa yenisi geliyor, o da fanı karta verebiliyor");
    }

    static async Task RealProgram(Action<bool, string> Check)
    {
        string folder = Path.Combine(Root, "gercek"), exe = Path.Combine(AppContext.BaseDirectory, "RaytopusStudio.exe");
        Directory.CreateDirectory(folder);
        Process? p = null;
        var guard = new FanGuard
        {
            Launch = pipe =>
            {
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var a in new[] { FanGuardProcess.Arg, pipe, "--data", folder, FanGuardProcess.Stay }) psi.ArgumentList.Add(a); // geri verilecek fan yok
                p = Process.Start(psi);
            },
        };
        var time = Stopwatch.StartNew();
        bool ready = await Task.Run(() => guard.Prepare(15_000));
        long opened = time.ElapsedMilliseconds;
        for (int i = 0; i < 10; i++) { guard.Beat(); await Task.Delay(100); }
        if (p == null) { Check(false, "Bekçi: asıl program bekçi olarak açılamadı"); return; }
        p.Refresh();
        long memory = p.HasExited ? 0 : p.PrivateMemorySize64 >> 20;
        var modules = p.HasExited ? new() : p.Modules.Cast<ProcessModule>().Select(m => m.ModuleName).ToList();
        bool light = modules.Count > 0 && !modules.Any(m => m.StartsWith("Presentation", StringComparison.OrdinalIgnoreCase) || m.StartsWith("wpfgfx", StringComparison.OrdinalIgnoreCase) || m.StartsWith("nvapi", StringComparison.OrdinalIgnoreCase));
        guard.Rest();
        bool left = await Until(() => p.HasExited, 5_000);
        Check(ready && light && left && p.ExitCode == 0, $"Bekçi: asıl program arayüzü yüklemeden bekçi oluyor ({opened} ms'de hazır, {memory} MB), Raytopus bırakınca kapanıyor");
        if (!left) p.Kill();
        p.Dispose();
    }

    static async Task Watching(Action<bool, string> Check)
    {
        using var ours = new AnonymousPipeServerStream(PipeDirection.Out);
        using var theirs = new AnonymousPipeClientStream(PipeDirection.In, ours.ClientSafePipeHandle);
        var said = new List<string>();
        int Said() { lock (said) return said.Count; }
        var watch = Task.Run(() => FanGuardProcess.Watch(theirs, 1000, why => { lock (said) said.Add(why); }));
        async Task Beats(int ms) { for (long end = Environment.TickCount64 + ms; Environment.TickCount64 < end; await Task.Delay(50)) ours.WriteByte(1); }
        await Beats(2000);
        bool calm = Said() == 0;
        await Task.Delay(2500);
        bool once = Said() == 1;
        await Beats(1500);
        bool resumed = Said() == 1;
        await Task.Delay(1800);
        bool again = Said() == 2;
        ours.Dispose();
        bool ended = await Task.WhenAny(watch, Task.Delay(3000)) == watch;
        lock (said) Check(calm && once && resumed && again && ended && said is [_, _, "Raytopus closed"] && said[0] == said[1] && said[0].Contains("not responding"),
            "Bekçi: ses geldikçe karışmıyor, susunca bir kez veriyor, boru kopunca veriyor ve bitiyor");
    }

    static async Task Launching(Action<bool, string> Check)
    {
        long now = 0;
        int launches = 0;
        var blocked = new FanGuard { Clock = () => Volatile.Read(ref now), Launch = _ => { launches++; throw new Win32Exception(5); } };
        bool first = blocked.Beat() == GuardState.Starting && await Until(() => blocked.Beat() == GuardState.Failed, 5_000);
        now += FanGuard.RetryMs / 2;
        bool waits = blocked.Beat() == GuardState.Failed && launches == 1;
        now += FanGuard.RetryMs;
        bool retries = blocked.Beat() == GuardState.Starting && await Until(() => blocked.Beat() == GuardState.Failed, 5_000) && launches == 2;
        bool asked = !await Task.Run(() => blocked.Prepare(3_000)) && launches == 3;
        Check(first && waits && retries && asked, "Bekçi: başlatılamazsa sürekli zorlanmıyor, yarım dakikada bir ve kullanıcı isteyince yeniden deneniyor");

        now = 0;
        launches = 0;
        var flaky = new FanGuard
        {
            Clock = () => Volatile.Read(ref now),
            Launch = name =>
            {
                launches++;
                Task.Run(() => { using var c = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.CurrentUserOnly); c.Connect(5_000); });
            },
        };
        bool gaveUp = await Until(() => flaky.Beat() == GuardState.Failed, 15_000);
        Check(gaveUp && launches == 3, $"Bekçi: art arda {launches} kez kapanan bekçiye güvenilmiyor, fan bir süre kartta kalıyor");
        flaky.Rest();
        blocked.Rest();
    }

    sealed class FakeGuard : IFanGuard
    {
        public GuardState State;
        public int Beats, Rests;
        public GuardState Beat() { Beats++; return State; }
        public bool Prepare(int timeoutMs) => State == GuardState.Ready;
        public void Rest() => Rests++;
    }

    static void Control(Action<bool, string> Check)
    {
        long now = 0;
        var sw = new CoolingSwitch(on: true);
        var card = new DemoGpu();
        var guard = new FakeGuard { State = GuardState.Starting };
        var gpu = new GpuControl(card, sw) { Guard = guard, Clock = () => now };
        string Help() => gpu.Read().First(o => o.Id == "fan.mode").Help ?? "";
        void Tick(double? t = 50) { now += 1000; gpu.Tick(t); }
        string? Put(int mode) => gpu.Write(gpu.Read().First(o => o.Id == "fan.mode"), new[] { mode });

        Tick();
        bool idle = guard.Beats == 0 && !gpu.WantsFan;
        gpu.Load(new Dictionary<string, int[]> { ["fan.mode"] = new[] { 1 }, ["fan.level"] = new[] { 45 } });
        for (int i = 0; i < 5; i++) Tick();
        bool waits = card.Fans.Count == 0 && !gpu.Driving && gpu.WantsFan && sw.Change(GpuControl.FanKey(gpu.Name)) == null;
        guard.State = GuardState.Ready;
        Tick();
        Check(idle && waits && card.Fans is [45] && gpu.Driving, "Bekçi: hazır olmadan fan devralınmıyor, kart yönetirken bekçi istenmiyor");

        guard.State = GuardState.Starting; // bekçi öldü, yenisi geliyor
        Tick(); Tick();
        bool held = card.Fans is [45] && gpu.Driving;
        guard.State = GuardState.Failed;
        Tick();
        bool given = card.Fans is [45, null] && !gpu.Driving && Help().Contains("bekçi") && sw.Change(GpuControl.FanKey(gpu.Name)) == null;
        for (int i = 0; i < 5; i++) Tick();
        Check(held && given && card.Fans.Count == 2, "Bekçi: yenisi gelirken fan sürüyor, gelemezse karta dönüyor ve nedeni ayarın altında yazıyor");

        bool refused = Put(0) == null && Put(1)?.Contains("bekçi") == true && gpu.Read().First(o => o.Id == "fan.mode").First == 0 && card.Fans.Count == 2;
        guard.State = GuardState.Ready;
        bool works = Put(1) == null && card.Fans[^1] == 45;
        Tick();
        Check(refused && works && !Help().Contains("uygulanamıyor"), "Bekçi: başlatılamıyorken fan ayarı kabul edilmiyor ve nedeni söyleniyor, başlayınca çalışıyor");

        int beats = guard.Beats;
        for (int i = 0; i < 10; i++) Tick(60);
        Check(guard.Beats == beats + 10, "Bekçi: fan Raytopus'tayken her turda, hız değişmese de haber gidiyor");
    }
}
