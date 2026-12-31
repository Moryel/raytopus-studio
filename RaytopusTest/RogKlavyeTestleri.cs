using System.IO;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Native;

static class RogKlavyeTestleri
{
    public static void Run(Action<bool, string> Check)
    {
        List<string> wrong = new(), shape = new();
        foreach (var m in RogKeyboardModel.All)
        {
            var port = new SahteRapor();
            var drv = new RogKeyboardLight(port, 64, m);
            var frame = Enumerable.Range(0, m.Codes.Length).Select(i => new Rgb((byte)(i + 1), (byte)(255 - i), (byte)(i * 2))).ToArray();
            drv.Begin();
            drv.Send(frame, full: true);
            var sent = port.Take();
            var got = sent.SelectMany(s => Enumerable.Range(0, s[2]).Select(i => (s[4 + i * 4], new Rgb(s[5 + i * 4], s[6 + i * 4], s[7 + i * 4]))));
            var want = m.Codes.SelectMany((codes, led) => codes.Select(c => (c, frame[led])));
            bool ok = sent.All(s => s[0] == 0xC0 && s[1] == 0x81 && s[2] is > 0 and <= 15 && s[3] == 0) && got.SequenceEqual(want);
            drv.Send(frame, full: false);
            ok &= port.Take().Count == 0;
            frame[3] = new Rgb(7, 7, 7);
            drv.Send(frame, full: false);
            var one = port.Take();
            ok &= one.Count == 1 && one[0][2] == m.Codes[3].Length;
            drv.Restore();
            if (!ok || port.Sent.Count > 0) wrong.Add(m.Name);
            var all = m.Codes.SelectMany(c => c).ToList();
            if (all.Distinct().Count() != all.Count || m.LedNames.Distinct().Count() != m.LedNames.Length) shape.Add(m.Name);
        }
        Check(RogKeyboardModel.All.Length == 23 && wrong.Count == 0, $"ASUS klavye: {RogKeyboardModel.All.Length} modelde renkler doğru tuşa gidiyor, yalnızca geçici renk komutu var " + string.Join(", ", wrong));
        Check(shape.Count == 0 && !RogKeyboardModel.All.Any(m => RogMouseModel.Find(m.Pid) != null || AuraLight.Pids.Contains(m.Pid)), "ASUS klavye: tuş numaraları ve kimlikler çakışmıyor " + string.Join(", ", shape));
        Check(RogKeyboardModel.IsChannel(new("x", 0xFF00, 1, 65, 65, 0)) && !RogKeyboardModel.IsChannel(new("x", 0xFF00, 1, 9, 9, 0)) && !RogKeyboardModel.IsChannel(new("x", 1, 6, 65, 65, 0)), "ASUS klavye: komutlar yalnızca ayar kanalına gidiyor");

        var some = RogKeyboardModel.All[0];
        bool threw = false;
        try { new RogKeyboardLight(new SahteRapor { Broken = true }, 64, some).Send(new Rgb[some.Codes.Length], full: true); } catch (IOException) { threw = true; }
        bool refused = LightModels.IsRefused(some.UsbId);
        LightModels.Forgive(some.UsbId);
        Check(threw && refused, "ASUS klavye: komutu kabul etmeyen model bırakılıyor");
        var crate = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Armoury Crate" };
        Check(RogKeyboardModel.All.All(m => VendorSoftware.ConflictFor("ASUS", m.Name, crate) != null), "ASUS klavye: Armoury Crate açıkken klavyeye yazılmıyor");
    }
}
