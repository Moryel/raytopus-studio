using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RaytopusStudio.Core.Timing;

// Thread.Sleep(1) 15 ms'ye uzayabiliyor; bu, sistemin zamanlayıcı hızını değiştirmez
public sealed class PreciseTimer : IDisposable
{
    readonly EventWaitHandle _timer = new(false, EventResetMode.AutoReset);

    public PreciseTimer()
    {
        var h = CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        if (h.IsInvalid) { h.Dispose(); h = CreateWaitableTimerExW(IntPtr.Zero, null, 0, TIMER_ALL_ACCESS); }
        if (h.IsInvalid) { h.Dispose(); return; } // zamanlayıcı yok, Wait süreli beklemeye düşer
        _timer.SafeWaitHandle.Dispose();
        _timer.SafeWaitHandle = h;
        _armed = true;
    }

    readonly bool _armed;

    // true: signal geldi
    public bool Wait(double milliseconds, WaitHandle? signal = null)
    {
        if (milliseconds <= 0) return signal?.WaitOne(0) ?? false;
        if (double.IsPositiveInfinity(milliseconds) && signal != null) return signal.WaitOne();
        long due = -(long)Math.Max(1, milliseconds * 10_000);
        if (!_armed || !SetWaitableTimerEx(_timer.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0))
        {
            int ms = Math.Max(1, (int)Math.Round(milliseconds));
            if (signal != null) return signal.WaitOne(ms);
            Thread.Sleep(ms);
            return false;
        }
        if (signal == null) { _timer.WaitOne(); return false; }
        return WaitHandle.WaitAny(new[] { signal, _timer }) == 0;
    }

    [ThreadStatic] static PreciseTimer? _shared;

    public static void Sleep(double milliseconds) => (_shared ??= new PreciseTimer()).Wait(milliseconds);

    public void Dispose() => _timer.Dispose();

    const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x2, TIMER_ALL_ACCESS = 0x1F0003;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetWaitableTimerEx(SafeWaitHandle timer, ref long due, int period, IntPtr routine, IntPtr arg, IntPtr wake, uint tolerance);
}