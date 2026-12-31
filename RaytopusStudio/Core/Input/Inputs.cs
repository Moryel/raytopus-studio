using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RaytopusStudio.Core.Input;

// tarama kodu klavye dilinden bağımsız
public static class KeyNames
{
    const int Ext = 0x100;

    static readonly Dictionary<string, int> ByName = Build();

    static Dictionary<string, int> Build()
    {
        var m = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Row(int start, string keys) { for (int i = 0; i < keys.Length; i++) m[keys[i].ToString()] = start + i; }
        Row(0x02, "1234567890-="); Row(0x10, "QWERTYUIOP[]"); Row(0x1E, "ASDFGHJKL;'`"); Row(0x2C, "ZXCVBNM,./");
        for (int i = 0; i < 10; i++) m[$"F{i + 1}"] = 0x3B + i;
        m["F11"] = 0x57; m["F12"] = 0x58;
        foreach (var (n, c) in new (string, int)[]
        {
            ("Escape", 0x01), ("Backspace", 0x0E), ("Tab", 0x0F), ("Enter", 0x1C), ("Left Control", 0x1D), ("Left Shift", 0x2A),
            ("\\ (ANSI)", 0x2B), ("# (ISO)", 0x2B), ("\\ (ISO)", 0x56), ("Right Shift", 0x36), ("Left Alt", 0x38), ("Space", 0x39),
            ("Caps Lock", 0x3A), ("Num Lock", 0x45 | Ext), ("Scroll Lock", 0x46), ("Pause/Break", 0x45), ("Number Pad *", 0x37), ("Number Pad 7", 0x47),
            ("Number Pad 8", 0x48), ("Number Pad 9", 0x49), ("Number Pad -", 0x4A), ("Number Pad 4", 0x4B), ("Number Pad 5", 0x4C),
            ("Number Pad 6", 0x4D), ("Number Pad +", 0x4E), ("Number Pad 1", 0x4F), ("Number Pad 2", 0x50), ("Number Pad 3", 0x51),
            ("Number Pad 0", 0x52), ("Number Pad .", 0x53), ("Number Pad Enter", 0x1C | Ext), ("Right Control", 0x1D | Ext),
            ("Number Pad /", 0x35 | Ext), ("Print Screen", 0x37 | Ext), ("Right Alt", 0x38 | Ext), ("Home", 0x47 | Ext),
            ("Up Arrow", 0x48 | Ext), ("Page Up", 0x49 | Ext), ("Left Arrow", 0x4B | Ext), ("Right Arrow", 0x4D | Ext), ("End", 0x4F | Ext),
            ("Down Arrow", 0x50 | Ext), ("Page Down", 0x51 | Ext), ("Insert", 0x52 | Ext), ("Delete", 0x53 | Ext),
            ("Left Windows", 0x5B | Ext), ("Right Windows", 0x5C | Ext), ("Menu", 0x5D | Ext),
            ("#", 0x2B), ("Enter (ISO)", 0x1C), // OpenRGB'nin bazı klavyelerdeki adları
        }) m[n] = c;
        return m;
    }

    static string Clean(string n) => n.StartsWith("Key: ", StringComparison.OrdinalIgnoreCase) ? n[5..] : n;

    // sağdaki eşlerde + 0x100
    public static int? ScanCode(string name) => ByName.TryGetValue(Clean(name), out int c) ? c : null;

    public static Dictionary<int, int>? BuildMap(IReadOnlyList<string> ledNames)
    {
        Dictionary<int, int>? map = null;
        for (int i = 0; i < ledNames.Count; i++)
            if (ByName.TryGetValue(Clean(ledNames[i]), out int key)) (map ??= new())[key] = i;
        return map;
    }

    public static string Label(int key) => ByName.FirstOrDefault(p => p.Value == key).Key ?? $"#{key:X}";

    public static readonly (string Name, Func<string, bool> Match)[] Groups =
    {
        (T("Letters"), n => n.Length == 1 && char.IsLetter(n[0])),
        ("WASD", n => n is "W" or "A" or "S" or "D"),
        (T("Digits"), n => n.Length == 1 && char.IsDigit(n[0])),
        (T("F keys"), n => n.Length >= 2 && n[0] == 'F' && char.IsDigit(n[1])),
        (T("Arrow keys"), n => n.EndsWith(" Arrow")),
        (T("Number pad"), n => n.StartsWith("Number Pad") || n == "Num Lock"),
        (T("Modifiers"), n => n.Contains("Shift") || n.Contains("Control") || n.Contains("Alt") || n.Contains("Windows")),
    };

    public static bool InGroup(string ledName, Func<string, bool> match) =>
        ledName.StartsWith("Key: ", StringComparison.OrdinalIgnoreCase) && match(ledName[5..]);

    public static string IcueName(uint id)
    {
        if (id >> 16 != 0) return "";
        int n = (int)(id & 0xFFFF);
        string? k = n switch
        {
            1 => "Escape", >= 2 and <= 13 => $"F{n - 1}", 14 => "`", >= 15 and <= 23 => (n - 14).ToString(), 24 => "0", 25 => "-", 26 => "=",
            27 => "Backspace", 28 => "Tab", >= 29 and <= 38 => "QWERTYUIOP"[n - 29].ToString(), 39 => "[", 40 => "]", 41 => "Caps Lock",
            >= 42 and <= 50 => "ASDFGHJKL"[n - 42].ToString(), 51 => ";", 52 => "'", 53 => "\\ (ANSI)", 54 => "Enter", 55 => "Left Shift",
            56 => "\\ (ISO)", >= 57 and <= 63 => "ZXCVBNM"[n - 57].ToString(), 64 => ",", 65 => ".", 66 => "/", 67 => "Right Shift",
            68 => "Left Control", 69 => "Left Windows", 70 => "Left Alt", 71 => "Space", 72 => "Right Alt", 73 => "Right Windows", 74 => "Menu",
            75 => "Right Control", 84 => "Print Screen", 85 => "Scroll Lock", 86 => "Pause/Break", 87 => "Insert", 88 => "Home", 89 => "Page Up",
            90 => "Delete", 91 => "End", 92 => "Page Down", 93 => "Up Arrow", 94 => "Left Arrow", 95 => "Down Arrow", 96 => "Right Arrow",
            97 => "# (ISO)", 105 => "Num Lock", 106 => "Number Pad /", 107 => "Number Pad *", 108 => "Number Pad -", 109 => "Number Pad 7",
            110 => "Number Pad 8", 111 => "Number Pad 9", 112 => "Number Pad +", 113 => "Number Pad 4", 114 => "Number Pad 5", 115 => "Number Pad 6",
            116 => "Number Pad 1", 117 => "Number Pad 2", 118 => "Number Pad 3", 120 => "Number Pad Enter", 121 => "Number Pad 0", 122 => "Number Pad .",
            _ => null,
        };
        return k == null ? "" : "Key: " + k;
    }

    static readonly Dictionary<string, int> IcueIds = Enumerable.Range(1, 130).Where(id => IcueName((uint)id) != "").ToDictionary(id => IcueName((uint)id));

    public static int IcueOrder(string ledName) => IcueIds.GetValueOrDefault(ledName, int.MaxValue);
}

// Windows ses ölçeri, kayıt yapılmaz
public sealed class AudioPeak
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator;
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation { [PreserveSig] int GetPeakValue(out float peak); }

    IAudioMeterInformation? _meter;
    long _nextOpen;

    public double Read()
    {
        try
        {
            long now = Environment.TickCount64;
            if (_meter == null || now >= _nextOpen)
            {
                _nextOpen = now + 3000; // varsayılan çıkış değişmiş olabilir
                Release(_meter);
                _meter = Open();
                if (_meter == null) return 0;
            }
            return _meter.GetPeakValue(out float p) == 0 ? p : 0;
        }
        catch { Release(_meter); _meter = null; return 0; }
    }

    // COM nesneleri çöp toplayıcıya kalmasın, ses efekti saatlerce açık olabilir
    static void Release(object? com) { if (com != null) Marshal.ReleaseComObject(com); }

    static IAudioMeterInformation? Open()
    {
        IMMDeviceEnumerator? en = null;
        IMMDevice? dev = null;
        try
        {
            en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0) return null;
            var iid = typeof(IAudioMeterInformation).GUID;
            return dev.Activate(ref iid, 23, IntPtr.Zero, out var o) == 0 ? (IAudioMeterInformation)o : null;
        }
        finally { Release(dev); Release(en); }
    }
}
