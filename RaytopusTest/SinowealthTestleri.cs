using System.IO;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Native;

static class SinowealthTestleri
{
    sealed class Klavye(byte model, int answer = 520, int length = 520) : IFeaturePort
    {
        public readonly List<byte[]> Sent = new();
        public bool Refuses, Silent;
        public string Path => "sahte-sinowealth";
        public int Length => length;
        public bool Set(byte[] buf) { if (Refuses) return false; Sent.Add((byte[])buf.Clone()); return true; }
        public byte[]? Get(byte reportId)
        {
            if (Silent) return null;
            var r = new byte[answer];
            Sent[^1].AsSpan(0, 7).CopyTo(r);
            (r[8], r[13]) = (3, model);
            return r;
        }
        public void Dispose() { }
    }

    public static void Run(Action<bool, string> Check)
    {
        List<string> wrong = new(), shape = new();
        foreach (var m in SinowealthModel.All)
        {
            var kb = new Klavye(m.ModelIds[0]);
            var frame = Enumerable.Range(0, m.Codes.Length).Select(i => new Rgb((byte)(i + 1), (byte)(i + 90), (byte)(250 - i))).ToArray();
            var drv = new SinowealthLight(kb, m);
            drv.Begin();
            drv.Send(frame, full: true);
            drv.KeepAlive(frame);
            drv.Restore();
            if (kb.Sent.Count != 2 || kb.Sent.Any(s => s.Length != 520 || !s.AsSpan(0, 8).SequenceEqual(new byte[] { 6, 8, 0, 0, 1, 0, 0x7A, 1 })
                || m.Codes.Where((c, i) => new Rgb(s[8 + c * 3], s[9 + c * 3], s[10 + c * 3]) != frame[i]).Any() || s.AsSpan(8 + SinowealthModel.MaxLeds * 3).ContainsAnyExcept((byte)0))) wrong.Add(m.Name);
            var d = m.Describe("test");
            if (d.ColorCount != m.Codes.Length || m.Codes.Distinct().Count() != m.Codes.Length || m.LedNames.Distinct().Count() != m.Codes.Length || m.Codes.Any(c => c is < 0 or >= SinowealthModel.MaxLeds)) shape.Add(m.Name);
        }
        Check(SinowealthModel.All.Length == 6 && wrong.Count == 0, $"SinoWealth: {SinowealthModel.All.Length} modelde her tuşun rengi kendi yerinde, yalnızca geçici ışık komutu gidiyor " + string.Join(", ", wrong));
        Check(shape.Count == 0 && SinowealthModel.All.SelectMany(m => m.ModelIds).Distinct().Count() == 7, "SinoWealth: tuş yerleri ve model numaraları çakışmıyor " + string.Join(", ", shape));

        var f75 = new Klavye(0xCD, answer: 14);
        var other = new Klavye(0x41);
        Check(SinowealthLight.ReadModel(f75) == 0xCD && SinowealthModel.Find(0xCD)?.Name == "AULA F75" && SinowealthLight.ReadModel(other) == 0x41 && SinowealthModel.Find(0x41) == null
              && f75.Sent.Concat(other.Sent).All(s => s[0] == 6 && s[1] == 0x82), "SinoWealth: model klavyeden okunuyor, tanınmayan model tahmin edilmiyor");
        var small = new Klavye(0xCD, length: 65);
        Check(SinowealthLight.ReadModel(new Klavye(0xCD) { Silent = true }) == null && SinowealthLight.ReadModel(small) == null && small.Sent.Count == 0, "SinoWealth: cevap vermeyen ya da kanalı farklı klavye sürülmüyor");
        Check(SinowealthModel.IsChannel(new("x", 0xFF00, 1, 8, 0, 520)) && !SinowealthModel.IsChannel(new("x", 0xFF00, 1, 0, 0, 6)) && !SinowealthModel.IsChannel(new("x", 1, 6, 16, 0, 0)), "SinoWealth: komutlar yalnızca 520 baytlık kanala gidiyor");

        var model = SinowealthModel.All[0];
        bool threw = false;
        try { new SinowealthLight(new Klavye(0xCD) { Refuses = true }, model).Send(new Rgb[model.Codes.Length], full: true); } catch (IOException) { threw = true; }
        bool refused = LightModels.IsRefused(model.UsbId);
        LightModels.Forgive(model.UsbId);
        Check(threw && refused, "SinoWealth: komutu kabul etmeyen klavye bırakılıyor");
    }
}
