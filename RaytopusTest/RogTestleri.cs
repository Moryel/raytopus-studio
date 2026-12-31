using System.IO;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Native;
using RaytopusStudio.Core.Peripherals;

static class RogTestleri
{
    static bool Settings(RogMouseModel m)
    {
        var state = new byte[64];
        byte[] colors = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12], before = (byte[])colors.Clone();
        (state[0], state[1], state[4], state[6], state[8], state[10], state[12]) = (0x12, 0x04, 7, 15, 31, 31, 3);
        var port = new SahteRapor
        {
            Answer = b =>
            {
                if (b[0] == 0x12)
                {
                    var r = (byte[])state.Clone();
                    r[2] = b[2];
                    if (b[2] == 2) for (int i = 0; i < 4; i++) (r[4 + i * 4], r[5 + i * 4], r[6 + i * 4], r[7 + i * 4]) = (state[4 + i * 2], state[5 + i * 2], state[4 + i * 2], state[5 + i * 2]);
                    if (b[2] == 3) colors.CopyTo(r, 4);
                    return [new byte[64], r];
                }
                if (b[2] < 4 && m.Dpi!.Colors) b.AsSpan(6, 3).CopyTo(colors.AsSpan(b[2] * 3));
                if (b[2] == 4) state[12] = b[4];
                else (state[4 + b[2] * 2], state[5 + b[2] * 2]) = (b[4], b[5]);
                return [(byte[])b.Clone()];
            },
        };
        var s = new RogMouseSettings(m, port, 64);
        DeviceOption Of(string id) => s.Read().First(o => o.Id == id);
        bool ok = s.Read().Count == 5 && Of("dpi1").First == 8 * m.Dpi!.Step && Of("polling").First == 1000;
        foreach (var (id, v) in new[] { ("dpi1", m.Dpi!.Max), ("dpi2", 100), ("dpi4", 3200), ("polling", 250), ("polling", (m.Dpi.Rates ?? [1000])[^1]) })
            ok &= Of(id).Validate([v]) == null && s.Write(Of(id), [v]) == null && Of(id).First == v;
        ok &= Of("dpi1").Validate([m.Dpi!.Max + m.Dpi.Step]) != null;
        return ok && colors.SequenceEqual(before) && port.Sent.All(b => b[0] is 0x12 or 0x51);
    }

    public static void Run(Action<bool, string> Check)
    {
        List<string> wrong = new(), shape = new();
        foreach (var m in RogMouseModel.All)
        {
            var port = new SahteRapor();
            var drv = new RogMouseLight(port, 64, m);
            var frame = Enumerable.Range(0, m.Codes.Length).Select(i => new Rgb((byte)(i + 1), (byte)(i + 90), (byte)(250 - i))).ToArray();
            drv.Begin();
            drv.Send(frame, full: false);
            var sent = port.Take();
            bool ok = m.Bright > 0
                ? sent.Count == frame.Length && sent.Select((s, i) => s.AsSpan(0, 10).SequenceEqual(new byte[] { 0x51, 0x28, m.Codes[i], 0, 0, m.Bright, frame[i].R, frame[i].G, frame[i].B, 0 })).All(x => x)
                : sent.Count == (frame.Length + 4) / 5 && sent.All(s => s[0] == 0x51 && s[1] == 0x29 && s[3] == 0)
                  && sent.SelectMany(s => Enumerable.Range(0, s[2]).Select(i => (Led: s[4] + i, Color: new Rgb(s[5 + i * 3], s[6 + i * 3], s[7 + i * 3])))).SequenceEqual(frame.Select((c, i) => (i, c)));
            if (m.Bright > 0)
            {
                frame[0] = new Rgb(9, 9, 9);
                drv.Send(frame, full: false);
                ok &= port.Take().Count == 1;
                drv.KeepAlive(frame);
                ok &= port.Take().Count == frame.Length;
            }
            drv.Restore();
            if (!ok || port.Sent.Count > 0) wrong.Add(m.Name);
            if (m.Bright == 0 && !m.Codes.Select(c => (int)c).SequenceEqual(Enumerable.Range(0, m.Codes.Length)) || m.Codes.Distinct().Count() != m.Codes.Length) shape.Add(m.Name);
        }
        Check(RogMouseModel.All.Length > 20 && wrong.Count == 0, $"ASUS fare: {RogMouseModel.All.Length} modelde renkler yerinde, kaydet komutu gönderilmiyor " + string.Join(", ", wrong));
        Check(shape.Count == 0 && !RogMouseModel.All.Any(m => m.Pid is 0x189E or 0x18CD) && !RogMouseModel.All.Any(m => AuraLight.Pids.Contains(m.Pid)), "ASUS fare: ışık sıraları tutarlı, belirsiz modeller listede yok " + string.Join(", ", shape));
        Check(RogMouseModel.IsChannel(new("x", 0xFF01, 1, 65, 65, 0)) && !RogMouseModel.IsChannel(new("x", 0xFF01, 1, 8, 8, 0)) && !RogMouseModel.IsChannel(new("x", 1, 2, 65, 65, 0)), "ASUS fare: komutlar yalnızca ayar kanalına gidiyor");

        var mice = RogMouseModel.All.Where(m => m.Dpi != null).ToList();
        var bad = mice.Where(m => !Settings(m)).Select(m => m.Name).ToList();
        Check(mice.Count == 18 && bad.Count == 0, $"ASUS fare: {mice.Count} modelde DPI ve yoklama hızı yazılıp geri okunuyor, kaydet komutu yok " + string.Join(", ", bad));
        var silent = new RogMouseSettings(mice[0], new SahteRapor { Answer = _ => [new byte[] { 0xFF, 0xAA }.Concat(new byte[62]).ToArray()] }, 64);
        var noise = new RogMouseSettings(mice[0], new SahteRapor { Answer = b => [b.Select(_ => (byte)0xEE).ToArray(), [.. b.Take(3), .. Enumerable.Repeat((byte)0xFF, 61)]] }, 64);
        Check(silent.Read().Count == 0 && noise.Read().Count == 0, "ASUS fare: reddeden ya da anlamsız cevap veren farenin ayarı gösterilmiyor");

        var some = RogMouseModel.All[0];
        bool threw = false;
        try { new RogMouseLight(new SahteRapor { Broken = true }, 64, some).Send(new Rgb[some.Codes.Length], full: true); } catch (IOException) { threw = true; }
        bool refused = LightModels.IsRefused(some.UsbId);
        LightModels.Forgive(some.UsbId);
        Check(threw && refused, "ASUS fare: komutu kabul etmeyen model bırakılıyor");
        var crate = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Armoury Crate" };
        Check(RogMouseModel.All.All(m => VendorSoftware.ConflictFor("ASUS", m.Name, crate) != null), "ASUS fare: Armoury Crate açıkken fareye yazılmıyor");
    }
}
