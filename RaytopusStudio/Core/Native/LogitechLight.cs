using System.IO;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Peripherals;

namespace RaytopusStudio.Core.Native;

// profil kipine (0x8100, 0x8101) dokunulmaz, düğmeler ve DPI değişir; renkler hep geçici yazılır
public sealed class LogitechLight : LightDriver
{
    const byte Wired = LogitechHidpp.WiredDevice;
    // ayar sayfası aynı ürünle ayrı kimlikle konuşuyor
    const byte SoftwareId = 0x0B;

    readonly LogitechModel _m;
    readonly LogitechLights _l;
    readonly LogitechHidpp _link;
    Rgb[]? _last;
    bool _works;

    public LogitechLight(LogitechModel model, LogitechLights lights, LogitechHidpp link)
    {
        _m = model;
        _l = lights;
        _link = link;
        _works = model.Tried;
    }

    public static LogitechHidpp? Link(string path, LogitechModel m)
    {
        if (HidDevice.OpenPath(path) is not { } port) return null;
        string? wide = m.Board.Length == 0 ? null : HidDevice.FindPaths(LogitechModel.Vid, m.Pid).FirstOrDefault(p => LogitechModel.IsWide(HidDevice.Describe(p)));
        return new LogitechHidpp(port, null, path, wide == null ? null : HidDevice.OpenPath(wide), SoftwareId);
    }

    public static LogitechLight Open(string path, LogitechModel m, LogitechLights lights) =>
        new(m, lights, Link(path, m) ?? throw new IOException(T("Could not open the Logitech channel")));

    public override int MaxFps => 20;

    public override double KeepAliveSeconds => 5;

    void Ask(byte feature, byte function, params ReadOnlySpan<byte> args)
    {
        if (_link.Request(Wired, feature, function, args) == null && _link.Request(Wired, feature, function, args) == null) Fail();
    }

    static void Fail() => throw new IOException(T("The Logitech device did not accept the command (it may have been removed)"));

    void Careful(Action send)
    {
        try { send(); }
        catch (IOException) when (!_works)
        {
            LightModels.Refuse(_m.UsbId);
            throw;
        }
    }

    public override void Begin()
    {
        _last = null;
        Careful(() =>
        {
            Claim(true);
            // ürünün kendi efekti tuşların rengini örtmesin
            foreach (var (zone, effect) in _l.Off) Effect(zone, effect, default);
        });
    }

    // 0x8080 klavyeler ışığı devralınmadan da kabul ediyor
    void Claim(bool take)
    {
        if (_l.Effects == 0 || _l.Kind == LogitechLightKind.Types) return;
        if (_l.New) Ask(_l.Effects, 5, 1, (byte)(take ? 3 : 0), (byte)(take ? 5 : 0));
        else Ask(_l.Effects, 8, (byte)(take ? 1 : 0), (byte)(take ? 1 : 0));
    }

    // 12. bayt kalıcılık, 0: geçici
    void Effect(byte zone, byte effect, Rgb c) =>
        Ask(_l.Effects, (byte)(_l.New ? 1 : 3), zone, effect, c.R, c.G, c.B, (byte)(c == default ? 0 : 2), 0, 0, 0, 0, 0, 0, 0);

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != _l.Codes.Length) return;
        var now = frame.ToArray();
        var old = full ? null : _last;
        Careful(() =>
        {
            var changed = Enumerable.Range(0, now.Length).Where(i => old == null || old[i] != now[i]).ToArray();
            if (changed.Length == 0) return;
            switch (_l.Kind)
            {
                case LogitechLightKind.Zones: foreach (int i in changed) Effect((byte)(_l.Codes[i] >> 8), (byte)_l.Codes[i], now[i]); break;
                case LogitechLightKind.Types: Types(now, changed); break;
                case LogitechLightKind.Keys: Keys(now, changed); break;
            }
        });
        _works = true;
        _last = now;
    }

    void Types(Rgb[] now, int[] changed)
    {
        const int PerReport = 14;
        foreach (var type in changed.GroupBy(i => _l.Codes[i] >> 8))
            foreach (var part in type.Chunk(PerReport))
            {
                var args = new byte[60];
                (args[1], args[3]) = ((byte)type.Key, (byte)part.Length);
                for (int i = 0; i < part.Length; i++) Key(args, 4 + i * 4, (byte)_l.Codes[part[i]], now[part[i]]);
                if (_link.RequestWide(Wired, _l.Keys, 3, args) == null) Fail();
            }
        Ask(_l.Keys, 5);
    }

    void Keys(Rgb[] now, int[] changed)
    {
        const int PerColor = 13, PerReport = 4;
        const byte End = 0xFF;
        var single = new List<int>();
        var args = new byte[16];
        foreach (var color in changed.GroupBy(i => now[i]))
        {
            var leds = color.ToArray();
            if (leds.Length <= PerReport) { single.AddRange(leds); continue; }
            foreach (var part in leds.Chunk(PerColor))
            {
                Array.Clear(args);
                (args[0], args[1], args[2]) = (color.Key.R, color.Key.G, color.Key.B);
                for (int i = 0; i < part.Length; i++) args[3 + i] = (byte)_l.Codes[part[i]];
                if (part.Length < PerColor) args[3 + part.Length] = End;
                Ask(_l.Keys, 6, args);
            }
        }
        foreach (var part in single.Chunk(PerReport))
        {
            Array.Clear(args);
            for (int i = 0; i < part.Length; i++) Key(args, i * 4, (byte)_l.Codes[part[i]], now[part[i]]);
            if (part.Length < PerReport) args[part.Length * 4] = End;
            Ask(_l.Keys, 1, args);
        }
        Ask(_l.Keys, 7);
    }

    static void Key(byte[] to, int at, byte code, Rgb c) => (to[at], to[at + 1], to[at + 2], to[at + 3]) = (code, c.R, c.G, c.B);

    public override void Restore()
    {
        Claim(false);
        _last = null;
    }

    public override void Dispose() => _link.Dispose();
}
