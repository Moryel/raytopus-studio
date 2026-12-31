using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RaytopusStudio.Core;

// metinler kodda İngilizce, öteki diller diller\<kod>.json içinde
public static class Language
{
    public const string Default = "en";
    public static readonly (string Code, string Name)[] All = { ("en", "English"), ("tr", "Türkçe") };

    static Dictionary<string, string> _texts = new();

    public static string Current { get; private set; } = Default;

    public static void Set(string? code)
    {
        Current = All.Any(l => l.Code == code) ? code! : Default;
        _texts = Load(Current);
        var culture = CultureInfo.GetCultureInfo(Current == "tr" ? "tr-TR" : "en-US");
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = culture;
    }

    // arayüzden önce gerekiyor, bütün ayarlar bu yüzden okunmuyor
    public static string? Saved(string settingsFile)
    {
        try
        {
            using var doc = JsonDocument.Parse(AppPaths.ReadText(settingsFile, 64));
            if (doc.RootElement.TryGetProperty(nameof(AppSettings.Language), out var v) && v.GetString() is { } code) return code;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or InvalidDataException) { }
        return Installed();
    }

    // kurulum programında seçilen
    static string? Installed()
    {
        try { return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "dil.txt")).Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static Dictionary<string, string> Load(string code)
    {
        using var s = typeof(Language).Assembly.GetManifestResourceStream($"diller.{code}.json");
        return s == null ? new() : JsonSerializer.Deserialize<Dictionary<string, string>>(s)!;
    }

    public static string T(string text) => _texts.GetValueOrDefault(text, text);

    // aynı İngilizce sözcüğün iki ayrı karşılığı varsa
    public static string T(string text, string context) => _texts.GetValueOrDefault($"{text}|{context}", text);

    public static string T(Phrase phrase)
    {
        string text = string.Format(T(phrase.Key), phrase.Values);
        return Current == Default ? One.Replace(text, "1 $1") : text;
    }

    // "1 LEDs" yerine "1 LED"
    static readonly Regex One = new(@"(?<![\d.,])1 ((?:conflicting |more |USB )?(?:LED|device|module|profile|zone|channel|point|stage|time|fan header|graphics card))s\b", RegexOptions.CultureInvariant);

    public static string Percent(double value) => T($"{value:0}%");
}

[InterpolatedStringHandler]
public readonly struct Phrase(int literalLength, int holes)
{
    readonly StringBuilder _key = new(literalLength + holes * 3);
    readonly List<object> _values = new(holes);

    public string Key => _key.ToString();
    public object[] Values => _values.ToArray();

    public void AppendLiteral(string text) => _key.Append(text);

    public void AppendFormatted<T>(T value, string? format = null)
    {
        _key.Append('{').Append(_values.Count).Append('}');
        _values.Add(value is IFormattable f ? f.ToString(format, CultureInfo.CurrentCulture) : value?.ToString() ?? "");
    }
}
