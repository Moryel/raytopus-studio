using System.Diagnostics;
using System.Runtime.InteropServices;

// durmadan ekran kartına iş gönderir, her karenin süresini ölçer
sealed class KareSuresi : IDisposable
{
    const int Copies = 24;
    readonly IntPtr _device, _context, _a, _b, _query;
    readonly CopyFn _copy;
    readonly EndFn _end;
    readonly GetDataFn _getData;
    readonly FlushFn _flush;

    public KareSuresi()
    {
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0, IntPtr.Zero, 0, 7, out _device, out _, out _context));
        var desc = new TextureDesc { Width = 2048, Height = 2048, MipLevels = 1, ArraySize = 1, Format = 28, SampleCount = 1, BindFlags = 0x20 };
        var texture = Method<CreateTextureFn>(_device, 5);
        Marshal.ThrowExceptionForHR(texture(_device, ref desc, IntPtr.Zero, out _a));
        Marshal.ThrowExceptionForHR(texture(_device, ref desc, IntPtr.Zero, out _b));
        long eventQuery = 0;
        Marshal.ThrowExceptionForHR(Method<CreateQueryFn>(_device, 24)(_device, ref eventQuery, out _query));
        (_copy, _end, _getData, _flush) = (Method<CopyFn>(_context, 47), Method<EndFn>(_context, 28), Method<GetDataFn>(_context, 29), Method<FlushFn>(_context, 111));
    }

    public List<double> Run(int ms)
    {
        var times = new List<double>(ms * 4);
        var total = Stopwatch.StartNew();
        while (total.ElapsedMilliseconds < ms)
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < Copies; i++) _copy(_context, i % 2 == 0 ? _a : _b, i % 2 == 0 ? _b : _a);
            _end(_context, _query);
            _flush(_context);
            while (_getData(_context, _query, out _, 4, 0) == 1) Thread.SpinWait(20);
            times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        return times;
    }

    public static string Summary(List<double> t)
    {
        var s = t.Order().ToList();
        double At(double q) => s[Math.Min(s.Count - 1, (int)(s.Count * q))];
        double median = At(0.5);
        return $"{1000 / t.Average(),6:0} kare/sn · orta {median:0.000} ms · %99 {At(0.99):0.000} · %99,9 {At(0.999):0.000} · en uzun {s[^1]:0.00} ms · ortadan 1 ms uzun: {t.Count(x => x > median + 1)} / {t.Count}";
    }

    public void Dispose()
    {
        foreach (var p in new[] { _query, _a, _b, _context, _device }) if (p != IntPtr.Zero) Marshal.Release(p);
    }

    static T Method<T>(IntPtr obj, int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), index * IntPtr.Size));

    [StructLayout(LayoutKind.Sequential)]
    struct TextureDesc { public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccess, Misc; }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateTextureFn(IntPtr self, ref TextureDesc desc, IntPtr data, out IntPtr texture);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateQueryFn(IntPtr self, ref long desc, out IntPtr query);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void CopyFn(IntPtr self, IntPtr to, IntPtr from);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void EndFn(IntPtr self, IntPtr query);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetDataFn(IntPtr self, IntPtr query, out int data, uint size, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FlushFn(IntPtr self);
    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint levelCount, uint sdk, out IntPtr device, out int level, out IntPtr context);
}
