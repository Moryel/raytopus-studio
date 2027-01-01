using System.Collections.Concurrent;

namespace RaytopusStudio.Core.Native;

// OpenRGB'nin yerine sürdüğümüz model; UsbId kartlarda PCI kimliği; Detectors: OpenRGB'deki adları
public interface ILightModel
{
    string Name { get; }
    string Family { get; }
    string UsbId { get; }
    bool Tried { get; }
    IEnumerable<string> Detectors { get; }
}

public static class LightModels
{
    public static ILightModel[] All { get; } =
        RazerModel.All.Concat<ILightModel>(SteelSeriesModel.All).Concat(CorsairMatModel.All).Concat(LightingNodeModel.All)
            .Concat(LogitechModel.All).Concat(HyperXModel.All).Concat(SinowealthModel.All).Concat(RogMouseModel.All).Concat(RogKeyboardModel.All).Concat(NzxtModel.All).Concat(RoccatModel.All).Concat(RoccatModel.Keyboards).Concat(CoolerMasterModel.All).Concat(CardModel.All).ToArray();

    // komutu kabul etmedi, bu oturumda OpenRGB'ye kalır
    static readonly ConcurrentDictionary<string, bool> Refused = new(StringComparer.OrdinalIgnoreCase);
    // takılı ama komut kanalı bulunamadı
    static volatile IReadOnlySet<string> _closed = new HashSet<string>();

    public static bool IsRefused(string usbId) => Refused.ContainsKey(usbId);

    public static void Refuse(string usbId) => Refused[usbId] = true;

    public static void Forgive(string usbId) => Refused.TryRemove(usbId, out _);

    public static bool IsOurs(ILightModel m) => !IsRefused(m.UsbId) && !_closed.Contains(m.UsbId);

    // OpenRGB'de kapalı kalacak algılayıcılar; reddeden modelin adı başka modelle ortaksa açık kalır
    public static IEnumerable<string> OwnDetectors() => All.Where(IsOurs).SelectMany(m => m.Detectors).Except(All.Where(m => !IsOurs(m)).SelectMany(m => m.Detectors));

    // plugged: takılı olanlar, open: kanalı bulunan ya da açılırken hata verenler; çıkarılan ürün yeniden takılınca bir daha denenir
    public static void Seen(IReadOnlySet<string> plugged, IReadOnlySet<string> open)
    {
        foreach (var id in Refused.Keys) if (!plugged.Contains(id)) Forgive(id);
        _closed = All.Where(m => !m.Tried && plugged.Contains(m.UsbId) && !open.Contains(m.UsbId) && !IsRefused(m.UsbId)).Select(m => m.UsbId).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
