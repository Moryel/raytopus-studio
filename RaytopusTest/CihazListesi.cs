using System.IO;
using System.Runtime.CompilerServices;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Native;

// depodaki DEVICES.md buradan yazılır: RaytopusTest.exe liste
static class CihazListesi
{
    public static string Dosya([CallerFilePath] string test = "")
    {
        string kok = Path.GetDirectoryName(Path.GetDirectoryName(test)!)!, depo = Path.Combine(kok, "yayin", "depo");
        return Path.Combine(Directory.Exists(depo) ? depo : kok, "DEVICES.md");
    }

    static string Brand(string name) => new[] { "Cooler Master", "Turtle Beach", "Lian Li" }.FirstOrDefault(b => name.StartsWith(b + " ", StringComparison.Ordinal)) ?? name.Split(' ')[0];

    static string Settings(ILightModel m) => m switch
    {
        SteelSeriesModel { Settings: { } s } => s.Battery != 0 ? "DPI, polling rate, battery" : "DPI, polling rate",
        RogMouseModel { Dpi: not null } => "DPI, polling rate",
        RazerModel r when RazerModel.MaxDpi(r.Pid) != null => "DPI",
        _ => "–",
    };

    // ekran kartlarının kimliği PCI
    static bool Card(ILightModel m) => m.UsbId.Length > 9;
    static string Name(ILightModel m) => Card(m) ? m.Name : m.Family;

    public static string Yaz()
    {
        string eski = Language.Current;
        Language.Set("en");
        try { return Metin(); }
        finally { Language.Set(eski); }
    }

    static string Metin()
    {
        var cards = SupportedProducts.All();
        var untried = SupportedProducts.Untried().ToHashSet();
        var models = LightModels.All.Where(m => untried.Contains(m.Family)).GroupBy(Name).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var l = new List<string>
        {
            "# Supported devices", "",
            "These are the devices Raytopus Studio controls by itself, without the manufacturer's program and without OpenRGB, unless the table says otherwise. The same list is in the app under Settings.", "",
            "## With their own picture in the app", "",
            "| Device | What you can control | Tried on a real one |", "|---|---|---|",
        };
        l.AddRange(cards.OrderBy(c => c.Product.Name, StringComparer.OrdinalIgnoreCase).Select(c => $"| {c.Product.Name} | {c.Manages} | {c.Untried ?? "Yes"} |"));
        l.AddRange(new[]
        {
            "", "Corsair memory also needs a Corsair file that is not in the download, so it does not work out of the box.",
            "", $"## Not tried on a real one yet ({models.Count})", "",
            "The lighting of these should work by itself, but nobody has confirmed it yet. If you have one, please [tell me how it went](https://github.com/Moryel/raytopus-studio/discussions/1).", "",
            "The last column lists the settings Raytopus knows for that model. Razer and Logitech devices also show whatever other settings they report.",
        });
        foreach (var b in models.GroupBy(g => Card(g.First()) ? "Graphics cards" : Brand(g.Key)).OrderBy(b => b.Key, StringComparer.OrdinalIgnoreCase))
        {
            l.AddRange(new[] { "", "### " + b.Key, "", "| Device | ID | Settings besides lighting |", "|---|---|---|" });
            l.AddRange(b.Select(g => $"| {g.Key} | {string.Join(", ", g.Select(m => m.UsbId).Distinct())} | {string.Join(" / ", g.Select(Settings).Distinct())} |"));
        }
        return string.Join("\n", l) + "\n";
    }

    public static void Run(Action<bool, string> Check)
    {
        string file = Dosya(), list = Yaz();
        Check(File.Exists(file) && File.ReadAllText(file).ReplaceLineEndings("\n") == list, "cihaz listesi: DEVICES.md sürücülerle aynı (değilse: RaytopusTest.exe liste)");
        var missing = LightModels.All.Where(m => !list.Contains(Name(m), StringComparison.Ordinal)).Select(Name).Distinct().ToList();
        Check(missing.Count == 0, "cihaz listesi: sürülen her model yazıyor " + string.Join(", ", missing));
    }
}
