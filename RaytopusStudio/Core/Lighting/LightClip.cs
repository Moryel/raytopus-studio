using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace RaytopusStudio.Core.Lighting;

// videonun küçük renk haritası; kareler W*H*3 bayt, art arda
public sealed class LightClip(byte[] frames)
{
    public const int W = 48, H = 27, Fps = 15, MaxSeconds = 60, FrameBytes = W * H * 3, MaxFrames = Fps * MaxSeconds;

    static readonly byte[] Magic = "RCL1"u8.ToArray();
    static readonly ConcurrentDictionary<string, LightClip?> Loaded = new();

    public int Count { get; } = frames.Length / FrameBytes;
    public double Seconds => Count / (double)Fps;
    public byte[] Frames => frames;

    public static string Folder => Path.Combine(AppPaths.Data, "videolar");

    // başkasının profilinden gelebilir, yol değil yalnızca kimlik kabul edilir
    public static bool IsId(string? id) => id is { Length: 16 } && id.All(char.IsAsciiHexDigitLower);

    static string PathOf(string id) => Path.Combine(Folder, id + ".klip");

    public string Save()
    {
        string id = Convert.ToHexStringLower(SHA256.HashData(frames))[..16], path = PathOf(id);
        Directory.CreateDirectory(Folder);
        string temp = path + ".yeni";
        using (var f = File.Create(temp))
        {
            f.Write(Magic);
            f.Write(BitConverter.GetBytes(Count));
            using var z = new DeflateStream(f, CompressionLevel.Optimal);
            z.Write(frames);
        }
        File.Move(temp, path, overwrite: true);
        Loaded[id] = this;
        return id;
    }

    public static LightClip? Find(string? id) => IsId(id) ? Loaded.GetOrAdd(id!, i => Read(PathOf(i))) : null;

    public static LightClip? Read(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            Span<byte> head = stackalloc byte[8];
            f.ReadExactly(head);
            int count = BitConverter.ToInt32(head[4..]);
            if (!head[..4].SequenceEqual(Magic) || count is < 1 or > MaxFrames) return null;
            var data = new byte[count * FrameBytes];
            using var z = new DeflateStream(f, CompressionMode.Decompress);
            z.ReadExactly(data);
            return new LightClip(data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    // x, y 0-1; iki kare arası yumuşatılır
    public (double R, double G, double B) At(double x, double y, double t)
    {
        double f = t * Fps % Count;
        if (f < 0) f += Count;
        int a = Math.Min((int)f, Count - 1), b = (a + 1) % Count;
        double k = f - a, px = Math.Clamp(x, 0, 1) * (W - 1), py = Math.Clamp(y, 0, 1) * (H - 1);
        int x0 = (int)px, y0 = (int)py, dx = x0 < W - 1 ? 3 : 0, dy = y0 < H - 1 ? W * 3 : 0;
        double ax = px - x0, ay = py - y0;
        int at = (y0 * W + x0) * 3;
        return (Mix(0), Mix(1), Mix(2));

        double Mix(int ch) => One(a * FrameBytes + at + ch) * (1 - k) + One(b * FrameBytes + at + ch) * k;
        double One(int i) => (frames[i] * (1 - ax) + frames[i + dx] * ax) * (1 - ay) + (frames[i + dy] * (1 - ax) + frames[i + dy + dx] * ax) * ay;
    }
}
