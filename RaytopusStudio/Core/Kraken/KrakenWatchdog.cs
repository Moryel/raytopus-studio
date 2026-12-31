namespace RaytopusStudio.Core.Kraken;

public enum KrakenAlertKind { PumpStopped, SensorFault, LiquidHot, Recovered }

public sealed record KrakenAlert(KrakenAlertKind Kind, string Message, bool Critical);

// pompa: %20 ve üstü güçte 300 RPM'in altı, 5 ölçüm
// sensör 3, sıcak sıvı 30 ölçüm
public sealed class KrakenWatchdog
{
    public const int PumpStoppedRpm = 300;
    public const int PumpStoppedSamples = 5;
    public const int SensorFaultSamples = 3;
    public const int HotSamples = 30;

    int _pumpLow, _fault, _hot;
    readonly HashSet<KrakenAlertKind> _active = new();

    public IReadOnlyCollection<KrakenAlertKind> Active => _active;

    public List<KrakenAlert> Feed(KrakenStatus s)
    {
        var events = new List<KrakenAlert>();
        _pumpLow = s.PumpDuty >= KrakenDevice.MinDuty(KrakenDevice.Channel.Pump) && s.PumpRpm < PumpStoppedRpm ? _pumpLow + 1 : 0;
        _fault = s.FirmwareFault ? _fault + 1 : 0;
        _hot = !double.IsNaN(s.LiquidTemp) && s.LiquidTemp >= KrakenProfiles.WarnLiquidTemp ? _hot + 1 : 0;

        Check(KrakenAlertKind.PumpStopped, _pumpLow >= PumpStoppedSamples, _pumpLow == 0,
            T($"The pump is not spinning ({s.PumpRpm} RPM, power {s.PumpDuty}%). The CPU can heat up quickly: check your PC."), true, events);
        Check(KrakenAlertKind.SensorFault, _fault >= SensorFaultSamples, _fault == 0,
            T("The Kraken can't read the liquid temperature."), true, events);
        Check(KrakenAlertKind.LiquidHot, _hot >= HotSamples, _hot == 0 && (double.IsNaN(s.LiquidTemp) || s.LiquidTemp < KrakenProfiles.WarnLiquidTemp - 2),
            T($"The liquid temperature is high: {s.LiquidTemp:0.0} °C."), false, events);
        return events;
    }

    void Check(KrakenAlertKind kind, bool trigger, bool clear, string message, bool critical, List<KrakenAlert> events)
    {
        if (trigger && _active.Add(kind)) events.Add(new KrakenAlert(kind, message, critical));
        else if (clear && _active.Remove(kind))
            events.Add(new KrakenAlert(KrakenAlertKind.Recovered, kind switch
            {
                KrakenAlertKind.PumpStopped => T("The pump is spinning again."),
                KrakenAlertKind.SensorFault => T("The liquid temperature is being read again."),
                _ => T("The liquid temperature is back to normal."),
            }, false));
    }

    // ±5
    public static bool MatchesCurve(CoolingPreset p, KrakenStatus s) =>
        double.IsNaN(s.LiquidTemp) ||
        (Math.Abs(s.PumpDuty - KrakenProfiles.DutyAt(p.Pump, s.LiquidTemp)) <= 5 &&
         Math.Abs(s.FanDuty - KrakenProfiles.DutyAt(p.Fan, s.LiquidTemp)) <= 5);
}
