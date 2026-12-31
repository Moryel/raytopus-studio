using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using Microsoft.Win32;
using RaytopusStudio.Core.Diagnostics;

namespace RaytopusStudio.Core.Updates;

public enum UpdateState { None, Checking, Latest, Available, Downloading, Installing }

public enum SetupScope { None, User, Machine }

public sealed class Updater : IDisposable
{
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{E01F4A26-EF26-45BF-84D3-C26FA9B7E20E}_is1";
    static readonly TimeSpan Every = TimeSpan.FromDays(1);

    readonly HttpClient _http;
    readonly Version _current;
    readonly CancellationTokenSource _closing = new();

    public Updater(Version current, HttpMessageHandler? handler = null)
    {
        _current = current;
        _http = new(handler ?? new SocketsHttpHandler { UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15) }) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = Release.MaxJson };
        // GitHub adsız isteği reddediyor
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("RaytopusStudio");
    }

    public string Folder { get; init; } = Path.Combine(AppPaths.Data, "guncelleme");
    public SetupScope Scope { get; init; }
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(30);
    public Func<ProcessStartInfo, Process?> Launch { get; init; } = Process.Start;

    public UpdateState State { get; private set; }
    public Version? Newer { get; private set; }
    public Release? Found { get; private set; }
    public string? Error { get; private set; }
    public double Progress { get; private set; }
    public bool Busy => State is UpdateState.Checking or UpdateState.Downloading or UpdateState.Installing;

    // çağıran iş parçacığında
    public event Action? Changed;

    // saat geri alınmışsa da bakılır
    public static bool IsDue(DateTime? last, DateTime now) => last is not { } t || now - t >= Every || t > now;

    // son denetlemede bulunan, yeniden sorulmadan
    public void Remember(string? version)
    {
        if (Release.ParseVersion(version) is { } v && v > _current) (Newer, State) = (v, UpdateState.Available);
    }

    void Set(UpdateState state, string? error = null)
    {
        (State, Error) = (state, error);
        Changed?.Invoke();
    }

    UpdateState Resting => Newer != null ? UpdateState.Available : UpdateState.None;

    // GitHub'dan cevap geldiyse true
    public async Task<bool> CheckAsync()
    {
        if (Busy) return false;
        Set(UpdateState.Checking);
        bool answered = false;
        try
        {
            await ReadLatestAsync(() => answered = true);
            Log.Info("Updates", Newer != null ? $"Version {Newer} is available" : "This is the latest version");
            Set(Newer != null ? UpdateState.Available : UpdateState.Latest);
        }
        catch (Exception ex) when (Expected(ex))
        {
            Log.Warn("Updates", "Could not check for updates: " + ex.Message);
            Set(Resting, T("Could not check for updates: ") + Reason(ex));
        }
        return answered;
    }

    async Task ReadLatestAsync(Action? answered = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        limit.CancelAfter(Patience);
        using var reply = await _http.GetAsync(Release.Latest, limit.Token);
        answered?.Invoke();
        reply.EnsureSuccessStatusCode();
        var latest = Release.Parse(await reply.Content.ReadAsStringAsync(limit.Token), Language.Current);
        (Found, Newer) = latest.Version > _current ? (latest, latest.Version) : (null, null);
    }

    public async Task InstallAsync()
    {
        if (Busy || Newer == null) return;
        Progress = 0;
        Set(UpdateState.Downloading);
        try
        {
            await ReadLatestAsync();
            if (Found is not { } release) { Set(UpdateState.Latest); return; }
            Clean();
            // boş klasör: yanına konan bir DLL kurulumla birlikte yüklenmesin
            string file = Path.Combine(Folder, Guid.NewGuid().ToString("N"), release.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await DownloadAsync(release, file);
            using var locked = await OpenCheckedAsync(release, file);
            Log.Info("Updates", $"The setup for {release.Version} was downloaded and checked, starting it");
            Set(UpdateState.Installing);
            using var setup = Launch(new(file, Arguments(Scope, Language.Current)) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file)! })
                ?? throw new IOException("the setup did not start");
            // kurulum Raytopus'u kapatır; buradan sonrası yalnızca kurulmadıysa çalışır
            await setup.WaitForExitAsync(_closing.Token);
            Log.Warn("Updates", $"The setup closed without updating (code {setup.ExitCode})");
            Set(Resting, T("The update was not installed. Raytopus is still on the old version."));
        }
        catch (Exception ex) when (Expected(ex))
        {
            Log.Warn("Updates", "Could not update: " + ex.Message);
            Set(Resting, T("Could not update: ") + Reason(ex));
        }
        if (!_closing.IsCancellationRequested) Clean();
    }

    async Task DownloadAsync(Release release, string file)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        stall.CancelAfter(Patience);
        using var reply = await _http.GetAsync(release.Setup, HttpCompletionOption.ResponseHeadersRead, stall.Token);
        reply.EnsureSuccessStatusCode();
        await using var from = await reply.Content.ReadAsStreamAsync(stall.Token);
        await using var to = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[128 * 1024];
        long total = 0;
        for (int n; (n = await from.ReadAsync(buffer, stall.Token)) > 0; stall.CancelAfter(Patience))
        {
            if ((total += n) > release.Size) throw new InvalidDataException(T("the downloaded file does not match the one on GitHub"));
            await to.WriteAsync(buffer.AsMemory(0, n), stall.Token);
            double now = Math.Floor(total * 100.0 / release.Size) / 100;
            if (now == Progress) continue;
            Progress = now;
            Changed?.Invoke();
        }
    }

    // dosya kurulum başlayana kadar kilitli kalır, denetlendikten sonra değiştirilemez
    static async Task<FileStream> OpenCheckedAsync(Release release, string file)
    {
        var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (fs.Length != release.Size || Convert.ToHexStringLower(await SHA256.HashDataAsync(fs)) != release.Sha256)
                throw new InvalidDataException(T("the downloaded file does not match the one on GitHub"));
            return fs;
        }
        catch { fs.Dispose(); throw; }
    }

    // /update=1: kurulum bitince Raytopus'u açar
    public static string Arguments(SetupScope scope, string language) =>
        $"/SILENT /NORESTART /SP- {(scope == SetupScope.User ? "/CURRENTUSER" : "/ALLUSERS")} /LANG={language} /update=1";

    // kurulu olmayan kopya kendini güncelleyemez
    public static SetupScope InstalledFor(string folder)
    {
        if (AppPaths.IsVirtualized) return SetupScope.None;
        foreach (var (hive, scope) in new[] { (RegistryHive.CurrentUser, SetupScope.User), (RegistryHive.LocalMachine, SetupScope.Machine) })
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var key = root.OpenSubKey(UninstallKey);
                if (key?.GetValue("InstallLocation") is string at && at.Length > 0 && Same(at, folder)) return scope;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { }
        return SetupScope.None;
    }

    static bool Same(string a, string b) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    // kurulum sürerken silinemez, sonraki açılışta silinir
    public void Clean()
    {
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static bool Expected(Exception ex) => ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception;

    static string Reason(Exception ex) => ex switch
    {
        Win32Exception { NativeErrorCode: 1223 } => T("Windows was not given permission."),
        OperationCanceledException => T("GitHub did not answer in time."),
        HttpRequestException { StatusCode: { } code } => T($"GitHub answered with error {(int)code}."),
        HttpRequestException => T("GitHub could not be reached. Check your internet connection."),
        _ => ex.Message,
    };

    public void Dispose()
    {
        _closing.Cancel();
        _http.Dispose();
    }
}
