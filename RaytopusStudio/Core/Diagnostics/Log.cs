using System.Globalization;
using System.IO;
using System.Text;

namespace RaytopusStudio.Core.Diagnostics;

// aynı mesaj art arda yazılmaz; 7 günden eski dosya silinir, bir gün en çok 5 MB
public static class Log
{
    public const int KeepDays = 7;
    const int MaxMessage = 16_000;
    public const long MaxBytesPerDay = 5 * 1024 * 1024;
    public static readonly TimeSpan ErrorRepeat = TimeSpan.FromMinutes(1);

    static readonly object _lock = new();
    static readonly Dictionary<string, string> _lastBySource = new();
    static readonly Dictionary<string, (DateTime Written, int Skipped)> _errors = new();
    static string? _folder;
    static bool _cleaned;

    public static int ErrorCount { get; private set; }

    public static string Folder
    {
        get => _folder ??= AppPaths.Logs;
        set { lock (_lock) { _folder = value; _cleaned = false; _lastBySource.Clear(); _errors.Clear(); } }
    }

    public static string TodayPath => Path.Combine(Folder, $"raytopus-{DateTime.Now:yyyyMMdd}.log");

    public static void Info(string source, string message) => Write("INFO", source, message, dedupe: true);
    public static void Warn(string source, string message) => Write("WARN", source, message, dedupe: true);

    public static void Error(string source, string message, Exception? ex = null)
    {
        try
        {
            int skipped = 0;
            lock (_lock)
            {
                ErrorCount++;
                var key = $"{source}|{message}|{ex?.GetType().Name}";
                if (_errors.TryGetValue(key, out var e) && DateTime.UtcNow - e.Written < ErrorRepeat)
                {
                    _errors[key] = (e.Written, e.Skipped + 1);
                    return;
                }
                skipped = e.Skipped;
                if (_errors.Count > 200) _errors.Clear();
                _errors[key] = (DateTime.UtcNow, 0);
            }
            string text = ex == null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}";
            if (skipped > 0) text += $"{Environment.NewLine}(the same error happened {skipped} more times meanwhile)";
            Write("ERROR", source, text, dedupe: false);
        }
        catch { }
    }

    public static void State(string source, string state) => Write("STATE", source, state, dedupe: true);

    static void Write(string level, string source, string message, bool dedupe)
    {
        try
        {
            message = Clean(AppPaths.HideUser(message));
            lock (_lock)
            {
                if (dedupe)
                {
                    if (_lastBySource.TryGetValue(source, out var last) && last == message) return;
                    _lastBySource[source] = message;
                }
                Directory.CreateDirectory(Folder);
                if (!_cleaned) { _cleaned = true; Cleanup(); }
                var path = TodayPath;
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > MaxBytesPerDay) return;
                File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {level,-5} [{source}] {message}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch { /* günlük yazılamıyorsa uygulama yine çalışsın */ }
    }

    // cihaz adı gibi dışarıdan gelen metin sahte satır yazdıramasın
    static string Clean(string text)
    {
        if (text.Length > MaxMessage) text = text[..MaxMessage] + "…";
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c == '\n') sb.Append(Environment.NewLine).Append("    ");
            else if (c != '\r') sb.Append(char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? ' ' : c);
        }
        return sb.ToString();
    }

    static void Cleanup()
    {
        try
        {
            var limit = DateTime.Now.Date.AddDays(-KeepDays);
            foreach (var f in Directory.GetFiles(Folder, "*.log"))
                if (File.GetLastWriteTime(f) < limit) File.Delete(f);
        }
        catch { }
    }
}
