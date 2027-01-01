using System.IO;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Peripherals;

namespace RaytopusStudio.Core.Native;

// Describe: kanal adı ve LED sayısı verilir, cihaz döner
public sealed record NativeCandidate(string Path, Func<IReadOnlyDictionary<string, int>?, RgbDevice> Describe, Func<RgbDevice, LightDriver> Open);

// Failed: USB kimliği, neden
public sealed record NativeScan(IReadOnlyList<NativeCandidate> Found, IReadOnlyDictionary<string, string> Failed)
{
    public static readonly NativeScan Empty = new(Array.Empty<NativeCandidate>(), new Dictionary<string, string>());
}

// cihazlara soru sorar, arka planda çağrılmalı
public sealed class NativeScanner(Func<IReadOnlyList<CardSlot>>? cards = null)
{
    readonly Func<IReadOnlyList<CardSlot>> _cards = cards ?? NvidiaCards.Scan;
    readonly Dictionary<string, CardLayout> _cardLayouts = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, AuraConfig> _aura = new(StringComparer.OrdinalIgnoreCase);
    // hiç unutulmaz, sürülen klavyeye yeniden sormak cevapları karıştırabiliyor
    readonly Dictionary<string, bool> _iso = new(StringComparer.OrdinalIgnoreCase);

    readonly Dictionary<string, LogitechLights> _logitech = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<(int Channel, string Name, int Leds)>> _nzxt = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, SinowealthModel> _sinowealth = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, int> _silent = new(StringComparer.OrdinalIgnoreCase);

    public void Forget()
    {
        lock (_aura) _aura.Clear();
        LightModels.Forgive(SinowealthModel.Id);
        foreach (var m in CardModel.All) LightModels.Forgive(m.UsbId);
    }

    public NativeScan Scan()
    {
        var list = new List<NativeCandidate>();
        var failed = new Dictionary<string, string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> plugged = new(StringComparer.OrdinalIgnoreCase), open = new(StringComparer.OrdinalIgnoreCase);
        foreach (var path in HidDevice.AllPaths().OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (UsbScanner.ParseVidPid(path) is not { } id) continue;
            plugged.Add($"{id.Vid}:{id.Pid}");
            ushort vid = Convert.ToUInt16(id.Vid, 16), pid = Convert.ToUInt16(id.Pid, 16);
            try
            {
                var c = vid switch
                {
                    0x1532 => Razer(path, pid),
                    AuraLight.Vid => Aura(path, pid) ?? RogMouse(path, pid) ?? RogKeyboard(path, pid),
                    LightingNodeModel.Vid => Node(path, pid) ?? Keyboard(path, pid) ?? Mat(path, pid),
                    SteelSeriesModel.Vid => SteelSeries(path, pid),
                    LogitechModel.Vid => Logitech(path, pid),
                    0x0951 or 0x03F0 => HyperX(path, vid, pid),
                    SinowealthModel.Vid => Sinowealth(path, pid),
                    NzxtModel.Vid => Nzxt(path, pid),
                    CoolerMasterModel.Vid => CoolerMaster(path, pid),
                    0x1E7D or 0x10F5 => Roccat(path, vid, pid),
                    _ => null,
                };
                if (c != null) open.Add($"{id.Vid}:{id.Pid}");
                if (c != null && seen.Add(PhysicalId(path))) list.Add(c);
            }
            catch (Exception ex)
            {
                failed[$"{id.Vid}:{id.Pid}"] = ex.Message;
                open.Add($"{id.Vid}:{id.Pid}");
                Log.State($"Direct USB · {id.Vid}:{id.Pid}", "could not open: " + ex.Message);
            }
        }
        Cards(list, plugged, open);
        LightModels.Seen(plugged, open);
        return new NativeScan(list, failed);
    }

    void Cards(List<NativeCandidate> list, HashSet<string> plugged, HashSet<string> open)
    {
        foreach (var slot in _cards())
        {
            plugged.Add(slot.Id);
            if (CardModel.Find(slot.Id) is not { } m || LightModels.IsRefused(m.UsbId)) continue;
            string path = $"nvapi#{slot.Index}#{slot.Id}";
            if (!_cardLayouts.TryGetValue(path, out var layout))
            {
                string why = "no answer";
                try { layout = CardLight.Probe(slot.Open(), m); }
                catch (IOException ex) { why = ex.Message; }
                if (layout == null)
                {
                    LightModels.Refuse(m.UsbId);
                    Log.Info("Graphics card", $"{m.Name}: lighting controller not recognized, left to OpenRGB · {why}");
                    continue;
                }
                _cardLayouts[path] = layout;
                Log.Info("Graphics card", $"{m.Name}: {layout.LedCount} LED ({layout.Way.Family})");
            }
            open.Add(slot.Id);
            list.Add(new NativeCandidate(path, _ => m.Describe(path, slot.Index, layout), _ => CardLight.Open(slot.Open(), m, layout)));
        }
    }

    static NativeCandidate? Razer(string path, ushort pid)
    {
        if (RazerModel.Find(pid) is not { } m || LightModels.IsRefused(m.UsbId) || InterfaceOf(path) != m.Interface) return null;
        if (HidDevice.Describe(path)?.Feature != RazerHid.ReportSize + 1) return null;
        return new NativeCandidate(path, _ => m.Describe(path), _ => RazerLight.Open(path, m));
    }

    // arayüz numarası, tek arayüzlü üründe yolda yazmıyor
    static NativeCandidate? SteelSeries(string path, ushort pid)
    {
        if (SteelSeriesModel.Find(pid) is not { } m || LightModels.IsRefused(m.UsbId) || Math.Max(0, InterfaceOf(path)) != m.Interface || !m.IsChannel(HidDevice.Describe(path))) return null;
        return new NativeCandidate(path, _ => m.Describe(path), _ => SteelSeriesLight.Open(path, m));
    }

    static NativeCandidate? Mat(string path, ushort pid)
    {
        if (CorsairMatModel.Find(pid) is not { } m || LightModels.IsRefused(m.UsbId) || !m.IsChannel(HidDevice.Describe(path))) return null;
        return new NativeCandidate(path, _ => m.Describe(path), _ => CorsairMatLight.Open(path, m));
    }

    static NativeCandidate? HyperX(string path, ushort vid, ushort pid)
    {
        if (HyperXModel.Find(vid, pid) is not { } m || LightModels.IsRefused(m.UsbId) || Math.Max(0, InterfaceOf(path)) != m.Interface || !m.IsChannel(HidDevice.Describe(path))) return null;
        return new NativeCandidate(path, _ => m.Describe(path), _ => HyperXLight.Open(path, m));
    }

    static NativeCandidate? RogKeyboard(string path, ushort pid)
    {
        if (RogKeyboardModel.Find(pid) is not { } m || LightModels.IsRefused(m.UsbId) || Math.Max(0, InterfaceOf(path)) != m.Interface || !RogKeyboardModel.IsChannel(HidDevice.Describe(path))) return null;
        return new NativeCandidate(path, _ => m.Describe(path), _ => RogKeyboardLight.Open(path, m));
    }

    NativeCandidate? Nzxt(string path, ushort pid)
    {
        if (NzxtModel.Find(pid) is not { } m || LightModels.IsRefused(m.UsbId) || !NzxtModel.IsChannel(HidDevice.Describe(path))) return null;
        if (!_nzxt.TryGetValue(path, out var parts))
        {
            using var port = NzxtLight.Port(path);
            parts = m.Accessories(NzxtLight.ReadAccessories(port) ?? throw new IOException(T("The NZXT controller is not answering")));
            if (parts.Count == 0) throw new IOException(T("The NZXT controller reports no lights Raytopus knows"));
            _nzxt[path] = parts;
            Log.Info("Direct USB", $"{m.Name}: {string.Join(", ", parts.Select(p => p.Name))}");
        }
        return new NativeCandidate(path, _ => m.Describe(path, parts), _ => NzxtLight.Open(path, m, parts));
    }

    static NativeCandidate? Roccat(string path, ushort vid, ushort pid)
    {
        if (RoccatModel.Find(vid, pid) is { } m)
        {
            if (LightModels.IsRefused(m.UsbId) || Math.Max(0, InterfaceOf(path)) != m.Interface || !m.IsChannel(HidDevice.Describe(path))) return null;
            return new NativeCandidate(path, _ => m.Describe(path), _ => new RoccatLight(RoccatLight.Port(path), m));
        }
        if (RoccatKeyboardModel.Find(vid, pid) is not { } k || LightModels.IsRefused(k.UsbId) || !k.IsControl(InterfaceOf(path), HidDevice.Describe(path))) return null;
        // renkler klavyenin ayrı bir kanalından gidiyor; aynı modelden iki tane takılıysa hangisinin olduğu anlaşılmıyor
        var lights = HidDevice.FindPaths(vid, pid).Where(p => k.IsLights(InterfaceOf(p), HidDevice.Describe(p))).ToList();
        if (lights.Count != 1) throw new IOException(T("Could not open the keyboard's light channel"));
        return new NativeCandidate(path, _ => k.Describe(path), _ => RoccatKeyboardLight.Open(path, lights[0], k));
    }

    static NativeCandidate? CoolerMaster(string path, ushort pid)
    {
        if (CoolerMasterModel.Find(pid) is not { } m || LightModels.IsRefused(m.UsbId) || InterfaceOf(path) != m.Interface || !m.IsChannel(HidDevice.Describe(path))) return null;
        return new NativeCandidate(path, _ => m.Describe(path), _ => CoolerMasterLight.Open(path, m));
    }

    static NativeCandidate? RogMouse(string path, ushort pid)
    {
        if (RogMouseModel.Find(pid) is not { } m || LightModels.IsRefused(m.UsbId) || Math.Max(0, InterfaceOf(path)) != m.Interface || !RogMouseModel.IsChannel(HidDevice.Describe(path))) return null;
        return new NativeCandidate(path, _ => m.Describe(path), _ => RogMouseLight.Open(path, m));
    }

    NativeCandidate? Sinowealth(string path, ushort pid)
    {
        if (pid != SinowealthModel.Pid || LightModels.IsRefused(SinowealthModel.Id) || InterfaceOf(path) != 1 || !SinowealthModel.IsChannel(HidDevice.Describe(path))) return null;
        if (!_sinowealth.TryGetValue(path, out var m))
        {
            using var port = HidDevice.OpenFeature(path) ?? throw new IOException(T("Could not open the keyboard's light channel"));
            byte? id = SinowealthLight.ReadModel(port);
            m = id is { } known ? SinowealthModel.Find(known) : null;
            Log.Info($"Direct USB · {SinowealthModel.Id}", id == null ? "the keyboard did not tell its model" : $"model {id:X2}: {m?.Name ?? "not known, left alone"}");
            if (m == null) { LightModels.Refuse(SinowealthModel.Id); return null; }
            _sinowealth[path] = m;
        }
        return new NativeCandidate(path, _ => m.Describe(path), _ => SinowealthLight.Open(path, m));
    }

    NativeCandidate? Logitech(string path, ushort pid)
    {
        if (LogitechModel.Find(pid) is not { } m || LightModels.IsRefused(m.UsbId) || !LogitechModel.IsChannel(HidDevice.Describe(path))) return null;
        if (!_logitech.TryGetValue(path, out var lights))
        {
            using var link = LogitechLight.Link(path, m) ?? throw new IOException(T("Could not open the Logitech channel"));
            // yeni takılan ürün ilk soruda susabiliyor
            if (link.Ping(LogitechHidpp.WiredDevice) == null && (_silent[path] = _silent.GetValueOrDefault(path) + 1) < 3) throw new IOException(T("The Logitech device is not answering"));
            _silent.Remove(path);
            lights = LogitechLights.Read(link, m);
            if (lights == null) { LightModels.Refuse(m.UsbId); return null; }
            _logitech[path] = lights;
            Log.Info("Direct USB", $"{m.Name}: {lights.LedNames.Length} LEDs ({lights.Kind})");
        }
        return new NativeCandidate(path, _ => m.Describe(path, lights), _ => LogitechLight.Open(path, m, lights));
    }

    NativeCandidate? Aura(string path, ushort pid)
    {
        if (!AuraLight.Pids.Contains(pid) || HidDevice.Describe(path) is not { UsagePage: 0xFF72, Input: 65, Output: 65 }) return null;
        AuraConfig? cfg;
        lock (_aura) _aura.TryGetValue(path, out cfg);
        if (cfg == null)
        {
            using var port = HidDevice.OpenPath(path) ?? throw new IOException(T("Could not open the Aura controller (another program may have locked it)"));
            cfg = AuraLight.ReadConfig(port) ?? throw new IOException(T("The Aura controller did not report its configuration"));
            lock (_aura) _aura[path] = cfg;
            Log.Info("Direct USB", $"Aura {cfg.Firmware}: {cfg.Onboard} onboard LEDs (12V headers {cfg.Headers}), ARGB headers {cfg.ArgbMax.Length} (at most {string.Join("/", cfg.ArgbMax)})");
        }
        return new NativeCandidate(path, sizes => AuraLight.Describe(path, cfg, sizes), d => AuraLight.Open(path, cfg, d));
    }

    static NativeCandidate? Node(string path, ushort pid)
    {
        if (LightingNodeModel.Find(pid) is not { } m || HidDevice.Describe(path) is not { Input: 17, Output: 65 }) return null;
        return new NativeCandidate(path, sizes => m.Describe(path, sizes), d => LightingNodeLight.Open(path, d));
    }

    NativeCandidate? Keyboard(string path, ushort pid)
    {
        if (CorsairKeyboardModel.Find(pid) is not { } m || !CorsairKeyboardModel.IsCommandChannel(HidDevice.Describe(path))) return null;
        if (!_iso.TryGetValue(path, out bool iso))
        {
            using var link = new CorsairLink(HidDevice.OpenPath(path) ?? throw new IOException(T("Could not open the keyboard's command channel (another program may have locked it)")));
            _iso[path] = iso = m.IsIso(link);
            Log.Info("Direct USB", $"{m.Name}: {(iso ? "European (ISO)" : "American (ANSI)")} layout");
        }
        return new NativeCandidate(path, _ => m.Describe(path, iso), d => CorsairKeyboardLight.Open(path, d));
    }

    public static int InterfaceOf(string path)
    {
        int i = path.IndexOf("&mi_", StringComparison.OrdinalIgnoreCase);
        return i >= 0 && i + 6 <= path.Length && int.TryParse(path.AsSpan(i + 4, 2), System.Globalization.NumberStyles.HexNumber, null, out int n) ? n : -1;
    }

    // "hid#vid_1532&pid_0099&mi_03&col01#9&1a2b&0&0000" -> VID/PID + arayüz + "9&1a2b&0"
    public static string PhysicalId(string path)
    {
        var parts = path.Split('#');
        if (parts.Length < 3) return path;
        string id = System.Text.RegularExpressions.Regex.Replace(parts[1], "&col[0-9a-f]{2}", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        int cut = parts[2].LastIndexOf('&');
        return id + "#" + (cut > 0 ? parts[2][..cut] : parts[2]);
    }
}