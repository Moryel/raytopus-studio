using System.Collections.Concurrent;
using System.IO;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Peripherals;
using RaytopusStudio.Core.Timing;

namespace RaytopusStudio.Core.Native;

// Interface: özellik raporunun USB arayüzü (MI_xx); Zones LED sırasıyla
public sealed record RazerModel(ushort Pid, string Name, DeviceType Type, int Interface, byte TransactionId, byte LedId, int Rows, int Cols, (string Name, int Leds)[] Zones)
{
    public int LedCount => Rows * Cols;

    public static readonly RazerModel[] All =
    {
        new(0x022A, "Razer Cynosa Chroma", DeviceType.Keyboard, 2, 0x3F, 0x05, 6, 22, new[] { ("Keyboard", 132) }),
        new(0x0C04, "Razer Firefly V2", DeviceType.Mousemat, 0, 0x3F, 0x00, 1, 19, new[] { ("LED Strip", 19) }),
        new(0x0099, "Razer Basilisk V3", DeviceType.Mouse, 3, 0x1F, 0x00, 1, 11, new[] { ("Logo", 1), ("Scroll Wheel", 1), ("LED Strip", 9) }),
    };

    public static RazerModel? Find(ushort pid) => Array.Find(All, m => m.Pid == pid);

    public RgbDevice Describe(string path)
    {
        var d = new RgbDevice
        {
            Backend = DeviceBackend.Native, BackendId = path, Location = path,
            Name = Name, Vendor = "Razer", Type = Type, Description = T("Direct USB"),
            ColorCount = LedCount,
            LedNames = Type == DeviceType.Keyboard ? KeyboardNames() : StripNames(),
            Modes = { new RgbMode { Name = "Direct", Flags = RgbMode.FlagHasPerLedColor, ColorMode = RgbMode.ColorsPerLed } },
        };
        if (Type == DeviceType.Keyboard)
            d.Zones.Add(new RgbZone
            {
                Name = Zones[0].Name, Type = 2, LedCount = LedCount, LedsMin = LedCount, LedsMax = LedCount,
                MatrixWidth = Cols, MatrixHeight = Rows, Matrix = Enumerable.Range(0, LedCount).Select(i => (uint)i).ToArray(),
            });
        else
            foreach (var (name, leds) in Zones)
                d.Zones.Add(new RgbZone { Name = name, Type = leds == 1 ? 0 : 1, LedCount = leds, LedsMin = leds, LedsMax = leds });
        d.BuildLayout();
        d.SaveBase();
        return d;
    }

    string[] StripNames() => Zones.SelectMany(z => z.Leds == 1 ? new[] { z.Name } : Enumerable.Range(1, z.Leds).Select(i => $"{z.Name} LED {i}")).ToArray();

    // 22 sütun, boş hücrede LED yok
    static readonly string[][] FullSize =
    {
        new[] { "", "Escape", "", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12", "Print Screen", "Scroll Lock", "Pause/Break", "", "", "*Logo", "" },
        new[] { "", "`", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=", "Backspace", "Insert", "Home", "Page Up", "Num Lock", "Number Pad /", "Number Pad *", "Number Pad -" },
        new[] { "", "Tab", "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P", "[", "]", "\\ (ANSI)", "Delete", "End", "Page Down", "Number Pad 7", "Number Pad 8", "Number Pad 9", "Number Pad +" },
        new[] { "", "Caps Lock", "A", "S", "D", "F", "G", "H", "J", "K", "L", ";", "'", "# (ISO)", "Enter", "", "", "", "Number Pad 4", "Number Pad 5", "Number Pad 6", "" },
        new[] { "", "Left Shift", "\\ (ISO)", "Z", "X", "C", "V", "B", "N", "M", ",", ".", "/", "", "Right Shift", "", "Up Arrow", "", "Number Pad 1", "Number Pad 2", "Number Pad 3", "Number Pad Enter" },
        new[] { "", "Left Control", "Left Windows", "Left Alt", "", "", "", "Space", "", "", "", "Right Alt", "Right Fn", "Menu", "Right Control", "Left Arrow", "Down Arrow", "Right Arrow", "", "Number Pad 0", "Number Pad .", "" },
    };

    static string[] KeyboardNames() =>
        FullSize.SelectMany(r => r).Select(n => n.Length == 0 ? "" : n[0] == '*' && n.Length > 1 ? n[1..] : "Key: " + n).ToArray();
}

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
        _args = new byte[5 + model.Cols * 3];
    }

    public static RazerLight Open(string path, RazerModel m)
    {
        var ch = HidDevice.OpenFeature(path) ?? throw new IOException(T("Could not open the Razer channel"));
        if (ch.Length != RazerHid.ReportSize + 1) { ch.Dispose(); throw new IOException(T("The Razer channel is not in the expected format")); }
        return new RazerLight(ch, m);
    }

    void Command(byte cls, byte cmd, byte size, ReadOnlySpan<byte> args)
    {
        RazerHid.Build(_m.TransactionId, cls, cmd, size, args).CopyTo(_buf, 1);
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
        lock (_bus)
        {
            // kayıtlı parlaklık 0 ise yalnızca geçici olarak açılır
            if (Brightness(Stored) != 0 || Brightness(Temporary) > 0) return;
            Command(0x0F, 0x04, 0x03, stackalloc byte[] { Temporary, _m.LedId, 0xFF });
            if (Brightness(Temporary) > 0) return;
            _notice = T("The brightness stored in the product itself is 0. Raytopus tried to turn it on temporarily but the product did not confirm it. If it stays dark, raise the brightness once from its own keys or in Razer Synapse.");
        }
    }

    // 0-255; null: söylemiyor
    int? Brightness(byte where)
    {
        Command(0x0F, 0x84, 0x03, stackalloc byte[] { where, _m.LedId, 0x00 });
        for (int i = 0; i < 3; i++)
        {
            PreciseTimer.Sleep(8);
            if (_port.Get(0) is not { Length: > 11 } r || r[7] != 0x0F || r[8] != 0x84) return null;
            if (r[1] == (byte)RazerHid.Status.Ok) return r[11];
            if (r[1] != (byte)RazerHid.Status.Busy) return null;
        }
        return null;
    }

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != _m.LedCount) return;
        lock (_bus)
        {
            for (int r = 0; r < _m.Rows; r++)
            {
                var row = frame.Slice(r * _m.Cols, _m.Cols);
                if (!full && _last != null && row.SequenceEqual(_last.AsSpan(r * _m.Cols, _m.Cols))) continue;
                Array.Clear(_args);
                _args[2] = (byte)r;
                _args[3] = 0;
                _args[4] = (byte)(_m.Cols - 1);
                for (int i = 0; i < row.Length; i++)
                {
                    _args[5 + i * 3] = row[i].R;
                    _args[6 + i * 3] = row[i].G;
                    _args[7 + i * 3] = row[i].B;
                }
                Command(0x0F, 0x03, (byte)_args.Length, _args);
                PreciseTimer.Sleep(1);
            }
            Command(0x0F, 0x02, 0x0C, stackalloc byte[] { 0x00, 0x00, 0x08 }); // özel kareyi göster, kaydetmeden
        }
        (_last ??= new Rgb[frame.Length]).AsSpan().Clear();
        frame.CopyTo(_last);
    }

    public override void Dispose() => _port.Dispose();
}
