using System.IO;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Native;

static class NzxtTestleri
{
    public static byte[] Reply(params (int Channel, byte[] Parts)[] channels)
    {
        var r = new byte[NzxtLight.Size];
        (r[0], r[1]) = (0x21, 0x03);
        foreach (var (c, parts) in channels) parts.CopyTo(r, 15 + c * 6);
        return r;
    }

    public static void Run(Action<bool, string> Check)
    {
        var fan = NzxtModel.Find(0x2019)!;
        var parts = fan.Accessories(Reply((0, [0x13, 0x13]), (2, [0x17, 0x17, 0x17]), (5, [0x04])));
        Check(string.Join(" ", parts.Select(p => $"{p.Channel}:{p.Leds}")) == "0:18 0:18 2:8 2:8 2:8 5:10" && parts.Select(p => p.Name).Distinct().Count() == 6, "NZXT: takılı fan ve şeritler denetleyiciden okunuyor");
        Check(fan.Accessories(Reply((0, [0x13, 0xEE, 0x13]))).Count == 1 && fan.Accessories(Reply((0, [0x15, 0x15, 0x15]))).Sum(p => p.Leds) == 40
              && NzxtModel.Find(0x2002)!.Accessories(Reply((3, [0x04]))).Count == 0 && fan.Accessories([0x21, 0x03]).Count == 0, "NZXT: tanınmayan parça, dolu kanal ve kısa cevap güvenle atlanıyor");

        var port = new SahteRapor();
        var drv = new NzxtLight(port, fan, NzxtLight.PerChannel(fan, parts));
        var frame = Enumerable.Range(0, parts.Sum(p => p.Leds)).Select(i => new Rgb((byte)(i + 1), (byte)(i + 100), (byte)(200 - i))).ToArray();
        drv.Begin();
        drv.Send(frame, full: true);
        var sent = port.Take();
        string heads = string.Join(" ", sent.Select(b => $"{b[0]:X2}{b[1]:X2}{b[2]:X2}"));
        Check(heads == "221001 221101 22A001 221004 221104 22A004 221020 22A020", "NZXT: her kanal parça parça gidip sonunda gösteriliyor " + heads);
        var got = sent.Where(b => b[1] != 0xA0).SelectMany(b => Enumerable.Range(0, 20).Select(i => new Rgb(b[5 + i * 3], b[4 + i * 3], b[6 + i * 3]))).Where(c => c != new Rgb(0, 0, 0));
        Check(got.SequenceEqual(frame) && sent.First(b => b[1] == 0xA0).Take(16).SequenceEqual(new byte[] { 0x22, 0xA0, 1, 0, 1, 0, 0, 0x28, 0, 0, 0x80, 0, 0x32, 0, 0, 1 }), "NZXT: renkler doğru sırada");
        frame[40] = new Rgb(9, 9, 9);
        drv.Send(frame, full: false);
        Check(port.Take().All(b => b[2] == 4), "NZXT: yalnızca değişen kanal gönderiliyor");

        var ask = new SahteRapor { Answer = b => b[0] == 0x20 && b[1] == 0x03 ? [new byte[64], Reply((0, [0x13]))] : [] };
        Check(NzxtLight.ReadAccessories(ask)?[15] == 0x13 && ask.Sent.Count == 1 && NzxtLight.ReadAccessories(new SahteRapor()) == null, "NZXT: parça listesi tek soruyla okunuyor, susan denetleyici bekletmiyor");

        bool threw = false;
        try { new NzxtLight(new SahteRapor { Broken = true }, fan, [8, 0, 0, 0, 0, 0]).Send(new Rgb[8], full: true); } catch (IOException) { threw = true; }
        bool refused = LightModels.IsRefused(fan.UsbId);
        LightModels.Forgive(fan.UsbId);
        Check(threw && refused, "NZXT: komutu kabul etmeyen model bırakılıyor");
        var cam = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "NZXT CAM" };
        Check(NzxtModel.All.All(m => VendorSoftware.ConflictFor("NZXT", m.Name, cam) != null) && NzxtModel.All.Select(m => m.Pid).Distinct().Count() == NzxtModel.All.Length, "NZXT: CAM açıkken yazılmıyor");
    }
}
