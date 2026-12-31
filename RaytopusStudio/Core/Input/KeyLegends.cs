using System.Globalization;
using System.Runtime.InteropServices;
using RaytopusStudio.Core.Maps;

namespace RaytopusStudio.Core.Input;

// yazılar etkin Windows düzeninden, LED adları hep ABD düzeninden
public static class KeyLegends
{
    public const string Up = "@up", Down = "@down", Left = "@left", Right = "@right", Back = "@back", Enter = "@enter", Menu = "@menu",
        Play = "@play", Next = "@next", Previous = "@previous", Stop = "@stop", Mute = "@mute", Quieter = "@quieter", Louder = "@louder";

    static readonly Dictionary<string, (string Cap, string Name)> Fixed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Escape"] = ("Esc", "Esc"), ["Tab"] = ("Tab", "Tab"), ["Caps Lock"] = ("Caps", "Caps Lock"), ["Space"] = ("", T("Space")),
        ["Backspace"] = (Back, T("Backspace")), ["Enter"] = (Enter, "Enter"), ["Enter (ISO)"] = (Enter, "Enter"), ["Menu"] = (Menu, T("Menu")),
        ["Left Shift"] = ("Shift", T("Left Shift")), ["Right Shift"] = ("Shift", T("Right Shift")),
        ["Left Control"] = ("Ctrl", T("Left Ctrl")), ["Right Control"] = ("Ctrl", T("Right Ctrl")),
        ["Left Windows"] = ("Win", T("Left Windows")), ["Right Windows"] = ("Win", T("Right Windows")),
        ["Left Alt"] = ("Alt", "Alt"), ["Right Alt"] = ("Alt Gr", "Alt Gr"), ["Fn"] = ("Fn", "Fn"), ["Left Fn"] = ("Fn", T("Left Fn")), ["Right Fn"] = ("Fn", "Fn"),
        ["Print Screen"] = ("PrtSc", "Print Screen"), ["Scroll Lock"] = ("ScrLk", "Scroll Lock"), ["Pause/Break"] = ("Pause", "Pause"),
        ["Insert"] = ("Ins", "Insert"), ["Delete"] = ("Del", "Delete"), ["Home"] = ("Home", "Home"), ["End"] = ("End", "End"),
        ["Page Up"] = ("PgUp", "Page Up"), ["Page Down"] = ("PgDn", "Page Down"),
        ["Up Arrow"] = (Up, T("Up arrow")), ["Down Arrow"] = (Down, T("Down arrow")), ["Left Arrow"] = (Left, T("Left arrow")), ["Right Arrow"] = (Right, T("Right arrow")),
        ["Num Lock"] = ("Num", "Num Lock"), ["Number Pad Enter"] = ("Ent", T("Number pad Enter")),
        ["Media Play/Pause"] = (Play, T("Play or pause")), ["Media Next"] = (Next, T("Next track")), ["Media Previous"] = (Previous, T("Previous track")), ["Media Stop"] = (Stop, T("Stop playing")),
        ["Media Mute"] = (Mute, T("Mute")), ["Media Volume -"] = (Quieter, T("Volume down")), ["Media Volume +"] = (Louder, T("Volume up")),
    };

    [DllImport("user32")] static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32")] static extern uint MapVirtualKeyExW(uint code, uint type, IntPtr layout);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern int ToUnicodeEx(uint vk, uint scan, byte[] state, [Out] char[] text, int size, uint flags, IntPtr layout);

    public static string Cap(string led)
    {
        string k = KeyboardPlan.Clean(led);
        if (Fixed.TryGetValue(k, out var f)) return f.Cap;
        if (k.StartsWith("Number Pad ", StringComparison.OrdinalIgnoreCase)) return k[11..];
        return Printed(k) ?? (k.Length <= 5 ? k : k[..4]);
    }

    // "Ğ", "Sol Shift", "Sayı takımı 7"
    public static string Name(string led)
    {
        string k = KeyboardPlan.Clean(led);
        if (Fixed.TryGetValue(k, out var f)) return f.Name;
        if (k.StartsWith("Number Pad ", StringComparison.OrdinalIgnoreCase)) return T("Number pad ") + k[11..];
        return Printed(k) ?? k;
    }

    // null: yazı tuşu değil
    static string? Printed(string key)
    {
        if (KeyNames.ScanCode(key) is not { } scan || scan > 0xFF || (key.Length > 1 && !KeyboardPlan.LayoutOnly.Contains(key))) return null;
        try
        {
            IntPtr layout = GetKeyboardLayout(0);
            uint vk = MapVirtualKeyExW((uint)scan, 3, layout); // tarama kodu -> sanal tuş
            if (vk == 0) return null;
            var text = new char[8];
            // 4: klavye durumuna dokunma, ölü tuşlar yazmayı bozmasın; ölü tuşta -1 döner ama karakteri verir
            int n = Math.Abs(ToUnicodeEx(vk, (uint)scan, new byte[256], text, text.Length, 4, layout));
            if (n == 0 || char.IsControl(text[0]) || char.IsWhiteSpace(text[0])) return null;
            return new string(text, 0, 1).ToUpper(CultureInfo.GetCultureInfo((int)((long)layout & 0xFFFF)));
        }
        catch (CultureNotFoundException) { return null; }
    }
}
