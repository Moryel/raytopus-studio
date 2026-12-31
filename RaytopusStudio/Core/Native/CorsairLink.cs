using System.Buffers.Binary;
using System.IO;
using RaytopusStudio.Core.Hid;

namespace RaytopusStudio.Core.Native;

// 64 bayt; cevabın 3. baytı 0 ise kabul edildi
// klavyede saklanan ayarlara yazan komut bilerek yok, yalnızca kip ve geçici ışık
public sealed class CorsairLink : IDisposable
{
    public const int Size = 64;
    const byte CmdSet = 0x01, CmdGet = 0x02, CmdClose = 0x05, CmdWrite = 0x06, CmdWriteMore = 0x07, CmdOpen = 0x0D, CmdPing = 0x12;

    public const byte Brightness = 0x02, Mode = 0x03, BatteryLevel = 0x0F, BatteryState = 0x10, Firmware = 0x13, KeyLayout = 0x41;
    // alıcıya sorulur: 1. cihaz bağlıysa 2 değerli bit
    public const byte Children = 0x36;
    public const int HardwareMode = 1, SoftwareMode = 2;
    public const int AnsiLayout = 1, IsoLayout = 2;

    // LED başına R, G, B; veri bu iki baytla başlar
    const byte LightHandle = 0x00, LightChannel = 0x22, OlderChannel = 0x01, LightData = 0x12;

    readonly IReportPort _port;
    readonly byte _address;
    readonly byte[] _buf = new byte[Size];
    int _timeoutMs = 500;

    // child: alıcının arkasındaki cihaz 1, kablodaki ya da alıcının kendisi 0
    public CorsairLink(IReportPort port, int child = 0)
    {
        _port = port;
        _address = (byte)(0x08 | child);
    }

    // 0: kabul edildi
    public byte LastStatus { get; private set; }

    // araya giren raporlar atlanır
    byte[] Ask(params ReadOnlySpan<byte> command)
    {
        Array.Clear(_buf);
        _buf[0] = _address;
        command.CopyTo(_buf.AsSpan(1));
        return Exchange();
    }

    byte[] Exchange()
    {
        _port.Write(_buf, Size);
        long end = Environment.TickCount64 + _timeoutMs;
        while (true)
        {
            int left = (int)(end - Environment.TickCount64);
            var r = left > 0 ? _port.Read(Size, left) : null;
            if (r == null) throw new IOException(T("The device did not answer the command"));
            if (r.Length < 7 || r[1] != _buf[1]) continue;
            LastStatus = r[2];
            return r;
        }
    }

    static void Must(byte[] reply, string what)
    {
        if (reply[2] != 0) throw new IOException(T($"The device refused: {what} (code {reply[2]:X2})"));
    }

    public void Drain() => _port.Drain();

    public int? Read(byte property)
    {
        var r = Ask(CmdGet, property, 0);
        return r[2] == 0 ? BinaryPrimitives.ReadInt32LittleEndian(r.AsSpan(3, 4)) : null;
    }

    public int? ReadMode() => Read(Mode) & 0xFF;

    public BatteryReading? ReadBattery()
    {
        if (Read(BatteryLevel) is not { } level || level is <= 0 or > 1000) return null; // binde
        bool? charging = Read(BatteryState) switch { 1 or 3 => true, 0 or 2 => false, _ => null };
        string? firmware = Read(Firmware) is { } v ? $"{v & 0xFF}.{v >> 8 & 0xFF}.{v >> 16 & 0xFFFF}" : null;
        return new((int)Math.Round(level / 10.0), charging, firmware);
    }

    public void SetMode(int mode)
    {
        Must(Ask(CmdSet, Mode, 0, (byte)mode), T("changing mode"));
        if (ReadMode() is { } now && now != mode) throw new IOException(T($"The device did not change its mode (requested {mode}, reported {now})"));
    }

    // önceki programdan açık kalmışsa kapatıp yeniden dener
    public void OpenLight(bool older = false)
    {
        if (Ask(CmdOpen, LightHandle, LightChannel, 0)[2] == 0) return;
        if (older && Ask(CmdOpen, LightHandle, OlderChannel, 0)[2] == 0) return;
        CloseLight();
        Must(Ask(CmdOpen, LightHandle, LightChannel, 0), T("opening the lighting channel"));
    }

    public void CloseLight() => Ask(CmdClose, 1, LightHandle);

    // N numaralı LED 3N'den başlar
    public void WriteLight(ReadOnlySpan<byte> rgb)
    {
        const int firstRoom = Size - 9, nextRoom = Size - 3;
        Array.Clear(_buf);
        _buf[0] = _address;
        _buf[1] = CmdWrite;
        _buf[2] = LightHandle;
        BinaryPrimitives.WriteInt32LittleEndian(_buf.AsSpan(3), rgb.Length + 2);
        _buf[7] = LightData;
        int n = Math.Min(rgb.Length, firstRoom);
        rgb[..n].CopyTo(_buf.AsSpan(9));
        Must(Exchange(), T("sending color"));
        for (int at = n; at < rgb.Length; at += n)
        {
            Array.Clear(_buf);
            _buf[0] = _address;
            _buf[1] = CmdWriteMore;
            _buf[2] = LightHandle;
            n = Math.Min(rgb.Length - at, nextRoom);
            rgb.Slice(at, n).CopyTo(_buf.AsSpan(3));
            Must(Exchange(), T("sending color"));
        }
    }

    // başlıksız ve tek rapora sığan veri
    public void WritePlanes(ReadOnlySpan<byte> data)
    {
        Array.Clear(_buf);
        _buf[0] = _address;
        _buf[1] = CmdWrite;
        _buf[2] = LightHandle;
        BinaryPrimitives.WriteInt32LittleEndian(_buf.AsSpan(3), data.Length);
        data.CopyTo(_buf.AsSpan(7));
        Must(Exchange(), T("sending color"));
    }

    // uzun süre renk gitmezse cihaz bilgisayarı unutuyor; false: uyuyor ya da kapalı
    public bool Ping() => Ask(CmdPing)[2] == 0;

    // kapanış gecikmesin diye cevap kısa beklenir
    public void Release()
    {
        _timeoutMs = 200;
        try { CloseLight(); }
        catch (IOException) { /* asıl önemli olan kip */ }
        SetMode(HardwareMode);
    }

    public void Dispose() => _port.Dispose();
}
