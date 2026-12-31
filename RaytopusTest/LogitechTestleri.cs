using System.IO;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Native;
using RaytopusStudio.Core.Peripherals;

// kabloyla bağlı ışıklı Logitech; özellik sıraları gerçekte modelden modele değişiyor
sealed class SahteLogitech
{
    readonly Queue<byte[]> _in = new();
    public readonly Dictionary<ushort, byte> Features = new();
    public byte[] Zones = [2, 1];
    public byte[] Keys = [];
    public ushort Types;
    public bool Refuses, Silent;
    public readonly List<(ushort Feature, byte Function, byte[] Args)> Asked = new();

    sealed class Port(SahteLogitech d) : IReportPort
    {
        public void Write(ReadOnlySpan<byte> data, int reportLength) => d.Got(data.ToArray());
        public byte[]? Read(int reportLength, int timeoutMs) { if (d._in.TryDequeue(out var r)) return r; Thread.Sleep(1); return null; }
        public void Drain(int max = 64) => d._in.Clear();
        public void Dispose() { }
    }

    public LogitechHidpp Link(bool wide = true) => new(new Port(this), null, "sahte", wide ? new Port(this) : null, 0x0B);

    void Got(byte[] q)
    {
        ushort feature = q[2] == 0 ? (ushort)0 : Features.FirstOrDefault(f => f.Value == q[2]).Key;
        byte fn = (byte)(q[3] >> 4);
        var a = q[4..];
        Asked.Add((feature, fn, a));
        if (Silent) return;
        var r = new byte[20];
        (r[0], r[1], r[2], r[3]) = (0x11, 0xFF, q[2], q[3]);
        bool write = (feature, fn) is (0x8070, 3 or 8) or (0x8071, 1 or 5) or (0x8080, 3 or 5) or (0x8081, 1 or 5 or 6 or 7);
        if (Refuses && write) { (r[2], r[3], r[4], r[5]) = (0xFF, q[2], q[3], 2); _in.Enqueue(r); return; }
        var o = r.AsSpan(4);
        switch (feature, fn)
        {
            case (0, 0): o[0] = Features.GetValueOrDefault((ushort)(a[0] << 8 | a[1])); break;
            case (0, 1): (o[0], o[2]) = (4, a[2]); break;
            case (0x8070, 0): o[0] = (byte)Zones.Length; break;
            case (0x8070, 1): (o[0], o[2], o[3]) = (a[0], Zones[a[0]], 3); break;
            case (0x8070, 2): (o[0], o[1], o[3]) = (a[0], a[1], new byte[] { 0, 3, 1 }[a[1]]); break;
            case (0x8071, 0) when a[0] == 0xFF: o[2] = (byte)Zones.Length; break;
            case (0x8071, 0) when a[1] == 0xFF: (o[0], o[3], o[4]) = (a[0], Zones[a[0]], 2); break;
            case (0x8071, 0): (o[0], o[1], o[3]) = (a[0], a[1], a[1]); break;
            case (0x8080, 0): (o[0], o[1]) = ((byte)(Types >> 8), (byte)Types); break;
            case (0x8081, 0): foreach (int k in Keys) if (k / 112 == a[1]) o[2 + k % 112 / 8] |= (byte)(1 << k % 112 % 8); break;
        }
        _in.Enqueue(r);
    }

    public List<(ushort Feature, byte Function, byte[] Args)> Take() { var l = Asked.ToList(); Asked.Clear(); return l; }

    // o modele en çok benzeyen örnek
    public static SahteLogitech For(LogitechModel m)
    {
        var d = new SahteLogitech();
        if (m.Board.Length > 0) { d.Features[0x8080] = 0x0C; d.Features[0x8070] = 0x0D; d.Types = 0x57; }
        else if (m.Pid is 0xC092 or 0xC09D) { d.Features[0x8071] = 0x0E; d.Features[0x8081] = 0x12; d.Keys = [1, 2, 3]; }
        else if (m.Pid == 0xC095) { d.Features[0x8071] = 0x0E; d.Features[0x8081] = 0x12; d.Keys = [1, 2, 3, 4, 5, 6, 7, 8]; }
        else if (m.Type == DeviceType.Keyboard && m.Pid != 0xC336)
        {
            (d.Features[0x8071], d.Features[0x8081]) = (0x0F, 0x10);
            bool small = m.Name.Contains("TKL");
            d.Keys = Enumerable.Range(1, 98).Where(k => !small || k is < 80 or > 96).Concat(Enumerable.Range(0x68, 8)).Concat([0x99, 0x9B, 0x9C, 0x9D, 0x9E, 0xD2]).Select(k => (byte)k).ToArray();
        }
        else { d.Features[0x8070] = 0x07; if (m.Pid == 0xC336) d.Zones = [6, 7, 8, 9, 10]; }
        return d;
    }

    // renkler hangi ışığa gitti
    public Dictionary<int, Rgb> Painted(IEnumerable<(ushort Feature, byte Function, byte[] Args)> sent)
    {
        var to = new Dictionary<int, Rgb>();
        Rgb At(byte[] a, int i) => new(a[i], a[i + 1], a[i + 2]);
        foreach (var (feature, fn, a) in sent)
            switch (feature, fn)
            {
                case (0x8070, 3) or (0x8071, 1): to[a[0] << 8 | a[1]] = At(a, 2); break;
                case (0x8080, 3): for (int i = 0; i < a[3]; i++) to[a[1] << 8 | a[4 + i * 4]] = At(a, 5 + i * 4); break;
                case (0x8081, 1): for (int i = 0; i < 16 && a[i] != 0xFF; i += 4) to[a[i]] = At(a, i + 1); break;
                case (0x8081, 6): for (int i = 3; i < 16 && a[i] != 0xFF; i++) to[a[i]] = At(a, 0); break;
            }
        return to;
    }
}

static class LogitechTestleri
{
    static Rgb[] Frame(int leds) => Enumerable.Range(0, leds).Select(i => new Rgb((byte)(i + 1), (byte)(i + 60), i % 2 == 0 ? (byte)7 : (byte)200)).ToArray();

    public static void Run(Action<bool, string> Check)
    {
        List<string> wrong = new(), stored = new(), shape = new(), kept = new();
        foreach (var m in LogitechModel.All)
        {
            var d = SahteLogitech.For(m);
            var lights = LogitechLights.Read(d.Link(), m);
            if (lights == null) { wrong.Add(m.Name + " (okunamadı)"); continue; }
            if (d.Take().Any(a => (a.Feature, a.Function) is (0x8070, 3 or 8) or (0x8071, 1 or 5) or (0x8080, 3 or 5) or (0x8081, not 0))) stored.Add(m.Name + " (okurken yazdı)");
            var f = Frame(lights.Codes.Length);
            using var drv = new LogitechLight(m, lights, d.Link());
            drv.Begin();
            var start = d.Take();
            drv.Send(f, full: true);
            var sent = d.Take();
            var to = d.Painted(sent);
            if (to.Count != f.Length || lights.Codes.Where((c, i) => !to.TryGetValue(c, out var got) || got != f[i]).Any()) wrong.Add(m.Name);
            if (lights.Kind != LogitechLightKind.Zones && sent[^1].Function != (lights.Kind == LogitechLightKind.Types ? 5 : 7)) wrong.Add(m.Name + " (bitiş)");
            drv.Send(Enumerable.Repeat(new Rgb(5, 6, 7), f.Length).ToArray(), full: false);
            var one = d.Painted(d.Asked);
            if (one.Count != f.Length || one.Values.Any(c => c != new Rgb(5, 6, 7))) wrong.Add(m.Name + " (tek renk)");
            drv.Restore();
            var end = d.Take();
            foreach (var (feature, fn, a) in start.Concat(sent).Concat(end))
                if ((feature, fn) is (0x8070, 3) or (0x8071, 1) && a[12] != 0 || feature is 0x8100 or 0x8101 || (feature, fn) is (0x8071, 3 or 7)) stored.Add(m.Name);
            if (lights.Kind != LogitechLightKind.Types && !(end[^1].Args[lights.New ? 1 : 0] == 0 && start[0].Args[0] == 1)) kept.Add(m.Name);
            var r = m.Describe("test", lights);
            if (r.ColorCount != f.Length || r.LedNames.Distinct().Count() != f.Length || r.Zones.Sum(z => z.LedCount) != f.Length) shape.Add(m.Name);
        }
        string Bad(List<string> l) => l.Count > 0 ? " · " + string.Join(", ", l) : "";
        Check(LogitechModel.All.Length == 43 && wrong.Count == 0, $"Logitech: {LogitechModel.All.Length} modelde her LED'in rengi kendi yerinde" + Bad(wrong));
        Check(stored.Count == 0, "Logitech: renkler geçici yazılıyor, profil kipine dokunulmuyor, okurken yazılmıyor" + Bad(stored));
        Check(kept.Count == 0, "Logitech: bırakılan ürün kendi ışığına dönüyor" + Bad(kept));
        Check(shape.Count == 0, "Logitech: LED adları ve bölgeleri tutarlı" + Bad(shape));

        LogitechModel By(ushort pid) => LogitechModel.Find(pid)!;
        LogitechLights Of(ushort pid) => LogitechLights.Read(SahteLogitech.For(By(pid)).Link(), By(pid))!;
        string Code(ushort pid, string led) { var l = Of(pid); int i = Array.IndexOf(l.LedNames, led); return i < 0 ? "yok" : l.Codes[i].ToString("X"); }
        Check(Code(0xC33F, "Key: W") == "17" && Code(0xC33F, "Key: Left Control") == "68" && Code(0xC33F, "Logo") == "D2" && Code(0xC33F, "Key: Media Mute") == "9C", "Logitech: G815'in tuş numaraları");
        Check(Code(0xC331, "Key: W") == "11A" && Code(0xC331, "Logo") == "1001" && Code(0xC335, "Key: G5") == "405" && Code(0xC339, "Key: Number Pad 5") == "yok", "Logitech: G810, G910 ve G Pro'nun tuş numaraları");
        Check(Of(0xC08B).LedNames.SequenceEqual(new[] { "Logo", "Primary" }) && Of(0xC092).LedNames.Length == 3, "Logitech: bölgelerin sayısı ve adı farenin kendisinden");

        var g815 = SahteLogitech.For(By(0xC33F));
        var keys = LogitechLights.Read(g815.Link(), By(0xC33F))!;
        using (var drv = new LogitechLight(By(0xC33F), keys, g815.Link()))
        {
            drv.Begin();
            var f = Frame(keys.Codes.Length);
            drv.Send(f, full: true);
            g815.Take();
            var next = (Rgb[])f.Clone();
            next[3] = new Rgb(9, 9, 9);
            drv.Send(next, full: false);
            Check(g815.Painted(g815.Asked).Count == 1, "Logitech: klavyede yalnızca değişen tuş gönderiliyor");
        }

        bool Refused(bool silent)
        {
            var m = By(0xC08B);
            var d = SahteLogitech.For(m);
            var lights = LogitechLights.Read(d.Link(), m)!;
            (d.Refuses, d.Silent) = (!silent, silent);
            using var drv = new LogitechLight(m, lights, d.Link());
            bool threw = false;
            try { drv.Begin(); } catch (IOException) { threw = true; }
            bool left = LightModels.IsRefused(m.UsbId) && !OpenRgbEngine.IsOwnModel(m.UsbId);
            LightModels.Forgive(m.UsbId);
            return threw && left;
        }
        Check(Refused(silent: false) && Refused(silent: true), "Logitech: komutu kabul etmeyen ya da susan model OpenRGB'ye bırakılıyor");
        Check(LogitechLights.Read(new SahteLogitech().Link(), By(0xC08B)) == null, "Logitech: ışık komutu olmayan ürün sürülmeye çalışılmıyor");

        Check(LogitechModel.IsChannel(new("x", 0xFF00, 2, 20, 20, 0)) && LogitechModel.IsChannel(new("x", 0xFF43, 0x0202, 20, 20, 0)) && !LogitechModel.IsChannel(new("x", 0xFF00, 1, 7, 7, 0)) && !LogitechModel.IsChannel(new("x", 1, 2, 9, 0, 0))
              && LogitechModel.IsWide(new("x", 0xFF43, 0x0604, 64, 64, 0)), "Logitech: komutlar yalnızca HID++ kanalına gidiyor");
        Check(LogitechModel.Find(0xC548) == null && LogitechModel.Find(0xC539) == null, "Logitech: alıcılar ışıklı ürün sayılmıyor");

        UsbDeviceInfo U(string id) => new(id[..4], id[5..], "Logitech", "x", "USB\\x");
        EngineOff Off(params string[] ids) => OpenRgbEngine.OffFor(ids.Select(U), Array.Empty<InternalPart>(), new HashSet<string>());
        Check(Off("046D:C08B", "046D:C548") is var own && own.Covers("Logitech HID++ 2.0") && own.Covers("Logitech Lightspeed Receiver")
              && Off("046D:C08B", "046D:C539") is var mixed && mixed.Covers("Logitech HID++ 2.0") && !mixed.Covers("Logitech Lightspeed Receiver")
              && !Off("046D:C539").Covers("Logitech HID++ 2.0"), "Logitech: sürdüğümüz ürüne OpenRGB'nin genel algılayıcısı karışmıyor, alıcı ona kalıyor");
        Check(VendorSoftware.ConflictFor("Logitech", "G502", VendorSoftware.Running(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "lghub_agent" })) == "Logitech G HUB"
              && VendorSoftware.Running(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "lghub_updater" }).Count == 0, "Logitech: G HUB açıkken ürüne yazılmıyor, güncelleme hizmeti sayılmıyor");
    }
}
