using System.IO;
using System.Runtime.InteropServices;

namespace RaytopusStudio.Core.Razer;

// tanımlar: github.com/razerofficial/CChromaEditor, RzChromaSDKTypes.h (MIT)
// bütün çağrılar tek iş parçacığından
internal static class ChromaSdk
{
    public const int Success = 0;

    public const int KeyboardCustom = 2;    // Keyboard::CHROMA_CUSTOM, 6 x 22 COLORREF
    public const int MouseCustom2 = 8;      // Mouse::CHROMA_CUSTOM2, 9 x 7 RZCOLOR
    public const int MousepadCustom2 = 6;   // Mousepad::CHROMA_CUSTOM2, 20 RZCOLOR (v2)
    public const int HeadsetCustom = 4;     // Headset::CHROMA_CUSTOM, 5 RZCOLOR
    public const int KeypadCustom = 2;      // Keypad::CHROMA_CUSTOM, 4 x 5 RZCOLOR
    public const int ChromaLinkCustom = 1;  // ChromaLink::CHROMA_CUSTOM, 5 RZCOLOR

    public const int KeyboardRows = 6, KeyboardCols = 22;
    public const int MouseRows = 9, MouseCols = 7;
    public const int MousepadLeds = 20;
    public const int HeadsetLeds = 5;
    public const int KeypadRows = 4, KeypadCols = 5;
    public const int ChromaLinkLeds = 5;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitSdkFn(byte[] appInfo);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CreateFn(int effect, uint[] param, IntPtr effectId);

    static IntPtr _lib;
    static InitFn? _init, _uninit;
    static InitSdkFn? _initSdk;
    static CreateFn? _keyboard, _mouse, _mousepad, _headset, _keypad, _link;

    public static string? FindDll()
    {
        var p = Path.Combine(Environment.SystemDirectory, "RzChromaSDK64.dll");
        return File.Exists(p) ? p : null;
    }

    public static string? TryLoad()
    {
        if (_lib != IntPtr.Zero) return null;
        var path = FindDll();
        if (path == null) return T("The Razer Chroma SDK was not found (Razer Synapse is not installed)");
        LimitThreads();
        if (!NativeLibrary.TryLoad(path, out _lib)) return T("The Razer Chroma SDK could not be loaded");
        T? Get<T>(string name) where T : Delegate =>
            NativeLibrary.TryGetExport(_lib, name, out var f) ? Marshal.GetDelegateForFunctionPointer<T>(f) : null;
        _init = Get<InitFn>("Init");
        _initSdk = Get<InitSdkFn>("InitSDK");
        _uninit = Get<InitFn>("UnInit");
        _keyboard = Get<CreateFn>("CreateKeyboardEffect");
        _mouse = Get<CreateFn>("CreateMouseEffect");
        _mousepad = Get<CreateFn>("CreateMousepadEffect");
        _headset = Get<CreateFn>("CreateHeadsetEffect");
        _keypad = Get<CreateFn>("CreateKeypadEffect");
        _link = Get<CreateFn>("CreateChromaLinkEffect");
        return _init == null || _uninit == null ? T("This version of the Razer Chroma SDK is not supported") : null;
    }

    // SDK her karede işlemcinin bütün çekirdeklerini uyandırıyor
    static void LimitThreads()
    {
        IntPtr policy = IntPtr.Zero;
        try
        {
            PolicyCreate(ref policy);
            PolicyLimits(ref policy, 1, 2);
            PolicyApply(ref policy);
            PolicyDelete(ref policy);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or SEHException)
        {
            Diagnostics.Log.Info("Chroma", $"Could not limit the SDK's threads: {ex.Message}");
        }
    }

    [DllImport("concrt140.dll", EntryPoint = "??0SchedulerPolicy@Concurrency@@QEAA@XZ")]
    static extern IntPtr PolicyCreate(ref IntPtr policy);

    [DllImport("concrt140.dll", EntryPoint = "??1SchedulerPolicy@Concurrency@@QEAA@XZ")]
    static extern void PolicyDelete(ref IntPtr policy);

    [DllImport("concrt140.dll", EntryPoint = "?SetConcurrencyLimits@SchedulerPolicy@Concurrency@@QEAAXII@Z")]
    static extern void PolicyLimits(ref IntPtr policy, uint min, uint max);

    [DllImport("concrt140.dll", EntryPoint = "?SetDefaultSchedulerPolicy@Scheduler@Concurrency@@SAXAEBVSchedulerPolicy@2@@Z")]
    static extern void PolicyApply(ref IntPtr policy);

    // Synapse'in Chroma Uygulamaları listesinde görünür
    public static int Init()
    {
        if (_initSdk == null) return _init!();
        // APPINFOTYPE: Title[256], Description[1024], Author.Name[256], Author.Contact[256] (wchar_t), SupportedDevice, Category
        var info = new byte[(256 + 1024 + 256 + 256) * 2 + 8];
        void Put(string s, int offsetChars, int maxChars)
        {
            var b = System.Text.Encoding.Unicode.GetBytes(s.Length >= maxChars ? s[..(maxChars - 1)] : s);
            b.CopyTo(info, offsetChars * 2);
        }
        Put("Raytopus Studio", 0, 256);
        Put("Lighting studio that manages all RGB devices from one place", 256, 1024);
        Put("Raytopus Studio", 1280, 256);
        Put("-", 1536, 256);
        BitConverter.GetBytes(0x3Fu).CopyTo(info, 1792 * 2);     // klavye | fare | kulaklık | mousepad | tuş takımı | Chroma Link
        BitConverter.GetBytes(1u).CopyTo(info, 1792 * 2 + 4);    // uygulama
        return _initSdk(info);
    }

    public static int UnInit() => _uninit?.Invoke() ?? Success;

    public static int Send(ChromaKind kind, uint[] param) => kind switch
    {
        ChromaKind.Keyboard => _keyboard?.Invoke(KeyboardCustom, param, IntPtr.Zero) ?? -1,
        ChromaKind.Mouse => _mouse?.Invoke(MouseCustom2, param, IntPtr.Zero) ?? -1,
        ChromaKind.Mousepad => _mousepad?.Invoke(MousepadCustom2, param, IntPtr.Zero) ?? -1,
        ChromaKind.Headset => _headset?.Invoke(HeadsetCustom, param, IntPtr.Zero) ?? -1,
        ChromaKind.Keypad => _keypad?.Invoke(KeypadCustom, param, IntPtr.Zero) ?? -1,
        _ => _link?.Invoke(ChromaLinkCustom, param, IntPtr.Zero) ?? -1,
    };

    public static int SlotCount(ChromaKind kind) => kind switch
    {
        ChromaKind.Keyboard => KeyboardRows * KeyboardCols,
        ChromaKind.Mouse => MouseRows * MouseCols,
        ChromaKind.Mousepad => MousepadLeds,
        ChromaKind.Headset => HeadsetLeds,
        ChromaKind.Keypad => KeypadRows * KeypadCols,
        _ => ChromaLinkLeds,
    };

    public static string Describe(int code) => code switch
    {
        0 => T("success"),
        5 => T("access denied"),
        87 => T("invalid parameter"),
        1062 => T("the Chroma service is not running"),
        1152 => T("the SDK is already initialized"),
        1167 => T("the device is not connected"),
        4319 => T("the SDK is not initialized"),
        unchecked((int)0x80004005) => T("general error"),
        _ => T($"code {code}"),
    };
}

// Chroma modelleri değil kategorileri adresliyor
public enum ChromaKind { Keyboard, Mouse, Mousepad, Headset, Keypad, ChromaLink }
