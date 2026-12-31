using System.IO;
using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Native;

public sealed record RogMouseDpi(int Max, int Step, int Min = 100, bool Xy = false, bool Colors = false, int[]? Rates = null);

// modeller\rog.json; Bright 0: renkler tek pakette gider, değilse her bölge ayrı komutla
public sealed record RogMouseModel(ushort Pid, string Name, int Interface, string[] LedNames, byte[] Codes, byte Bright, string Detector, bool Tried) : ILightModel
{
    static readonly Lazy<RogMouseModel[]> Loaded = new(Load);

    public static RogMouseModel[] All => Loaded.Value;
    public static RogMouseModel? Find(ushort pid) => All.FirstOrDefault(m => m.Pid == pid);

    // null: ayarları bilinmiyor, yalnızca ışığı sürülür
    public RogMouseDpi? Dpi { get; init; }

    public string UsbId => $"{AuraLight.Vid:X4}:{Pid:X4}";
    public string Family => Name;
    public IEnumerable<string> Detectors => [Detector];

    public static bool IsChannel(HidDevice.Collection? c) => c is { UsagePage: 0xFF01, Output: > RogMouseLight.Longest };

    sealed record File(Dictionary<string, Dictionary<string, byte>> Leds, Entry[] Models);

    sealed record Entry(string Usb, string Name, int Interface, string Leds, string Detector, byte Bright = 0, bool Tried = false, RogMouseDpi? Dpi = null);

    static RogMouseModel[] Load()
    {
        var file = ModelFile.Read<File>("rog");
        return file.Models.Select(e => new RogMouseModel(Convert.ToUInt16(e.Usb[5..], 16), e.Name, e.Interface, file.Leds[e.Leds].Keys.ToArray(), file.Leds[e.Leds].Values.ToArray(), e.Bright, e.Detector, e.Tried) { Dpi = e.Dpi }).ToArray();
    }

    public RgbDevice Describe(string path) => NativeDevice.Create(path, Name, "ASUS", DeviceType.Mouse, LedNames);
}

// kaydet komutu (50 03) bilerek yok
public sealed class RogMouseLight(IReportPort port, int size, RogMouseModel model) : LightDriver
{
    const int PerPacket = 5;
    public const int Longest = 5 + PerPacket * 3;

    readonly byte[] _buf = new byte[size];
    Rgb[]? _last;
    bool _works = model.Tried;

    public override int MaxFps => model.Bright > 0 ? 15 : 30;
    public override double KeepAliveSeconds => 5;

    public static RogMouseLight Open(string path, RogMouseModel m)
    {
        var port = HidDevice.OpenPath(path) ?? throw new IOException(T("Could not open the mouse's light channel"));
        return new(port, port.OutputLength - 1, m);
    }

    public override void Begin() => _last = null;

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != model.Codes.Length) return;
        try
        {
            if (model.Bright == 0) Direct(frame);
            else
                for (int i = 0; i < frame.Length; i++)
                    if (full || _last == null || _last[i] != frame[i]) Write([0x51, 0x28, model.Codes[i], 0, 0, model.Bright, frame[i].R, frame[i].G, frame[i].B]);
        }
        catch (IOException) when (!_works)
        {
            LightModels.Refuse(model.UsbId);
            throw;
        }
        _works = true;
        _last = frame.ToArray();
    }

    void Direct(ReadOnlySpan<Rgb> frame)
    {
        Span<byte> data = stackalloc byte[Longest];
        for (int from = 0; from < frame.Length; from += PerPacket)
        {
            int count = Math.Min(PerPacket, frame.Length - from);
            data.Clear();
            (data[0], data[1], data[2], data[4]) = (0x51, 0x29, (byte)count, (byte)from);
            for (int i = 0; i < count; i++) (data[5 + i * 3], data[6 + i * 3], data[7 + i * 3]) = (frame[from + i].R, frame[from + i].G, frame[from + i].B);
            Write(data);
        }
    }

    void Write(ReadOnlySpan<byte> data)
    {
        Array.Clear(_buf);
        data.CopyTo(_buf);
        port.Write(_buf, size);
        port.Read(size, 10); // her komuta cevap veriyor, birikmesin
    }

    public override void Dispose() => port.Dispose();
}
