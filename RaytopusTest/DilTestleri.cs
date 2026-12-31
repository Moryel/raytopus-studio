using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RaytopusStudio;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Cooling;
using RaytopusStudio.Core.Kraken;
using RaytopusStudio.Core.Lighting;

static class DilTestleri
{
    static readonly Regex TurkceHarf = new("[çğışöüÇĞİŞÖÜ]"), Yer = new(@"\{\d+\}");

    public static void Run(Action<bool, string> Check)
    {
        try
        {
            Metinler(Check);
            Yazim(Check);
            Secim(Check);
            Profiller(Check);
        }
        finally { Language.Set("tr"); }
    }

    static string Kaynak([CallerFilePath] string test = "") => Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(test)!)!, "RaytopusStudio");

    static void Metinler(Action<bool, string> Check)
    {
        var keys = new HashSet<string>();
        foreach (var f in Directory.EnumerateFiles(Kaynak(), "*", SearchOption.AllDirectories).Where(f => !Regex.IsMatch(f, @"\\(bin|obj)\\")))
        {
            if (f.EndsWith(".cs") && Path.GetFileName(f) != "Language.cs") foreach (var k in Keys(File.ReadAllText(f))) keys.Add(k);
            if (f.EndsWith(".xaml")) foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\{l:T '((?:[^'\\]|\\.)*)'\}")) keys.Add(m.Groups[1].Value.Replace(@"\'", "'"));
        }
        keys.Add("{0}%");
        var tr = Language.Load("tr");
        void None(IEnumerable<string> bad, string what) { var l = bad.ToList(); Check(l.Count == 0, what + (l.Count > 0 ? ": " + string.Join(" · ", l.Take(5)) : "")); }
        None(keys.Where(k => !tr.ContainsKey(k)), $"Dil: programdaki {keys.Count} metnin hepsinin Türkçesi var");
        None(tr.Keys.Where(k => !keys.Contains(k)), "Dil: çeviri dosyasında kullanılmayan metin yok");
        None(keys.Where(k => TurkceHarf.IsMatch(k)), "Dil: İngilizce metinlerde Türkçe harf yok");
        None(tr.Where(p => !Yer.Matches(p.Key).Select(m => m.Value).ToHashSet().SetEquals(Yer.Matches(p.Value).Select(m => m.Value))).Select(p => p.Key), "Dil: çevirideki değer yerleri aslıyla aynı");
        None(tr.Where(p => string.IsNullOrWhiteSpace(p.Value) || p.Key[0] == ' ' && p.Value[0] != ' ').Select(p => p.Key), "Dil: çevirilerde boş metin ve kayan boşluk yok");
    }

    // T("…"), T("…", "bağlam") ve T($"…") içindeki anahtarlar
    static IEnumerable<string> Keys(string code)
    {
        foreach (Match m in Regex.Matches(code, @"(?<!\w)T\((\$?)"""))
        {
            bool holes = m.Groups[1].Length > 0;
            var key = new StringBuilder("\"");
            int i = m.Index + m.Length, n = 0;
            for (; code[i] != '"'; i++)
            {
                if (code[i] == '\\') { key.Append(code, i++, 2); continue; }
                if (!holes || code[i] != '{') { key.Append(code[i]); continue; }
                int depth = 0;
                bool text = false;
                for (; ; i++)
                {
                    if (code[i] == '"') text = !text;
                    else if (!text && code[i] == '{') depth++;
                    else if (!text && code[i] == '}' && --depth == 0) break;
                }
                key.Append('{').Append(n++).Append('}');
            }
            string s = Regex.Unescape(key.Append('"').ToString()[1..^1]);
            yield return Regex.Match(code[i..Math.Min(code.Length, i + 60)], @"^"", ""([^""]*)""\)") is { Success: true } c ? $"{s}|{c.Groups[1].Value}" : s;
        }
    }

    static void Yazim(Action<bool, string> Check)
    {
        Language.Set(null);
        double x = 21.5;
        Check(Language.Current == "en" && T($"{1} devices") == "1 device" && T($"{21} devices") == "21 devices" && T($"{1} LEDs") == "1 LED" && Percent(40) == "40%" && $"{x:0.0}" == "21.5",
            "Dil: seçilmemişse İngilizce; tekil, yüzde ve ondalık yazımı doğru");
        var shown = Effect.All.Select(e => e.Name).Concat(LightingProfile.Presets().Select(p => p.Name)).Concat(KrakenProfiles.Presets.Select(p => p.Name))
            .Append(CoolingView.SwitchName).Append(CoolingSwitch.OffText).ToList();
        Check(!shown.Any(s => TurkceHarf.IsMatch(s)), "Dil: efekt, profil ve soğutma adları İngilizce");
        Language.Set("tr");
        Check(T($"{1} devices") == "1 cihaz" && Percent(40) == "%40" && $"{x:0.0}" == "21,5", "Dil: Türkçede yüzde ve ondalık yazımı doğru");
    }

    static void Secim(Action<bool, string> Check)
    {
        var file = Path.Combine(Path.GetTempPath(), "raytopus-dil-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            string? none = Language.Saved(file);
            File.WriteAllText(file, JsonSerializer.Serialize(new AppSettings { Language = "tr" }));
            string? tr = Language.Saved(file);
            File.WriteAllText(file, "{ bozuk");
            string? broken = Language.Saved(file);
            Language.Set("xx");
            Check(none == null && tr == "tr" && broken == null && Language.Current == "en", "Dil: seçim ayar dosyasından okunuyor; dosya yoksa, bozuksa ya da dil tanınmıyorsa İngilizce");
        }
        finally { File.Delete(file); }
    }

    static void Profiller(Action<bool, string> Check)
    {
        Language.Set("tr");
        var s = new AppSettings { Profiles = LightingProfile.Presets() };
        s.Profiles.Add(new() { Name = "Oyun" });
        s.Profiles.Add(new() { Name = "Yeni profil 2" });
        string fire = T("Fire");
        s.ActiveProfile = fire;
        Language.Set("en");
        s.EnsureProfiles();
        bool english = s.ActiveProfile == "Fire" && s.Profiles.Select(p => p.Name).SequenceEqual(LightingProfile.Presets().Select(p => p.Name).Append("Oyun").Append("New profile 2"));
        s.Profiles.Add(new() { Name = fire });
        Language.Set("tr");
        s.EnsureProfiles();
        Check(english && s.ActiveProfile == "Fire" && s.Profiles.Count(p => p.Name == fire) == 1 && s.Profiles.Any(p => p.Name == T("Rainbow")),
            "Dil: hazır profillerin adı dile uyuyor; kullanıcının profiline ve aynı adı taşıyana dokunulmuyor");
    }
}
