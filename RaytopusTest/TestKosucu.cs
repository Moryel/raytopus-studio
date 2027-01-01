using System.Diagnostics;
using System.IO;
using System.Text;
using RaytopusStudio.Core;

// her grup kendi sürecinde ve veri klasöründe; gerçek donanıma yalnızca cevre dokunur
static class TestKosucu
{
    // hepsi birden başlarsa işlemci doluyor, zamana duyarlı testler sebepsiz düşüyor
    static readonly int AtOnce = Math.Clamp(Environment.ProcessorCount / 2, 2, 5);

    // en uzunlar önce
    static readonly (string Name, Func<Action<bool, string>, Task> Run)[] Groups =
    {
        ("dayanik", DayanikTestleri.Run),
        ("yonetici", YoneticiTestleri.Run),
        ("usb", UsbTestleri.Run),
        ("marka", c => { MarkaTestleri.Run(c); return Task.CompletedTask; }),
        ("kart", c => { KartTestleri.Run(c); return Task.CompletedTask; }),
        ("arka", ArkaPlanTestleri.Run),
        ("bekci", BekciTestleri.Run),
        ("dongu", DonguTestleri.Run),
        ("ayar", AyarTestleri.Run),
        ("denetim", DenetimTestleri.Run),
        ("hafiza", HafizaTestleri.Run),
        ("guvenlik", GuvenlikTestleri.Run),
        ("guncelleme", GuncellemeTestleri.Run),
        ("cizim", c => { CizimTestleri.Run(c); return Task.CompletedTask; }),
        ("cevre", CevreTestleri.Run),
        ("openrgb", OpenRgbTestleri.Run),
        ("sistem", SistemTestleri.Run),
        ("sogutma", SogutmaTestleri.Run),
        ("veri", c => { VeriTestleri.Run(c); return Task.CompletedTask; }),
        ("kural", KuralTestleri.Run),
        ("dil", c => { DilTestleri.Run(c); return Task.CompletedTask; }),
        ("motor", MotorTestleri.Run),
        ("ekran", EkranTestleri.Run),
    };

    public static async Task<int> RunGroup(string name)
    {
        var g = Groups.FirstOrDefault(x => x.Name == name);
        if (g.Run == null)
        {
            Console.WriteLine($"Böyle bir grup yok: {name}. Gruplar: {string.Join(", ", Groups.Select(x => x.Name))}");
            return 2;
        }
        AppPaths.Data = Path.Combine(Path.GetTempPath(), "RaytopusTest", name);
        int failures = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
            if (!ok) Interlocked.Increment(ref failures);
        }
        try { await g.Run(Check); }
        catch (Exception ex) { Check(false, $"{name}: beklenmeyen hata: {ex}"); }
        return failures;
    }

    public static async Task<int> RunAll()
    {
        var sw = Stopwatch.StartNew();
        using var slots = new SemaphoreSlim(AtOnce);
        var runs = Groups.Select(async g =>
        {
            await slots.WaitAsync();
            try { return await RunChild(g.Name); }
            finally { slots.Release(); }
        }).ToList();
        var results = await Task.WhenAll(runs);
        int passed = 0, failures = 0;
        foreach (var (name, output, seconds, exit) in results)
        {
            Console.WriteLine($"══ {name} ({seconds:0.0} sn) ══");
            Console.WriteLine(output.TrimEnd());
            Console.WriteLine();
            int p = output.Split('\n').Count(l => l.StartsWith("PASS")), f = output.Split('\n').Count(l => l.StartsWith("FAIL"));
            passed += p;
            failures += f == 0 && exit != 0 ? 1 : f;
            if (f == 0 && exit != 0) Console.WriteLine($"FAIL  {name}: süreç {exit} koduyla kapandı");
        }
        foreach (var (_, output, _, _) in results)
            foreach (var l in output.Split('\n').Where(l => l.StartsWith("FAIL"))) Console.WriteLine(l.TrimEnd());
        Console.WriteLine($"{passed} test geçti · {sw.Elapsed.TotalSeconds:0.0} sn");
        Console.WriteLine(failures == 0 ? "\nTÜM TESTLER GEÇTİ" : $"\n{failures} TEST BAŞARISIZ");
        return failures;
    }

    static async Task<(string Name, string Output, double Seconds, int Exit)> RunChild(string name)
    {
        var sw = Stopwatch.StartNew();
        var psi = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("grup");
        psi.ArgumentList.Add(name);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            p.Kill(entireProcessTree: true);
            return (name, await stdout + "\nFAIL  " + name + ": 3 dakikada bitmedi", sw.Elapsed.TotalSeconds, -1);
        }
        return (name, await stdout + await stderr, sw.Elapsed.TotalSeconds, p.ExitCode);
    }
}
