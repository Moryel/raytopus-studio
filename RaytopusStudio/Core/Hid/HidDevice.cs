using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RaytopusStudio.Core.Hid;

// testlerde yerine sahtesi geçiyor
public interface IReportPort : IDisposable
{
    void Write(ReadOnlySpan<byte> data, int reportLength);
    byte[]? Read(int reportLength, int timeoutMs);
    void Drain(int max = 64);
}

public interface IFeaturePort : IDisposable
{
    string Path { get; }
    int Length { get; }
    bool Set(byte[] buf);
    byte[]? Get(byte reportId);
}

// paylaşımlı açılır; her okuma ve yazma süreli
public sealed class HidDevice : IReportPort
{
    // normalde 1-10 ms
    public const int WriteTimeoutMs = 1000;

    readonly SafeFileHandle _handle;
    readonly TimedIo _reader, _writer;

    public string Path { get; }
    public int InputLength { get; }
    public int OutputLength { get; }
    // başka program (NZXT CAM) yazmayı kilitlemiş
    public bool IsReadOnly { get; }

    HidDevice(string path, SafeFileHandle handle, int inLen, int outLen, bool readOnly)
    {
        Path = path;
        _handle = handle;
        InputLength = inLen;
        OutputLength = outLen;
        IsReadOnly = readOnly;
        _reader = new TimedIo(handle, write: false, inLen);
        _writer = new TimedIo(handle, write: true, outLen);
    }

    public static List<string> FindPaths(ushort vid, ushort pid)
    {
        string tag = $"vid_{vid:x4}&pid_{pid:x4}";
        return AllPaths().Where(p => p.Contains(tag, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public static List<string> AllPaths()
    {
        // boyut sorulduktan sonra liste büyüyebilir
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var guid = HidGuid;
            if (CM_Get_Device_Interface_List_SizeW(out uint len, ref guid, null, 0) != 0 || len <= 1) return new();
            var buf = new char[len];
            int r = CM_Get_Device_Interface_ListW(ref guid, null, buf, len, 0);
            if (r == CR_BUFFER_SMALL) continue;
            if (r != 0) return new();
            return new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
        }
        return new();
    }

    public static string Probe(string path)
    {
        using var h = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (h.IsInvalid) return $"could not open (Win32 error {Marshal.GetLastWin32Error()})";
        return TryGetCaps(h, out int i, out int o) ? $"opened · input {i} bytes · output {o} bytes" : "opened but could not read its capabilities";
    }

    // null: kilitli
    public static HidDevice? OpenPath(string path)
    {
        var h = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (h.IsInvalid) { h.Dispose(); return null; }
        if (!TryGetCaps(h, out int inLen, out int outLen)) { h.Dispose(); return null; }
        return new HidDevice(path, h, inLen, outLen, false);
    }

    // yazma kilitliyse yalnızca okuma izniyle açar
    public static HidDevice? Open(ushort vid, ushort pid, int minReport)
    {
        foreach (var path in FindPaths(vid, pid))
        {
            bool readOnly = false;
            var h = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (h.IsInvalid && Marshal.GetLastWin32Error() == ERROR_SHARING_VIOLATION)
            {
                h.Dispose();
                h = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                readOnly = true;
            }
            if (h.IsInvalid) { h.Dispose(); continue; }
            if (!TryGetCaps(h, out int inLen, out int outLen) || outLen < minReport)
            {
                h.Dispose();
                continue;
            }
            return new HidDevice(path, h, inLen, outLen, readOnly);
        }
        return null;
    }

    // data[0] rapor kimliği; kimlik kullanmayan cihazda başa 0 eklenir
    public void Write(byte[] data, int reportLength) => Write(data.AsSpan(), reportLength);

    public void Write(ReadOnlySpan<byte> data, int reportLength)
    {
        if (IsReadOnly) throw new InvalidOperationException(T("The device is open read-only (another program is blocking writes)"));
        int offset = OutputLength == reportLength + 1 ? 1 : 0;
        if (_writer.Write(data, offset, WriteTimeoutMs) < 0) throw new IOException(T($"The device did not accept the write within {WriteTimeoutMs} ms"));
    }

    public byte[]? Read(int reportLength, int timeoutMs)
    {
        var buf = new byte[InputLength];
        int n = _reader.Read(buf, timeoutMs);
        if (n <= 0) return null;
        int offset = InputLength == reportLength + 1 ? 1 : 0;
        return n <= offset ? null : buf.AsSpan(offset, Math.Min(reportLength, n - offset)).ToArray();
    }

    public void Drain(int max = 64)
    {
        var buf = new byte[InputLength];
        for (int i = 0; i < max; i++)
            if (_reader.Read(buf, 1) <= 0) return;
    }

    // sürücü iptali tamamlamazsa tampon serbest bırakılmaz, çekirdek hâlâ yazabilir
    sealed class TimedIo : IDisposable
    {
        readonly SafeFileHandle _h;
        readonly bool _write;
        readonly int _size;
        readonly object _lock = new();
        readonly ManualResetEvent _event = new(false);
        IntPtr _buffer, _overlapped;
        byte[]? _scratch;
        bool _stuck, _disposed;
        volatile bool _closing;

        public TimedIo(SafeFileHandle h, bool write, int size) { _h = h; _write = write; _size = size; }

        public int Write(ReadOnlySpan<byte> data, int offset, int timeoutMs)
        {
            lock (_lock)
            {
                Prepare();
                _scratch ??= new byte[_size];
                Array.Clear(_scratch);
                data[..Math.Min(data.Length, _size - offset)].CopyTo(_scratch.AsSpan(offset));
                Marshal.Copy(_scratch, 0, _buffer, _size);
                return Run(timeoutMs);
            }
        }

        public int Read(byte[] into, int timeoutMs)
        {
            lock (_lock)
            {
                Prepare();
                int n = Run(timeoutMs);
                if (n > 0) Marshal.Copy(_buffer, into, 0, Math.Min(n, into.Length));
                return n;
            }
        }

        void Prepare()
        {
            if (_closing) throw Closed();
            if (_stuck) throw new IOException(T("The device is not answering (the previous request is still pending)"));
            if (_size == 0) throw new IOException(_write ? T("This interface takes no output reports") : T("This interface gives no input reports"));
            if (_buffer != IntPtr.Zero) return;
            _buffer = Marshal.AllocHGlobal(_size);
            _overlapped = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
        }

        // -1: süre doldu
        int Run(int timeoutMs)
        {
            _event.Reset();
            Marshal.StructureToPtr(new NativeOverlapped { EventHandle = _event.SafeWaitHandle.DangerousGetHandle() }, _overlapped, false);
            try
            {
                bool ok = _write ? WriteFile(_h, _buffer, _size, IntPtr.Zero, _overlapped) : ReadFile(_h, _buffer, _size, IntPtr.Zero, _overlapped);
                int err = ok ? 0 : Marshal.GetLastWin32Error();
                if (!ok && err != ERROR_IO_PENDING) throw Fail(err);
                if (!_event.WaitOne(timeoutMs))
                {
                    CancelIoEx(_h, _overlapped);
                    if (!_event.WaitOne(1000))
                    {
                        _stuck = true;
                        throw new IOException(T("The device is not answering (the request could not be canceled)"));
                    }
                    if (GetOverlappedResult(_h, _overlapped, out int late, false)) return late;
                    err = Marshal.GetLastWin32Error();
                    return err == ERROR_OPERATION_ABORTED ? -1 : throw Fail(err);
                }
                if (GetOverlappedResult(_h, _overlapped, out int n, false)) return n;
                err = Marshal.GetLastWin32Error();
                throw _closing ? Closed() : Fail(err);
            }
            catch (ObjectDisposedException) { throw Closed(); }
        }

        static IOException Closed() => new(T("The device was closed"));

        IOException Fail(int err) => new($"{(_write ? T("Could not write") : T("Could not read"))}: {new Win32Exception(err).Message} (Win32 {err})", unchecked((int)0x80070000) | err);

        // tutamaçtan önce çağrılır: HID sürücüsü bekleyen isteği kapanışta bitirmiyor
        public void Dispose()
        {
            _closing = true;
            long start = Environment.TickCount64;
            for (int wait = 0; !Monitor.TryEnter(_lock, wait); wait = 5)
            {
                if (Environment.TickCount64 - start > 1500) return; // tamponlar bilerek bırakılmıyor
                // istek tam o anda başlıyorsa iptal boşa gider
                try { CancelIoEx(_h, IntPtr.Zero); } catch (ObjectDisposedException) { }
            }
            try
            {
                if (_disposed) return;
                _disposed = true;
                if (_stuck) return;
                Marshal.FreeHGlobal(_buffer);
                Marshal.FreeHGlobal(_overlapped);
                _buffer = _overlapped = IntPtr.Zero;
                _event.Dispose();
            }
            finally { Monitor.Exit(_lock); }
        }
    }

    static bool TryGetCaps(SafeFileHandle h, out int inLen, out int outLen) =>
        TryGetCaps(h, out inLen, out outLen, out _, out _, out _);

    static bool TryGetCaps(SafeFileHandle h, out int inLen, out int outLen, out int featLen, out ushort usagePage, out ushort usage)
    {
        inLen = outLen = featLen = 0;
        usagePage = usage = 0;
        if (!HidD_GetPreparsedData(h, out IntPtr pre)) return false;
        try
        {
            if (HidP_GetCaps(pre, out var caps) != HIDP_STATUS_SUCCESS) return false;
            inLen = caps.InputReportByteLength;
            outLen = caps.OutputReportByteLength;
            featLen = caps.FeatureReportByteLength;
            usagePage = caps.UsagePage;
            usage = caps.Usage;
            return true;
        }
        finally
        {
            HidD_FreePreparsedData(pre);
        }
    }

    // uzunluklar rapor kimliği baytıyla
    public sealed record Collection(string Path, ushort UsagePage, ushort Usage, int Input, int Output, int Feature);

    public static Collection? Describe(string path)
    {
        // 0 erişim yetiyor, başka program kilitlemiş olsa da
        using var h = CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        return TryGetCaps(h, out int i, out int o, out int f, out ushort up, out ushort u) ? new Collection(path, up, u, i, o, f) : null;
    }

    public static string AccessOf(string path)
    {
        using var h = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        return !h.IsInvalid ? "Opens" : Marshal.GetLastWin32Error() switch
        {
            ERROR_SHARING_VIOLATION => "Locked by another program",
            ERROR_ACCESS_DENIED => "Kept by Windows",
            var error => $"Does not open (Win32 {error})",
        };
    }

    // cihazın tanımında geçen özellik raporlarının numaraları
    public static IReadOnlyList<byte> FeatureIds(string path)
    {
        using var h = CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid || !HidD_GetPreparsedData(h, out IntPtr pre)) return [];
        try
        {
            if (HidP_GetCaps(pre, out var caps) != HIDP_STATUS_SUCCESS) return [];
            if (caps.FeatureReportByteLength == 0) return [];
            var ids = new SortedSet<byte>();
            ushort values = caps.NumberFeatureValueCaps, buttons = caps.NumberFeatureButtonCaps;
            var buf = new byte[Math.Max(values, buttons) * CapsSize];
            if (values > 0 && HidP_GetValueCaps(FeatureReport, buf, ref values, pre) == HIDP_STATUS_SUCCESS) Add(values);
            if (buttons > 0 && HidP_GetButtonCaps(FeatureReport, buf, ref buttons, pre) == HIDP_STATUS_SUCCESS) Add(buttons);
            // numarasını bildirmeyen cihazda tek rapor var
            return ids.Count > 0 ? ids.ToArray() : [0];

            void Add(int count) { for (int i = 0; i < count; i++) ids.Add(buf[i * CapsSize + 2]); }
        }
        finally { HidD_FreePreparsedData(pre); }
    }

    // özellik raporları paylaşımlı, üretici programıyla çakışmaz
    public static FeatureChannel? OpenFeature(string path)
    {
        var h = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            h.Dispose();
            // yazmayı kilitleyen cihaz da 0 erişimle özellik raporu alıyor
            h = CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) { h.Dispose(); return null; }
        }
        if (!TryGetCaps(h, out _, out _, out int feat, out _, out _) || feat == 0) { h.Dispose(); return null; }
        return new FeatureChannel(path, h, feat);
    }

    public sealed class FeatureChannel : IFeaturePort
    {
        readonly SafeFileHandle _h;
        readonly object _lock = new();
        public string Path { get; }
        public int Length { get; }

        internal FeatureChannel(string path, SafeFileHandle h, int length) { Path = path; _h = h; Length = length; }

        // buf[0] rapor kimliği
        public bool Set(byte[] buf)
        {
            lock (_lock)
                try { return HidD_SetFeature(_h, buf, buf.Length); }
                catch (ObjectDisposedException) { return false; }
        }

        public byte[]? Get(byte reportId)
        {
            var buf = new byte[Length];
            buf[0] = reportId;
            lock (_lock)
                try { return HidD_GetFeature(_h, buf, buf.Length) ? buf : null; }
                catch (ObjectDisposedException) { return null; }
        }

        public void Dispose() => _h.Dispose();
    }

    [DllImport("hid.dll", SetLastError = true)]
    static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);

    [DllImport("hid.dll", SetLastError = true)]
    static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);

    public void Dispose()
    {
        // önce bekleyen istekler, sonra tutamaç
        _reader.Dispose();
        _writer.Dispose();
        _handle.Dispose();
    }

    static Guid HidGuid = new("4d1e55b2-f16f-11cf-88cb-001111000030");
    const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
    const int HIDP_STATUS_SUCCESS = 0x00110000, CR_BUFFER_SMALL = 0x1A;
    const int ERROR_ACCESS_DENIED = 5, ERROR_SHARING_VIOLATION = 32, ERROR_OPERATION_ABORTED = 995, ERROR_IO_PENDING = 997;

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
            NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
            NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(SafeFileHandle h, IntPtr buffer, int count, IntPtr read, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteFile(SafeFileHandle h, IntPtr buffer, int count, IntPtr written, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr overlapped, out int transferred, bool wait);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CancelIoEx(SafeFileHandle h, IntPtr overlapped);

    [DllImport("hid.dll")]
    static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr preparsed);

    [DllImport("hid.dll")]
    static extern bool HidD_FreePreparsedData(IntPtr preparsed);

    [DllImport("hid.dll")]
    static extern int HidP_GetCaps(IntPtr preparsed, out HIDP_CAPS caps);

    // HIDP_VALUE_CAPS ve HIDP_BUTTON_CAPS aynı boyda, rapor numarası 2. baytta
    const int CapsSize = 72, FeatureReport = 2;

    [DllImport("hid.dll")]
    static extern int HidP_GetValueCaps(int type, [Out] byte[] caps, ref ushort count, IntPtr preparsed);

    [DllImport("hid.dll")]
    static extern int HidP_GetButtonCaps(int type, [Out] byte[] caps, ref ushort count, IntPtr preparsed);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_List_SizeW(out uint len, ref Guid cls, string? deviceId, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_ListW(ref Guid cls, string? deviceId, [Out] char[] buffer, uint len, uint flags);
}
