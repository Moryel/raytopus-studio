using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;
using System.Text;

namespace RaytopusStudio.Core;

// SDK protokolü, sürüm 3'e kadar
public sealed class OpenRgbClient : IDisposable
{
    const uint ClientMaxProtocol = 3;
    static readonly byte[] Magic = "ORGB"u8.ToArray();

    enum Packet : uint
    {
        RequestControllerCount = 0,
        RequestControllerData = 1,
        RequestProtocolVersion = 40,
        SetClientName = 50,
        DeviceListUpdated = 100,
        RequestRescanDevices = 140,
        ResizeZone = 1000,
        UpdateLeds = 1050,
        SetCustomMode = 1100,
        UpdateMode = 1101,
    }

    TcpClient? _tcp;
    NetworkStream? _stream;
    Thread? _reader;
    volatile bool _closed;
    readonly object _writeLock = new();
    readonly SemaphoreSlim _requestGate = new(1, 1);
    volatile TaskCompletionSource<byte[]>? _pending;
    volatile uint _pendingId;
    volatile uint _pendingDevice;

    public IReadOnlyList<(int Index, string Error)> SkippedDevices { get; private set; } = Array.Empty<(int, string)>();

    public uint ProtocolVersion { get; private set; }
    public uint ServerProtocol { get; private set; }
    // protokol 5 (OpenRGB 1.0) ile geldi
    public bool CanRescan => ServerProtocol >= 5;

    public event Action? DeviceListUpdated;
    public event Action<Exception>? Disconnected;

    public async Task ConnectAsync(string host, int port, string clientName, TimeSpan timeout)
    {
        _tcp = new TcpClient { NoDelay = true };
        using (var cts = new CancellationTokenSource(timeout))
            await _tcp.ConnectAsync(host, port, cts.Token);
        // sunucu sessizce kaybolursa okuma sonsuza kadar beklemesin
        try
        {
            _tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            _tcp.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 10);
            _tcp.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 3);
        }
        catch { }
        _stream = _tcp.GetStream();
        _stream.WriteTimeout = 3000;
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "OpenRGB reader" };
        _reader.Start();

        Send(0, Packet.SetClientName, Encoding.UTF8.GetBytes(clientName + "\0"));
        try
        {
            var data = await RequestAsync(0, Packet.RequestProtocolVersion, U32(ClientMaxProtocol), 1500);
            uint server = data.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(data) : 0;
            ServerProtocol = server;
            ProtocolVersion = Math.Min(ClientMaxProtocol, server);
        }
        catch (TimeoutException)
        {
            ProtocolVersion = 0; // çok eski sunucular cevap vermiyor
        }
    }

    public async Task<List<RgbDevice>> GetDevicesAsync()
    {
        var countData = await RequestAsync(0, Packet.RequestControllerCount, Array.Empty<byte>(), 5000);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(countData);
        if (count > 1024) throw new IOException(T($"OpenRGB reported a nonsensical device count ({count})"));
        var list = new List<RgbDevice>((int)count);
        var skipped = new List<(int, string)>();
        for (uint i = 0; i < count; i++)
        {
            var data = await RequestAsync(i, Packet.RequestControllerData,
                ProtocolVersion > 0 ? U32(ProtocolVersion) : Array.Empty<byte>(), 5000);
            // bir cihazın bozuk verisi bütün listeyi düşürmesin
            try { list.Add(ParseController((int)i, data, ProtocolVersion)); }
            catch (Exception ex) { skipped.Add(((int)i, ex.GetType().Name + ": " + ex.Message)); }
        }
        SkippedDevices = skipped;
        return list;
    }

    public void RequestRescan() { if (CanRescan) Send(0, Packet.RequestRescanDevices, Array.Empty<byte>()); }

    public void SetCustomMode(int deviceIndex) => Send((uint)deviceIndex, Packet.SetCustomMode, Array.Empty<byte>());

    public void UpdateLeds(int deviceIndex, ReadOnlySpan<Rgb> colors)
    {
        int size = 4 + 2 + colors.Length * 4;
        var data = new byte[size];
        BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)size);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)colors.Length);
        int o = 6;
        foreach (var c in colors)
        {
            data[o++] = c.R; data[o++] = c.G; data[o++] = c.B; data[o++] = 0;
        }
        Send((uint)deviceIndex, Packet.UpdateLeds, data);
    }

    // OpenRGB bunu kendi profiline de kaydediyor
    public void ResizeZone(int deviceIndex, int zoneIndex, int newSize)
    {
        var data = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(data, zoneIndex);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), newSize);
        Send((uint)deviceIndex, Packet.ResizeZone, data);
    }

    public void UpdateMode(int deviceIndex, int modeIndex, RgbMode mode)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(0u);          // data_size, aşağıda dolduruluyor
        w.Write(modeIndex);
        WriteMode(w, mode, ProtocolVersion);
        w.Flush();
        var data = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)data.Length);
        Send((uint)deviceIndex, Packet.UpdateMode, data);
    }

    // sunucu paketleri sırayla işliyor: cevap geldiyse öncekiler alınmıştır
    public async Task FlushAsync()
    {
        try
        {
            await RequestAsync(0, Packet.RequestControllerCount, Array.Empty<byte>(), 500);
            await Task.Delay(150);
        }
        catch { /* bağlantı kopmuş */ }
    }

    async Task<byte[]> RequestAsync(uint device, Packet id, byte[] data, int timeoutMs)
    {
        await _requestGate.WaitAsync();
        try
        {
            var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            // geç gelen eski cevap başka cihaza verilmesin
            _pendingId = (uint)id;
            _pendingDevice = device;
            _pending = tcs;
            Send(device, id, data);
            var done = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
            if (done != tcs.Task) throw new TimeoutException(T("OpenRGB did not answer"));
            return await tcs.Task;
        }
        finally
        {
            _pending = null;
            _requestGate.Release();
        }
    }

    void Send(uint device, Packet id, byte[] data)
    {
        var s = _stream ?? throw new IOException(T("No connection"));
        var buf = new byte[16 + data.Length];
        Magic.CopyTo(buf, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), device);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8), (uint)id);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12), (uint)data.Length);
        data.CopyTo(buf, 16);
        lock (_writeLock) s.Write(buf);
    }

    void ReadLoop()
    {
        var header = new byte[16];
        try
        {
            var s = _stream!;
            while (!_closed)
            {
                s.ReadExactly(header);
                if (!header.AsSpan(0, 4).SequenceEqual(Magic))
                    throw new IOException(T("An invalid packet arrived from OpenRGB"));
                uint dev = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
                uint len = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
                if (len > 64 * 1024 * 1024) throw new IOException(T("The OpenRGB packet is too large"));
                var data = ReadBody(s, (int)len);

                if (id == (uint)Packet.DeviceListUpdated) DeviceListUpdated?.Invoke();
                else if (_pending is { } p && id == _pendingId && (id != (uint)Packet.RequestControllerData || dev == _pendingDevice))
                    p.TrySetResult(data);
            }
        }
        catch (Exception ex)
        {
            if (_closed) return;
            _pending?.TrySetException(ex);
            Disconnected?.Invoke(ex);
        }
    }

    // bellek bildirilen boya göre değil, gelen veriye göre büyür
    static byte[] ReadBody(NetworkStream s, int length)
    {
        var data = new byte[Math.Min(length, 64 * 1024)];
        for (int got = 0; ;)
        {
            s.ReadExactly(data, got, data.Length - got);
            if (data.Length == length) return data;
            got = data.Length;
            Array.Resize(ref data, (int)Math.Min(length, got * 2L));
        }
    }

    static byte[] U32(uint v)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        return b;
    }

    static void WriteMode(BinaryWriter w, RgbMode m, uint protocol)
    {
        WriteString(w, m.Name);
        w.Write(m.Value);
        w.Write(m.Flags);
        w.Write(m.SpeedMin); w.Write(m.SpeedMax);
        if (protocol >= 3) { w.Write(m.BrightnessMin); w.Write(m.BrightnessMax); }
        w.Write(m.ColorsMin); w.Write(m.ColorsMax);
        w.Write(m.Speed);
        if (protocol >= 3) w.Write(m.Brightness);
        w.Write(m.Direction);
        w.Write(m.ColorMode);
        w.Write((ushort)m.Colors.Length);
        foreach (var c in m.Colors) { w.Write(c.R); w.Write(c.G); w.Write(c.B); w.Write((byte)0); }
    }

    static void WriteString(BinaryWriter w, string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        w.Write((ushort)(bytes.Length + 1));
        w.Write(bytes);
        w.Write((byte)0);
    }

    public static RgbDevice ParseController(int index, byte[] data, uint protocol)
    {
        var r = new Reader(data);
        r.U32(); // data_size
        int type = r.I32();
        string name = r.Str();
        string vendor = protocol >= 1 ? r.Str() : "";
        string description = r.Str();
        r.Str(); // version
        string serial = r.Str();
        string location = r.Str();
        if (string.IsNullOrWhiteSpace(name))
            name = string.IsNullOrWhiteSpace(vendor) ? $"Unnamed device #{index}" : $"{vendor} {(DeviceType)Math.Clamp(type, 0, 19)} (unnamed)";

        int modeCount = r.U16();
        int activeMode = r.I32();
        var modes = new List<RgbMode>(modeCount);
        for (int i = 0; i < modeCount; i++)
        {
            var m = new RgbMode { Name = r.Str(), Value = r.I32(), Flags = r.U32(), SpeedMin = r.U32(), SpeedMax = r.U32() };
            if (protocol >= 3) { m.BrightnessMin = r.U32(); m.BrightnessMax = r.U32(); }
            m.ColorsMin = r.U32(); m.ColorsMax = r.U32();
            m.Speed = r.U32();
            if (protocol >= 3) m.Brightness = r.U32();
            m.Direction = r.U32();
            m.ColorMode = r.U32();
            int nc = r.U16();
            var colors = new Rgb[nc];
            for (int k = 0; k < nc; k++) colors[k] = r.Color();
            m.Colors = colors;
            modes.Add(m);
        }

        int zoneCount = r.U16();
        var zones = new List<RgbZone>(zoneCount);
        for (int i = 0; i < zoneCount; i++)
        {
            string zName = r.Str();
            int zType = r.I32();
            int ledsMin = (int)r.U32(), ledsMax = (int)r.U32();
            int ledCount = (int)r.U32();
            int matrixLen = r.U16();
            int mw = 0, mh = 0;
            uint[]? matrix = null;
            if (matrixLen > 0)
            {
                mh = (int)r.U32();
                mw = (int)r.U32();
                if (mw < 0 || mh < 0 || (long)mw * mh * 4 > r.Left) throw new IOException("the zone grid is larger than the packet");
                matrix = new uint[mw * mh];
                for (int k = 0; k < matrix.Length; k++) matrix[k] = r.U32();
            }
            zones.Add(new RgbZone { Name = zName, Type = zType, LedCount = ledCount, LedsMin = ledsMin, LedsMax = ledsMax, MatrixWidth = mw, MatrixHeight = mh, Matrix = matrix });
        }

        int ledCountTotal = r.U16();
        var ledNames = new string[ledCountTotal];
        for (int i = 0; i < ledCountTotal; i++) { ledNames[i] = r.Str(); r.U32(); }
        int colorCount = r.U16(), room = colorCount;
        for (int i = 0; i < zones.Count; i++)
        {
            var z = zones[i];
            int count = Math.Clamp(z.LedCount, 0, room), max = Math.Clamp(z.LedsMax, 0, ushort.MaxValue);
            room -= count;
            if (count != z.LedCount || max != z.LedsMax || z.LedsMin < 0 || z.LedsMin > max)
                zones[i] = new RgbZone { Name = z.Name, Type = z.Type, LedCount = count, LedsMin = Math.Clamp(z.LedsMin, 0, max), LedsMax = max, MatrixWidth = z.MatrixWidth, MatrixHeight = z.MatrixHeight, Matrix = z.Matrix };
        }

        var dev = new RgbDevice
        {
            Index = index,
            Type = Enum.IsDefined(typeof(DeviceType), type) ? (DeviceType)type : DeviceType.Unknown,
            Name = name, Vendor = vendor, Description = description, Serial = serial, Location = location,
            Modes = modes, ActiveMode = activeMode, Zones = zones, ColorCount = colorCount, LedNames = ledNames,
        };
        dev.BuildLayout();
        return dev;
    }

    sealed class Reader(byte[] d)
    {
        int _p;
        public int Left => d.Length - _p;
        ReadOnlySpan<byte> Take(int n)
        {
            if (n > Left) throw new IOException("the packet is incomplete");
            _p += n;
            return d.AsSpan(_p - n, n);
        }
        public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public Rgb Color() { var c = Take(4); return new Rgb(c[0], c[1], c[2]); }
        public string Str() => Encoding.UTF8.GetString(Take(U16())).TrimEnd('\0');
    }

    public void Dispose()
    {
        _closed = true;
        try { _stream?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        _stream = null;
        _tcp = null;
    }
}
