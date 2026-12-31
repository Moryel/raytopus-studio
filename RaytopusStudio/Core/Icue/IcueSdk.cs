using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace RaytopusStudio.Core.Icue;

// tanımlar: github.com/CorsairOfficial/cue-sdk-python (MIT); iCUE'da Ayarlar > Genel > SDK açık olmalı
public static class IcueSdk
{
    public const string DllName = "iCUESDK.x64_2019.dll";
    const int StringSizeM = 128;
    public const int DeviceCountMax = 64;
    public const int LedCountMax = 512;

    public enum SessionState { Invalid = 0, Closed = 1, Connecting = 2, Timeout = 3, ConnectionRefused = 4, ConnectionLost = 5, Connected = 6 }

    public enum Error
    {
        Success = 0, NotConnected = 1, NoControl = 2, IncompatibleProtocol = 3, InvalidArguments = 4,
        InvalidOperation = 5, DeviceNotFound = 6, NotAllowed = 7,
    }

    public enum AccessLevel { Shared = 0, ExclusiveLightingControl = 1 }

    [Flags]
    public enum DeviceType : uint
    {
        Unknown = 0, Keyboard = 0x1, Mouse = 0x2, Mousemat = 0x4, Headset = 0x8, HeadsetStand = 0x10,
        FanLedController = 0x20, LedController = 0x40, MemoryModule = 0x80, Cooler = 0x100,
        Motherboard = 0x200, GraphicsCard = 0x400, Touchbar = 0x800, GameController = 0x1000, All = 0xFFFFFFFF,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Version { public int Major, Minor, Patch; public override string ToString() => $"{Major}.{Minor}.{Patch}"; }

    [StructLayout(LayoutKind.Sequential)]
    public struct SessionDetails { public Version Client, Server, ServerHost; }

    [StructLayout(LayoutKind.Sequential)]
    public struct SessionStateChanged { public SessionState State; public SessionDetails Details; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct DeviceInfo
    {
        public DeviceType Type;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = StringSizeM)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = StringSizeM)] public string Serial;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = StringSizeM)] public string Model;
        public int LedCount;
        public int ChannelCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DeviceFilter { public DeviceType DeviceTypeMask; }

    [StructLayout(LayoutKind.Sequential)]
    public struct LedPosition { public uint Id; public double Cx; public double Cy; }

    [StructLayout(LayoutKind.Sequential)]
    public struct LedColor { public uint Id; public byte R, G, B, A; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void SessionStateChangedHandler(IntPtr context, ref SessionStateChanged eventData);

    public enum PropertyId
    {
        Invalid = 0, PropertyArray = 1, MicEnabled = 2, SurroundSoundEnabled = 3, SidetoneEnabled = 4, EqualizerPreset = 5,
        PhysicalLayout = 6, LogicalLayout = 7, MacroKeyArray = 8, BatteryLevel = 9, ChannelLedCount = 10, ChannelDeviceCount = 11,
        ChannelDeviceLedCountArray = 12, ChannelDeviceTypeArray = 13,
    }

    public enum DataType { Boolean = 0, Int32 = 1, Float64 = 2, String = 3, BooleanArray = 16, Int32Array = 17, Float64Array = 18, StringArray = 19 }

    // tür 4 bayt + 4 hizalama, sonra 16 baytlık birleşik değer
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct Property
    {
        [FieldOffset(0)] public DataType Type;
        [FieldOffset(8)] public int Int32;
        [FieldOffset(8)] public double Float64;
        [FieldOffset(8)] public byte Boolean;
        [FieldOffset(8)] public IntPtr Pointer;
        [FieldOffset(16)] public uint Count;
    }

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    public static extern Error CorsairReadDeviceProperty(string deviceId, PropertyId propertyId, uint index, out Property property);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern Error CorsairFreeProperty(ref Property property);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    public static extern Error CorsairGetDevicePropertyInfo(string deviceId, PropertyId propertyId, uint index, out DataType dataType, out uint flags);

    public static int? ReadInt(string deviceId, PropertyId id)
    {
        if (CorsairGetDevicePropertyInfo(deviceId, id, 0, out var type, out uint flags) != Error.Success || (flags & 1) == 0 || type != DataType.Int32)
            return null; // bit 0: okunabilir
        if (CorsairReadDeviceProperty(deviceId, id, 0, out var p) != Error.Success) return null;
        int v = p.Int32;
        CorsairFreeProperty(ref p);
        return v;
    }

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern Error CorsairConnect(SessionStateChangedHandler onStateChanged, IntPtr context);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern Error CorsairDisconnect();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern Error CorsairGetDevices(ref DeviceFilter filter, int sizeMax, [Out] DeviceInfo[] devices, out int size);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    public static extern Error CorsairGetLedPositions(string deviceId, int sizeMax, [Out] LedPosition[] positions, out int size);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    public static extern Error CorsairSetLedColors(string deviceId, int size, [In] LedColor[] colors);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    public static extern Error CorsairRequestControl(string deviceId, AccessLevel accessLevel);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    public static extern Error CorsairReleaseControl(string deviceId);

    static bool _resolverSet;

    public static string? FindDll()
    {
        var baseDir = AppContext.BaseDirectory;
        foreach (var p in new[] { Path.Combine(baseDir, DllName), Path.Combine(baseDir, "sdk", DllName) })
            if (File.Exists(p)) return p;
        return null;
    }

    public static string? TryLoad()
    {
        var path = FindDll();
        if (path == null) return T($"{DllName} was not found (it must be in the program folder or its sdk\\ subfolder)");
        if (!_resolverSet)
        {
            NativeLibrary.SetDllImportResolver(Assembly.GetExecutingAssembly(), (name, _, _) =>
                name == DllName && NativeLibrary.TryLoad(path, out var h) ? h : IntPtr.Zero);
            _resolverSet = true;
        }
        return NativeLibrary.TryLoad(path, out _) ? null : T($"{DllName} could not be loaded");
    }

    public static string Describe(Error e) => e switch
    {
        Error.Success => T("success"),
        Error.NotConnected => T("not connected to iCUE"),
        Error.NoControl => T("no control permission"),
        Error.IncompatibleProtocol => T("this iCUE version does not work with this SDK"),
        Error.InvalidArguments => T("invalid parameter"),
        Error.InvalidOperation => T("invalid operation"),
        Error.DeviceNotFound => T("device not found"),
        Error.NotAllowed => T("iCUE does not allow it (the SDK setting may be off)"),
        _ => e.ToString(),
    };
}
