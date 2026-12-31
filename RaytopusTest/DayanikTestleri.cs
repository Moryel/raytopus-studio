using System.Diagnostics;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Lighting;
using RaytopusStudio.Core.Native;

// grup dayanik <sn>
static class DayanikTestleri
{
    public static double Seconds = 25;

    public static async Task Run(Action<bool, string> Check)
    {
        await Zorlama(Check);
        AcKapa(Check);
    }

    static LightingProfile RandomProfile(Random r, IReadOnlyList<RgbDevice> devices)
    {
        var p = new LightingProfile { Brightness = r.NextDouble() };
        int n = r.Next(0, 9);
        for (int i = 0; i < n; i++)
        {
            var l = new LightLayer
            {
                EffectId = Effect.All[r.Next(Effect.All.Length)].Id,
                Color1 = $"#{r.Next(0x1000000):X6}", Color2 = $"#{r.Next(0x1000000):X6}",
                Speed = .1 + r.NextDouble() * 2.9, Opacity = r.NextDouble(), RandomColors = r.Next(4) == 0,
                Blend = (BlendMode)r.Next(5), Enabled = r.Next(8) != 0,
                Start = (PlaybackStart)r.Next(4), End = (PlaybackEnd)r.Next(3), Count = r.Next(1, 4),
                StartKeys = { r.Next(1, 0x60) }, EndKeys = { r.Next(1, 0x60) },
            };
            for (int k = r.Next(4); k > 0; k--)
            {
                var d = devices[r.Next(devices.Count)];
                l.Targets.Add(r.Next(2) == 0 ? d.Key : LightLayer.LedKey(d.Key, r.Next(d.ColorCount + 5)));
                l.Paint[LightLayer.LedKey(d.Key, r.Next(d.ColorCount + 5))] = "#00FF00";
            }
            for (int k = r.Next(5); k > 0; k--) l.Stops.Add(new ColorStop { Pos = r.NextDouble(), Color = $"#{r.Next(0x1000000):X6}" });
            foreach (var q in Effect.ById(l.EffectId).Params)
                if (r.Next(2) == 0) l.Params[q.Key] = q.Min + r.NextDouble() * (q.Max - q.Min);
            p.Layers.Add(l);
        }
        return p;
    }

    static async Task Zorlama(Action<bool, string> Check)
    {
        var r = new Random(20261224);
        var fakes = new[] { 132, 11, 19, 13, 204, 1 }
            .Select((n, i) => new SahteCihaz($@"\\?\hid#vid_1532&pid_{i:x4}&mi_00#9&{i}&0&0000#{{x}}", n) { KeepOnlyLast = true, KeepAliveSeconds = .5 }).ToList();
        var candidates = fakes.Select((f, i) => f.Candidate("Cihaz " + i, "Razer", (DeviceType)(4 + i % 4))).ToList();
        using var backend = new NativeBackend();
        backend.FaultChanged += (d, why) => d.Fault = why;
        var engine = new LightingEngine();
        using var loop = new LightingLoop(engine, backend.Submit, () => r.NextDouble()) { Live = true };
        int redraws = 0;
        loop.FrameChanged += () => Interlocked.Increment(ref redraws);
        var live = new ControlDecision(ControlKind.Live, "", "", 30, 0);

        void Apply(IReadOnlyList<NativeCandidate> list)
        {
            backend.Apply(list, null);
            double x = 0;
            loop.SetDevices(backend.Devices.Select((d, i) =>
            {
                x += d.Width * 16 + 20;
                double x0 = x;
                return new LoopDevice
                {
                    Device = d, Decision = i % 5 == 4 ? live with { Kind = ControlKind.Static, MinIntervalSeconds = 2 } : live,
                    Surface = new LedSurface { Key = d.Key, Ordinal = i, Xs = d.LocalPoints.Select(p => x0 + p.X * 16).ToArray(), Ys = d.LocalPoints.Select(p => p.Y * 16).ToArray(), Frame = new Rgb[d.ColorCount] },
                };
            }).ToList());
            backend.SetTargets(backend.Devices.Select(d => (d, live)));
        }

        Apply(candidates);
        engine.Load(RandomProfile(r, backend.Devices), 0, false);
        loop.Start();
        for (int i = 0; i < 15; i++) { backend.Blackout(30); await Task.Delay(100); } // havuz dolsun, ölçüme karışmasın

        static (long Mem, int Threads, int Handles) Measure()
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            using var p = Process.GetCurrentProcess();
            return (GC.GetTotalMemory(true), p.Threads.Count, p.HandleCount);
        }

        var before = Measure();
        double worstGap = 0;
        int actions = 0, unplugs = 0;
        var sw = Stopwatch.StartNew();
        double nextSample = 0;
        using var self = Process.GetCurrentProcess();
        var cpu0 = self.TotalProcessorTime;
        while (sw.Elapsed.TotalSeconds < Seconds)
        {
            actions++;
            switch (r.Next(12))
            {
                case 0 or 1 or 2: engine.Load(RandomProfile(r, backend.Devices), loop.Now, r.Next(2) == 0); loop.Wake(); break;
                case 3: loop.OnKey(r.Next(1, 0x160)); break;
                case 4: Apply(candidates.Where(_ => r.Next(6) != 0).OrderBy(_ => r.Next()).ToList()); break;
                case 5: { var f = fakes[r.Next(fakes.Count)]; f.Unplugged = !f.Unplugged; unplugs++; break; }
                case 6: fakes[r.Next(fakes.Count)].SendMs = r.Next(3) == 0 ? r.Next(1, 60) : 0; break;
                case 7: loop.SetHighlight(r.Next(2) == 0 || backend.Devices.Count == 0 ? null : new Dictionary<string, int[]> { [backend.Devices[r.Next(backend.Devices.Count)].Key] = new[] { r.Next(200) } }); break;
                case 8: backend.Reopen(); break;
                case 9: backend.Blackout(30); break;
                case 10: backend.SetTargets(backend.Devices.Select(d => (d, r.Next(5) == 0 ? new ControlDecision(ControlKind.Off, "", "") : live))); break;
                case 11: loop.Paused = r.Next(6) == 0; loop.Wake(); break;
            }
            worstGap = Math.Max(worstGap, loop.SecondsSinceTick);
            if (sw.Elapsed.TotalSeconds > nextSample) { nextSample += Seconds / 5; var m = Measure(); Console.WriteLine($"  {sw.Elapsed.TotalSeconds,4:0} sn: bellek {m.Mem / 1024.0 / 1024:0.0} MB · iş parçacığı {m.Threads} · tutamaç {m.Handles}"); }
            await Task.Delay(r.Next(1, 25));
        }
        self.Refresh();
        double cpu = (self.TotalProcessorTime - cpu0).TotalSeconds / sw.Elapsed.TotalSeconds * 100;

        loop.Paused = false;
        loop.SetHighlight(null);
        foreach (var f in fakes) { f.Unplugged = false; f.SendMs = 0; }
        Apply(candidates);
        engine.Load(new LightingProfile { Layers = { new LightLayer { EffectId = "static", Color1 = "#C82850" } } }, loop.Now, false);
        loop.Wake();
        var want = new Rgb(0xC8, 0x28, 0x50);
        bool Right(SahteCihaz f) => f.Shown is { } s && s.All(c => c == want);
        bool recovered = await Bekle.UntilAsync(() => fakes.All(Right), 10_000);
        string wrong = string.Join(", ", fakes.Where(f => !Right(f)).Select(f => $"{f.Leds} LED: {f.Shown?[0]} açık={f.IsOpen} kare={f.SendCount}"));
        await Task.Delay(300);
        var after = Measure();

        Check(loop.Errors == 0, $"Zorlama: {actions} rastgele işlem ve {unplugs} kopma boyunca döngüde hiç hata yok ({loop.Errors})");
        Check(loop.SlowestFrameMs < 100, $"Zorlama: en yavaş kare {loop.SlowestFrameMs:0.0} ms sürdü");
        Check(worstGap < .6, $"Zorlama: döngü hiç takılmadı (en uzun ara {worstGap * 1000:0} ms)");
        Check(recovered, $"Zorlama: sonunda tüm cihazlar doğru rengi gösteriyor {wrong}");
        Check(fakes.All(f => f.Overlaps == 0), "Zorlama: hiçbir cihaz aynı anda iki kez açılmadı");
        Check(backend.Devices.All(d => d.Fault == null), "Zorlama: arıza uyarısı kalmadı");
        double grow = (after.Mem - before.Mem) / 1024.0 / 1024;
        Check(grow < 8, $"Zorlama: bellek sızıntısı yok ({grow:+0.0;-0.0} MB)");
        // havuz birkaç iş parçacığı ekleyebilir
        Check(after.Threads - before.Threads <= 12 && after.Handles - before.Handles <= 80, $"Zorlama: iş parçacığı ve tutamaç birikmiyor ({after.Threads - before.Threads:+0;-0;0} / {after.Handles - before.Handles:+0;-0;0})");
        Console.WriteLine($"  İşlemci: bir çekirdeğin %{cpu:0.0}'i · kare {redraws} · bellek {after.Mem / 1024.0 / 1024:0.0} MB");
        loop.Dispose();
        backend.Shutdown(ExitBehavior.Off);
        Check(fakes.All(f => f.Shown!.All(c => c == Rgb.Black) && !f.IsOpen), "Zorlama: kapanışta hepsi sönüyor ve kanalları kapanıyor");
    }

    static void AcKapa(Action<bool, string> Check)
    {
        static void Once(int i)
        {
            var c = new SahteCihaz("ackapa" + i, 20);
            var b = new NativeBackend();
            b.Apply(new[] { c.Candidate("X") }, null);
            var e = new LightingEngine();
            using var loop = new LightingLoop(e, b.Submit, () => 0) { Live = true };
            e.Load(new LightingProfile { Layers = { new LightLayer { EffectId = "plasma" } } }, 0, false);
            var d = b.Devices[0];
            loop.SetDevices(new[] { new LoopDevice { Device = d, Surface = new LedSurface { Key = d.Key, Ordinal = 0, Xs = new double[20], Ys = new double[20], Frame = new Rgb[20] }, Decision = new ControlDecision(ControlKind.Live, "", "", 30, 0) } });
            b.SetTargets(b.Devices.Select(x => (x, new ControlDecision(ControlKind.Live, "", "", 30, 0))));
            loop.Start();
            Bekle.Until(() => c.SendCount > 1, 1000);
            loop.Dispose();
            b.Dispose();
        }
        for (int i = 0; i < 5; i++) Once(i);
        using var p = Process.GetCurrentProcess();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        p.Refresh();
        int threads = p.Threads.Count, handles = p.HandleCount;
        for (int i = 0; i < 30; i++) Once(100 + i);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        p.Refresh();
        Check(p.Threads.Count - threads <= 5 && p.HandleCount - handles <= 40, $"Aç / kapa: 30 tekrarda kaynak birikmiyor (iş parçacığı {p.Threads.Count - threads:+0;-0;0}, tutamaç {p.HandleCount - handles:+0;-0;0})");
    }
}
