using System.IO;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Timing;

namespace RaytopusStudio.Core.Native;

// kaydeden komutlar (04 53, 23, DE FF, 44 03) ve parlaklık (A7, 40) bilerek yok
public sealed class HyperXLight : LightDriver
{
    readonly HyperXModel _m;
    readonly IReportPort? _port;
    readonly IFeaturePort? _feature;
    readonly byte[] _buf;
    Rgb[]? _last;
    bool _works;

    // size: çıkış raporu; numaralı ailede rapor kimliğiyle, ötekilerde kimliksiz
    public HyperXLight(HyperXModel model, IReportPort? port, int size, IFeaturePort? feature)
    {
        _m = model;
        _port = port;
        _feature = feature;
        _buf = new byte[feature?.Length ?? size];
        _works = model.Tried;
    }

    public static HyperXLight Open(string path, HyperXModel m)
    {
        if (m.UsesOutput)
        {
            var port = HidDevice.OpenPath(path) ?? throw new IOException(T("Could not open the HyperX channel"));
            return new HyperXLight(m, port, port.OutputLength - (HasReportId(m) ? 0 : 1), null);
        }
        return new HyperXLight(m, null, 0, HidDevice.OpenFeature(path) ?? throw new IOException(T("Could not open the HyperX channel")));
    }

    static bool HasReportId(HyperXModel m) => m.Command is HyperXFamily.Numbered or HyperXFamily.Eve or HyperXFamily.QuadcastTwo;

    bool Dart => _m.Command is HyperXFamily.Dart or HyperXFamily.DartAir;

    public override int MaxFps => _m.Command == HyperXFamily.DartAir ? 10 : _m.Command is HyperXFamily.Planes or HyperXFamily.Microphone ? 20 : 30;

    // renk gelmeyince ürün birkaç saniye içinde kendi efektine dönüyor; Dart son rengi tutuyor
    public override double KeepAliveSeconds => Dart ? 30 : _m.Command == HyperXFamily.Raid ? 1 : 0.05;

    void Clear(params ReadOnlySpan<byte> head)
    {
        Array.Clear(_buf);
        head.CopyTo(_buf);
    }

    void Put(int at, Rgb c) => (_buf[at], _buf[at + 1], _buf[at + 2]) = (c.R, c.G, c.B);

    void Set()
    {
        if (_feature!.Set(_buf)) return;
        PreciseTimer.Sleep(4);
        if (!_feature.Set(_buf)) throw new IOException(T("The HyperX device did not accept the command (it may have been removed)"));
    }

    void Out() => _port!.Write(_buf, _buf.Length);

    public override void Begin() => _last = null;

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != _m.LedCount) return;
        var now = frame.ToArray();
        try { Frame(now, full ? null : _last); }
        catch (IOException) when (!_works && _m.Command != HyperXFamily.DartAir)
        {
            LightModels.Refuse(_m.UsbId);
            throw;
        }
        _works = true;
        _last = now;
    }

    void Frame(Rgb[] now, Rgb[]? old)
    {
        switch (_m.Command)
        {
            case HyperXFamily.Board: Packets(now, 9, announced: 9); break;
            case HyperXFamily.EliteTwo: Packets(now, 9, announced: 0); break;
            case HyperXFamily.Small: Packets(now, 5, announced: 5); break;
            case HyperXFamily.Mat or HyperXFamily.MatOld: Packets(now, 2, announced: 2); break;
            case HyperXFamily.Microphone:
                Tuples(now, 0);
                Set();
                PreciseTimer.Sleep(15);
                Clear(0, 0x04, 0xF2);
                _buf[9] = 1;
                Set();
                PreciseTimer.Sleep(15);
                break;
            case HyperXFamily.Haste:
                Clear(0, 0x04, 0xF2);
                _buf[8] = 2;
                Set();
                Tuples(now, 0);
                _buf[8] = 2;
                Set();
                break;
            case HyperXFamily.Surge:
                Clear(0x07, 0x14, 0x00, 0xA0);
                for (int i = 0; i < 32; i++) (_buf[0x08 + i], _buf[0x28 + i], _buf[0x48 + i]) = (now[i].R, now[i].G, now[i].B);
                Put(0x6C, now[32]);
                Set();
                break;
            case HyperXFamily.Core:
                Clear(0x07, 0x0A, now[0].R, now[0].G, now[0].B);
                _buf[8] = 0xA0;
                Set();
                break;
            case HyperXFamily.Raid:
                Clear(0x07, 0x0A, now[0].R, now[0].G, now[0].B, now[1].R, now[1].G, now[1].B, 0xA0);
                Set();
                PreciseTimer.Sleep(10);
                break;
            case HyperXFamily.Planes: Planes(now); break;
            case HyperXFamily.Dart or HyperXFamily.DartAir:
                for (int i = 0; i < now.Length; i++)
                {
                    if (old != null && old[i] == now[i]) continue;
                    var c = now[i];
                    Clear(0xD2, (byte)_m.Codes[i], 0x00, 0x08, c.R, c.G, c.B, c.R, c.G, c.B, 100);
                    Out();
                    PreciseTimer.Sleep(2);
                }
                break;
            case HyperXFamily.OriginsCore: Groups(now); break;
            case HyperXFamily.Numbered: Numbered(now, 4, 4); break;
            case HyperXFamily.Eve: Numbered(now, 4, 1); break;
            case HyperXFamily.QuadcastTwo: Numbered(now, 6, 6); break;
        }
    }

    void Packets(Rgb[] now, int packets, byte announced)
    {
        Clear(0, 0x04, 0xF2);
        _buf[9] = announced;
        Set();
        for (int p = 0; p < packets; p++)
        {
            Tuples(now, p);
            Set();
        }
    }

    // ışık başına 81 R G B, pakette 16 ışık; aradaki boş yerler de sayılır
    void Tuples(Rgb[] now, int packet)
    {
        Array.Clear(_buf);
        // altlıklar kullanılmayan yerleri de istiyor
        int last = (_m.Command is HyperXFamily.Mat or HyperXFamily.MatOld ? 31 : _m.Codes.Max()) - packet * 16;
        for (int i = 0; i < 16 && i <= last; i++) _buf[1 + i * 4] = 0x81;
        for (int i = 0; i < now.Length; i++)
            if (_m.Codes[i] / 16 == packet) Put(2 + _m.Codes[i] % 16 * 4, now[i]);
    }

    void Planes(Rgb[] now)
    {
        bool bars = false;
        for (byte channel = 1; channel <= 4; channel++)
        {
            if (channel == 4 && !bars) break;
            Clear(0x07, 0x16, channel, 0xA0);
            for (int i = 0; i < now.Length; i++)
            {
                int at = _m.Codes[i];
                var c = now[i];
                if (at > 0xFF)
                {
                    bars = true;
                    if (channel == 4) (_buf[at >> 16], _buf[at >> 8 & 0xFF], _buf[at & 0xFF]) = (c.R, c.G, c.B);
                }
                else if (channel < 4) _buf[at] = channel switch { 1 => c.R, 2 => c.G, _ => c.B };
            }
            Set();
            PreciseTimer.Sleep(10);
        }
    }

    // altılı gruplar: iki grup yeşil, iki grup kırmızı, iki grup mavi
    void Groups(Rgb[] now)
    {
        const int Payload = 60;
        var all = new byte[384];
        for (int i = 0; i < now.Length; i++)
        {
            int n = _m.Codes[i], at = n / 12 * 48 + n / 6 % 2 * 8 + n % 6;
            (all[at], all[at + 16], all[at + 32]) = (now[i].G, now[i].R, now[i].B);
        }
        for (int at = 0, part = 0; at < all.Length; at += Payload, part++)
        {
            int size = Math.Min(Payload, all.Length - at);
            Clear(0xA2, (byte)part, 0x00, (byte)size);
            all.AsSpan(at, size).CopyTo(_buf.AsSpan(4));
            Out();
        }
    }

    void Numbered(Rgb[] now, byte announced, int packets)
    {
        Clear(0x44, 0x01, announced);
        Out();
        Answer();
        for (int p = 0; p < packets; p++)
        {
            Clear(0x44, 0x02, (byte)p);
            for (int i = 0; i < now.Length; i++)
                if (_m.Codes[i] / 20 == p) Put(4 + _m.Codes[i] % 20 * 3, now[i]);
            Out();
            Answer();
        }
    }

    // QuadCast 2 S her komuta cevap veriyor, okunmadan yenisi gönderilmez
    void Answer()
    {
        if (_m.Command == HyperXFamily.QuadcastTwo) _port!.Read(_buf.Length, 20);
    }

    public override void Dispose()
    {
        _port?.Dispose();
        _feature?.Dispose();
    }
}
