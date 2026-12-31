using RaytopusStudio.Core.Kraken;

namespace RaytopusStudio.Core.Cooling;

public sealed class KrakenCooling(KrakenService svc) : ICoolingProvider
{
    public string Name => "NZXT Kraken";
    public string Status => svc.State;
    public double IntervalSeconds => 1;

    public IReadOnlyList<CoolingDevice> Poll()
    {
        if (!svc.IsConnected || svc.Status is not { } s) return Array.Empty<CoolingDevice>();
        string ctl = !svc.CanWrite ? T("managed by NZXT CAM") : svc.Managing ? $"Raytopus · {svc.Desired!.Name}" : T("the Kraken's own curve");
        var dev = new CoolingDevice
        {
            Id = "kraken",
            Name = svc.Model ?? "NZXT Kraken",
            Source = "NZXT USB",
            Note = svc.CanWrite ? null : T("NZXT CAM is open: Raytopus is only reading."),
        };
        if (!double.IsNaN(s.LiquidTemp)) dev.Sensors.Add(new CoolingSensor("liquid", T("Liquid"), SensorKind.Temperature, s.LiquidTemp));
        dev.Channels.Add(new CoolingChannel("pump", T("Pump"), true, s.PumpRpm, s.PumpDuty, ctl));
        dev.Channels.Add(new CoolingChannel("fan", T("Radiator fan"), false, s.FanRpm, s.FanDuty, ctl));
        return new[] { dev };
    }

    public void Dispose() { }
}
