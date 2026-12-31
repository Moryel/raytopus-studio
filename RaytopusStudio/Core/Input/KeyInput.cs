using System.Runtime.InteropServices;

namespace RaytopusStudio.Core.Input;

// kanca değil Raw Input: tuşların önüne geçmez, yazmayı ve oyunu geciktirmez
// basılan tuş saklanmaz
public sealed class KeyInput : IDisposable
{
    readonly HashSet<int> _down = new();
    readonly WndProc _proc;
    Thread? _thread;
    volatile IntPtr _hwnd;

    // tarama kodu; kendi iş parçacığından çağrılır
    public event Action<int>? KeyDown;
    public bool Active => _thread != null;

    public KeyInput() => _proc = OnMessage;

    public void Start()
    {
        if (_thread != null) return;
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "Key listener" };
        _thread.Start();
        ready.Wait(1000);
    }

    public void Stop()
    {
        if (_thread is not { } t) return;
        _thread = null;
        if (_hwnd != IntPtr.Zero) PostMessageW(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        if (Thread.CurrentThread != t) t.Join(500);
    }

    void Run(ManualResetEventSlim ready)
    {
        IntPtr hwnd = IntPtr.Zero;
        try
        {
            string cls = "RaytopusTus" + Environment.CurrentManagedThreadId;
            var wc = new WNDCLASSEX { Size = Marshal.SizeOf<WNDCLASSEX>(), Proc = Marshal.GetFunctionPointerForDelegate(_proc), Instance = GetModuleHandleW(null), ClassName = cls };
            if (RegisterClassExW(ref wc) == 0) return;
            hwnd = CreateWindowExW(0, cls, null, 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, wc.Instance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) return;
            var dev = new RAWINPUTDEVICE { UsagePage = 1, Usage = 6, Flags = RIDEV_INPUTSINK, Target = hwnd };
            RegisterRawInputDevices(ref dev, 1, Marshal.SizeOf<RAWINPUTDEVICE>());
            _hwnd = hwnd;
            ready.Set();
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0) DispatchMessageW(ref msg);
            dev = new RAWINPUTDEVICE { UsagePage = 1, Usage = 6, Flags = RIDEV_REMOVE };
            RegisterRawInputDevices(ref dev, 1, Marshal.SizeOf<RAWINPUTDEVICE>());
            UnregisterClassW(cls, wc.Instance);
        }
        catch (Exception ex) { Diagnostics.Log.Warn("Keyboard", "Can't listen for keys: " + ex.Message); }
        finally
        {
            _hwnd = IntPtr.Zero;
            _down.Clear();
            ready.Set();
        }
    }

    IntPtr OnMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        switch (msg)
        {
            case WM_INPUT:
                try { Read(l); } catch { /* tek tuş kaçabilir */ }
                break;
            case WM_CLOSE: DestroyWindow(hwnd); return IntPtr.Zero;
            case WM_DESTROY: PostQuitMessage(0); return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, msg, w, l);
    }

    void Read(IntPtr handle)
    {
        int header = IntPtr.Size == 8 ? 24 : 16, size = header + 16;
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetRawInputData(handle, RID_INPUT, buf, ref size, header) <= 0 || Marshal.ReadInt32(buf) != RIM_TYPEKEYBOARD) return;
            var (key, up) = Decode((ushort)Marshal.ReadInt16(buf, header), (ushort)Marshal.ReadInt16(buf, header + 2), (ushort)Marshal.ReadInt16(buf, header + 6));
            if (key < 0) return;
            if (up) _down.Remove(key);
            else if (_down.Add(key)) KeyDown?.Invoke(key); // basılı tutma tekrarları sayılmaz
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    // -1: Print Screen ve Pause'un yanında gelen yapay tuşlar (VKey 0xFF)
    public static (int Key, bool Up) Decode(ushort makeCode, ushort flags, ushort vkey)
    {
        bool up = (flags & RI_KEY_BREAK) != 0;
        if (vkey == 0xFF || makeCode is 0 or 0xFF) return (-1, up);
        if ((flags & RI_KEY_E1) != 0) return (0x45, up);          // Pause: E1 1D 45
        if (makeCode == 0x45 && (flags & RI_KEY_E0) == 0) return (0x145, up); // Num Lock
        return ((makeCode & 0xFF) | ((flags & RI_KEY_E0) != 0 ? 0x100 : 0), up);
    }

    public void Dispose() => Stop();

    const uint WM_INPUT = 0x00FF, WM_CLOSE = 0x0010, WM_DESTROY = 0x0002, RIDEV_INPUTSINK = 0x100, RIDEV_REMOVE = 0x1, RID_INPUT = 0x10000003;
    const int RIM_TYPEKEYBOARD = 1, RI_KEY_BREAK = 1, RI_KEY_E0 = 2, RI_KEY_E1 = 4;
    static readonly IntPtr HWND_MESSAGE = new(-3);

    delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX
    {
        public int Size; public uint Style; public IntPtr Proc; public int ClsExtra, WndExtra; public IntPtr Instance, Icon, Cursor, Background;
        [MarshalAs(UnmanagedType.LPWStr)] public string? MenuName; [MarshalAs(UnmanagedType.LPWStr)] public string ClassName; public IntPtr IconSm;
    }
    [StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr Hwnd; public uint Message; public IntPtr W, L; public uint Time; public int X, Y; public uint Private; }

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClassExW(ref WNDCLASSEX c);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool UnregisterClassW(string cls, IntPtr instance);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowExW(uint ex, string cls, string? name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32")] static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32")] static extern int GetMessageW(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32")] static extern IntPtr DispatchMessageW(ref MSG m);
    [DllImport("user32")] static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32")] static extern void PostQuitMessage(int code);
    [DllImport("user32", SetLastError = true)] static extern bool RegisterRawInputDevices(ref RAWINPUTDEVICE d, int count, int size);
    [DllImport("user32", SetLastError = true)] static extern int GetRawInputData(IntPtr h, uint cmd, IntPtr data, ref int size, int header);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string? n);
}