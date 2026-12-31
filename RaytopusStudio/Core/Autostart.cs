using Microsoft.Win32;
using RaytopusStudio.Core.Diagnostics;

namespace RaytopusStudio.Core;

public enum AutostartState
{
    On,
    Off,
    // Görev Yöneticisi'nden kapatılmış, üzerine yazılmaz
    DisabledInTaskManager,
    // paketli bir programın içinden açıldı, yazılan gerçek kayıt defterine gitmiyor
    Unavailable,
}

public static class Autostart
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    public const string ValueName = "RaytopusStudio";
    // 1.0.1'e kadar programın adı Prizma Studio'ydu
    public const string OldValueName = "PrizmaStudio";
    public const string TrayArg = "--tray";

    public static string Command(string exe) => $"\"{exe}\" {TrayArg}";

    public static string? Current(string keyPath = RunKey, string name = ValueName)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(keyPath);
            return k?.GetValue(name) as string;
        }
        catch { return null; }
    }

    public static AutostartState State(string keyPath = RunKey, string approvedPath = ApprovedKey, bool? virtualized = null)
    {
        if (virtualized ?? AppPaths.IsVirtualized) return AutostartState.Unavailable;
        if (Current(keyPath) == null) return AutostartState.Off;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(approvedPath);
            if (k?.GetValue(ValueName) is byte[] { Length: > 0 } b && (b[0] & 1) == 1) return AutostartState.DisabledInTaskManager;
        }
        catch { }
        return AutostartState.On;
    }

    public static bool Sync(bool enabled, string exe, string keyPath = RunKey, string approvedPath = ApprovedKey, bool? virtualized = null)
    {
        if (virtualized ?? AppPaths.IsVirtualized)
        {
            Log.Warn("Startup", "Raytopus was opened from inside another program; the Windows startup entry can't be written from here. It is made on its own once Raytopus is opened directly (from its shortcut).");
            return false;
        }
        try
        {
            string want = Command(exe);
            string? now = Current(keyPath);
            bool renamed = Current(keyPath, OldValueName) != null, right = now == (enabled ? want : null);
            if (right && !renamed) return false;
            using var k = Registry.CurrentUser.CreateSubKey(keyPath, writable: true);
            if (renamed)
            {
                KeepChoice(approvedPath);
                k.DeleteValue(OldValueName, throwOnMissingValue: false);
                Log.Info("Startup", "Removed the startup entry written under the old name");
            }
            if (right) return true;
            if (enabled)
            {
                k.SetValue(ValueName, want);
                Log.Info("Startup", now == null ? $"Start with Windows turned on: {want}" : $"Start with Windows path updated: {now} → {want}");
            }
            else
            {
                k.DeleteValue(ValueName, throwOnMissingValue: false);
                Log.Info("Startup", "Start with Windows turned off");
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Startup", "Could not write to the registry: " + ex.Message);
            return false;
        }
    }

    // Görev Yöneticisi'nden kapatılmış olan yeni adıyla da kapalı kalır
    static void KeepChoice(string approvedPath)
    {
        using var k = Registry.CurrentUser.OpenSubKey(approvedPath, writable: true);
        if (k?.GetValue(OldValueName) is not byte[] choice) return;
        k.SetValue(ValueName, choice);
        k.DeleteValue(OldValueName, throwOnMissingValue: false);
    }
}
