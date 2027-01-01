using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Lighting;

namespace RaytopusStudio.Core;

public sealed class DevicePlacement
{
    public double X { get; set; }
    public double Y { get; set; }
    public int Rotation { get; set; }
    public string Override { get; set; } = "Auto";
    public bool IgnoreConflict { get; set; }
    // LED'i yokken kaydedilen konum sayılmaz
    public bool Placed { get; set; } = true;
    public bool Reverse { get; set; }
}

public enum ExitBehavior
{
    Restore,
    Keep,
    Off,
}

public sealed class AppSettings
{
    public int Version { get; set; }
    public const int CurrentVersion = 3;

    // null: İngilizce
    public string? Language { get; set; }

    public string Host { get; set; } = "127.0.0.1:6742";

    // eski sürümden, yalnızca dönüştürmek için
    public string? EffectId { get; set; }
    public string? Color1 { get; set; }
    public string? Color2 { get; set; }
    public double? Speed { get; set; }
    public double? Brightness { get; set; }

    public List<LightingProfile> Profiles { get; set; } = new();
    public string ActiveProfile { get; set; } = "";
    public ExitBehavior OnExit { get; set; } = ExitBehavior.Restore;
    public bool DarkOnSleep { get; set; } = true;
    // null: dokunma
    public string? KrakenPreset { get; set; }
    // 20-59 °C
    public int[]? KrakenCustomPump { get; set; }
    public int[]? KrakenCustomFan { get; set; }

    public Kraken.CoolingPreset? LoadKrakenPreset() =>
        KrakenPreset == "custom" && KrakenCustomPump is { } p && KrakenCustomFan is { } f
            ? new Kraken.CoolingPreset("custom", T("Custom"), T("Your own curve"), p, f)
            : Kraken.KrakenProfiles.Find(KrakenPreset);

    public void SaveKrakenPreset(Kraken.CoolingPreset? p)
    {
        KrakenPreset = p?.Id;
        KrakenCustomPump = p?.Id == "custom" ? p.Pump : null;
        KrakenCustomFan = p?.Id == "custom" ? p.Fan : null;
    }

    public bool StartWithWindows { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool TrayHintShown { get; set; }
    public bool CheckUpdates { get; set; } = true;
    // UTC
    public DateTime? UpdateChecked { get; set; }
    public string? UpdateVersion { get; set; }
    public string? UpdateNotified { get; set; }
    public EngineMode OpenRgb { get; set; }
    public string? OpenRgbPath { get; set; }
    // ürün, kaç kez soruldu
    public Dictionary<string, int> OpenRgbUnknown { get; set; } = new();
    public string? OpenRgbStamp { get; set; }

    // cihazın unuttuğu ayarlar: ürün, ayar, değer
    public Dictionary<string, Dictionary<string, int[]>> DeviceOptions { get; set; } = new();

    public void SaveDeviceOption(string key, string id, int[]? value)
    {
        if (!DeviceOptions.TryGetValue(key, out var options)) DeviceOptions[key] = options = new();
        if (value != null) options[id] = value; else options.Remove(id);
        if (options.Count == 0) DeviceOptions.Remove(key);
    }

    public Dictionary<string, DevicePlacement> Devices { get; set; } = new();
    // cihaz, bölge, LED sayısı
    public Dictionary<string, Dictionary<string, int>> ZoneSizes { get; set; } = new();
    // hücre biriminde x,y,x,y
    public Dictionary<string, double[]> CustomLayouts { get; set; } = new();
    // kullanılmıyor, eski konumlar kaybolmasın
    public Dictionary<string, double[]>? OldLayouts { get; set; }
    public Dictionary<string, Dictionary<string, int>> ZoneFans { get; set; } = new();

    public bool MigrateDeviceKey(string oldKey, string newKey)
    {
        if (oldKey == newKey) return false;
        bool changed = false;
        void Move<T>(Dictionary<string, T> dict)
        {
            if (dict.Remove(oldKey, out var v))
            {
                dict.TryAdd(newKey, v);
                changed = true;
            }
        }
        Move(Devices);
        Move(ZoneSizes);
        Move(CustomLayouts);
        Move(ZoneFans);

        string prefix = oldKey + "::";
        string Rename(string s) =>
            s == oldKey ? newKey : s.StartsWith(prefix, StringComparison.Ordinal) ? newKey + "::" + s[prefix.Length..] : s;
        foreach (var layer in Profiles.SelectMany(p => p.Layers))
        {
            for (int i = 0; i < layer.Targets.Count; i++)
            {
                var r = Rename(layer.Targets[i]);
                if (r != layer.Targets[i]) { layer.Targets[i] = r; changed = true; }
            }
            if (layer.Paint.Keys.Any(k => Rename(k) != k))
            {
                layer.Paint = layer.Paint.GroupBy(kv => Rename(kv.Key)).ToDictionary(g => g.Key, g => g.Last().Value);
                changed = true;
            }
        }
        return changed;
    }

    public HashSet<string> AllDeviceKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        keys.UnionWith(Devices.Keys);
        keys.UnionWith(ZoneSizes.Keys);
        keys.UnionWith(CustomLayouts.Keys);
        keys.UnionWith(ZoneFans.Keys);
        foreach (var layer in Profiles.SelectMany(p => p.Layers))
            foreach (var k in layer.Targets.Concat(layer.Paint.Keys))
                keys.Add(LightLayer.TryParseLedKey(k, out var dev, out _) ? dev : k);
        return keys;
    }

    public List<(string Old, string New)> MigrateDevices(IEnumerable<RgbDevice> devices)
    {
        var moved = new List<(string, string)>();
        var all = devices.ToList();
        var list = all.Where(d => d.Backend is DeviceBackend.OpenRgb or DeviceBackend.Native).ToList();
        var saved = AllDeviceKeys();
        foreach (var d in all)
            if (d.KeyOverride is { } shared && $"icue|{d.BackendId}" is var own && d.Backend == DeviceBackend.Icue && saved.Contains(own) && MigrateDeviceKey(own, shared))
            {
                moved.Add((own, shared));
                saved.Remove(own);
                saved.Add(shared);
            }
        foreach (var d in list)
        {
            string key = d.Key;
            if (saved.Contains(key)) continue;
            bool twins = list.Count(x => x.Name == d.Name && x.UsbId == d.UsbId && x.UsbInterface == d.UsbInterface) > 1;
            // önce aynı konum, yoksa aynı model başka port
            var old = saved.FirstOrDefault(k => k == d.LegacyKey) ?? saved.FirstOrDefault(k => d.IsLegacyKeyOf(k, twins));
            if (old == null || old == key) continue;
            if (MigrateDeviceKey(old, key)) { moved.Add((old, key)); saved.Remove(old); saved.Add(key); }
        }
        return moved;
    }

    public bool LearnZoneSize(string key, string zone, int leds)
    {
        if (leds <= 0) return false;
        if (!ZoneSizes.TryGetValue(key, out var zones)) ZoneSizes[key] = zones = new();
        if (zones.TryGetValue(zone, out int old) && old > 0) return false;
        zones[zone] = leds;
        return true;
    }

    public const int KeepBackups = 10;
    const int MaxMb = 64, MaxLeds = 65535, MaxCells = 10_000;

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new TolerantEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static JsonSerializerOptions JsonOptions => Options;

    public static bool ReadOnly { get; set; }

    string? _saved;
    // dosya okunamadı, kopyası da alınamadı
    bool _keepOriginal;

    // dosya bozuksa en yeni sağlam yedeğe dönülür
    public static AppSettings Load()
    {
        string path = AppPaths.Settings;
        AppSettings? s = null;
        bool healthy = false, keepOriginal = false;
        if (File.Exists(path))
        {
            s = TryRead(path, out var error);
            healthy = s != null;
            if (s == null)
            {
                Log.Error("Settings", $"Could not read the settings file ({error}); looking at backups");
                keepOriginal = !ReadOnly && !KeepUnreadable(path);
                foreach (var b in BackupFiles())
                {
                    s = TryRead(b, out _);
                    if (s == null) continue;
                    Log.Warn("Settings", "Restored from a backup: " + Path.GetFileName(b));
                    break;
                }
            }
        }
        else s = ImportOld();

        s ??= new AppSettings();
        s._keepOriginal = keepOriginal;
        s.Normalize();
        s.Upgrade();
        s.EnsureProfiles();
        if (healthy && !ReadOnly) Backup(path);
        return s;
    }

    public static AppSettings? TryRead(string path, out string? error)
    {
        error = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                string json = AppPaths.ReadText(path, MaxMb);
                if (string.IsNullOrWhiteSpace(json) || json[0] == '\0') { error = "empty file"; return null; }
                return Parse(json);
            }
            catch (IOException ex) { error = ex.Message; Thread.Sleep(40 * (attempt + 1)); }
            catch (Exception ex) { error = ex.Message; return null; }
        }
        return null;
    }

    public static AppSettings? Parse(string json) => JsonSerializer.Deserialize<AppSettings>(json, Options);

    static AppSettings? ImportOld()
    {
        foreach (var old in AppPaths.OldSettingsFiles())
        {
            var s = TryRead(old, out var error);
            if (s == null) { Log.Warn("Settings", $"Could not read the old settings file: {old} ({error})"); continue; }
            if (ReadOnly) return s;
            Log.Info("Settings", $"Old settings imported: {old} → {AppPaths.Settings}");
            try
            {
                AppPaths.WriteAtomic(AppPaths.Settings, AppPaths.ReadText(old, MaxMb));
                var defs = Path.Combine(Path.GetDirectoryName(old)!, "cihazlar");
                if (Directory.Exists(defs))
                {
                    Directory.CreateDirectory(AppPaths.Definitions);
                    foreach (var f in Directory.EnumerateFiles(defs, "*.json"))
                    {
                        var to = Path.Combine(AppPaths.Definitions, Path.GetFileName(f));
                        if (!File.Exists(to)) File.Copy(f, to);
                    }
                }
            }
            catch (Exception ex) { Log.Warn("Settings", "Could not copy the old settings: " + ex.Message); }
            return s;
        }
        return null;
    }

    static bool KeepUnreadable(string path)
    {
        try
        {
            File.Copy(path, Path.Combine(AppPaths.Data, $"ayarlar-bozuk-{DateTime.Now:yyyyMMdd-HHmmss}.json"), overwrite: true);
            return true;
        }
        catch { return false; }
    }

    static IEnumerable<string> BackupFiles()
    {
        try
        {
            return Directory.Exists(AppPaths.Backups)
                ? Directory.GetFiles(AppPaths.Backups, "ayarlar-*.json").OrderByDescending(f => f, StringComparer.Ordinal).ToList()
                : Enumerable.Empty<string>();
        }
        catch { return Enumerable.Empty<string>(); }
    }

    static void Backup(string path)
    {
        try
        {
            var to = Path.Combine(AppPaths.Backups, $"ayarlar-{DateTime.Now:yyyyMMdd}.json");
            if (File.Exists(to)) return;
            Directory.CreateDirectory(AppPaths.Backups);
            File.Copy(path, to);
            foreach (var old in BackupFiles().Skip(KeepBackups)) File.Delete(old);
        }
        catch (Exception ex) { Log.Warn("Settings", "Could not make a backup: " + ex.Message); }
    }

    // elle düzenlenmiş dosyada null gelebilir
    public void Normalize()
    {
        static double Num(double v, double min, double max, double fallback) => double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

        if (string.IsNullOrWhiteSpace(Host)) Host = "127.0.0.1:6742";
        ActiveProfile ??= "";
        Profiles ??= new();
        Devices ??= new();
        ZoneSizes ??= new();
        CustomLayouts ??= new();
        ZoneFans ??= new();
        OpenRgbUnknown ??= new();
        DeviceOptions ??= new();
        foreach (var (k, options) in DeviceOptions.ToList())
        {
            if (options == null) { DeviceOptions.Remove(k); continue; }
            foreach (var id in options.Where(o => o.Value is not { Length: > 0 }).Select(o => o.Key).ToList()) options.Remove(id);
        }
        foreach (var k in Devices.Where(d => d.Value == null).Select(d => d.Key).ToList()) Devices.Remove(k);
        foreach (var k in ZoneSizes.Where(d => d.Value == null).Select(d => d.Key).ToList()) ZoneSizes.Remove(k);
        foreach (var k in ZoneFans.Where(d => d.Value == null).Select(d => d.Key).ToList()) ZoneFans.Remove(k);
        foreach (var k in CustomLayouts.Where(d => d.Value == null || d.Value.Length % 2 != 0 || d.Value.Any(v => !(Math.Abs(v) <= MaxCells))).Select(d => d.Key).ToList())
            CustomLayouts.Remove(k);
        foreach (var zones in ZoneSizes.Values.Concat(ZoneFans.Values))
            foreach (var k in zones.Where(z => z.Value > MaxLeds).Select(z => z.Key).ToList()) zones[k] = MaxLeds;
        foreach (var d in Devices.Values)
        {
            d.X = Num(d.X, 0, 50000, 24);
            d.Y = Num(d.Y, 0, 50000, 24);
            d.Rotation = ((d.Rotation / 90 * 90) % 360 + 360) % 360;
            d.Override ??= "Auto";
        }
        Profiles.RemoveAll(p => p == null || string.IsNullOrWhiteSpace(p.Name));
        foreach (var p in Profiles) p.Normalize();
    }

    // 2: 0 LED eskiden "iCUE sürüyor" demekti, şimdi "kanal boş"
    public void Upgrade()
    {
        if (Version < 2)
        {
            foreach (var zones in ZoneSizes.Values)
                foreach (var z in zones.Where(z => z.Value <= 0).Select(z => z.Key).ToList()) zones.Remove(z);
            foreach (var k in ZoneSizes.Where(z => z.Value.Count == 0).Select(z => z.Key).ToList()) ZoneSizes.Remove(k);
            if (CustomLayouts.Count > 0) (OldLayouts, CustomLayouts) = (CustomLayouts, new());
        }
        if (Version < 3)
        {
            // bu kartlar tek LED'di
            var cards = Native.CardModel.All.Where(m => m.Ways[0].Family == Native.CardFamily.MsiLed).ToList();
            foreach (var targets in Profiles.SelectMany(p => p.Layers).Select(l => l.Targets))
                foreach (var t in targets.Where(t => t.EndsWith("::0") && cards.Any(m => t.StartsWith(m.Name + "|"))).ToList())
                    targets.AddRange(Enumerable.Range(1, Native.CardLight.MsiLeds - 1).Select(i => t[..^1] + i).Except(targets).ToList());
        }
        Version = Math.Max(Version, CurrentVersion);
    }

    public void EnsureProfiles()
    {
        if (Profiles.Count == 0)
        {
            if (EffectId != null)
            {
                Profiles.Add(new LightingProfile
                {
                    Name = T("Mine"),
                    Brightness = Math.Clamp(Brightness ?? 1, 0, 1),
                    Layers =
                    {
                        new LightLayer
                        {
                            EffectId = EffectId, Color1 = Color1 ?? "#00DCFF", Color2 = Color2 ?? "#FF00A0",
                            Speed = Math.Clamp(Speed ?? 1, 0.1, 3),
                        },
                    },
                });
            }
            Profiles.AddRange(LightingProfile.Presets());
        }
        else RenamePresets();
        EffectId = Color1 = Color2 = null;
        Speed = Brightness = null;
        if (Profiles.All(p => p.Name != ActiveProfile)) ActiveProfile = Profiles[0].Name;
    }

    // Raytopus'un verdiği adlar seçilen dile uyar: "Ateş" → "Fire", "Yeni profil 2" → "New profile 2"
    void RenamePresets()
    {
        foreach (var (code, _) in Core.Language.All.Where(l => l.Code != Core.Language.Current))
        {
            var texts = Core.Language.Load(code);
            foreach (var p in Profiles)
            {
                var parts = Regex.Match(p.Name, @"^(.*?)( \d+)?$");
                if (LightingProfile.OwnNames.FirstOrDefault(n => texts.GetValueOrDefault(n, n) == parts.Groups[1].Value) is not { } name) continue;
                string now = T(name) + parts.Groups[2].Value;
                if (Profiles.Any(x => x.Name == now)) continue;
                if (ActiveProfile == p.Name) ActiveProfile = now;
                p.Name = now;
            }
        }
    }

    [JsonIgnore]
    public LightingProfile Active => Profiles.First(p => p.Name == ActiveProfile);

    public void Save()
    {
        if (ReadOnly) return;
        try
        {
            string json = JsonSerializer.Serialize(this, Options);
            if (json == _saved) return;
            if (_keepOriginal)
            {
                if (File.Exists(AppPaths.Settings) && !KeepUnreadable(AppPaths.Settings))
                {
                    Log.Warn("Settings", "The settings file is locked by another program; not overwritten");
                    return;
                }
                _keepOriginal = false;
            }
            AppPaths.WriteAtomic(AppPaths.Settings, json);
            _saved = json;
        }
        catch (Exception ex) { Log.Error("Settings", "Could not save", ex); }
    }
}

// yeni bir sürümün yazdığı ad bütün dosyayı bozuk saydırmasın
public sealed class TolerantEnumConverter : JsonConverterFactory
{
    public override bool CanConvert(Type type) => type.IsEnum;

    public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(Converter<>).MakeGenericType(type))!;

    sealed class Converter<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
                return Enum.TryParse<T>(reader.GetString(), ignoreCase: true, out var v) && Enum.IsDefined(v) ? v : default;
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int n) && Enum.IsDefined(typeof(T), n))
                return (T)Enum.ToObject(typeof(T), n);
            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) reader.Skip();
            return default;
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }
}
