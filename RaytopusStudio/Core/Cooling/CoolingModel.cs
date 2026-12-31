namespace RaytopusStudio.Core.Cooling;

public enum SensorKind { Temperature, Rpm, Duty, Load }

public enum SafetyTier
{
    // ek sürücü yok
    Safe,
    // bazı hile korumalarıyla çakışır
    KernelDriver,
}

public sealed record CoolingSensor(string Id, string Name, SensorKind Kind, double Value)
{
    public string Unit => Kind switch { SensorKind.Temperature => "°C", SensorKind.Rpm => "RPM", _ => "%" };
    public string Text => Kind switch
    {
        SensorKind.Temperature => $"{Value:0.0} °C",
        SensorKind.Rpm => $"{Value:0} RPM",
        _ => Percent(Value),
    };
}

public sealed record CoolingChannel(string Id, string Name, bool IsPump, double? Rpm, double? Duty, string Control)
{
    public IReadOnlyList<(double Temp, double Duty)>? Curve { get; init; }
}

public sealed class CoolingDevice
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Source { get; init; }
    public SafetyTier Tier { get; init; } = SafetyTier.Safe;
    public List<CoolingSensor> Sensors { get; init; } = new();
    public List<CoolingChannel> Channels { get; init; } = new();
    public string? Note { get; init; }

    public bool IsGpu => Id.StartsWith("nv:", StringComparison.Ordinal);
    public bool IsKraken => Id == "kraken";
    public bool IsBoard => Id == "asus-bios";
    public CoolingSensor? Temperature => Sensors.FirstOrDefault(s => s.Kind == SensorKind.Temperature);
}

// Poll arka plandan çağrılır, hata atmamalı
public interface ICoolingProvider : IDisposable
{
    string Name { get; }
    string Status { get; }
    double IntervalSeconds { get; }
    IReadOnlyList<CoolingDevice> Poll();
    // BIOS gibi: ayrı görevde okunur, fan denetimini bekletmez
    bool Slow => false;
    // fanın hızı bu okumaya bağlı
    bool Driving => false;
}

public sealed class CoolingService : IDisposable
{
    public const int HistorySeconds = 180;

    readonly List<ICoolingProvider> _providers;
    readonly Dictionary<ICoolingProvider, (DateTime Next, IReadOnlyList<CoolingDevice> Last)> _state = new();
    readonly HashSet<ICoolingProvider> _reading = new();
    readonly Dictionary<string, Queue<double>> _history = new();
    readonly object _lock = new();
    Thread? _thread;
    volatile bool _stop;

    public IReadOnlyList<CoolingDevice> Devices { get; private set; } = Array.Empty<CoolingDevice>();
    public IReadOnlyList<ICoolingProvider> Providers => _providers;
    public bool Started => _thread != null;

    public event Action? Updated;

    public CoolingService(IEnumerable<ICoolingProvider> providers) => _providers = providers.ToList();

    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Cooling reader", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public double[] History(string key)
    {
        lock (_lock) return _history.TryGetValue(key, out var q) ? q.ToArray() : Array.Empty<double>();
    }

    public bool Reads(ICoolingProvider p)
    {
        lock (_lock) return _state.TryGetValue(p, out var s) && s.Last.Count > 0;
    }

    void Read(ICoolingProvider p)
    {
        var now = DateTime.UtcNow;
        IReadOnlyList<CoolingDevice> list;
        try { list = p.Poll(); }
        catch (Exception ex)
        {
            list = Array.Empty<CoolingDevice>();
            Diagnostics.Log.Warn("Cooling · " + p.Name + " error", ex.GetType().Name + ": " + ex.Message);
        }
        string status;
        try { status = p.Status; } catch { status = "?"; }
        Diagnostics.Log.State("Cooling · " + p.Name, status);
        lock (_lock)
        {
            _state[p] = (now.AddSeconds(Math.Max(0.5, p.IntervalSeconds)), list);
            _reading.Remove(p);
        }
    }

    void Loop()
    {
        while (!_stop)
        {
            var now = DateTime.UtcNow;
            foreach (var p in _providers)
            {
                lock (_lock)
                    if (_state.TryGetValue(p, out var st) && now < st.Next || p.Slow && !_reading.Add(p)) continue;
                if (p.Slow) Task.Run(() => Read(p));
                else Read(p);
            }
            // düşük öncelikli iş parçacığı dolu işlemcide saniyelerce sıra bekleyebiliyor
            var priority = _providers.Any(p => p.Driving) ? ThreadPriority.AboveNormal : ThreadPriority.BelowNormal;
            if (Thread.CurrentThread.Priority != priority) Thread.CurrentThread.Priority = priority;
            List<CoolingDevice> all;
            lock (_lock)
            {
                all = _providers.SelectMany(p => _state.TryGetValue(p, out var s) ? s.Last : Array.Empty<CoolingDevice>()).ToList();
                foreach (var d in all)
                    foreach (var s in d.Sensors.Where(s => s.Kind == SensorKind.Temperature))
                    {
                        var key = d.Id + "/" + s.Id;
                        if (!_history.TryGetValue(key, out var q)) _history[key] = q = new Queue<double>();
                        q.Enqueue(s.Value);
                        while (q.Count > HistorySeconds) q.Dequeue();
                    }
            }
            Devices = all;
            try { Updated?.Invoke(); }
            catch (Exception ex) { Diagnostics.Log.Error("Cooling", "The update event failed", ex); }
            for (int i = 0; i < 10 && !_stop; i++) Thread.Sleep(100);
        }
    }

    public void Dispose()
    {
        _stop = true;
        _thread?.Join(1500);
        foreach (var p in _providers) { try { p.Dispose(); } catch { } }
    }
}
