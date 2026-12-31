using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Diagnostics;

namespace RaytopusStudio.Core.Native;

// liste yöneticinin iş parçacığında değişir, Submit ışık döngüsünden çağrılır
public sealed class NativeBackend : IDisposable
{
    sealed record Entry(NativeCandidate Source, RgbDevice Device, NativeWorker Worker);

    // yerinde değişmez, yenisi konur: ışık döngüsü kilitsiz okuyor
    volatile Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    // kanalını henüz kapatmamış göndericiler, aynı cihaz dönerse beklenir
    readonly Dictionary<string, NativeWorker> _leaving = new(StringComparer.OrdinalIgnoreCase);
    IReadOnlyList<NativeCandidate> _found = Array.Empty<NativeCandidate>();

    public IReadOnlyList<RgbDevice> Devices { get; private set; } = Array.Empty<RgbDevice>();

    // null: düzeldi; gönderici iş parçacığından
    public event Action<RgbDevice, string?>? FaultChanged;
    // gönderici iş parçacığından
    public event Action<RgbDevice, string?>? NoticeChanged;

    public IReadOnlyList<(RgbDevice Device, BatteryReading Battery)> Batteries
    {
        get
        {
            var list = new List<(RgbDevice, BatteryReading)>();
            foreach (var e in _entries.Values)
                if (e.Worker.Battery is { } battery) list.Add((e.Device, battery));
            return list;
        }
    }
    public event Action? BatteryRead;

    // değişmeyen cihaza dokunulmaz, ışık kesilmez
    public bool Apply(IReadOnlyList<NativeCandidate> found, Func<RgbDevice, IReadOnlyDictionary<string, int>?>? sizes,
        Action<IReadOnlyList<RgbDevice>>? identified = null)
    {
        _found = found;
        var described = found.Select(c => (Source: c, Device: c.Describe(null))).ToList();
        RgbDevice.AssignDuplicates(described.Select(x => x.Device));
        identified?.Invoke(described.Select(x => x.Device).ToList());

        var old = _entries;
        var next = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        var devices = new List<RgbDevice>();
        bool changed = false;
        foreach (var (source, plain) in described)
        {
            var d = plain;
            if (sizes?.Invoke(plain) is { Count: > 0 } s)
            {
                d = source.Describe(s);
                d.Duplicate = plain.Duplicate;
            }
            old.TryGetValue(source.Path, out var prev);
            if (prev != null && SameDevice(prev.Device, d))
            {
                next[source.Path] = prev;
                devices.Add(prev.Device);
                continue;
            }
            prev?.Worker.Stop(ExitBehavior.Keep);
            next[source.Path] = new Entry(source, d, CreateWorker(source, d, prev?.Worker ?? _leaving.GetValueOrDefault(source.Path)));
            devices.Add(d);
            changed = true;
        }
        foreach (var path in _leaving.Where(l => !l.Value.IsAlive).Select(l => l.Key).ToList()) _leaving.Remove(path);
        foreach (var (path, gone) in old)
        {
            if (next.ContainsKey(path)) continue;
            gone.Worker.Stop(ExitBehavior.Keep);
            _leaving[path] = gone.Worker;
            changed = true;
        }
        _entries = next;
        Devices = devices;
        if (changed)
            Log.State("Direct USB", devices.Count == 0 ? "no devices" : string.Join(", ", devices.Select(d => $"{d.Name} ({d.ColorCount} LED)")));
        return changed;
    }

    // ayrı metot: Apply içinde olsa eski göndericiler bellekte kalıyor
    NativeWorker CreateWorker(NativeCandidate source, RgbDevice device, NativeWorker? previous) =>
        new(device.Name, () => source.Open(device), e => FaultChanged?.Invoke(device, e), previous, () => BatteryRead?.Invoke(), n => NoticeChanged?.Invoke(device, n));

    public bool ApplySizes(Func<RgbDevice, IReadOnlyDictionary<string, int>?>? sizes) => Apply(_found, sizes);

    static bool SameDevice(RgbDevice a, RgbDevice b) =>
        a.Key == b.Key && a.ColorCount == b.ColorCount && a.Zones.Select(z => (z.Name, z.LedCount, z.LedsMax)).SequenceEqual(b.Zones.Select(z => (z.Name, z.LedCount, z.LedsMax)));

    public void SetTargets(IEnumerable<(RgbDevice Device, ControlDecision Decision)> targets)
    {
        var map = new Dictionary<string, ControlDecision>(StringComparer.OrdinalIgnoreCase);
        foreach (var (d, dec) in targets)
            if (d.Backend == DeviceBackend.Native) map[d.BackendId] = dec;
        foreach (var (path, e) in _entries)
        {
            map.TryGetValue(path, out var dec);
            if (dec is { Sends: true, Via: null } && e.Device.ColorCount > 0) e.Worker.Drive(dec.Kind == ControlKind.Live ? dec.Fps : DeviceRules.UsbFps);
            else e.Worker.Idle(restore: dec?.Kind == ControlKind.Off);
        }
    }

    public void Submit(RgbDevice d, Rgb[] frame)
    {
        if (_entries.TryGetValue(d.BackendId, out var e) && frame.Length == e.Device.ColorCount) e.Worker.Submit(frame);
    }

    // gönderici çalışmaya devam eder, cihaz kendi moduna dönmez
    public void Blackout(int timeoutMs = 400)
    {
        var all = _entries.Values.ToList();
        Parallel.ForEach(all, e => e.Worker.Flush(new Rgb[e.Device.ColorCount], timeoutMs));
    }

    public void Reopen()
    {
        foreach (var e in _entries.Values) e.Worker.Reopen();
    }

    public IEnumerable<(RgbDevice Device, long Frames, long Opens)> Stats() =>
        _entries.Values.Select(e => (e.Device, e.Worker.Frames, e.Worker.Opens));

    public void Shutdown(ExitBehavior behavior, int timeoutMs = 1500)
    {
        var all = _entries.Values.ToList();
        _entries = new(StringComparer.OrdinalIgnoreCase);
        Devices = Array.Empty<RgbDevice>();
        foreach (var e in all) e.Worker.Stop(behavior);
        long start = Environment.TickCount64;
        foreach (var e in all) e.Worker.Join((int)Math.Max(0, timeoutMs - (Environment.TickCount64 - start)));
    }

    public void Dispose() => Shutdown(ExitBehavior.Keep);
}