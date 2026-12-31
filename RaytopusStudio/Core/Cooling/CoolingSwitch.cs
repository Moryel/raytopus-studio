using System.IO;
using System.Text.Json;
using RaytopusStudio.Core.Diagnostics;

namespace RaytopusStudio.Core.Cooling;

// Written'ın sonunda önceki değer de durur: yazarken kapanırsa üründe ikisinden biri kalır
// Active false: eskisi geri yazıldı
public sealed record CoolingChange(int[] Before, int[] Written, bool Active = true)
{
    public bool IsOurs(IReadOnlyList<int> now) =>
        now.Count > 0 && Written.Length % now.Count == 0 && Enumerable.Range(0, Written.Length / now.Count).Any(i => Written.Skip(i * now.Count).Take(now.Count).SequenceEqual(now));

    public bool Same(CoolingChange o) => Active == o.Active && Before.SequenceEqual(o.Before) && Written.SequenceEqual(o.Written);
}

public sealed record CoolingDebt(string Text, bool NeedsAdmin);

public sealed record CoolingOutcome(string Text, bool Bad = false);

public interface ICoolingWriter
{
    // anahtar dönünce ve sonra düzenli çağrılır, o an yapılamayan sonra yapılır
    void Settle();
    CoolingDebt? Debt { get; }
    // açılınca uygulanacak seçimler
    string? Waiting { get; }
}

// eski değer donanıma yazılmadan önce diske geçer
// ayar dosyasından ayrı: yedekten dönen ayarlar denetimi açmasın
public sealed class CoolingSwitch
{
    public static string OffText => T("Cooling control is off: Raytopus leaves the speeds alone");

    sealed class Saved
    {
        public bool On { get; set; }
        public Dictionary<string, CoolingChange> Changes { get; set; } = new();
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    readonly string? _file;
    readonly object _lock = new(), _turn = new();
    readonly Dictionary<string, CoolingChange> _changes = new();
    readonly List<ICoolingWriter> _writers = new();
    List<string>? _done;
    volatile bool _on;
    long _saveAt;
    bool _behind; // disk bellekten geride

    public static string DefaultFile => Path.Combine(AppPaths.Data, "sogutma.json");

    public static IReadOnlyDictionary<string, CoolingChange> Stored(string file) => Load(file)?.Changes ?? new();

    static Saved? Load(string file)
    {
        if (!File.Exists(file) || JsonSerializer.Deserialize<Saved>(AppPaths.ReadText(file, 1)) is not { } s) return null;
        s.Changes = (s.Changes ?? new()).Where(c => c.Value is { Before: not null, Written: not null }).ToDictionary();
        return s;
    }

    public CoolingSwitch(bool on = false) => _on = on;

    // readOnly: dosyaya hiç yazılmaz
    public CoolingSwitch(string file, bool readOnly = false)
    {
        try
        {
            if (Load(file) is { } s)
            {
                if (!readOnly) foreach (var (k, c) in s.Changes) _changes[k] = c;
                _on = s.On;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Cooling", "Could not read the control state, treating it as off", ex);
            try { if (!readOnly) File.Copy(file, file + ".bozuk", overwrite: true); } catch { }
        }
        if (!readOnly) _file = file;
    }

    // dosyaya hiç dokunmaz: başka kullanıcının klasörü, yöneticinin yazmaması gereken bir yere yönlendirilmiş olabilir
    public static CoolingSwitch Borrow(string file)
    {
        var sw = new CoolingSwitch();
        try
        {
            if (Load(file) is not { } s) return sw;
            foreach (var (k, c) in s.Changes) sw._changes[k] = c;
            sw._on = s.On;
        }
        catch (Exception ex) { Log.Warn("Cooling", "Could not read another user's control state: " + ex.Message); }
        return sw;
    }

    // yazan, kendi kilidi içinde bakar
    public bool On => _on;

    public CoolingOutcome? Outcome { get; private set; }
    public Func<long> Clock { get; init; } = () => Environment.TickCount64;
    public Action<string, string> WriteFile { get; init; } = AppPaths.WriteAtomic;

    public event Action? Changed;

    public void Attach(ICoolingWriter w) { lock (_lock) _writers.Add(w); }

    ICoolingWriter[] Writers { get { lock (_lock) return _writers.ToArray(); } }

    public IReadOnlyList<CoolingDebt> Debts => Writers.Select(w => w.Debt).OfType<CoolingDebt>().ToList();
    public IReadOnlyList<string> Waiting => Writers.Select(w => w.Waiting).OfType<string>().ToList();

    // donanımla konuşur, arayüz iş parçacığından çağrılmaz
    // dönünce süren yazma kalmaz
    public string? Set(bool on, string? why = null)
    {
        lock (_turn)
        {
            if (_on == on) return null;
            var waiting = Waiting;
            if (!on) _on = false; // önce izin kalkar, kimse yeni yazmaya başlamaz
            string? problem = null;
            lock (_lock)
            {
                _saveAt = 0;
                if (!Save(on))
                {
                    // eski değerler saklanamıyorsa açılmaz
                    if (on)
                    {
                        problem = T("The settings folder can't be written to. Previous values could not be saved, so cooling control was not turned on.");
                        Outcome = new(problem, Bad: true);
                        return problem;
                    }
                    problem = T("Cooling control was turned off, but this could not be saved to disk. It will be tried again; if Raytopus is reopened before then, control may start turned on.");
                }
                _done = new();
                _on = on;
            }
            Log.Info("Cooling", (on ? "Control turned on: the chosen profiles and curves will be applied" : "Control turned off: the PC itself decides the speeds") + (why == null ? "" : " · " + why));
            foreach (var w in Writers)
            {
                try { w.Settle(); }
                catch (Exception ex) { Log.Warn("Cooling", $"{w.GetType().Name} could not follow right away, will try again: {ex.Message}"); }
            }
            lock (_lock)
            {
                Outcome = problem != null ? new(problem, Bad: true) : new(why
                    ?? (_done.Count > 0 ? string.Join(". ", _done) + "."
                    : !on ? T("There was no change for Raytopus to undo.")
                    : waiting.Count > 0 ? T("No speed has changed yet. Your saved choices will be applied as soon as they can be.")
                    : T("No speed has changed yet: you can choose a profile or curve on a product's page.")));
                _done = null;
            }
            try { Changed?.Invoke(); }
            catch (Exception ex) { Log.Error("Cooling", "Could not process the switch notification", ex); }
            return problem;
        }
    }

    public void Did(string text, bool log = true)
    {
        if (log) Log.Info("Cooling", text);
        lock (_lock) _done?.Add(text);
    }

    public CoolingChange? Change(string key) { lock (_lock) return _changes.GetValueOrDefault(key); }

    public bool Any(string prefix, bool active) { lock (_lock) return _changes.Any(c => c.Value.Active == active && c.Key.StartsWith(prefix, StringComparison.Ordinal)); }

    // donanıma yazmadan önce çağrılır; false: diske yazılamadı, donanıma da yazma
    public bool Keep(string key, CoolingChange change)
    {
        lock (_lock)
        {
            var old = _changes.GetValueOrDefault(key);
            if (old?.Same(change) == true) return true;
            _changes[key] = change;
            if (Save(_on)) return true;
            if (old != null) _changes[key] = old; else _changes.Remove(key);
            return false;
        }
    }

    // null: geri alınacak bir şey kalmadı
    public void Follow(string key, CoolingChange? change)
    {
        lock (_lock)
        {
            if (change == null ? !_changes.Remove(key) : _changes.GetValueOrDefault(key)?.Same(change) == true) return;
            if (change != null) _changes[key] = change;
            Save(_on);
        }
    }

    public void Drop(string key) => Follow(key, null);

    public void Retry() { lock (_lock) if (_behind) Save(_on); }

    bool Save(bool on)
    {
        if (_file == null) return true;
        if (Clock() < _saveAt) return false; // disk az önce reddetti
        try
        {
            WriteFile(_file, JsonSerializer.Serialize(new Saved { On = on, Changes = _changes }, Json));
            _behind = false;
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Cooling", "Could not save the control state", ex);
            _saveAt = Clock() + 10_000;
            _behind = true;
            return false;
        }
    }
}
