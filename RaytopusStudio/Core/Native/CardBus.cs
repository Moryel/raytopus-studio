using System.IO;
using System.Runtime.InteropServices;

namespace RaytopusStudio.Core.Native;

// ekran kartının iç I²C hattı; register -1: yazmaç yok, yalnızca veri
public interface ICardBus
{
    void Write(byte address, int register, ReadOnlySpan<byte> data);
    byte[] Read(byte address, int register, int count);
    // NVIDIA'nın kendi ışık bölgeleri; null: kartta yok
    byte[]? ReadZones();
    void WriteZones(byte[] zones);
    void Wait(int ms);
}

public sealed record CardSlot(int Index, string Id, Func<ICardBus> Open);

public static class NvidiaCards
{
    const int MaxGpus = 64;
    static bool _noDriver;

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr QueryInterface(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumFn([Out] IntPtr[] gpus, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int PciFn(IntPtr gpu, out uint device, out uint subsystem, out uint revision, out uint external);

    internal static T? Get<T>(uint id) where T : Delegate =>
        QueryInterface(id) is var p && p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);

    // yalnızca kimlik okur
    public static IReadOnlyList<CardSlot> Scan()
    {
        var list = new List<CardSlot>();
        foreach (var (index, id, _) in Handles()) list.Add(new(index, id, () => Open(index, id)));
        return list;
    }

    // sürücü yenilenince eski tutamak ölür, her açılışta yeniden bulunur
    static NvidiaBus Open(int index, string id)
    {
        foreach (var g in Handles()) if (g.Index == index && g.Id == id) return new NvidiaBus(g.Gpu);
        throw new IOException(T("The graphics card was not found"));
    }

    static List<(int Index, string Id, IntPtr Gpu)> Handles()
    {
        var list = new List<(int, string, IntPtr)>();
        if (_noDriver) return list;
        if (!NativeLibrary.TryLoad("nvapi64.dll", typeof(NvidiaCards).Assembly, DllImportSearchPath.System32, out _)) { _noDriver = true; return list; }
        var gpus = new IntPtr[MaxGpus];
        if (Get<InitFn>(0x0150E828)?.Invoke() != 0 || Get<EnumFn>(0xE5AC921F) is not { } all || Get<PciFn>(0x2DDFB66E) is not { } pci || all(gpus, out int count) != 0) return list;
        for (int i = 0; i < Math.Min(count, MaxGpus); i++)
            if (pci(gpus[i], out uint device, out uint subsystem, out _, out _) == 0)
                list.Add((i, PciId(device, subsystem), gpus[i]));
        return list;
    }

    // 0x278210DE + 0x51321462 -> "10DE:2782:1462:5132"
    public static string PciId(uint device, uint subsystem) => $"{device & 0xFFFF:X4}:{device >> 16:X4}:{subsystem & 0xFFFF:X4}:{subsystem >> 16:X4}";
}

sealed class NvidiaBus(IntPtr gpu) : ICardBus
{
    const byte Port = 1;
    const uint DefaultSpeed = 0xFFFF;

    [StructLayout(LayoutKind.Sequential)]
    struct Transfer
    {
        public uint Version, Display;
        public byte IsDdc, Address;
        public IntPtr Register;
        public uint RegisterSize;
        public IntPtr Data;
        public uint Size, Speed, SpeedKhz;
        public byte Port;
        public uint HasPort;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int TransferFn(IntPtr gpu, ref Transfer t, out uint unknown);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ZonesFn(IntPtr gpu, [In, Out] byte[] zones);

    static readonly Lazy<TransferFn?> Writer = new(() => NvidiaCards.Get<TransferFn>(0x283AC65A)), Reader = new(() => NvidiaCards.Get<TransferFn>(0x4D7B0709));
    static readonly Lazy<ZonesFn?> GetZones = new(() => NvidiaCards.Get<ZonesFn>(0x3DBF5764)), SetZones = new(() => NvidiaCards.Get<ZonesFn>(0x197D065E));

    public void Write(byte address, int register, ReadOnlySpan<byte> data) => Run(Writer.Value, address, register, data.ToArray());

    public byte[] Read(byte address, int register, int count)
    {
        var data = new byte[count];
        Run(Reader.Value, address, register, data);
        return data;
    }

    void Run(TransferFn? call, byte address, int register, byte[] data)
    {
        if (call == null) throw new IOException(T("The NVIDIA driver does not offer the lighting channel"));
        GCHandle reg = GCHandle.Alloc(new[] { (byte)register }, GCHandleType.Pinned), body = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var t = new Transfer
            {
                Version = (uint)Marshal.SizeOf<Transfer>() | 3 << 16, Address = (byte)(address << 1), Data = body.AddrOfPinnedObject(), Size = (uint)data.Length,
                Speed = DefaultSpeed, Port = Port, HasPort = 1,
            };
            if (register >= 0) (t.Register, t.RegisterSize) = (reg.AddrOfPinnedObject(), 1);
            int status = call(gpu, ref t, out _);
            if (status != 0) throw new IOException(T($"The graphics card did not accept the lighting command ({status})"));
        }
        finally { reg.Free(); body.Free(); }
    }

    public byte[]? ReadZones()
    {
        var zones = CardZones.Empty();
        return GetZones.Value?.Invoke(gpu, zones) == 0 ? zones : null;
    }

    public void WriteZones(byte[] zones)
    {
        int status = SetZones.Value?.Invoke(gpu, zones) ?? -3;
        if (status != 0) throw new IOException(T($"The graphics card did not accept the lighting command ({status})"));
    }

    public void Wait(int ms) => Thread.Sleep(ms);
}
