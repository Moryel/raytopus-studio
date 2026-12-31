using RaytopusStudio.Core.Input;

static class EkranTestleri
{
    sealed class Fake(Func<bool> read) : IScreenSource
    {
        public bool Disposed;
        public Task<bool> Read(int[] dst, CancellationToken stop) => Task.FromResult(read());
        public void Dispose() => Disposed = true;
    }

    public static async Task Run(Action<bool, string> check)
    {
        Shrink(check);
        await Fallback(check);
    }

    static void Shrink(Action<bool, string> check)
    {
        check(ScreenShrink.Level(1920, 1080, 1, 64, 36) == 3 && ScreenShrink.Level(3840, 2160, 1, 64, 36) == 4 && ScreenShrink.Level(1080, 1920, 1, 64, 36) == 3 &&
            ScreenShrink.Level(1920, 1080, 2, 64, 36) == 3 && ScreenShrink.Level(100, 60, 1, 64, 36) == 0,
            "ekran: küçültme, ızgaranın en az iki katı piksel bırakıyor");

        var flat = Enumerable.Repeat(0x204060, 240 * 135).ToArray();
        var grid = new int[64 * 36];
        ScreenShrink.Run(flat, 240, 135, 1, grid, 64, 36);
        check(grid.All(c => c == 0x204060), "ekran: tek renk küçülünce aynı renk kalıyor");

        ScreenShrink.Run([0x000000, 0xFF0000, 0x0000FF, 0x0000FF], 4, 1, 1, grid, 2, 1);
        check(grid[0] == 0x800000 && grid[1] == 0x0000FF, "ekran: hücre, altındaki piksellerin ortalaması");
        ScreenShrink.Run([0x000000, 0x0000FF, 0x0000FF], 3, 1, 1, grid, 2, 1);
        check(grid[0] == 0x000055 && grid[1] == 0x0000FF, "ekran: iki hücreye düşen piksel payına göre bölünüyor");

        // görünen 1 2 / 3 4, ekran kartından dönmemiş geliyor
        int[] seen = [1, 2, 3, 4];
        bool Turned(int rotation, params int[] raw)
        {
            var d = new int[4];
            ScreenShrink.Run(raw, 2, 2, rotation, d, 2, 2);
            return d.SequenceEqual(seen);
        }
        check(Turned(1, 1, 2, 3, 4) && Turned(2, 2, 4, 1, 3) && Turned(3, 4, 3, 2, 1) && Turned(4, 3, 1, 4, 2), "ekran: dik ya da ters duran ekran doğru yönde okunuyor");
    }

    static async Task Fallback(Action<bool, string> check)
    {
        long now = 0;
        int gpuMade = 0, gdiMade = 0;
        Func<bool> gpuRead = () => false, gdiRead = () => true;
        Fake? gpu = null, gdi = null;
        bool gpuOk = true;
        using var s = new ScreenSources(
            () => { gpuMade++; return gpuOk ? gpu = new Fake(() => gpuRead()) : throw new InvalidOperationException("duplication 0x887A0004"); },
            () => { gdiMade++; return gdi = new Fake(() => gdiRead()); }, () => now);
        var px = new int[4];
        Task<bool> Read() => s.Read(px, CancellationToken.None);

        check(await Read() && gdiMade == 1, "ekran: ekran kartından ilk kare gelene kadar eski yol okuyor");
        gpuRead = () => true;
        check(await Read() && gdi!.Disposed, "ekran: ekran kartı kare verince eski yol kapanıyor");
        gpuRead = () => false;
        check(!await Read() && gdiMade == 1, "ekran: değişmeyen ekran yeniden okunmuyor");

        gpuRead = () => throw new InvalidOperationException("acquire 0x887A0026");
        check(await Read() && gpu!.Disposed && gdiMade == 2, "ekran: ekran kartı erişimi kesilince aynı turda eski yola geçiliyor");
        gpuOk = false;
        int made = gpuMade;
        await Read();
        check(gpuMade == made, "ekran: ekran kartı hemen yeniden denenmiyor");
        var tries = new List<long>();
        for (; now < 200_000; now += 100) { int before = gpuMade; await Read(); if (gpuMade > before) tries.Add(now); }
        check(tries.Count is > 5 and < 13 && tries.Zip(tries.Skip(1), (a, b) => b - a).Max() is >= 30_000 and <= 30_100, "ekran: başarısız denemeler 30 saniyeye kadar seyrekleşiyor");
        gpuOk = true;
        gpuRead = () => true;
        now += 30_100;
        check(await Read() && gdi!.Disposed, "ekran: ekran kartı düzelince ona dönülüyor");

        gpuOk = false;
        gpuRead = gdiRead = () => throw new InvalidOperationException("kilit ekranı");
        bool threw = false;
        try { await Read(); } catch (InvalidOperationException) { threw = true; }
        gdiRead = () => true;
        check(threw && await Read(), "ekran: kilit ekranında ikisi de okuyamıyor, açılınca sürüyor");
        s.Dispose();
        check(gdi!.Disposed, "ekran: durunca kaynak bırakılıyor");
    }
}
