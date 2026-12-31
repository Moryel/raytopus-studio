using System.IO;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Input;
using RaytopusStudio.Core.Maps;

namespace RaytopusStudio.Core.Native;

// numaralar USB klavye standardı (A = 4); değiştiriciler ve Fn Corsair'in
// kablosuzken geçici ışık kanallarını açmıyor, alıcıdan yalnızca pil okunur
public sealed record CorsairKeyboardModel(ushort Pid, ushort ReceiverPid, string Name)
{
    public const ushort Vid = 0x1B1C;
    // 0-122
    public const int Addresses = 123;

    public static readonly CorsairKeyboardModel[] All = { new(0x2B11, 0x2B07, "Corsair K65 Plus Wireless") };

    public static CorsairKeyboardModel? Find(ushort pid) => Array.Find(All, m => m.Pid == pid);
    public static CorsairKeyboardModel? Find(string product) => Array.Find(All, m => Coverage.ProductKey(m.Name) == Coverage.ProductKey(product));

    public string UsbId => $"{Vid:X4}:{Pid:X4}";
    public string ReceiverUsbId => $"{Vid:X4}:{ReceiverPid:X4}";
    // iCUE'dan gelse de aynı kimlik, yerleşim ve boyalar bağlantıyla değişmesin
    public string Key => $"{Name}|USB {UsbId}:MI01";

    // olay kanalı da aynı sayfada ama yazılamıyor
    public static bool IsCommandChannel(HidDevice.Collection? c) => c is { UsagePage: 0xFF42, Usage: 1, Input: 65, Output: 65 };
    public static bool IsEventChannel(HidDevice.Collection? c) => c is { UsagePage: 0xFF42, Usage: 2, Input: 65, Output: 0 };
    // klavyenin medya tuşlarını kendisinin bildirdiği kanal
    public static bool IsMediaChannel(HidDevice.Collection? c) => c is { UsagePage: 0x0C, Usage: 1, Input: > 1 };

    // söylemiyorsa Windows'un düzeni
    public bool IsIso(CorsairLink link)
    {
        link.Drain();
        var layout = link.Read(CorsairLink.KeyLayout);
        // başka program da soruyorsa cevaplar karışabiliyor, iki kez aynı cevabı vermeli
        if (link.Read(CorsairLink.KeyLayout) != layout) throw new IOException(T("The keyboard reported its key layout inconsistently"));
        return layout switch { CorsairLink.IsoLayout => true, CorsairLink.AnsiLayout => false, _ => KeyboardPlan.WindowsLayoutIsIso() };
    }

    public RgbDevice Describe(string path, bool iso)
    {
        var keys = Keys(iso);
        var d = new RgbDevice
        {
            Backend = DeviceBackend.Native, BackendId = path, Location = path,
            Name = Name, Vendor = "Corsair", Type = DeviceType.Keyboard, Description = T("Direct USB"),
            Note = T("While Raytopus controls the lighting, it also runs the volume knob; when Raytopus closes, the keyboard goes back to its own lighting."),
            ColorCount = keys.Length, LedNames = keys,
            Zones = { new RgbZone { Name = T("Keys"), Type = 1, LedCount = keys.Length, LedsMin = keys.Length, LedsMax = keys.Length } },
            Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor, ColorMode = RgbMode.ColorsPerLed } },
        };
        d.BuildLayout();
        d.SaveBase();
        return d;
    }

    // iCUE'daki sırayla, kaynak değişince boyanmış tuşlar kaymasın
    public static string[] Keys(bool iso) =>
        KeyboardPlan.Compact75(iso).Select(s => "Key: " + s.Names[0]).OrderBy(KeyNames.IcueOrder).ToArray();

    // -1: bilinmiyor
    public static int AddressOf(string led)
    {
        string k = KeyboardPlan.Clean(led);
        if (k.Length == 1 && k[0] is >= 'A' and <= 'Z') return 4 + (k[0] - 'A');
        if (k.Length == 1 && k[0] is >= '1' and <= '9') return 30 + (k[0] - '1');
        if (k.Length >= 2 && k[0] == 'F' && int.TryParse(k.AsSpan(1), out int f) && f is >= 1 and <= 12) return 57 + f;
        return k switch
        {
            "0" => 39, "Enter" or "Enter (ISO)" => 40, "Escape" => 41, "Backspace" => 42, "Tab" => 43, "Space" => 44, "-" => 45, "=" => 46,
            "[" => 47, "]" => 48, "\\ (ANSI)" => 49, "# (ISO)" or "#" => 50, ";" => 51, "'" => 52, "`" => 53, "," => 54, "." => 55, "/" => 56,
            "Caps Lock" => 57, "Print Screen" => 70, "Scroll Lock" => 71, "Pause/Break" => 72, "Insert" => 73, "Home" => 74, "Page Up" => 75,
            "Delete" => 76, "End" => 77, "Page Down" => 78, "Right Arrow" => 79, "Left Arrow" => 80, "Down Arrow" => 81, "Up Arrow" => 82,
            "\\ (ISO)" => 100, "Menu" => 101,
            "Left Control" => 105, "Left Shift" => 106, "Left Alt" => 107, "Left Windows" => 108,
            "Right Control" => 109, "Right Shift" => 110, "Right Alt" => 111, "Right Windows" => 112, "Fn" or "Right Fn" => 122,
            _ => -1,
        };
    }
}
