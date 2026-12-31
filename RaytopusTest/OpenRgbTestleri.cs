using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Icue;
using RaytopusStudio.Core.Input;
using RaytopusStudio.Core.Kraken;
using RaytopusStudio.Core.Lamps;
using RaytopusStudio.Core.Lighting;
using RaytopusStudio.Core.Peripherals;
using RaytopusStudio.Core.Razer;
using static Yardimci;
static class OpenRgbTestleri
{
    public static async Task Run(Action<bool, string> Check)
    {
        await Task.CompletedTask;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = new List<(uint Dev, uint Id, byte[] Data)>();
        NetworkStream? serverStream = null;

        _ = Task.Run(() =>
        {
            var tcp = listener.AcceptTcpClient();
            var s = tcp.GetStream();
            serverStream = s;
            var h = new byte[16];
            try
            {
                while (true)
                {
                    s.ReadExactly(h);
                    uint dev = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(4));
                    uint id = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(8));
                    uint len = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(12));
                    var d = new byte[len];
                    if (len > 0) s.ReadExactly(d);
                    lock (received) received.Add((dev, id, d));
                    switch (id)
                    {
                        case 40: Reply(s, 0, 40, BitConverter.GetBytes(4u)); break;
                        case 0: Reply(s, 0, 0, BitConverter.GetBytes((uint)Controllers.Length)); break;
                        case 1: Reply(s, dev, 1, Controllers[dev]); break;
                    }
                }
            }
            catch { }
        });

        var client = new OpenRgbClient();
        int listEvents = 0;
        client.DeviceListUpdated += () => Interlocked.Increment(ref listEvents);
        await client.ConnectAsync("127.0.0.1", port, "Test", TimeSpan.FromSeconds(2));
        Check(client.ProtocolVersion == 3, $"protokol pazarlığı: sunucu v4, istemci v3 → v{client.ProtocolVersion}");
        var devs = await client.GetDevicesAsync();
        Check(devs.Count == 2, "2 cihaz okundu");
        var mouse = devs[0];
        var ram = devs[1];
        Check(mouse.Name == "Fake Razer Mouse" && mouse.Vendor == "Razer" && mouse.Type == DeviceType.Mouse, "cihaz adı / üretici / tip");
        Check(mouse.Modes.Count == 2 && mouse.Modes[0].IsDirect && mouse.Modes[1].HasModeColor, "modlar ve bayraklar");
        Check(mouse.Zones[0].MatrixWidth == 3 && mouse.Zones[0].MatrixHeight == 2 && mouse.ColorCount == 5, "matris bölgesi 3x2, 5 LED");
        Check(mouse.UsbId == "1532:0099" && !mouse.IsSlowBus, $"USB kimliği konumdan çıkarıldı ({mouse.UsbId})");
        Check(ram.IsSlowBus && ram.ColorCount == 10, "RAM SMBus olarak tanındı");

        var none = new HashSet<string>();
        var dm = DeviceRules.Decide(mouse, ControlOverride.Auto, false, none);
        var dr = DeviceRules.Decide(ram, ControlOverride.Auto, false, none);
        Check(dm.Kind == ControlKind.Live && dm.Fps == 30 && dm.ModeIndex == 0, $"mouse → {dm.Label}");
        Check(dr.Kind == ControlKind.Static && dr.ModeIndex == 0 && dr.MinIntervalSeconds == 2, $"RAM (Direct yok) → {dr.Label}");
        var synapse = new HashSet<string> { "Razer Synapse" };
        Check(DeviceRules.Decide(mouse, ControlOverride.Auto, false, synapse).Kind == ControlKind.Paused, "Synapse açıkken Razer mouse → duraklatıldı");
        Check(DeviceRules.Decide(mouse, ControlOverride.Auto, true, synapse).Kind == ControlKind.Live, "çakışma yoksayılınca → canlı");
        Check(DeviceRules.Decide(ram, ControlOverride.Live, false, none).Kind == ControlKind.Static, "RAM'e canlı zorlansa bile → sabit (titreme koruması)");
        Check(DeviceRules.Decide(mouse, ControlOverride.Off, false, none).Kind == ControlKind.Off, "kapalı");

        // 60 farklı kare, RAM'e hep aynı renk
        lock (received) received.Clear();
        var router = new DeviceRouter(client);
        router.SetTargets(new[] { (mouse, dm), (ram, dr) });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int f = 0; f < 60; f++)
        {
            router.Submit(0, Enumerable.Repeat(new Rgb((byte)(f * 4), 0, 0), 5).ToArray());
            router.Submit(1, Enumerable.Repeat(new Rgb(0, 200, 0), 10).ToArray());
            Thread.Sleep(16);
        }
        double seconds = sw.Elapsed.TotalSeconds;
        Thread.Sleep(300);
        List<(uint Dev, uint Id, byte[] Data)> got;
        lock (received) got = received.ToList();
        int mouseLeds = got.Count(p => p.Dev == 0 && p.Id == 1050), mouseModes = got.Count(p => p.Dev == 0 && p.Id == 1101);
        int ramLeds = got.Count(p => p.Dev == 1 && p.Id == 1050), ramModes = got.Count(p => p.Dev == 1 && p.Id == 1101);
        Console.WriteLine($"  mouse: {mouseModes} mod + {mouseLeds} LED paketi | RAM: {ramModes} mod + {ramLeds} LED paketi");
        Check(mouseModes == 1, "mouse: Direct modu sadece bir kez etkinleştirildi");
        double rate = mouseLeds / seconds;
        Check(rate <= 31.5 && mouseLeds >= 10, $"mouse: 30 FPS sınırı uygulandı (60 kare verildi, {seconds:0.00} sn'de {mouseLeds} gönderildi = {rate:0.0} FPS)");
        Check(ramLeds == 0 && ramModes == 1, "RAM: aynı renk tekrar gönderilmedi, sadece 1 mod güncellemesi");

        var ramMode = got.First(p => p.Dev == 1 && p.Id == 1101).Data;
        int idx = BinaryPrimitives.ReadInt32LittleEndian(ramMode.AsSpan(4));
        int nameLen = BinaryPrimitives.ReadUInt16LittleEndian(ramMode.AsSpan(8));
        string modeName = Encoding.UTF8.GetString(ramMode, 10, nameLen - 1);
        var colorBytes = ramMode.AsSpan(ramMode.Length - 4, 3).ToArray();
        Check(BinaryPrimitives.ReadUInt32LittleEndian(ramMode) == ramMode.Length, "UpdateMode paket boyutu doğru");
        Check(idx == 0 && modeName == "Static" && colorBytes.SequenceEqual(new byte[] { 0, 200, 0 }),
            $"RAM'e 'Static' modu yeşil renkle gönderildi (mod {idx}, '{modeName}', {string.Join(",", colorBytes)})");

        lock (received) received.Clear();
        router.Pause();
        router.Submit(0, Enumerable.Repeat(new Rgb(9, 9, 9), 5).ToArray());
        Thread.Sleep(150);
        lock (received) Check(received.Count == 0, "liste yenilenirken hiçbir şey gönderilmedi");

        client.ResizeZone(1, 2, 24);
        Thread.Sleep(150);
        lock (received)
        {
            var rz = received.FirstOrDefault(p => p.Id == 1000);
            Check(rz.Data != null && rz.Dev == 1 && rz.Data.Length == 8 &&
                  BinaryPrimitives.ReadInt32LittleEndian(rz.Data) == 2 && BinaryPrimitives.ReadInt32LittleEndian(rz.Data.AsSpan(4)) == 24,
                "bölge boyutlandırma: paket 1000, cihaz 1, bölge 2, 24 LED");
            received.Clear();
        }

        // aynı kare 2,6 sn: bir kez, sonra 2 sn'de bir tekrar
        router.SetTargets(new[] { (mouse, dm) });
        var same = Enumerable.Repeat(new Rgb(10, 20, 30), 5).ToArray();
        var kaSw = System.Diagnostics.Stopwatch.StartNew();
        while (kaSw.Elapsed.TotalSeconds < 2.6) { router.Submit(0, (Rgb[])same.Clone()); Thread.Sleep(33); }
        Thread.Sleep(100);
        lock (received)
        {
            int n = received.Count(p => p.Dev == 0 && p.Id == 1050);
            Check(n == 2, $"aynı kare tekrar gönderilmedi, sadece 2 sn'lik canlı tutma yapıldı ({n} LED paketi)");
            received.Clear();
        }

        // Kapat: siyah kare, Eski mod: cihazın kendi modu
        router.Finish(ExitBehavior.Off, _ => null);
        Thread.Sleep(100);
        lock (received)
        {
            var off = received.FirstOrDefault(p => p.Dev == 0 && p.Id == 1050);
            Check(off.Data != null && off.Data.Skip(6).All(b => b == 0), "kapanışta 'Kapat': mouse'a siyah kare gönderildi");
            received.Clear();
        }
        router.Submit(0, (Rgb[])same.Clone());
        Thread.Sleep(100);
        lock (received) Check(received.Count == 0, "Finish sonrası gönderim durdu");
        router.SetTargets(new[] { (mouse, dm) });
        router.Submit(0, (Rgb[])same.Clone());
        Thread.Sleep(150);
        router.Finish(ExitBehavior.Restore, d => (1, d.Modes[1]));
        Thread.Sleep(100);
        lock (received)
        {
            var restore = received.LastOrDefault(p => p.Dev == 0 && p.Id == 1101);
            Check(restore.Data != null && BinaryPrimitives.ReadInt32LittleEndian(restore.Data.AsSpan(4)) == 1,
                "kapanışta 'Eski mod': mouse orijinal moduna (Static, 1) döndürüldü");
            received.Clear();
        }

        Reply(serverStream!, 0, 100, Array.Empty<byte>());
        Thread.Sleep(200);
        Check(listEvents == 1, "sunucunun 'cihaz listesi değişti' bildirimi yakalandı");

        bool lost = false;
        client.Disconnected += _ => lost = true;
        serverStream!.Socket.Close();
        Thread.Sleep(300);
        Check(lost, "bağlantı kopması algılandı");

        router.Dispose();
        client.Dispose();
        listener.Stop();

        {
            // cihaz 1 istenince önce cihaz 0'ın gecikmiş cevabı gelir, cihaz 2'nin verisi bozuk
            var l2 = new TcpListener(IPAddress.Loopback, 0);
            l2.Start();
            int port2 = ((IPEndPoint)l2.LocalEndpoint).Port;
            var brokenData = Controllers[0].Take(30).ToArray();
            _ = Task.Run(() =>
            {
                using var tcp = l2.AcceptTcpClient();
                var s = tcp.GetStream();
                var h = new byte[16];
                try
                {
                    while (true)
                    {
                        s.ReadExactly(h);
                        uint dev = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(4));
                        uint id = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(8));
                        uint len = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(12));
                        var d = new byte[len];
                        if (len > 0) s.ReadExactly(d);
                        switch (id)
                        {
                            case 40: Reply(s, 0, 40, BitConverter.GetBytes(4u)); break;
                            case 0: Reply(s, 0, 0, BitConverter.GetBytes(3u)); break;
                            case 1:
                                if (dev == 1) { Reply(s, 0, 1, Controllers[0]); Thread.Sleep(30); Reply(s, 1, 1, Controllers[1]); }
                                else if (dev == 2) Reply(s, 2, 1, brokenData);
                                else Reply(s, dev, 1, Controllers[dev]);
                                break;
                        }
                    }
                }
                catch { }
            });
            var c2 = new OpenRgbClient();
            await c2.ConnectAsync("127.0.0.1", port2, "Sağlamlık", TimeSpan.FromSeconds(2));
            var list2 = await c2.GetDevicesAsync();
            Check(list2.Count == 2 && list2[1].Name == "Fake Corsair RAM" && list2[1].Index == 1,
                $"OpenRGB: başka cihazın geç gelen cevabı yanlış cihaza verilmiyor ({string.Join(", ", list2.Select(d => d.Name))})");
            Check(c2.SkippedDevices.Count == 1 && c2.SkippedDevices[0].Index == 2,
                "OpenRGB: bozuk veri gönderen cihaz atlanıyor, diğerleri çalışıyor");
            c2.Dispose();
            l2.Stop();
        }
    }
}
