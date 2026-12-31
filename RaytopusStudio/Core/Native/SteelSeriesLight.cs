using System.IO;
using System.Text;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Timing;

namespace RaytopusStudio.Core.Native;

// kaydet komutları (06, 09, 11, 59) bilerek yok
public sealed class SteelSeriesLight : LightDriver
{
    const byte Air = 0x40, Full = 100;

    readonly SteelSeriesModel _m;
    readonly IReportPort? _port;
    readonly IFeaturePort? _feature;
    readonly int _size;
    readonly byte[] _out;
    readonly byte[] _set;
    Rgb[]? _last;
    bool _works;
    SteelSeriesFamily _keys;

    // size: çıkış raporu, rapor kimliği hariç
    public SteelSeriesLight(SteelSeriesModel model, IReportPort? port, int size, IFeaturePort? feature)
    {
        _m = model;
        _port = port;
        _feature = feature;
        _size = size;
        _out = new byte[size];
        _set = new byte[feature?.Length ?? 0];
        _keys = model.Command;
        _works = model.Tried;
    }

    public static SteelSeriesLight Open(string path, SteelSeriesModel m)
    {
        var port = m.NeedsOutput ? HidDevice.OpenPath(path) ?? throw new IOException(T("Could not open the SteelSeries channel")) : null;
        var feature = m.FeatureBytes > 0 ? HidDevice.OpenFeature(path) : null;
        if (m.FeatureBytes > 0 && feature == null) { port?.Dispose(); throw new IOException(T("Could not open the SteelSeries channel")); }
        return new SteelSeriesLight(m, port, port == null ? 0 : port.OutputLength - 1, feature);
    }

    bool OverAir => _m.Command is SteelSeriesFamily.AeroxAir or SteelSeriesFamily.Rival3Air or SteelSeriesFamily.ApexAir;

    public override int MaxFps => OverAir ? 10 : _m.Command is SteelSeriesFamily.Rival700 or SteelSeriesFamily.Qck ? 15 : 30;

    public override double KeepAliveSeconds => OverAir ? 30 : 5;

    void Write(params ReadOnlySpan<byte> data)
    {
        Array.Clear(_out);
        data.CopyTo(_out);
        Out();
    }

    void Out()
    {
        bool answers = _m.Command == SteelSeriesFamily.AeroxAir;
        if (answers) _out[0] |= Air;
        _port!.Write(_out, _size);
        // cevabı okunmazsa alıcı sonraki komutu almıyor
        if (answers) _port.Read(_size, 20);
        else PreciseTimer.Sleep(1);
    }

    void Set(params ReadOnlySpan<byte> data)
    {
        Array.Clear(_set);
        data.CopyTo(_set.AsSpan(1));
        SendSet();
    }

    void SendSet()
    {
        if (_feature!.Set(_set)) return;
        PreciseTimer.Sleep(4);
        if (!_feature.Set(_set)) throw new IOException(T("The SteelSeries device did not accept the command (it may have been removed)"));
    }

    // gerçeğinde denenmemiş model ilk komutları kabul etmezse bırakılır
    void Careful(Action send)
    {
        try { send(); }
        catch (IOException) when (!_works && !OverAir)
        {
            LightModels.Refuse(_m.UsbId);
            throw;
        }
    }

    public override void Begin()
    {
        _last = null;
        Careful(Prepare);
    }

    void Prepare()
    {
        switch (_m.Command)
        {
            case SteelSeriesFamily.Aerox:
                Set(0x2D);
                Write(0x23, Full);
                break;
            case SteelSeriesFamily.AeroxCable or SteelSeriesFamily.AeroxAir or SteelSeriesFamily.Rival3Air:
                Set(0x2D);
                Write(0x23, Full / 10);
                break;
            case SteelSeriesFamily.Rival5:
                Set(0x23, Full);
                break;
            case SteelSeriesFamily.Rival100:
                Write(0x07, 0x00, 0x01);
                break;
            case SteelSeriesFamily.Rival300:
                foreach (byte zone in _m.Codes) Write(0x07, (byte)(zone + 1), 0x01);
                break;
            case SteelSeriesFamily.ApexEight:
                Write(0x23, 0x10);
                break;
            case SteelSeriesFamily.ApexAsk or SteelSeriesFamily.ApexTwoAsk:
                _keys = IsNewFirmware() ? SteelSeriesFamily.ApexNew : _m.Command == SteelSeriesFamily.ApexAsk ? SteelSeriesFamily.Apex : SteelSeriesFamily.ApexTwo;
                break;
        }
        if (_keys is SteelSeriesFamily.ApexNew or SteelSeriesFamily.ApexAir) Set(0x4B);
    }

    // 1.19.7 ve sonrası yeni paketleri istiyor
    bool IsNewFirmware()
    {
        _port!.Drain();
        Write(0x90);
        for (int i = 0; i < 4; i++)
        {
            if (_port.Read(_size, 100) is not { Length: > 1 } r) break;
            if (r[0] != 0x90) continue;
            var text = Encoding.ASCII.GetString(r, 1, r.Length - 1).Trim('\0', ' ');
            return Version.TryParse(text, out var v) && v >= new Version(1, 19, 7);
        }
        return false;
    }

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != _m.LedCount) return;
        var now = frame.ToArray();
        var old = full ? null : _last;
        Careful(() => Frame(now, old));
        _works = true;
        _last = now;
    }

    void Frame(Rgb[] now, Rgb[]? old)
    {
        switch (_m.Command)
        {
            case SteelSeriesFamily.Rival5: Zones([0x21, 0xFF, 0x03], now, feature: true); return;
            case SteelSeriesFamily.ApexEight: Zones([0x21, 0xFF], now, feature: false); return;
            case SteelSeriesFamily.ApexTen:
                Write(0x0A, 0x00, Full);
                Zones([0x0B, 0x00], now, feature: false);
                return;
            case SteelSeriesFamily.ApexOld: Old(now); return;
            case SteelSeriesFamily.Qck: Mat(now[0], now[1]); return;
            case >= SteelSeriesFamily.Apex: Keys(now); return;
        }
        for (int i = 0; i < now.Length; i++)
            if (old == null || old[i] != now[i]) One(_m.Codes[i], now[i]);
        if (_m.Command == SteelSeriesFamily.Rival3) Write(0x06, 0x00, 0x04);
    }

    void One(byte zone, Rgb c)
    {
        switch (_m.Command)
        {
            case SteelSeriesFamily.Aerox:
                Array.Clear(_out);
                _out[0] = 0x21;
                _out[1] = (byte)(1 << zone);
                (_out[2 + zone * 3], _out[3 + zone * 3], _out[4 + zone * 3]) = (c.R, c.G, c.B);
                Out();
                break;
            case SteelSeriesFamily.AeroxCable or SteelSeriesFamily.AeroxAir: Write(0x21, 0x01, zone, c.R, c.G, c.B); break;
            case SteelSeriesFamily.Rival3Air: Write(0x13, zone, c.R, c.G, c.B); break;
            case SteelSeriesFamily.Rival3: Write(0x05, 0x00, zone, c.R, c.G, c.B, Full); break;
            case SteelSeriesFamily.Rival100: Write(0x05, 0x00, c.R, c.G, c.B); break;
            case SteelSeriesFamily.Rival300: Write(0x08, (byte)(zone + 1), c.R, c.G, c.B); break;
            case SteelSeriesFamily.Rival700: Set(0x05, 0x00, zone, c.R, c.G, c.B, 0, 0, 0, 0, 0, zone, 0x01); break;
            case SteelSeriesFamily.Sensei:
                Array.Clear(_out);
                _out[0x00] = 0x5B;
                _out[0x02] = zone;
                // duran renk, bir renk; başı ve sonu aynı
                _out[0x13] = _out[0x1B] = 0x01;
                (_out[0x1C], _out[0x1D], _out[0x1E]) = (_out[0x1F], _out[0x20], _out[0x21]) = (c.R, c.G, c.B);
                Out();
                break;
        }
    }

    void Zones(ReadOnlySpan<byte> head, Rgb[] now, bool feature)
    {
        var to = feature ? _set.AsSpan(1) : _out;
        to.Clear();
        head.CopyTo(to);
        for (int i = 0; i < now.Length; i++)
        {
            int at = head.Length + _m.Codes[i] * 3;
            (to[at], to[at + 1], to[at + 2]) = (now[i].R, now[i].G, now[i].B);
        }
        if (feature) SendSet(); else Out();
    }

    // bölge başına R, G, B, parlaklık (en çok 8)
    void Old(Rgb[] now)
    {
        Array.Clear(_out);
        _out[0] = 0x07;
        for (int i = 0; i < now.Length; i++)
        {
            int at = 2 + _m.Codes[i] * 4;
            (_out[at], _out[at + 1], _out[at + 2], _out[at + 3]) = (now[i].R, now[i].G, now[i].B, 0x08);
        }
        Out();
    }

    void Mat(Rgb bottom, Rgb top)
    {
        Set(0x0E, 0x00, 0x02, 0x00, bottom.R, bottom.G, bottom.B, 0xFF, 0x32, 0xC8, 0, 0, 0, 0x01,
            0, 0, top.R, top.G, top.B, 0xFF, 0x32, 0xC8, 0, 0, 0x01, 0x01, 0, 0x01);
        Write(0x0D);
    }

    void Keys(Rgb[] now)
    {
        Array.Clear(_set);
        _set[1] = _keys switch { SteelSeriesFamily.Apex => 0x3A, SteelSeriesFamily.ApexAir => 0x61, _ => 0x40 };
        _set[2] = (byte)now.Length;
        for (int i = 0; i < now.Length; i++)
        {
            int at = 3 + i * 4;
            (_set[at], _set[at + 1], _set[at + 2], _set[at + 3]) = (_m.Codes[i], now[i].R, now[i].G, now[i].B);
        }
        SendSet();
    }

    // klavye kendi ışığına döner; ötekilerde bunun komutu bilinmiyor, son renk kalır
    public override void Restore()
    {
        if (_m.PerKey) Write(_keys is SteelSeriesFamily.ApexNew or SteelSeriesFamily.ApexAir ? (byte)0x41 : (byte)0x3B);
        _last = null;
    }

    public override void Dispose()
    {
        _port?.Dispose();
        _feature?.Dispose();
    }
}
