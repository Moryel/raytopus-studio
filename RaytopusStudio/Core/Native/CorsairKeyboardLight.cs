using System.IO;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Input;

namespace RaytopusStudio.Core.Native;

// ışığı Raytopus verirken ses düğmesini de o yapar; bırakılınca klavye her durumda kendi kipine döner
public sealed class CorsairKeyboardLight : LightDriver
{
    readonly CorsairLink _link;
    readonly int[] _address; // LED sırası -> klavyedeki numarası
    readonly Func<CorsairKeyboardEvents>? _listen;
    readonly byte[] _rgb = new byte[CorsairKeyboardModel.Addresses * 3];
    CorsairKeyboardEvents? _events;
    BatteryReading? _battery;
    long _checkedAt, _batteryAt;
    bool _retaken;

    public CorsairKeyboardLight(IReportPort port, IEnumerable<string> ledNames, Func<CorsairKeyboardEvents>? listen = null)
    {
        _link = new CorsairLink(port);
        _address = ledNames.Select(CorsairKeyboardModel.AddressOf).ToArray();
        _listen = listen;
    }

    public static CorsairKeyboardLight Open(string path, RgbDevice d, Action<MediaAction>? action = null)
    {
        var port = HidDevice.OpenPath(path) ?? throw new IOException(T("Could not open the keyboard's command channel"));
        return new CorsairKeyboardLight(port, d.LedNames, () => Listen(path, action ?? (a => MediaControl.Do(a))));
    }

    static CorsairKeyboardEvents Listen(string commandPath, Action<MediaAction> action)
    {
        var id = UsbScanner.ParseVidPid(commandPath) ?? throw new IOException(T("Could not read the keyboard's USB ID"));
        var all = HidDevice.FindPaths(CorsairKeyboardModel.Vid, Convert.ToUInt16(id.Pid, 16)).Order(StringComparer.OrdinalIgnoreCase)
            .Select(HidDevice.Describe).OfType<HidDevice.Collection>().ToList();
        // aynı modelden iki klavyede düğmenin hangisinden geldiği fark etmez
        int which = Math.Max(0, all.Where(CorsairKeyboardModel.IsCommandChannel).ToList().FindIndex(c => c.Path.Equals(commandPath, StringComparison.OrdinalIgnoreCase)));
        HidDevice? Channel(Func<HidDevice.Collection?, bool> kind) =>
            all.Where(c => kind(c)).ElementAtOrDefault(which) is { } c ? HidDevice.OpenPath(c.Path) : null;
        // düğme dinlenemiyorsa ışık da alınmaz, yoksa ses düğmesi ölü kalır
        var events = Channel(CorsairKeyboardModel.IsEventChannel) ?? throw new IOException(T("Could not open the keyboard's volume knob channel"));
        return new CorsairKeyboardEvents(events, Channel(CorsairKeyboardModel.IsMediaChannel), action);
    }

    public override double KeepAliveSeconds => 5;
    // klavye hâlâ yazılım kipinde mi
    public int CheckMs { get; init; } = 5000;
    public int BatteryMs { get; init; } = 60_000;
    public override BatteryReading? Battery => _battery;

    public override void Begin()
    {
        _link.Drain();
        Take();
    }

    void Take()
    {
        // önce düğme: dinlenemiyorsa klavye kendi kipinde kalır
        _events?.Dispose();
        _events = null;
        _events = _listen?.Invoke();
        _link.SetMode(CorsairLink.SoftwareMode);
        _link.OpenLight();
        _checkedAt = Environment.TickCount64;
        ReadBattery();
    }

    void ReadBattery()
    {
        _batteryAt = Environment.TickCount64;
        _battery = _link.ReadBattery() ?? _battery;
    }

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != _address.Length) return;
        if (Environment.TickCount64 - _checkedAt >= CheckMs) Check();
        for (int i = 0; i < frame.Length; i++)
        {
            int at = _address[i] * 3;
            if (at < 0) continue;
            (_rgb[at], _rgb[at + 1], _rgb[at + 2]) = (frame[i].R, frame[i].G, frame[i].B);
        }
        _rgb.AsSpan(CorsairKeyboardModel.AddressOf("Space") * 3, 3).CopyTo(_rgb);
        _link.WriteLight(_rgb);
    }

    public override void KeepAlive(ReadOnlySpan<Rgb> frame)
    {
        _link.Ping();
        if (Check()) Send(frame, full: true);
    }

    // true: klavye kendi kipine dönmüş, yeniden alındı
    bool Check()
    {
        if (_events?.Failure is { } why) throw new IOException(T("The volume knob channel was lost: ") + why);
        _checkedAt = Environment.TickCount64;
        if (_link.ReadMode() == CorsairLink.SoftwareMode)
        {
            if (Environment.TickCount64 - _batteryAt >= BatteryMs) ReadBattery();
            return false;
        }
        if (!_retaken) Log.Info("Keyboard", "It had gone back to its own lighting, taken over again");
        _retaken = true;
        Take();
        return true;
    }

    public override void Dispose()
    {
        try { _link.Release(); }
        catch (IOException) { /* klavye çıkarılmış */ }
        _events?.Dispose();
        _link.Dispose();
    }
}
