using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RaytopusStudio.Core.Updates;

public sealed record Release(Version Version, long Size, string Sha256, IReadOnlyList<string> Notes)
{
    public const string Latest = "https://api.github.com/repos/Moryel/raytopus-studio/releases/latest";
    public const int MaxJson = 1 << 20;
    const long MinSetup = 1 << 20, MaxSetup = 400L << 20;
    const int MaxNotes = 12, MaxNote = 400;

    // adresler cevaptan alınmaz, sürümden kurulur
    public string FileName => $"RaytopusStudio-{Version}-setup.exe";
    public string Setup => $"{About.Releases}/download/v{Version}/{FileName}";
    public string Page => PageOf(Version);
    public static string PageOf(Version v) => $"{About.Releases}/tag/v{v}";

    public static Version? ParseVersion(string? text) =>
        Regex.Match(text ?? "", @"^v?(\d{1,4})\.(\d{1,4})\.(\d{1,4})\z", RegexOptions.CultureInvariant | RegexOptions.ECMAScript) is { Success: true } m
            ? new(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)) : null;

    public static Release Parse(string json, string language)
    {
        if (json.Length > MaxJson) throw new InvalidDataException("the answer is too long");
        try
        {
            using var doc = JsonDocument.Parse(json, new() { MaxDepth = 16 });
            var root = doc.RootElement;
            if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) throw new InvalidDataException("not a finished release");
            var version = ParseVersion(root.GetProperty("tag_name").GetString()) ?? throw new InvalidDataException("unknown version number");
            string name = new Release(version, 0, "", []).FileName;
            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                if (a.GetProperty("name").GetString() != name) continue;
                long size = a.GetProperty("size").GetInt64();
                string digest = a.GetProperty("digest").GetString() ?? "";
                if (size is < MinSetup or > MaxSetup || !Regex.IsMatch(digest, @"^sha256:[0-9a-f]{64}\z")) break;
                return new(version, size, digest[7..], ReadNotes(root.TryGetProperty("body", out var b) ? b.GetString() : null, language));
            }
            throw new InvalidDataException("the release has no setup file that can be checked");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("the answer could not be read", ex);
        }
    }

    // sürüm notunda iki dil var: **English** ve **Türkçe**
    static List<string> ReadNotes(string? body, string language)
    {
        var notes = new List<string>();
        string section = "en";
        foreach (var raw in (body ?? "").Split('\n'))
        {
            string line = raw.Trim();
            if (line == "**English**") section = "en";
            else if (line == "**Türkçe**") section = "tr";
            else if (section == language && line.StartsWith("- ") && notes.Count < MaxNotes && Plain(line[2..]) is { Length: > 0 } text) notes.Add(text);
        }
        return notes;
    }

    static string Plain(string text)
    {
        text = Regex.Replace(text, @"\[([^\]]*)\]\([^)]*\)", "$1", RegexOptions.None, TimeSpan.FromSeconds(1)).Replace("**", "").Replace("`", "");
        text = string.Concat(text.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format)).Trim();
        return text.Length > MaxNote ? text[..(MaxNote - 1)] + "…" : text;
    }
}
