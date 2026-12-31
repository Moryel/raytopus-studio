namespace RaytopusStudio.Core.Control;

// hafıza yaklaşık 10.000 yazmaya dayanıyor: duran renk yeniden yazılmaz, art arda en çok Burst, sonra saatte bir
public sealed class MemoryGuard
{
    public const int Burst = 40;
    public const double HoursPerWrite = 1;

    sealed class Entry
    {
        public (int Mode, Rgb Color)? Shown;
        public double Left = Burst;
        public long At;
        public bool Warned;
    }

    readonly Dictionary<string, Entry> _all = new();
    readonly Func<long> _nowMs;

    public MemoryGuard(Func<long>? nowMs = null) => _nowMs = nowMs ?? (() => Environment.TickCount64);

    public bool Shows(RgbDevice d, int mode, Rgb color)
    {
        lock (_all) return _all.TryGetValue(d.Key, out var e) && e.Shown == (mode, color);
    }

    // false: hak kalmadı
    public bool Spend(RgbDevice d)
    {
        lock (_all)
        {
            long now = _nowMs();
            if (!_all.TryGetValue(d.Key, out var e)) _all[d.Key] = e = new Entry { At = now };
            e.Left = Math.Min(Burst, e.Left + (now - e.At) / (HoursPerWrite * 3_600_000));
            e.At = now;
            if (e.Left >= Burst / 2) e.Warned = false;
            if (e.Left < 1)
            {
                if (!e.Warned) Diagnostics.Log.Warn("OpenRGB", $"{d.Name}: the color changes too often; to protect the product's permanent memory it will now be written at most once an hour");
                e.Warned = true;
                return false;
            }
            e.Left--;
            return true;
        }
    }

    public void Written(RgbDevice d, int mode, Rgb color)
    {
        lock (_all)
        {
            if (!_all.TryGetValue(d.Key, out var e)) _all[d.Key] = e = new Entry { At = _nowMs() };
            e.Shown = (mode, color);
        }
    }

    public void Forget(RgbDevice d)
    {
        lock (_all) if (_all.TryGetValue(d.Key, out var e)) e.Shown = null;
    }

    public void ForgetAll()
    {
        lock (_all) foreach (var e in _all.Values) e.Shown = null;
    }
}
