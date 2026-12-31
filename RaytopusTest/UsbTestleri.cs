using System.IO;
using System.Text;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Native;
using RaytopusStudio.Core.Peripherals;

static class UsbTestleri
{
    public static async Task Run(Action<bool, string> Check)
    {
        Razer(Check);
        Aura(Check);
        Node(Check);
        KlavyeTestleri.Run(Check);
        await Gonderici(Check);
        await Katman(Check);
    }

    static void Razer(Action<bool, string> Check)
    {
        var m = RazerModel.Find(0x022A)!;
        var port = new SahteOzellik();
        var drv = new RazerLight(port, m);
        drv.Begin();
        var begin = port.Take();
        Check(begin.Count == 1 && begin[0][7] == 0x0F && begin[0][8] == 0x84, "Razer: açılışta sadece parlaklık okunuyor, parlaklık açıksa dokunulmuyor");
        // cihazın hafızasına (yer 0x01) hiç yazılmaz
        bool WritesMemory(List<byte[]> l) => l.Any(b => b[7] == 0x0F && b[8] == 0x04 && b[9] != 0x00);
        port.Brightness = port.Current = 0;
        port.BusyFor = 1;
        drv.Begin();
        begin = port.Take();
        Check(!WritesMemory(begin) && port is { Brightness: 0, Current: 0xFF } && drv.Notice == null, "Razer: parlaklık sıfırda kalmışsa geçici olarak açılıyor, kayıtlı ayar değişmiyor");
        port.Current = 120;
        drv.Begin();
        begin = port.Take();
        Check(begin.All(b => b[8] == 0x84) && port.Current == 120, "Razer: kayıtlı parlaklık 0 ama ışık açıksa dokunulmuyor");
        port.Current = 0;
        port.IgnoresTemporary = true;
        drv.Begin();
        begin = port.Take();
        Check(!WritesMemory(begin) && port.Brightness == 0 && drv.Notice?.Contains("parlaklığı 0") == true, "Razer: geçici komutu tanımayan cihazda hafızaya yazmak yerine kullanıcıya söyleniyor");
        port.Status = 5;
        drv.Begin();
        begin = port.Take();
        Check(begin.Count == 1 && drv.Notice == null, "Razer: parlaklığını söylemeyen cihaza parlaklık komutu gönderilmiyor");
        (port.Status, port.IgnoresTemporary, port.Brightness, port.Current) = (2, false, 200, 200);

        var frame = new Rgb[132];
        for (int i = 0; i < frame.Length; i++) frame[i] = new Rgb((byte)i, (byte)(255 - i), 7);
        drv.Send(frame, full: true);
        var sent = port.Take();
        bool rows = sent.Count == 7;
        for (int r = 0; rows && r < 6; r++)
        {
            var b = sent[r];
            rows &= b.Length == 91 && b[0] == 0 && b[2] == 0x3F && b[6] == 5 + 66 && b[7] == 0x0F && b[8] == 0x03
                    && b[11] == r && b[12] == 0 && b[13] == 21
                    && b[14] == (byte)(r * 22) && b[15] == (byte)(255 - r * 22) && b[16] == 7           // satırın ilk LED'i
                    && b[14 + 63] == (byte)(r * 22 + 21) && b[89] == RazerHid.Crc(b.AsSpan(1, 90));      // son LED ve sağlama
        }
        Check(rows, "Razer: klavye 6 satır halinde, doğru renk ve sağlamayla gidiyor");
        Check(sent.Count == 7 && sent[6][8] == 0x02 && sent[6][9] == 0 && sent[6][11] == 0x08, "Razer: kare, cihaza kaydetmeden gösteriliyor");

        frame[2 * 22 + 5] = new Rgb(1, 2, 3);
        drv.Send(frame, full: false);
        sent = port.Take();
        Check(sent.Count == 2 && sent[0][11] == 2 && sent[1][8] == 0x02, "Razer: sadece değişen satır gönderiliyor");
        drv.Send(frame[..50], full: true);
        Check(port.Take().Count == 0, "Razer: uzunluğu uymayan kare gönderilmiyor");

        port.FailNext = 1;
        drv.Send(frame, full: true);
        Check(port.Take().Count == 7, "Razer: tek seferlik ret aynı anda yeniden deneniyor");
        port.FailNext = 2;
        bool threw = false;
        try { drv.Send(frame, full: true); } catch (IOException) { threw = true; }
        Check(threw, "Razer: cihaz çıkarılmışsa hata bildiriliyor");
        drv.Dispose();
        Check(port.Disposed, "Razer: kanal kapatılıyor");

        // OpenRGB'dekiyle aynı olmalı, yoksa kayıtlı yerleşim ve profiller kaybolur
        var kb = m.Describe(@"\\?\hid#vid_1532&pid_022a&mi_02#8&2a2a2a2a&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");
        Check(kb.Key == "Razer Cynosa Chroma|USB 1532:022A:MI02" && kb.ColorCount == 132 && kb.LedNames[2 * 22 + 2] == "Key: Q" && kb.LedNames[0] == "",
            "Razer: klavyenin kimliği ve tuş sırası OpenRGB ile aynı");
        var ms = RazerModel.Find(0x0099)!.Describe(@"\\?\hid#vid_1532&pid_0099&mi_03&col01#9&1a2b&0&0000#{x}");
        Check(ms.Key == "Razer Basilisk V3|USB 1532:0099:MI03" && ms.ColorCount == 11 && ms.LedNames[0] == "Logo" && ms.LedNames[1] == "Scroll Wheel" && ms.LedNames[2] == "LED Strip LED 1",
            "Razer: farenin kimliği ve LED sırası OpenRGB ile aynı");
        RazerFamily(Check);
    }

    static void RazerFamily(Action<bool, string> Check)
    {
        var all = RazerModel.All;
        var bad = all.Where(m => m.Cells.Any(c => c >= m.Rows * m.Cols) || m.Zones.Sum(z => z.Leds) > m.Rows * m.Cols || m.Cols * 3 + 5 > 80
            || m.Ids.Length == 0 || m.Describe("test") is var d && (d.ColorCount != m.LedCount || d.LedNames.Length != m.LedCount || d.Zones.Sum(z => z.LedCount) != m.LedCount)).Select(m => m.Name).ToList();
        Check(all.Length > 100 && bad.Count == 0 && all.Select(m => m.Pid).Distinct().Count() == all.Length && all.Select(m => m.Name).Distinct().Count() == all.Length,
            $"Razer: {all.Length} modelin satırları tutarlı ve rapora sığıyor" + (bad.Count > 0 ? " · " + string.Join(", ", bad) : ""));

        // her LED kendi hücresinde, her komutta depo yeri 0
        var wrong = new List<string>();
        foreach (var m in all)
        {
            var port = new SahteOzellik();
            using var drv = new RazerLight(port, m);
            drv.Begin();
            port.Take();
            var frame = Enumerable.Range(0, m.LedCount).Select(i => new Rgb((byte)(i % 250 + 1), (byte)(i / 250 + 1), 9)).ToArray();
            drv.Send(frame, full: true);
            var sent = port.Take();
            var (cls, row, show, data) = m.Command switch { RazerCommand.Extended => (0x0F, 0x03, 0x02, 14), RazerCommand.Standard => (0x03, 0x0B, 0x0A, 13), _ => (0x03, 0x0C, 0x0A, 11) };
            bool ok = sent.Count == m.Rows + 1 && sent.All(b => b[7] == cls && b[89] == RazerHid.Crc(b.AsSpan(1, 90))) && sent[^1][8] == show;
            ok &= m.Command == RazerCommand.Extended ? sent[^1][9] == 0 : sent[^1][9] == 5 && sent[^1][10] == 0;
            for (int i = 0; ok && i < m.LedCount; i++)
            {
                int r = m.Cells[i] / m.Cols, at = data + m.Cells[i] % m.Cols * 3;
                ok = sent[r][8] == row && at + 2 < 89 && sent[r][at] == frame[i].R && sent[r][at + 1] == frame[i].G && sent[r][at + 2] == 9;
            }
            if (!ok) wrong.Add(m.Name);
        }
        Check(wrong.Count == 0, $"Razer: {all.Length} modelde her LED'in rengi kendi hücresine gidiyor, hiçbiri kalıcı hafızaya yazmıyor" + (wrong.Count > 0 ? " · " + string.Join(", ", wrong) : ""));

        var v4 = RazerModel.Find(0x028D)!;
        var gap = v4.Describe("test");
        Check(v4.LedCount == 176 && v4.Cells[156] == 161 && gap.LedNames[156] == "Underglow Wrist Rest LED 1" && !gap.LedNames.Any(n => n.StartsWith("Void")), "Razer: matrisin boş bölgesi LED sayılmıyor, ardındaki bölge kaymıyor");

        var two = all.First(m => m.Ids.Length == 2 && m.Command == RazerCommand.Extended && !m.Tried);
        byte Used(byte? only, byte status = 2)
        {
            var port = new SahteOzellik { OnlyId = only, Status = status };
            using var drv = new RazerLight(port, two);
            drv.Begin();
            port.Take();
            drv.Send(new Rgb[two.LedCount], full: true);
            return port.Take()[0][2];
        }
        Check(Used(two.Ids[0]) == two.Ids[0] && Used(two.Ids[1]) == two.Ids[1], "Razer: ürün hangi işlem kimliğine cevap veriyorsa o kullanılıyor");
        Check(Used(null, status: 4) == two.Ids[0] && !LightModels.IsRefused(two.UsbId), "Razer: cevap vermeyen (uyuyan) üründe ilki kullanılıyor, ürün bırakılmıyor");

        var other = new SahteOzellik { RefusesFrames = true };
        using (var drv = new RazerLight(other, two))
        {
            drv.Begin();
            bool threw = false;
            try { drv.Send(new Rgb[two.LedCount], full: true); } catch (IOException) { threw = true; }
            Check(threw && LightModels.IsRefused(two.UsbId) && !RaytopusStudio.Core.Discovery.OpenRgbEngine.IsOwnModel(two.UsbId) && !RaytopusStudio.Core.Discovery.OpenRgbEngine.IsOwnName(two.Name),
                "Razer: komutu tanımayan ürün bırakılıyor, OpenRGB'ye kalıyor");
        }
        LightModels.Forgive(two.UsbId);
        Check(RaytopusStudio.Core.Discovery.OpenRgbEngine.IsOwnModel(two.UsbId) && RaytopusStudio.Core.Discovery.OpenRgbEngine.IsOwnName(two.Name), "Razer: sürülen model OpenRGB'ye sorulmuyor");
        var tried = new SahteOzellik { RefusesFrames = true };
        var cynosa = RazerModel.Find(0x022A)!;
        using (var drv = new RazerLight(tried, cynosa)) { drv.Begin(); drv.Send(new Rgb[132], full: true); }
        Check(!LightModels.IsRefused(cynosa.UsbId), "Razer: gerçeğinde denenmiş model bir cevap yüzünden bırakılmıyor");

        // Chroma ızgarasında boşluk (5,7), Mini'nin 1'i (1,2)
        var grid = cynosa.Keys!;
        var lost = all.Where(m => m.Keys is { } k && m.Type == DeviceType.Keyboard && RaytopusStudio.Core.Razer.ChromaMap.Build(m.Describe("test")) is var map
            && Enumerable.Range(0, 132).Any(i => grid[i].StartsWith("Key: ") && Array.IndexOf(k, grid[i]) is >= 0 and var led && map?.Src[i] != led)).Select(m => m.Name).ToList();
        Check(lost.Count == 0 && RaytopusStudio.Core.Razer.ChromaMap.Build(cynosa.Describe("test"))!.Src.Select((s, i) => s == i).All(x => x),
            "Razer: Synapse açıkken her modelin tuşu ızgaradaki kendi yerinde, Cynosa'nınki değişmedi" + (lost.Count > 0 ? " · " + string.Join(", ", lost) : ""));
    }

    // B550-F gibi: 5 kart üstü LED (2'si 12V), 1 ARGB başlığı
    static IEnumerable<byte[]> AuraAnswer(byte[] q, byte argb = 1, byte total = 5, byte headers = 2)
    {
        var r = new byte[65];
        r[0] = 0xEC;
        switch (q[1])
        {
            case 0x82:
                r[1] = 0x02;
                Encoding.ASCII.GetBytes("AULA3-AR42-0207").CopyTo(r, 2);
                yield return new byte[65]; // araya giren alakasız rapor
                yield return r;
                break;
            case 0xB0:
                r[1] = 0x30;
                r[4 + 0x02] = argb;
                r[4 + 0x1B] = total;
                r[4 + 0x1D] = headers;
                yield return r;
                break;
        }
    }

    static void Aura(Action<bool, string> Check)
    {
        var port = new SahteRapor { Answer = q => AuraAnswer(q) };
        var cfg = AuraLight.ReadConfig(port);
        Check(cfg is { Firmware: "AULA3-AR42-0207", Onboard: 5, Headers: 2, OnboardEffect: 0, FirstArgbEffect: 1 } && cfg.ArgbMax.SequenceEqual(new[] { 120 }),
            "Aura: kart üstü LED ve ARGB başlığı sayısı denetleyiciden okunuyor, araya giren rapor atlanıyor");
        Check(port.Take().All(b => b[1] is 0x82 or 0xB0 or 0x31 or 0xB1), "Aura: yapılandırma okunurken hiçbir ayar değişmiyor");
        Check(AuraLight.ReadConfig(new SahteRapor()) == null && AuraLight.ReadConfig(new SahteRapor { Answer = q => AuraAnswer(q, argb: 200, total: 255) }) == null,
            "Aura: cevap yoksa ya da anlamsızsa sürülmüyor");
        Check(AuraLight.ReadConfig(new SahteRapor { Answer = q => AuraAnswer(q, argb: 3, total: 0, headers: 0) }) is { Onboard: 0, OnboardEffect: -1, FirstArgbEffect: 0, ArgbMax.Length: 3 },
            "Aura: kart üstü LED'i olmayan kart da tanınıyor");

        var d = AuraLight.Describe(@"\\?\hid#vid_0b05&pid_1939&mi_02#8&1&0&0000#{x}", cfg!, new Dictionary<string, int> { ["Addressable RGB Header 1"] = 8 }, "ASUS ROG STRIX B550-F GAMING");
        Check(d.Key == "ASUS ROG STRIX B550-F GAMING|USB 0B05:1939:MI02" && d.ColorCount == 13 && d.Zones[1] is { LedCount: 8, LedsMax: 120, IsResizable: true },
            "Aura: anakartın kimliği OpenRGB ile aynı, kayıtlı ARGB boyutu uygulanıyor");

        var drv = new AuraLight(port, cfg!, new[] { 45 });
        drv.Begin();
        var begin = port.Take();
        Check(begin.Count == 3 && begin[0][1] == 0x52 && begin[1][1] == 0x35 && begin[1][2] == 0 && begin[1][5] == 0xFF && begin[2][2] == 1, "Aura: iki kanal da doğrudan sürmeye alınıyor");
        var frame = new Rgb[50];
        for (int i = 0; i < 50; i++) frame[i] = new Rgb((byte)i, 100, 200);
        drv.Send(frame, full: true);
        var s = port.Take();
        Check(s.Count == 4 && s.All(b => b.Length == 65 && b[0] == 0xEC && b[1] == 0x40)
              && s[0][2] == 0x84 && s[0][4] == 5 && s[0][5] == 0 && s[0][5 + 12] == 4
              && s[1][2] == 0x00 && s[1][3] == 0 && s[1][4] == 20 && s[1][5] == 5
              && s[2][2] == 0x00 && s[2][3] == 20 && s[2][5] == 25
              && s[3][2] == 0x80 && s[3][3] == 40 && s[3][4] == 5 && s[3][5] == 45 && s[3][6] == 100 && s[3][7] == 200,
            "Aura: ARGB kanalı 20'şer LED'lik paketlerle gidiyor, sadece son pakette uygulanıyor");
        frame[2] = new Rgb(9, 9, 9);
        drv.Send(frame, full: false);
        s = port.Take();
        Check(s.Count == 1 && s[0][2] == 0x84, "Aura: sadece değişen kanal gönderiliyor");
        drv.KeepAlive(frame);
        s.AddRange(port.Take());
        s.AddRange(begin);
        Check(s.All(b => b[1] != 0x3F), "Aura: kalıcı belleğe yazan kaydetme komutu hiç gönderilmiyor");
        port.Broken = true;
        bool threw = false;
        try { drv.Send(frame, full: true); } catch (IOException) { threw = true; }
        Check(threw, "Aura: cihaz kaybolunca hata bildiriliyor");
    }

    static void Node(Action<bool, string> Check)
    {
        var m = LightingNodeModel.Find(0x0C1A)!;
        const string path = @"\\?\hid#vid_1b1c&pid_0c1a#7&1&0&0000#{x}";
        var d = m.Describe(path, null);
        Check(d.Key == "Corsair Lighting Node Core|USB 1B1C:0C1A" && d.ColorCount == 204, "Lighting Node: kimlik OpenRGB ile aynı; boyutu bilinmiyorsa 6 × QL fan varsayılıyor");
        Check(m.Describe(path, new Dictionary<string, int> { ["Corsair RGB Header 1"] = 34 }).ColorCount == 34
              && m.Describe(path, new Dictionary<string, int> { ["Corsair RGB Header 1"] = 9999 }).ColorCount == 204, "Lighting Node: kayıtlı boyut uygulanıyor, sınırı aşamıyor");

        var port = new SahteRapor { Answer = _ => new[] { new byte[16] } };
        var drv = new LightingNodeLight(port, new[] { 204 });
        drv.Begin();
        var s = port.Take();
        Check(s.Count == 1 && s[0].Length == 64 && s[0][0] == 0x38 && s[0][2] == 0x02, "Lighting Node: kanal yazılım kontrolüne alınıyor");

        var frame = new Rgb[204];
        for (int i = 0; i < 204; i++) frame[i] = new Rgb((byte)i, 50, 60);
        drv.Send(frame, full: true);
        s = port.Take();
        bool ok = s.Count == 16 && s[15][0] == 0x33 && s[15][1] == 0xFF;
        for (int k = 0; ok && k < 15; k++)
        {
            int o = k / 3 * 50, n = Math.Min(50, 204 - o), plane = k % 3;
            ok &= s[k][0] == 0x32 && s[k][1] == 0 && s[k][2] == (byte)o && s[k][3] == n && s[k][4] == plane
                  && s[k][5] == (plane == 0 ? (byte)o : plane == 1 ? 50 : 60) && s[k][5 + n - 1] == (plane == 0 ? (byte)(o + n - 1) : plane == 1 ? 50 : 60);
        }
        Check(ok, "Lighting Node: 204 LED, 50'şerlik parçalar ve renk düzlemleriyle gidiyor, sonda bir kez gösteriliyor");

        frame[120] = new Rgb(255, 50, 60);
        drv.Send(frame, full: false);
        s = port.Take();
        Check(s.Count == 2 && s[0][2] == 100 && s[0][4] == 0 && s[1][0] == 0x33, "Lighting Node: sadece değişen parçanın değişen rengi gönderiliyor");
        for (int i = 0; i < 4; i++) drv.KeepAlive(frame);
        s = port.Take();
        Check(s.Count == 3 + 16 && s[..3].All(b => b[0] == 0x33), "Lighting Node: durağan karede denetleyici uyanık tutuluyor, dörtte bir tüm kare yenileniyor");
        drv.Restore();
        s = port.Take();
        Check(s.Any(b => b[0] == 0x38 && b[2] == 0x01), "Lighting Node: çıkışta kendi efektine geri veriliyor");
    }

    static async Task Gonderici(Action<bool, string> Check)
    {
        // saniyede 200 kare verilir
        {
            var c = new SahteCihaz("hiz", 10);
            var w = new NativeWorker("hiz", c.Open, _ => { });
            w.Drive(30);
            Rgb[] last = null!;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; sw.ElapsedMilliseconds < 1500; i++)
            {
                w.Submit(last = Bekle.Solid(10, (byte)i, (byte)(i >> 8), 1));
                Thread.Sleep(3);
            }
            bool arrived = Bekle.Until(() => c.Shown is { } f && f.SequenceEqual(last), 300);
            int n = c.SendCount;
            Check(n is >= 38 and <= 49, $"Gönderici: hız sınırına uyuluyor (1,5 sn'de {n} kare, beklenen ~45)");
            Check(arrived, "Gönderici: son kare her zaman cihaza ulaşıyor");
            var gaps = c.Sends.Zip(c.Sends.Skip(1), (a, b) => b.Ms - a.Ms).Order().ToList();
            Check(gaps[gaps.Count / 2] is > 30 and < 37, $"Gönderici: kareler düzenli aralıklı (ortanca {gaps[gaps.Count / 2]:0.0} ms)");
            c.Clear();
            for (int i = 0; i < 30; i++) { w.Submit((Rgb[])last.Clone()); Thread.Sleep(4); }
            Check(c.Sends.Count == 0, "Gönderici: aynı renkler yeniden gönderilmiyor");
            w.Stop(ExitBehavior.Keep);
            Check(w.Join(1000) && !c.IsOpen, "Gönderici: durdurulunca kanal kapanıyor");
        }

        {
            var c = new SahteCihaz("yavas", 4) { MaxFps = 10 };
            var w = new NativeWorker("yavas", c.Open, _ => { });
            w.Drive(30);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; sw.ElapsedMilliseconds < 1000; i++) { w.Submit(Bekle.Solid(4, (byte)i, 0, 1)); Thread.Sleep(5); }
            Check(c.SendCount is >= 8 and <= 12, $"Gönderici: cihazın kendi hız sınırı aşılmıyor (1 sn'de {c.SendCount} kare, sınır 10)");
            w.Stop(ExitBehavior.Keep);
            w.Join(1000);
        }

        {
            var c = new SahteCihaz("uyanik", 4) { KeepAliveSeconds = .1 };
            var w = new NativeWorker("uyanik", c.Open, _ => { });
            w.Drive(30);
            w.Submit(Bekle.Solid(4, 1, 1, 1));
            await Task.Delay(650);
            Check(c.SendCount == 1 && c.KeepAlives is >= 4 and <= 7, $"Gönderici: değişmeyen karede cihaz uyanık tutuluyor ({c.KeepAlives} kez)");
            w.Stop(ExitBehavior.Keep);
        }

        {
            var c = new SahteCihaz("kopma", 4);
            var status = new List<string?>();
            var w = new NativeWorker("kopma", c.Open, s => { lock (status) status.Add(s); });
            w.Drive(30);
            w.Submit(Bekle.Solid(4, 1, 1, 1));
            Bekle.Until(() => c.SendCount == 1, 1000);
            c.Unplugged = true;
            w.Submit(Bekle.Solid(4, 2, 2, 2));
            Bekle.Until(() => { lock (status) return status.Count > 0; }, 2000);
            bool reported; lock (status) reported = status is [{ Length: > 0 }];
            Check(reported && !c.IsOpen, "Gönderici: cevap vermeyen cihaz bir kez bildiriliyor, kanalı bırakılıyor");
            c.Unplugged = false;
            w.Submit(Bekle.Solid(4, 3, 3, 3));
            bool back = Bekle.Until(() => { lock (status) return status.Count == 2 && status[1] == null; }, 4000);
            Check(back && c.Shown![0].R == 3 && c.Sends[^1].Full && c.Opens == 2, "Gönderici: cihaz geri gelince kendiliğinden açılıyor ve tüm kare baştan yazılıyor");
            Check(c.Overlaps == 0, "Gönderici: aynı cihaz iki kez birden açılmıyor");
            w.Stop(ExitBehavior.Keep);
            var D = NativeWorker.RetryDelayMs;
            Check(D(1) == 200 && D(2) == 400 && D(6) == 5000 && D(1000) == 5000, "Gönderici: yeniden deneme aralığı artıyor, 5 sn'yi geçmiyor");
        }

        // tek seferlik aksama sessiz kalır
        {
            var c = new SahteCihaz("aksama", 4);
            int reports = 0, fail = 1;
            var w = new NativeWorker("aksama", () => Interlocked.Decrement(ref fail) >= 0 ? throw new IOException("bir kez") : c.Open(), _ => Interlocked.Increment(ref reports));
            w.Drive(30);
            w.Submit(Bekle.Solid(4, 5, 5, 5));
            Check(Bekle.Until(() => c.SendCount == 1, 1500) && reports == 0, "Gönderici: tek seferlik aksama kullanıcıya yansımadan toparlanıyor");
            w.Stop(ExitBehavior.Keep);
        }

        {
            SahteCihaz slow = new("takilan", 4) { SendMs = 700 }, fast = new("saglam", 4);
            NativeWorker a = new("takilan", slow.Open, _ => { }), b = new("saglam", fast.Open, _ => { });
            a.Drive(30); b.Drive(30);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double worst = 0;
            for (int i = 0; i < 120; i++)
            {
                double t0 = sw.Elapsed.TotalMilliseconds;
                a.Submit(Bekle.Solid(4, (byte)i, 0, 0));
                b.Submit(Bekle.Solid(4, (byte)i, 0, 0));
                worst = Math.Max(worst, sw.Elapsed.TotalMilliseconds - t0);
                Thread.Sleep(8);
            }
            Check(fast.SendCount >= 25 && slow.SendCount <= 3, $"Gönderici: takılan cihaz ötekini yavaşlatmıyor (sağlam {fast.SendCount}, takılan {slow.SendCount} kare)");
            Check(worst < 20, $"Gönderici: kare vermek ışık döngüsünü bekletmiyor (en uzun {worst:0.00} ms)");
            a.Stop(ExitBehavior.Keep); b.Stop(ExitBehavior.Keep);
        }

        {
            var c = new SahteCihaz("birak", 4);
            var w = new NativeWorker("birak", c.Open, _ => { });
            w.Drive(30);
            w.Submit(Bekle.Solid(4, 9, 9, 9));
            Bekle.Until(() => c.SendCount == 1, 1000);
            w.Idle(restore: true);
            Check(Bekle.Until(() => !c.IsOpen, 1000) && c.Restores == 1, "Gönderici: kullanıcı kapatınca cihaz kendi moduna dönüyor");
            w.Submit(Bekle.Solid(4, 8, 8, 8));
            await Task.Delay(100);
            Check(!c.IsOpen && c.SendCount == 1, "Gönderici: bırakılmış cihaza yazılmıyor");
            w.Drive(30);
            w.Submit(Bekle.Solid(4, 7, 7, 7));
            Check(Bekle.Until(() => c.Shown![0].R == 7, 1000), "Gönderici: yeniden sürülmeye başlanıyor");
            var black = new Rgb[4];
            Check(w.Flush(black, 500) && c.Shown![0].R == 0, "Gönderici: karartma, uyku öncesi cihaza ulaşana kadar bekleniyor");
            Check(w.Flush(new Rgb[4], 500), "Gönderici: zaten karanlıksa karartma boşuna beklemiyor");
            w.Submit(Bekle.Solid(4, 6, 6, 6));
            Bekle.Until(() => c.Shown![0].R == 6, 1000);
            w.Stop(ExitBehavior.Off);
            Check(w.Join(1000) && c.Shown![0].R == 0 && !c.IsOpen, "Gönderici: çıkışta 'kapat' seçiliyse ışık sönüyor");

            var c2 = new SahteCihaz("birak2", 4);
            var w2 = new NativeWorker("birak2", c2.Open, _ => { });
            w2.Drive(30);
            w2.Submit(Bekle.Solid(4, 9, 9, 9));
            Bekle.Until(() => c2.SendCount == 1, 1000);
            w2.Stop(ExitBehavior.Restore);
            Check(w2.Join(1000) && c2.Restores == 1, "Gönderici: çıkışta 'geri yükle' seçiliyse cihaz kendi moduna dönüyor");
        }
    }

    static async Task Katman(Action<bool, string> Check)
    {
        SahteCihaz mouse = new(@"\\?\hid#vid_1532&pid_0099&mi_03#9&1&0&0000#{x}", 11), node = new(@"\\?\hid#vid_1b1c&pid_0c1a#7&1&0&0000#{x}", 34);
        var faults = new List<(string, string?)>();
        using var back = new NativeBackend();
        back.FaultChanged += (d, why) => { lock (faults) faults.Add((d.Name, why)); };
        var sizes = new Dictionary<string, int>();
        IReadOnlyDictionary<string, int>? Sizes(RgbDevice d) => d.Vendor == "Corsair" ? sizes : null;
        NativeCandidate[] both = { mouse.Candidate("Fare"), node.Candidate("Node", "Corsair", DeviceType.LedStrip) };

        Check(back.Apply(both, Sizes) && back.Devices.Count == 2 && mouse.Opens == 0, "Katman: cihazlar listeleniyor, sürülmeyen cihazın kanalı açılmıyor");
        var first = back.Devices.ToList();
        Check(!back.Apply(both.Reverse().ToArray(), Sizes) && back.Devices.All(first.Contains), "Katman: aynı cihazların yeniden taranması hiçbir şeyi değiştirmiyor");

        var live = new ControlDecision(ControlKind.Live, "", "", 30, 0);
        back.SetTargets(back.Devices.Select(d => (d, live)));
        RgbDevice m = back.Devices.First(d => d.Name == "Fare"), n = back.Devices.First(d => d.Name == "Node");
        back.Submit(m, Bekle.Solid(11, 1, 2, 3));
        back.Submit(n, Bekle.Solid(34, 1, 2, 3));
        back.Submit(n, Bekle.Solid(5, 9, 9, 9)); // eski boyutta kalmış kare
        Check(Bekle.Until(() => mouse.SendCount == 1 && node.SendCount == 1, 1000) && node.Shown!.Length == 34, "Katman: her kare kendi cihazına gidiyor, boyutu uymayan kare atılıyor");

        sizes["Kanal"] = 68;
        Check(back.ApplySizes(Sizes) && back.Devices.First(d => d.Name == "Node") is { ColorCount: 68 } n2 && back.Devices.Contains(m), "Katman: LED sayısı değişince sadece o cihaz yenileniyor");
        n = back.Devices.First(d => d.Name == "Node");
        back.SetTargets(back.Devices.Select(d => (d, live)));
        back.Submit(n, Bekle.Solid(68, 4, 4, 4));
        Check(Bekle.Until(() => node.Shown is { Length: 68 }, 2000) && node.Overlaps == 0, "Katman: yeni boyutla sürülüyor, eski kanal kapanmadan yenisi açılmıyor");

        var chroma = live with { Via = ControlDecision.ViaChroma };
        back.SetTargets(new[] { (m, chroma), (n, live) });
        int before = mouse.SendCount;
        back.Submit(m, Bekle.Solid(11, 7, 7, 7));
        await Task.Delay(120);
        Check(mouse.SendCount == before && !mouse.IsOpen && mouse.Restores == 0, "Katman: üretici programı devreye girince cihaza doğrudan yazılmıyor");
        back.SetTargets(new[] { (m, live), (n, live) });

        back.Submit(m, Bekle.Solid(11, 7, 7, 7));
        Bekle.Until(() => mouse.Shown![0].R == 7, 1000);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        back.Blackout();
        Check(mouse.Shown![0].R == 0 && node.Shown![0].R == 0 && sw.ElapsedMilliseconds < 400, $"Katman: karartma tüm cihazlara ulaşıyor ({sw.ElapsedMilliseconds} ms)");

        back.Reopen();
        back.Submit(m, Bekle.Solid(11, 8, 8, 8));
        int opens = mouse.Opens;
        Check(Bekle.Until(() => mouse.Shown![0].R == 8, 1000) && mouse.Overlaps == 0, "Katman: uykudan sonra kanallar baştan açılıyor");

        mouse.Unplugged = true;
        back.Submit(m, Bekle.Solid(11, 1, 1, 1));
        Check(Bekle.Until(() => { lock (faults) return faults.Any(f => f.Item1 == "Fare" && f.Item2 != null); }, 2000), "Katman: arıza hangi cihazda olduğuyla bildiriliyor");
        Check(back.Apply(new[] { both[1] }, Sizes) && back.Devices.Count == 1, "Katman: çıkarılan cihaz listeden düşüyor");
        mouse.Unplugged = false;
        Check(back.Apply(both, Sizes) && back.Devices.First(d => d.Name == "Fare").Key == m.Key, "Katman: geri takılan cihaz aynı kimlikle dönüyor");

        SahteCihaz a = new(@"\\?\hid#vid_1532&pid_0c04&mi_00#9&a&0&0000#{x}", 19), b = new(@"\\?\hid#vid_1532&pid_0c04&mi_00#9&b&0&0000#{x}", 19);
        using var twins = new NativeBackend();
        twins.Apply(new[] { a.Candidate("Pad"), b.Candidate("Pad") }, null);
        Check(twins.Devices.Select(d => d.Key).Distinct().Count() == 2, "Katman: aynı modelden iki cihazın kimliği karışmıyor");

        sw.Restart();
        back.SetTargets(back.Devices.Select(d => (d, live)));
        node.SendMs = 5000;
        back.Submit(back.Devices.First(d => d.Name == "Node"), Bekle.Solid(68, 1, 0, 0));
        await Task.Delay(100);
        sw.Restart();
        back.Shutdown(ExitBehavior.Off, 800);
        Check(sw.ElapsedMilliseconds < 1200, $"Katman: takılmış cihaz çıkışı geciktirmiyor ({sw.ElapsedMilliseconds} ms)");

        const string p1 = @"\\?\hid#vid_1532&pid_0099&mi_03&col01#9&1a2b&0&0000#{x}", p2 = @"\\?\hid#vid_1532&pid_0099&mi_03&col02#9&1a2b&0&0001#{x}", p3 = @"\\?\hid#vid_1532&pid_0099&mi_03&col01#9&ffff&0&0000#{x}";
        Check(NativeScanner.PhysicalId(p1) == NativeScanner.PhysicalId(p2) && NativeScanner.PhysicalId(p1) != NativeScanner.PhysicalId(p3), "Tarayıcı: aynı cihazın alt arayüzleri tek cihaz, başka porttaki ayrı cihaz sayılıyor");
    }
}
