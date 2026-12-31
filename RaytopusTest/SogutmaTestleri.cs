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
static class SogutmaTestleri
{
    public static async Task Run(Action<bool, string> Check)
    {
        await Task.CompletedTask;
        // gerçek cihazdan yakalanan rapor
        var raw = "75 02 47 B4 56 22 42 4D 6A 5F B4 44 04 37 01 20 09 E2 0B 64 64 01 00 95 07 64 64 00"
            .Split(' ').Select(x => Convert.ToByte(x, 16)).Concat(new byte[36]).ToArray();
        var ks = KrakenDevice.ParseStatus(raw);
        Check(ks.LiquidTemp == 32.9 && ks.PumpRpm == 3042 && ks.PumpDuty == 100 && ks.FanRpm == 1941 && ks.FanDuty == 100,
            $"Kraken raporu: sıvı {ks.LiquidTemp} °C, pompa {ks.PumpRpm} rpm %{ks.PumpDuty}, fan {ks.FanRpm} rpm %{ks.FanDuty}");
        var fault = (byte[])raw.Clone(); fault[15] = 0xFF; fault[16] = 0xFF;
        Check(KrakenDevice.ParseStatus(fault).FirmwareFault, "Kraken sensör hatası (FF FF) algılandı");

        foreach (var p in KrakenProfiles.Presets)
            Check(KrakenProfiles.Validate(p.Pump, p.Fan) == null, $"profil '{p.Name}' güvenlik denetiminden geçti");
        var good = KrakenProfiles.Presets[1];
        var lowPump = (int[])good.Pump.Clone(); lowPump[0] = 30;
        Check(KrakenProfiles.Validate(lowPump, good.Fan) != null, "pompa %30 → reddedildi");
        var noFan = (int[])good.Fan.Clone(); noFan[0] = 0;
        Check(KrakenProfiles.Validate(good.Pump, noFan) != null, "fan %0 → reddedildi");
        var notFull = (int[])good.Fan.Clone(); notFull[39] = 90;
        Check(KrakenProfiles.Validate(good.Pump, notFull) != null, "59 °C'de fan %90 → reddedildi");
        var dip = (int[])good.Pump.Clone(); dip[20] = dip[19] - 5;
        Check(KrakenProfiles.Validate(dip, good.Fan) != null, "sıcaklıkla düşen eğri → reddedildi");

        {
            var KP = typeof(KrakenProfiles);
            var curve = KrakenProfiles.FromPoints(new[] { (30, 60), (40, 80), (50, 100) });
            Check(curve[0] == 60 && curve[10] == 60 && curve[15] == 70 && curve[20] == 80 && curve[30] == 100 && curve[39] == 100,
                "Kraken: noktalardan 40 noktalık eğri (30 °C %60 → 40 °C %80 → 50 °C %100, arası doğrusal)");
            var (okCustom, e1) = KrakenProfiles.Custom(new[] { (30, 60), (50, 100) }, new[] { (30, 30), (50, 100) });
            var (badPump, e2) = KrakenProfiles.Custom(new[] { (30, 40), (50, 100) }, new[] { (30, 30), (50, 100) });
            var (badHot, e3) = KrakenProfiles.Custom(new[] { (30, 60), (59, 90) }, new[] { (30, 30), (50, 100) });
            Check(okCustom != null && badPump == null && e2!.Contains("alt sınır") && badHot == null && e3!.Contains("55"),
                $"Kraken: özel eğri güvenlik kurallarından geçiyor (pompa %40 → {e2}; 55 °C'de %100 değil → {e3})");
            Check(KrakenProfiles.Validate(KrakenProfiles.FailSafe.Pump, KrakenProfiles.FailSafe.Fan) == null,
                "Kraken: acil durum profili (tam hız) kurallara uyuyor");

            var st = new AppSettings();
            st.SaveKrakenPreset(okCustom);
            var krJson = System.Text.Json.JsonSerializer.Serialize(st);
            var back = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(krJson)!.LoadKrakenPreset();
            st.SaveKrakenPreset(KrakenProfiles.Presets[1]);
            Check(back is { Id: "custom" } && back.Pump.SequenceEqual(okCustom!.Pump) && st.LoadKrakenPreset()?.Id == "balanced" && st.KrakenCustomPump == null,
                "Kraken: seçilen profil (özel eğri dahil) ayarlara kaydedilip geri yükleniyor");

            var w = new KrakenWatchdog();
            var ok = new KrakenStatus(32, 3000, 100, 1700, 90, false);
            var stopped = new KrakenStatus(33, 0, 100, 1700, 90, false);
            var ev = new List<KrakenAlert>();
            for (int i = 0; i < 4; i++) ev.AddRange(w.Feed(stopped));
            bool notYet = ev.Count == 0;
            for (int i = 0; i < 5; i++) ev.AddRange(w.Feed(stopped));
            bool once = ev.Count(e => e.Kind == KrakenAlertKind.PumpStopped) == 1 && ev[0].Critical;
            ev.AddRange(w.Feed(ok));
            Check(notYet && once && ev[^1].Kind == KrakenAlertKind.Recovered,
                "Kraken izleme: pompa 5 sn durursa bir kez kritik uyarı, dönünce 'düzeldi'");
            var w2 = new KrakenWatchdog();
            var krFault = new KrakenStatus(double.NaN, 3000, 100, 1700, 90, true);
            var fe = Enumerable.Range(0, 3).SelectMany(_ => w2.Feed(krFault)).ToList();
            Check(fe.Count == 1 && fe[0].Kind == KrakenAlertKind.SensorFault && w2.Active.Contains(KrakenAlertKind.SensorFault),
                "Kraken izleme: sıvı sensörü arızası 3 ölçümde algılanıyor");
            var w3 = new KrakenWatchdog();
            var hot = new KrakenStatus(51, 3000, 100, 1700, 100, false);
            var he = Enumerable.Range(0, 30).SelectMany(_ => w3.Feed(hot)).ToList();
            Check(he.Count == 1 && !he[0].Critical && w3.Feed(new KrakenStatus(49, 3000, 100, 1700, 100, false)).Count == 0,
                "Kraken izleme: 30 sn boyunca ≥50 °C uyarı; 48 °C altına inmeden 'düzeldi' denmiyor (titreşim yok)");
            var bal = KrakenProfiles.Presets[1];
            Check(KrakenWatchdog.MatchesCurve(bal, new KrakenStatus(32.5, 2000, KrakenProfiles.DutyAt(bal.Pump, 32.5), 1000, KrakenProfiles.DutyAt(bal.Fan, 32.5) + 3, false)) &&
                  !KrakenWatchdog.MatchesCurve(bal, new KrakenStatus(32.5, 3000, 100, 1700, 90, false)),
                "Kraken: uygulanan eğri cihazın bildirdiği güçle doğrulanıyor (CAM'in %100/%90'ı 'Dengeli' sayılmıyor)");

            // gerçek cihaz, yalnızca okur
            var live = new KrakenWatchdog();
            using (var kd = KrakenDevice.Open())
            {
                if (kd != null)
                {
                    var alarms = new List<KrakenAlert>();
                    KrakenStatus? last = null;
                    for (int i = 0; i < 6; i++) { last = kd.GetStatus(); alarms.AddRange(live.Feed(last)); }
                    Console.WriteLine($"  Kraken canlı: sıvı {last!.LiquidTemp:0.0} °C · pompa {last.PumpRpm} RPM %{last.PumpDuty} · fan {last.FanRpm} RPM %{last.FanDuty} · yazma: {(kd.CanWrite ? "açık" : "NZXT CAM kilitliyor")}");
                    Check(alarms.Count == 0, "Gerçek: çalışan Kraken'de yanlış alarm yok (6 ölçüm)");
                }
            }
        }
    }
}
