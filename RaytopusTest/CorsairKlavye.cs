using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Maps;
using RaytopusStudio.Core.Native;

// k65 oku | isik | dinle | birak | ara | ses, k65 alici ...; Raytopus kapalı olmalı
// hazir ve hazir-yaz klavyenin hafızasına yazabilir
static class CorsairKlavye
{
    public static int Run(string[] args)
    {
        string what = args.Length > 1 ? args[1] : "oku";
        if (what == "ses") return Volume();
        bool air = what == "alici";
        if (air) what = args.Length > 2 ? args[2] : "oku";
        var rest = args.Skip(air ? 3 : 2).ToArray();
        if (what is not ("oku" or "isik" or "ara" or "dinle" or "birak") && !(air && what is "hazir" or "hazir-yaz"))
        {
            Console.WriteLine("kip: oku | isik | ara | dinle [sn] | birak | ses | alici <oku | isik | ara | dinle [sn] | birak | hazir>");
            return 1;
        }
        var paths = CorsairKeyboardModel.All.SelectMany(m => HidDevice.FindPaths(CorsairKeyboardModel.Vid, air ? m.ReceiverPid : m.Pid)).ToList();
        var command = paths.FirstOrDefault(p => CorsairKeyboardModel.IsCommandChannel(HidDevice.Describe(p)));
        var events = paths.FirstOrDefault(p => CorsairKeyboardModel.IsEventChannel(HidDevice.Describe(p)));
        if (command == null) { Console.WriteLine(air ? "Kablosuz alıcı takılı değil" : "Klavye kabloyla bağlı değil"); return 1; }
        IReportPort port = HidDevice.OpenPath(command) ?? throw new IOException("Klavyenin komut kanalı açılamadı");
        if (air) port = new Kayit(port);
        using (port)
            return what == "hazir-yaz" ? Do(what, port, air, content: Convert.FromHexString(rest[0]))
                : Do(what, port, air, events, rest.Length > 0 ? int.Parse(rest[0]) : 30, rest.Length > 1 ? rest[1] : null);
    }

    // air: alıcı üzerinden; pace: beklemelerin çarpanı
    internal static int Do(string what, IReportPort port, bool air, string? events = null, int seconds = 30, string? until = null, double pace = 1, byte[]? content = null)
    {
        port.Drain();
        var link = new CorsairLink(port, air ? 1 : 0);
        var receiver = air ? new CorsairLink(port) : null;
        if (receiver != null)
        {
            Console.WriteLine("alıcı:");
            Show(receiver, isReceiver: true);
            if (!Awake(link, pace)) return what == "birak" && Back("alıcı", () => receiver.SetMode(CorsairLink.HardwareMode), pace) ? 0 : 1;
            Console.WriteLine("klavye:");
        }
        switch (what)
        {
            case "oku": Show(link); return 0;
            case "birak": return GiveBack(link, receiver, pace) ? 0 : 1;
            case "ara": return Search(link, receiver, port, pace);
            case "hazir" or "hazir-yaz": return Preset(link, receiver!, port, content, pace);
            default: return Light(link, receiver, port, events, what == "dinle" ? seconds : null, until, pace);
        }
    }

    // uyuyan klavye bir tuşa basılınca uyanır
    static bool Awake(CorsairLink link, double pace)
    {
        for (int i = 0; i < 40; i++)
        {
            try
            {
                if (link.Ping())
                {
                    if (i > 0) Thread.Sleep((int)(5000 * pace)); // yeni uyanan klavye hemen komut almayabiliyor
                    return true;
                }
            }
            catch (IOException) { /* alıcı cevabı bekletiyor */ }
            if (i == 0) Console.WriteLine("klavye cevap vermiyor, uyuyor olabilir: bir tuşa bas (20 sn beklenecek)");
            Thread.Sleep((int)(500 * pace));
        }
        Console.WriteLine("klavye alıcıya bağlı değil");
        return false;
    }

    static bool GiveBack(CorsairLink link, CorsairLink? receiver, double pace)
    {
        bool ok = Back("klavye", link.Release, pace);
        return (receiver == null || Back("alıcı", () => receiver.SetMode(CorsairLink.HardwareMode), pace)) && ok;
    }

    // kablosuzda cevap kaybolabiliyor
    static bool Back(string who, Action release, double pace)
    {
        for (int i = 0; i < 6; i++)
        {
            try { release(); Console.WriteLine($"{who}: kendi kipinde"); return true; }
            catch (IOException ex) { Console.WriteLine($"{who}: kendi kipine dönemedi ({ex.Message})"); }
            Thread.Sleep((int)(500 * pace));
        }
        Console.WriteLine($"{who} kendi kipine DÖNMEDİ: klavyenin arkasındaki anahtarı kapatıp aç");
        return false;
    }

    static byte[] Ask(IReportPort port, byte address, params byte[] command)
    {
        port.Write([address, .. command], CorsairLink.Size);
        for (int i = 0; i < 5; i++)
            if (port.Read(CorsairLink.Size, 500) is { Length: > 8 } r && r[1] == command[0]) return r;
        throw new IOException($"klavye cevap vermedi (komut {command[0]:X2})");
    }

    // 6D60: 0-1 efekt (207E düz renk), 2 tür, 3 hız, 6 renk sayısı, 7'den sonra FF, B, G, R
    // klavye bunu saklayabilir: önce eskisi okunur, okunamazsa yazılmaz
    static int Preset(CorsairLink link, CorsairLink receiver, IReportPort port, byte[]? content, double pace)
    {
        const byte handle = 1;
        byte[] Ask(params byte[] command) => CorsairKlavye.Ask(port, 0x09, command);
        bool Open(string when)
        {
            byte status = Ask(0x0D, handle, 0x60, 0x6D)[2];
            if (status != 0)
            {
                Ask(0x05, 0x01, handle);
                status = Ask(0x0D, handle, 0x60, 0x6D)[2];
            }
            if (status != 0) Console.WriteLine($"{when}: hazır ışık açılmadı (kod {status:X2})");
            else Thread.Sleep((int)(500 * pace));
            return status == 0;
        }
        byte[]? Read(string when)
        {
            if (!Open(when)) return null;
            try
            {
                var info = Ask(0x09, handle, 0);
                int size = info[2] == 0 ? BitConverter.ToInt32(info, 5) : -1;
                if (size is < 1 or > 4096) { Console.WriteLine($"{when}: boyu okunamadı ({Convert.ToHexString(info.AsSpan(0, 12))})"); return null; }
                var data = new List<byte>();
                while (data.Count < size)
                {
                    var r = Ask(0x08, handle);
                    if (r[2] != 0) { Console.WriteLine($"{when}: okuma {data.Count}. baytta durdu (kod {r[2]:X2})"); return null; }
                    data.AddRange(r.AsSpan(3, Math.Min(size - data.Count, CorsairLink.Size - 3)));
                }
                return data.ToArray();
            }
            finally { Ask(0x05, 0x01, handle); }
        }
        bool Write(string when, string what, byte[] data)
        {
            if (!Open(when)) return false;
            byte status;
            try
            {
                int n = Math.Min(data.Length, CorsairLink.Size - 7);
                status = Ask([0x06, handle, (byte)data.Length, (byte)(data.Length >> 8), 0, 0, .. data[..n]])[2];
                for (int at = n; at < data.Length && status == 0; at += n)
                {
                    n = Math.Min(data.Length - at, CorsairLink.Size - 3);
                    status = Ask([0x07, handle, .. data[at..(at + n)]])[2];
                }
            }
            finally { Ask(0x05, 0x01, handle); }
            Console.WriteLine($"{when}: {what} {(status == 0 ? "yazıldı" : $"reddedildi (kod {status:X2})")}");
            return status == 0;
        }
        void Ours() { receiver.SetMode(CorsairLink.SoftwareMode); link.SetMode(CorsairLink.SoftwareMode); }
        static byte[] Solid(Rgb c)
        {
            var d = new byte[93];
            (d[0], d[1], d[2], d[6], d[7], d[8], d[9], d[10]) = (0x7E, 0x20, 0x01, 0x01, 0xFF, c.B, c.G, c.R);
            return d;
        }

        byte[]? before = null;
        bool changed = false, home, written = false, restored = false;
        try
        {
            if (content != null)
            {
                Ours();
                written = Write("yazılım kipinde", "verilen ışık", content);
            }
            else
            {
                before = Read("kendi kipinde");
                if (before == null) { Ours(); before = Read("yazılım kipinde"); }
                if (before == null) Console.WriteLine("şu anki ışık okunamadı: hiçbir şey yazılmıyor");
                else
                {
                    Console.WriteLine($"şu anki ışık ({before.Length} bayt): {Convert.ToHexString(before)}");
                    Ours();
                    changed = true;
                    written = Write("yazılım kipinde", "kırmızı", Solid(new Rgb(255, 0, 0)));
                    Thread.Sleep((int)(3000 * pace));
                    written &= Write("yazılım kipinde", "yeşil", Solid(new Rgb(0, 255, 0)));
                    Thread.Sleep((int)(3000 * pace));
                    GiveBack(link, receiver, pace);
                    Console.WriteLine("klavye kendi kipinde: yeşil kalmalı (4 sn)");
                    Thread.Sleep((int)(4000 * pace));
                    Write("kendi kipinde", "mavi", Solid(new Rgb(0, 0, 255)));
                    Thread.Sleep((int)(3000 * pace));
                }
            }
        }
        catch (Exception ex) { Console.WriteLine("HATA: " + ex.Message); }
        finally
        {
            for (int i = 0; i < 10 && changed && !restored; i++)
            {
                if (i > 0) Thread.Sleep((int)(1000 * pace));
                try
                {
                    Ours();
                    restored = Write("yazılım kipinde", "eski ışık", before!) && Read("yazılım kipinde") is { } after && after.AsSpan().SequenceEqual(before);
                }
                catch (IOException ex) { Console.WriteLine($"eski ışık geri yazılamadı ({ex.Message})"); }
            }
            home = GiveBack(link, receiver, pace);
        }
        if (changed) Console.WriteLine(restored ? "eski ışık geri yazıldı, okununca aynı" : "ESKİ IŞIK GERİ GELMEDİ: hazir-yaz ile yukarıdaki baytları yaz");
        return written && home && restored == changed ? 0 : 1;
    }

    // 22: LED başına R, G, B; eski 01: önce bütün R'ler
    static int Search(CorsairLink link, CorsairLink? receiver, IReportPort port, double pace)
    {
        byte address = (byte)(receiver == null ? 0x08 : 0x09);
        byte[] Ask(params byte[] command) => CorsairKlavye.Ask(port, address, command);
        byte Fill(byte handle, byte source, Rgb c, int size)
        {
            int leds = source == 0x22 ? CorsairKeyboardModel.Addresses : Math.Max(1, size / 3);
            var data = new byte[source == 0x22 ? 2 + leds * 3 : leds * 3];
            if (source == 0x22) data[0] = 0x12;
            for (int i = 0; i < leds; i++)
                if (source == 0x22) (data[2 + i * 3], data[3 + i * 3], data[4 + i * 3]) = (c.R, c.G, c.B);
                else (data[i], data[leds + i], data[2 * leds + i]) = (c.R, c.G, c.B);
            int n = Math.Min(data.Length, CorsairLink.Size - 7);
            byte status = Ask([0x06, handle, (byte)data.Length, (byte)(data.Length >> 8), 0, 0, .. data[..n]])[2];
            for (int at = n; at < data.Length && status == 0; at += n)
            {
                n = Math.Min(data.Length - at, CorsairLink.Size - 3);
                status = Ask([0x07, handle, .. data[at..(at + n)]])[2];
            }
            return status;
        }
        bool Try(string when)
        {
            foreach (byte source in new byte[] { 0x22, 0x01 })
                foreach (byte handle in new byte[] { 0, 1, 2 })
                {
                    byte status = Ask(0x0D, handle, source, 0)[2];
                    Console.WriteLine($"{when} · kaynak {source:X2}, kanal {handle}: {(status == 0 ? "AÇILDI" : $"kod {status:X2}")}");
                    if (status != 0) continue;
                    var info = Ask(0x09, handle, 0);
                    int size = info[2] == 0 ? BitConverter.ToInt32(info, 5) : 0;
                    Console.WriteLine($"  kanalın boyu: {(info[2] == 0 ? size : $"söylemiyor (kod {info[2]:X2})")}");
                    foreach (var (name, c) in new[] { ("kırmızı", new Rgb(255, 0, 0)), ("yeşil", new Rgb(0, 255, 0)), ("mavi", new Rgb(0, 0, 255)) })
                    {
                        byte result = Fill(handle, source, c, size is > 0 and < 2000 ? size : CorsairKeyboardModel.Addresses * 3);
                        Console.WriteLine($"  {name}: {(result == 0 ? "kabul edildi" : $"reddedildi (kod {result:X2})")}");
                        Thread.Sleep((int)(1500 * pace));
                    }
                    Ask(0x05, 0x01, handle);
                    return true;
                }
            return false;
        }

        bool found = false, home;
        try
        {
            receiver?.SetMode(CorsairLink.SoftwareMode);
            link.SetMode(CorsairLink.SoftwareMode);
            foreach (int wait in new[] { 0, 300, 1000, 3000 })
            {
                Thread.Sleep((int)(wait * pace));
                if (found = Try($"kip {link.ReadMode()}, +{wait} ms")) break;
            }
            if (!found && receiver != null)
            {
                receiver.SetMode(CorsairLink.HardwareMode);
                found = Try("alıcı kendi kipinde");
            }
        }
        catch (Exception ex) { Console.WriteLine("HATA: " + ex.Message); }
        finally { home = GiveBack(link, receiver, pace); }
        Console.WriteLine(found ? "sonuç: klavye bu yoldan renk alıyor" : "sonuç: klavye denenen hiçbir yolu kabul etmedi");
        return found && home ? 0 : 1;
    }

    // tuş vuruşları bu kanaldan geçmiyor
    sealed class Kayit(IReportPort inner) : IReportPort
    {
        int _left = 80;
        void Log(string way, ReadOnlySpan<byte> b)
        {
            if (b.Length > 1 && b[1] == 0x07 || _left <= 0) return;
            Console.WriteLine(--_left > 0 ? $"    {way} {Convert.ToHexString(b[..Math.Min(12, b.Length)])}" : "    (gerisi yazılmıyor)");
        }
        public void Write(ReadOnlySpan<byte> data, int reportLength) { Log(">", data); inner.Write(data, reportLength); }
        public byte[]? Read(int reportLength, int timeoutMs)
        {
            var r = inner.Read(reportLength, timeoutMs);
            if (r != null) Log("<", r);
            return r;
        }
        public void Drain(int max = 64) => inner.Drain(max);
        public void Dispose() => inner.Dispose();
    }

    static int Volume()
    {
        var iid = typeof(IAudioEndpointVolume).GUID;
        if (((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(0, 1, out var dev) != 0 || dev.Activate(ref iid, 23, IntPtr.Zero, out var o) != 0)
        {
            Console.WriteLine("ses çıkışı bulunamadı");
            return 1;
        }
        var volume = (IAudioEndpointVolume)o;
        volume.GetMasterVolumeLevelScalar(out float start);
        volume.GetMute(out bool muted);
        float Now() { volume.GetMasterVolumeLevelScalar(out float v); return v; }
        bool Step(RaytopusStudio.Core.Input.MediaAction action, Func<float, bool> done)
        {
            var sw = Stopwatch.StartNew();
            bool sent = RaytopusStudio.Core.Input.MediaControl.Do(action), ok = sent && Bekle.Until(() => done(Now()), 1500);
            Console.WriteLine($"{action}: {(sent ? "gönderildi" : "GÖNDERİLEMEDİ")} · ses %{Now() * 100:0} · {(ok ? $"değişti ({sw.ElapsedMilliseconds} ms)" : "DEĞİŞMEDİ")}");
            return ok;
        }
        Console.WriteLine($"önce: %{start * 100:0}{(muted ? " (sessiz)" : "")}");
        bool both;
        try
        {
            // önce kısılır, ses yükselmesin
            float low = start;
            bool down = start < .001f || Step(RaytopusStudio.Core.Input.MediaAction.VolumeDown, v => v < start - .001f);
            low = Now();
            both = Step(RaytopusStudio.Core.Input.MediaAction.VolumeUp, v => v > low + .001f) && down;
        }
        finally
        {
            var none = Guid.Empty;
            volume.SetMasterVolumeLevelScalar(start, ref none);
            volume.SetMute(muted, ref none);
        }
        volume.GetMute(out bool after);
        Console.WriteLine($"sonra: %{Now() * 100:0}{(after ? " (sessiz)" : "")}");
        return both ? 0 : 1;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator;
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice { [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out int count);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(int channel, float db, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(int channel, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    static void Show(CorsairLink link, bool isReceiver = false)
    {
        foreach (var (name, id) in isReceiver ? new (string, byte)[]
        {
            ("kip (1 donanım, 2 yazılım)", CorsairLink.Mode), ("bellenim", CorsairLink.Firmware), ("bağlı cihazlar (2: klavye)", CorsairLink.Children),
        } : new (string, byte)[]
        {
            ("kip (1 donanım, 2 yazılım)", CorsairLink.Mode), ("parlaklık (0-1000)", CorsairLink.Brightness), ("bellenim", CorsairLink.Firmware),
            ("tuş düzeni", CorsairLink.KeyLayout), ("pil (binde)", CorsairLink.BatteryLevel), ("pil durumu", CorsairLink.BatteryState), ("yoklama hızı kodu", 0x01), ("ürün", 0x12),
        })
        {
            var v = link.Read(id);
            Console.WriteLine($"  {name}: {(v is { } n ? $"{n} (0x{n:X})" : $"tanımıyor (kod {link.LastStatus:X2})")}");
        }
    }

    static int Light(CorsairLink link, CorsairLink? receiver, IReportPort port, string? events, int? listen, string? until, double pace)
    {
        string[] keys = CorsairKeyboardModel.Keys(iso: true);
        var rgb = new byte[CorsairKeyboardModel.Addresses * 3];
        void Paint(Func<string, Rgb> color)
        {
            Array.Clear(rgb);
            foreach (var k in keys)
            {
                int a = CorsairKeyboardModel.AddressOf(k);
                var c = color(KeyboardPlan.Clean(k));
                (rgb[a * 3], rgb[a * 3 + 1], rgb[a * 3 + 2]) = (c.R, c.G, c.B);
            }
            link.WriteLight(rgb);
        }
        static Rgb Wasd(string k) => k is "W" or "A" or "S" or "D" ? new Rgb(255, 255, 255) : k.EndsWith(" Arrow") ? new Rgb(255, 90, 0) : new Rgb(0, 40, 120);

        var row = KeyboardPlan.Compact75(iso: true).ToDictionary(s => s.Names[0], s => (int)Math.Round(s.Y < .5 ? 0 : s.Y >= 5.2 ? 5 : s.Y - .2));
        Rgb Rows(string k) => k is "Escape" or "Enter" or "Space" or "Fn" ? new Rgb(255, 255, 255) : row[k] switch
        {
            0 => new Rgb(255, 0, 0), 1 => new Rgb(255, 70, 0), 2 => new Rgb(255, 200, 0), 3 => new Rgb(0, 220, 0), 4 => new Rgb(0, 60, 255), _ => new Rgb(170, 0, 255),
        };

        using var seen = events == null ? null : new Dinleyici(events);
        Console.WriteLine($"önce kip: {link.Read(CorsairLink.Mode) & 0xFF}");
        bool ok = false;
        try
        {
            var sw = Stopwatch.StartNew();
            receiver?.SetMode(CorsairLink.SoftwareMode);
            link.SetMode(CorsairLink.SoftwareMode);
            Console.WriteLine($"yazılım kipi: kabul edildi ({sw.Elapsed.TotalMilliseconds:0.0} ms)");
            sw.Restart();
            try { link.OpenLight(); }
            catch (IOException ex) when (receiver != null)
            {
                Console.WriteLine($"{ex.Message}\nbaşka bir yol kabul ediyor mu: k65 alici ara");
                return 1;
            }
            Console.WriteLine($"ışık kanalı: açıldı ({sw.Elapsed.TotalMilliseconds:0.0} ms)");
            seen?.Start();
            if (listen is { } seconds)
            {
                Paint(Rows);
                long end = Environment.TickCount64 + seconds * 1000L, ping = 0;
                while (Environment.TickCount64 < end && !(until != null && File.Exists(until)))
                {
                    Thread.Sleep(200);
                    if (++ping % 25 == 0) link.Ping();
                }
            }
            else
            {
                foreach (var (name, c) in new[] { ("kırmızı", new Rgb(255, 0, 0)), ("yeşil", new Rgb(0, 255, 0)), ("mavi", new Rgb(0, 0, 255)) })
                {
                    sw.Restart();
                    Paint(_ => c);
                    Console.WriteLine($"{name}: gönderildi ({sw.Elapsed.TotalMilliseconds:0.0} ms)");
                    Thread.Sleep((int)(1300 * pace));
                }
                Paint(Wasd);
                Console.WriteLine("WASD beyaz, ok tuşları turuncu, gerisi lacivert: gönderildi");
                Thread.Sleep((int)(2500 * pace));
                var ms = new List<double>();
                var all = Stopwatch.StartNew();
                for (int i = 0; i < 60 && all.ElapsedMilliseconds < 4000; i++) { sw.Restart(); byte v = (byte)(i * 4); Paint(_ => new Rgb(0, v, (byte)(255 - v))); ms.Add(sw.Elapsed.TotalMilliseconds); }
                ms.Sort();
                Console.WriteLine($"{ms.Count} kare art arda: ortanca {ms[ms.Count / 2]:0.0} ms, en uzun {ms[^1]:0.0} ms");
            }
            ok = true;
        }
        catch (Exception ex) { Console.WriteLine("HATA: " + ex.Message); }
        finally { ok &= GiveBack(link, receiver, pace); }
        seen?.Report();
        return ok ? 0 : 1;
    }

    // yazı tuşlarının hangisi olduğu yazılmaz, yalnızca sayılır
    sealed class Dinleyici : IDisposable
    {
        readonly HidDevice? _events;
        readonly Dictionary<string, int> _counts = new();
        volatile bool _stop;
        Thread? _reader, _windows;
        volatile IntPtr _hwnd;
        static volatile bool _fn; // Fn basılı mı
        static long _fnAt;

        public Dinleyici(string? path) => _events = path == null ? null : HidDevice.OpenPath(path);

        void Count(string what) { lock (_counts) _counts[what] = _counts.GetValueOrDefault(what) + 1; }

        public void Start()
        {
            if (_events == null) Console.WriteLine("olay kanalı açılamadı");
            else
            {
                _reader = new Thread(() =>
                {
                    while (!_stop)
                    {
                        byte[]? r;
                        try { r = _events.Read(64, 200); } catch (IOException) { return; }
                        if (r == null) continue;
                        if (r[1] == 0x02)
                        {
                            bool was = _fn;
                            _fn = (r[2 + 122 / 8] >> (122 % 8) & 1) != 0;
                            if (_fn || was) Interlocked.Exchange(ref _fnAt, Environment.TickCount64);
                            var special = Enumerable.Range(0, (r.Length - 2) * 8).Where(c => (r[2 + c / 8] >> (c % 8) & 1) != 0)
                                .Select(c => c switch
                                {
                                    >= 58 and <= 69 => $"F{c - 57}", 122 => "Fn", >= 113 => $"no {c}",
                                    _ => !_fn ? null : c is >= 70 and <= 82 ? $"no {c}" : "yazı tuşu",
                                }).OfType<string>().ToList();
                            Count("olay kanalı · " + (special.Count > 0 ? string.Join(" + ", special) : "öteki tuşlar / bırakma"));
                        }
                        else Count($"olay kanalı · tür {r[1]:X2} · {r[2]:X2} {r[3]:X2} {r[4]:X2} {r[5]:X2} {r[6]:X2}");
                    }
                }) { IsBackground = true };
                _reader.Start();
            }
            _windows = new Thread(Pump) { IsBackground = true };
            _windows.Start();
        }

        public void Report()
        {
            _stop = true;
            _reader?.Join(500);
            if (_hwnd != IntPtr.Zero) PostMessageW(_hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
            _windows?.Join(500);
            lock (_counts)
            {
                if (_counts.Count == 0) Console.WriteLine("bu sırada hiçbir tuş ya da düğme olayı olmadı");
                foreach (var (what, n) in _counts.OrderBy(c => c.Key)) Console.WriteLine($"  {what}: {n}");
            }
        }

        public void Dispose() { _stop = true; _events?.Dispose(); }

        // yalnızca hangi klavyeden geldiği okunur
        void Pump()
        {
            WndProc proc = OnMessage;
            var wc = new WNDCLASSEX { Size = Marshal.SizeOf<WNDCLASSEX>(), Proc = Marshal.GetFunctionPointerForDelegate(proc), Instance = GetModuleHandleW(null), ClassName = "RaytopusK65" };
            if (RegisterClassExW(ref wc) == 0) return;
            var h = CreateWindowExW(0, wc.ClassName, null, 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, wc.Instance, IntPtr.Zero);
            foreach (ushort page in new ushort[] { 1, 0x0C })
            {
                var dev = new RAWINPUTDEVICE { UsagePage = page, Usage = (ushort)(page == 1 ? 6 : 1), Flags = 0x100, Target = h };
                RegisterRawInputDevices(ref dev, 1, Marshal.SizeOf<RAWINPUTDEVICE>());
            }
            _hwnd = h;
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0) DispatchMessageW(ref msg);
            GC.KeepAlive(proc);
        }

        IntPtr OnMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
        {
            if (msg == 0x00FF)
            {
                var head = new RAWINPUTHEADER();
                int size = Marshal.SizeOf<RAWINPUTHEADER>();
                if (GetRawInputData(l, 0x10000005, ref head, ref size, size) > 0)
                {
                    int chars = 512;
                    var name = new char[chars];
                    int n = GetRawInputDeviceInfoW(head.Device, 0x20000007, name, ref chars);
                    string path = n > 0 ? new string(name, 0, n).ToUpperInvariant() : "";
                    string from = path.Contains("PID_2B11") ? "K65 (kablo)" : path.Contains("PID_2B07") ? "K65 (alıcı)" : path.Contains("PID_022A") ? "Cynosa" : "başka cihaz";
                    Count($"Windows'a ulaşan · {from} · {Detail(l, head.Type)}");
                }
            }
            if (msg == 0x0010) { PostQuitMessage(0); return IntPtr.Zero; }
            return DefWindowProcW(hwnd, msg, w, l);
        }

        static readonly Dictionary<int, string> Shortcuts = new()
        {
            [0x2C] = "Print Screen", [0x2D] = "Insert", [0x23] = "End", [0x24] = "Home", [0x91] = "Scroll Lock", [0x13] = "Pause", [0x5B] = "Windows",
            [0x21] = "Page Up", [0x22] = "Page Down", [0x2E] = "Delete", [0x5D] = "Menü",
        };

        // Windows'un ve klavyenin raporları ayrı yoldan geliyor
        static bool FnHeld()
        {
            if (!_fn) Thread.Sleep(15);
            return _fn || Environment.TickCount64 - Interlocked.Read(ref _fnAt) < 60;
        }

        static string Named(int vk) => Shortcuts.GetValueOrDefault(vk) ?? vk switch
        {
            >= 0x70 and <= 0x87 => $"F{vk - 0x6F}", >= 0xAD and <= 0xB7 => $"ortam tuşu {vk:X2}",
            >= 0x30 and <= 0x5A or >= 0x60 and <= 0x6F => "harf ya da rakam", >= 0xBA and <= 0xE2 => "noktalama tuşu", _ => $"tuş {vk:X2}",
        };

        // yazı tuşları yalnızca "tuş" diye
        static string Detail(IntPtr input, int type)
        {
            int header = Marshal.SizeOf<RAWINPUTHEADER>(), size = 256;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetRawInputData(input, 0x10000003, buf, ref size, header) <= 0) return "okunamadı";
                if (type != 1) // ses / ortam: rapor baytları
                {
                    int one = Marshal.ReadInt32(buf, header), n = Marshal.ReadInt32(buf, header + 4);
                    return "ses / ortam " + string.Join(" ", Enumerable.Range(0, Math.Min(one * n, 8)).Select(i => Marshal.ReadByte(buf, header + 8 + i).ToString("X2")));
                }
                int vk = (ushort)Marshal.ReadInt16(buf, header + 6);
                bool up = (Marshal.ReadInt16(buf, header + 2) & 1) != 0;
                if (FnHeld()) return $"Fn basılıyken {Named(vk)}{(up ? " bırakma" : "")}";
                return vk is >= 0x70 and <= 0x87 or >= 0xAD and <= 0xB7 ? Named(vk) + (up ? " bırakma" : "") : "tuş";
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSEX
        {
            public int Size; public uint Style; public IntPtr Proc; public int ClsExtra, WndExtra; public IntPtr Instance, Icon, Cursor, Background;
            [MarshalAs(UnmanagedType.LPWStr)] public string? MenuName; [MarshalAs(UnmanagedType.LPWStr)] public string ClassName; public IntPtr IconSm;
        }
        [StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }
        [StructLayout(LayoutKind.Sequential)] struct RAWINPUTHEADER { public int Type, Size; public IntPtr Device, WParam; }
        [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr Hwnd; public uint Message; public IntPtr W, L; public uint Time; public int X, Y; public uint Private; }
        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClassExW(ref WNDCLASSEX c);
        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindowExW(uint ex, string cls, string? name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32")] static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32")] static extern int GetMessageW(out MSG m, IntPtr h, uint min, uint max);
        [DllImport("user32")] static extern IntPtr DispatchMessageW(ref MSG m);
        [DllImport("user32")] static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32")] static extern void PostQuitMessage(int code);
        [DllImport("user32", SetLastError = true)] static extern bool RegisterRawInputDevices(ref RAWINPUTDEVICE d, int count, int size);
        [DllImport("user32", SetLastError = true)] static extern int GetRawInputData(IntPtr h, uint cmd, ref RAWINPUTHEADER data, ref int size, int header);
        [DllImport("user32", SetLastError = true)] static extern int GetRawInputData(IntPtr h, uint cmd, IntPtr data, ref int size, int header);
        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] static extern int GetRawInputDeviceInfoW(IntPtr device, uint cmd, [Out] char[] data, ref int size);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string? n);
    }
}
