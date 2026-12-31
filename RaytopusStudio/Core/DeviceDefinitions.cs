using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using RaytopusStudio.Core.Maps;

namespace RaytopusStudio.Core;

public sealed class DeviceDefinition
{
    public string Name { get; set; } = "";
    public string? Type { get; set; }
    public DefinitionMatch Match { get; set; } = new();
    public double WidthMm { get; set; }
    public double HeightMm { get; set; }
    public List<DefinitionLed> Leds { get; set; } = new();
    public Dictionary<string, DefinitionLed>? LedsByName { get; set; }
    public List<DefinitionStrip>? Strips { get; set; }
    public DefinitionKeyboard? Keyboard { get; set; }
    public List<DefinitionShape> Outline { get; set; } = new();
    // eş parçalı ürün (bellek): her parça bir öncekinden bu kadar kayık, mm
    public double[]? Repeat { get; set; }
    // Chroma yuvası, LED numarası (-1: boş)
    public int[]? ChromaSlots { get; set; }

    [JsonIgnore] public string? SourcePath { get; set; }
    [JsonIgnore] public DeviceType? DeviceType => Enum.TryParse<DeviceType>(Type, ignoreCase: true, out var t) ? t : null;
    [JsonIgnore] public bool IsPictureOnly => Leds.Count == 0 && LedsByName is not { Count: > 0 } && Strips is not { Count: > 0 } && Keyboard == null;
}

public sealed class DefinitionMatch
{
    // "1532:0C04"
    public List<string> Usb { get; set; } = new();
    // "10DE:2782:1462:5132"
    public List<string>? Pci { get; set; }
    public string? Name { get; set; }
    // 0: bakma
    public int LedCount { get; set; }
}

[JsonConverter(typeof(DefinitionLedConverter))]
public sealed class DefinitionLed
{
    public double? X { get; set; }
    public double? Y { get; set; }
    // rect, circle ya da boş
    public string? Kind { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public double R { get; set; }
    public string? D { get; set; }
    // 0'dan büyükse çizgi, değilse dolu
    public double Width { get; set; }
    public bool Key { get; set; }
}

public sealed class DefinitionStrip
{
    public string D { get; set; } = "";
    public double Width { get; set; } = 5;
    public double Gap { get; set; } = 1.5;
    // boşsa cihazın bütün LED'leri
    public string? Zone { get; set; }
    public List<int>? Leds { get; set; }
}

public sealed class DefinitionKeyboard
{
    public double X { get; set; }
    public double Y { get; set; }
    public List<DefinitionKeyRow>? Rows { get; set; }
}

public sealed class DefinitionKeyRow
{
    // 1 = 19,05 mm
    public double X { get; set; }
    public double Y { get; set; }
    // "A", "Backspace:2", "Enter:iso", 0.25
    public List<JsonElement> Keys { get; set; } = new();
}

public sealed class DefinitionShape
{
    // rect, circle, path, fan
    public string Kind { get; set; } = "rect";
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public double R { get; set; }
    public string? D { get; set; }
    public string? Style { get; set; }
    public bool Detail { get; set; }
}

sealed class DefinitionLedConverter : JsonConverter<DefinitionLed>
{
    sealed class Full
    {
        public double? X { get; set; }
        public double? Y { get; set; }
        public string? Kind { get; set; }
        public double W { get; set; }
        public double H { get; set; }
        public double R { get; set; }
        public string? D { get; set; }
        public double Width { get; set; }
        public bool Key { get; set; }
    }

    public override DefinitionLed Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.StartArray)
        {
            var p = JsonSerializer.Deserialize<double[]>(ref reader, options);
            if (p is not { Length: >= 2 }) throw new InvalidDataException("each LED must be [x, y]");
            return new DefinitionLed { X = p[0], Y = p[1] };
        }
        var f = JsonSerializer.Deserialize<Full>(ref reader, options) ?? throw new InvalidDataException("empty LED definition");
        return new DefinitionLed { X = f.X, Y = f.Y, Kind = f.Kind, W = f.W, H = f.H, R = f.R, D = f.D, Width = f.Width, Key = f.Key };
    }

    public override void Write(Utf8JsonWriter writer, DefinitionLed v, JsonSerializerOptions options)
    {
        if (v.Kind == null && v.D == null && v.X is { } x && v.Y is { } y)
            JsonSerializer.Serialize(writer, new[] { x, y }, options);
        else
            JsonSerializer.Serialize(writer, new Full { X = v.X, Y = v.Y, Kind = v.Kind, W = v.W, H = v.H, R = v.R, D = v.D, Width = v.Width, Key = v.Key }, options);
    }
}

public static class DeviceDefinitions
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    sealed record Library(IReadOnlyList<DeviceDefinition> All, IReadOnlyList<string> Errors);
    static readonly object Gate = new();
    static volatile Library? _library;

    // arayüz ve Chroma iş parçacığı aynı anda sorabiliyor
    static Library Current
    {
        get
        {
            if (_library is { } l) return l;
            lock (Gate) return _library ??= Load();
        }
    }

    public static string UserFolder => AppPaths.Definitions;
    public static string BuiltInFolder => Path.Combine(AppContext.BaseDirectory, "cihazlar");

    public static IReadOnlyList<string> Errors => Current.Errors;

    public static IReadOnlyList<DeviceDefinition> All => Current.All;

    public static void Reload() => _library = null;

    static Library Load()
    {
        var errors = new List<string>();
        var list = new List<DeviceDefinition>();
        foreach (var folder in new[] { UserFolder, BuiltInFolder })
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var f in Directory.EnumerateFiles(folder, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var def = Parse(AppPaths.ReadText(f, 4));
                    def.SourcePath = f;
                    list.Add(def);
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(f)}: {ex.Message}");
                }
            }
        }
        return new(list, errors);
    }

    // tanım başkasından gelmiş olabilir: uçuk bir sayı programı dondurmasın
    const int MaxLeds = 4096, MaxKeys = 512, MaxStrips = 256, MaxPath = 100_000, MaxText = 200;
    const double MaxMm = 10_000;

    static void Limit(DeviceDefinition def)
    {
        static void Mm(params ReadOnlySpan<double> values)
        {
            foreach (double v in values) if (!(Math.Abs(v) <= MaxMm)) throw new InvalidDataException($"measurements can be at most {MaxMm:0} mm");
        }
        static void Count(string what, int n, int max) { if (n > max) throw new InvalidDataException($"{what}: at most {max}"); }
        static void Leds(IEnumerable<int> list, int min)
        {
            if (list.Any(i => i < min || i >= MaxLeds)) throw new InvalidDataException($"LED numbers must be between {min} and {MaxLeds - 1}");
        }
        Mm(def.WidthMm, def.HeightMm);
        Mm(def.Repeat ?? Array.Empty<double>());
        Count("name", def.Name?.Length ?? 0, MaxText);
        Count("leds", def.Leds.Count + (def.LedsByName?.Count ?? 0), MaxLeds);
        Count("outline", def.Outline.Count, MaxLeds);
        Count("strips", def.Strips?.Count ?? 0, MaxStrips);
        Count("chromaSlots", def.ChromaSlots?.Length ?? 0, MaxLeds);
        Leds(def.ChromaSlots ?? Array.Empty<int>(), -1);
        foreach (var l in def.Leds.Concat(def.LedsByName?.Values ?? Enumerable.Empty<DefinitionLed>()))
            Mm(l.X ?? 0, l.Y ?? 0, l.W, l.H, l.R, l.Width);
        foreach (var s in def.Outline) Mm(s.X, s.Y, s.W, s.H, s.R);
        foreach (var s in def.Strips ?? new())
        {
            Mm(s.Width, s.Gap);
            Count("strip leds", s.Leds?.Count ?? 0, MaxLeds);
            Leds(s.Leds ?? new(), 0);
        }
        if (def.Keyboard is not { } k) return;
        Mm(k.X, k.Y);
        Count("keys", k.Rows?.Sum(r => r.Keys.Count) ?? 0, MaxKeys);
        foreach (var r in k.Rows ?? new())
        {
            Mm(r.X, r.Y);
            foreach (var e in r.Keys)
                if (e.ValueKind == JsonValueKind.Number) Mm(e.GetDouble());
                else if (e.ValueKind == JsonValueKind.String) Count("key name", e.GetString()!.Length, MaxText);
        }
    }

    public static DeviceDefinition Parse(string json)
    {
        var def = JsonSerializer.Deserialize<DeviceDefinition>(json, Json) ?? throw new InvalidDataException("empty file");
        def.Match ??= new();
        def.Match.Usb ??= new();
        def.Leds ??= new();
        def.Outline ??= new();
        if (!(def.WidthMm > 0) || !(def.HeightMm > 0)) throw new InvalidDataException("widthMm and heightMm must be greater than zero");
        if (def.Match.Usb.Count == 0 && def.Match.Pci is not { Count: > 0 } && string.IsNullOrWhiteSpace(def.Match.Name)) throw new InvalidDataException("match.usb, match.pci or match.name is required");
        if (def.IsPictureOnly && def.Outline.Count == 0) throw new InvalidDataException("leds, ledsByName, strips, keyboard or (for a product without lighting) outline is required");
        if (def.Repeat != null && (def.Repeat.Length != 2 || def.Repeat.Any(v => !(v >= 0)) || def.Repeat.Sum() <= 0 || LedNames(def).Length == 0))
            throw new InvalidDataException("repeat must be two distances ([right, up]) and the part's LEDs must be given");
        if (def.Type != null && def.DeviceType == null) throw new InvalidDataException($"unknown type: {def.Type}");
        Limit(def);
        def.Match.Usb = def.Match.Usb.Select(u => u.Trim().ToUpperInvariant()).ToList();
        def.Match.Pci = def.Match.Pci?.Select(u => u.Trim().ToUpperInvariant()).ToList();

        // hatalı yol cihaz takılınca değil, dosya okunurken anlaşılsın
        foreach (var l in def.Leds.Concat(def.LedsByName?.Values ?? Enumerable.Empty<DefinitionLed>())) Surface(l);
        foreach (var s in def.Outline) Parts(s);
        foreach (var s in def.Strips ?? new()) StripPath(s);
        if (def.Keyboard?.Rows != null) Plan(def.Keyboard, Array.Empty<string>());
        return def;
    }

    static double Cell(double mm) => mm / DeviceShapes.CellMm;

    static VectorPath ReadPath(string? d)
    {
        if (string.IsNullOrWhiteSpace(d)) throw new InvalidDataException("empty path (d)");
        if (d.Length > MaxPath) throw new InvalidDataException($"the path (d) can be at most {MaxPath} characters");
        try
        {
            var path = VectorPath.Parse(d);
            var b = path.Bounds();
            if (!(Math.Abs(b.X) <= MaxMm && Math.Abs(b.Y) <= MaxMm && b.W <= MaxMm && b.H <= MaxMm)) throw new InvalidDataException($"the path (d) goes beyond {MaxMm:0} mm");
            return path.Map(1 / DeviceShapes.CellMm);
        }
        catch (FormatException ex) { throw new InvalidDataException(ex.Message); }
    }

    static (double X, double Y, LedShape? Shape) Surface(DefinitionLed l)
    {
        if (l.D != null)
        {
            var path = ReadPath(l.D);
            var b = path.Bounds();
            double x = l.X is { } lx ? Cell(lx) : b.X + b.W / 2, y = l.Y is { } ly ? Cell(ly) : b.Y + b.H / 2;
            string rel = path.Map(1, -x, -y).ToString();
            return (x, y, l.Width > 0 ? LedShape.Stroke(Cell(l.Width), rel) : new LedShape(LedForm.Path, b.W, b.H, Path: rel, IsKey: l.Key));
        }
        if (l.X is not { } cx || l.Y is not { } cy) throw new InvalidDataException("the LED has no position (x, y or d)");
        LedShape? shape = l.Kind?.ToLowerInvariant() switch
        {
            null when l.W <= 0 => null,
            "circle" => new LedShape(LedForm.Ellipse, Cell(l.W), Cell(l.H > 0 ? l.H : l.W)),
            null or "rect" => new LedShape(LedForm.Rect, Cell(l.W), Cell(l.H > 0 ? l.H : l.W), Cell(l.R), IsKey: l.Key),
            var k => throw new InvalidDataException($"unknown LED shape: {k}"),
        };
        return (Cell(cx), Cell(cy), shape);
    }

    static IReadOnlyList<OutlinePart> Parts(DefinitionShape s)
    {
        var style = PartStyle.Body;
        if (s.Style != null && !Enum.TryParse(s.Style, ignoreCase: true, out style)) throw new InvalidDataException($"unknown drawing style: {s.Style}");
        if (s.Detail) style = PartStyle.Detail;
        return s.Kind.ToLowerInvariant() switch
        {
            "path" => new[] { OutlinePart.FromPath(ReadPath(s.D), style) },
            "circle" => new OutlinePart[] { new(OutlineKind.Circle, Cell(s.X), Cell(s.Y), Cell(s.W), Cell(s.H > 0 ? s.H : s.W), 0, style) },
            "rect" => new OutlinePart[] { new(OutlineKind.RoundRect, Cell(s.X), Cell(s.Y), Cell(s.W), Cell(s.H), Cell(s.R), style) },
            "fan" => DeviceDrawing.FanFace(Cell(s.X + s.W / 2), Cell(s.Y + s.W / 2), Cell(s.W / 2)).ToArray(),
            _ => throw new InvalidDataException($"unknown drawing part: {s.Kind}"),
        };
    }

    static Polyline StripPath(DefinitionStrip s) => ReadPath(s.D).Flatten().OrderByDescending(l => l.Length).First();

    static List<KeySlot>? Plan(DefinitionKeyboard k, IReadOnlyList<string> names) => k.Rows == null
        ? KeyboardPlan.For(names)
        : KeyboardPlan.Build(k.Rows.Select(r => new KeyboardPlan.Row(r.X, r.Y, r.Keys.Select<JsonElement, object>(e => e.ValueKind switch
        {
            JsonValueKind.String => e.GetString()!,
            JsonValueKind.Number => e.GetDouble(),
            _ => throw new InvalidDataException("a key row can only contain names and numbers"),
        }).ToList())));

    public static bool Matches(DeviceDefinition def, RgbDevice d)
    {
        var m = def.Match;
        if (m.LedCount > 0 && m.LedCount != d.ColorCount) return false;
        bool usb = m.Usb.Count > 0 && d.UsbId is { } id && m.Usb.Contains(id);
        bool name = !string.IsNullOrWhiteSpace(m.Name) && d.Name.Contains(m.Name, StringComparison.OrdinalIgnoreCase);
        if (m.Usb.Count > 0 && !string.IsNullOrWhiteSpace(m.Name)) return (usb || d.UsbId == null) && name;
        return usb || name;
    }

    public static DeviceDefinition? Find(string name, string? id) => All.FirstOrDefault(def => Describes(def, name, id));

    public static bool Describes(DeviceDefinition def, string name, string? id)
    {
        var m = def.Match;
        if (id != null && m.Pci?.Contains(id) == true) return true;
        bool usb = id != null && m.Usb.Contains(id), hasName = !string.IsNullOrWhiteSpace(m.Name);
        bool named = hasName && name.Contains(m.Name!, StringComparison.OrdinalIgnoreCase);
        return m.Usb.Count > 0 && hasName ? named && (usb || id == null) : usb || named;
    }

    public static int[]? ChromaSlots(RgbDevice d) => All.FirstOrDefault(def => def.ChromaSlots != null && Matches(def, d))?.ChromaSlots;

    public static string? Draw(DeviceDrawing g)
    {
        foreach (var def in All)
            if (def.Repeat == null && Matches(def, g.Device) && Draw(def, g)) return Title(def, g);
        return null;
    }

    public static void DrawParts(DeviceDrawing g, DeviceDefinition def, int count)
    {
        int per = LedNames(def).Length;
        double dx = Cell(def.Repeat![0]), dy = Cell(def.Repeat[1]);
        for (int k = count - 1; k >= 0; k--)
        {
            double x = k * dx, y = (count - 1 - k) * dy;
            g.Parts.AddRange(def.Outline.SelectMany(Parts).Select(p => p.Shift(x, y)));
            for (int i = 0; i < def.Leds.Count; i++)
            {
                var (lx, ly, shape) = Surface(def.Leds[i]);
                g.Place(k * per + i, x + lx, y + ly, shape);
            }
            foreach (var s in def.Strips ?? new())
                g.Strip(ReadPath(s.D).Map(1, x, y).Flatten().OrderByDescending(l => l.Length).First(),
                    (s.Leds ?? Enumerable.Range(0, per).ToList()).Select(i => k * per + i).ToList(), Cell(s.Width), Cell(s.Gap));
        }
        g.Width = Cell(def.WidthMm) + (count - 1) * dx;
        g.Height = Cell(def.HeightMm) + (count - 1) * dy;
    }

    public static string? Draw(DeviceDrawing g, DeviceDefinition def) => Draw(def, g) ? Title(def, g) : null;

    public static string[] LedNames(DeviceDefinition def)
    {
        var names = def.Keyboard is not { } k ? new List<string>()
            : (k.Rows != null ? Plan(k, Array.Empty<string>())! : KeyboardPlan.Full(KeyboardPlan.WindowsLayoutIsIso())).Select(s => "Key: " + s.Names[0]).ToList();
        if (def.LedsByName != null) names.AddRange(def.LedsByName.Keys);
        int count = Math.Max(def.Leds.Count, (def.Strips ?? new()).SelectMany(s => s.Leds ?? new()).DefaultIfEmpty(-1).Max() + 1);
        while (names.Count < count) names.Add("");
        return names.ToArray();
    }

    public static bool Apply(DeviceDefinition def, RgbDevice d)
    {
        var g = new DeviceDrawing(d);
        if (!Draw(def, g)) return false;
        string title = Title(def, g);
        d.Outline.Clear();
        d.Groups.Clear();
        g.Finish();
        d.ShapeName = title;
        return true;
    }

    static string Title(DeviceDefinition def, DeviceDrawing g)
    {
        var attached = g.Device.Zones.Where(z => z.IsResizable).SelectMany(z => Enumerable.Range(z.StartIndex, z.LedCount)).ToHashSet();
        int missing = Enumerable.Range(0, g.Placed.Length).Count(i => !g.Placed[i] && !attached.Contains(i));
        return def.Name + (missing > 0 ? T($" · {missing} LEDs undefined") : "");
    }

    static bool Draw(DeviceDefinition def, DeviceDrawing g)
    {
        var d = g.Device;
        void Put(int i, DefinitionLed l) { var (x, y, shape) = Surface(l); g.Place(i, x, y, shape); }

        if (def.LedsByName is { Count: > 0 } names)
        {
            var byName = new Dictionary<string, DefinitionLed>(names, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < d.ColorCount && i < d.LedNames.Length; i++)
                if (byName.TryGetValue(d.LedNames[i], out var l)) Put(i, l);
        }
        for (int i = 0; i < d.ColorCount && i < def.Leds.Count; i++)
            if (!g.Placed[i]) Put(i, def.Leds[i]);

        if (def.Keyboard is { } k && Plan(k, d.LedNames) is { } plan) g.Keys(plan, Cell(k.X), Cell(k.Y));

        foreach (var s in def.Strips ?? new())
        {
            var leds = (s.Leds ?? (s.Zone == null ? Enumerable.Range(0, d.ColorCount)
                    : d.Zones.Where(z => z.Name.Contains(s.Zone, StringComparison.OrdinalIgnoreCase)).SelectMany(z => Enumerable.Range(z.StartIndex, z.LedCount))))
                .Where(i => i >= 0 && i < d.ColorCount).ToList();
            g.Strip(StripPath(s), leds, Cell(s.Width), Cell(s.Gap), keep: leds.All(i => g.Placed[i]));
        }

        if (!g.Placed.Contains(true) && !(d.ColorCount == 0 && def.IsPictureOnly)) return false;
        g.Parts.AddRange(def.Outline.SelectMany(Parts));
        g.Width = Cell(def.WidthMm);
        g.Height = Cell(def.HeightMm);
        g.HideEmptyCells();
        return true;
    }

    public static DeviceDefinition FromDevice(RgbDevice d)
    {
        double Mm(double cells) => Math.Round(cells * DeviceShapes.CellMm, 2);
        string PathMm(string path, double dx, double dy) => VectorPath.Parse(path).Map(DeviceShapes.CellMm, dx * DeviceShapes.CellMm, dy * DeviceShapes.CellMm).ToString();
        DefinitionLed Led(int i)
        {
            var (x, y) = d.LocalPoints[i];
            var s = d.LedShapes[i];
            var led = new DefinitionLed { X = Mm(x), Y = Mm(y), Key = s.IsKey };
            switch (s.Form)
            {
                case LedForm.Rect: led.Kind = "rect"; led.W = Mm(s.W); led.H = Mm(s.H); led.R = Mm(s.Radius); break;
                case LedForm.Ellipse: led.Kind = "circle"; led.W = Mm(s.W); led.H = Mm(s.H); break;
                case LedForm.Path: led.D = PathMm(s.Path!, x, y); break;
                case LedForm.Stroke: led.D = PathMm(s.Path!, x, y); led.Width = Mm(s.W); break;
            }
            return led;
        }
        var def = new DeviceDefinition
        {
            Name = d.Name,
            Match = new DefinitionMatch { Usb = d.UsbId is { } id ? new() { id } : new(), Name = d.Name, LedCount = d.ColorCount },
            WidthMm = Mm(d.Width),
            HeightMm = Mm(d.Height),
            Outline = d.Outline.Select(o => o.Path is { } path
                ? new DefinitionShape { Kind = "path", D = PathMm(path, 0, 0) }
                : new DefinitionShape { Kind = o.Kind == OutlineKind.Circle ? "circle" : "rect", X = Mm(o.X), Y = Mm(o.Y), W = Mm(o.W), H = Mm(o.H), R = Mm(o.Radius) }).ToList(),
        };
        for (int i = 0; i < def.Outline.Count; i++)
            if (d.Outline[i].Style != PartStyle.Body) def.Outline[i].Style = d.Outline[i].Style.ToString().ToLowerInvariant();
        if (d.LedShapes.Any(s => s.Form == LedForm.None))
            def.LedsByName = Enumerable.Range(0, d.ColorCount).Where(i => d.HasLed(i) && i < d.LedNames.Length && d.LedNames[i].Length > 0)
                .GroupBy(i => d.LedNames[i]).ToDictionary(x => x.Key, x => Led(x.First()));
        else def.Leds = Enumerable.Range(0, d.ColorCount).Select(Led).ToList();
        if (def.Outline.Count == 0)
            def.Outline.Add(new DefinitionShape { W = def.WidthMm, H = def.HeightMm, R = 6 });
        return def;
    }

    static readonly Regex Reserved = new(@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)\s*(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Serialize(DeviceDefinition def) => JsonSerializer.Serialize(def, Json);

    public static string SaveUser(DeviceDefinition def)
    {
        Directory.CreateDirectory(UserFolder);
        var safe = string.Concat(def.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        if (safe.Length > 100) safe = safe[..100];
        // NUL.json bir dosya değil, Windows'un aygıtı
        if (safe.Length == 0 || Reserved.IsMatch(safe)) safe = "device " + safe;
        var path = Path.Combine(UserFolder, safe.TrimEnd() + ".json");
        File.WriteAllText(path, Serialize(def));
        Reload();
        return path;
    }
}
