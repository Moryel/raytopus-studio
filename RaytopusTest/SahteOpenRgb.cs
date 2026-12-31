using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Discovery;

// hem SDK sunucusu hem de motorun açtığı süreç
sealed class SahteOpenRgb : IEngineProcess
{
    static int _next = 900_000;
    readonly TcpListener _listener;
    readonly List<NetworkStream> _clients = new();
    readonly List<(uint Dev, uint Id, byte[] Data)> _received = new();
    volatile byte[][] _devices;
    volatile bool _down;

    public int Id { get; } = Interlocked.Increment(ref _next);
    public bool HasExited => _down;
    public bool Killed { get; private set; }

    public SahteOpenRgb(int port, params byte[][] devices)
    {
        _devices = devices;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        new Thread(Accept) { IsBackground = true }.Start();
    }

    void Accept()
    {
        try
        {
            while (!_down)
            {
                var s = _listener.AcceptTcpClient().GetStream();
                lock (_clients) _clients.Add(s);
                new Thread(() => Serve(s)) { IsBackground = true }.Start();
            }
        }
        catch { }
    }

    void Serve(NetworkStream s)
    {
        var h = new byte[16];
        try
        {
            while (true)
            {
                s.ReadExactly(h);
                uint dev = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(4)), id = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(8));
                var d = new byte[BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(12))];
                if (d.Length > 0) s.ReadExactly(d);
                lock (_received) _received.Add((dev, id, d));
                var list = _devices;
                if (id == 40) Yardimci.Reply(s, 0, 40, BitConverter.GetBytes(5u));
                else if (id == 0) Yardimci.Reply(s, 0, 0, BitConverter.GetBytes((uint)list.Length));
                else if (id == 1 && dev < list.Length) Yardimci.Reply(s, dev, 1, list[dev]);
            }
        }
        catch { }
        finally { lock (_clients) _clients.Remove(s); }
    }

    public void SetDevices(params byte[][] devices)
    {
        _devices = devices;
        lock (_clients) foreach (var c in _clients) Yardimci.Reply(c, 0, 100, Array.Empty<byte>());
    }

    public List<(uint Dev, uint Id, byte[] Data)> Packets { get { lock (_received) return _received.ToList(); } }
    public int ClientCount { get { lock (_clients) return _clients.Count; } }
    public Rgb? Shown(uint dev = 0) => Packets.LastOrDefault(p => p.Id == 1050 && p.Dev == dev) is { Data: { Length: >= 9 } d } ? new Rgb(d[6], d[7], d[8]) : null;
    // -1: hiç geçirilmedi
    public int Mode(uint dev = 0) => Packets.LastOrDefault(p => p.Id == 1101 && p.Dev == dev) is { Data: { Length: >= 8 } d } ? BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(4)) : -1;

    public void Crash()
    {
        _down = true;
        _listener.Stop();
        lock (_clients) foreach (var c in _clients) try { c.Socket.Close(); } catch { }
    }

    public void Kill()
    {
        Killed = true;
        Crash();
    }

    public void Dispose() { }

    // 5 LED, Direct ve Static
    public static byte[] Device(string name, string vendor, string usb, int type = 5, uint active = 1) =>
        WithActive(Yardimci.Controller(name, vendor, $@"HID: \\?\hid#vid_{usb[..4].ToLowerInvariant()}&pid_{usb[5..].ToLowerInvariant()}&mi_00#x", type,
            new[] { ("Direct", Yardimci.PerLed, 0u, 0u, 1u), ("Static", Yardimci.ModeColor, 1u, 1u, 2u) }, new[] { ("Tuşlar", 5, 0, 0) }), name, vendor, active);

    // gerçek RTX 4070 Ti gibi: 1 LED, etkin mod hep ilk sıradaki Off
    public static byte[] Gpu() => WithActive(Yardimci.Controller("MSI GeForce RTX 4070 Ti Gaming X Trio", "MSI", "I2C: Nvidia NvAPI I2C on GPU 0, address 0x68", 2,
        new[] { ("Off", 0u, 0u, 0u, 0u), ("Direct", Yardimci.PerLed, 0u, 0u, 1u), ("Rainbow Wave", 0u, 0u, 0u, 0u) }, new[] { ("MSI Zone", 1, 0, 0) }),
        "MSI GeForce RTX 4070 Ti Gaming X Trio", "MSI", 0);

    // etkin modun numarası modlardan hemen önce
    static byte[] WithActive(byte[] data, string name, string vendor, uint active)
    {
        int at = 8;
        for (int i = 0; i < 6; i++) at += 2 + BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)); // ad, üretici, açıklama, sürüm, seri, konum
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 2), active);
        return data;
    }
}
