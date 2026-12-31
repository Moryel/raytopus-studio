using System.Text.RegularExpressions;
using static System.FormattableString;

namespace RaytopusStudio.Core.Maps;

// ışığın geçtiği yer, Width 0 ise yolun içi dolar
// Words: adında bunlar geçen LED buraya gider, Main: adı yerini söylemeyen LED'ler buraya dizilir, Extra: yalnızca adıyla gelen
public sealed record LightSpot(string Path, double Width = 0, string? Words = null, bool Main = false, bool Extra = false);

// modeli bilinmeyen ürünün biçimi; ölçüler mm, Hint ürünün adında aranır
public sealed record GenericForm(DeviceType Type, string File, double Width, double Height, string Body, params LightSpot[] Lights)
{
    public string? Hint { get; init; }
    public string? Recess { get; init; }
    public string? Panel { get; init; }
    public string? Detail { get; init; }
    public (double X, double Y, double R)[] Fans { get; init; } = Array.Empty<(double, double, double)>();
    // ışık geçiren yeri olmayan LED'ler bu alana dizilir
    public (double X, double Y, double W, double H)? Dots { get; init; }
    // ışıkları solda ve sağda ayrı
    public bool Pair { get; init; }
    // daha çok LED'i olan ürün türünün yaygın biçiminde çizilir
    public int Most { get; init; } = int.MaxValue;

    public string Title => File switch
    {
        "genel-fan" => T("fan (generic drawing)"),
        "genel-monitor" => T("monitor (generic drawing)"),
        _ => Type switch
        {
            DeviceType.Mouse => T("mouse (generic drawing)"),
            DeviceType.Mousemat => T("mousepad (generic drawing)"),
            DeviceType.Gpu => T("graphics card (generic drawing)"),
            DeviceType.Motherboard => T("motherboard (generic drawing)"),
            DeviceType.Cooler => T("cooler (generic drawing)"),
            DeviceType.Headset => T("headset (generic drawing)"),
            DeviceType.Microphone => T("microphone (generic drawing)"),
            DeviceType.Speaker => T("speaker (generic drawing)"),
            DeviceType.Gamepad => T("gamepad (generic drawing)"),
            DeviceType.Case => T("PC case (generic drawing)"),
            DeviceType.HeadsetStand => T("headset stand (generic drawing)"),
            DeviceType.Light => T("light (generic drawing)"),
            DeviceType.Storage => T("drive (generic drawing)"),
            DeviceType.Accessory => T("receiver (generic drawing)"),
            _ => T("device (generic drawing)"),
        },
    };
}

public static class GenericForms
{
    static string Box(double x, double y, double w, double h, double r) => Invariant(
        $"M{x + r},{y} H{x + w - r} A{r},{r} 0 0 1 {x + w},{y + r} V{y + h - r} A{r},{r} 0 0 1 {x + w - r},{y + h} H{x + r} A{r},{r} 0 0 1 {x},{y + h - r} V{y + r} A{r},{r} 0 0 1 {x + r},{y} Z");
    static string Disc(double x, double y, double r) => Invariant($"M{x},{y - r} A{r},{r} 0 0 1 {x},{y + r} A{r},{r} 0 0 1 {x},{y - r} Z");
    static string Join(params string[] paths) => string.Join(" ", paths);
    // üst üste binen parçalar ayrı ayrı çizilir
    static string Split(params string[] paths) => string.Join("|", paths);

    static LightSpot Logo(double x, double y, double r) => new(Disc(x, y, r), Words: "logo|center|centre");
    static LightSpot Wheel(double x, double y, double apart = 4.4, double half = 10) =>
        new(Invariant($"M{x - apart},{y - half} V{y + half} M{x + apart},{y - half} V{y + half}"), 2, "wheel|scroll|tekerle");
    static string WheelBox(double x, double y) => Box(x - 3.5, y - 12.6, 7, 25.2, 3);

    // başparmağın altındaki on iki tuş
    static readonly string ThumbKeys = string.Join(" ", Enumerable.Range(0, 12).Select(k => Invariant($"M{8.5 + k % 3 * 6 + new[] { 2.6, .6, .2, 2.6 }[k / 3]},{43.2 + k / 3 * 12.6} v3.4")));

    const string Hood = "M1,6 H42 L50,14 V126 L46,130 V150 L42,154 H1 Z";
    const string Band = "M19,112 C6,38 46,3 86,3 C126,3 166,38 153,112 L142,108 C151,48 117,16 86,16 C55,16 21,48 30,108 Z";
    const string Band26 = "M19,138 C6,64 46,29 86,29 C126,29 166,64 153,138 L142,134 C151,74 117,42 86,42 C55,42 21,74 30,134 Z";
    const string LeftEar = "M37,60 C31.4,44 33.4,20 38.4,4.4 C39.4,1.6 42.4,1.2 44.6,3 C53,10 64,20.6 72,33 C60,36 46,46 37,60 Z", RightEar = "M135,60 C140.6,44 138.6,20 133.6,4.4 C132.6,1.6 129.6,1.2 127.4,3 C119,10 108,20.6 100,33 C112,36 126,46 135,60 Z";
    const string Bulb = "M32,2 C49,2 62,15 62,32 C62,47 52,55 47.6,68 L47,71.4 H17 L16.4,68 C12,55 2,47 2,32 C2,15 15,2 32,2 Z";

    static LightSpot Bars(double x0, double y0, double x1, double y1) =>
        new(string.Join(" ", Enumerable.Range(0, 3).Select(i => Invariant($"M{x0},{y0 + i * 11.6} L{x1},{y1 + i * 11.6}"))), 4.4, "i/o|cover|shield|vrm|cpu", Main: true);
    const string Board = "chipset|pch|southbridge|pcie|audio";

    static GenericForm Atx(string file) => new(DeviceType.Motherboard, file, 244, 305, Box(0, 0, 244, 305, 3), new(Box(153.9, 189.9, 68.8, 58.2, 2.8), 2.2, Board, Main: true), Bars(13, 52, 37, 44))
    {
        Recess = Join(Box(170, 10, 6, 134, 1.5), Box(180, 10, 6, 134, 1.5), Box(190, 10, 6, 134, 1.5), Box(200, 10, 6, 134, 1.5), Box(42, 178, 90, 8, 1.5), Box(42, 240, 90, 8, 1.5)),
        Panel = Join(Hood, Box(108, 66, 60, 52, 2), Box(148, 184, 80.6, 70, 4)), Dots = (54, 286, 180, 16),
    };

    static readonly GenericForm ThreeFans = new(DeviceType.Gpu, "genel-ekran-karti", 300, 130, Box(0, 0, 300, 130, 8), new LightSpot("M70,11 H230", 7, Main: true)) { Fans = new[] { (54.0, 68.0, 43.0), (150, 68, 43), (246, 68, 43) } };

    // aynı türde adı tutan ilk biçim, hiçbiri tutmazsa Hint'i olmayan
    public static readonly GenericForm[] All =
    {
        new(DeviceType.Mouse, "genel-fare-cok", 84, 122, "M42,0 C58,-1 71,5 74,18 C76,30 74,42 75,54 C76,66 81,76 81,90 C81,108 68,122 50,122 C34,122 24,118 16,108 C8,99 3,90 2,76 C1,60 3,44 8,34 C14,22 18,2 42,0 Z",
            Logo(50, 94, 7.6), Wheel(47, 32), new(ThumbKeys, 1.8, "numpad|side|thumb", Main: true))
        {
            Hint = "naga|scimitar|g600|aerox 9|m908|mmo|spatha", Panel = WheelBox(47, 32), Detail = "M47,1 V18 M27,58 C34,62.6 40,64.6 47,64.6 C57,64.6 67,60 75,53",
            Recess = "M12,35 C16,33 21,33.6 25.6,36 C27,37 27.6,38.4 27.6,40 C26,56 26.4,74 29,88 C29.4,90.4 28.8,92 27,93.4 C23,96.6 19,98.4 15,98.6 C8,92 4.4,84 3.6,74 C3,60 5,46 12,35 Z",
        },
        new(DeviceType.Mouse, "genel-fare-delikli", 64, 122, "M32,0 C49,0 59,7 61,24 C62,38 59.6,50 60.6,62 C62,78 65,88 62.6,99 C59,114 48,122 32,122 C16,122 5,114 1.4,99 C-1,88 2,78 3.4,62 C4.4,50 2,38 3,24 C5,7 15,0 32,0 Z",
            new("M23.8,86.2 H40.2 V101.8 H23.8 Z", Words: "logo", Main: true), Wheel(32, 31.4))
        { Most = 20, Hint = @"model [oid]\b|mm7[123][01]?\b|aerox|haste|edge air|storm|reaping|m4 air", Panel = WheelBox(32, 31.4), Detail = "M32,1 V18 M3,56 C14,61.4 24,63 32,63 C40,63 50,61.4 61,56" },
        new(DeviceType.Mouse, "genel-fare-bilye", 98, 134, "M56,0 C74,-1 87,6 90,22 C92,36 90.6,48 92,62 C93.6,78 97,88 95.6,101 C93,122 76,134 55,134 C29,134 9,124 3,102 C-1,86 0,68 7,54 C14,42 20,36 23,26 C28,9 38,1 56,0 Z",
            Logo(60, 104, 7.6), Wheel(58, 33), new(Disc(22.6, 79, 17.6), 1.6, Main: true))
        { Hint = "trackball|ergo|m57[05]|orbit", Panel = Join(WheelBox(58, 33), Disc(22.6, 79, 15.4)), Detail = "M58,1 V18 M34,58 C42,64.6 50,67 58,67 C69,67 81,63 91,57" },
        new(DeviceType.Mouse, "genel-fare", 68, 126, "M34,0 C52,0 62,8 64,26 C65,42 63,52 64,66 C66,84 68,92 66,102 C62,118 50,126 34,126 C18,126 6,118 2,102 C0,92 2,84 4,66 C5,52 3,42 4,26 C6,8 16,0 34,0 Z",
            Logo(34, 98, 7.5), Wheel(34, 32, 5, 11), new("M6,40 C6,52 7,58 6,68 C4,84 2.5,92 4.5,101 C8,116 20,124 34,124 C48,124 60,116 63.5,101 C65.5,92 64,84 62,68 C61,58 62,52 62,40", 3, Main: true),
            new(Disc(34, 72, 4), Words: "dpi", Extra: true), new(Disc(34, 84, 4), Words: "battery|profile", Extra: true))
        {
            Hint = @"viper|g pro|g203|g303|g90[03]|sensei|impact|pugio|lancehead|diamondback|abyssus|cobra|katar|m55|m75|surge|raid|rival (3|100|105|106|110)\b|burst|kova|orochi|hyperflux|evolve|patriot|tuf gaming m[35]",
            Panel = Box(30, 19, 8, 26, 3), Detail = "M34,1 V17 M34,47 V60 M5,58 C16,63 25,65 34,65 C43,65 52,63 63,58",
        },
        new(DeviceType.Mouse, "genel-fare-sag", 76, 126, "M37,0 C53,-1 66,5 69,20 C71,34 69.6,46 70.6,58 C71.6,70 75,80 74.6,92 C73.6,112 61,126 42,126 C22,126 7,117 3.6,98 C1.6,86 0.6,78 1.4,66 C2.4,54 5,46 5.6,34 C7,12 17,1 37,0 Z",
            new(Disc(40, 97, 6.6), 2.4, "logo"), Wheel(38, 32), new("M12,108 C20,119 30,123.4 42,123.4 C56,123.4 67,114 70,98", 2.4, Main: true))
        { Panel = WheelBox(38, 32), Detail = "M38,1 V18 M8,54 C18,60 30,64.6 38,64.6 C48,64.6 58,60 69,52" },

        new(DeviceType.Mousemat, "genel-mousepad-genis", 800, 300, Box(0, 0, 800, 300, 16),
            new LightSpot("M44,3.8 H16.6 A12.8,12.8 0 0 0 3.8,16.6 V283.4 A12.8,12.8 0 0 0 16.6,296.2 H783.4 A12.8,12.8 0 0 0 796.2,283.4 V16.6 A12.8,12.8 0 0 0 783.4,3.8 H118", 4.4, Main: true))
        { Hint = "xl|extended|strider|mm700|wide|desk ?mat", Recess = Box(8, 8, 784, 284, 9), Panel = Box(44, 0, 74, 18, 5) },
        new(DeviceType.Mousemat, "genel-mousepad", 355, 255, Box(0, 0, 355, 255, 14), new LightSpot("M3.5,16 V239 A12.5,12.5 0 0 0 16,251.5 H339 A12.5,12.5 0 0 0 351.5,239 V16", 4.5, Main: true)) { Recess = Box(8, 8, 339, 239, 8) },

        new(DeviceType.Gpu, "genel-ekran-karti-blok", 268, 142, Split("M2,10 H266 V134 H214 V138 H110 V142 H28 V138 H24 V134 H2 Z", "M94,3 L97,0 H159 L162,3 V27 L159,30 H97 L94,27 Z"), new LightSpot("M18,115.6 H181 L197,99.6 V42", 3.4, Main: true))
        { Hint = @"hydro copper|waterforce wb|sea hawk ek|\bek\b|poseidon", Panel = "M12,20 H92 V32 H164 V20 H186 L204,38 V104 L186,122 H12 Z", Recess = Join(Disc(112, 15, 9.6), Disc(144, 15, 9.6)) },
        new(DeviceType.Gpu, "genel-ekran-karti-sivi", 306, 130, "M8,0 H262 L274,12 V118 L262,130 H8 L0,122 V8 Z", new LightSpot("M84,14 L45,112 M99,14 L60,112", 3.6, Main: true))
        { Hint = @"hybrid|\blc\b|liquid|waterforce|sea hawk|neptune|k\|ngp\|n|kingpin", Panel = "M274,41 H306 V53 H274 Z M274,65 H306 V77 H274 Z", Fans = new[] { (212.0, 65.0, 46.0) } },
        new(DeviceType.Gpu, "genel-ekran-karti-beyaz", 312, 136, Box(0, 0, 312, 136, 15), new LightSpot("M24,13.4 H196 L203,19.4 H288", 3.4, Main: true))
        { Hint = @"white|\bice\b|aero\b|vision|ultra w\b|\beva\b|gundam|pure|snow", Fans = new[] { (55.0, 72.0, 44.0), (156, 72, 44), (257, 72, 44) } },
        new(DeviceType.Gpu, "genel-ekran-karti-halka", 320, 132, "M0,12 L12,0 H84 L92,6 H228 L236,0 H308 L320,12 V120 L308,132 H236 L228,126 H92 L84,132 H12 L0,120 Z", new LightSpot(Join(Disc(57, 66, 45.6), Disc(160, 66, 45.6), Disc(263, 66, 45.6)), 3.2, Main: true))
        { Hint = @"aorus|gamerock|igame|amp\b|gigabyte.*gaming oc(?! 8g)|phoenix|toxic|nitro", Fans = new[] { (57.0, 66.0, 43.0), (160, 66, 43), (263, 66, 43) } },
        ThreeFans with { Hint = "trio|suprim|strix|ftw3|xc3|triple|tri[ -]?x|xlr8" },
        new(DeviceType.Gpu, "genel-ekran-karti-cift", 240, 126, "M9,0 H231 L240,9 V117 L231,126 H9 L0,117 V9 Z", new LightSpot("M90,8.4 H107.6 L132.4,117.6 H150", 3.4, Main: true))
        { Hint = @"gaming (x|z)( \d+g)?$|gaming x(?! ?slim)|twin|dual|\bko\b|armor|windforce|gaming oc 8g|xc (black|ultra|gaming)|phantom gaming|eagle|gt?x 1[06]\d\d|rtx \d0[56]0\b|rx (5\d\d|[679][56]00|7600|9060)\b", Fans = new[] { (60.6, 64.0, 49.0), (179.4, 64, 49) } },
        ThreeFans,

        new(DeviceType.Motherboard, "genel-anakart-itx", 170, 170, Box(0, 0, 170, 170, 3), Bars(11, 42, 32, 35), new("M55,148.6 H90", 2.8, Board, Main: true))
        {
            Hint = @"itx|impact|-i\b|[abhxz]\d{2,3}e?i\b", Panel = Join("M1,4 H36 L43,11 V98 L39,102 V106 L35,110 H1 Z", Box(62, 46, 60, 52, 2), Box(40, 127, 92, 27.6, 3)),
            Recess = Join(Box(140, 4, 6, 134, 1.5), Box(150, 4, 6, 134, 1.5), Box(33, 157, 90, 8, 1.5)), Dots = (44, 154, 96, 14),
        },
        new(DeviceType.Motherboard, "genel-anakart-matx", 244, 244, Box(0, 0, 244, 244, 3), new(Box(165.9, 183.9, 54.2, 34.2, 2.8), 2.2, Board, Main: true), Bars(13, 52, 37, 44))
        {
            Hint = @"[abhxzwq]\d{2,3}e?m\b|mortar|\bgene\b|-g\b", Panel = Join("M1,6 H42 L50,14 V126 L46,130 V146 L42,150 H1 Z", Box(108, 66, 60, 52, 2), Box(160, 178, 66, 46, 4)),
            Recess = Join(Box(190, 10, 6, 134, 1.5), Box(200, 10, 6, 134, 1.5), Box(210, 10, 6, 134, 1.5), Box(220, 10, 6, 134, 1.5), Box(42, 179, 90, 8, 1.5), Box(42, 219, 90, 8, 1.5)), Dots = (54, 228, 170, 14),
        },
        Atx("genel-anakart-beyaz") with { Hint = @"strix [a-z]\d+e?-a\b|prime .*-(p|a|pro)\b|aero|vision|steel legend|\bice\b|white" },
        Atx("genel-anakart"),

        // yanlardan ışığın geçtiği çubuk önden görünüşte; üstten görünüşün resmi -ust ile biter
        new(DeviceType.Dram, "genel-ram-tarak", 138, 46, "M1.6,12 H136.6 V37 L133.6,40 H4.6 L1.6,37 Z", new LightSpot("M2.4,9 H135.8", 10, Main: true)) { Hint = "trident z|dominator|predator|toughram", Recess = "M2.5,40 H135.8 V46 H73.4 V42.6 H71 V46 H2.5 Z" },
        new(DeviceType.Dram, "genel-ram-beyaz", 138, 46, "M1.6,8 H136.6 V37 L133.6,40 H4.6 L1.6,37 Z", new LightSpot("M1.6,5.5 H136.6", 8.2, Main: true)) { Hint = "white|silver", Recess = "M2.5,40 H135.8 V46 H73.4 V42.6 H71 V46 H2.5 Z" },
        new(DeviceType.Dram, "genel-ram", 138, 46, "M1.6,8 H136.6 V37 L133.6,40 H4.6 L1.6,37 Z", new LightSpot("M1.6,5.5 H136.6", 8.2, Main: true)) { Recess = "M2.5,40 H135.8 V46 H73.4 V42.6 H71 V46 H2.5 Z" },

        new(DeviceType.Cooler, "genel-fan", 120, 120, Box(0, 0, 120, 120, 9), new(Disc(60, 60, 56.6), 4, Main: true), new(Disc(60, 60, 10.5), 2.6, "logo|center|centre|inner")) { Hint = @"\bfans?\b|riing|aspect|uni hub|aer|light wings", Fans = new[] { (60.0, 60.0, 52.6) } },
        new(DeviceType.Cooler, "genel-sogutucu-kare", 116, 92, Box(0, 6, 82, 80, 12), new(Box(5.2, 11.2, 71.6, 69.6, 7.7), 3.6, Main: true), new(Disc(41, 46, 14.1), 1.8, "logo|center|centre"))
        { Hint = @"h60i|h80i|h1[0157]0i|h115i|hydro|hanbo|waterforce|\blc\b", Panel = "M82,28 H116 V40 H82 Z M82,52 H116 V64 H82 Z", Recess = Box(8.2, 14.2, 65.6, 63.6, 5.6) },
        new(DeviceType.Cooler, "genel-sogutucu-cift", 128, 146, Box(0, 0, 128, 146, 2), new LightSpot("M16,60.5 H112 M16,86.5 H112", 3.6, Main: true)) { Hint = "assassin|nh-d15|fuma|dark rock|peerless|phantom spirit", Panel = Join(Box(5, 3, 118, 40, 3), Box(5, 103, 118, 40, 3)) },
        new(DeviceType.Cooler, "genel-sogutucu-kule", 124, 158, Split(Box(0, 0, 124, 131, 2), Box(28, 144, 68, 13, 1.4)), new(Disc(62, 71, 57.2), 3.2, Main: true), new("M12,4.7 H112", 2.6, "logo|top|bar"))
        { Hint = @"hyper 212|h7 quad|atc ?800|cryorig|tower|ak\d{3}|gammaxx|se-?\d{3}", Fans = new[] { (62.0, 71.0, 54.8) } },
        new(DeviceType.Cooler, "genel-sogutucu-alcak", 122, 114, Box(10, 0, 112, 114, 3), new(Disc(66, 57, 45.9), 3.2, Main: true), new(Disc(66, 57, 8.7), 2.2, "logo|center|centre")) { Hint = "wraith|low ?profile|nh-l|stealth|spire|prism", Fans = new[] { (66.0, 57.0, 43.5) } },
        new(DeviceType.Cooler, "genel-sogutucu", 86, 86, Disc(43, 43, 43), new(Disc(43, 43, 36.9), 6.6, Main: true), new(Disc(43, 43, 12.5), 2.2, "logo|center|centre")) { Panel = Disc(43, 43, 32) },

        new(DeviceType.Headset, "genel-kulaklik-kedi", 172, 210, Split(LeftEar, RightEar, Band26, Box(6, 118, 56, 88, 26), Box(110, 118, 56, 88, 26)),
            new(Box(9.5, 121.5, 49, 81, 22.5), 3.6, Main: true), new(Box(113.5, 121.5, 49, 81, 22.5), 3.6, Main: true),
            new("M37.6,44 C36.4,32 38.4,19 41.6,10.2 C48.4,16 57,24.4 61.8,30.8 C52,33 43.6,38 37.6,44 Z", Main: true), new("M134.4,44 C135.6,32 133.6,19 130.4,10.2 C123.6,16 115,24.4 110.2,30.8 C120,33 128.4,38 134.4,44 Z", Main: true),
            Logo(34, 162, 9.8), Logo(138, 162, 9.8))
        { Hint = "kitty", Pair = true, Panel = Join(Box(13, 125, 42, 74, 19), Box(117, 125, 42, 74, 19)) },
        new(DeviceType.Headset, "genel-kulaklik-aski", 172, 190, Split("M29.8,118 C18,44 47,1.8 86,1.8 C125,1.8 154,44 142.2,118 L135.8,118 C146,48 119,8.2 86,8.2 C53,8.2 26,48 36.2,118 Z", Disc(34, 142, 33.8), Disc(138, 142, 33.8)),
            new(Disc(34, 142, 27.6), 3.6, Main: true), new(Disc(138, 142, 27.6), 3.6, Main: true))
        { Hint = "arctis|g733|g535|hs80", Pair = true, Panel = Join(Disc(34, 142, 25), Disc(138, 142, 25)), Detail = "M36,78 C42,42 62,25 86,25 C110,25 130,42 136,78" },
        new(DeviceType.Headset, "genel-kulaklik", 172, 184, Split(Band, Box(6, 92, 56, 88, 26), Box(110, 92, 56, 88, 26)),
            Logo(34, 136, 9.8), Logo(138, 136, 9.8), new(Box(9.5, 95.5, 49, 81, 22.5), 3.6, Main: true), new(Box(113.5, 95.5, 49, 81, 22.5), 3.6, Main: true))
        { Pair = true, Panel = Join(Box(13, 99, 42, 74, 19), Box(117, 99, 42, 74, 19)) },

        new(DeviceType.Microphone, "genel-mikrofon-govde", 96, 172, Split(Box(27, 1, 42, 126, 15), Box(10, 156, 76, 15, 7.5)), new LightSpot("M48,14 V61 M48,67 V114", 38, Main: true))
        { Hint = "quadcast|duocast|solocast|yeti", Panel = Box(44, 134, 8, 22, 0), Detail = "M14,50 V116 C14,128 22,134 34,134 H62 C74,134 82,128 82,116 V50" },
        new(DeviceType.Microphone, "genel-mikrofon-top", 88, 134, Split(Disc(44, 43, 42.6), Box(12, 116, 64, 17, 8.5)), new(Disc(44, 43, 33.6), 3.6, Main: true), new("M18,127.7 H70", 3.4, "base|stand", Main: true))
        { Hint = "emote|snowball|seiren mini|ball", Panel = Box(38, 86, 12, 30, 0), Recess = Disc(44, 43, 31) },
        new(DeviceType.Microphone, "genel-mikrofon", 80, 150, Split(Box(24, 0, 32, 86, 16), Box(8, 134, 64, 14, 7)), new("M24.5,53.5 H55.5", 4.6, Main: true), new("M10,145.1 H70", 3, "base|stand", Main: true))
        { Panel = Box(37, 86, 6, 48, 0), Recess = Box(28, 4, 24, 44, 12) },

        new(DeviceType.Speaker, "genel-hoparlor-cubuk", 320, 60, Split(Box(10, 46, 300, 6, 3), Box(0, 0, 320, 47, 13)), new LightSpot("M14,50.3 H306", 3.4, Main: true)) { Hint = @"leviathan|sound ?bar|katana|pixelbar|\bbar\b", Recess = Box(13, 3.4, 294, 40.2, 5), Panel = Join(Box(26, 52, 32, 7, 2), Box(262, 52, 32, 7, 2)) },
        new(DeviceType.Speaker, "genel-hoparlor-ikili", 236, 160, Split(Disc(52, 52, 52), Disc(184, 52, 52), Box(14, 142, 76, 16, 8), Box(146, 142, 76, 16, 8)),
            new("M19,153.2 H85", 3.2, Main: true), new("M151,153.2 H217", 3.2, Main: true))
        { Hint = "nommo|g560|pebble|gigaworks|companion", Pair = true, Panel = Join(Box(44, 104, 16, 38, 0), Box(176, 104, 16, 38, 0)), Recess = Join(Disc(52, 52, 39), Disc(184, 52, 39)) },
        new(DeviceType.Speaker, "genel-hoparlor", 110, 180, Box(0, 0, 110, 180, 8), new LightSpot(Disc(55, 118, 42.5), 3.6, Main: true)) { Recess = Join(Disc(55, 46, 22), Disc(55, 118, 40)), Panel = Disc(55, 118, 16) },

        new(DeviceType.Case, "genel-kasa-cam", 216, 230, Split(Box(14, 222, 24, 8, 2), Box(178, 222, 24, 8, 2), Box(0, 0, 216, 224, 5)), new LightSpot(Join(Disc(174.3, 45.3, 31.4), Disc(174.3, 113.9, 31.4), Disc(174.3, 182.5, 31.4)), 2.2, Main: true))
        { Hint = "o11|glass|crystal|1000d|evolv|lift", Recess = Box(5, 6, 206, 212, 2.4), Fans = new[] { (174.3, 45.3, 29.2), (174.3, 113.9, 29.2), (174.3, 182.5, 29.2) } },
        new(DeviceType.Case, "genel-kasa-kup", 156, 160, Split(Box(14, 150, 24, 9, 2), Box(118, 150, 24, 9, 2), Box(0, 0, 156, 152, 9)), new LightSpot("M12,118 H144", 3.4, Main: true)) { Hint = @"mini|itx|nano|nr200|\bh1\b|cube|steam machine", Recess = Box(7, 7, 142, 100, 5) },
        new(DeviceType.Case, "genel-kasa-cizgi", 110, 230, Split(Box(8, 222, 24, 8, 2), Box(78, 222, 24, 8, 2), Box(0, 0, 110, 224, 5)), new LightSpot("M74,15 L58,112 L74,217", 3, Main: true))
        { Hint = "omega|omen|spec|h510|h710", Panel = "M5,14 H68 L52,112 L68,218 H5 Z", Recess = "M80,14 H105 V218 H80 L64,112 Z" },
        new(DeviceType.Case, "genel-kasa", 110, 230, Split(Box(8, 222, 20, 8, 2), Box(82, 222, 20, 8, 2), Box(0, 0, 110, 224, 4)), new LightSpot(Join(Disc(55, 48, 29.9), Disc(55, 116, 29.9), Disc(55, 184, 29.9)), 3.4, Main: true))
        { Recess = Box(6, 14, 98, 204, 3), Fans = new[] { (55.0, 48.0, 27.4), (55, 116, 27.4), (55, 184, 27.4) } },

        new(DeviceType.Gamepad, "genel-oyun-kolu", 150, 104, "M38,6 C52,2 60,10 75,10 C90,10 98,2 112,6 C128,10 137,30 143,56 C148,78 150,96 138,101 C126,105 118,88 108,74 C102,67 95,66 75,66 C55,66 48,67 42,74 C32,88 24,105 12,101 C0,96 2,78 7,56 C13,30 22,10 38,6 Z",
            Logo(75, 25, 5.2), new("M46,69 C52,60.6 60,61 75,61 C90,61 98,60.6 104,69", 2.4, "bar|strip", Main: true))
        { Recess = Join(Disc(37, 32, 9), Disc(94, 56, 9), Disc(56, 56, 10), Disc(113, 32, 14)) },
        new(DeviceType.HeadsetStand, "genel-stand", 110, 250, Split(Box(48, 6, 14, 206, 4), Box(3, 208, 104, 42, 12)), new("M11,242.4 H99", 3.6, Main: true), Logo(55, 226, 6.2))
        { Panel = "M14,30 C24,8 40,1 55,1 C70,1 86,8 96,30 C98,35 90,38 87,33 C79,20 68,15 55,15 C42,15 31,20 23,33 C20,38 12,35 14,30 Z" },
        new(DeviceType.Light, "genel-ampul", 64, 112, "M32,2 C49,2 62,15 62,32 C62,47 52,55 47.6,68 C46.4,72 46,78 46,84 H18 C18,78 17.6,72 16.4,68 C12,55 2,47 2,32 C2,15 15,2 32,2 Z", new LightSpot(Bulb, Main: true))
        { Panel = "M18,82 H46 V102 C45,106 40,108 38,111 H26 C24,108 19,106 18,102 Z" },
        new(DeviceType.Storage, "genel-disk", 100, 70, Box(0, 0, 100, 70, 4), new LightSpot("M13,55.5 H87", 4.4, Main: true)) { Panel = Box(12, 14, 46, 30, 1.6) },
        new(DeviceType.Accessory, "genel-alici", 15, 24, Split(Box(1.5, 0, 12, 12, 1), Box(0, 10, 15, 14, 3))),
        new(DeviceType.Unknown, "genel-monitor", 300, 224, Split(Box(0, 0, 300, 176, 3.4), "M88,218 L96,211 H204 L212,218 V221 L210,223 H90 L88,221 Z"), new LightSpot("M94,170.6 H206", 4.4, Main: true))
        { Hint = @"\bAW\d{4}|\bPG\d{2}|\bXG\d{2}|\bVG\d{2}|odyssey|ultragear|\bGM(27|34)|\bFI\d{2}|monitor|optix|27GN", Recess = Box(3, 3, 294, 162, 1.2), Panel = "M136,176 H164 L168,211 H132 Z" },
        new(DeviceType.Unknown, "genel-aygit", 100, 64, Box(0, 0, 100, 64, 6)) { Recess = Box(10, 24, 80, 16, 3), Dots = (12, 25, 76, 14) },
    };

    public static GenericForm For(RgbDevice d)
    {
        // USB alıcısının ışığı olmaz, ışığı olan aksesuar başka bir şeydir
        var type = d.Type == DeviceType.Accessory && d.ColorCount > 0 || !Array.Exists(All, f => f.Type == d.Type) ? DeviceType.Unknown : d.Type;
        return All.First(f => f.Type == type && (f.Hint == null || d.ColorCount <= f.Most && Is(d.Name, f.Hint)));
    }

    public static bool Is(string name, string words) => Regex.IsMatch(name, words, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
