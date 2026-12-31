using System.IO;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Native;

static class CoolerMasterTestleri
{
    public static void Run(Action<bool, string> Check)
    {
        string Sent(ushort pid, params Rgb[] frame)
        {
            var port = new SahteRapor();
            var drv = new CoolerMasterLight(port, 64, CoolerMasterModel.Find(pid)!);
            drv.Begin();
            drv.Send(frame, full: true);
            drv.Restore();
            return string.Join(" ", port.Sent.Select(b => Convert.ToHexString(b).TrimEnd('0')));
        }
        Rgb a = new(0x11, 0x12, 0x13), b = new(0x21, 0x22, 0x23), c = new(0x31, 0x32, 0x33);
        Check(Sent(0x0065, a, b, c) == "418 513 51280000B 51A80000212223313233111213" && Sent(0x0141, a, b) == "418 513 51280000B 51A80000111213212223", "Cooler Master: MM530 ve MM720'de renkler doğru bölgeye gidiyor");
        Check(Sent(0x0101, a, b) == "418 51A80000111213212223" && Sent(0x0169, a) == "5A8102 5A8103111213 5A8101", "Cooler Master: MM711 ve MM712 paketleri doğru, kaydet komutu yok");

        var some = CoolerMasterModel.All[0];
        bool threw = false;
        try { new CoolerMasterLight(new SahteRapor { Broken = true }, 64, some).Send(new Rgb[3], full: true); } catch (IOException) { threw = true; }
        bool refused = LightModels.IsRefused(some.UsbId);
        LightModels.Forgive(some.UsbId);
        Check(threw && refused && some.IsChannel(new("x", 0xFF00, 1, 65, 65, 0)) && !some.IsChannel(new("x", 1, 2, 65, 65, 0)), "Cooler Master: komut yalnızca ışık kanalına gidiyor, kabul etmeyen model bırakılıyor");
        var plus = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Cooler Master MasterPlus" };
        Check(CoolerMasterModel.All.All(m => VendorSoftware.ConflictFor("Cooler Master", m.Name, plus) != null), "Cooler Master: MasterPlus açıkken yazılmıyor");
    }
}
