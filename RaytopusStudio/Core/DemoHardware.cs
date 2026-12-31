using System.Text;
using RaytopusStudio.Core.Cooling;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Kraken;
using RaytopusStudio.Core.Peripherals;

namespace RaytopusStudio.Core;

// okuma komutu = yazma komutu + 0x80
public sealed class DemoRazer : IFeaturePort
{
    static int _count;
    readonly Dictionary<(byte Class, byte Read), byte[]> _values;
    byte[]? _reply;

    public string Path { get; } = "ornek-razer-" + Interlocked.Increment(ref _count);
    public int Length => RazerHid.ReportSize + 1;
    public List<(byte Class, byte Command, byte[] Args)> Writes { get; } = new();
    // yazmayı kabul eder ama uygulamaz
    public bool Deaf { get; set; }
    public bool Disposed { get; private set; }

    DemoRazer(Dictionary<(byte, byte), byte[]> values)
    {
        _values = values;
        _values[(0x00, 0x81)] = new byte[] { 1, 0 };
        _values[(0x00, 0x82)] = Encoding.ASCII.GetBytes("ORNEK0001");
    }

    public static DemoRazer Mouse(bool hyper = false, int? battery = null)
    {
        var v = new Dictionary<(byte, byte), byte[]>
        {
            [(0x04, 0x85)] = new byte[] { 1, 0x03, 0x20, 0x03, 0x20 },                                  // 800 DPI
            [(0x04, 0x86)] = Stages(1, 2, 400, 800, 1600, 3200, 6400),
            [(0x02, 0x94)] = new byte[] { 1, 0 }, [(0x02, 0x96)] = new byte[] { 1, 0 }, [(0x02, 0x97)] = new byte[] { 1, 1 },
        };
        if (hyper) v[(0x00, 0xC0)] = new byte[] { 0, 0x08 }; else v[(0x00, 0x85)] = new byte[] { 0x01 };
        if (battery is { } b)
        {
            v[(0x07, 0x80)] = new byte[] { 0, (byte)Math.Round(b * 2.55) };
            v[(0x07, 0x84)] = new byte[] { 0, 0 };
            v[(0x07, 0x83)] = new byte[] { 0x01, 0x2C };                                                // 300 sn
            v[(0x07, 0x81)] = new byte[] { 0x26 };                                                      // %15
        }
        return new(v);
    }

    public static DemoRazer Keyboard() => new(new() { [(0x03, 0x80)] = new byte[] { 1, 8, 0 } });

    static byte[] Stages(byte first, byte active, params int[] dpi) =>
        new byte[] { 1, active, (byte)dpi.Length }.Concat(dpi.SelectMany((d, i) => new byte[] { (byte)(first + i), (byte)(d >> 8), (byte)d, (byte)(d >> 8), (byte)d, 0, 0 })).ToArray();

    public bool Set(byte[] buf)
    {
        var r = (byte[])buf.Clone();
        byte cls = r[7], cmd = r[8];
        var args = r.AsSpan(9, 80);
        bool read = (cmd & 0x80) != 0;
        if (!_values.TryGetValue((cls, (byte)(cmd | 0x80)), out var value)) r[1] = (byte)RazerHid.Status.NotSupported;
        else
        {
            r[1] = (byte)RazerHid.Status.Ok;
            if (read) { args.Clear(); value.CopyTo(args); }
            else
            {
                Writes.Add((cls, cmd, args[..r[6]].ToArray()));
                if (!Deaf) _values[(cls, (byte)(cmd | 0x80))] = args[..Math.Max(r[6], value.Length)].ToArray();
            }
        }
        _reply = r;
        return true;
    }

    public byte[]? Get(byte reportId) => _reply;
    public void Dispose() => Disposed = true;
}

// BlockingCollection dolu işlemcide tek okumayı saniyelerce bekletebiliyor
public sealed class DemoInbox
{
    readonly Queue<byte[]> _reports = new();
    bool _closed;

    public bool Closed { get { lock (_reports) return _closed; } }

    public void Add(byte[] report)
    {
        lock (_reports)
        {
            if (_closed) throw new InvalidOperationException("fake: can't send a report to a closed channel");
            _reports.Enqueue(report);
            Monitor.Pulse(_reports);
        }
    }

    public byte[]? Take(int timeoutMs)
    {
        lock (_reports)
        {
            if (_reports.Count == 0 && !_closed && timeoutMs != 0) Monitor.Wait(_reports, timeoutMs);
            return _reports.TryDequeue(out var r) ? r : null;
        }
    }

    public void Drain(int max) { while (max-- > 0 && Take(0) != null) { } }
    public void Close() { lock (_reports) { _closed = true; Monitor.PulseAll(_reports); } }
}

public sealed class DemoLogitech
{
    sealed class Port(DemoLogitech owner, bool isLong) : IReportPort
    {
        public readonly DemoInbox In = new();
        public void Write(ReadOnlySpan<byte> data, int reportLength) => owner.Receive(data.ToArray(), isLong);
        public byte[]? Read(int reportLength, int timeoutMs) => In.Take(timeoutMs);
        public void Drain(int max = 64) => In.Drain(max);
        public void Dispose() { }
    }

    const byte Slot = 1;
    static readonly ushort[] Features =
    {
        LogitechHidpp.FeatureRoot, LogitechHidpp.FeatureDeviceName, LogitechHidpp.FeatureUnifiedBattery, LogitechHidpp.FeatureDeviceStatus,
        LogitechHidpp.FeatureSmartShiftTorque, LogitechHidpp.FeatureHiResWheel, LogitechHidpp.FeatureThumbWheel, LogitechHidpp.FeatureAdjustableDpi, LogitechHidpp.FeatureHaptic,
    };

    readonly Port _long, _short;
    readonly object _lock = new();
    readonly string _name;
    int _dpi;
    byte _wheel, _haptic, _thumb;
    byte[] _shift = null!;

    public bool Asleep { get; private set; }
    public int Dpi { get { lock (_lock) return _dpi; } }
    public byte[] Shift { get { lock (_lock) return (byte[])_shift.Clone(); } }
    public int Battery { get; set; } = 80;
    public List<(ushort Feature, byte[] Args)> Writes { get; } = new();

    public DemoLogitech(string name = "MX Master 4")
    {
        _name = name;
        (_long, _short) = (new(this, true), new(this, false));
        Forget();
    }

    public LogitechHidpp Open() => new(_long, _short, "ornek-logitech");

    void Forget() => (_dpi, _wheel, _haptic, _thumb, _shift) = (1000, 0x08, 50, 0, new byte[] { 2, 16, 50 });

    public void Sleep() { lock (_lock) Asleep = true; }

    public void Wake()
    {
        lock (_lock) { Asleep = false; Forget(); }
        Reply(_long, Slot, (byte)Array.IndexOf(Features, LogitechHidpp.FeatureDeviceStatus), 0x00, 1, 1, 1);
    }

    static void Reply(Port port, byte device, byte index, byte function, params byte[] data)
    {
        var r = new byte[20];
        (r[0], r[1], r[2], r[3]) = (0x11, device, index, function);
        data.AsSpan(0, Math.Min(16, data.Length)).CopyTo(r.AsSpan(4));
        port.In.Add(r);
    }

    void Receive(byte[] q, bool isLong)
    {
        if (!isLong)
        {
            if (q[2] == 0x83 && q[4] == 0x60 + Slot)
                Reply(_long, 0xFF, 0x83, q[3], Encoding.ASCII.GetBytes(_name).Prepend((byte)_name.Length).Prepend(q[5]).Prepend(q[4]).ToArray());
            else _short.In.Add(new byte[] { 0x10, 0xFF, 0x8F, q[2], q[3], 0x02, 0 });
            return;
        }
        byte device = q[1], index = q[2], function = (byte)(q[3] >> 4);
        void Error(byte code) => _short.In.Add(new byte[] { 0x10, device, 0x8F, index, q[3], code, 0 });
        if (device != Slot) { Error(0x08); return; }
        lock (_lock)
        {
            if (Asleep) { Error(0x04); return; }
            if (index >= Features.Length || Answer(Features[index], function, q.AsSpan(4, 16)) is not { } a) { Reply(_long, device, 0xFF, index, q[3], 0x07); return; }
            Reply(_long, device, index, q[3], a);
        }
    }

    byte[]? Answer(ushort feature, byte function, ReadOnlySpan<byte> p)
    {
        byte[] Wrote(ReadOnlySpan<byte> data) { Writes.Add((feature, data.ToArray())); return data.ToArray(); }
        switch (feature, function)
        {
            case (LogitechHidpp.FeatureRoot, 0): return new[] { (byte)Math.Max(0, Array.IndexOf(Features, (ushort)(p[0] << 8 | p[1]))), (byte)0, (byte)0 };
            case (LogitechHidpp.FeatureRoot, 1): return new byte[] { 4, 5, p[2] };
            case (LogitechHidpp.FeatureDeviceName, 0): return new[] { (byte)_name.Length };
            case (LogitechHidpp.FeatureDeviceName, 1): return Encoding.ASCII.GetBytes(_name).Skip(p[0]).Take(16).ToArray();
            case (LogitechHidpp.FeatureUnifiedBattery, 1): return new byte[] { (byte)Battery, 0x08, 0, 0 };
            case (LogitechHidpp.FeatureAdjustableDpi, 1): return new byte[] { 0, 0x00, 0xC8, 0xE0, 0x32, 0x1F, 0x40, 0, 0 }; // 200-8000, adım 50
            case (LogitechHidpp.FeatureAdjustableDpi, 2): return new byte[] { 0, (byte)(_dpi >> 8), (byte)_dpi, 0x03, 0xE8 };
            case (LogitechHidpp.FeatureAdjustableDpi, 3): _dpi = p[1] << 8 | p[2]; return Wrote(p[..3]);
            case (LogitechHidpp.FeatureSmartShiftTorque, 1): return (byte[])_shift.Clone();
            case (LogitechHidpp.FeatureSmartShiftTorque, 2): _shift = p[..3].ToArray(); return Wrote(p[..3]);
            case (LogitechHidpp.FeatureHiResWheel, 1): return new[] { _wheel };
            case (LogitechHidpp.FeatureHiResWheel, 2): _wheel = p[0]; return Wrote(p[..1]);
            case (LogitechHidpp.FeatureThumbWheel, 1): return new byte[] { 0, _thumb };
            case (LogitechHidpp.FeatureThumbWheel, 2): _thumb = p[1]; return Wrote(p[..2]);
            case (LogitechHidpp.FeatureHaptic, 1): return new byte[] { (byte)(_haptic > 0 ? 1 : 0), _haptic };
            case (LogitechHidpp.FeatureHaptic, 2): _haptic = (byte)(p[0] == 0 ? 0 : p[1]); return Wrote(p[..2]);
            default: return null;
        }
    }
}

public sealed class DemoGpu : IGpu
{
    int _power = 100, _temp = 83;

    public string Name { get; init; } = "NVIDIA GeForce RTX 4070 Ti";
    public (int Min, int Max)? FanRange { get; set; } = (30, 100);
    public bool? FanManual { get; set; } = false;
    public List<int?> Fans { get; } = new();
    public int Refuse { get; set; }

    public int SetFan(int? percent)
    {
        if (Refuse != 0) return Refuse;
        Fans.Add(percent);
        FanManual = percent != null;
        return 0;
    }
    public GpuLimit? Power() => new(50, 100, 111, _power);
    public int SetPower(int percent) { if (Refuse == 0) _power = percent; return Refuse; }
    public GpuLimit? TempLimit() => new(65, 83, 88, _temp);
    public int SetTempLimit(int celsius) { if (Refuse == 0) _temp = celsius; return Refuse; }
}

public sealed class DemoBios : IFanBios
{
    readonly List<BoardFan> _fans = new()
    {
        new(0, "PWM", "MANUAL", new[] { 30, 40, 60, 65, 75, 100 }), new(1, "DC", "MANUAL", new[] { 30, 30, 60, 50, 75, 100 }), new(2, "DC", "STANDARD", new[] { 20, 60, 65, 60, 75, 100 }),
    };
    public IReadOnlyList<BoardFan> Fans => _fans;
    public event Action? Polled;
    public void Poll() => Polled?.Invoke();
    public List<(byte Socket, int[] Points)> Writes { get; } = new();
    public uint Refuse { get; set; }

    public uint SetCurve(BoardFan fan, IReadOnlyList<int> points)
    {
        if (Refuse != 0) return Refuse;
        Writes.Add((fan.Socket, points.ToArray()));
        _fans[_fans.FindIndex(f => f.Socket == fan.Socket)] = fan with { Curve = points.ToArray() };
        return 0;
    }
}

// başlangıçta pompa %80, fan %50
public sealed class DemoKraken : IKraken
{
    readonly object _lock = new();
    int[] _pump = Enumerable.Repeat(80, KrakenDevice.CurvePoints).ToArray(), _fan = Enumerable.Repeat(50, KrakenDevice.CurvePoints).ToArray();

    public string Model => "NZXT Kraken 2023";
    public string Firmware => "2.0.0";
    public bool CanWrite { get; set; } = true;
    public KrakenLcd? Lcd { get; private set; } = new(80, 0);
    public double Liquid { get; set; } = 32.6;
    public bool Fault { get; set; }
    public bool Broken { get; set; }
    public List<(KrakenDevice.Channel Channel, int[] Duties)> Writes { get; } = new();

    public KrakenStatus GetStatus()
    {
        lock (_lock)
        {
            int pump = KrakenProfiles.DutyAt(_pump, Liquid), fan = KrakenProfiles.DutyAt(_fan, Liquid);
            return new(Fault ? double.NaN : Liquid, 28 * pump, pump, 18 * fan, fan, Fault);
        }
    }

    public void SetCurve(KrakenDevice.Channel channel, IReadOnlyList<int> duties)
    {
        if (!CanWrite || Broken) throw new System.IO.IOException("Could not write to the Kraken");
        lock (_lock)
        {
            Writes.Add((channel, duties.ToArray()));
            if (channel == KrakenDevice.Channel.Pump) _pump = duties.ToArray(); else _fan = duties.ToArray();
        }
    }

    public void Foreign(int pump, int fan)
    {
        lock (_lock) (_pump, _fan) = (Enumerable.Repeat(pump, KrakenDevice.CurvePoints).ToArray(), Enumerable.Repeat(fan, KrakenDevice.CurvePoints).ToArray());
    }

    public int Written { get { lock (_lock) return Writes.Count; } }
    public (int[] Pump, int[] Fan) Curves { get { lock (_lock) return (_pump, _fan); } }
    public void SetLcd(int brightness, int orientation) => Lcd = new(brightness, orientation);
    public bool SetLcdLiquidMode() => true;
    public void Dispose() { }
}

public sealed class DemoCooling
{
    public DemoKraken Kraken { get; } = new();
    public DemoGpu Gpu { get; } = new();
    public DemoBios Bios { get; } = new();
    readonly List<BoardFan> _factory = new DemoBios().Fans.ToList();

    public string? NotRestored()
    {
        var safe = KrakenProfiles.HandBack(new[] { (int)Kraken.Liquid, 80, 50 });
        return Gpu.FanManual != false ? "graphics card fan" : Gpu.Power()?.Now != 100 ? "power limit" : Gpu.TempLimit()?.Now != 83 ? "temperature limit"
            : !Bios.Fans.Zip(_factory).All(f => f.First.Curve!.SequenceEqual(f.Second.Curve!)) ? "motherboard fan curves"
            : !Kraken.Curves.Pump.SequenceEqual(safe.Pump) || !Kraken.Curves.Fan.SequenceEqual(safe.Fan) ? "Kraken curve" : null;
    }
}

public static class DemoHardware
{
    static UsbDeviceInfo Usb(string id, string vendor, string product) => new(id[..4], id[5..], vendor, product, "ornek\\" + id);

    public static readonly IReadOnlyList<UsbDeviceInfo> UsbDevices = new[]
    {
        Usb("1B1C:0C1A", "Corsair", "Lighting Node CORE"), Usb("1B1C:2B11", "Corsair", "CORSAIR K65 PLUS WIRELESS"),
        Usb("0B05:1939", "ASUS", "AURA LED Controller"), Usb("046D:C548", "Logitech", "USB Receiver"), Usb("1E71:300E", "NZXT", "NZXT Kraken 2023"),
        Usb("1532:0099", "Razer", "Razer Basilisk V3"), Usb("1532:022A", "Razer", "Razer Cynosa Chroma"), Usb("1532:0C04", "Razer", "Razer Firefly V2"),
        Usb("1532:053A", "Razer", "Razer Barracuda Pro"),
    };

    public static readonly IReadOnlyList<InternalPart> Parts = new InternalPart[]
    {
        new(DeviceType.Dram, "Corsair Vengeance RGB RT", T("4 modules"), "iCUE", Count: 4),
        new(DeviceType.Gpu, "MSI GeForce RTX 4070 Ti Gaming X Trio", T("graphics card"), "OpenRGB", Id: "10DE:2782:1462:5132"),
    };

    public static PeripheralService Peripherals()
    {
        var logitech = new DemoLogitech();
        return new(() => UsbDevices, () => Array.Empty<RgbDevice>(), _ => null)
        {
            OpenRazer = (pid, tid) => pid switch
            {
                0x0099 => new RazerHid(DemoRazer.Mouse(), tid),
                0x022A => new RazerHid(DemoRazer.Keyboard(), tid),
                _ => null,
            },
            OpenLogitech = _ => logitech.Open(),
        };
    }
}
