using System.Diagnostics;
using System.Runtime.InteropServices;
using RaytopusStudio.Core.Diagnostics;

namespace RaytopusStudio.Core.Input;

// 64x36; görüntü saklanmaz
public sealed class ScreenSampler : IDisposable
{
    public const int W = 64, H = 36;

    readonly int[] _pixels = new int[W * H];
    CancellationTokenSource? _cts;
    volatile int _intervalMs = 100;
    long _frames;

    public long Frames => Interlocked.Read(ref _frames);

    public void Start(int intervalMs = 100)
    {
        _intervalMs = Math.Clamp(intervalMs, 15, 1000);
        if (_cts != null) return;
        var cts = _cts = new CancellationTokenSource();
        Task.Run(async () =>
        {
            using var source = new ScreenSources(() => new GpuScreen(), () => new GdiScreen(), () => Environment.TickCount64);
            var clock = Stopwatch.StartNew();
            while (!cts.IsCancellationRequested)
            {
                long started = clock.ElapsedMilliseconds;
                bool ok = true;
                try { if (await source.Read(_pixels, cts.Token)) Interlocked.Increment(ref _frames); }
                catch { ok = false; }
                // kilit ekranında kopyalama reddediliyor, yavaşla
                int wait = ok ? Math.Max(1, _intervalMs - (int)(clock.ElapsedMilliseconds - started)) : 1000;
                try { await Task.Delay(wait, cts.Token); } catch { }
            }
        });
    }

    public void Stop() { _cts?.Cancel(); _cts = null; }

    // R,G,B 0-255; false: henüz kare yok
    public bool CopyGrid(float[] dst)
    {
        if (Frames == 0 || dst.Length < W * H * 3) return false;
        lock (_pixels)
            for (int i = 0; i < W * H; i++)
            {
                int c = _pixels[i];
                dst[i * 3] = (c >> 16) & 255;
                dst[i * 3 + 1] = (c >> 8) & 255;
                dst[i * 3 + 2] = c & 255;
            }
        return true;
    }

    public Rgb Average(double x, double y, double w, double h)
    {
        int x0 = Math.Clamp((int)(x * W), 0, W - 1), y0 = Math.Clamp((int)(y * H), 0, H - 1);
        int x1 = Math.Clamp((int)Math.Ceiling((x + w) * W), x0 + 1, W), y1 = Math.Clamp((int)Math.Ceiling((y + h) * H), y0 + 1, H);
        long r = 0, g = 0, b = 0, n = 0;
        lock (_pixels)
            for (int py = y0; py < y1; py++)
                for (int px = x0; px < x1; px++)
                {
                    int c = _pixels[py * W + px];
                    r += (c >> 16) & 255; g += (c >> 8) & 255; b += c & 255; n++;
                }
        return n == 0 ? Rgb.Black : new Rgb((byte)(r / n), (byte)(g / n), (byte)(b / n));
    }

    public void Dispose() => Stop();
}

// false: ekran değişmedi
public interface IScreenSource : IDisposable
{
    Task<bool> Read(int[] dst, CancellationToken stop);
}

// ekran kartı yolu olmazsa GDI; ekran kartı aralıklarla yeniden denenir
public sealed class ScreenSources(Func<IScreenSource> gpu, Func<IScreenSource> gdi, Func<long> now) : IDisposable
{
    IScreenSource? _gpu, _gdi;
    long _retryAt = long.MinValue;
    int _failures;
    bool _gpuShown;

    public async Task<bool> Read(int[] dst, CancellationToken stop)
    {
        if (now() >= _retryAt)
            try
            {
                _gpu ??= gpu();
                bool changed = await _gpu.Read(dst, stop);
                if (changed && !_gpuShown)
                {
                    _gpuShown = true;
                    _failures = 0;
                    Drop(ref _gdi);
                    Log.State("Screen", "read on the graphics card");
                }
                if (_gpuShown) return changed;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Drop(ref _gpu);
                _gpuShown = false;
                _retryAt = now() + Math.Min(30_000, 1000L << Math.Min(_failures++, 5));
                Log.State("Screen", "read through Windows, the graphics card could not be used: " + ex.Message);
            }

        _gdi ??= gdi();
        try { return await _gdi.Read(dst, stop); }
        catch { Drop(ref _gdi); throw; }
    }

    static void Drop(ref IScreenSource? s) { s?.Dispose(); s = null; }

    public void Dispose() { Drop(ref _gpu); Drop(ref _gdi); }
}

public sealed class GdiScreen : IScreenSource
{
    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo { public int Size, Width, Height; public short Planes, Bits; public int Compression, SizeImage, X, Y, Used, Important, Mask; }
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("user32")] static extern int GetSystemMetrics(int i);
    [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo b, uint use, out IntPtr bits, IntPtr s, uint o);
    [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32")] static extern int SetStretchBltMode(IntPtr dc, int m);
    [DllImport("gdi32")] static extern bool StretchBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int sw, int sh, uint op);

    IntPtr _mem, _bmp, _old, _bits;

    public Task<bool> Read(int[] dst, CancellationToken stop)
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) throw new InvalidOperationException(T("could not get the screen DC"));
        try
        {
            if (_mem == IntPtr.Zero)
            {
                _mem = CreateCompatibleDC(screen);
                var bi = new BitmapInfo { Size = 40, Width = ScreenSampler.W, Height = -ScreenSampler.H, Planes = 1, Bits = 32 };
                _bmp = CreateDIBSection(_mem, ref bi, 0, out _bits, IntPtr.Zero, 0);
                if (_mem == IntPtr.Zero || _bmp == IntPtr.Zero) throw new InvalidOperationException(T("could not create the bitmap"));
                _old = SelectObject(_mem, _bmp);
                SetStretchBltMode(_mem, 4); // HALFTONE: altındaki piksellerin ortalaması
            }
            if (!StretchBlt(_mem, 0, 0, ScreenSampler.W, ScreenSampler.H, screen, 0, 0, GetSystemMetrics(0), GetSystemMetrics(1), 0x00CC0020))
                throw new InvalidOperationException(T("could not copy the screen"));
            lock (dst) Marshal.Copy(_bits, dst, 0, dst.Length);
            return Task.FromResult(true);
        }
        finally { ReleaseDC(IntPtr.Zero, screen); }
    }

    public void Dispose()
    {
        if (_mem == IntPtr.Zero) return;
        SelectObject(_mem, _old);
        if (_bmp != IntPtr.Zero) DeleteObject(_bmp);
        DeleteDC(_mem);
        _mem = _bmp = IntPtr.Zero;
    }
}
