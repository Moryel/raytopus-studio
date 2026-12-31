using System.IO;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Native;

namespace RaytopusStudio.Core.Peripherals;

// kaydet komutu (50 03) gönderilmez, fare unutursa bağlanınca yeniden yazılır
public sealed class RogMouseSettings(RogMouseModel model, IReportPort port, int size) : ISettingsSource, IDisposable
{
    public const int Stages = 4;

    // sırası farenin kullandığı numara
    static readonly int[] AllRates = [125, 250, 500, 1000, 2000, 4000, 8000];

    readonly RogMouseDpi _dpi = model.Dpi ?? throw new ArgumentException(model.Name);

    int[] Rates => _dpi.Rates ?? [125, 250, 500, 1000];

    public static RogMouseSettings? Open(RogMouseModel m)
    {
        foreach (var path in HidDevice.FindPaths(AuraLight.Vid, m.Pid))
            if (Math.Max(0, NativeScanner.InterfaceOf(path)) == m.Interface && RogMouseModel.IsChannel(HidDevice.Describe(path)) && HidDevice.OpenPath(path) is { } port)
                return new RogMouseSettings(m, port, port.OutputLength - 1);
        return null;
    }

    // ışık komutlarının cevapları da aynı kanaldan geliyor
    byte[]? Ask(params ReadOnlySpan<byte> command)
    {
        port.Drain();
        port.Write(command, size);
        for (int i = 0; i < 20; i++)
        {
            if (port.Read(size, 50) is not { Length: > 13 } r) continue;
            if (r[0] == 0xFF && r[1] == 0xAA) return null;
            if (r.AsSpan(0, 3).SequenceEqual(command[..3])) return r;
        }
        return null;
    }

    public IReadOnlyList<DeviceOption> Read()
    {
        if (Ask(0x12, 0x04, 0x00) is not { } r) return [];
        var stages = r;
        if (_dpi.Xy)
        {
            if (Ask(0x12, 0x04, 0x02) is not { } xy) return [];
            stages = xy;
        }
        int each = _dpi.Xy ? 4 : 2;
        if (stages.Length < 4 + Stages * each) return [];
        var list = new List<DeviceOption>();
        for (int i = 0; i < Stages; i++)
        {
            int now = ((stages[4 + i * each] | stages[5 + i * each] << 8) + 1) * _dpi.Step;
            if (now < _dpi.Min || now > _dpi.Max) return []; // beklenen düzen değil
            list.Add(new DeviceOption
            {
                Id = $"dpi{i + 1}", Group = T("Sensitivity"), Name = T($"DPI, stage {i + 1}"), Kind = OptionKind.Number, Value = [now], Min = _dpi.Min, Max = _dpi.Max, Step = _dpi.Step, Unit = "DPI",
                Presets = new[] { 400, 800, 1600, 3200, 6400 }.Where(p => p <= _dpi.Max).ToArray(), Help = i == 0 ? T("The values the DPI button cycles through.") : null,
            });
        }
        int rate = r[12] & 7;
        if (rate < AllRates.Length && Rates.Contains(AllRates[rate]))
            list.Add(new DeviceOption
            {
                Id = "polling", Group = T("Polling rate"), Name = T("Polling rate"), Kind = OptionKind.Choice, Value = [AllRates[rate]],
                Choices = Rates.Select(h => new OptionChoice(h, $"{h} Hz")).ToArray(),
                Help = T("How many times a second the mouse reports to the PC. A higher value means a smoother pointer and slightly more CPU load."),
            });
        return list;
    }

    public string? Write(DeviceOption o, IReadOnlyList<int> v)
    {
        byte what;
        int code;
        if (o.Id == "polling") (what, code) = (4, Array.IndexOf(AllRates, v[0]));
        else if (o.Id is ['d', 'p', 'i', >= '1' and <= '4']) (what, code) = ((byte)(o.Id[3] - '1'), v[0] / _dpi.Step - 1);
        else return T("This device does not support this setting");
        if (code < 0) return T("This device does not support this setting");
        // rengi de aynı komut taşıyor, okunan renk geri gönderilmezse kademenin ışığı söner
        if (_dpi.Colors && o.Id != "polling")
        {
            if (Ask(0x12, 0x04, 0x03) is not { } c || c.Length < 4 + Stages * 3) return T("The device did not answer");
            int at = 4 + what * 3;
            return Ask(0x51, 0x31, what, 0, (byte)code, (byte)(code >> 8), c[at], c[at + 1], c[at + 2]) == null ? T("The device did not answer") : null;
        }
        return Ask(0x51, 0x31, what, 0, (byte)code, (byte)(code >> 8)) == null ? T("The device did not answer") : null;
    }

    public void Dispose() => port.Dispose();
}
