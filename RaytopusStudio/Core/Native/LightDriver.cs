namespace RaytopusStudio.Core.Native;

// Charging: şarj oluyor ya da kabloda dolu
public sealed record BatteryReading(int Percent, bool? Charging, string? Firmware);

// renkler yalnızca geçici komutlarla gider; hata IOException, yeniden açmak NativeBackend'in işi
public abstract class LightDriver : IDisposable
{
    public virtual int MaxFps => 30;

    // kare değişmese de
    public virtual double KeepAliveSeconds => 2;

    // komut kanalı sürücünün, başkası sorarsa cevaplar karışır
    public virtual BatteryReading? Battery => null;

    // sürülüyor ama kullanıcının bilmesi gereken bir şey var
    public virtual string? Notice => null;

    // açılışta ve uyanınca
    public abstract void Begin();

    // full: değişmeyen bölümleri de gönder
    public abstract void Send(ReadOnlySpan<Rgb> frame, bool full);

    // cihaz kendi moduna düşmesin
    public virtual void KeepAlive(ReadOnlySpan<Rgb> frame) => Send(frame, full: true);

    public virtual void Restore() { }

    public abstract void Dispose();
}
