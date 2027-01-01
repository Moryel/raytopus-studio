using System.Diagnostics;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Native;
using RaytopusStudio.Core.Timing;

// bu bilgisayardaki karta geçici renk yazar
static class KartDenemesi
{
    public static int Run(int waveSeconds)
    {
        foreach (var slot in NvidiaCards.Scan())
        {
            Console.WriteLine($"GPU {slot.Index}: {slot.Id}");
            if (CardModel.Find(slot.Id) is not { } m) { Console.WriteLine("  listede yok"); continue; }
            var bus = slot.Open();
            if (CardLight.Probe(bus, m) is not { } l) { Console.WriteLine("  tanınmadı"); return 1; }
            Console.WriteLine($"  {m.Name} · {l.Way.Family} · {l.LedCount} LED · en çok {CardLight.FpsOf(l.Way.Family)} kare");
            using var drv = CardLight.Open(bus, m, l);
            drv.Begin();
            var times = new List<double>();
            void Send(Func<int, Rgb> color, bool full)
            {
                var sw = Stopwatch.StartNew();
                drv.Send(Enumerable.Range(0, l.LedCount).Select(color).ToArray(), full);
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            if (waveSeconds > 0)
            {
                using var timer = new PreciseTimer();
                var clock = Stopwatch.StartNew();
                for (int n = 0; clock.Elapsed.TotalSeconds < waveSeconds; n++)
                {
                    double t = clock.Elapsed.TotalSeconds;
                    Send(i => Hue((t * 90 + i * 360.0 / l.LedCount) % 360), n == 0);
                    double left = (n + 1) * 1000.0 / drv.MaxFps - clock.Elapsed.TotalMilliseconds;
                    if (left > 0) timer.Wait(left);
                }
            }
            else
                foreach (var (name, c) in Enumerable.Repeat(new[] { ("kırmızı", new Rgb(255, 0, 0)), ("yeşil", new Rgb(0, 255, 0)), ("mavi", new Rgb(0, 0, 255)) }, 2).SelectMany(x => x))
                {
                    Send(_ => c, true);
                    Console.WriteLine($"  {DateTime.Now:HH:mm:ss} {name}");
                    Thread.Sleep(6000);
                }
            drv.Restore();
            Console.WriteLine($"  {times.Count} gönderim, ortalama {times.Average():0} ms, en uzun {times.Max():0} ms");
            return 0;
        }
        return 1;
    }

    static Rgb Hue(double h)
    {
        byte At(double shift) => (byte)Math.Round(255 * Math.Clamp(Math.Abs((h + shift) % 360 / 60 - 3) - 1, 0, 1));
        return new(At(0), At(240), At(120));
    }
}
