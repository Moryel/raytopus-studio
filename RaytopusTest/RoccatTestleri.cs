using System.IO;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Native;

static class RoccatTestleri
{
    sealed class Port(byte version) : IFeaturePort
    {
        public string Path => "sahte-roccat";
        public int Length => 64;
        public bool Broken;
        public readonly List<byte[]> Sent = new();
        public bool Set(byte[] buf) { if (Broken) return false; Sent.Add((byte[])buf.Clone()); return true; }
        public byte[]? Get(byte id) => id == 0x04 ? [id, 1, 0] : [id, 8, version, 0, 0, 0, 0, 0];
        public void Dispose() { }
        public List<byte[]> Take() { var l = Sent.ToList(); Sent.Clear(); return l; }
    }

    static Rgb[] Frame(int n) => Enumerable.Range(0, n).Select(i => new Rgb((byte)(i + 1), (byte)(255 - i), (byte)(i * 2 + 1))).ToArray();

    public static void Run(Action<bool, string> Check)
    {
        var wrong = new List<string>();
        foreach (var m in RoccatModel.All)
        {
            var port = new Port(0);
            var drv = new RoccatLight(port, m);
            var frame = Frame(m.LedNames.Length);
            drv.Begin();
            drv.Send(frame, full: true);
            var sent = port.Take();
            var data = sent[^1];
            int at = m.Head.Length;
            bool ok = sent.Count == (m.Always ? 1 : 2) && (m.Always || sent[0].Take(6).SequenceEqual(new byte[] { 0x0E, 6, 1, 1, 0, 0xFF }))
                && data.Take(at).SequenceEqual(m.Head) && at + frame.Length * m.Stride <= m.Length && (at < 2 || m.Head[1] == m.Length)
                && frame.Select((c, i) => data[at + i * m.Stride] == c.R && data[at + i * m.Stride + 1] == c.G && data[at + i * m.Stride + 2] == c.B).All(x => x);
            drv.Restore();
            var end = port.Take();
            ok &= m.Always ? end.Count == 0 : end.Count == 1 && end[0][3] == 0;
            if (!ok || sent.Concat(end).Any(b => b[0] is 0x06 or 0x02)) wrong.Add(m.Name);
        }
        Check(RoccatModel.All.Length == 8 && wrong.Count == 0, $"Roccat: {RoccatModel.All.Length} fare ve mousepad'de renkler yerinde, profile yazılmıyor " + string.Join(", ", wrong));

        wrong.Clear();
        foreach (var m in RoccatModel.Keyboards)
            foreach (bool big in new[] { false, true })
            {
                var control = new Port((byte)(big ? 116 : 110));
                var lights = new SahteRapor();
                var drv = new RoccatKeyboardLight(control, lights, m, RoccatKeyboardLight.IsBigEndian(control, m));
                var frame = Frame(m.Codes.Length);
                drv.Begin();
                drv.Send(frame, full: true);
                var on = control.Take();
                var p = lights.Take();
                int head = m.Length > 255 ? 4 : 3;
                var flat = m.Old ? p.SelectMany(b => b).Skip(head).ToArray() : p.SelectMany(b => b.Skip(head)).ToArray();
                bool ok = p.Count == (m.Length + 63) / 64 && p[0][0] == 0xA1 && p[0][1] == 1 && (head == 3 ? p[0][2] == m.Length : (big ? p[0][2] << 8 | p[0][3] : p[0][3] << 8 | p[0][2]) == m.Length)
                    && (m.Old || p.Select((b, i) => b[0] == 0xA1 && b[1] == i + 1).All(x => x));
                for (int i = 0; i < frame.Length; i++)
                {
                    int at = m.Codes[i] / m.Column * 3 * m.Column + m.Codes[i] % m.Column;
                    ok &= flat[at] == frame[i].R && flat[at + m.Column] == frame[i].G && flat[at + 2 * m.Column] == frame[i].B;
                }
                drv.Restore();
                var off = control.Take();
                ok &= on.Count == 1 && off.Count == 1 && on[0][0] == off[0][0] && on[0][0] is 0x15 or 0x0E && on[0].Sum(b => b) == off[0].Sum(b => b) + 1;
                if (!ok || m.Codes.Distinct().Count() != m.Codes.Length || m.LedNames.Distinct().Count() != m.LedNames.Length) wrong.Add(m.Name);
            }
        Check(RoccatModel.Keyboards.Length == 12 && wrong.Count == 0, $"Roccat: {RoccatModel.Keyboards.Length} klavyede renkler doğru tuşa gidiyor, çıkışta kendi ışığına dönüyor " + string.Join(", ", wrong));

        var old = RoccatKeyboardModel.Find(0x1E7D, 0x307A)!;
        Check(old.IsControl(1, new("x", 0x0B, 0, 0, 0, 64)) && old.IsLights(3, new("x", 1, 0, 65, 65, 0)) && !old.IsLights(1, new("x", 1, 6, 9, 2, 0)) && !old.IsControl(0, new("x", 1, 6, 9, 2, 0)), "Roccat: komutlar yalnızca kendi kanalına gidiyor");
        bool threw = false;
        var kone = RoccatModel.Find(0x1E7D, 0x2C88)!;
        try { new RoccatLight(new Port(0) { Broken = true }, kone).Send(new Rgb[2], full: true); } catch (IOException) { threw = true; }
        bool refused = LightModels.IsRefused(kone.UsbId);
        LightModels.Forgive(kone.UsbId);
        Check(threw && refused, "Roccat: komutu kabul etmeyen model bırakılıyor");
        var swarm = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Roccat Swarm" };
        Check(VendorSoftware.ConflictFor("Roccat", kone.Name, swarm) != null && VendorSoftware.ConflictFor("Turtle Beach", "Turtle Beach Magma", swarm) != null, "Roccat: Swarm açıkken yazılmıyor");
    }
}
