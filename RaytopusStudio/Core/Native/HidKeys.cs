using System.Collections.Frozen;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace RaytopusStudio.Core.Native;

// modeller\*.json okuyucusu ve tuşların HID numaraları
public static class ModelFile
{
    public static T Read<T>(string name)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        string file = $"modeller.{name}.json";
        using var s = typeof(ModelFile).Assembly.GetManifestResourceStream(file) ?? throw new FileNotFoundException(file);
        return JsonSerializer.Deserialize<T>(s, options)!;
    }

    public static int Hex(string s) => int.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}

public static class HidKeys
{
    public static FrozenDictionary<string, byte> Codes { get; } = ModelFile.Read<Dictionary<string, string>>("tuslar").ToFrozenDictionary(k => k.Key, k => (byte)ModelFile.Hex(k.Value));
    public static FrozenDictionary<byte, string> Names { get; } = Codes.ToFrozenDictionary(k => k.Value, k => k.Key);
}
