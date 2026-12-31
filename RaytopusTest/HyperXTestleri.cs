using System.IO;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Native;

static class HyperXTestleri
{
    static Rgb[] Frame(int leds) => Enumerable.Range(0, leds).Select(i => new Rgb((byte)(i + 1), (byte)(i + 90), (byte)(250 - i))).ToArray();

    static bool HasId(HyperXModel m) => m.Command is HyperXFamily.Numbered or HyperXFamily.Eve or HyperXFamily.QuadcastTwo;

    static (HyperXLight Light, SahteRapor Port, SahteAyar Set) Open(HyperXModel m)
    {
        var port = new SahteRapor();
        var set = new SahteAyar(m.FeatureBytes);
        return (m.UsesOutput ? new HyperXLight(m, port, HasId(m) ? 65 : 64, null) : new HyperXLight(m, null, 0, set), port, set);
    }

    // paketlerden geri okunan renk; bilinmeyen yer (0,0,0)
    static Rgb Seen(HyperXModel m, int code, List<byte[]> s)
    {
        static Rgb At(byte[] b, int i) => new(b[i], b[i + 1], b[i + 2]);
        switch (m.Command)
        {
            case HyperXFamily.Board or HyperXFamily.Small or HyperXFamily.EliteTwo or HyperXFamily.Mat or HyperXFamily.MatOld:
                var p = s[1 + code / 16];
                return p[1 + code % 16 * 4] == 0x81 ? At(p, 2 + code % 16 * 4) : default;
            case HyperXFamily.Microphone: return s[0][1 + code * 4] == 0x81 ? At(s[0], 2 + code * 4) : default;
            case HyperXFamily.Haste: return s[1][1] == 0x81 ? At(s[1], 2) : default;
            case HyperXFamily.Surge: return code == 32 ? At(s[0], 0x6C) : new(s[0][8 + code], s[0][0x28 + code], s[0][0x48 + code]);
            case HyperXFamily.Core or HyperXFamily.Raid: return At(s[0], 2 + code * 3);
            case HyperXFamily.Planes:
                return code > 0xFF ? new(s[3][code >> 16], s[3][code >> 8 & 0xFF], s[3][code & 0xFF]) : new(s[0][code], s[1][code], s[2][code]);
            case HyperXFamily.Dart or HyperXFamily.DartAir: return s.FirstOrDefault(b => b[1] == code) is { } d ? At(d, 4) : default;
            case HyperXFamily.OriginsCore:
                var all = s.SelectMany(b => b.Skip(4).Take(b[3])).ToArray();
                int at = code / 12 * 48 + code / 6 % 2 * 8 + code % 6;
                return new(all[at + 16], all[at], all[at + 32]);
            default: return At(s[1 + code / 20], 4 + code % 20 * 3);
        }
    }

    static bool Head(HyperXModel m, List<byte[]> s) => m.Command switch
    {
        HyperXFamily.Board => s.Count == 10 && s[0][1] == 4 && s[0][2] == 0xF2 && s[0][9] == 9,
        HyperXFamily.EliteTwo => s.Count == 10 && s[0][1] == 4 && s[0][2] == 0xF2 && s[0][9] == 0,
        HyperXFamily.Small => s.Count == 6 && s[0][9] == 5,
        HyperXFamily.Mat or HyperXFamily.MatOld => s.Count == 3 && s[0][9] == 2,
        HyperXFamily.Microphone => s.Count == 2 && s[1][1] == 4 && s[1][2] == 0xF2 && s[1][9] == 1,
        HyperXFamily.Haste => s.Count == 2 && s[0][1] == 4 && s[0][2] == 0xF2 && s[0][8] == 2 && s[1][8] == 2,
        HyperXFamily.Surge => s.Count == 1 && s[0][0] == 7 && s[0][1] == 0x14 && s[0][3] == 0xA0,
        HyperXFamily.Core or HyperXFamily.Raid => s.Count == 1 && s[0][0] == 7 && s[0][1] == 0x0A && s[0][8] == 0xA0,
        HyperXFamily.Planes => s.Count == (m.LedCount > 106 ? 4 : 3) && s.Select((b, i) => b[0] == 7 && b[1] == 0x16 && b[2] == i + 1 && b[3] == 0xA0).All(x => x),
        HyperXFamily.Dart or HyperXFamily.DartAir => s.Count == 2 && s.All(b => b[0] == 0xD2 && b[2] == 0 && b[3] == 8 && b[10] == 100),
        HyperXFamily.OriginsCore => s.Count == 7 && s.Select((b, i) => b[0] == 0xA2 && b[1] == i).All(x => x) && s.Sum(b => b[3]) == 384,
        _ => s[0][0] == 0x44 && s[0][1] == 1 && s.Skip(1).Select((b, i) => b[0] == 0x44 && b[1] == 2 && b[2] == i).All(x => x),
    };

    public static void Run(Action<bool, string> Check)
    {
        List<string> wrong = new(), saves = new(), shape = new();
        foreach (var m in HyperXModel.All)
        {
            var f = Frame(m.LedCount);
            var (drv, port, set) = Open(m);
            drv.Begin();
            drv.Send(f, full: true);
            var sent = m.UsesOutput ? port.Take() : set.Take();
            if (!Head(m, sent) || m.Codes.Where((c, i) => Seen(m, c, sent) != f[i]).Any()) wrong.Add($"{m.Name} {m.Command}");
            drv.KeepAlive(f);
            drv.Send(f.Reverse().ToArray(), full: false);
            drv.Restore();
            foreach (var b in sent.Concat(port.Take()).Concat(set.Take()))
            {
                int at = b[0] == 0 ? 1 : 0;
                if (b[at] is 0xDE or 0x23 or 0x08 or 0xA7 or 0x40 or 0x42 || b[at] == 4 && b[at + 1] != 0xF2 || b[0] == 0x44 && b[1] is not (1 or 2)) saves.Add(m.Name);
            }
            var d = m.Describe("test");
            if (d.ColorCount != m.LedCount || d.Zones.Sum(z => z.LedCount) != m.LedCount || m.LedNames.Distinct().Count() != m.LedCount || m.Codes.Distinct().Count() != m.LedCount) shape.Add(m.Name);
        }
        string Bad(List<string> l) => l.Count > 0 ? " · " + string.Join(", ", l.Distinct()) : "";
        Check(HyperXModel.All.Length == 37 && wrong.Count == 0, $"HyperX: {HyperXModel.All.Length} modelde her LED'in rengi komuttaki kendi yerinde" + Bad(wrong));
        Check(saves.Count == 0, "HyperX: hiçbir modele kaydet ya da parlaklık komutu gitmiyor" + Bad(saves));
        Check(shape.Count == 0, "HyperX: LED adları, numaraları ve bölgeleri tutarlı" + Bad(shape));

        HyperXModel By(ushort vid, ushort pid) => HyperXModel.Find(vid, pid)!;
        int Code(HyperXModel m, string led) => m.Codes[Array.IndexOf(m.LedNames, led)];
        Check(Code(By(0x0951, 0x16E5), "Key: F3") == 24 && Code(By(0x0951, 0x16E5), "Key: Number Pad Enter") == 125 && Code(By(0x0951, 0x16E6), "Key: `") == 8 && Code(By(0x0951, 0x16BE), "RGB Strip 1") == 0x082939, "HyperX: klavyelerde atlanan yerler sayılıyor");
        Check(HyperXModel.Find(0x03F0, 0x0C17) == null, "HyperX: HP'nin öteki ürünleri HyperX sayılmıyor");

        var dart = Open(By(0x0951, 0x16E2));
        dart.Light.Send([new(1, 1, 1), new(2, 2, 2)], full: true);
        dart.Port.Take();
        dart.Light.Send([new(1, 1, 1), new(3, 3, 3)], full: false);
        Check(dart.Port.Take() is [{ } one] && one[1] == 0, "HyperX: Dart'ta yalnızca değişen bölge gönderiliyor");
        Check(Open(By(0x0951, 0x16E5)).Light.KeepAliveSeconds <= 0.1 && dart.Light.KeepAliveSeconds > 1, "HyperX: rengi unutan ürün sürekli besleniyor, pilli fare beslenmiyor");

        bool Refused(HyperXModel m)
        {
            using var drv = m.UsesOutput ? new HyperXLight(m, new SahteRapor { Broken = true }, 65, null) : new HyperXLight(m, null, 0, new SahteAyar(m.FeatureBytes) { Refuses = true });
            bool threw = false;
            try { drv.Begin(); drv.Send(Frame(m.LedCount), full: true); } catch (IOException) { threw = true; }
            bool refused = LightModels.IsRefused(m.UsbId);
            LightModels.Forgive(m.UsbId);
            return threw && refused == (m.Command != HyperXFamily.DartAir);
        }
        var odd = HyperXModel.All.Where(m => !Refused(m)).Select(m => m.Name).ToList();
        Check(odd.Count == 0, "HyperX: komutu kabul etmeyen model OpenRGB'ye bırakılıyor, uykudaki kablosuz fare bırakılmıyor" + Bad(odd));
        Check(By(0x03F0, 0x0591).IsChannel(new("x", 0xFF90, 0xFF00, 0, 0, 65)) && !By(0x03F0, 0x0591).IsChannel(new("x", 0xFF00, 1, 0, 0, 65)) && !By(0x0951, 0x16E5).IsChannel(new("x", 1, 6, 9, 2, 65)), "HyperX: komutlar üreticinin kanalına gidiyor");
    }
}
