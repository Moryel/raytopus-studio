using System.IO;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Native;

namespace RaytopusStudio.Core.Peripherals;

// yalnızca okur, tek yazma SendHome
// klavyeye yalnızca uyanıkken ve seyrek sorulur, uykusu gecikmesin
public sealed class CorsairReceiver(IReportPort port) : IDisposable
{
    const byte Asleep = 6; // alıcı klavyeye ulaşamadı
    static readonly TimeSpan WhileCharging = TimeSpan.FromMinutes(1);
    readonly CorsairLink _receiver = new(port), _keyboard = new(port, child: 1);
    long _readAt;
    bool _home; // kendi kipinde olduğu görüldü

    public bool Online { get; private set; }
    public BatteryReading? Battery { get; private set; }

    public static CorsairReceiver? Open(ushort pid) =>
        HidDevice.FindPaths(CorsairKeyboardModel.Vid, pid).Find(p => CorsairKeyboardModel.IsCommandChannel(HidDevice.Describe(p))) is { } path
        && HidDevice.OpenPath(path) is { } port ? new CorsairReceiver(port) : null;

    // yeni uyanan klavyede beklenmez, şarjda daha sık bakılır
    // readOnly: kipine de dokunma
    public void Update(TimeSpan batteryEvery, bool readOnly = false)
    {
        port.Drain();
        bool was = Online;
        Online = ((_receiver.Read(CorsairLink.Children) ?? 0) & 2) != 0;
        if (!Online) return;
        var every = Battery?.Charging == true && WhileCharging < batteryEvery ? WhileCharging : batteryEvery;
        if (!was || Battery == null || Environment.TickCount64 - _readAt >= every.TotalMilliseconds)
        {
            var now = _keyboard.ReadBattery();
            if (_keyboard.LastStatus == Asleep) { Online = false; return; } // tam bu sırada uyumuş
            if (now != null) (Battery, _readAt) = (now, Environment.TickCount64);
        }
        if (!_home && !readOnly) SendHome();
    }

    // kablodan yazılım kipinde gelen klavye bir süre öyle kalıyor, bir kez kendi kipine döndürülür
    void SendHome()
    {
        try
        {
            if (_keyboard.ReadMode() is not { } mode) return; // uyudu, sonraki turda
            if (mode == CorsairLink.SoftwareMode)
            {
                _keyboard.CloseLight();
                _keyboard.SetMode(CorsairLink.HardwareMode);
                Log.Info("Keyboard", "It was still in software mode when it went wireless, returned to its own mode");
            }
            _home = true;
        }
        catch (IOException ex) { Log.State("Keyboard", "Could not return it to its own mode, will try again: " + ex.Message); }
    }

    public void Dispose() => port.Dispose();
}
