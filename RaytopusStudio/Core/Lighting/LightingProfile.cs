using System.Text.Json;
using System.Text.Json.Serialization;

namespace RaytopusStudio.Core.Lighting;

public enum BlendMode { Normal, Add, Multiply, Screen, Lighten }

public enum PlaybackStart { Always, Random, AnyKey, SelectedKeys }

public enum PlaybackEnd { Loop, Count, SelectedKeys }

public sealed class ColorStop
{
    // 0-1
    public double Pos { get; set; }
    public string Color { get; set; } = "#FFFFFF";
}

public sealed class LightGroup
{
    public string Name { get; set; } = T("Group");
    public bool Visible { get; set; } = true;
    public bool Collapsed { get; set; }
}

public sealed class LightLayer
{
    public string? Name { get; set; }
    public string? Group { get; set; }
    public string EffectId { get; set; } = "rainbow-wave";
    public string Color1 { get; set; } = "#00DCFF";
    public string Color2 { get; set; } = "#FF00A0";
    public List<ColorStop> Stops { get; set; } = new();
    public bool RandomColors { get; set; }
    public double Speed { get; set; } = 1;
    // yoksa efektin varsayılanı
    public Dictionary<string, double> Params { get; set; } = new();
    // LightClip kimliği
    public string? Clip { get; set; }
    public string? ClipName { get; set; }
    // 0-1
    public double Opacity { get; set; } = 1;
    public BlendMode Blend { get; set; } = BlendMode.Normal;
    public bool Enabled { get; set; } = true;
    [JsonIgnore] public bool Solo { get; set; }

    public PlaybackStart Start { get; set; } = PlaybackStart.Always;
    public PlaybackEnd End { get; set; } = PlaybackEnd.Loop;
    public int Count { get; set; } = 1;
    // tarama kodu
    public List<int> StartKeys { get; set; } = new();
    public List<int> EndKeys { get; set; } = new();

    public List<string> Targets { get; set; } = new();
    public Dictionary<string, string> Paint { get; set; } = new();

    [JsonIgnore]
    public bool ShowsBelow => Effect.ById(EffectId).ShowsBelow || Blend is BlendMode.Add or BlendMode.Lighten or BlendMode.Screen;

    [JsonIgnore]
    public bool IsPaint => EffectId == PaintEffect.EffectId;

    public LightLayer Clone()
    {
        var c = (LightLayer)MemberwiseClone();
        c.Targets = new List<string>(Targets);
        c.Paint = new Dictionary<string, string>(Paint);
        c.Params = new Dictionary<string, double>(Params);
        c.Stops = Stops.Select(s => new ColorStop { Pos = s.Pos, Color = s.Color }).ToList();
        c.StartKeys = new List<int>(StartKeys);
        c.EndKeys = new List<int>(EndKeys);
        return c;
    }

    public void Normalize()
    {
        static double Num(double v, double min, double max, double fallback) => double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;
        EffectId ??= "rainbow-wave";
        Color1 ??= "#00DCFF";
        Color2 ??= "#FF00A0";
        Stops ??= new();
        Stops.RemoveAll(s => s == null || s.Color == null || !double.IsFinite(s.Pos));
        if (Stops.Count > 64) Stops.RemoveRange(64, Stops.Count - 64);
        Params ??= new();
        StartKeys ??= new();
        EndKeys ??= new();
        Targets ??= new();
        Targets.RemoveAll(t => t == null);
        Paint ??= new();
        if (!LightClip.IsId(Clip)) Clip = null;
        if (ClipName?.Length > 80) ClipName = ClipName[..80];
        Speed = Num(Speed, .1, 3, 1);
        Opacity = Num(Opacity, 0, 1, 1);
        Count = Math.Clamp(Count, 1, 1000);
    }

    public static string LedKey(string deviceKey, int index) => $"{deviceKey}::{index}";

    // "anahtar::no"; false: tek LED değil
    public static bool TryParseLedKey(string s, out string deviceKey, out int index)
    {
        int at = s.LastIndexOf("::", StringComparison.Ordinal);
        deviceKey = at > 0 ? s[..at] : s;
        index = -1;
        return at > 0 && int.TryParse(s.AsSpan(at + 2), out index) && index >= 0;
    }
}

public sealed class LightingProfile
{
    public string Name { get; set; } = T("Profile");
    public List<LightLayer> Layers { get; set; } = new();
    public List<LightGroup> Groups { get; set; } = new();
    // exe adı, uzantısız
    public List<string> LinkedApps { get; set; } = new();
    // 0-1
    public double Brightness { get; set; } = 1;

    const int MaxLayers = 256, MaxName = 100;

    // başkasından gelmiş olabilir
    public static LightingProfile Read(string file)
    {
        var p = JsonSerializer.Deserialize<LightingProfile>(AppPaths.ReadText(file, 16), AppSettings.JsonOptions) ?? new();
        p.Normalize();
        return p;
    }

    public void Normalize()
    {
        static void Cut<T>(List<T> list) { if (list.Count > MaxLayers) list.RemoveRange(MaxLayers, list.Count - MaxLayers); }
        Name ??= "";
        if (Name.Length > MaxName) Name = Name[..MaxName];
        Layers ??= new();
        Groups ??= new();
        LinkedApps ??= new();
        Layers.RemoveAll(l => l == null);
        Groups.RemoveAll(g => g == null || string.IsNullOrWhiteSpace(g.Name));
        LinkedApps.RemoveAll(string.IsNullOrWhiteSpace);
        Cut(Layers);
        Cut(Groups);
        Cut(LinkedApps);
        Brightness = double.IsFinite(Brightness) ? Math.Clamp(Brightness, 0, 1) : 1;
        foreach (var l in Layers) l.Normalize();
    }

    // her yeri örten efekt, üstteki yağmur ya da yıldızların altına girer
    public int Add(LightLayer layer)
    {
        int at = Layers.Count;
        if (!layer.ShowsBelow && !layer.IsPaint)
            while (at > 0 && Layers[at - 1] is { ShowsBelow: true, Group: null }) at--;
        Layers.Insert(at, layer);
        return at;
    }

    public LightingProfile Clone(string? name = null) => new()
    {
        Name = name ?? Name,
        Brightness = Brightness,
        Layers = Layers.Select(l => l.Clone()).ToList(),
        Groups = Groups.Select(g => new LightGroup { Name = g.Name, Visible = g.Visible, Collapsed = g.Collapsed }).ToList(),
        LinkedApps = new List<string>(LinkedApps),
    };

    public static readonly string[] OwnNames = { "Rainbow", "Polar Night", "Fire", "Scanner", "Calm Blue", "Mine", "New profile" };

    public static List<LightingProfile> Presets() => new()
    {
        new() { Name = T("Rainbow"), Layers = { new() { EffectId = "rainbow-wave" } } },
        new()
        {
            Name = T("Polar Night"), Brightness = 0.8,
            Layers =
            {
                new() { EffectId = "aurora", Color1 = "#00FF8C", Color2 = "#6A00FF", Speed = 0.8 },
                new() { EffectId = "starlight", Color1 = "#FFFFFF", Color2 = "#000000", Opacity = 0.6, Blend = BlendMode.Add, Speed = 0.6 },
            },
        },
        new() { Name = T("Fire"), Layers = { new() { EffectId = "fire", Speed = 1.2 } } },
        new()
        {
            Name = T("Scanner"), Layers =
            {
                new() { EffectId = "static", Color1 = "#200008" },
                new() { EffectId = "scanner", Color1 = "#FF1E1E", Color2 = "#000000", Blend = BlendMode.Lighten },
            },
        },
        new() { Name = T("Calm Blue"), Brightness = 0.7, Layers = { new() { EffectId = "breathing", Color1 = "#0070FF", Speed = 0.5 } } },
    };
}
