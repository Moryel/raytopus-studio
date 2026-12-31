using System.Runtime.InteropServices;

namespace RaytopusStudio.Core.Input;

public enum MediaAction { VolumeUp, VolumeDown, Mute, PlayPause, NextTrack, PreviousTrack }

// tuş basışı taklit edilmiyor: yönetici pencerelerinde engelleniyor, hile korumaları takılabiliyor
public static class MediaControl
{
    // beklemez; false: Windows kabuğu çalışmıyor
    public static bool Do(MediaAction action)
    {
        var shell = FindWindowW("Shell_TrayWnd", null);
        return shell != IntPtr.Zero && PostMessageW(shell, WM_APPCOMMAND, shell, new IntPtr(Command(action) << 16));
    }

    // APPCOMMAND_*
    public static int Command(MediaAction action) => action switch
    {
        MediaAction.Mute => 8, MediaAction.VolumeDown => 9, MediaAction.VolumeUp => 10,
        MediaAction.NextTrack => 11, MediaAction.PreviousTrack => 12, _ => 14,
    };

    const uint WM_APPCOMMAND = 0x0319;

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? name);
    [DllImport("user32")] static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
}
