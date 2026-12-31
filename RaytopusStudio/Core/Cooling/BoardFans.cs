using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Peripherals;

namespace RaytopusStudio.Core.Cooling;

// eğri: üç nokta, °C ve %
public sealed record BoardFan(byte Socket, string Mode, string Profile, IReadOnlyList<int>? Curve);

public interface IFanBios
{
    IReadOnlyList<BoardFan> Fans { get; }
    event Action? Polled;
    // 0: tamam
    uint SetCurve(BoardFan fan, IReadOnlyList<int> points);
}

// yalnızca BIOS'ta Manual olan soketin eğrisi değişir; yanlış çalışma biçimi (PWM / DC) fanı durdurabilir
public sealed class BoardFans : ISettingsSource, ICoolingWriter
{
    public const int Floor = 20, FullFrom = 75;
    const int Points = 3, RetryMs = 30_000;

    readonly IFanBios _bios;
    readonly CoolingSwitch _switch;
    readonly object _lock = new();
    long _retryAt;
    string? _refused;
    bool? _seen;    // anahtarın son görülen durumu

    public bool ReadOnly { get; init; }
    public Func<bool> Allowed { get; init; } = () => true;
    public Func<long> Clock { get; init; } = () => Environment.TickCount64;

    public BoardFans(IFanBios bios, CoolingSwitch sw)
    {
        (_bios, _switch) = (bios, sw);
        sw.Attach(this);
        bios.Polled += Settle; // o an yazılamayan eğri yeniden denenir
    }

    static string Key(BoardFan f) => $"board|fan.{f.Socket}";
    // defter kullanıcının klasöründe, bozulmuş ya da değiştirilmiş olabilir
    static readonly DeviceOption Safe = new()
    {
        Id = "", Group = "", Name = "", Kind = OptionKind.Curve, Value = Array.Empty<int>(), Min = Floor, MinCount = Points, MaxCount = Points, FullFrom = FullFrom,
    };
    static bool Sane(int[] c) => c.Length == 2 * Points && c.All(v => v is >= 0 and <= 100) && c[5] >= Floor
        && c[0] <= c[2] && c[2] <= c[4] && c[1] <= c[3] && c[3] <= c[5];

    static bool Manual(BoardFan f) => f.Profile.Contains("MANUAL", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<DeviceOption> Read() => _bios.Fans.Where(f => f.Curve is { Count: 2 * Points }).Select(f => new DeviceOption
    {
        Id = $"fan.{f.Socket}", Group = T($"Fan header {f.Socket + 1}"), Name = T("Fan curve"), Kind = OptionKind.Curve, Value = f.Curve!,
        Min = Floor, MinCount = Points, MaxCount = Points, FullFrom = FullFrom, Stored = true,
        Help = T($"Power by the temperature the motherboard reads. At least {Floor}%, always 100% at {FullFrom} °C and above."),
        Confirm = T("The fan curve will be written to the motherboard's BIOS and take effect right away. The current curve is saved; it is written back when you turn off cooling control."),
        Locked = !_switch.On ? T("Cooling control is off: the curves in the motherboard's BIOS decide the fan speeds. Raytopus is only monitoring.")
            : Manual(f) ? null
            : T($"This header uses the \"{(f.Profile.Length > 0 ? f.Profile : "?")}\" profile in the BIOS. To use your own curve, set the profile to Manual on the BIOS Q-Fan screen."),
        Fix = _switch.On ? OptionFix.None : OptionFix.Cooling,
    }).ToList();

    public string? Write(DeviceOption o, IReadOnlyList<int> v)
    {
        if (ReadOnly) return T("A test run does not write to the BIOS");
        lock (_lock)
        {
            if (!_switch.On) return CoolingSwitch.OffText;
            if (_bios.Fans.FirstOrDefault(f => $"fan.{f.Socket}" == o.Id) is not { Curve: { } curve } fan) return T("Fan header not found");
            string key = Key(fan);
            // soketteki eğri bizim değilse BIOS'ta değiştirilmiştir, eskisi odur
            var ours = _switch.Change(key) is { Active: true } old && old.IsOurs(curve) ? old : null;
            int[] before = ours?.Before ?? curve.ToArray();
            if (!_switch.Keep(key, new(before, ours == null ? v.ToArray() : v.Concat(curve).ToArray()))) return T("The current curve could not be saved to disk, so it was not changed");
            string? error;
            try { error = _bios.SetCurve(fan, v) is var code and not 0 ? T($"The BIOS did not accept the curve (code {code})") : null; }
            catch (Exception ex) { error = T("Could not write to the BIOS: ") + ex.Message; }
            int[]? now = _bios.Fans.FirstOrDefault(f => f.Socket == fan.Socket)?.Curve?.ToArray();
            if (now != null) _switch.Follow(key, now.SequenceEqual(before) ? null : new(before, now));
            return error;
        }
    }

    public string? Set(string id, IReadOnlyList<int> value)
    {
        if (Read().FirstOrDefault(o => o.Id == id) is not { } o) return T("Fan header not found");
        if (o.Validate(value) is { } bad) return bad;
        if (Write(o, value) is { } refused) return refused;
        var back = Read().FirstOrDefault(x => x.Id == id);
        return back != null && back.Value.SequenceEqual(value) ? null : T($"Written, but the BIOS reports \"{back?.Text ?? "?"}\"");
    }

    // soket bizim bıraktığımız gibi değilse karışmaz
    public void Settle()
    {
        if (ReadOnly) return;
        lock (_lock)
        {
            bool on = _switch.On;
            if (_seen != on) (_seen, _retryAt) = (on, 0);
            var due = _bios.Fans.Where(f => _switch.Change(Key(f)) is { } c && c.Active != on).ToList();
            if (due.Count == 0) { _refused = null; return; }
            if (!Allowed() || Clock() < _retryAt) return;
            _refused = null;
            var written = new List<int>();
            foreach (var fan in due)
            {
                string key = Key(fan);
                var c = _switch.Change(key)!;
                int[] target = on ? c.Written.Take(2 * Points).ToArray() : c.Before;
                if (fan.Curve is not { } now || !Manual(fan)) { _switch.Drop(key); continue; }
                if (!(on ? Safe.Validate(target) == null : Sane(target)))
                {
                    Log.Warn("Cooling", $"Motherboard, fan header {fan.Socket + 1}: the saved curve is not valid, it was not written");
                    _switch.Drop(key);
                    continue;
                }
                if (now.SequenceEqual(target)) { _switch.Follow(key, c with { Active = on }); continue; } // yazılmış ama Raytopus o an kapanmış
                if (!(on ? now.SequenceEqual(c.Before) : c.IsOurs(now))) { _switch.Drop(key); continue; }
                string? error = null;
                // önce iz, sonra BIOS; geri alırken tersi
                if (on && !_switch.Keep(key, c with { Active = true })) error = T("the previous curve could not be saved to disk");
                try { error ??= _bios.SetCurve(fan, target) is var code and not 0 ? T($"code {code}") : null; }
                catch (Exception ex) { error = ex.Message; }
                if (error == null && _bios.Fans.FirstOrDefault(f => f.Socket == fan.Socket)?.Curve?.SequenceEqual(target) != true) error = T("the BIOS reports a different curve");
                if (error != null)
                {
                    if (on) _switch.Follow(key, c);
                    if (_refused == null) Log.Warn("Cooling", $"Motherboard, fan header {fan.Socket + 1}: the curve could not be written back ({error})");
                    _refused = error;
                    continue;
                }
                if (!on) _switch.Follow(key, c with { Active = false });
                written.Add(fan.Socket + 1);
            }
            if (_refused != null) _retryAt = Clock() + RetryMs;
            if (written.Count > 0)
                _switch.Did(T($"Motherboard fan header {string.Join(", ", written)} went back to {(on ? T("the curve you set in Raytopus") : T("its previous curve"))}"));
        }
    }

    public CoolingDebt? Debt => ReadOnly || _switch.On || !_switch.Any("board|", active: true) ? null
        : !Allowed() ? new(T("The motherboard fan curve is still the one Raytopus wrote. To write back the previous curve, restart Raytopus as administrator."), true)
        : _refused is { } why ? new(T($"The motherboard did not accept the previous fan curve, it will be tried again ({why}). You can also change the curve on the BIOS Q-Fan screen."), false) : null;

    public string? Waiting => _switch.On || !_switch.Any("board|", active: false) ? null : T("Motherboard: the fan curves you set in Raytopus");
}
