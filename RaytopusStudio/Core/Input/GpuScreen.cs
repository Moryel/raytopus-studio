using System.Runtime.InteropServices;

namespace RaytopusStudio.Core.Input;

// Desktop Duplication; ekran, ekran kartında küçülür, işlemciye yalnızca küçük kopya gelir
public sealed class GpuScreen : IScreenSource
{
    const int Bgra8 = 87;
    const int WaitTimeout = unchecked((int)0x887A0027), StillDrawing = unchecked((int)0x887A000A);

    [StructLayout(LayoutKind.Sequential)]
    struct FrameInfo { public long LastPresent, LastMouse; public int Accumulated, Coalesced, Protected, PointerX, PointerY, PointerVisible, MetadataSize, PointerSize; }
    [StructLayout(LayoutKind.Sequential)]
    struct DuplicationDesc { public int Width, Height, RateNum, RateDen, Format, Scanline, Scaling, Rotation, InSystemMemory; }
    [StructLayout(LayoutKind.Sequential)]
    struct TextureDesc { public int Width, Height, Mips, Array, Format, Samples, Quality, Usage, Bind, Cpu, Misc; }
    [StructLayout(LayoutKind.Sequential)]
    struct Mapped { public IntPtr Data; public int RowPitch, DepthPitch; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct OutputDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public int Left, Top, Right, Bottom, Attached, Rotation;
        public IntPtr Monitor;
    }

    delegate int EnumFn(IntPtr o, int i, out IntPtr item);
    delegate int OutputDescFn(IntPtr o, out OutputDesc d);
    delegate int DuplicateFn(IntPtr o, IntPtr device, out IntPtr duplication);
    delegate void DuplicationDescFn(IntPtr o, out DuplicationDesc d);
    delegate int AcquireFn(IntPtr o, int timeoutMs, out FrameInfo info, out IntPtr resource);
    delegate int ReleaseFrameFn(IntPtr o);
    delegate int CreateTextureFn(IntPtr o, in TextureDesc d, IntPtr data, out IntPtr texture);
    delegate int CreateViewFn(IntPtr o, IntPtr resource, IntPtr desc, out IntPtr view);
    delegate void TextureDescFn(IntPtr o, out TextureDesc d);
    delegate void CopyFn(IntPtr o, IntPtr dst, int dstSub, int x, int y, int z, IntPtr src, int srcSub, IntPtr box);
    delegate void ViewFn(IntPtr o, IntPtr view);
    delegate void ContextFn(IntPtr o);
    delegate int MapFn(IntPtr o, IntPtr resource, int sub, int type, int flags, out Mapped m);
    delegate void UnmapFn(IntPtr o, IntPtr resource, int sub);

    [DllImport("dxgi")] static extern int CreateDXGIFactory1(in Guid iid, out IntPtr factory);
    [DllImport("d3d11")] static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, int flags, IntPtr levels, int levelCount, int sdk,
        out IntPtr device, out int level, out IntPtr context);

    static readonly Guid Factory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    static readonly Guid Output1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    static readonly Guid Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    IntPtr _device, _context, _duplication, _mips, _view, _small;
    readonly int _rotation;
    int _level, _w, _h;
    int[] _pixels = [];
    bool _held, _pending;

    readonly AcquireFn _acquire;
    readonly ReleaseFrameFn _releaseFrame;
    readonly CopyFn _copy;
    readonly ViewFn _generateMips;
    readonly ContextFn _flush;
    readonly MapFn _map;
    readonly UnmapFn _unmap;

    public GpuScreen()
    {
        IntPtr adapter = IntPtr.Zero, output = IntPtr.Zero;
        try
        {
            (adapter, output) = PrimaryOutput();
            // BGRA, sürücü kendi iş parçacıklarını açmasın
            Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20 | 0x8, IntPtr.Zero, 0, 7, out _device, out _, out _context), "device");
            Check(Fn<DuplicateFn>(output, 22)(output, _device, out _duplication), "duplication");
            Fn<DuplicationDescFn>(_duplication, 7)(_duplication, out var d);
            _rotation = d.Rotation;
            _acquire = Fn<AcquireFn>(_duplication, 8);
            _releaseFrame = Fn<ReleaseFrameFn>(_duplication, 14);
            _map = Fn<MapFn>(_context, 14);
            _unmap = Fn<UnmapFn>(_context, 15);
            _copy = Fn<CopyFn>(_context, 46);
            _generateMips = Fn<ViewFn>(_context, 54);
            _flush = Fn<ContextFn>(_context, 111);
        }
        catch { Dispose(); throw; }
        finally { Release(ref output); Release(ref adapter); }
    }

    public async Task<bool> Read(int[] dst, CancellationToken stop)
    {
        if (!_pending)
        {
            if (!Shrink()) return false;
            await Task.Delay(2, stop);
        }
        // ekran kartı meşgulse beklenmez, kopya bir sonraki turda alınır
        int hr = _map(_context, _small, 0, 1, 0x100000, out var m);
        if (hr == StillDrawing) return false;
        Check(hr, "read back");
        _pending = false;
        for (int y = 0; y < _h; y++) Marshal.Copy(m.Data + y * m.RowPitch, _pixels, y * _w, _w);
        _unmap(_context, _small, 0);
        lock (dst) ScreenShrink.Run(_pixels, _w, _h, _rotation, dst, ScreenSampler.W, ScreenSampler.H);
        return true;
    }

    bool Shrink()
    {
        // kare elde tutulur: arada olan değişiklikleri Windows ayrıca kopyalamaz
        if (_held) { _held = false; Check(_releaseFrame(_duplication), "release"); }
        // bırakılan karenin yenisi ekranın bir sonraki tazelenmesinde geliyor
        int hr = _acquire(_duplication, 17, out var info, out var resource);
        if (hr == WaitTimeout) return false;
        Check(hr, "acquire");
        _held = true;
        IntPtr screen = IntPtr.Zero;
        try
        {
            // yalnızca fare imleci oynamış
            if (info.LastPresent == 0) return false;
            Check(Marshal.QueryInterface(resource, in Texture2D, out screen), "texture");
            if (_small == IntPtr.Zero) Allocate(screen);
            _copy(_context, _mips, 0, 0, 0, 0, screen, 0, IntPtr.Zero);
            _generateMips(_context, _view);
            _copy(_context, _small, 0, 0, 0, 0, _mips, _level, IntPtr.Zero);
            _flush(_context);
            return _pending = true;
        }
        finally { Release(ref screen); Release(ref resource); }
    }

    void Allocate(IntPtr screen)
    {
        Fn<TextureDescFn>(screen, 10)(screen, out var d);
        if (d.Format != Bgra8) throw new NotSupportedException($"pixel format {d.Format}");
        _level = ScreenShrink.Level(d.Width, d.Height, _rotation, ScreenSampler.W, ScreenSampler.H);
        (_w, _h) = (Math.Max(1, d.Width >> _level), Math.Max(1, d.Height >> _level));
        _pixels = new int[_w * _h];

        var create = Fn<CreateTextureFn>(_device, 5);
        // bağlama: gölgelendirici + çizim hedefi; mip üretilebilsin
        var mips = new TextureDesc { Width = d.Width, Height = d.Height, Mips = _level + 1, Array = 1, Format = Bgra8, Samples = 1, Bind = 0x8 | 0x20, Misc = 1 };
        Check(create(_device, in mips, IntPtr.Zero, out _mips), "mip texture");
        Check(Fn<CreateViewFn>(_device, 7)(_device, _mips, IntPtr.Zero, out _view), "view");
        var small = new TextureDesc { Width = _w, Height = _h, Mips = 1, Array = 1, Format = Bgra8, Samples = 1, Usage = 3, Cpu = 0x20000 };
        Check(create(_device, in small, IntPtr.Zero, out _small), "small texture");
    }

    static (IntPtr Adapter, IntPtr Output) PrimaryOutput()
    {
        Check(CreateDXGIFactory1(in Factory1, out var factory), "factory");
        try
        {
            var adapters = Fn<EnumFn>(factory, 12);
            for (int a = 0; adapters(factory, a, out var adapter) == 0; a++)
            {
                var outputs = Fn<EnumFn>(adapter, 7);
                for (int o = 0; outputs(adapter, o, out var output) == 0; o++)
                {
                    try
                    {
                        // ana ekran her zaman 0,0'da
                        if (Fn<OutputDescFn>(output, 7)(output, out var d) != 0 || d.Attached == 0 || d.Left != 0 || d.Top != 0) continue;
                        Check(Marshal.QueryInterface(output, in Output1, out var output1), "output");
                        return (adapter, output1);
                    }
                    finally { Release(ref output); }
                }
                Release(ref adapter);
            }
        }
        finally { Release(ref factory); }
        throw new InvalidOperationException("no primary display");
    }

    static T Fn<T>(IntPtr o, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), slot * IntPtr.Size));

    static void Check(int hr, string step)
    {
        if (hr < 0) throw new InvalidOperationException($"{step} 0x{hr:X8}");
    }

    static void Release(ref IntPtr o)
    {
        if (o != IntPtr.Zero) Marshal.Release(o);
        o = IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_held) { _held = false; _releaseFrame(_duplication); }
        Release(ref _small);
        Release(ref _view);
        Release(ref _mips);
        Release(ref _duplication);
        Release(ref _context);
        Release(ref _device);
    }
}

public static class ScreenShrink
{
    // son küçültme ortalamayla yapılır, en az iki kat piksel kalsın; dönüş DXGI_MODE_ROTATION
    public static int Level(int w, int h, int rotation, int gridW, int gridH)
    {
        if (rotation is 2 or 4) (gridW, gridH) = (gridH, gridW);
        int level = 0;
        while (w >> (level + 1) >= gridW * 2 && h >> (level + 1) >= gridH * 2) level++;
        return level;
    }

    public static void Run(int[] src, int w, int h, int rotation, int[] dst, int dw, int dh)
    {
        for (int y = 0; y < dh; y++)
            for (int x = 0; x < dw; x++)
            {
                double x0 = (double)x / dw, x1 = (x + 1.0) / dw, y0 = (double)y / dh, y1 = (y + 1.0) / dh;
                // ekran dik ya da ters duruyorsa görüntü dönmemiş gelir
                (x0, x1, y0, y1) = rotation switch
                {
                    2 => (y0, y1, 1 - x1, 1 - x0),
                    3 => (1 - x1, 1 - x0, 1 - y1, 1 - y0),
                    4 => (1 - y1, 1 - y0, x0, x1),
                    _ => (x0, x1, y0, y1),
                };
                dst[y * dw + x] = Average(src, w, h, x0 * w, x1 * w, y0 * h, y1 * h);
            }
    }

    static int Average(int[] src, int w, int h, double x0, double x1, double y0, double y1)
    {
        double r = 0, g = 0, b = 0, n = 0;
        for (int y = (int)y0; y < h && y < y1; y++)
        {
            double wy = Math.Min(y1, y + 1) - Math.Max(y0, y);
            for (int x = (int)x0; x < w && x < x1; x++)
            {
                double k = wy * (Math.Min(x1, x + 1) - Math.Max(x0, x));
                if (k <= 0) continue;
                int c = src[y * w + x];
                r += k * ((c >> 16) & 255); g += k * ((c >> 8) & 255); b += k * (c & 255); n += k;
            }
        }
        if (n <= 0) return 0;
        return (int)(r / n + .5) << 16 | (int)(g / n + .5) << 8 | (int)(b / n + .5);
    }
}
