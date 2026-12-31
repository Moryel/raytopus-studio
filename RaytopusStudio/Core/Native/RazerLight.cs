using System.Collections.Concurrent;
using System.IO;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Peripherals;
using RaytopusStudio.Core.Timing;

namespace RaytopusStudio.Core.Native;

// biri cevap beklerken öteki araya girerse cevap kaybolur
public static class RazerBus
{
    static readonly ConcurrentDictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);
    public static object LockFor(string path) => Locks.GetOrAdd(path, _ => new object());
}

// her satır ayrı rapor, sonra özel kareyi göster
public sealed class RazerLight : LightDriver
{
    readonly IFeaturePort _port;
    readonly RazerModel _m;
    readonly object _bus;
    readonly byte[] _buf = new byte[RazerHid.ReportSize + 1];
    readonly byte[] _args;
    readonly Rgb[] _grid;
    readonly int _data;
    byte _tid;
    bool _asked;
    Rgb[]? _last;
    string? _notice;

    // Stored kalıcı hafıza, yalnızca okunur
    const byte Stored = 0x01, Temporary = 0x00;

    public override string? Notice => _notice;

    public RazerLight(IFeaturePort port, RazerModel model)
    {
        _port = port;
        _m = model;
        _bus = RazerBus.LockFor(port.Path);
        _data = model.Command switch { RazerCommand.Extended => 5, RazerCommand.Standard => 4, _ => 2 };
        _args = new byte[_data + model.Cols * 3];
        _grid = new Rgb[model.Rows * model.Cols];
        _tid = model.Ids[0];
    }

    public static RazerLight Open(string path, RazerModel m)
    {
        var ch = HidDevice.OpenFeature(path) ?? throw new IOException(T("Could not open the Razer channel"));
        if (ch.Length != RazerHid.ReportSize + 1) { ch.Dispose(); throw new IOException(T("The Razer channel is not in the expected format")); }
        return new RazerLight(ch, m);
    }

    void Command(byte cls, byte cmd, byte size, ReadOnlySpan<byte> args)
    {
        RazerHid.Build(_tid, cls, cmd, size, args).CopyTo(_buf, 1);
        _buf[0] = 0;
        // önceki komut bitmemiş olabilir
        if (_port.Set(_buf)) return;
        PreciseTimer.Sleep(4);
        if (!_port.Set(_buf)) throw new IOException(T("The Razer device did not accept the command (it may have been removed)"));
    }

    public override void Begin()
    {
        _last = null;
        _notice = null;
        _asked = _m.Tried;
        lock (_bus)
        {
            int? stored = null;
            foreach (byte id in _m.Ids)
            {
                _tid = id;
                if ((stored = Brightness(Stored)) != null) break;
            }
            if (stored == null) _tid = _m.Ids[0];
            // kayıtlı parlaklık 0 ise yalnızca geçici olarak açılır
            if (stored != 0 || Brightness(Temporary) > 0) return;
            Command(Class, Extended ? (byte)0x04 : (byte)0x03, 0x03, stackalloc byte[] { Temporary, _m.LedId, 0xFF });
            if (Brightness(Temporary) > 0) return;
            _notice = T("The brightness stored in the product itself is 0. Raytopus tried to turn it on temporarily but the product did not confirm it. If it stays dark, raise the brightness once from its own keys or in Razer Synapse.");
        }
    }

    bool Extended => _m.Command == RazerCommand.Extended;
    byte Class => Extended ? (byte)0x0F : (byte)0x03;

    // 0-255; null: söylemiyor
    int? Brightness(byte where)
    {
        byte read = Extended ? (byte)0x84 : (byte)0x83;
        Command(Class, read, 0x03, stackalloc byte[] { where, _m.LedId, 0x00 });
        return Answer(Class, read) is { } r && r[1] == (byte)RazerHid.Status.Ok ? r[11] : null;
    }

    byte[]? Answer(byte cls, byte cmd)
    {
        for (int i = 0; i < 3; i++)
        {
            PreciseTimer.Sleep(8);
            if (_port.Get(0) is not { Length: > 11 } r || r[7] != cls || r[8] != cmd) return null;
            if (r[1] != (byte)RazerHid.Status.Busy) return r;
        }
        return null;
    }

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != _m.LedCount) return;
        for (int i = 0; i < frame.Length; i++) _grid[_m.Cells[i]] = frame[i];
        lock (_bus)
        {
            for (int r = 0; r < _m.Rows; r++)
            {
                var row = _grid.AsSpan(r * _m.Cols, _m.Cols);
                if (!full && _last != null && row.SequenceEqual(_last.AsSpan(r * _m.Cols, _m.Cols))) continue;
                Row(r, row);
                PreciseTimer.Sleep(1);
            }
            Show();
            if (!_asked) Ask();
        }
        _last ??= new Rgb[_grid.Length];
        _grid.CopyTo(_last, 0);
    }

    void Row(int r, ReadOnlySpan<Rgb> row)
    {
        byte last = (byte)(_m.Cols - 1);
        ReadOnlySpan<byte> head = _m.Command switch
        {
            RazerCommand.Extended => [0, 0, (byte)r, 0, last],
            RazerCommand.Standard => [0xFF, (byte)r, 0, last],
            _ => [0, last],
        };
        head.CopyTo(_args);
        for (int i = 0; i < row.Length; i++)
        {
            _args[_data + i * 3] = row[i].R;
            _args[_data + 1 + i * 3] = row[i].G;
            _args[_data + 2 + i * 3] = row[i].B;
        }
        switch (_m.Command)
        {
            case RazerCommand.Extended: Command(0x0F, 0x03, (byte)_args.Length, _args); break;
            case RazerCommand.Standard: Command(0x03, 0x0B, (byte)_args.Length, _args); break;
            default: Command(0x03, 0x0C, 0x32, _args); break;
        }
    }

    // özel kareyi göster, kaydetmeden
    void Show()
    {
        if (Extended) Command(0x0F, 0x02, 0x0C, stackalloc byte[] { 0x00, 0x00, 0x08 });
        else Command(0x03, 0x0A, 0x02, stackalloc byte[] { 0x05, Temporary });
    }

    // gerçeğinde denenmemiş model komutu tanımıyorsa bırakılır
    void Ask()
    {
        for (int i = 0; i < 2; i++)
        {
            if (Answer(Class, Extended ? (byte)0x02 : (byte)0x0A) is not { } r || r[1] != (byte)RazerHid.Status.NotSupported) { _asked = true; return; }
            if (i == 0) Show();
        }
        LightModels.Refuse(_m.UsbId);
        throw new IOException(T("The product says it does not know this lighting command"));
    }

    public override void Dispose() => _port.Dispose();
}
