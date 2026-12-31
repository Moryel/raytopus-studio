using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Icue;
using RaytopusStudio.Core.Input;
using RaytopusStudio.Core.Kraken;
using RaytopusStudio.Core.Lamps;
using RaytopusStudio.Core.Lighting;
using RaytopusStudio.Core.Peripherals;
using RaytopusStudio.Core.Razer;
static class Yardimci
{
    public static byte[] Str(string s)
    {
        var b = Encoding.UTF8.GetBytes(s);
        var r = new byte[2 + b.Length + 1];
        BinaryPrimitives.WriteUInt16LittleEndian(r, (ushort)(b.Length + 1));
        b.CopyTo(r, 2);
        return r;
    }
    public static void U32(List<byte> l, uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); l.AddRange(b); }
    public static void U16(List<byte> l, ushort v) { var b = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); l.AddRange(b); }

    // OpenRGB v3 cihaz verisi
    public static byte[] Controller(string name, string vendor, string location, int type,
        (string Name, uint Flags, uint CMin, uint CMax, uint ColorMode)[] modes, (string Name, int Leds, int W, int H)[] zones)
    {
        var l = new List<byte>();
        U32(l, 0); U32(l, (uint)type);
        l.AddRange(Str(name)); l.AddRange(Str(vendor)); l.AddRange(Str("desc")); l.AddRange(Str("1.0")); l.AddRange(Str("SN1")); l.AddRange(Str(location));
        U16(l, (ushort)modes.Length); U32(l, 0);
        foreach (var m in modes)
        {
            l.AddRange(Str(m.Name)); U32(l, 7); U32(l, m.Flags);
            U32(l, 0); U32(l, 0);            // hız min/maks
            U32(l, 0); U32(l, 100);          // parlaklık min/maks (v3)
            U32(l, m.CMin); U32(l, m.CMax);
            U32(l, 0); U32(l, 100);          // hız, parlaklık
            U32(l, 0); U32(l, m.ColorMode);  // yön, renk modu
            U16(l, (ushort)m.CMin);
            for (int i = 0; i < m.CMin; i++) { l.Add(1); l.Add(2); l.Add(3); l.Add(0); }
        }
        int total = 0;
        U16(l, (ushort)zones.Length);
        foreach (var z in zones)
        {
            l.AddRange(Str(z.Name)); U32(l, 1); U32(l, (uint)z.Leds); U32(l, (uint)z.Leds); U32(l, (uint)z.Leds);
            if (z.W > 0)
            {
                U16(l, (ushort)(8 + z.W * z.H * 4)); U32(l, (uint)z.H); U32(l, (uint)z.W);
                for (int i = 0; i < z.W * z.H; i++) U32(l, i < z.Leds ? (uint)i : 0xFFFFFFFF);
            }
            else U16(l, 0);
            total += z.Leds;
        }
        U16(l, (ushort)total);
        for (int i = 0; i < total; i++) { l.AddRange(Str($"LED {i}")); U32(l, 0); }
        U16(l, (ushort)total);
        for (int i = 0; i < total; i++) { l.Add(0); l.Add(0); l.Add(0); l.Add(0); }
        var arr = l.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(arr, (uint)arr.Length);
        return arr;
    }

    public const uint PerLed = 1 << 5, ModeColor = 1 << 6;

    public static void Reply(NetworkStream s, uint dev, uint id, byte[] data)
    {
        var h = new byte[16];
        "ORGB"u8.CopyTo(h);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(4), dev);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(8), id);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(12), (uint)data.Length);
        lock (s) { s.Write(h); s.Write(data); }
    }

    public static LedSurface Surf(string key, int ordinal, params double[] xs) => new()
    {
        Key = key, Ordinal = ordinal, Xs = xs, Ys = new double[xs.Length], Frame = new Rgb[xs.Length],
    };

    public static bool Inside(RgbDevice d) => d.LocalPoints.All(p => p.X >= 0 && p.Y >= 0 && p.X <= d.Width && p.Y <= d.Height);
    public static int Distinct(RgbDevice d) => d.LocalPoints.Select(p => (Math.Round(p.X, 2), Math.Round(p.Y, 2))).Distinct().Count();

    public static readonly byte[][] Controllers =
    {
        Controller("Fake Razer Mouse", "Razer", @"HID: \\?\hid#vid_1532&pid_0099&mi_00#x", 6,
            new[] { ("Direct", PerLed, 0u, 0u, 1u), ("Static", ModeColor, 1u, 1u, 2u) },
            new[] { ("Matrix", 5, 3, 2) }),
        Controller("Fake Corsair RAM", "Corsair", "I2C: PIIX4 0x58", 1,
            new[] { ("Static", ModeColor, 1u, 1u, 2u), ("Rainbow", 0u, 0u, 0u, 0u) },
            new[] { ("RAM", 10, 0, 0) }),
    };
}
