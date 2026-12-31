using System.Runtime.InteropServices;

namespace RaytopusStudio.Core.Control;

public static class SessionState
{
    // null: Windows söylemiyor
    public static bool? IsLocked()
    {
        const int WTSSessionInfoEx = 25, CurrentSession = -1;
        if (!WTSQuerySessionInformationW(IntPtr.Zero, CurrentSession, WTSSessionInfoEx, out var buf, out int size) || buf == IntPtr.Zero) return null;
        try
        {
            // WTSINFOEXW: Level 4, hizalama 4, SessionId, SessionState, SessionFlags
            if (size < 20 || Marshal.ReadInt32(buf) != 1) return null;
            return Marshal.ReadInt32(buf, 16) switch { 0 => true, 1 => false, _ => null };
        }
        finally { WTSFreeMemory(buf); }
    }

    public static long IdleMs()
    {
        var info = new LASTINPUTINFO { Size = Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? (uint)Environment.TickCount - info.Time : long.MaxValue;
    }

    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public int Size; public uint Time; }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int infoClass, out IntPtr buffer, out int size);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr p);
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
}