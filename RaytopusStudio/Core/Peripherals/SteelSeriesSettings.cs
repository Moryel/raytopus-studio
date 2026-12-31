using System.IO;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Native;

namespace RaytopusStudio.Core.Peripherals;

// fare ayarını söylemiyor: son gönderilen gösterilir; kaydet komutları (09, 11, 59) bilerek yok
public sealed class SteelSeriesSettings(SteelSeriesModel model, IReportPort port, int size) : ISettingsSource, IDisposable
{
    const int MaxStages = 5;

    static readonly int[] Rates = [1000, 500, 250, 125];

    readonly SteelSeriesCommands _m = model.Settings ?? throw new ArgumentException(model.Name);
    readonly Dictionary<string, int[]> _sent = new();

    // üreticinin programı açık
    public bool Taken { get; set; }

    public static SteelSeriesSettings? Open(SteelSeriesModel m)
    {
        foreach (var path in HidDevice.FindPaths(SteelSeriesModel.Vid, m.Pid))
            if (Math.Max(0, NativeScanner.InterfaceOf(path)) == m.Interface && HidDevice.Describe(path) is { } c && m.IsChannel(c) && c.Output > Longest(m.Settings!) && HidDevice.OpenPath(path) is { } port)
                return new SteelSeriesSettings(m, port, port.OutputLength - 1);
        return null;
    }

    static int Longest(SteelSeriesCommands c) => c.Dpi.Length + c.End.Length + (c.Pair ? 1 + c.Bytes : 2 + MaxStages * c.Bytes);

    public void Forget() => _sent.Clear();

    // null: cevap yok, kablosuz fare uyuyor ya da kapalı
    public (int Percent, bool Charging)? Battery()
    {
        if (_m.Battery == 0) return null;
        port.Drain();
        port.Write([_m.Battery], size);
        for (int i = 0; i < 10; i++)
            if (port.Read(size, 50) is { Length: > 1 } r && r[0] == _m.Battery && ((r[1] & 0x7F) - 1) * 5 is >= 0 and <= 100 and var percent)
                return (percent, (r[1] & 0x80) != 0);
        return null;
    }

    public bool Wireless => _m.Battery >= 0xC0;

    public IReadOnlyList<DeviceOption> Read()
    {
        string? locked = Taken ? T("SteelSeries GG is open and manages this mouse. Close it to change these settings here.") : null;
        var list = new List<DeviceOption>();
        if (_m.Pair) list.AddRange([Speed("dpi1", T($"DPI, stage {1}"), 0), Speed("dpi2", T($"DPI, stage {2}"), 1)]);
        else list.Add(Dpi("stages", T("DPI stages"), OptionKind.Stages, [1, 800, 800, 1600, 1600]));
        list.Add(new DeviceOption
        {
            Id = "polling", Group = T("Polling rate"), Name = T("Polling rate"), Kind = OptionKind.Choice, Value = _sent.GetValueOrDefault("polling") ?? [1000],
            Choices = Rates.Order().Select(h => new OptionChoice(h, $"{h} Hz")).ToArray(), Blind = true, Unknown = !_sent.ContainsKey("polling"), Locked = locked,
            Help = T("How many times a second the mouse reports to the PC. A higher value means a smoother pointer and slightly more CPU load.") + Blindness("polling"),
        });
        return list;

        DeviceOption Speed(string id, string name, int stage) => _m.Sensor.Step == 0
            ? Dpi(id, name, OptionKind.Choice, [_m.Sensor.Values[stage + 1]])
            : Dpi(id, name, OptionKind.Number, [800 * (stage + 1)]);

        DeviceOption Dpi(string id, string name, OptionKind kind, int[] shown) => new()
        {
            Id = id, Group = T("Sensitivity"), Name = name, Kind = kind, Value = _sent.GetValueOrDefault(id) ?? shown,
            Min = _m.Sensor.Min, Max = _m.Sensor.Max, Step = Math.Max(1, _m.Sensor.Step), Unit = "DPI", MaxCount = MaxStages, Blind = true, Unknown = !_sent.ContainsKey(id), Locked = locked,
            Choices = kind == OptionKind.Choice ? _m.Sensor.Values.Select(v => new OptionChoice(v, $"{v} DPI")).ToArray() : [],
            Presets = kind == OptionKind.Number ? new[] { 400, 800, 1600, 3200, 6400 }.Where(p => p <= _m.Sensor.Max).ToArray() : [],
            Help = T("The values the DPI button cycles through.") + Blindness(id),
        };
    }

    string Blindness(string id) => _sent.ContainsKey(id) ? T(" The mouse doesn't report its value; this is what Raytopus last sent.") : T(" The mouse doesn't report its value, and Raytopus hasn't sent one yet.");

    public string? Write(DeviceOption o, IReadOnlyList<int> v)
    {
        byte[] command;
        switch (o.Id)
        {
            case "stages":
                var stages = DeviceOption.StageList(v);
                if (stages.Any(s => s.X != s.Y)) return T("This device does not support this setting");
                int count = _m.Flags ? (1 << stages.Count) - 1 : stages.Count;
                command = [.. _m.Dpi, (byte)count, (byte)(v[0] - 1 + _m.First), .. stages.SelectMany(s => Code(s.X)), .. _m.End];
                break;
            case "dpi1" or "dpi2":
                command = [.. _m.Dpi, (byte)(o.Id[^1] - '0'), .. Code(v[0]), .. _m.End];
                break;
            case "polling":
                command = [.. _m.Polling, (byte)(Array.IndexOf(Rates, v[0]) + _m.Rate)];
                break;
            default:
                return T("This device does not support this setting");
        }
        try
        {
            if (Wireless && Battery() == null) return T("The mouse is asleep. Move it and try again.");
            port.Write(command, size);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { return ex.Message; }
        Thread.Sleep(50); // ardışık komutlar arasında istiyor
        _sent[o.Id] = v.ToArray();
        return null;
    }

    IEnumerable<byte> Code(int dpi) => BitConverter.GetBytes(_m.Sensor.Code(dpi)).Take(_m.Bytes);

    public void Dispose() => port.Dispose();
}
