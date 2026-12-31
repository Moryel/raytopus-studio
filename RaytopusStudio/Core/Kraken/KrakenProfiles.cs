namespace RaytopusStudio.Core.Kraken;

public sealed record CoolingPreset(string Id, string Name, string Description, int[] Pump, int[] Fan);

// pompa en az %50, fan en az %25, 55 °C ve üstünde ikisi %100, sıcaklık arttıkça eğri düşmez
public static class KrakenProfiles
{
    public const int PumpFloor = 50;
    public const int FanFloor = 25;
    public const int FullSpeedFrom = 55;
    public const int WarnLiquidTemp = 50;

    public static readonly CoolingPreset[] Presets =
    {
        new("quiet", T("Quiet"), T("Low speed; steps up as the liquid gets warmer"),
            Ramp(60, 35, FullSpeedFrom), Ramp(25, 33, FullSpeedFrom)),
        new("balanced", T("Balanced"), T("For everyday use and games"),
            Ramp(70, 30, 50), Ramp(35, 30, 50)),
        new("performance", T("Performance"), T("Pump always at full speed; fans speed up early"),
            Ramp(100, 20, 21), Ramp(60, 30, 45)),
    };

    // 20-59 °C, 40 nokta
    public static int[] Ramp(int baseDuty, int startTemp, int fullTemp)
    {
        var duties = new int[KrakenDevice.CurvePoints];
        for (int i = 0; i < duties.Length; i++)
        {
            int t = KrakenDevice.CurveStartTemp + i;
            double d = t <= startTemp ? baseDuty
                : t >= fullTemp ? 100
                : baseDuty + (100 - baseDuty) * (t - startTemp) / (double)(fullTemp - startTemp);
            duties[i] = (int)Math.Round(d);
        }
        return duties;
    }

    public static string? Validate(int[] pump, int[] fan)
    {
        if (pump.Length != KrakenDevice.CurvePoints || fan.Length != KrakenDevice.CurvePoints)
            return T($"The curves must have {KrakenDevice.CurvePoints} points");
        for (int i = 0; i < pump.Length; i++)
        {
            int t = KrakenDevice.CurveStartTemp + i;
            if (pump[i] < PumpFloor) return T($"Pump at {t} °C is {pump[i]}%: the minimum is {PumpFloor}%");
            if (fan[i] < FanFloor) return T($"Fan at {t} °C is {fan[i]}%: the minimum is {FanFloor}%");
            if (pump[i] > 100 || fan[i] > 100) return T($"Value above 100% at {t} °C");
            if (t >= FullSpeedFrom && (pump[i] < 100 || fan[i] < 100)) return T($"At {FullSpeedFrom} °C and above the pump and fan must be at 100%");
            if (i > 0 && (pump[i] < pump[i - 1] || fan[i] < fan[i - 1])) return T($"The curve drops at {t} °C");
        }
        return null;
    }

    // sensör arızası ve aşırı ısınma
    public static readonly CoolingPreset FailSafe = new("failsafe", T("Emergency"), T("Pump and fan at full speed"),
        Enumerable.Repeat(100, KrakenDevice.CurvePoints).ToArray(), Enumerable.Repeat(100, KrakenDevice.CurvePoints).ToArray());

    // Kraken eğrisini bildirmiyor, aynısı geri yazılamaz: Dengeli ile önceden görülen gücün yükseği
    public static CoolingPreset HandBack(IReadOnlyList<int> seen)
    {
        var b = Presets[1];
        int[] Raise(int[] curve, int duty) =>
            curve.Select((d, i) => KrakenDevice.CurveStartTemp + i >= seen[0] ? Math.Max(d, Math.Clamp(duty, 0, 100)) : d).ToArray();
        return new("handback", T("Safe"), T("The curve Raytopus leaves behind"), seen.Count == 3 ? Raise(b.Pump, seen[1]) : b.Pump, seen.Count == 3 ? Raise(b.Fan, seen[2]) : b.Fan);
    }

    public static CoolingPreset? Find(string? id) => id == FailSafe.Id ? FailSafe : Presets.FirstOrDefault(p => p.Id == id);

    // noktalar arası doğrusal; ayrıca Validate'ten geçmeli
    public static int[] FromPoints(IReadOnlyList<(int Temp, int Duty)> points)
    {
        var p = points.OrderBy(x => x.Temp).ToList();
        if (p.Count == 0) throw new ArgumentException(T("At least one point is needed"));
        var duties = new int[KrakenDevice.CurvePoints];
        for (int i = 0; i < duties.Length; i++)
        {
            int t = KrakenDevice.CurveStartTemp + i;
            double d;
            if (t <= p[0].Temp) d = p[0].Duty;
            else if (t >= p[^1].Temp) d = p[^1].Duty;
            else
            {
                int k = p.FindIndex(x => x.Temp >= t);
                var (a, b) = (p[k - 1], p[k]);
                d = b.Temp == a.Temp ? b.Duty : a.Duty + (b.Duty - a.Duty) * (t - a.Temp) / (double)(b.Temp - a.Temp);
            }
            duties[i] = (int)Math.Round(d);
        }
        return duties;
    }

    public static (CoolingPreset? Preset, string? Error) Custom(IReadOnlyList<(int Temp, int Duty)> pump, IReadOnlyList<(int Temp, int Duty)> fan)
    {
        int[] p, f;
        try { p = FromPoints(pump); f = FromPoints(fan); }
        catch (Exception ex) { return (null, ex.Message); }
        var err = Validate(p, f);
        return err != null ? (null, err) : (new CoolingPreset("custom", T("Custom"), T("Your own curve"), p, f), null);
    }

    public static int DutyAt(int[] curve, double temp)
    {
        int i = (int)Math.Clamp(Math.Round(temp) - KrakenDevice.CurveStartTemp, 0, curve.Length - 1);
        return curve[i];
    }
}
