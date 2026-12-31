using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Control;
using RaytopusStudio.Core.Cooling;
using RaytopusStudio.Core.Discovery;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Icue;
using RaytopusStudio.Core.Input;
using RaytopusStudio.Core.Maps;
using RaytopusStudio.Core.Native;
using RaytopusStudio.Core.Peripherals;

// okuyan, rapor gelene ya da kanal kapanana kadar bekler
sealed class SahteOlay : IReportPort
{
    readonly DemoInbox _queue = new();
    public bool Closed => _queue.Closed;

    public void Push(byte[] report) => _queue.Add(report);
    public void Write(ReadOnlySpan<byte> data, int reportLength) => throw new IOException("sahte: bu kanala yazılmaz");
    public byte[]? Read(int reportLength, int timeoutMs) =>
        _queue.Take(timeoutMs) ?? (_queue.Closed ? throw new IOException("sahte: kanal kapandı") : null);
    public void Drain(int max = 64) => _queue.Drain(int.MaxValue);
    public void Dispose() => _queue.Close();
}

// gerçek K65 Plus gibi cevap verir
sealed class SahteKlavye
{
    readonly object _lock = new();
    readonly List<byte[]> _commands = new();
    readonly List<byte> _data = new();
    readonly Rgb[] _shown = new Rgb[CorsairKeyboardModel.Addresses];
    int _need, _open;

    public volatile int Mode = CorsairLink.HardwareMode;
    // 0: klavye bu soruyu bilmiyor
    public int Layout = CorsairLink.IsoLayout;
    public volatile bool LightOpen, Silent, Broken, RejectMode, NoEvents, NoLight;
    public int LightHandle;
    // klavyede saklanan hazır ışık; null: tanımıyor
    public byte[]? Preset;
    public readonly List<byte[]> PresetWrites = new();
    bool _presetOpen;
    int _presetRead;
    // kablosuz: 9 klavye, 8 alıcı; uyuyorsa alıcı 6 der
    public bool Air;
    public volatile bool Asleep;
    public volatile int ReceiverMode = CorsairLink.HardwareMode;
    // binde; 1 şarj oluyor, 2 olmuyor, 3 dolu
    public volatile int Battery = 970, BatteryState = 2;
    public Action<byte[]>? Before;
    public volatile SahteOlay? Events, Media;
    public readonly ConcurrentQueue<MediaAction> Actions = new();

    public List<byte[]> Commands { get { lock (_lock) return _commands.ToList(); } }
    public Rgb At(string key) { lock (_lock) return _shown[key == "" ? 0 : CorsairKeyboardModel.AddressOf(key)]; }
    public bool RestDark(IEnumerable<string> keys)
    {
        var used = keys.Select(CorsairKeyboardModel.AddressOf).Append(0).ToHashSet();
        lock (_lock) return Enumerable.Range(0, _shown.Length).All(i => used.Contains(i) || _shown[i] == Rgb.Black);
    }
    public int OpenPorts => Volatile.Read(ref _open);
    public void Clear() { lock (_lock) _commands.Clear(); }

    // kip, okuma ve geçici ışık dışında komut gelmemeli
    public bool OnlySafe => Commands.All(b => (b[0] == 0x08 || Air && b[0] == 0x09) && b[1] switch
    {
        0x06 or 0x07 or 0x08 or 0x09 when Preset != null && b[2] == 1 => true,
        0x0D when Preset != null && b[2] == 1 && b[3] == 0x60 && b[4] == 0x6D => true,
        0x01 => b[2] == 0x03 && b[3] == 0 && b[4] is 1 or 2,
        0x02 or 0x12 => true,
        0x05 => b[2] == 1 && b[3] <= 2,
        0x06 or 0x07 => b[2] == LightHandle,
        0x09 => b[2] == LightHandle && b[3] == 0, // açık kanalın boyu
        0x0D => b[2] <= 2 && (b[3] == 0x22 || Air && b[3] == 0x01) && b[4] == 0, // 01 de geçici ışık kanalı
        _ => false,
    });

    public IReportPort Open()
    {
        if (Broken) throw new IOException("sahte: klavye yok");
        Interlocked.Increment(ref _open);
        return new Port(this);
    }

    public CorsairKeyboardLight Driver(string[]? keys = null, int checkMs = 5000, int batteryMs = 60_000) =>
        new(Open(), keys ?? CorsairKeyboardModel.Keys(iso: true), Listen) { CheckMs = checkMs, BatteryMs = batteryMs };

    CorsairKeyboardEvents Listen() =>
        NoEvents ? throw new IOException("sahte: olay kanalı açılamadı") : new(Events = new SahteOlay(), Media = new SahteOlay(), Actions.Enqueue);

    byte[]? Answer(byte[] b)
    {
        lock (_lock)
        {
            Before?.Invoke(b);
            _commands.Add(b);
            if (Silent) return null;
            var r = new byte[CorsairLink.Size];
            r[1] = b[1];
            bool receiver = Air && b[0] == 0x08;
            r[2] = (byte)(!receiver && Asleep ? 6 : (receiver ? Receive(b, r.AsSpan(3, 4)) : Run(b, r.AsSpan(3))) ? 0 : 3);
            return r;
        }
    }

    bool Receive(byte[] b, Span<byte> value)
    {
        if (b[1] == 0x01) ReceiverMode = b[4];
        else if (b[1] == 0x02) value[0] = (byte)(b[2] == CorsairLink.Mode ? ReceiverMode : b[2] == CorsairLink.Children && !Asleep ? 2 : 0);
        return b[1] is 0x01 or 0x02 or 0x12;
    }

    bool Run(byte[] b, Span<byte> value)
    {
        if (Preset != null && b[1] == 0x0D && b[3] == 0x60 && b[4] == 0x6D) { _presetRead = 0; return b[2] == 1 && !_presetOpen && (_presetOpen = true); }
        if (_presetOpen && b[b[1] == 0x05 ? 3 : 2] == 1)
            switch (b[1])
            {
                case 0x05: _presetOpen = false; return true;
                case 0x09: BinaryPrimitives.WriteInt32LittleEndian(value[2..], Preset!.Length); return true;
                case 0x08:
                    int count = Math.Min(value.Length, Preset!.Length - _presetRead);
                    Preset.AsSpan(_presetRead, count).CopyTo(value);
                    _presetRead += count;
                    return count > 0;
                case 0x06 or 0x07:
                    if (b[1] == 0x06) { _need = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(3)); _data.Clear(); }
                    var part = b.AsSpan(b[1] == 0x06 ? 7 : 3);
                    _data.AddRange(part[..Math.Min(part.Length, _need - _data.Count)]);
                    if (_data.Count == _need) PresetWrites.Add(Preset = _data.ToArray());
                    return true;
            }
        switch (b[1])
        {
            case 0x01:
                if (RejectMode) return false;
                Mode = b[4];
                if (Mode == CorsairLink.HardwareMode) LightOpen = false;
                return true;
            case 0x02:
                int v = b[2] switch { CorsairLink.Mode => Mode, CorsairLink.KeyLayout => Layout, CorsairLink.BatteryLevel => Battery, CorsairLink.BatteryState => BatteryState, CorsairLink.Firmware => 0x9A1A05, _ => 0 };
                BinaryPrimitives.WriteInt32LittleEndian(value, v);
                return v != 0;
            case 0x0D: return b[3] == 0x22 && b[2] == LightHandle && !NoLight && !LightOpen && (LightOpen = true);
            case 0x05: return b[3] == LightHandle && LightOpen && !(LightOpen = false);
            case 0x09: return LightOpen;
            case 0x06:
                if (!LightOpen || Mode != CorsairLink.SoftwareMode) return false;
                _need = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(3));
                _data.Clear();
                return Take(b.AsSpan(7));
            case 0x07: return LightOpen && _data.Count < _need && Take(b.AsSpan(3));
            case 0x12: return true;
        }
        return false;
    }

    bool Take(ReadOnlySpan<byte> part)
    {
        _data.AddRange(part[..Math.Min(part.Length, _need - _data.Count)]);
        if (_data.Count < _need) return true;
        if (_need != 2 + _shown.Length * 3 || _data[0] != 0x12 || _data[1] != 0) return false;
        for (int i = 0; i < _shown.Length; i++) _shown[i] = new Rgb(_data[2 + i * 3], _data[3 + i * 3], _data[4 + i * 3]);
        return true;
    }

    sealed class Port : IReportPort
    {
        readonly SahteKlavye _k;
        readonly Queue<byte[]> _in = new();
        bool _closed;
        public Port(SahteKlavye k) => _k = k;

        void Check() { if (_closed || _k.Broken) throw new IOException("sahte: klavye çıkarıldı"); }

        public void Write(ReadOnlySpan<byte> data, int reportLength)
        {
            Check();
            if (reportLength != CorsairLink.Size || data.Length > reportLength) throw new ArgumentException("rapor boyu yanlış");
            var b = new byte[reportLength];
            data.CopyTo(b);
            if (_k.Answer(b) is { } r) _in.Enqueue(r);
        }

        public byte[]? Read(int reportLength, int timeoutMs)
        {
            Check();
            if (_in.TryDequeue(out var r)) return r;
            Thread.Sleep(timeoutMs);
            return null;
        }

        public void Drain(int max = 64) => _in.Clear();
        public void Dispose() { if (!_closed) Interlocked.Decrement(ref _k._open); _closed = true; }
    }
}

static class KlavyeTestleri
{
    static readonly CorsairKeyboardModel K65 = CorsairKeyboardModel.Find(0x2B11)!;
    const string Path = @"\\?\hid#vid_1b1c&pid_2b11&mi_01#9&1a2b&0&0000#{x}";

    static byte[] Dial(int turn) { var r = new byte[64]; r[1] = 0x05; r[4] = (byte)(sbyte)turn; return r; }
    static byte[] Keys(params int[] codes)
    {
        var r = new byte[64];
        r[1] = 0x02;
        foreach (int c in codes) r[2 + c / 8] |= (byte)(1 << c % 8);
        return r;
    }

    public static void Run(Action<bool, string> Check)
    {
        Kimlik(Check);
        Isik(Check);
        Hatalar(Check);
        Birakma(Check);
        Dugme(Check);
        Alici(Check);
        Pil(Check);
        KabloPili(Check);
    }

    static void KabloPili(Action<bool, string> Check)
    {
        var kb = new SahteKlavye { Battery = 990, BatteryState = 1 };
        IReadOnlyList<UsbDeviceInfo> usb = new UsbDeviceInfo[]
        {
            new("1B1C", "2B11", "Corsair", "CORSAIR K65 PLUS WIRELESS", "y"), new("1B1C", "2B07", "Corsair", "K65 PLUS Wireless Receiver", "x"),
        };
        int receiver = 0;
        using var native = new NativeBackend();
        using var ps = new PeripheralService(() => usb, () => Array.Empty<RgbDevice>(), _ => null)
        {
            OpenCorsair = _ => { Interlocked.Increment(ref receiver); return null; }, OpenLogitech = _ => null, OpenRazer = (_, _) => null, DirectBatteries = () => native.Batteries,
        };
        native.BatteryRead += ps.Refresh;
        const string path = @"\\?\hid#vid_1b1c&pid_2b11&mi_01#9&1&0&0000#{x}";
        native.Apply(new[] { new NativeCandidate(path, _ => K65.Describe(path, iso: true), _ => kb.Driver(checkMs: 20, batteryMs: 60)) }, null);
        var d = native.Devices[0];
        byte shade = 0;
        bool Shows(Func<PeripheralInfo, bool> what) => Bekle.Until(() =>
        {
            native.Submit(d, Bekle.Solid(82, ++shade, 0, 0)); // renk akarken
            return ps.Devices is [var p] && what(p);
        }, 3000);

        ps.Start();
        native.SetTargets(new[] { (d, new ControlDecision(ControlKind.Live, "Canlı", "", Fps: 60)) });
        Check(Shows(p => p is { Battery: 99, Charging: true, Online: true, Firmware: "5.26.154" } && p.Key == K65.Key), $"Pil: kabloda ışık sürücüsü okuyor, 30 saniyelik taramayı beklemeden görünüyor ({(ps.Devices.Count > 0 ? ps.Devices[0].Summary : "yok")})");
        (kb.Battery, kb.BatteryState) = (1000, 3);
        Check(Shows(p => p is { Battery: 100, Charging: true }), "Pil: kabloda dolarken yeniden okunuyor");
        kb.Battery = 0;
        Thread.Sleep(150);
        Check(Shows(p => p.Battery == 100), "Pil: kabloda da anlamsız değer son bilinenin yerine geçmiyor");
        var list = Products.Build(new(native.Devices, ps.Devices, Array.Empty<CoolingDevice>(), Coverage.Build(usb, native.Devices, false), Array.Empty<InternalPart>()));
        Check(list is [{ Light: not null, LightNote: null, Peripheral.Battery: 100 } one] && one.Key == K65.Key, "Pil: kablodaki klavye tek ürün, ışığı ve pili aynı sayfada");
        native.SetTargets(new[] { (d, new ControlDecision(ControlKind.Off, "Kapalı", "")) });
        Check(Bekle.Until(() => ps.Devices.Count == 0 && kb.OpenPorts == 0, 3000) && kb is { Mode: CorsairLink.HardwareMode, OnlySafe: true } && receiver == 0,
            "Pil: ışığı bırakılan klavyede eski değer kalmıyor; bu sırada alıcıya hiç sorulmuyor");
    }

    static void Pil(Action<bool, string> Check)
    {
        var kb = new SahteKlavye { Air = true };
        UsbDeviceInfo receiver = new("1B1C", "2B07", "Corsair", "K65 PLUS Wireless Receiver", "x"), cable = new("1B1C", "2B11", "Corsair", "CORSAIR K65 PLUS WIRELESS", "y");
        IReadOnlyList<UsbDeviceInfo> usb = new[] { receiver };
        IReadOnlyList<RgbDevice> icue = Array.Empty<RgbDevice>();
        bool icueOpen = false;
        using var ps = new PeripheralService(() => usb, () => icue, _ => 40)
        {
            Taken = _ => icueOpen,
            OpenCorsair = pid => pid == K65.ReceiverPid ? new CorsairReceiver(kb.Open()) : null, OpenLogitech = _ => null, OpenRazer = (_, _) => null,
        };
        int scans = 0;
        ps.Updated += () => Interlocked.Increment(ref scans);
        bool Next() { int n = Volatile.Read(ref scans); ps.Refresh(); return Bekle.Until(() => Volatile.Read(ref scans) > n, 3000); }
        PeripheralInfo? Now() => ps.Devices.FirstOrDefault(d => d.Key == K65.Key);
        int Asked() => kb.Commands.Count(b => b[0] == 0x09);

        ps.Start();
        Check(Bekle.Until(() => Now() != null, 3000) && Now() is { Online: true, Battery: 97, Charging: false, Firmware: "5.26.154" } && kb.Commands.All(b => b[1] == 0x02),
            $"Pil: kablosuz klavyeninki alıcıdan okunuyor, klavyeye hiçbir şey yazılmıyor ({Now()?.Summary})");
        int asked = Asked();
        Check(asked > 0 && Next() && Now()?.Battery == 97 && Asked() == asked, "Pil: uyanık klavyeye her taramada sorulmuyor");
        (kb.Asleep, kb.Battery, kb.BatteryState) = (true, 500, 1);
        Check(Next() && Now() is { Online: false, Battery: 97, Charging: null } && Asked() == asked, "Pil: uyuyan klavyeye dokunulmuyor, son okunan değer duruyor");
        kb.Asleep = false;
        Check(Next() && Now() is { Online: true, Battery: 50, Charging: true }, "Pil: klavye uyanınca hemen yeniden okunuyor");
        kb.Battery = 0;
        (kb.Asleep, _) = (true, Next());
        kb.Asleep = false;
        Check(Next() && Now() is { Online: true, Battery: 50 }, "Pil: anlamsız değer son bilinenin yerine geçmiyor");

        var list = Products.Build(new(Array.Empty<RgbDevice>(), ps.Devices, Array.Empty<CoolingDevice>(), Coverage.Build(usb, Array.Empty<RgbDevice>(), false), Array.Empty<InternalPart>()));
        Check(list is [{ Type: DeviceType.Keyboard, Light: null, LightNote: not null, Peripheral.Battery: 50 } one] && one.Key == K65.Key, "Pil: kablosuz klavye tek ürün, pili ve ışığının neden sürülemediği aynı sayfada");

        kb.Clear();
        usb = new[] { receiver, cable };
        Check(Next() && Now() == null && kb is { Commands.Count: 0, OpenPorts: 0 }, "Pil: klavye kablodayken alıcısına sorulmuyor, kanalı kapalı");

        // anahtar kablosuza alındı: gerçek K65 yazılım kipinde kalıyor
        (usb, kb.Mode, kb.Battery, kb.BatteryState) = (new[] { receiver }, CorsairLink.SoftwareMode, 990, 1);
        Check(Next() && Now() is { Online: true, Battery: 99, Charging: true } && kb is { Mode: CorsairLink.HardwareMode, OnlySafe: true } && kb.Commands.All(b => b[1] is 0x02 or 0x05 || b[0] == 0x09 && b[1] == 0x01 && b[4] == CorsairLink.HardwareMode),
            "Kip: kablodan kablosuza yazılım kipinde geçen klavye kendi kipine dönüyor, pili de o an okunuyor");
        kb.Mode = CorsairLink.SoftwareMode;
        Check(Next() && Next() && kb.Mode == CorsairLink.SoftwareMode, "Kip: klavyeyi sonradan başka bir program alırsa Raytopus onunla çekişmiyor");
        using (var trial = new CorsairReceiver(kb.Open()))
        {
            trial.Update(TimeSpan.Zero, readOnly: true);
            Check(trial is { Online: true, Battery.Percent: 99 } && kb.Mode == CorsairLink.SoftwareMode, "Kip: deneme çalıştırması klavyenin kipine dokunmuyor");
        }
        usb = new[] { receiver, cable };
        bool wired = Next();
        usb = new[] { receiver };
        kb.RejectMode = true;
        bool stuck = Next() && kb.Mode == CorsairLink.SoftwareMode && Now() is { Online: true, Battery: 99 };
        kb.RejectMode = false;
        Check(wired && stuck && Next() && kb.Mode == CorsairLink.HardwareMode, "Kip: klavye ilk seferde kabul etmezse pili yine görünüyor, sonraki turda yeniden deneniyor");

        icueOpen = true;
        kb.Mode = CorsairLink.SoftwareMode;
        bool left = Next();
        kb.Clear();
        Check(left && Next() && kb is { Commands.Count: 0, OpenPorts: 0, Mode: CorsairLink.SoftwareMode }, "Kip: iCUE açıkken (SDK'sı kapalı olsa da) alıcıya hiç dokunulmuyor");
        icueOpen = false;
        (usb, icue) = (new[] { receiver }, new[] { new RgbDevice { Backend = DeviceBackend.Icue, BackendId = "a", Name = "Corsair K65 PLUS WIRELESS", Vendor = "Corsair", Type = DeviceType.Keyboard } });
        Check(Next() && ps.Devices is [{ Source: "iCUE", Battery: 40 }] && kb.Commands.Count == 0, "Pil: iCUE açıkken ondan geliyor, alıcıyla iki program birden konuşmuyor");
        (usb, icue) = (Array.Empty<UsbDeviceInfo>(), Array.Empty<RgbDevice>());
        Check(Next() && ps.Devices.Count == 0 && kb.OpenPorts == 0, "Pil: alıcı çıkarılınca kanalı kapanıyor");
    }

    // ne olursa olsun klavye de alıcı da kendi kipine dönmeli
    static void Alici(Action<bool, string> Check)
    {
        static int Try(SahteKlavye kb, string what)
        {
            var screen = Console.Out;
            Console.SetOut(TextWriter.Null);
            try { using var port = kb.Open(); return CorsairKlavye.Do(what, port, air: true, pace: 0); }
            finally { Console.SetOut(screen); }
        }
        static bool Home(SahteKlavye kb) => kb is { Mode: CorsairLink.HardwareMode, ReceiverMode: CorsairLink.HardwareMode, LightOpen: false, OpenPorts: 0, OnlySafe: true };

        var kb = new SahteKlavye { Air = true };
        Check(Try(kb, "oku") == 0 && Home(kb) && kb.Commands.All(b => b[1] is 0x02 or 0x12) && kb.Commands.Any(b => b[0] == 0x09), "Alıcı: okuma hiçbir şeyi değiştirmiyor");
        bool both = true;
        kb.Before = b => both &= b[1] != 0x06 || b[0] == 0x09 && kb is { Mode: CorsairLink.SoftwareMode, ReceiverMode: CorsairLink.SoftwareMode };
        Check(Try(kb, "isik") == 0 && both && kb.At("W") == new Rgb(0, 236, 19) && kb.At("W") == kb.At("Space") && Home(kb), "Alıcı: renkler klavyeye adresleniyor, sonunda klavye de alıcı da kendi kipine dönüyor");

        var dark = new SahteKlavye { Air = true, NoLight = true };
        Check(Try(dark, "isik") == 1 && Home(dark) && dark.Commands.All(b => b[1] is not (0x06 or 0x07)), "Alıcı: klavye ışık kanalını açmazsa renk gönderilmiyor, ikisi de kendi kipine dönüyor");

        Check(Try(dark, "ara") == 1 && Home(dark) && dark.Commands.All(b => b[1] is not (0x06 or 0x07)), "Alıcı: arama hiçbir yol bulamazsa renk gönderilmiyor, ikisi de kendi kipine dönüyor");
        var other = new SahteKlavye { Air = true, LightHandle = 1 };
        Check(Try(other, "isik") == 1 && Home(other) && Try(other, "ara") == 0 && other.At("W") == new Rgb(0, 0, 255) && Home(other), "Alıcı: ışık başka bir kanal numarasındaysa arama onu buluyor");

        // okunamadan yazılmaz, sonunda eskisi geri gelir
        byte[] mine = Enumerable.Range(0, 130).Select(i => (byte)(i * 7)).ToArray();
        var saved = new SahteKlavye { Air = true, NoLight = true, Preset = mine };
        Check(Try(saved, "oku") == 0 && Try(saved, "isik") == 1 && Try(saved, "ara") == 1 && saved.Commands.All(b => b[1] != 0x0D || b[3] != 0x60), "Alıcı: öteki denemeler klavyenin saklanan ışığına dokunmuyor");
        Check(Try(saved, "hazir") == 0 && Home(saved) && saved.PresetWrites.Count == 4 && saved.PresetWrites[0] is [0x7E, 0x20, 1, 0, 0, 0, 1, 255, 0, 0, 255, ..] and { Length: 93 } &&
              saved.PresetWrites[2][8] == 255 && saved.Preset!.SequenceEqual(mine), "Alıcı: hazır ışık denemesi kırmızı, yeşil, mavi yazıyor, sonunda eskisini geri yazıyor");
        var locked = new SahteKlavye { Air = true, NoLight = true, Preset = Array.Empty<byte>() };
        Check(Try(locked, "hazir") == 1 && Home(locked) && locked.PresetWrites.Count == 0, "Alıcı: şu anki ışık okunamazsa hiçbir şey yazılmıyor");
        var lost = new SahteKlavye { Air = true, NoLight = true, Preset = mine };
        int tries = 0;
        lost.Before = b =>
        {
            if (lost.PresetWrites.Count == 2 && !lost.Asleep && tries == 0) lost.Asleep = true; // yeşilden sonra bağlantı koptu
            else if (lost.Asleep && b[0] == 0x09 && ++tries == 8) lost.Asleep = false;
        };
        Check(Try(lost, "hazir") is 0 or 1 && tries >= 8 && lost.Preset!.SequenceEqual(mine) && Home(lost), "Alıcı: bağlantı yarıda kopsa da eski ışık geri yazılıyor");

        var nap = new SahteKlavye { Air = true };
        int asked = 0;
        nap.Before = b =>
        {
            if (b[1] == 0x06) nap.Asleep = true; // ilk renkte uyudu
            else if (nap.Asleep && b[0] == 0x09 && b[1] == 0x01 && ++asked == 3) nap.Asleep = false;
        };
        Check(Try(nap, "isik") == 1 && asked == 3 && Home(nap), "Alıcı: klavye yarıda uyursa kendi kipine dönene kadar yeniden deneniyor");

        var off = new SahteKlavye { Air = true, Asleep = true };
        Check(Try(off, "isik") == 1 && Home(off) && off.Commands.All(b => b[1] is 0x02 or 0x12), "Alıcı: klavye kapalıysa hiçbir kip değiştirilmiyor");
        off.ReceiverMode = CorsairLink.SoftwareMode;
        Check(Try(off, "birak") == 0 && Home(off), "Alıcı: klavye kapalıyken de alıcı kendi kipine döndürülebiliyor");
    }

    static void Kimlik(Action<bool, string> Check)
    {
        RgbDevice iso = K65.Describe(Path, iso: true), ansi = K65.Describe(Path, iso: false);
        Check(iso.Key == "Corsair K65 Plus Wireless|USB 1B1C:2B11:MI01" && iso.Key == K65.Key && iso.ColorCount == 82 && ansi.ColorCount == 81 && iso.Zones is [{ IsResizable: false }],
            "Klavye: kimliği porttan bağımsız, 82 tuş (Amerikan düzeninde 81)");
        bool addressed = new[] { iso, ansi }.All(d => d.LedNames.Select(CorsairKeyboardModel.AddressOf) is var a && a.All(x => x is > 0 and < CorsairKeyboardModel.Addresses) && a.Distinct().Count() == d.ColorCount);
        Check(addressed, "Klavye: her tuşun ayrı bir LED numarası var");

        var ids = Enumerable.Range(1, 130).GroupBy(i => KeyNames.IcueName((uint)i)).ToDictionary(g => g.Key, g => (uint)g.First());
        var icue = iso.LedNames.Select(n => new IcueSdk.LedPosition { Id = n == "Key: Fn" ? 0x20001u : ids[n] }).OrderBy(p => (p.Id * 37 + 11) % 97).ToArray();
        var names = IcueBackend.InOrder(icue, DeviceType.Keyboard).Select(p => KeyNames.IcueName(p.Id)).ToArray();
        Check(names[..^1].SequenceEqual(iso.LedNames[..^1]) && names[^1] == "" && iso.LedNames[^1] == "Key: Fn", "Klavye: LED sırası iCUE'dakiyle aynı, kaynak değişince boyanmış tuşlar kaymıyor");

        RgbDevice Icue(string id, string name, DeviceType type) => new() { Backend = DeviceBackend.Icue, BackendId = id, Name = name, Vendor = "Corsair", Type = type };
        RgbDevice wireless = Icue("a", "Corsair K65 PLUS WIRELESS", DeviceType.Keyboard), other = Icue("b", "Corsair K65 RGB", DeviceType.Keyboard), second = Icue("c", "Corsair K65 PLUS WIRELESS", DeviceType.Keyboard);
        var changed = DeviceManager.ShareKeys(Array.Empty<(RgbDevice, RgbDevice)>(), new[] { wireless, other, second });
        Check(changed is [var one] && one == wireless && wireless.Key == K65.Key && other.Key == "icue|b" && second.Key == "icue|c", "Klavye: kablosuzken iCUE'dan gelince de aynı kimlikte; başka model ve ikinci klavye karışmıyor");
        Check(DeviceManager.ShareKeys(new[] { (iso, wireless) }, new[] { wireless }).Count == 0, "Klavye: ortak kimlik bir kez veriliyor");

        var kb = new SahteKlavye();
        bool Ask() { using var link = new CorsairLink(kb.Open()); return K65.IsIso(link); }
        bool first = Ask();
        kb.Layout = CorsairLink.AnsiLayout;
        bool second2 = Ask();
        kb.Layout = 0;
        Check(first && !second2 && Ask() == KeyboardPlan.WindowsLayoutIsIso() && kb.Commands.All(b => b[1] == 0x02), "Klavye: tuş düzeni klavyeden okunuyor, söylemezse Windows'a bakılıyor; hiçbir şey yazılmıyor");
    }

    static void Isik(Action<bool, string> Check)
    {
        var kb = new SahteKlavye();
        string[] keys = CorsairKeyboardModel.Keys(iso: true);
        using var drv = kb.Driver(keys, checkMs: 0);
        drv.Begin();
        Check(kb is { Mode: CorsairLink.SoftwareMode, LightOpen: true, Events: not null }, "Klavye: yazılım kipine alınıyor, ışık kanalı ve ses düğmesi açılıyor");
        kb.Clear();
        var frame = keys.Select((_, i) => new Rgb((byte)(i + 1), (byte)(200 - i), (byte)(i * 3))).ToArray();
        drv.Send(frame, full: true);
        var sent = kb.Commands.Where(b => b[1] is 0x06 or 0x07).ToList();
        Check(sent.Count == 7 && sent[0][1] == 0x06 && sent.Skip(1).All(b => b[1] == 0x07) && sent.All(b => b.Length == 64), "Klavye: kare 7 pakette gidiyor");
        Check(keys.Select((k, i) => kb.At(k) == frame[i]).All(x => x) && kb.At("") == kb.At("Space") && kb.RestDark(keys), "Klavye: her tuş kendi rengini alıyor, karşılığı olmayan numaralar karanlık");

        kb.Mode = CorsairLink.HardwareMode;
        kb.LightOpen = false;
        frame[0] = new Rgb(1, 2, 3);
        drv.Send(frame, full: false);
        bool whileMoving = kb is { Mode: CorsairLink.SoftwareMode, LightOpen: true } && kb.At(keys[0]) == frame[0];
        kb.Mode = CorsairLink.HardwareMode;
        kb.LightOpen = false;
        drv.KeepAlive(frame);
        Check(whileMoving && kb is { Mode: CorsairLink.SoftwareMode, LightOpen: true }, "Klavye: kendi ışığına dönmüşse geri alınıyor");
        kb.Clear();
        drv.KeepAlive(frame);
        Check(kb.Commands.All(b => b[1] is 0x12 or 0x02), "Klavye: renk değişmiyorken yalnızca uyanık tutuluyor");
        drv.Send(frame[..40], full: true);
        Check(kb.Commands.All(b => b[1] is 0x12 or 0x02), "Klavye: uzunluğu uymayan kare gönderilmiyor");

        // önceki programdan açık kalmış kanal
        var left = new SahteKlavye { LightOpen = true, Mode = CorsairLink.SoftwareMode };
        using (var again = left.Driver()) { again.Begin(); again.Send(frame, full: true); }
        Check(left.At(keys[5]) == frame[5] && left is { Mode: CorsairLink.HardwareMode, LightOpen: false }, "Klavye: açık kalmış ışık kanalı sorun çıkarmıyor");
        drv.Dispose();
        Check(kb.OnlySafe && left.OnlySafe && kb.Commands.Count > 0, "Klavye: ayar ya da hafıza yazan hiçbir komut gönderilmiyor");
    }

    static bool Throws(Action a) { try { a(); return false; } catch (IOException) { return true; } }

    static void Hatalar(Action<bool, string> Check)
    {
        var frame = Bekle.Solid(82, 9, 9, 9);
        var reject = new SahteKlavye { RejectMode = true };
        using (var d = reject.Driver()) Check(Throws(d.Begin), "Klavye: kipi reddederse hata bildiriliyor");

        var deaf = new SahteKlavye { NoEvents = true };
        using (var d = deaf.Driver())
            Check(Throws(d.Begin) && deaf.Mode == CorsairLink.HardwareMode && deaf.Commands.Count == 0, "Klavye: ses düğmesi dinlenemiyorsa ışığa hiç dokunulmuyor");

        var lost = new SahteKlavye();
        using (var d = lost.Driver())
        {
            d.Begin();
            d.Send(frame, full: true);
            lost.Events!.Dispose();
            Check(Bekle.Until(() => Throws(() => d.KeepAlive(frame)), 1000), "Klavye: ses düğmesinin kanalı kopunca fark ediliyor");
        }

        var silent = new SahteKlavye();
        var drv = silent.Driver();
        drv.Begin();
        silent.Silent = true;
        bool threw = Throws(() => drv.Send(frame, full: true));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        drv.Dispose();
        Check(threw && sw.ElapsedMilliseconds < 900 && silent.Commands[^1] is [0x08, 0x01, 0x03, 0, 1, ..], $"Klavye: cevap vermezse hata veriliyor, yine de kendi kipine dönmesi isteniyor ({sw.ElapsedMilliseconds} ms)");
        silent.Silent = false;
        Check(silent.OpenPorts == 0 && silent.Events!.Closed && silent.Media!.Closed, "Klavye: hatadan sonra bütün kanallar kapanıyor");
    }

    // hangi yoldan bırakılırsa bırakılsın kendi kipine dönmeli, yoksa ses düğmesi çalışmaz
    static void Birakma(Action<bool, string> Check)
    {
        (SahteKlavye, NativeWorker) Drive()
        {
            var kb = new SahteKlavye();
            var w = new NativeWorker("klavye", () => kb.Driver(), _ => { });
            w.Drive(30);
            w.Submit(Bekle.Solid(82, 10, 20, 30));
            Bekle.Until(() => kb.At("A").R == 10, 2000);
            return (kb, w);
        }
        static bool Released(SahteKlavye kb) => kb is { Mode: CorsairLink.HardwareMode, LightOpen: false, OpenPorts: 0 } && kb.Events!.Closed && kb.OnlySafe;

        bool ok = true;
        foreach (var exit in Enum.GetValues<ExitBehavior>())
        {
            var (kb, w) = Drive();
            bool driven = kb is { Mode: CorsairLink.SoftwareMode } && kb.At("A") == new Rgb(10, 20, 30);
            w.Stop(exit);
            ok &= driven && w.Join(2000) && Released(kb);
        }
        Check(ok, "Klavye: çıkış ayarı ne olursa olsun klavye kendi kipine dönüyor");

        ok = true;
        foreach (bool restore in new[] { false, true })
        {
            var (kb, w) = Drive();
            w.Idle(restore);
            ok &= Bekle.Until(() => Released(kb), 2000);
            w.Stop(ExitBehavior.Keep);
        }
        Check(ok, "Klavye: kapatılınca ya da iCUE açılınca klavye bırakılıyor");

        var (torn, worker) = Drive();
        var firstEvents = torn.Events;
        torn.Broken = true; // kablo çıktı
        worker.Submit(Bekle.Solid(82, 40, 0, 0));
        bool closed = Bekle.Until(() => torn.OpenPorts == 0 && firstEvents!.Closed, 2000);
        torn.Mode = CorsairLink.HardwareMode;
        torn.LightOpen = false;
        torn.Broken = false; // geri takıldı
        bool back = Bekle.Until(() => torn.At("A").R == 40, 4000);
        torn.Events!.Push(Dial(1));
        Check(closed && back && Bekle.Until(() => torn.Actions.Contains(MediaAction.VolumeUp), 1000), "Klavye: kablo çıkıp takılınca ışık ve ses düğmesi kendiliğinden geri geliyor");
        worker.Stop(ExitBehavior.Keep);
        Check(worker.Join(2000) && Released(torn), "Klavye: toparlandıktan sonra da düzgün bırakılıyor");
    }

    static void Dugme(Action<bool, string> Check)
    {
        SahteOlay events = new(), media = new();
        var done = new ConcurrentQueue<MediaAction>();
        const int moment = 150;
        using var listener = new CorsairKeyboardEvents(events, media, done.Enqueue, sameMomentMs: moment);
        bool Did(params MediaAction[] expected)
        {
            bool ok = Bekle.Until(() => done.Count >= expected.Length, 4000);
            Thread.Sleep(20); // fazladan iş yapılıyor mu
            ok &= done.SequenceEqual(expected);
            done.Clear();
            return ok;
        }
        MediaAction up = MediaAction.VolumeUp, down = MediaAction.VolumeDown;

        media.Push(new byte[] { 0xE9, 0 });
        Thread.Sleep(10);
        events.Push(Dial(1));
        Thread.Sleep(2 * moment);
        bool before = Did();
        events.Push(Dial(1));
        Thread.Sleep(10);
        media.Push(new byte[] { 0xE9, 0 });
        media.Push(new byte[2]);
        Thread.Sleep(2 * moment);
        Check(before && Did(), "Klavye düğmesi: klavye sesi kendisi değiştiriyorsa Raytopus ikinci kez değiştirmiyor");

        // gerçek K65: Fn + F8'i kendisi de gönderiyor, düğmenin çevrilmesini göndermiyor
        void PlayPause(bool byKeyboard)
        {
            events.Push(Keys(122, 65));
            if (byKeyboard) media.Push(new byte[] { 0xCD, 0 });
            events.Push(Keys(122));
            if (byKeyboard) media.Push(new byte[2]);
        }
        PlayPause(byKeyboard: true);
        Thread.Sleep(2 * moment);
        bool own = Did();
        events.Push(Dial(-1));
        events.Push(Keys(122, 69));
        bool rest = Did(down, up);
        PlayPause(byKeyboard: true);
        Thread.Sleep(2 * moment);
        Check(own && rest && Did(), "Klavye düğmesi: birini klavye, ötekini Raytopus yapıyorsa hiçbiri iki kez olmuyor");
        PlayPause(byKeyboard: false);
        Check(Did(MediaAction.PlayPause), "Klavye düğmesi: klavye göndermeyi bırakırsa Raytopus üstleniyor");
        media.Push(new byte[] { 0xCD, 0 }); // aynı basışın geciken raporu
        Thread.Sleep(2 * moment);
        PlayPause(byKeyboard: true);
        Thread.Sleep(2 * moment);
        Check(Did(), "Klavye düğmesi: klavyenin raporu bir kez gecikse bile sonraki basış iki kez olmuyor");
        media.Push(new byte[] { 0x6F, 0 }); // ekran parlaklığı
        events.Push(Keys(137));
        events.Push(Keys());
        Check(Did(MediaAction.Mute), "Klavye düğmesi: ekran parlaklığı tuşu ses düğmesiyle karışmıyor");

        events.Push(Dial(1));
        bool turned = Did(up);
        events.Push(Dial(-1));
        events.Push(Dial(3));
        Check(turned && Did(down, up, up, up), "Klavye düğmesi: çevirince ses açılıp kısılıyor, hızlı çevirince birden fazla adım");
        events.Push(Keys(137));
        events.Push(Keys(137, 4)); // düğme basılıyken başka bir tuş
        events.Push(Keys());
        events.Push(Keys(137));
        events.Push(Keys());
        Check(Did(MediaAction.Mute, MediaAction.Mute), "Klavye düğmesi: basınca ses kapanıyor, basılı tutunca tekrarlanmıyor");

        for (int f = 64; f <= 69; f++) { events.Push(Keys(122, f)); events.Push(Keys(122)); }
        Check(Did(MediaAction.PreviousTrack, MediaAction.PlayPause, MediaAction.NextTrack, MediaAction.Mute, down, up), "Klavye düğmesi: Fn + F7…F12 medya kısayolları çalışıyor");
        for (int c = 0; c < 160; c++) if (c is not (122 or 137)) events.Push(Keys(c)); // Fn'siz bütün tuşlar
        events.Push(Keys());
        events.Push(new byte[64]);
        events.Push(new byte[4]);
        Check(Did(), "Klavye düğmesi: öteki tuşlar hiçbir şey yapmıyor");
        Check(listener.Failure == null, "Klavye düğmesi: beklenmeyen raporlar dinleyiciyi bozmuyor");
        events.Dispose();
        Check(Bekle.Until(() => listener.Failure != null, 1000), "Klavye düğmesi: kanal kapanınca sürücüye bildiriliyor");

        Check(Enum.GetValues<MediaAction>().Select(MediaControl.Command).SequenceEqual(new[] { 10, 9, 8, 14, 11, 12 }), "Medya komutları: Windows'un komut numaraları doğru");
    }
}