using System.IO;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Timing;

namespace RaytopusStudio.Core.Native;

// modeller\sinowealth.json; aynı USB kimliği birçok markada, modeli klavye söyler
public sealed record SinowealthModel(string Name, byte[] ModelIds, string[] LedNames, int[] Codes, bool Tried) : ILightModel
{
    public const string Id = "258A:010C";
    public const ushort Vid = 0x258A, Pid = 0x010C;
    public const int ReportSize = 520, MaxLeds = 126;

    static readonly Lazy<SinowealthModel[]> Loaded = new(Load);

    public static SinowealthModel[] All => Loaded.Value;
    public static SinowealthModel? Find(byte modelId) => All.FirstOrDefault(m => m.ModelIds.Contains(modelId));

    public string UsbId => Id;
    public string Family => Name;
    public IEnumerable<string> Detectors => ["Sinowealth Keyboard"];

    public static bool IsChannel(HidDevice.Collection? c) => c is { UsagePage: 0xFF00, Usage: 1, Feature: ReportSize };

    sealed record File(Dictionary<string, Dictionary<string, int>> Groups, Entry[] Models);

    sealed record Entry(string Name, string[] Id, string[] Groups, Dictionary<string, int> Leds, bool Tried = false);

    static SinowealthModel[] Load()
    {
        var file = ModelFile.Read<File>("sinowealth");
        return file.Models.Select(e =>
        {
            var leds = e.Groups.SelectMany(g => file.Groups[g]).Concat(e.Leds).OrderBy(l => l.Value).ToArray();
            return new SinowealthModel(e.Name, e.Id.Select(i => (byte)ModelFile.Hex(i)).ToArray(), leds.Select(l => "Key: " + l.Key).ToArray(), leds.Select(l => l.Value).ToArray(), e.Tried);
        }).ToArray();
    }

    public RgbDevice Describe(string path) => NativeDevice.Create(path, Name, Name.Split(' ')[0], DeviceType.Keyboard, LedNames);
}

// modeli tanınmayan klavyeye renk gönderilmez: yanlış modele yazmak aynı üreticinin başka klavyelerini bozmuş
public sealed class SinowealthLight(IFeaturePort port, SinowealthModel model) : LightDriver
{
    const byte Report = 0x06;

    readonly byte[] _buf = new byte[SinowealthModel.ReportSize];
    bool _works = model.Tried;

    // kare gelmeyince klavye kendi ışığına dönüyor
    public override double KeepAliveSeconds => 0.5;
    public override int MaxFps => 20;

    public static SinowealthLight Open(string path, SinowealthModel m) =>
        new(HidDevice.OpenFeature(path) ?? throw new IOException(T("Could not open the keyboard's light channel")), m);

    // yalnızca okur; null: beklenen cevap gelmedi
    public static byte? ReadModel(IFeaturePort port)
    {
        if (port.Length != SinowealthModel.ReportSize) return null;
        var ask = new byte[SinowealthModel.ReportSize];
        ReadOnlySpan<byte> head = [Report, 0x82, 0x01, 0x00, 0x01, 0x00, 0x06];
        head.CopyTo(ask);
        for (int i = 0; i < 3; i++)
        {
            if (i > 0) PreciseTimer.Sleep(120);
            if (port.Set(ask) && port.Get(Report) is { Length: > 13 } r && r[0] == Report && r[1] == 0x82 && r.AsSpan(8).ContainsAnyExcept((byte)0)) return r[13];
        }
        return null;
    }

    public override void Begin() { }

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != model.Codes.Length) return;
        Array.Clear(_buf);
        ReadOnlySpan<byte> head = [Report, 0x08, 0x00, 0x00, 0x01, 0x00, 0x7A, 0x01];
        head.CopyTo(_buf);
        for (int i = 0; i < frame.Length; i++)
        {
            int at = head.Length + model.Codes[i] * 3;
            (_buf[at], _buf[at + 1], _buf[at + 2]) = (frame[i].R, frame[i].G, frame[i].B);
        }
        if (!port.Set(_buf))
        {
            PreciseTimer.Sleep(4);
            if (!port.Set(_buf))
            {
                if (!_works) LightModels.Refuse(model.UsbId);
                throw new IOException(T("The keyboard did not accept the command (it may have been removed)"));
            }
        }
        _works = true;
    }

    public override void Dispose() => port.Dispose();
}
