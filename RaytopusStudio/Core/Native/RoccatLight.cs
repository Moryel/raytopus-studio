using System.IO;
using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Native;

// modeller\roccat.json; rengi yalnızca profile yazabilen modeller (Kova, Kone XTD, Burst Pro Air) alınmaz
public sealed record RoccatModel(ushort Vid, ushort Pid, string Name, DeviceType Type, int Interface, ushort Page, byte[] Head, int Length, int Stride, int Fill, bool Always, string[] LedNames, bool Tried) : ILightModel
{
    static readonly Lazy<(RoccatModel[] Mice, RoccatKeyboardModel[] Keyboards)> Loaded = new(Load);

    public static RoccatModel[] All => Loaded.Value.Mice;
    public static RoccatKeyboardModel[] Keyboards => Loaded.Value.Keyboards;
    public static RoccatModel? Find(ushort vid, ushort pid) => All.FirstOrDefault(m => m.Vid == vid && m.Pid == pid);

    public string UsbId => $"{Vid:X4}:{Pid:X4}";
    public string Family => Name;
    public IEnumerable<string> Detectors => [Name];

    public bool IsChannel(HidDevice.Collection? c) => c is { Feature: > 0 } && c.UsagePage == Page;

    sealed record File(Dictionary<string, Dictionary<string, int[]>> Keys, KeyboardEntry[] Keyboards, Entry[] Models);

    sealed record KeyboardEntry(string Usb, string Name, string Keys, int Length, int Column, int Version, bool Tried = false);

    sealed record Entry(string Usb, string Name, DeviceType Type, int Interface, string Page, string Head, int Length, string[] Leds, int Stride = 3, int Fill = 0, bool Always = false, bool Tried = false);

    static ushort Hex(string s) => Convert.ToUInt16(s, 16);

    static (RoccatModel[], RoccatKeyboardModel[]) Load()
    {
        var file = ModelFile.Read<File>("roccat");
        return (file.Models.Select(e => new RoccatModel(Hex(e.Usb[..4]), Hex(e.Usb[5..]), e.Name, e.Type, e.Interface, Hex(e.Page), Convert.FromHexString(e.Head.Replace(" ", "")), e.Length, e.Stride, e.Fill, e.Always, e.Leds, e.Tried)).ToArray(),
            file.Keyboards.Select(e =>
            {
                var keys = file.Keys[e.Keys];
                return new RoccatKeyboardModel(Hex(e.Usb[..4]), Hex(e.Usb[5..]), e.Name, keys.Keys.Select(k => k[0] == '*' && k.Length > 1 ? k[1..] : "Key: " + k).ToArray(), keys.Values.Select(v => v[0]).ToArray(), e.Length, e.Column, e.Version, e.Tried);
            }).ToArray());
    }

    public RgbDevice Describe(string path) => NativeDevice.Create(path, Name, "Roccat", Type, LedNames);
}

public sealed record RoccatKeyboardModel(ushort Vid, ushort Pid, string Name, string[] LedNames, int[] Codes, int Length, int Column, int Version, bool Tried) : ILightModel
{
    public static RoccatKeyboardModel? Find(ushort vid, ushort pid) => RoccatModel.Keyboards.FirstOrDefault(m => m.Vid == vid && m.Pid == pid);

    public string UsbId => $"{Vid:X4}:{Pid:X4}";
    public string Family => Name;
    public IEnumerable<string> Detectors => [Name];

    // eskiler renk kipini başka raporla açıyor
    public bool Old => Version == 1;

    public bool IsControl(int intf, HidDevice.Collection? c) => intf == 1 && c is { Feature: > 0 } && c.UsagePage == (Old ? 0x0B : 0xFF01);
    public bool IsLights(int intf, HidDevice.Collection? c) => intf == 3 && c is { Output: RoccatKeyboardLight.Size + 1 } && c.UsagePage == (Old ? 0x01 : 0xFF00);

    public RgbDevice Describe(string path) => NativeDevice.Create(path, Name, Name.StartsWith("Turtle", StringComparison.Ordinal) ? "Turtle Beach" : "Roccat", DeviceType.Keyboard, LedNames);
}

public sealed class RoccatLight(IFeaturePort port, RoccatModel model) : LightDriver
{
    readonly byte[] _buf = new byte[Math.Max(port.Length, model.Length)];
    bool _works = model.Tried;

    public override int MaxFps => 20;
    public override double KeepAliveSeconds => 5;

    public static IFeaturePort Port(string path) => HidDevice.OpenFeature(path) ?? throw new IOException(T("Could not open the Roccat light channel"));

    public override void Begin() => Take(true);

    void Take(bool on)
    {
        if (model.Always) return;
        Send(port, on ? [0x0E, 0x06, 0x01, 0x01, 0x00, 0xFF] : [0x0E, 0x06, 0x01, 0x00, 0x00, 0xFF]);
    }

    internal static bool Send(IFeaturePort port, ReadOnlySpan<byte> data)
    {
        var buf = new byte[Math.Max(port.Length, data.Length)];
        data.CopyTo(buf);
        return port.Set(buf);
    }

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != model.LedNames.Length) return;
        Array.Clear(_buf);
        model.Head.CopyTo(_buf, 0);
        for (int i = 0; i < frame.Length; i++)
        {
            int at = model.Head.Length + i * model.Stride;
            (_buf[at], _buf[at + 1], _buf[at + 2]) = (frame[i].R, frame[i].G, frame[i].B);
            _buf.AsSpan(at + 3, model.Fill).Fill(0xFF);
        }
        if (!port.Set(_buf))
        {
            if (!_works) LightModels.Refuse(model.UsbId);
            throw new IOException(T("The Roccat device did not accept the command"));
        }
        _works = true;
    }

    public override void Restore() => Take(false);

    public override void Dispose() => port.Dispose();
}

public sealed class RoccatKeyboardLight(IFeaturePort control, IReportPort lights, RoccatKeyboardModel model, bool bigEndian) : LightDriver
{
    public const int Size = 64;

    readonly byte[][] _packets = Enumerable.Range(0, (model.Length + Size - 1) / Size).Select(_ => new byte[Size]).ToArray();
    bool _works = model.Tried;

    public override int MaxFps => 20;
    public override double KeepAliveSeconds => 5;

    public static RoccatKeyboardLight Open(string path, string lights, RoccatKeyboardModel m)
    {
        var control = RoccatLight.Port(path);
        try { return new(control, HidDevice.OpenPath(lights) ?? throw new IOException(T("Could not open the keyboard's light channel")), m, IsBigEndian(control, m)); }
        catch { control.Dispose(); throw; }
    }

    // 1.16'dan sonra paket boyunun bayt sırası değişmiş
    public static bool IsBigEndian(IFeaturePort control, RoccatKeyboardModel m) => control.Get((byte)(m.Old ? 0x0F : 0x09)) is { Length: > 2 } r && r[2] >= 100 && r[2] % 100 >= 16;

    public override void Begin()
    {
        Ready();
        Take(true);
        Ready();
    }

    void Take(bool on) => RoccatLight.Send(control, model.Old ? [0x15, 0x00, (byte)(on ? 1 : 0)] : [0x0E, 0x05, (byte)(on ? 1 : 0), 0x00, 0x00]);

    void Ready()
    {
        for (int i = 0; i < 20 && control.Get(0x04) is { Length: > 1 } r && r[1] != 1; i++) Thread.Sleep(25);
    }

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != model.Codes.Length) return;
        int head = model.Length > 255 ? 4 : 3;
        for (int i = 0; i < _packets.Length; i++)
        {
            Array.Clear(_packets[i]);
            if (i == 0 || !model.Old) (_packets[i][0], _packets[i][1]) = (0xA1, (byte)(i + 1));
        }
        if (head == 3) _packets[0][2] = (byte)model.Length;
        else (_packets[0][2], _packets[0][3]) = bigEndian ? ((byte)(model.Length >> 8), (byte)model.Length) : ((byte)model.Length, (byte)(model.Length >> 8));

        for (int i = 0; i < frame.Length; i++)
        {
            int at = model.Codes[i] / model.Column * 3 * model.Column + model.Codes[i] % model.Column;
            Put(at, frame[i].R);
            Put(at + model.Column, frame[i].G);
            Put(at + model.Column * 2, frame[i].B);
        }
        try { foreach (var p in _packets) lights.Write(p, Size); }
        catch (IOException) when (!_works)
        {
            LightModels.Refuse(model.UsbId);
            throw;
        }
        _works = true;
        lights.Read(Size, 5);

        // eskilerde yalnızca ilk paketin başlığı var
        void Put(int at, byte value)
        {
            if (model.Old) _packets[(at + head) / Size][(at + head) % Size] = value;
            else _packets[at / (Size - head)][at % (Size - head) + head] = value;
        }
    }

    public override void Restore() => Take(false);

    public override void Dispose()
    {
        control.Dispose();
        lights.Dispose();
    }
}
