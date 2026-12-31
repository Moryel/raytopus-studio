using System.IO;
using System.Text.RegularExpressions;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Native;
using RaytopusStudio.Core.Peripherals;

namespace RaytopusStudio.Core.Discovery;

// yalnızca okuma komutu gönderir, satırlar rapora İngilizce yazılır
public static class DeviceProbe
{
    const int MaxLog = 5, MaxLine = 200;
    const ushort SecurityKeys = 0xF1D0;

    public static List<string> Run(ReportedDevice d, string? lightName = null)
    {
        var lines = new List<string> { "Other programs open: " + Programs(VendorSoftware.Processes()) };
        if (d.Kind != DeviceType.Gpu)
        {
            var paths = PathsOf(d.Id);
            foreach (var g in paths.GroupBy(HidDevice.AccessOf).OrderBy(g => g.Key, StringComparer.Ordinal))
                lines.Add($"{g.Key}: {string.Join(", ", g.Select(DeviceReport.InterfaceOf).Distinct().Order(StringComparer.Ordinal))}");
            if (d.Id.StartsWith("1532:", StringComparison.Ordinal)) lines.AddRange(Razer(paths, RazerModel.Find(Convert.ToUInt16(d.Id[5..9], 16))));
            if (d.Id.Equals(SinowealthModel.Id, StringComparison.OrdinalIgnoreCase)) lines.AddRange(Sinowealth(paths));
        }
        lines.AddRange(LogLines(ReadLog(), d.Id, d.Name, lightName));
        return lines;
    }

    public static string Programs(IReadOnlySet<string> processes)
    {
        var open = VendorSoftware.Running(processes);
        if (processes.Contains("OpenRGB")) open.Add("OpenRGB");
        return open.Count == 0 ? "none" : string.Join(", ", open.Order(StringComparer.Ordinal));
    }

    static List<string> PathsOf(string id) => id.Split(':') is [var v, var p, ..] ? HidDevice.FindPaths(Convert.ToUInt16(v, 16), Convert.ToUInt16(p, 16)) : [];

    static IEnumerable<string> Razer(List<string> paths, RazerModel? model)
    {
        foreach (var path in paths)
        {
            if (HidDevice.Describe(path)?.Feature != RazerHid.ReportSize + 1) continue;
            using var port = HidDevice.OpenFeature(path);
            yield return $"Razer {DeviceReport.InterfaceOf(path)}: {(port == null ? "could not open" : Razer(port, model?.LedId))}";
        }
    }

    static IEnumerable<string> Sinowealth(List<string> paths)
    {
        foreach (var path in paths.Where(p => SinowealthModel.IsChannel(HidDevice.Describe(p))))
        {
            using var port = HidDevice.OpenFeature(path);
            byte? id = port == null ? null : SinowealthLight.ReadModel(port);
            yield return "SinoWealth model: " + (id == null ? "no answer" : $"{id:X2}, {SinowealthModel.Find(id.Value)?.Name ?? "not known"}");
        }
    }

    // hangi işlem kimliğine ve hangi ışık ailesine cevap verdiği
    public static string Razer(IFeaturePort port, byte? led = null)
    {
        var last = RazerHid.Status.Timeout;
        // bilinmeyen modelde bölgesiz, arka ışık ve logo
        byte[] leds = led is { } own ? [own] : [0x00, 0x05, 0x04];
        foreach (byte id in new byte[] { 0x1F, 0x3F, 0xFF })
        {
            var hid = new RazerHid(port, id);
            if ((last = hid.Send(0x00, 0x81, 0x02, []).Status) != RazerHid.Status.Ok) continue;
            string Ask(byte cls, byte cmd) => string.Join("; ", leds.Select(at =>
            {
                var (args, status) = hid.Send(cls, cmd, 0x03, [0x01, at, 0x00]);
                return $"{at:X2} " + (status == RazerHid.Status.Ok && args is { Length: > 2 } ? $"ok, brightness {args[2]}" : status.ToString().ToLowerInvariant());
            }));
            return $"answers to {id:X2} · extended light {Ask(0x0F, 0x84)} · standard light {Ask(0x03, 0x83)}";
        }
        return "no answer, " + last.ToString().ToLowerInvariant();
    }

    static string[] ReadLog()
    {
        try
        {
            using var file = new FileStream(Log.TodayPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            var buffer = new char[Log.MaxBytesPerDay * 2];
            return new string(buffer, 0, reader.ReadBlock(buffer)).Split('\n');
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    // öteki cihazları sayan satırlar alınmaz: durum satırında cihaz köşeli ayraçta geçmeli
    public static IEnumerable<string> LogLines(IEnumerable<string> log, string id, string name, string? lightName)
    {
        bool Named(string s) => new[] { id, name, lightName }.Any(n => !string.IsNullOrEmpty(n) && s.Contains(n, StringComparison.OrdinalIgnoreCase));
        return log.Select(l => Regex.Match(l.TrimEnd(), @"^(\d\d:\d\d:\d\d)\.\d+ (STATE|WARN|ERROR)\s+(\[[^\]]*\]) (.*)$"))
            .Where(m => m.Success && (Named(m.Groups[3].Value) || m.Groups[2].Value != "STATE" && Named(m.Groups[4].Value)))
            .Select(m => $"{m.Groups[1].Value} {m.Groups[3].Value} {m.Groups[4].Value}")
            .Select(l => Regex.Replace(l, @"\\\\\S+", "(path)").Replace('`', '\''))
            .Select(l => l.Length > MaxLine ? l[..MaxLine] : l).TakeLast(MaxLog);
    }

    // cihazın kendi bildirdiği özellik raporları; anahtar: arayüz ve rapor numarası
    public static Dictionary<string, byte[]> ReadReports(ReportedDevice d)
    {
        var read = new Dictionary<string, byte[]>();
        long start = Environment.TickCount64;
        foreach (var path in PathsOf(d.Id))
        {
            if (HidDevice.Describe(path) is not { Feature: > 0 } c || c.UsagePage == SecurityKeys) continue;
            using var port = HidDevice.OpenFeature(path);
            if (port == null) continue;
            foreach (byte report in HidDevice.FeatureIds(path))
            {
                if (read.Count >= 64 || Environment.TickCount64 - start > 8000) return read;
                if (port.Get(report) is { } bytes) read[$"{DeviceReport.InterfaceOf(path)} report {report:X2}"] = bytes;
            }
        }
        return read;
    }

    // değerler yazılmaz, içlerinde seri numarası olabilir; yalnızca rengin yeri yazılır
    public static string Compare(IReadOnlyDictionary<string, byte[]> red, IReadOnlyDictionary<string, byte[]> green, IReadOnlyDictionary<string, byte[]> blue)
    {
        var found = new List<string>();
        int changed = 0;
        foreach (var (key, r) in red.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!green.TryGetValue(key, out var g) || !blue.TryGetValue(key, out var b) || g.Length != r.Length || b.Length != r.Length) continue;
            if (!r.AsSpan().SequenceEqual(g) || !r.AsSpan().SequenceEqual(b)) changed++;
            char Channel(int i) => Peak(r[i], g[i], b[i]) ? 'R' : Peak(g[i], r[i], b[i]) ? 'G' : Peak(b[i], r[i], g[i]) ? 'B' : '-';
            var places = new List<int>();
            string order = "";
            for (int i = 0; i + 2 < r.Length; i++)
            {
                string at = $"{Channel(i)}{Channel(i + 1)}{Channel(i + 2)}";
                if (at.Contains('-') || at.Distinct().Count() < 3 || order != "" && at != order) continue;
                order = at;
                places.Add(i);
                i += 2;
            }
            if (places.Count > 0)
                found.Add($"{key} ({r.Length} bytes): {order} at byte {string.Join(", ", places.Take(12))}{(places.Count > 12 ? "…" : "")}, {places.Count} in all");
        }
        if (found.Count > 0) return string.Join(" · ", found.Take(8));
        return red.Count == 0 ? "the device gives no readable reports" : $"no color found, {changed} of {red.Count} reports changed";
    }

    static bool Peak(byte own, byte a, byte b) => own >= 32 && a <= own / 4 && b <= own / 4;
}
