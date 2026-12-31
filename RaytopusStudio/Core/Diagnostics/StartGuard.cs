using System.Globalization;
using System.IO;

namespace RaytopusStudio.Core.Diagnostics;

// bilgisayarı donduran cihaz her açılışta yeniden dondurmasın: dokunmadan önce iz bırakılır, Limit açılış yarım kaldıysa dokunulmaz
public sealed class StartGuard
{
    public const string SafeArg = "--safe-start";
    public const int Limit = 2;
    public static readonly TimeSpan SettleAfter = TimeSpan.FromMinutes(2);

    readonly string _file, _version;
    readonly Func<long> _nowMs;
    long? _touchedAt;

    public StartGuard(string? file = null, string? version = null, Func<long>? nowMs = null)
    {
        _file = file ?? Path.Combine(AppPaths.Data, "acilis.txt");
        _version = version ?? typeof(StartGuard).Module.ModuleVersionId.ToString("N");
        _nowMs = nowMs ?? (() => Environment.TickCount64);
        Unfinished = Read();
    }

    public int Unfinished { get; private set; }

    // false: donanıma dokunma
    public bool Begin()
    {
        if (Unfinished >= Limit)
        {
            Log.Warn("App", $"The last {Unfinished} starts did not finish: safe start, no devices are being connected");
            return false;
        }
        Touch();
        return true;
    }

    public void Retry() => Touch();

    public void Tick(bool scanned)
    {
        if (scanned && _touchedAt is { } t && _nowMs() - t >= SettleAfter.TotalMilliseconds) Finish();
    }

    // korumalı çalışmada iz kalır, yoksa sonraki açılış yine donabilir
    public void Finish()
    {
        if (_touchedAt == null) return;
        try
        {
            File.Delete(_file);
            (_touchedAt, Unfinished) = (null, 0);
        }
        catch { /* dosya kilitli olabilir, sonraki saniye yeniden denenir */ }
    }

    void Touch()
    {
        _touchedAt = _nowMs();
        // bilgisayar hemen ardından donarsa da diskte kalmalı
        try { AppPaths.WriteAtomic(_file, string.Create(CultureInfo.InvariantCulture, $"{_version} {Unfinished + 1}")); }
        catch (Exception ex) { Log.Warn("App", "Could not write the start marker, freeze protection is off for this start: " + ex.Message); }
    }

    int Read()
    {
        try
        {
            return File.Exists(_file)
                   && File.ReadAllText(_file).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var version, var count]
                   && version == _version && int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
        }
        catch { return 0; }
    }
}
