using System.Runtime.InteropServices;
using RaytopusStudio.Core.Peripherals;

namespace RaytopusStudio.Core.Cooling;

// tanımlar: github.com/NVIDIA/nvapi ve github.com/arcnmx/nvapi-rs (MIT), fan için NvidiaFanTypes.cs
public sealed partial class NvidiaCooling : ICoolingProvider, ICoolingWriter
{
    readonly CoolingSwitch _switch;
    volatile GpuControl[] _all = Array.Empty<GpuControl>();

    public NvidiaCooling(CoolingSwitch sw)
    {
        _switch = sw;
        sw.Attach(this);
    }

    public bool Driving => _all.Any(c => c.Driving);
    public CoolingDebt? Debt => _all.Select(c => c.Debt).FirstOrDefault(d => d != null);
    public string? Waiting => _all.Select(c => c.Waiting).OfType<string>().ToList() is { Count: > 0 } list ? string.Join("; ", list) : null;

    public void Settle()
    {
        if (ReadOnly) return;
        if (_all.Any(c => c.WantsFan)) PrepareGuard();
        lock (_lock) foreach (var c in _all) c.Settle();
    }

    // aynı modelden iki kartın ayarları karışmasın
    public static string Unique(string name, IReadOnlyCollection<string> taken)
    {
        string unique = name;
        for (int n = 2; taken.Contains(unique); n++) unique = $"{name} ({n})";
        return unique;
    }

    const int MaxGpus = 64, MaxThermal = 3;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumGpusFn([Out] IntPtr[] handles, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NameFn(IntPtr gpu, [Out] byte[] name64);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ThermalFn(IntPtr gpu, int sensorIndex, ref ThermalSettings s);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CoolersStatusFn(IntPtr gpu, ref CoolersStatus s);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CoolersControlFn(IntPtr gpu, ref CoolerControl c);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int TachFn(IntPtr gpu, out int rpm);

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr QueryInterface(uint id);

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct Sensor { public int Controller; public uint DefaultMin; public uint DefaultMax; public uint Current; public int Target; }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct ThermalSettings
    {
        public uint Version; public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = MaxThermal)] public Sensor[] Sensors;
    }

    // yüzde x 1000
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct PowerInfoItem { public uint PState, B, C, Min, E, F, Default, H, I, Max, K; }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct PowerInfo
    {
        public uint Version; public byte Valid, Count, P1, P2;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public PowerInfoItem[] Items;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct PowerStatusItem { public uint A, B, Power, D; }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct PowerStatus
    {
        public uint Version, Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public PowerStatusItem[] Items;
    }

    // °C x 256
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct ThermalInfoItem { public uint Controller, Unknown; public int Min, Default, Max; public uint Flags; }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct ThermalInfo
    {
        public uint Version; public byte Count, Flags, P1, P2;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public ThermalInfoItem[] Items;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct ThermalLimitItem { public uint Controller; public int Value; public uint Flags; }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct ThermalLimit
    {
        public uint Version, Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public ThermalLimitItem[] Items;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int PowerInfoFn(IntPtr gpu, ref PowerInfo s);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int PowerStatusFn(IntPtr gpu, ref PowerStatus s);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ThermalInfoFn(IntPtr gpu, ref ThermalInfo s);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ThermalLimitFn(IntPtr gpu, ref ThermalLimit s);

    static uint Ver<T>(int v) => (uint)(Marshal.SizeOf<T>() | (v << 16));

    PowerInfoFn? _powerInfo;
    PowerStatusFn? _powerGet, _powerSet;
    ThermalInfoFn? _tempInfo;
    ThermalLimitFn? _tempGet, _tempSet;
    CoolersControlFn? _setControl;
    ThermalFn? _thermal;
    CoolersStatusFn? _coolers;
    CoolersControlFn? _control;
    TachFn? _tach;
    readonly List<(IntPtr Handle, string Name)> _gpus = new();
    // NVAPI yeniden başlayınca tutamaklar değişiyor, ayarlar ada bağlı
    readonly Dictionary<string, (Gpu Card, GpuControl Control)> _controls = new();
    // NVAPI çağrıları sırayla
    readonly object _lock = new();

    public IReadOnlyDictionary<string, Dictionary<string, int[]>>? Saved { get; init; }
    public bool ReadOnly { get; init; }
    public IFanGuard? Guard { get; init; }
    int _idle; // fana karışılmayan art arda tur
    long _nextInit;
    int _failedPolls;
    bool _noDriver;

    // sürücü açılışta hazır olmayabilir
    public const int RetryInitSeconds = 60;
    // sürücü güncellenince NVAPI baştan başlatılmalı
    public const int FailedPollsBeforeReinit = 5;

    public string Name => "NVIDIA";
    public string Status { get; private set; } = T("Looking for NVIDIA…");
    public double IntervalSeconds => 1;

    T? Get<T>(uint id) where T : Delegate
    {
        var p = QueryInterface(id);
        return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
    }

    void Init()
    {
        _gpus.Clear();
        _failedPolls = 0;
        _nextInit = Environment.TickCount64 + RetryInitSeconds * 1000L;
        if (!NativeLibrary.TryLoad("nvapi64.dll", typeof(NvidiaCooling).Assembly, DllImportSearchPath.System32, out _))
        {
            Status = T("No NVIDIA driver");
            _noDriver = true; // NVIDIA yok, bir daha denenmez
            return;
        }
        try
        {
            var init = Get<InitFn>(0x0150E828);
            if (init == null || init() != 0) { Status = T("NVAPI could not be started"); return; }
            var enumGpus = Get<EnumGpusFn>(0xE5AC921F);
            var name = Get<NameFn>(0xCEEE8E9F);
            _thermal = Get<ThermalFn>(0xE3640A56);
            _coolers = Get<CoolersStatusFn>(0x35AED5E8);
            _control = Get<CoolersControlFn>(0x814B209F);
            _tach = Get<TachFn>(0x5F608315);
            _setControl = Get<CoolersControlFn>(0xA58971A5);
            (_powerInfo, _powerGet, _powerSet) = (Get<PowerInfoFn>(0x34206D86), Get<PowerStatusFn>(0x70916171), Get<PowerStatusFn>(0xAD95F5ED));
            (_tempInfo, _tempGet, _tempSet) = (Get<ThermalInfoFn>(0x0D258BB5), Get<ThermalLimitFn>(0xE9C425A1), Get<ThermalLimitFn>(0x34C0B13D));
            var handles = new IntPtr[MaxGpus];
            if (enumGpus == null || enumGpus(handles, out int n) != 0) { Status = T("No NVIDIA graphics card found"); return; }
            for (int i = 0; i < n; i++)
            {
                var buf = new byte[64];
                string gpuName = name != null && name(handles[i], buf) == 0
                    ? System.Text.Encoding.ASCII.GetString(buf).TrimEnd('\0') : $"NVIDIA GPU {i + 1}";
                if (!gpuName.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase)) gpuName = "NVIDIA " + gpuName;
                _gpus.Add((handles[i], Unique(gpuName, _gpus.Select(g => g.Name).ToList())));
            }
            Status = T($"NVIDIA · {_gpus.Count} graphics cards");
        }
        catch (DllNotFoundException) { Status = T("No NVIDIA driver"); _noDriver = true; }
        catch (Exception ex) { Status = T("NVAPI error: ") + ex.Message; }
    }

    CoolerControl NewControl()
    {
        var cc = new CoolerControl { Version = Ver<CoolerControl>(1), Reserved2 = new uint[8], Items = new CoolerControlItem[MaxCoolers] };
        for (int i = 0; i < MaxCoolers; i++) cc.Items[i].Reserved = new uint[8];
        return cc;
    }

    sealed class Gpu(NvidiaCooling owner, string name) : IGpu
    {
        public IntPtr Handle;
        public string Name => name;
        public (int Min, int Max)? FanRange { get; set; }
        public bool? FanManual { get; set; }

        public int SetFan(int? percent)
        {
            if (owner.ReadOnly || owner._control == null || owner._setControl == null) return -3; // bu sürücüde yok
            var cc = owner.NewControl();
            int st = owner._control(Handle, ref cc);
            if (st != 0) return st;
            for (int i = 0; i < Math.Min(cc.Count, MaxCoolers); i++)
            {
                cc.Items[i].Mode = percent == null ? 0u : 1u;
                if (percent is { } p) cc.Items[i].Level = (uint)p;
            }
            st = owner._setControl(Handle, ref cc);
            if (st != 0) return st;
            var back = owner.NewControl();
            if (owner._control(Handle, ref back) != 0) return GpuControl.NotApplied;
            for (int i = 0; i < Math.Min(back.Count, MaxCoolers); i++)
                if (back.Items[i].Mode != cc.Items[i].Mode || percent != null && back.Items[i].Level != cc.Items[i].Level) return GpuControl.NotApplied;
            FanManual = percent != null;
            return 0;
        }

        public GpuLimit? Power()
        {
            if (owner._powerInfo == null || owner._powerGet == null) return null;
            var info = new PowerInfo { Version = Ver<PowerInfo>(1), Items = new PowerInfoItem[4] };
            var now = new PowerStatus { Version = Ver<PowerStatus>(1), Items = new PowerStatusItem[4] };
            if (owner._powerInfo(Handle, ref info) != 0 || info.Count == 0 || owner._powerGet(Handle, ref now) != 0 || now.Count == 0) return null;
            var i0 = info.Items[0];
            static int Pct(uint v) => (int)Math.Round(v / 1000.0);
            // kartın kabul etmeyeceği değer önerilmesin
            return new GpuLimit((int)Math.Ceiling(i0.Min / 1000.0), Pct(i0.Default), (int)(i0.Max / 1000), Pct(now.Items[0].Power));
        }

        public int SetPower(int percent)
        {
            if (owner.ReadOnly || owner._powerGet == null || owner._powerSet == null) return -3;
            var s = new PowerStatus { Version = Ver<PowerStatus>(1), Items = new PowerStatusItem[4] };
            int st = owner._powerGet(Handle, ref s);
            if (st != 0) return st;
            s.Items[0].Power = (uint)percent * 1000;
            return owner._powerSet(Handle, ref s);
        }

        public GpuLimit? TempLimit()
        {
            if (owner._tempInfo == null || owner._tempGet == null) return null;
            var info = new ThermalInfo { Version = Ver<ThermalInfo>(2), Items = new ThermalInfoItem[4] };
            var now = new ThermalLimit { Version = Ver<ThermalLimit>(2), Items = new ThermalLimitItem[4] };
            if (owner._tempInfo(Handle, ref info) != 0 || info.Count == 0 || owner._tempGet(Handle, ref now) != 0 || now.Count == 0) return null;
            var i0 = info.Items[0];
            return new GpuLimit((i0.Min + 255) >> 8, i0.Default >> 8, i0.Max >> 8, now.Items[0].Value >> 8);
        }

        public int SetTempLimit(int celsius)
        {
            if (owner.ReadOnly || owner._tempGet == null || owner._tempSet == null) return -3;
            var s = new ThermalLimit { Version = Ver<ThermalLimit>(2), Items = new ThermalLimitItem[4] };
            int st = owner._tempGet(Handle, ref s);
            if (st != 0) return st;
            s.Items[0].Value = celsius << 8;
            return owner._tempSet(Handle, ref s);
        }
    }

    public GpuControl? Control(string name)
    {
        lock (_lock) return _controls.TryGetValue(name, out var c) ? c.Control : null;
    }

    public IReadOnlyList<DeviceOption> Options(string name)
    {
        lock (_lock) return _controls.TryGetValue(name, out var c) ? c.Control.Read() : Array.Empty<DeviceOption>();
    }

    public string? Set(string name, string id, int[] value)
    {
        if (id.StartsWith("fan.", StringComparison.Ordinal) && !(id == "fan.mode" && value is [0])) PrepareGuard();
        lock (_lock)
        {
            if (!_controls.TryGetValue(name, out var c)) return T("The graphics card can't be read");
            if (c.Control.Read().FirstOrDefault(o => o.Id == id) is not { } o) return T("This card has no such setting");
            if (o.Validate(value) is { } bad) return bad;
            if (ReadOnly) return T("A test run does not write to the card");
            if (c.Control.Write(o, value) is { } refused) return refused;
            var back = c.Control.Read().FirstOrDefault(x => x.Id == id);
            return back == null || !back.Value.SequenceEqual(value) ? T($"Written, but the card reports \"{back?.Text ?? "?"}\"") : null;
        }
    }

    // kartın kilidi tutulurken çağrılmaz
    void PrepareGuard()
    {
        if (Guard == null || ReadOnly || !_switch.On || !AsusBiosCooling.IsElevated()) return;
        lock (_lock) _idle = 0;
        Guard.Prepare(5_000);
    }

    public void Suspend()
    {
        lock (_lock)
        {
            foreach (var c in _controls.Values) c.Control.Release();
            Guard?.Rest();
        }
    }
    public void Resume() { lock (_lock) foreach (var c in _controls.Values) c.Control.Resume(); }

    GpuControl ControlFor(IntPtr handle, string name)
    {
        if (!_controls.TryGetValue(name, out var c))
        {
            var card = new Gpu(this, name);
            c = (card, new GpuControl(card, _switch) { Allowed = AsusBiosCooling.IsElevated, Guard = Guard });
            if (Saved?.GetValueOrDefault(SettingsKey(name)) is { } saved && !ReadOnly) c.Control.Load(saved);
            _controls[name] = c;
            _all = _controls.Values.Select(x => x.Control).ToArray();
        }
        c.Card.Handle = handle;
        return c.Control;
    }

    public static string SettingsKey(string name) => "gpu|" + name;

    public IReadOnlyList<CoolingDevice> Poll() { lock (_lock) return Read(); }

    IReadOnlyList<CoolingDevice> Read()
    {
        if (!_noDriver && (_gpus.Count == 0 ? Environment.TickCount64 >= _nextInit : _failedPolls >= FailedPollsBeforeReinit))
        {
            if (_gpus.Count > 0) Status = T("NVIDIA can't be read · reconnecting");
            Init();
        }
        var list = new List<CoolingDevice>();
        bool anyOk = false;
        foreach (var (h, name) in _gpus)
        {
            var dev = new CoolingDevice { Id = "nv:" + h.ToString("X"), Name = name, Source = "NVIDIA NVAPI" };
            var control = ControlFor(h, name);
            var card = _controls[name].Card;

            if (_thermal != null)
            {
                var ts = new ThermalSettings { Version = Ver<ThermalSettings>(2), Sensors = new Sensor[MaxThermal] };
                if (_thermal(h, 15, ref ts) == 0 && (anyOk = true))
                    for (int i = 0; i < Math.Min(ts.Count, MaxThermal); i++)
                    {
                        var s = ts.Sensors[i];
                        string label = s.Target switch { 1 => "GPU", 2 => T("Memory"), 4 => T("Power stage"), 8 => T("Board"), _ => T($"Sensor {i + 1}") };
                        dev.Sensors.Add(new CoolingSensor($"t{i}", label, SensorKind.Temperature, s.Current));
                    }
            }

            bool gotCoolers = false;
            if (_coolers != null)
            {
                var cs = new CoolersStatus { Version = Ver<CoolersStatus>(1), Items = new CoolerStatusItem[MaxCoolers] };
                for (int i = 0; i < MaxCoolers; i++) cs.Items[i].Reserved = new uint[8];
                if (_coolers(h, ref cs) == 0)
                {
                    anyOk = true;
                    var modes = new Dictionary<uint, uint>();
                    if (_control != null)
                    {
                        var cc = NewControl();
                        if (_control(h, ref cc) == 0)
                            for (int i = 0; i < Math.Min(cc.Count, MaxCoolers); i++) modes[cc.Items[i].CoolerId] = cc.Items[i].Mode;
                    }
                    int fans = (int)Math.Min(cs.Count, MaxCoolers);
                    if (fans > 0 && modes.Count > 0 && _setControl != null)
                    {
                        card.FanRange = ((int)cs.Items.Take(fans).Max(c => c.MinLevel), (int)cs.Items.Take(fans).Min(c => c.MaxLevel == 0 ? 100 : c.MaxLevel));
                        card.FanManual = modes.Values.Any(m => m == 1);
                    }
                    for (int i = 0; i < fans; i++)
                    {
                        var c = cs.Items[i];
                        string ctl = modes.TryGetValue(c.CoolerId, out var m) && m == 1 ? (control.Driving ? "Raytopus" : T("At a fixed speed")) : T("Set by the card");
                        dev.Channels.Add(new CoolingChannel($"f{c.CoolerId}", cs.Count > 1 ? $"Fan {c.CoolerId}" : "Fan", false, c.Rpm, c.Level, ctl));
                        gotCoolers = true;
                    }
                }
            }
            if (!gotCoolers && _tach != null && _tach(h, out int rpm) == 0)
            {
                anyOk = true;
                dev.Channels.Add(new CoolingChannel("f", "Fan", false, rpm, null, T("Set by the card")));
            }

            var gpu = dev.Sensors.Where(s => s.Kind == SensorKind.Temperature).Select(s => (double?)s.Value).Max();
            if (!ReadOnly) control.Tick(gpu is > 0 and < 130 ? gpu : null);
            list.Add(dev);
        }
        // ayar denenirken bekçi sürekli açılıp kapanmasın
        if (_all.Any(c => c.Driving || c.WantsFan)) _idle = 0;
        else if (++_idle == 30) Guard?.Rest();
        if (_gpus.Count > 0)
        {
            _failedPolls = anyOk ? 0 : _failedPolls + 1;
            if (anyOk) Status = T($"NVIDIA · {_gpus.Count} graphics cards");
            else return Array.Empty<CoolingDevice>(); // bayat değer gösterilmesin
        }
        return list;
    }

    public void Dispose() => Suspend();
}
