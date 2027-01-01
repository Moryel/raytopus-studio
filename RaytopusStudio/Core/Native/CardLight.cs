using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using RaytopusStudio.Core.Diagnostics;

namespace RaytopusStudio.Core.Native;

// NV_GPU_CLIENT_ILLUM_ZONE_CONTROL_PARAMS_V1
public static class CardZones
{
    const int Head = 76, ZoneSize = 200, MaxZones = 32, Data = 8;
    public const int Size = Head + MaxZones * ZoneSize;
    const byte Rgb = 1, Fixed = 2, Rgbw = 3, Single = 4;

    public static byte[] Empty()
    {
        var b = new byte[Size];
        BinaryPrimitives.WriteInt32LittleEndian(b, Size | 1 << 16);
        return b;
    }

    static int At(int zone) => Head + zone * ZoneSize;

    public static int[] Usable(byte[] b) => Enumerable.Range(0, Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(8)), 0, MaxZones))
        .Where(i => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(At(i))) is >= Rgb and <= Single).ToArray();

    public static void Paint(byte[] b, int zone, Core.Rgb c, bool useWhite)
    {
        int at = At(zone), type = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at));
        var data = b.AsSpan(at + Data, 64);
        b.AsSpan(at + 4, 4).Clear();
        data.Clear();
        if (type is Fixed or Single) { data[0] = c is { R: 0, G: 0, B: 0 } ? (byte)0 : (byte)100; return; }
        int low = Math.Min(c.R, Math.Min(c.G, c.B)), high = Math.Max(c.R, Math.Max(c.G, c.B));
        if (type == Rgbw && useWhite && high - low <= 10) data[3] = (byte)((high + low) / 2);
        else (data[0], data[1], data[2]) = (c.R, c.G, c.B);
        data[type == Rgbw ? 4 : 3] = 100;
    }
}

// kalıcı kaydeden komutlar hiç yok: MSI 3F, Aura 0E, Fusion AA ve 13, EVGA 1F / 23 / 90, Galax 40
public sealed class CardLight : LightDriver
{
    readonly ICardBus _bus;
    readonly CardModel _m;
    readonly CardLayout _l;
    readonly byte _at;
    readonly Rgb[] _last;
    byte[]? _zones, _before;
    (byte Register, byte Value)[] _saved = [];

    CardLight(ICardBus bus, CardModel m, CardLayout l)
    {
        (_bus, _m, _l, _at) = (bus, m, l, l.Way.Address);
        _last = new Rgb[l.LedCount];
    }

    public static CardLight Open(ICardBus bus, CardModel m, CardLayout l) => new(bus, m, l);

    public override int MaxFps => FpsOf(_l.Way.Family);

    // kart rengini unutmaz
    public override double KeepAliveSeconds => 3600;

    // MsiTwo her renkte 7 yazmaç, her birinden sonra 20 ms
    public static int FpsOf(CardFamily f) => f switch
    {
        // NVAPI paket giderken işlemciyi meşgul ediyor (6-10 ms)
        CardFamily.MsiLed => 20,
        CardFamily.MsiTwo or CardFamily.EpicX or CardFamily.EpicXLarge or CardFamily.FusionIce => 5,
        CardFamily.Fusion or CardFamily.EvgaTuring => 8,
        _ => 10,
    };

    public const int MsiLeds = 34;

    static readonly string[] AmpereZones = ["Front Logo", "End plate Logo", "Back Logo", "Addressable Header"];

    static CardZone[] ZonesOf(CardFamily f) => f switch
    {
        CardFamily.MsiLed => [new("GPU", MsiLeds)],
        CardFamily.FusionTwo => Enumerable.Range(1, 4).Select(i => new CardZone($"GPU zone {i}")).ToArray(),
        CardFamily.FusionSingle => [new("Side")],
        CardFamily.FusionGaming => [new("Right fan"), new("Left fan"), new("Center fan"), new("Side")],
        CardFamily.FusionWater => [new("Waterblock"), new("Backplate")],
        CardFamily.FusionAorusWater => [new("Bottom Logo"), new("Radiator Fans"), new("Top Logo"), new("Side Logo")],
        CardFamily.FusionMaster => [new("Right Fan", 8), new("Left Fan", 8), new("Middle Fan", 8), new("Side Logo"), new("Top Logo")],
        CardFamily.FusionIce => [new("Right Fan"), new("Left Fan"), new("Middle Fan"), new("Backplate"), new("Side Logo")],
        CardFamily.Pny => [new("Fan"), new("Right"), new("Left")],
        CardFamily.EpicX => [new("Logo", 4), new("Front", 20), new("Arrow", 17)],
        CardFamily.EpicXLarge => [new("Side Logo", 4), new("Front", 20), new("Arrow", 19), new("Rear Logo")],
        _ => [new("GPU")],
    };

    // null: kart beklenen cevabı vermedi, ona yazılmaz
    public static CardLayout? Probe(ICardBus bus, CardModel m)
    {
        IOException? error = null;
        foreach (var way in m.Ways)
        {
            try
            {
                if (way.Family is CardFamily.Nvidia or CardFamily.NvidiaRgb)
                {
                    if (bus.ReadZones() is { } z && CardZones.Usable(z) is { Length: > 0 } usable)
                        return new(way, usable.Select((_, i) => new CardZone(usable.Length == 1 ? "GPU" : $"GPU zone {i + 1}")).ToArray(), usable);
                    continue;
                }
                if (way.Family == CardFamily.EvgaAmpere)
                {
                    if (bus.Read(way.Address, 0xB1, 6).All(b => b is 0 or 0xFF)) continue;
                    var info = bus.Read(way.Address, 0xC0, 10);
                    var slots = Enumerable.Range(0, 4).Where(i => info[i + 5] is > 0 and < 0xFF).ToArray();
                    if (slots.Length > 0) return new(way, slots.Select(i => new CardZone(AmpereZones[i])).ToArray(), slots);
                    continue;
                }
                if (Answers(bus, way)) return new(way, ZonesOf(way.Family), []);
            }
            catch (IOException ex) { error = ex; }
        }
        return error == null ? null : throw error;
    }

    static bool Answers(ICardBus bus, CardWay way)
    {
        byte at = way.Address;
        int Get(byte register) => bus.Read(at, register, 1)[0];
        switch (way.Family)
        {
            case CardFamily.Aura: return Get(0x20) == 0x15 && Get(0x21) == 0x89;
            case CardFamily.Palit: return bus.Read(at, 0x07, 1)[0] == 'P' && Get(0x08) == 'A' && Get(0x09) == 'L' && Get(0x0A) == 'I' && Get(0x0B) == 'T';
            case CardFamily.PalitTwo: return Get(0x00) == 0 && Get(0xE0) < 5;
            case CardFamily.Galax: return at == 0x32 ? Get(0x00) is 0x26 or 0x27 && Get(0x01) is 0x10 or 0x20 : Get(0x00) is 0x27 or 0x30;
            case CardFamily.GalaxTwo: return at == 0x51 ? Get(0x00) == 0x80 : Get(0x00) == 0x01 && Get(0x01) == 0x08;
            case CardFamily.Colorful or CardFamily.ColorfulTwo:
                bus.Write(at, -1, [0xAA, 0xEF, 0x81, 0x02, 0x1C, 0x02]);
                return bus.Read(at, -1, 64) is [0xAA, 0xEF, 0x81, ..];
            case CardFamily.Fusion:
                Bytes(bus, at, [0xAB, 0, 0, 0]);
                int first = bus.Read(at, -1, 1)[0], second = bus.Read(at, -1, 1)[0];
                bus.Read(at, -1, 1);
                bus.Read(at, -1, 1);
                // 48 adresli kartlar cevap vermiyor ama çalışıyor
                return at == 0x48 || first == 0xAB && second is 0x10 or 0x11 or 0x12 or 0x14;
            case CardFamily.FusionTwo:
                bus.Write(at, -1, [0xAB, 0, 0, 0, 0, 0, 0, 0]);
                // hep AB: yazdığımızı geri okuyan monitör hattı
                return bus.Read(at, -1, 4) is var r && r[0] == 0xAB && r.Any(b => b != 0xAB);
            case CardFamily.FusionSingle or CardFamily.FusionGaming or CardFamily.FusionWater or CardFamily.FusionAorusWater or CardFamily.FusionMaster or CardFamily.FusionIce:
                var ask = new byte[64];
                (ask[0], ask[1]) = (0x10, 0x01);
                bus.Write(at, -1, ask);
                return bus.Read(at, -1, 4) is [0x01, 0x01 or 0x02, 0x01, _];
            default: return true;
        }
    }

    // Fusion'ın eskisi paketi bayt bayt alıyor, 62 adresli kartta paket 8 bayt
    static void Bytes(ICardBus bus, byte at, ReadOnlySpan<byte> packet)
    {
        foreach (byte b in packet) bus.Write(at, -1, [b]);
        if (at == 0x62) for (int i = 0; i < 4; i++) bus.Write(at, -1, [0]);
    }

    // kartın eski hâli, yalnızca okunabilen ailelerde
    static byte[] Kept(CardFamily f) => f switch
    {
        CardFamily.Aura => [0x04, 0x05, 0x06, 0x07],
        CardFamily.PalitTwo => [0x6C, 0x6D, 0x6E, 0x6F, 0x60, 0xE0],
        CardFamily.Galax => [0x02, 0x03, 0x04, 0x05, 0x06],
        CardFamily.GalaxTwo => [0x02, 0x03, 0x04, 0x2D, 0x30, 0x27],
        _ => [],
    };

    public override void Begin()
    {
        try
        {
            if (_l.Way.Family is CardFamily.Nvidia or CardFamily.NvidiaRgb)
            {
                _zones = _bus.ReadZones() ?? throw new IOException(T("The graphics card did not report its lights"));
                _before = (byte[])_zones.Clone();
            }
            _saved = Kept(_l.Way.Family).Select(r => (r, _bus.Read(_at, r, 1)[0])).ToArray();
        }
        catch (IOException ex) { Failed(ex); throw; }
    }

    public override void Send(ReadOnlySpan<Rgb> frame, bool full)
    {
        if (frame.Length != _last.Length) return;
        try
        {
            Paint(frame, full);
            frame.CopyTo(_last);
            Accepted[_m.UsbId] = true;
        }
        catch (IOException ex) { Failed(ex); throw; }
    }

    // bir kez kabul eden kartın hatası geçicidir (uyku, sürücü güncellemesi), hiç etmeyen OpenRGB'ye bırakılır
    static readonly ConcurrentDictionary<string, bool> Accepted = new(StringComparer.OrdinalIgnoreCase);

    void Failed(IOException ex)
    {
        if (_m.Tried || Accepted.ContainsKey(_m.UsbId)) return;
        LightModels.Refuse(_m.UsbId);
        Log.Warn("Graphics card", $"{_m.Name}: the lighting command was not accepted, left to OpenRGB · {ex.Message}");
    }

    void Set(byte register, byte value) => _bus.Write(_at, register, [value]);

    void Colors(byte register, Rgb c)
    {
        Set(register, c.R);
        Set((byte)(register + 1), c.G);
        Set((byte)(register + 2), c.B);
    }

    void Paint(ReadOnlySpan<Rgb> f, bool full)
    {
        var c = f[0];
        switch (_l.Way.Family)
        {
            case CardFamily.Msi:
                Set(0x26, 0);
                Colors(0x30, c);
                if (full) { Set(0x36, 100); Set(0x22, 0x13); }
                break;
            case CardFamily.MsiTwo:
                foreach (var (register, value) in new (byte, byte)[] { (0x2E, 0), (0x22, 0x1C), (0x30, c.R), (0x31, c.G), (0x32, c.B), (0x36, 100), (0x22, 0x13) })
                {
                    Set(register, value);
                    _bus.Wait(20);
                }
                break;
            case CardFamily.MsiLed: MsiFrame(f, full); break;
            case CardFamily.Aura:
                Colors(0x04, c);
                if (full) Set(0x07, 1);
                break;
            case CardFamily.Palit:
                Colors(0x03, c);
                Set(0x06, 0xFF);
                break;
            case CardFamily.PalitTwo:
                if (full) { Set(0xE0, 0); Set(0x60, 1); }
                Colors(0x6C, c);
                if (full) Set(0x6F, 0xFF);
                break;
            case CardFamily.Galax:
                Colors(0x02, c);
                if (full) { Set(0x05, 0); Set(0x06, 1); }
                break;
            case CardFamily.GalaxTwo:
                Colors(0x02, c);
                if (full) { Set(0x27, 0); Set(0x30, 1); Set(0x2D, 0xFF); }
                break;
            case CardFamily.Pny:
                for (byte i = 0; i < 3; i++) if (full || f[i] != _last[i]) _bus.Write(_at, 0x02, [0x06, 0xFF, i, 0, f[i].R, f[i].G, f[i].B]);
                break;
            case CardFamily.EpicX or CardFamily.EpicXLarge: EpicX(f, full); break;
            case CardFamily.Colorful:
                Checked([0xAA, 0xEF, 0x12, 0x03, 0x01, 0xFF, c.R, c.G, c.B, 0, 0]);
                break;
            case CardFamily.ColorfulTwo:
                var all = new byte[122];
                new byte[] { 0xAA, 0xEF, 0x01, 0x04, 0x88, 0x26 }.CopyTo(all, 0);
                for (int i = 6; i < 120; i += 3) (all[i], all[i + 1], all[i + 2]) = (c.R, c.G, c.B);
                Checked(all);
                break;
            case CardFamily.EvgaPascal:
                Colors(0x09, c);
                if (full) Set(0x0C, 1);
                break;
            case CardFamily.EvgaTuring:
                foreach (byte key in (ReadOnlySpan<byte>)[0xE5, 0xE9, 0xF5, 0xF9]) Set(0x0E, key);
                if (full) Set(0x60, 1);
                Colors(0x6C, c);
                Set(0x6F, 0x64);
                Set(0x08, 0x01);
                Set(0x0E, 0xF0);
                Set(0x0E, 0xE0);
                break;
            case CardFamily.EvgaAmpere: Ampere(f, full); break;
            case CardFamily.Fusion:
                if (full) Bytes(_bus, _at, [0x88, 0x01, 0x05, 0x63]);
                Bytes(_bus, _at, [0x40, c.R, c.G, c.B]);
                break;
            case CardFamily.FusionTwo: FusionTwo(f, full); break;
            case CardFamily.Nvidia or CardFamily.NvidiaRgb:
                for (int i = 0; i < f.Length; i++) CardZones.Paint(_zones!, _l.Slots[i], f[i], _l.Way.Family == CardFamily.Nvidia);
                _bus.WriteZones(_zones!);
                break;
            default: Blackwell(f, full); break;
        }
    }

    void Slow(byte register, params ReadOnlySpan<byte> value)
    {
        _bus.Write(_at, register, value);
        _bus.Wait(20);
    }

    // hazırlık iki kez yazılınca kart bu kanala geçiyor
    void MsiFrame(ReadOnlySpan<Rgb> f, bool full)
    {
        for (int i = 0; full && i < 2; i++)
        {
            Slow(0x2D, 0);
            Slow(0x46, 1);
            Slow(0x22, 0x1C);
            foreach (byte block in (ReadOnlySpan<byte>)[0x29, 0x27, 0x28]) Slow(block, 0, 0, 0xFF);
            Slow(0x36, 0x14);
            Slow(0x38, 4);
            Slow(0x22, 0x08);
        }
        if (full) Slow(0x2E, 1);
        var data = new byte[MsiLeds * 4];
        for (int i = 0; i < f.Length; i++) (data[i * 4], data[i * 4 + 1], data[i * 4 + 2]) = (f[i].B, f[i].G, f[i].R);
        _bus.Write(_at, 0x49, data);
    }

    void Checked(byte[] packet)
    {
        int sum = packet.Sum(b => b);
        (packet[^2], packet[^1]) = ((byte)sum, (byte)(sum >> 8));
        _bus.Write(_at, -1, packet);
    }

    void EpicX(ReadOnlySpan<Rgb> f, bool full)
    {
        const byte front = 0x04, arrow = 0x02, rear = 0x0F, direct = 0x09;
        if (full)
            foreach (byte zone in _l.Zones.Count == 4 ? (ReadOnlySpan<byte>)[front, arrow, rear] : [front, arrow]) _bus.Write(_at, zone, [direct, 0xFF, 0, 0, 0, 0, 0]);
        int arrows = _l.Zones[2].Leds;
        for (int i = 0; i < f.Length; i++)
        {
            if (!full && f[i] == _last[i]) continue;
            var (zone, led) = i < 4 ? (front, i + 20) : i < 24 ? (front, i - 4) : i < 24 + arrows ? (arrow, i - 24) : (rear, 0);
            _bus.Write(_at, zone, [direct, 0xFF, (byte)led, 0, f[i].R, f[i].G, f[i].B]);
        }
    }

    void Ampere(ReadOnlySpan<Rgb> f, bool full)
    {
        if (full) _bus.Write(_at, 0xB2, [0x04, 0xC6, 0xEB, 0xEA, 0x15]);
        for (int i = 0; i < f.Length; i++)
            if (full || f[i] != _last[i]) _bus.Write(_at, 0xC1 + _l.Slots[i], [0x04, 0xFF, f[i].R, f[i].G, f[i].B]);
        if (!full) return;
        byte[] mode = [0x09, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0];
        foreach (int s in _l.Slots) mode[s + 1] = 1;
        _bus.Write(_at, 0xC0, mode);
    }

    void FusionTwo(ReadOnlySpan<Rgb> f, bool full)
    {
        for (int z = 0; z < 4; z++)
        {
            if (!full && f[z] == _last[z]) continue;
            if (full) _bus.Write(_at, -1, [0x88, 0x01, 0x02, 0x63, 0, (byte)(z + 1), 0, 0]);
            _bus.Write(_at, -1, z switch
            {
                0 or 1 => [0xB0, 0x01, f[0].R, f[0].G, f[0].B, f[1].R, f[1].G, f[1].B],
                2 => [0xB1, 0x01, f[2].R, f[2].G, f[2].B, 0, 0, 0],
                _ => [0x40, f[3].R, f[3].G, f[3].B, 4, 0, 0, 0],
            });
        }
    }

    // kart bölge sayısından çok paket bekliyor, artanlar son rengi alır
    void Blackwell(ReadOnlySpan<Rgb> f, bool full)
    {
        var family = _l.Way.Family;
        var (first, count) = family switch
        {
            CardFamily.FusionSingle => (0, 1),
            CardFamily.FusionWater => (0, 3),
            CardFamily.FusionAorusWater => (1, 5),
            _ => (0, 6),
        };
        bool ice = family == CardFamily.FusionIce, fans = family is CardFamily.FusionIce or CardFamily.FusionMaster;
        for (int slot = first; slot < count; slot++)
        {
            int zone = slot == 5 && fans ? 4 : slot - first, start = 0;
            if (zone >= _l.Zones.Count) zone = _l.Zones.Count - 1;
            for (int i = 0; i < zone; i++) start += _l.Zones[i].Leds;
            var colors = f.Slice(start, _l.Zones[zone].Leds);
            if (!full && colors.SequenceEqual(_last.AsSpan(start, colors.Length))) continue;
            var p = new byte[64];
            (p[0], p[1], p[2], p[3], p[4]) = (ice ? (byte)0x12 : (byte)0x16, 0x01, ice ? (byte)0x01 : (byte)0x00, 0x03, 0x0A);
            (p[5], p[6], p[7], p[9]) = (colors[0].R, colors[0].G, colors[0].B, (byte)slot);
            if (colors.Length > 1 && colors.ContainsAnyExcept(colors[0]))
            {
                p[10] = (byte)colors.Length;
                for (int i = 0; i < colors.Length; i++) (p[11 + i * 3], p[12 + i * 3], p[13 + i * 3]) = (colors[i].R, colors[i].G, colors[i].B);
            }
            _bus.Write(_at, -1, p);
        }
    }

    public override void Restore()
    {
        if (_before != null) _bus.WriteZones(_before);
        foreach (var (register, value) in _saved) Set(register, value);
        if (_l.Way.Family != CardFamily.MsiLed) return;
        // kartın kendi gökkuşağı
        foreach (var (register, value) in new (byte, byte)[] { (0x2E, 0), (0x46, 0), (0x22, 0x1C), (0x36, 100), (0x22, 0x08) }) Slow(register, value);
    }

    public override void Dispose() { }
}
