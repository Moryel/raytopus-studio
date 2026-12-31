using System.IO;
using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Native;

public sealed record RogKeyboardModel(ushort Pid, string Name, int Interface, string[] LedNames, byte[][] Codes, string Detector, bool Tried) : ILightModel
{
    static readonly Lazy<RogKeyboardModel[]> Loaded = new(Load);

    public static RogKeyboardModel[] All => Loaded.Value;
    public static RogKeyboardModel? Find(ushort pid) => All.FirstOrDefault(m => m.Pid == pid);

    public string UsbId => $"{AuraLight.Vid:X4}:{Pid:X4}";
    public string Family => Name;
    public IEnumerable<string> Detectors => [Detector];

    public static bool IsChannel(HidDevice.Collection? c) => c is { UsagePage: 0xFF00, Output: > RogKeyboardLight.Longest };

    sealed record File(Dictionary<string, Dictionary<string, int[]>> Keys, Entry[] Models);

    sealed record Entry(string Usb, string Name, int Interface, string Keys, string Detector, bool Tried = false);

    static RogKeyboardModel[] Load()
    {
        var file = ModelFile.Read<File>("rog-klavye");
        return file.Models.Select(e =>
        {
            var keys = file.Keys[e.Keys];
            return new RogKeyboardModel(Convert.ToUInt16(e.Usb[5..], 16), e.Name, e.Interface,
                keys.Keys.Select(k => k[0] == '*' && k.Length > 1 ? k[1..] : "Key: " + k).ToArray(),
                keys.Values.Select(v => v.Select(i => (byte)i).ToArray()).ToArray(), e.Detector, e.Tried);
        }).ToArray();
    }

    public RgbDevice Describe(string path) => NativeDevice.Create(path, Name, "ASUS", DeviceType.Keyboard, LedNames);
}

// yalnızca geçici renk komutu (C0 81), kaydet komutu yok
public sealed class RogKeyboardLight(IReportPort port, int size, RogKeyboardModel model) : LightDriver
{
    const int PerPacket = 15;
    public const int Longest = 4 + PerPacket * 4;

    readonly byte[] _buf = new byte[size];
    readonly (byte Code, int Led)[] _lights = model.Codes.SelectMany((codes, led) => codes.Select(c => (c, led))).ToArray();
    Rgb[]? _last;
    bool _works = model.Tried;

    public override int MaxFps => 20;
    public override double KeepAliveSeconds => 5;

    public static RogKeyboardLight Open(string path, RogKeyboardModel m)
    {
        var port = HidDevice.OpenPath(path) ?? throw new IOException(T("Could not open the keyboard's light channel"));
        return new(port, port.OutputLength - 1, m);
    }

    public override void Begin() => _last = null;

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != model.Codes.Length) return;
        try
        {
            int count = 0;
            foreach (var (code, led) in _lights)
            {
                if (!full && _last != null && _last[led] == frame[led]) continue;
                int at = 4 + count * 4;
                (_buf[at], _buf[at + 1], _buf[at + 2], _buf[at + 3]) = (code, frame[led].R, frame[led].G, frame[led].B);
                if (++count == PerPacket) Flush(ref count);
            }
            if (count > 0) Flush(ref count);
        }
        catch (IOException) when (!_works)
        {
            LightModels.Refuse(model.UsbId);
            throw;
        }
        _works = true;
        _last = frame.ToArray();
    }

    void Flush(ref int count)
    {
        (_buf[0], _buf[1], _buf[2]) = (0xC0, 0x81, (byte)count);
        port.Write(_buf, size);
        port.Read(size, 10);
        Array.Clear(_buf);
        count = 0;
    }

    public override void Dispose() => port.Dispose();
}
