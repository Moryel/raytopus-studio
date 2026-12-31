using System.IO;
using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Native;

// At: ışığın paketteki yeri; Zones: önce bölge bölge renk kipi seçilir
public sealed record CoolerMasterModel(ushort Pid, string Name, int Interface, ushort Page, string[] LedNames, int[] At, bool Zones = false, bool Tried = false) : ILightModel
{
    public const ushort Vid = 0x2516;

    public static readonly CoolerMasterModel[] All =
    {
        new(0x0065, "Cooler Master MM530", 1, 0xFF00, ["Scroll Wheel", "Buttons", "Logo"], [10, 4, 7], Zones: true),
        new(0x0101, "Cooler Master MM711", 1, 0xFF00, ["Scroll Wheel", "Logo"], [4, 7]),
        new(0x0141, "Cooler Master MM720", 1, 0xFF00, ["Scroll Wheel", "Logo"], [4, 7], Zones: true),
        new(0x0165, "Cooler Master MM730", 1, 0xFF00, ["Scroll Wheel", "Logo"], [4, 7], Zones: true),
        new(0x0169, "Cooler Master MM712", 3, 0xFF0A, ["Logo"], [3]),
    };

    public static CoolerMasterModel? Find(ushort pid) => Array.Find(All, m => m.Pid == pid);

    public string UsbId => $"{Vid:X4}:{Pid:X4}";
    public string Family => Name;
    public IEnumerable<string> Detectors => [Name];

    // MM712 renk için ayrı kipe girip çıkıyor
    public bool Newer => Page == 0xFF0A;

    public bool IsChannel(HidDevice.Collection? c) => c is { Output: > CoolerMasterLight.Longest } && c.UsagePage == Page;

    public RgbDevice Describe(string path) => NativeDevice.Create(path, Name, "Cooler Master", DeviceType.Mouse, LedNames);
}

// kaydet komutu (50 55) bilerek yok
public sealed class CoolerMasterLight(IReportPort port, int size, CoolerMasterModel model) : LightDriver
{
    public const int Longest = 13;

    bool _works = model.Tried;

    public override int MaxFps => 20;
    public override double KeepAliveSeconds => 5;

    public static CoolerMasterLight Open(string path, CoolerMasterModel m)
    {
        var port = HidDevice.OpenPath(path) ?? throw new IOException(T("Could not open the mouse's light channel"));
        return new(port, port.OutputLength - 1, m);
    }

    public override void Begin()
    {
        if (model.Newer) { Write([0x5A, 0x81, 0x02]); return; }
        Write([0x41, 0x80]);
        if (!model.Zones) return;
        Write([0x51, 0x30]);
        Write([0x51, 0x28, 0, 0, 0xB0]);
    }

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != model.At.Length) return;
        Span<byte> data = stackalloc byte[Longest];
        data.Clear();
        if (model.Newer) (data[0], data[1], data[2]) = (0x5A, 0x81, 0x03);
        else (data[0], data[1]) = (0x51, 0xA8);
        for (int i = 0; i < frame.Length; i++) (data[model.At[i]], data[model.At[i] + 1], data[model.At[i] + 2]) = (frame[i].R, frame[i].G, frame[i].B);
        try { Write(data); }
        catch (IOException) when (!_works)
        {
            LightModels.Refuse(model.UsbId);
            throw;
        }
        _works = true;
    }

    void Write(ReadOnlySpan<byte> data)
    {
        port.Write(data, size);
        port.Read(size, 10); // her komuta cevap veriyor, birikmesin
    }

    public override void Restore()
    {
        if (model.Newer) Write([0x5A, 0x81, 0x01]);
    }

    public override void Dispose() => port.Dispose();
}
