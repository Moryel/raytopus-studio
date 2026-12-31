using System.Collections.Concurrent;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Native;

namespace RaytopusStudio.Core.Peripherals;

public sealed class PeripheralInfo
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public required string Source { get; init; }
    public string State { get; set; } = T("reading");
    public bool Online { get; set; } = true;
    public int? Battery { get; set; }
    public bool? Charging { get; set; }
    // uykudaki cihazda son bilinenler
    public IReadOnlyList<DeviceOption> Options { get; set; } = Array.Empty<DeviceOption>();
    public string? Serial { get; set; }
    public string? Firmware { get; set; }
    public string? Note { get; set; }

    public DeviceOption? Option(string id) => Options.FirstOrDefault(o => o.Id == id);
    public int? Dpi => Option("dpi")?.First;
    public int? PollingRate => Option("polling") is { Blind: false } o ? o.First : null;

    // yuva değil ad: fare başka yuvaya eşlenince ayarları kaybolmasın
    public string SettingsKey => Key.StartsWith("logi|", StringComparison.Ordinal) ? "logi|" + Name : Key;

    public string Summary => string.Join(" · ", new[]
    {
        Online ? null : T("off / asleep"),
        Battery is { } b ? T($"battery {b}%") + (Charging == true ? T(" (charging)") : "") : null,
        Dpi is { } d ? $"{d} DPI" : null,
        PollingRate is { } p ? $"{p} Hz" : null,
        Option("polling")?.Choices.Any(c => c.Value == 8000) == true ? T("supports 8K") : null,
    }.Where(s => s != null));
}

// 30 sn'de bir, USB değişince ve cihaz uyanınca okur
public sealed class PeripheralService : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    public const int UnknownMaxDpi = 16000;

    readonly Func<IReadOnlyList<UsbDeviceInfo>> _usb;
    readonly Func<IReadOnlyList<RgbDevice>> _icueDevices;
    readonly Func<RgbDevice, int?> _icueBattery;
    // kanalların kendi kilidi var: uyuyan Logitech'i beklemek farenin DPI'ını geciktirmesin
    readonly AutoResetEvent _wake = new(false);
    readonly Dictionary<string, (RazerHid Channel, RazerSettings Settings)> _razer = new();
    readonly Dictionary<string, SteelSeriesSettings> _steel = new();
    readonly Dictionary<string, RogMouseSettings> _rog = new();
    readonly Dictionary<ushort, LogitechHidpp> _logi = new();
    readonly Dictionary<string, LogitechSettings> _logiSettings = new();
    readonly Dictionary<ushort, CorsairReceiver> _corsair = new(); // yalnızca tarayan iş parçacığı kullanır
    readonly Dictionary<string, int> _lastBattery = new();
    // tarama sürerken yazılan ayar yeni listede de görünsün
    readonly object _publish = new();
    Thread? _thread;
    volatile bool _stop;
    volatile bool _woke;
    int _writing;

    public bool ReadOnly { get; init; }
    public Func<ushort, byte, RazerHid?> OpenRazer { get; init; } = RazerHid.Open;
    public Func<RogMouseModel, RogMouseSettings?> OpenRog { get; init; } = RogMouseSettings.Open;
    public Func<SteelSeriesModel, SteelSeriesSettings?> OpenSteelSeries { get; init; } = SteelSeriesSettings.Open;
    public Func<ushort, LogitechHidpp?> OpenLogitech { get; init; } = LogitechHidpp.Open;
    public Func<ushort, CorsairReceiver?> OpenCorsair { get; init; } = CorsairReceiver.Open;
    // klavyenin uyku süresinden (15 dk) uzun olmalı, yoksa sorular uyumasını engelleyebilir
    public TimeSpan CorsairBatteryEvery { get; init; } = TimeSpan.FromMinutes(30);
    // komut kanalı ışık sürücüsünde olduğu için pillerini o okur
    public Func<IReadOnlyList<(RgbDevice Device, BatteryReading Battery)>> DirectBatteries { get; init; } = () => Array.Empty<(RgbDevice, BatteryReading)>();
    // iCUE açık ama SDK'sı kapalı olabilir, alıcıyla konuşulmaz
    public Func<UsbDeviceInfo, bool> Taken { get; init; } = _ => false;

    public IReadOnlyList<PeripheralInfo> Devices { get; private set; } = Array.Empty<PeripheralInfo>();
    public event Action? Updated;

    public PeripheralService(Func<IReadOnlyList<UsbDeviceInfo>> usb, Func<IReadOnlyList<RgbDevice>> icueDevices, Func<RgbDevice, int?> icueBattery)
    {
        _usb = usb;
        _icueDevices = icueDevices;
        _icueBattery = icueBattery;
    }

    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Peripherals", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public void Refresh() => _wake.Set();

    // değerini söylemeyen farenin uykuda unuttuğu anlaşılamaz, yeniden yazılır
    public void AfterSleep()
    {
        _woke = true;
        Refresh();
    }

    void Loop()
    {
        while (!_stop)
        {
            try { Scan(); }
            catch (Exception ex) { Log.Error("Peripherals", "Scan error", ex); }
            if (!_stop) WaitForNews();
        }
        lock (_razer) { foreach (var c in _razer.Values) c.Channel.Dispose(); _razer.Clear(); }
        lock (_rog) { foreach (var c in _rog.Values) c.Dispose(); _rog.Clear(); }
        lock (_steel) { foreach (var c in _steel.Values) c.Dispose(); _steel.Clear(); }
        lock (_logi) { foreach (var c in _logi.Values) c.Dispose(); _logi.Clear(); _logiSettings.Clear(); }
        foreach (var c in _corsair.Values) c.Dispose();
        _corsair.Clear();
    }

    // uyuyan Logitech uyanınca 30 sn beklenmesin diye alıcı dinlenir
    void WaitForNews()
    {
        long end = Environment.TickCount64 + (long)Interval.TotalMilliseconds;
        while (!_stop)
        {
            int left = (int)Math.Max(0, end - Environment.TickCount64);
            KeyValuePair<ushort, LogitechHidpp>[] channels;
            lock (_logi) channels = _logi.ToArray();
            if (channels.Length == 0) { _wake.WaitOne(left); return; }
            if (left == 0 || _wake.WaitOne(0)) return;
            if (Volatile.Read(ref _writing) > 0) { Thread.Sleep(20); continue; } // ayar yazılıyor, kanalı bırak
            foreach (var (pid, ch) in channels)
            {
                if (ch.Listen(Math.Min(left, 250)) is not { } news) continue;
                string key = $"logi|046D:{pid:X4}|{news.Device}";
                bool status = ch.FeatureIndex(news.Device, LogitechHidpp.FeatureDeviceStatus) == news.FeatureIndex;
                if (!status && Devices.Any(d => d.Key == key && d.Online)) continue; // çalışan cihazın olağan bildirimi
                _restored.Remove(key);
                return;
            }
        }
    }

    void Scan()
    {
        var list = new List<PeripheralInfo>();
        var usb = _usb();
        var present = usb.Select(u => u.Id).ToHashSet();
        // birinin hatası ötekileri engellemez, kanalı sonraki turda açılır
        lock (_razer)
        {
            foreach (var k in _razer.Keys.Where(k => !present.Contains(k)).ToList()) { _razer[k].Channel.Dispose(); _razer.Remove(k); }
            foreach (var u in usb.Where(u => u.Vid == "1532" && !_stop))
                try { if (ReadRazer(u) is { } r) list.Add(r); }
                catch (Exception ex) { Drop(u, ex); }
        }
        bool woke = _woke;
        _woke = false;
        lock (_rog)
        {
            foreach (var k in _rog.Keys.Where(k => woke || !present.Contains(k)).ToList()) CloseRog(k);
            foreach (var u in usb.Where(u => u.Vid == "0B05" && !_stop))
                try { if (ReadRog(u) is { } r) list.Add(r); }
                catch (Exception ex) { Drop(u, ex); }
        }
        lock (_steel)
        {
            foreach (var k in _steel.Keys.Where(k => woke || !present.Contains(k)).ToList()) CloseSteelSeries(k);
            foreach (var u in usb.Where(u => u.Vid == "1038" && !_stop))
                try { if (ReadSteelSeries(u) is { } s) list.Add(s); }
                catch (Exception ex) { Drop(u, ex); }
        }
        lock (_logi)
        {
            foreach (var p in _logi.Keys.Where(p => !present.Contains($"046D:{p:X4}")).ToList()) CloseLogitech(p);
            foreach (var u in usb.Where(u => u.Vid == "046D" && !_stop))
                try { list.AddRange(ReadLogitech(u).ToList()); }
                catch (Exception ex) { Drop(u, ex); }
        }
        var icue = _icueDevices();
        foreach (var m in CorsairKeyboardModel.All)
        {
            if (_stop) break;
            // iki program aynı anda sorarsa cevaplar karışıyor, iCUE açıkken kanal kapalı
            if (icue.Count > 0 || present.Contains(m.UsbId) || usb.FirstOrDefault(u => u.Id == m.ReceiverUsbId) is not { } u || Taken(u))
            {
                CloseCorsair(m.ReceiverPid);
                continue;
            }
            try { if (ReadCorsair(m) is { } k) list.Add(k); }
            catch (Exception ex) { Drop(u, ex); }
        }
        foreach (var (d, b) in DirectBatteries())
            if (list.All(x => x.Key != d.Key)) // kablosu yeni çekilen klavye bir an iki yerde görünebiliyor
                list.Add(new PeripheralInfo { Key = d.Key, Name = d.Name, Source = T("USB cable"), State = T("connected"), Battery = b.Percent, Charging = b.Charging, Firmware = b.Firmware });
        if (_stop) return; // yarım kalan okuma bildirilmez
        foreach (var d in icue)
        {
            if (_icueBattery(d) is not { } bat) continue; // yalnızca pilliler
            list.Add(new PeripheralInfo { Key = d.Key, Name = d.Name, Source = "iCUE", Battery = bat, State = "iCUE" });
        }
        foreach (var d in list)
            if (d.Battery is { } level) _lastBattery[d.Key] = level;
            else if (!d.Online && _lastBattery.TryGetValue(d.Key, out int last)) d.Battery = last;
        lock (_publish)
        {
            // okunduktan sonra değiştirilen ayarın son değeri geçerli
            foreach (var d in list)
                if (_known.TryGetValue(d.Key, out var latest)) d.Options = latest;
            Devices = list;
        }
        foreach (var d in list) Log.State("Peripheral · " + d.Name, $"{d.Source} · {d.State}{(d.Summary.Length > 0 ? " · " + d.Summary : "")}");
        Notify();
    }

    void Notify()
    {
        try { Updated?.Invoke(); }
        catch (Exception ex) { Log.Error("Peripherals", "Could not process the notification", ex); }
    }

    void Drop(UsbDeviceInfo u, Exception ex)
    {
        Log.Error("Peripheral · " + u.Product, "Could not be read", ex);
        if (_razer.Remove(u.Id, out var r)) r.Channel.Dispose();
        CloseSteelSeries(u.Id);
        CloseRog(u.Id);
        ushort pid = Convert.ToUInt16(u.Pid, 16);
        CloseLogitech(pid);
        CloseCorsair(pid);
    }

    void CloseLogitech(ushort pid)
    {
        if (!_logi.Remove(pid, out var ch)) return;
        ch.Dispose();
        foreach (var k in _logiSettings.Keys.Where(k => k.StartsWith($"logi|046D:{pid:X4}|", StringComparison.Ordinal)).ToList()) _logiSettings.Remove(k);
    }

    RazerSettings? RazerChannel(UsbDeviceInfo u)
    {
        if (_razer.TryGetValue(u.Id, out var known)) return known.Settings;
        ushort pid = Convert.ToUInt16(u.Pid, 16);
        bool keyboard = Products.TypeOf(u.Product, u.Id, u.Kind ?? DeviceType.Unknown) == DeviceType.Keyboard;
        foreach (var tid in new byte[] { 0x1F, 0xFF, 0x3F })
        {
            var c = OpenRazer(pid, tid);
            if (c == null) return null; // ayar kanalı yok (Barracuda)
            var s = new RazerSettings(c, RazerModel.MaxDpi(pid) ?? UnknownMaxDpi, keyboard);
            if (s.Firmware != null) { _razer[u.Id] = (c, s); return s; }
            c.Dispose();
        }
        return null;
    }

    PeripheralInfo? ReadRazer(UsbDeviceInfo u)
    {
        if (RazerChannel(u) is not { } s) return null;
        string key = "razer|" + u.Id;
        var (battery, charging) = s.Battery();
        var info = new PeripheralInfo
        {
            Key = key, Name = u.Product, Source = "Razer", State = T("connected"), Firmware = s.Firmware, Serial = s.Serial,
            Options = Keep(key, s.Read()), Battery = battery, Charging = charging,
            Note = RazerModel.Find(Convert.ToUInt16(u.Pid, 16)) is { Tried: true } ? null
                : T("These settings have not been tried on a real one of this model yet. Raytopus changes nothing by itself, and reads every value back after writing it."),
        };
        return info.Options.Count == 0 && info.Battery == null ? null : info;
    }

    void CloseRog(string id)
    {
        _restored.Remove("rog|" + id);
        if (_rog.Remove(id, out var s)) s.Dispose();
    }

    PeripheralInfo? ReadRog(UsbDeviceInfo u)
    {
        if (RogMouseModel.Find(Convert.ToUInt16(u.Pid, 16)) is not { Dpi: not null } m) return null;
        if (Taken(u))
        {
            CloseRog(u.Id);
            return null;
        }
        if (!_rog.TryGetValue(u.Id, out var s))
        {
            if (OpenRog(m) is not { } opened) return null;
            _rog[u.Id] = s = opened;
        }
        string key = "rog|" + u.Id;
        var info = new PeripheralInfo
        {
            Key = key, Name = m.Name, Source = "ASUS", State = T("connected"), Options = Keep(key, s.Read()),
            Note = m.Tried ? null : T("These settings have not been tried on a real one of this model yet. Raytopus changes nothing by itself, and reads every value back after writing it."),
        };
        if (info.Options.Count == 0) return null;
        Restore(info, s);
        return info;
    }

    void CloseSteelSeries(string id)
    {
        _restored.Remove("steel|" + id);
        if (_steel.Remove(id, out var s)) s.Dispose();
    }

    PeripheralInfo? ReadSteelSeries(UsbDeviceInfo u)
    {
        if (SteelSeriesModel.Find(Convert.ToUInt16(u.Pid, 16)) is not { Settings: not null } m) return null;
        if (!_steel.TryGetValue(u.Id, out var s))
        {
            if (OpenSteelSeries(m) is not { } opened) return null;
            _steel[u.Id] = s = opened;
        }
        string key = "steel|" + u.Id;
        s.Taken = Taken(u);
        if (s.Taken)
        {
            s.Forget();
            _restored.Remove(key);
        }
        var battery = s.Taken ? null : s.Battery();
        bool asleep = s.Wireless && !s.Taken && battery == null;
        if (asleep) _restored.Remove(key); // uyanınca ayarları yeniden gönderilsin
        var info = new PeripheralInfo
        {
            Key = key, Name = u.Product, Source = "SteelSeries", State = asleep ? T("asleep or off") : T("connected"), Battery = battery?.Percent, Charging = battery?.Charging, Options = Keep(key, s.Read()),
            Note = m.Tried ? null : T("These settings have not been tried on a real one of this model yet. The mouse can't be asked for its values, so Raytopus can't check that it accepted them: you will notice it from the pointer. Nothing is sent until you choose a value."),
        };
        if (!s.Taken && !asleep) Restore(info, s);
        return info;
    }

    IEnumerable<PeripheralInfo> ReadLogitech(UsbDeviceInfo u)
    {
        ushort pid = Convert.ToUInt16(u.Pid, 16);
        if (!_logi.TryGetValue(pid, out var ch))
        {
            if (OpenLogitech(pid) is not { } opened) yield break;
            _logi[pid] = ch = opened;
        }
        bool receiver = u.Product.Contains("receiver", StringComparison.OrdinalIgnoreCase);
        var slots = receiver ? Enumerable.Range(1, 6).Select(i => (byte)i) : new byte[] { 0xFF };
        foreach (var slot in slots)
        {
            if (_stop) yield break; // uykudaki yuvalar çıkışı geciktirmesin
            var (state, ver) = ch.Probe(slot);
            if (state == LogitechHidpp.SlotState.Empty) continue;
            string key = $"logi|{u.Id}|{slot}";
            if (state != LogitechHidpp.SlotState.Online)
            {
                _restored.Remove(key); // uyanınca ayarları yeniden denetlensin
                // uykudaki cihaz cevap vermeyebilir, eşleşmeyi alıcının kaydı söyler
                string? paired = receiver ? ch.PairedName(slot) : null;
                if (state == LogitechHidpp.SlotState.NoAnswer && paired == null) continue;
                yield return new PeripheralInfo
                {
                    Key = key, Name = _names.GetValueOrDefault(key) ?? paired ?? T($"{u.Product} · slot {slot}"), Source = "Logitech HID++", Online = false,
                    State = T("paired"), Options = Known(key),
                };
                continue;
            }
            string? name = ch.Name(slot);
            if (name != null) _names[key] = name;
            if (!_logiSettings.TryGetValue(key, out var s)) _logiSettings[key] = s = new LogitechSettings(ch, slot);
            var bat = ch.Battery(slot);
            var info = new PeripheralInfo
            {
                Key = key, Name = name ?? _names.GetValueOrDefault(key) ?? T($"Logitech device (slot {slot})"), Source = "Logitech HID++", State = T($"connected · HID++ {ver}"),
                Battery = bat?.Percent, Charging = bat?.Charging, Note = bat is { Percent: null } ? T($"Battery level: {bat.Level}") : null,
                Options = Keep(key, s.Read()),
            };
            Restore(info, s);
            yield return info;
        }
    }

    readonly Dictionary<string, string> _names = new();

    void CloseCorsair(ushort pid)
    {
        if (_corsair.Remove(pid, out var c)) c.Dispose();
    }

    PeripheralInfo? ReadCorsair(CorsairKeyboardModel m)
    {
        if (!_corsair.TryGetValue(m.ReceiverPid, out var r))
        {
            if (OpenCorsair(m.ReceiverPid) is not { } opened) return null;
            _corsair[m.ReceiverPid] = r = opened;
        }
        r.Update(CorsairBatteryEvery, ReadOnly);
        return new PeripheralInfo
        {
            Key = m.Key, Name = m.Name, Source = T("Wireless receiver"), Online = r.Online, State = r.Online ? T("connected") : T("paired"),
            Battery = r.Battery?.Percent, Charging = r.Online ? r.Battery?.Charging : null, Firmware = r.Battery?.Firmware,
        };
    }

    readonly ConcurrentDictionary<string, IReadOnlyList<DeviceOption>> _known = new();
    readonly ConcurrentDictionary<string, ConcurrentDictionary<string, int[]>> _wanted = new();
    // kaç kez geri yazıldı, sonraki deneme ne zaman
    readonly Dictionary<string, (int Times, long Next)> _restored = new();

    IReadOnlyList<DeviceOption> Known(string key) => _known.TryGetValue(key, out var o) ? o : Array.Empty<DeviceOption>();

    // kablosuzda tek cevap kaybolunca ayar sayfadan kaybolmasın
    IReadOnlyList<DeviceOption> Keep(string key, IReadOnlyList<DeviceOption> now)
    {
        if (_known.TryGetValue(key, out var old))
        {
            var read = now.ToDictionary(o => o.Id);
            // serbest kalma hızı yalnızca SmartShift açıkken var
            bool Gone(DeviceOption o) => o.Id == "wheel.speed" && read.TryGetValue("wheel.shift", out var s) && s.First == 0;
            if (old.Any(o => !read.ContainsKey(o.Id) && !Gone(o)))
                now = old.Where(o => !Gone(o)).Select(o => read.GetValueOrDefault(o.Id) ?? o).Concat(now.Where(n => old.All(o => o.Id != n.Id))).ToList();
        }
        return _known[key] = now;
    }

    // ayar anahtarı, ayar, değer
    public event Action<string, string, int[]>? Changed;

    // Start'tan önce
    public void LoadWanted(IReadOnlyDictionary<string, Dictionary<string, int[]>> saved)
    {
        foreach (var (key, options) in saved) _wanted[key] = new(options);
    }

    void Remember(PeripheralInfo d, DeviceOption o, IReadOnlyList<int> value)
    {
        if (o.Stored || o.Momentary) return;
        _wanted.GetOrAdd(d.SettingsKey, _ => new())[o.Id] = value.ToArray();
        try { Changed?.Invoke(d.SettingsKey, o.Id, value.ToArray()); }
        catch (Exception ex) { Log.Error("Peripherals", "Could not save the setting", ex); }
    }

    // Logi Options+ da yazabilir: 10 sn sonra bir kez daha bakılır, sonra karışılmaz
    void Restore(PeripheralInfo d, ISettingsSource source)
    {
        if (ReadOnly || !_wanted.TryGetValue(d.SettingsKey, out var want) || want.IsEmpty) return;
        var (times, next) = _restored.GetValueOrDefault(d.Key);
        if (times >= 2 || Environment.TickCount64 < next) return;
        var written = new List<string>();
        // serbest kalma hızını yazmak SmartShift'i de açıyor, aç / kapa ondan sonra
        foreach (var (id, value) in want.OrderBy(w => w.Key == "wheel.shift"))
        {
            if (d.Option(id) is not { } o || !o.Unknown && o.Value.SequenceEqual(value) || o.Validate(value) != null) continue;
            if (source.Write(o, value) == null) written.Add($"{o.Name}: {o.Format(value)}");
        }
        _restored[d.Key] = (times + 1, Environment.TickCount64 + 10_000);
        if (written.Count == 0) return;
        d.Options = Keep(d.Key, source.Read());
        Log.Info("Peripheral · " + d.Name, "Saved settings written back · " + string.Join(" · ", written));
    }

    // null: oldu; uykudaki cihazda saklanır, uyanınca yazılır
    public string? Set(string key, string id, params int[] value)
    {
        var d = Devices.FirstOrDefault(p => p.Key == key);
        if (d == null) return T("Device not found");
        if (d.Option(id) is not { } o) return T("This device has no such setting");
        if (o.Validate(value) is { } err) return err;
        if (ReadOnly) return T("A test run does not write to the device");
        if (!d.Online)
        {
            if (o.Stored || o.Momentary) return T("The device is asleep or off");
            Remember(d, o, value);
            Publish(d, _known[key] = d.Options.Select(x => x.Id == id ? x with { Value = value.ToArray() } : x).ToList());
            return null;
        }
        Interlocked.Increment(ref _writing);
        try
        {
            bool razer = key.StartsWith("razer|", StringComparison.Ordinal), steel = key.StartsWith("steel|", StringComparison.Ordinal), rog = key.StartsWith("rog|", StringComparison.Ordinal);
            lock (razer ? _razer : steel ? _steel : rog ? _rog : (object)_logi)
            {
                ISettingsSource? source = razer
                    ? _razer.TryGetValue(key[6..], out var r) ? r.Settings : null
                    : steel ? _steel.GetValueOrDefault(key[6..])
                    : rog ? _rog.GetValueOrDefault(key[4..])
                    : _logiSettings.GetValueOrDefault(key);
                if (source == null) return T("The device was removed");
                if (source.Write(o, value) is { } refused)
                {
                    if (steel) { CloseSteelSeries(key[6..]); Refresh(); }
                    return refused;
                }
                Publish(d, Keep(key, source.Read()));
            }
            var back = d.Option(id);
            if (back == null || !back.Value.SequenceEqual(value)) return T($"Written, but the device reports \"{back?.Text ?? "?"}\"");
            Remember(d, o, value);
            Log.Info("Peripheral · " + d.Name, $"{o.Name}: {o.Format(value)}");
            return null;
        }
        finally { Interlocked.Decrement(ref _writing); }
    }

    // taramanın o arada yayımladığı kayda da işler
    void Publish(PeripheralInfo d, IReadOnlyList<DeviceOption> options)
    {
        lock (_publish)
        {
            d.Options = options;
            if (Devices.FirstOrDefault(x => x.Key == d.Key) is { } now) now.Options = options;
        }
    }

    // kanalları okuyan iş parçacığı kapatır, kapanış uzun bekletilmez
    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread?.Join(300);
    }
}
