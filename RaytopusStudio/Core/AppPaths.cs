using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using RaytopusStudio.Core.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace RaytopusStudio.Core;

// AppData kullanılmıyor: paketli (MSIX) bir programdan açılınca Windows yazılanları o programın klasörüne yönlendiriyor
public static class AppPaths
{
    // 1.0.1'e kadar programın adı Prizma Studio'ydu
    const string FolderName = ".raytopus", OldFolderName = ".prizma", OldAppDataName = "PrizmaStudio";

    static string? _data;
    static readonly Lazy<bool> _virtualized = new(() =>
        DetectRedirected(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)));

    public static string Data
    {
        get => _data ??= FromArguments() ?? DataIn(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        set => _data = value;
    }

    public static string[] DataFolders(string home) => new[] { Path.Combine(home, FolderName), Path.Combine(home, OldFolderName) };

    // taşınana kadar eskisi kullanılır
    public static string DataIn(string home) => DataFolders(home).FirstOrDefault(Directory.Exists) ?? Path.Combine(home, FolderName);

    // başka kopya açık değilken çağrılmalı
    public static void MoveOldData()
    {
        if (FromArguments() != null || !MoveOldData(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))) return;
        _data = null;
        Log.Info("Settings", $"The data folder was renamed: {OldFolderName} → {FolderName}");
    }

    // klasörde açık dosya varsa Windows taşımıyor, sonraki açılışta yeniden denenir
    public static bool MoveOldData(string home, int attempts = 5)
    {
        string old = Path.Combine(home, OldFolderName);
        for (int left = attempts; DataIn(home) == old; Thread.Sleep(100))
        {
            try
            {
                Directory.Move(old, Path.Combine(home, FolderName));
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (--left > 0) continue;
                Log.Warn("Settings", $"The data folder could not be moved to its new name, still using {OldFolderName}: {ex.Message}");
                break;
            }
        }
        return false;
    }

    public static string Settings => Path.Combine(Data, "ayarlar.json");
    public static string Backups => Path.Combine(Data, "yedek");
    public static string Logs => Path.Combine(Data, "logs");
    public static string Definitions => Path.Combine(Data, "cihazlar");

    public static bool IsVirtualized => _virtualized.Value;

    static readonly Lazy<string[]> _home = new(() => Spellings(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

    // günlük başkasına gönderilebilir, yolda kullanıcı adı geçmesin
    public static string HideUser(string text) => HideUser(text, _home.Value);

    public static string HideUser(string text, IEnumerable<string> home)
    {
        foreach (var h in home) text = text.Replace(h, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    // uzun ve 8.3 ad; \, \\ ve /
    public static string[] Spellings(string folder)
    {
        folder = folder.TrimEnd('\\');
        if (folder.Length < 4) return Array.Empty<string>(); // "C:" gibi
        var shortName = new StringBuilder(260);
        if (GetShortPathNameW(folder, shortName, (uint)shortName.Capacity) is 0 or > 259) shortName.Clear();
        return new[] { folder, shortName.ToString() }.Where(f => f.Length > 0)
            .SelectMany(f => new[] { f, f.Replace(@"\", @"\\"), f.Replace('\\', '/') }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetShortPathNameW(string longPath, StringBuilder shortPath, uint size);

    public static List<string> OldSettingsFiles(string? roaming = null, string? local = null)
    {
        roaming ??= Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        local ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var found = new List<string>();
        void Add(string folder)
        {
            try
            {
                var f = Path.Combine(folder, OldAppDataName, "ayarlar.json");
                if (File.Exists(f)) found.Add(f);
            }
            catch { }
        }
        Add(roaming);
        try
        {
            var packages = Path.Combine(local, "Packages");
            if (Directory.Exists(packages))
                foreach (var p in Directory.EnumerateDirectories(packages)) Add(Path.Combine(p, "LocalCache", "Roaming"));
        }
        catch { }
        return found.OrderByDescending(f => { try { return File.GetLastWriteTimeUtc(f); } catch { return DateTime.MinValue; } }).ToList();
    }

    static string? FromArguments()
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "--data");
        return i >= 0 && i + 1 < args.Length ? Path.GetFullPath(args[i + 1]) : null;
    }

    public static bool DetectRedirected(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, $"raytopus-{Guid.NewGuid():N}.tmp");
            using var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return IsPackagePath(FinalPath(fs.SafeFileHandle));
        }
        catch { return false; }
    }

    public static bool IsPackagePath(string path) =>
        path.Contains(@"\Packages\", StringComparison.OrdinalIgnoreCase) && path.Contains(@"\LocalCache\", StringComparison.OrdinalIgnoreCase);

    static string FinalPath(SafeFileHandle h)
    {
        var sb = new StringBuilder(1024);
        uint n = GetFinalPathNameByHandle(h, sb, (uint)sb.Capacity, 0);
        return n == 0 ? "" : sb.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

    // File.Move hedefi okuyan varken çalışmıyor
    static bool ReplaceOpenFile(string from, string to)
    {
        const uint Delete = 0x00010000, Synchronize = 0x00100000, ShareAll = 7, OpenExisting = 3;
        const int FileRenameInfoEx = 22, ReplaceIfExists = 1, PosixSemantics = 2;
        try
        {
            using var h = CreateFileW(from, Delete | Synchronize, ShareAll, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (h.IsInvalid) return false;
            // FILE_RENAME_INFO: Flags 4, dolgu 4, RootDirectory 8, FileNameLength 4, FileName
            var name = Encoding.Unicode.GetBytes(Path.GetFullPath(to));
            int size = 20 + name.Length + 2;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                for (int i = 0; i < size; i++) Marshal.WriteByte(buf, i, 0);
                Marshal.WriteInt32(buf, 0, ReplaceIfExists | PosixSemantics);
                Marshal.WriteInt32(buf, 16, name.Length);
                Marshal.Copy(name, 0, buf + 20, name.Length);
                return SetFileInformationByHandle(h, FileRenameInfoEx, buf, (uint)size);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle h, int infoClass, IntPtr info, uint size);

    public static string ReadText(string path, int maxMb)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length > maxMb * 1024L * 1024) throw new InvalidDataException(T($"The file is larger than {maxMb} MB"));
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }

    // yönetici izni olmayan program burayı değiştiremez
    public static bool IsProtected(string file) =>
        new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }.Select(Environment.GetFolderPath)
            .Any(f => f.Length > 0 && Path.GetFullPath(file).StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    // yazarken elektrik kesilse de yarım dosya kalmaz
    public static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var bytes = new UTF8Encoding(false).GetBytes(text);
                    fs.Write(bytes);
                    fs.Flush(flushToDisk: true);
                }
                if (!ReplaceOpenFile(tmp, path)) File.Move(tmp, path, overwrite: true);
                return;
            }
            // virüs tarayıcısı bir an kilitleyebiliyor
            catch (Exception ex) when (attempt < 4 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(40 * (attempt + 1)); }
        }
    }
}
