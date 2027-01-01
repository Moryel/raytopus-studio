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
static class MotorTestleri
{
    public static async Task Run(Action<bool, string> Check)
    {
        await Task.CompletedTask;
        var sa = Surf("a", 0, 0, 50, 100);
        var sb = Surf("b", 1, 200, 300);
        var surfs = new List<LedSurface> { sa, sb };
        var eng = new LightingEngine();
        var prof = new LightingProfile { Layers = { new LightLayer { EffectId = "static", Color1 = "#FF0000" } } };
        eng.Load(prof, 0, false);
        eng.Render(1, surfs);
        Check(sa.Frame.Concat(sb.Frame).All(c => c == new Rgb(255, 0, 0)), "tek katman: tüm LED'ler kırmızı");

        prof.Layers.Add(new LightLayer { EffectId = "static", Color1 = "#0000FF", Targets = { "b" } });
        eng.Load(prof, 0, false);
        eng.Render(1, surfs);
        Check(sa.Frame.All(c => c == new Rgb(255, 0, 0)) && sb.Frame.All(c => c == new Rgb(0, 0, 255)), "hedefli katman: sadece 'b' mavi");

        prof.Layers[1].Opacity = 0.5;
        eng.Load(prof, 0, false);
        eng.Render(1, surfs);
        Check(sb.Frame[0] == new Rgb(128, 0, 128), $"%50 opaklık: kırmızı + mavi = mor ({sb.Frame[0]})");

        prof.Layers.Add(new LightLayer { EffectId = "gradient", Color1 = "#000000", Color2 = "#FFFFFF", Targets = { "a" } });
        eng.Load(prof, 0, false);
        eng.Render(1, surfs);
        Check(sa.Frame[0] == Rgb.Black && sa.Frame[1] == new Rgb(128, 128, 128) && sa.Frame[2] == new Rgb(255, 255, 255),
            "hedefli geçiş efekti alanı sadece hedef cihazı kapsıyor (siyah → gri → beyaz)");

        sb.InBounds = false;
        eng.Load(new LightingProfile { Layers = { new LightLayer { EffectId = "gradient", Color1 = "#000000", Color2 = "#FFFFFF" } } }, 0, false);
        eng.Render(1, surfs);
        Check(sa.Frame[2] == new Rgb(255, 255, 255), "kapalı/çakışan cihaz efekt alanına katılmıyor");
        sb.InBounds = true;

        eng.Load(new LightingProfile { Brightness = 0.5, Layers = { new LightLayer { EffectId = "static", Color1 = "#FFFFFF" } } }, 0, false);
        eng.Render(1, surfs);
        Check(sa.Frame[0] == new Rgb(128, 128, 128), "genel parlaklık %50");

        // seste ve tuşta efekt ancak girdi varken görünür
        byte[] Solid(params Rgb[] shots) => shots.SelectMany(c => Enumerable.Range(0, LightClip.W * LightClip.H).SelectMany(_ => new[] { c.R, c.G, c.B })).ToArray();
        string clip = new LightClip(Solid(new(250, 20, 20), new(20, 250, 20), new(20, 20, 250))).Save();
        LightLayer Fresh(string id) => id == VideoEffect.EffectId ? new() { EffectId = id, Clip = clip } : id == "starlight" ? new() { EffectId = id, Color1 = "#FFFFFF", Color2 = "#000000", Blend = BlendMode.Add } : id is "reactive" or "key-cross" ? new() { EffectId = id, Color1 = "#FFFFFF" } : id is "breathing" or "heartbeat" or "fireflies" or "radar" ? new() { EffectId = id, Color1 = "#FF3000" } : new() { EffectId = id };
        var wide = Surf("k", 0, Enumerable.Range(0, 60).Select(i => i * 16.0).ToArray());
        for (int i = 0; i < 60; i++) wide.Ys[i] = i * 37 % 100;
        wide = new LedSurface { Key = "k", Ordinal = 0, Xs = wide.Xs, Ys = wide.Ys, Frame = new Rgb[60], KeyMap = Enumerable.Range(0, 60).ToDictionary(i => i + 1, i => i) };
        var one = new List<LedSurface> { wide };
        List<Rgb> Play(params LightLayer[] layers)
        {
            var p = new LightingProfile();
            foreach (var l in layers) p.Add(l);
            var e = new LightingEngine { AudioLevel = .3, ScreenAverage = (_, _, _, _) => new Rgb(90, 160, 40), ScreenGrid = g => { Array.Fill(g, 120f); return true; } };
            e.Load(p, 0, false);
            var all = new List<Rgb>();
            for (int f = 0; f < 60; f++)
            {
                e.OnKey(f * 7 % 60 + 1, f * .1, one);
                e.Render(f * .1 + .05, one);
                all.AddRange(wide.Frame);
            }
            return all;
        }
        var ids = Effect.All.Where(e => e.Id != PaintEffect.EffectId).ToList();
        var alone = ids.ToDictionary(e => e.Id, e => Play(Fresh(e.Id)));
        var hiddenPairs = new List<string>();
        int pairs = 0;
        foreach (var a in ids)
            foreach (var b in ids)
            {
                if (a == b || (!a.ShowsBelow && !b.ShowsBelow)) continue;
                pairs++;
                var both = Play(Fresh(a.Id), Fresh(b.Id));
                double Share(List<Rgb> x) => both.Zip(x).Count(p => Math.Abs(p.First.R - p.Second.R) + Math.Abs(p.First.G - p.Second.G) + Math.Abs(p.First.B - p.Second.B) > 24) / (double)both.Count;
                if (Share(alone[a.Id]) < .02 || Share(alone[b.Id]) < .02) hiddenPairs.Add($"{a.Id}+{b.Id}");
            }
        Check(hiddenPairs.Count == 0, $"üst üste: {pairs} efekt çiftinde ikisi de görünüyor, hangi sırayla eklenirse eklensin " + string.Join(", ", hiddenPairs));

        var plain = ids.Where(e => e.Peak(LightingEngine.BuildSettings(Fresh(e.Id), e)) > 0).ToList();
        var same = plain.All(e => alone[e.Id].Select((c, n) => (c, n)).All(x =>
        {
            int led = x.n % 60, f = x.n / 60;
            double w = wide.Xs.Max(), h = wide.Ys.Max();
            return e.Id == "starlight" || x.c == e.Compute(f * .1 + .05, wide.Xs[led] / w, wide.Ys[led] / h, led, LightingEngine.BuildSettings(Fresh(e.Id), e));
        }));
        var back = LightClip.Read(Path.Combine(LightClip.Folder, clip + ".klip"))!;
        Check(back.Count == 3 && back.At(.3, .9, 0) is (250, 20, 20) && back.At(1, 1, 1.0 / LightClip.Fps).G > 249 && back.At(0, 0, 3.0 / LightClip.Fps).R > 249 && back.At(0, 0, .5 / LightClip.Fps).R is > 130 and < 140,
            "video: saklanan renkler aynen okunuyor, kareler arası yumuşak, sonunda başa dönüyor");

        // dört köşesi ayrı renkte GIF: ikinci kare yalnızca sağ alt köşeyi değiştiriyor
        string gif = Path.Combine(AppPaths.Data, "deneme.gif");
        File.WriteAllBytes(gif, Convert.FromHexString("47494638396102000200910000FF000000FF000000FFFFFFFF21F90404140000002C0000000002000200000203443405" + "0021F90404140000002C0100010001000100000202440100" + "3B"));
        var fromGif = RaytopusStudio.Core.Input.ClipReader.Read(gif);
        Check(fromGif.Count == 6 && fromGif.At(0, 0, 0) is (255, 0, 0) && fromGif.At(1, 0, 0) is (0, 255, 0) && fromGif.At(0, 1, 0) is (0, 0, 255), $"video: GIF'in kareleri ve süresi doğru ({fromGif.Count} kare)");
        string bad = Path.Combine(AppPaths.Data, "bozuk.mp4");
        File.WriteAllText(bad, "video değil");
        bool refusedClip = false;
        try { RaytopusStudio.Core.Input.ClipReader.Read(bad); } catch (InvalidDataException) { refusedClip = true; }
        File.WriteAllBytes(Path.Combine(LightClip.Folder, "00000000000000ab.klip"), [.. "RCL1"u8, 0xFF, 0xFF, 0xFF, 0x7F, 1, 2, 3]);
        var foreign = new LightLayer { EffectId = VideoEffect.EffectId, Clip = @"\\baska\pay\a" };
        foreign.Normalize();
        Check(refusedClip && LightClip.Find("00000000000000ab") == null && foreign.Clip == null && LightClip.Find(@"..\..\ayarlar") == null, "video: bozuk dosya ve profilden gelen yol kabul edilmiyor");

        Check(plain.Count == 12 && same, "üst üste: tek başına duran efektin görünümü değişmedi");
        eng.Load(new LightingProfile { Layers = { new LightLayer { EffectId = "static", Color1 = "#FF0000" }, new LightLayer { EffectId = "static", Color1 = "#000000" } } }, 0, false);
        eng.Render(1, surfs);
        Check(sa.Frame.All(c => c == Rgb.Black), "üst üste: siyah düz renk altını hâlâ kapatıyor");

        eng.Load(new LightingProfile { Layers = { new LightLayer { EffectId = "static", Color1 = "#FF0000" } } }, 0, false);
        eng.Load(new LightingProfile { Layers = { new LightLayer { EffectId = "static", Color1 = "#0000FF" } } }, 10, crossfade: true);
        eng.Render(10 + LightingEngine.FadeSeconds / 2, surfs);
        var mid = sa.Frame[0];
        eng.Render(10 + LightingEngine.FadeSeconds + 0.05, surfs);
        Check(Math.Abs(mid.R - 128) <= 2 && Math.Abs(mid.B - 128) <= 2 && sa.Frame[0] == new Rgb(0, 0, 255),
            $"profil geçişi yumuşak: yarıda {mid}, sonunda mavi");

        Check(LightingEngine.Blend(new Rgb(100, 0, 0), new Rgb(200, 50, 0), BlendMode.Add, 1) == new Rgb(255, 50, 0), "karışım: topla (taşma 255'te kesilir)");
        Check(LightingEngine.Blend(new Rgb(255, 128, 0), new Rgb(128, 255, 255), BlendMode.Multiply, 1) == new Rgb(128, 128, 0), "karışım: çarp");
        Check(LightingEngine.Blend(new Rgb(10, 200, 0), new Rgb(100, 50, 0), BlendMode.Lighten, 1) == new Rgb(100, 200, 0), "karışım: aydınlat");

        // aynı girdi aynı çıktı, yoksa titrer
        var rnd = new Random(1);
        bool fxOk = true;
        foreach (var fx in Effect.All)
            for (int i = 0; i < 400; i++)
            {
                double t = rnd.NextDouble() * 1000, x = rnd.NextDouble(), y = rnd.NextDouble();
                int seed = rnd.Next(100000);
                var es = new EffectSettings { Speed = 0.1 + rnd.NextDouble() * 2.9 };
                try { if (fx.Compute(t, x, y, seed, es) != fx.Compute(t, x, y, seed, es)) fxOk = false; }
                catch { fxOk = false; }
            }
        Check(fxOk && Effect.All.Select(e => e.Id).Distinct().Count() == Effect.All.Length, $"{Effect.All.Length} efekt: hatasız, belirlenimci, kimlikler benzersiz");

        var old = new AppSettings { EffectId = "fire", Color1 = "#112233", Speed = 2, Brightness = 0.4 };
        old.EnsureProfiles();
        Check(old.Profiles[0].Name == "Benim" && old.Profiles[0].Layers[0].EffectId == "fire" && old.Profiles[0].Brightness == 0.4 &&
              old.ActiveProfile == "Benim" && old.EffectId == null && old.Profiles.Count > 1,
            "eski tek efekt ayarı 'Benim' profiline taşındı, hazır profiller eklendi");
        var fresh = new AppSettings();
        fresh.EnsureProfiles();
        Check(fresh.Profiles.Count == LightingProfile.Presets().Count && fresh.Active == fresh.Profiles[0], "ilk açılışta hazır profiller");

        var sc = Surf("c", 2, 0, 10, 20, 30);
        var ledProf = new LightingProfile
        {
            Layers =
            {
                new LightLayer { EffectId = "static", Color1 = "#FF0000" },
                new LightLayer { EffectId = "static", Color1 = "#00FF00", Targets = { LightLayer.LedKey("c", 1), LightLayer.LedKey("c", 3) } },
                new LightLayer { EffectId = PaintEffect.EffectId, Paint = { [LightLayer.LedKey("c", 0)] = "#0000FF", [LightLayer.LedKey("a", 0)] = "#FFFFFF" } },
            },
        };
        var eng2 = new LightingEngine();
        eng2.Load(ledProf, 0, false);
        eng2.Render(1, new List<LedSurface> { sa, sc });
        Check(sc.Frame[1] == new Rgb(0, 255, 0) && sc.Frame[3] == new Rgb(0, 255, 0) && sc.Frame[2] == new Rgb(255, 0, 0),
            "LED LED hedef: sadece 2. ve 4. LED yeşil");
        Check(sc.Frame[0] == new Rgb(0, 0, 255) && sa.Frame[0] == new Rgb(255, 255, 255) && sa.Frame[1] == new Rgb(255, 0, 0),
            "boya katmanı: boyanan LED'ler kendi renginde, diğerleri alttaki efekti gösteriyor");
        var gradLed = new LightingProfile { Layers = { new LightLayer { EffectId = "gradient", Color1 = "#000000", Color2 = "#FFFFFF", Targets = { LightLayer.LedKey("c", 2), LightLayer.LedKey("c", 3) } } } };
        eng2.Load(gradLed, 0, false);
        eng2.Render(1, new List<LedSurface> { sa, sc });
        Check(sc.Frame[2] == Rgb.Black && sc.Frame[3] == new Rgb(255, 255, 255) && sc.Frame[0] == Rgb.Black,
            "seçili LED'lere uygulanan efektin alanı sadece o LED'leri kapsıyor");
        Check(LightLayer.TryParseLedKey(LightLayer.LedKey(@"Razer|HID: \\?\HID#VID_1532::x", 12), out var pk, out var pi) && pi == 12 && pk.EndsWith("::x"),
            "LED anahtarı, '::' içeren cihaz anahtarlarında da doğru ayrılıyor");
        var json = System.Text.Json.JsonSerializer.Serialize(ledProf.Layers[2]);
        Check(!json.Contains("IsPaint") && json.Contains("Paint"), "boya katmanı ayar dosyasına doğru yazılıyor");
        var lut = LightingEngine.BuildLut(new[] { new ColorStop { Pos = 0, Color = "#000000" }, new ColorStop { Pos = 1, Color = "#FFFFFF" } }, false);
        Check(lut[0] == Rgb.Black && lut[255] == new Rgb(255, 255, 255) && Math.Abs(lut[128].R - 128) <= 1, "renk durakları doğru örnekleniyor");
        var keyMap = KeyNames.BuildMap(new[] { "", "Key: A", "Key: Left Shift", "Key: Up Arrow", "Logo" })!;
        Check(keyMap[0x1E] == 1 && keyMap[0x2A] == 2 && keyMap[0x148] == 3 && keyMap.Count == 3, "LED adları fiziksel tuşlara eşleniyor");
        Check(KeyNames.IcueName(42) == "Key: A" && KeyNames.IcueName(0xB0001) == "", "iCUE klavye LED kimlikleri çözülüyor");

        LedSurface KeySurf() => new() { Key = "k", Ordinal = 3, Xs = new double[] { 0, 16 }, Ys = new double[2], Frame = new Rgb[2], KeyMap = new Dictionary<int, int> { [0x1E] = 1 } };
        var ks1 = KeySurf();
        var ksList = new List<LedSurface> { ks1 };
        var ke = new LightingEngine();
        var kp = new LightingProfile { Layers = { new LightLayer { EffectId = "static", Color1 = "#101010" }, new LightLayer { EffectId = "reactive", Color1 = "#FF0000" } } };
        ke.Load(kp, 0, false);
        Check(ke.NeedsKeys && !ke.NeedsAudio && !ke.NeedsScreen, "tuş dinleme sadece gereken efektte açılıyor");
        ke.Render(5, ksList);
        Check(ks1.Frame[1] == new Rgb(16, 16, 16), "tepki efekti tuşa basılmadan alttaki katmanı gösteriyor");
        ke.OnKey(0x1E, 5, ksList);
        ke.Render(5, ksList);
        Check(ks1.Frame[1] == new Rgb(255, 0, 0) && ks1.Frame[0] == new Rgb(16, 16, 16), "tepki efekti sadece basılan tuşu yakıyor");
        ke.Render(20, ksList);
        Check(ks1.Frame[1] == new Rgb(16, 16, 16), "tepki efekti sönüyor");

        var pe = new LightingEngine();
        var pl = new LightLayer { EffectId = "breathing", Color1 = "#FFFFFF", Start = PlaybackStart.SelectedKeys, StartKeys = { 0x1E }, End = PlaybackEnd.Count, Count = 1, Speed = 1 };
        pe.Load(new LightingProfile { Layers = { pl } }, 0, false);
        var ks2 = KeySurf();
        var ks2List = new List<LedSurface> { ks2 };
        pe.Render(1, ks2List);
        Check(ks2.Frame[0] == Rgb.Black, "oynatma: tuş gelmeden efekt başlamıyor");
        pe.OnKey(0x1E, 2, ks2List);
        pe.Render(2 + 10 / 6.0, ks2List);
        bool playing = ks2.Frame[0].R > 200;
        pe.Render(2 + 10 / 3.0 + .1, ks2List);
        Check(playing && ks2.Frame[0] == Rgb.Black, "oynatma: tuşla başlıyor, sayı dolunca bitiyor");

        var ae = new LightingEngine();
        ae.Load(new LightingProfile { Layers = { new LightLayer { EffectId = "audio-meter" } } }, 0, false);
        var low = new LedSurface { Key = "a", Ordinal = 0, Xs = new double[] { 0, 0 }, Ys = new double[] { 0, 100 }, Frame = new Rgb[2] };
        ae.AudioLevel = .25;
        for (int f = 0; f < 60; f++) ae.Render(f / 30.0, new[] { low });
        Check(ae.NeedsAudio && low.Frame[1] != Rgb.Black && low.Frame[0] == Rgb.Black, "ses ölçer seviyeye göre alttan yükseliyor");
        var se = new LightingEngine { ScreenAverage = (_, _, _, _) => new Rgb(10, 20, 30) };
        se.Load(new LightingProfile { Layers = { new LightLayer { EffectId = "ambient" } } }, 0, false);
        se.Render(1, new[] { low });
        Check(se.NeedsScreen && low.Frame[0] == new Rgb(10, 20, 30), "ekran rengi efekti ortalamayı kullanıyor");
        Check(!se.NeedsScreenGrid, "ortalama renk efekti ızgara istemiyor (yavaş örnekleme)");

        {
            const int gw = 8, gh = 6;
            var screenRgb = new float[gw * gh * 3];
            void Fill(Func<int, int, (float, float, float)> f)
            {
                for (int y = 0; y < gh; y++)
                    for (int x = 0; x < gw; x++)
                    {
                        var (r, g, b) = f(x, y);
                        screenRgb[(y * gw + x) * 3] = r; screenRgb[(y * gw + x) * 3 + 1] = g; screenRgb[(y * gw + x) * 3 + 2] = b;
                    }
            }
            Fill((x, y) => y == 0 ? (0, 255, 0) : x < gw / 2 ? (255, 0, 0) : (0, 0, 255));
            bool hasFrame = false;
            var me = new LightingEngine
            {
                ScreenGridW = gw, ScreenGridH = gh,
                ScreenGrid = dst => { if (!hasFrame) return false; screenRgb.CopyTo(dst, 0); return true; },
            };
            var mirror = new LightLayer { EffectId = ScreenMirrorEffect.EffectId, Params = { ["sat"] = 0 } };
            me.Load(new LightingProfile { Layers = { mirror } }, 0, false);
            Check(me.NeedsScreen && me.NeedsScreenGrid, "yansıtma hızlı ekran ızgarası istiyor");

            // sol orta, sağ orta, üst orta
            var ms = new LedSurface { Key = "m", Ordinal = 0, Xs = new double[] { 0, 100, 50 }, Ys = new double[] { 60, 60, 0 }, Frame = new Rgb[3] };
            var msList = new[] { ms };
            me.Render(0, msList);
            Check(ms.Frame.All(c => c == Rgb.Black), "yansıtma: kare gelmeden LED'ler kapalı");
            hasFrame = true;
            me.Render(.03, msList);
            Check(ms.Frame[0] == new Rgb(255, 0, 0) && ms.Frame[1] == new Rgb(0, 0, 255) && ms.Frame[2].G == 255,
                $"yansıtma: her LED ekranda kendi konumunu alıyor ({ms.Frame[0]}, {ms.Frame[1]}, {ms.Frame[2]})");

            // ilk karede tam beyaz olmamalı
            Fill((_, _) => (255, 255, 255));
            me.Render(.06, msList);
            bool partial = ms.Frame[0] != new Rgb(255, 255, 255) && ms.Frame[0].G > 0;
            for (int f = 0; f < 120; f++) me.Render(.06 + f / 30.0, msList);
            Check(partial && ms.Frame[0] == new Rgb(255, 255, 255), "yansıtma: geçişler yumuşatılıyor ve hedefe ulaşıyor");

            var (ex, ey) = ScreenMirrorEffect.MapPoint(.1, .5, 1);
            var (tx, ty) = ScreenMirrorEffect.MapPoint(.5, .2, 1);
            var (cx, cy) = ScreenMirrorEffect.MapPoint(.3, .7, 0);
            Check(ex == ScreenMirrorEffect.EdgeDepth && ey == .5 && ty == ScreenMirrorEffect.EdgeDepth && tx == .5 && cx == .3 && cy == .7,
                "yansıtma: kenar modu en yakın kenara, konum modu aynen eşliyor");

            Check(ScreenMirrorEffect.Saturate(128, 128, 128, 1) == new Rgb(128, 128, 128)
                && ScreenMirrorEffect.Saturate(200, 100, 100, 1).R > 200 && ScreenMirrorEffect.Saturate(250, 0, 0, 1).R == 255,
                "yansıtma: canlılık griyi bozmuyor, rengi taşırmadan artırıyor");

            var mrt = System.Text.Json.JsonSerializer.Deserialize<LightingProfile>(
                System.Text.Json.JsonSerializer.Serialize(new LightingProfile { Layers = { new LightLayer { EffectId = ScreenMirrorEffect.EffectId, Params = { ["edge"] = 1 } } } }, AppSettings.JsonOptions), AppSettings.JsonOptions)!;
            Check(Effect.ById(mrt.Layers[0].EffectId) is ScreenMirrorEffect
                && LightingEngine.BuildSettings(mrt.Layers[0], Effect.ById(ScreenMirrorEffect.EffectId)).EdgeMode == 1,
                "yansıtma: efekt ve kenar modu profilde saklanıyor");
        }
        var roundTrip = System.Text.Json.JsonSerializer.Deserialize<LightingProfile>(System.Text.Json.JsonSerializer.Serialize(kp, AppSettings.JsonOptions), AppSettings.JsonOptions)!;
        Check(roundTrip.Layers[1].EffectId == "reactive" && roundTrip.Layers.Count == 2, "profil dışa/içe aktarma biçimi çalışıyor");
    }
}
