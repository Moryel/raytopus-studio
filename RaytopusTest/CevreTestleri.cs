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
using RaytopusStudio.Core.Native;
using RaytopusStudio.Core.Peripherals;
using RaytopusStudio.Core.Razer;
using static Yardimci;
static class CevreTestleri
{
    // sahte cihazda görünmüyor, Windows'un HID sürücüsü gerekiyor; yalnızca dinler
    static void CloseWhileReading(Action<bool, string> Check)
    {
        var path = CorsairKeyboardModel.All.SelectMany(m => HidDevice.FindPaths(CorsairKeyboardModel.Vid, m.Pid))
                       .FirstOrDefault(p => CorsairKeyboardModel.IsEventChannel(HidDevice.Describe(p)))
                   ?? HidDevice.FindPaths(0x1B1C, 0x0C1A).FirstOrDefault();
        if (path == null || HidDevice.OpenPath(path) is not { } port) return;
        var reader = new Thread(() =>
        {
            try { while (true) port.Read(64, 5000); }
            catch (IOException) { /* kanal kapandı */ }
        }) { IsBackground = true };
        reader.Start();
        Thread.Sleep(150);
        var time = System.Diagnostics.Stopwatch.StartNew();
        port.Dispose();
        long closed = time.ElapsedMilliseconds;
        bool ended = reader.Join(6000);
        Check(ended && time.ElapsedMilliseconds < 300,
            $"Gerçek: rapor beklenirken kapatılan USB kanalı beklemeden kapanıyor (kapatma {closed} ms, okuma {time.ElapsedMilliseconds} ms sonra bitti)");
    }

    public static async Task Run(Action<bool, string> Check)
    {
        await Task.CompletedTask;
        {
            var RH = typeof(RazerHid);
            var fw = RazerHid.Build(0xFF, 0x00, 0x81, 0x02, ReadOnlySpan<byte>.Empty);
            Check(fw.Length == 90 && fw[1] == 0xFF && fw[5] == 0x02 && fw[6] == 0x00 && fw[7] == 0x81 && fw[88] == (0x02 ^ 0x81),
                "Razer: rapor biçimi ve sağlama (openrazer'ın belgelediği gibi)");
            var dpiReq = RazerHid.Build(0x1F, 0x04, 0x05, 0x07, new byte[] { 0x01, 0x0F, 0xA0, 0x0F, 0xA0, 0, 0 });
            Check(dpiReq[8] == 0x01 && ((dpiReq[9] << 8) | dpiReq[10]) == 4000 && dpiReq[88] == RazerHid.Crc(dpiReq),
                "Razer: DPI 4000 isteği büyük uçlu yazılıyor");
            bool mapOk = new[] { 125, 500, 1000 }.All(h => RazerHid.PollingFromByte(RazerHid.PollingToByte(h)!.Value) == h) &&
                         new[] { 125, 500, 1000, 2000, 4000, 8000 }.All(h => RazerHid.HyperFromByte(RazerHid.HyperToByte(h)!.Value) == h) &&
                         RazerHid.PollingToByte(8000) == null;
            Check(mapOk, "Razer: yoklama hızı kodları (klasik 125–1000, HyperPolling 8000'e kadar)");

        }

        // gerçek cihazlar: okur, aynı değeri geri yazar
        {
            var ibr = new IcueBackend();
            var icueOk = new TaskCompletionSource();
            ibr.StateChanged += () => { if (ibr.IsConnected) icueOk.TrySetResult(); };
            ibr.Start();
            await Task.WhenAny(icueOk.Task, Task.Delay(5000));
            if (ibr.IsConnected) ibr.LoadDevices();
            using var ps = new PeripheralService(UsbScanner.Scan, () => ibr.Devices, ibr.ReadBattery);
            var scanned = new TaskCompletionSource();
            ps.Updated += () => scanned.TrySetResult();
            ps.Start();
            await Task.WhenAny(scanned.Task, Task.Delay(15000));
            foreach (var p in ps.Devices) Console.WriteLine($"  {p.Source,-15} {p.Name}: {p.State}{(p.Summary.Length > 0 ? " · " + p.Summary : "")}");
            var basiliskP = ps.Devices.FirstOrDefault(p => p.Key == "razer|1532:0099");
            Check(basiliskP?.Option("dpi") is { Max: 26000 } && basiliskP.PollingRate == 1000 && basiliskP.Option("polling")!.Choices.All(c => c.Value != 8000),
                "Gerçek: Basilisk V3 DPI ve 1000 Hz okundu, 8K yok (bu fare desteklemiyor)");
            if (basiliskP?.Option("dpi") is { } cur)
            {
                var e1 = ps.Set(basiliskP.Key, "dpi", cur.Value.ToArray());
                var e2 = ps.Set(basiliskP.Key, "polling", basiliskP.PollingRate!.Value);
                Check(e1 == null && e2 == null, $"Gerçek: Basilisk'e mevcut DPI ({cur.Text}) ve hız aynen yazılıp geri okundu ({e1 ?? e2 ?? "tamam"})");
            }
            if (ibr.IsConnected)
                Check(ps.Devices.Any(p => p.Source == "iCUE" && p.Name.Contains("K65") && p.Battery != null), "Gerçek: K65 Plus pil seviyesi iCUE'dan okundu");
            var ids = UsbScanner.Scan().Select(u => u.Id).ToHashSet();
            if (!ibr.IsConnected && ids.Contains("1B1C:2B07") && !ids.Contains("1B1C:2B11"))
                Check(ps.Devices.FirstOrDefault(p => p.Source == "Kablosuz alıcı") is { } k65 && (k65.Battery is > 0 and <= 100 || !k65.Online), "Gerçek: kablosuz K65 alıcısından görüldü, uyanıksa pili okundu");
            if (HidDevice.FindPaths(0x1B1C, 0x2B11).Find(p => CorsairKeyboardModel.IsCommandChannel(HidDevice.Describe(p))) is { } wired && HidDevice.OpenPath(wired) is { } port)
                using (var link = new CorsairLink(port))
                {
                    var battery = link.ReadBattery();
                    Check(battery is { Percent: > 0 and <= 100 }, $"Gerçek: kablodaki K65'in pili okundu (%{battery?.Percent}{(battery?.Charging == true ? ", şarjda" : "")})");
                }
            Check(ps.Devices.Any(p => p.Source == "Logitech HID++"), "Gerçek: Logitech alıcısındaki eşleşmiş cihaz görüldü");
            CloseWhileReading(Check);
            ibr.Dispose();
        }
    }
}
