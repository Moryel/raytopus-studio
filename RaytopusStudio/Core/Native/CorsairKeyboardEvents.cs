using System.IO;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Hid;
using RaytopusStudio.Core.Input;

namespace RaytopusStudio.Core.Native;

// ses düğmesi ve Fn + F7-F12; bütün tuşlar gelir ama yalnızca bunlara bakılır, basılan tuş saklanmaz
public sealed class CorsairKeyboardEvents : IDisposable
{
    const byte KeysReport = 0x02, DialReport = 0x05;
    const int F7 = 64, Fn = 122, DialPress = 137;

    enum Doer { Unknown, Keyboard, Raytopus }

    // klavye bazı işleri kendisi de yapıyor (K65'te Fn + F8), düğme başına ilk kullanımda öğrenilir
    sealed class Button(string name, MediaAction action)
    {
        public readonly string Name = name;
        public readonly MediaAction Action = action;
        public volatile Doer By;
        public long DoneAt = LongAgo;
    }

    const long LongAgo = -1_000_000;
    readonly Button _right = new("Volume knob right", MediaAction.VolumeUp), _left = new("Volume knob left", MediaAction.VolumeDown), _press = new("Volume knob press", MediaAction.Mute);
    readonly Button[] _fnRow =
    {
        new("Fn + F7", MediaAction.PreviousTrack), new("Fn + F8", MediaAction.PlayPause), new("Fn + F9", MediaAction.NextTrack),
        new("Fn + F10", MediaAction.Mute), new("Fn + F11", MediaAction.VolumeDown), new("Fn + F12", MediaAction.VolumeUp),
    };
    readonly IReportPort _events;
    readonly IReportPort? _media;
    readonly Action<MediaAction> _do;
    readonly int _sameMomentMs;
    readonly AutoResetEvent _mediaSeen = new(false);
    // klavyenin her komutu Windows'a gönderdiği son an
    readonly long[] _sentAt = Enumerable.Repeat(LongAgo, Enum.GetValues<MediaAction>().Length).ToArray();
    readonly List<Thread> _threads = new();
    int _held; // bit 0 ses düğmesi, sonrakiler F7-F12
    volatile bool _stop;
    volatile string? _failure;

    // sameMomentMs: medya kanalından bu süre içinde gelen rapor aynı basıştır
    public CorsairKeyboardEvents(IReportPort events, IReportPort? media, Action<MediaAction> action, int sameMomentMs = 40)
    {
        _sameMomentMs = sameMomentMs;
        _events = events;
        _media = media;
        _do = action;
        if (media != null) Run(ReadMedia);
        Run(ReadEvents);
        void Run(ThreadStart loop)
        {
            var t = new Thread(loop) { IsBackground = true, Name = "Keyboard buttons" };
            _threads.Add(t);
            t.Start();
        }
    }

    // kanal koptuysa nedeni, düğme artık çalışmıyordur
    public string? Failure => _failure;

    void ReadEvents()
    {
        while (!_stop)
        {
            try
            {
                if (_events.Read(CorsairLink.Size, 5000) is { Length: >= 22 } r) Handle(r);
            }
            catch (Exception ex) { _failure = ex.Message; return; }
        }
    }

    void ReadMedia()
    {
        while (!_stop)
        {
            try
            {
                // bırakma (0) ve Raytopus'un yapmadığı işler atlanır
                if (_media!.Read(2, 5000) is not { Length: 2 } r || ActionOf(r[0] | r[1] << 8) is not { } action) continue;
                long now = Environment.TickCount64;
                Volatile.Write(ref _sentAt[(int)action], now);
                _mediaSeen.Set();
                // rapor gecikti, iş iki kez oldu: düğme yeniden öğrenilir
                foreach (var b in _fnRow.Append(_right).Append(_left).Append(_press))
                    if (b.Action == action && b.By == Doer.Raytopus && now - Volatile.Read(ref b.DoneAt) < _sameMomentMs) b.By = Doer.Unknown;
            }
            catch (Exception) { return; }
        }
    }

    static MediaAction? ActionOf(int usage) => usage switch
    {
        0xE9 => MediaAction.VolumeUp, 0xEA => MediaAction.VolumeDown, 0xE2 => MediaAction.Mute,
        0xCD => MediaAction.PlayPause, 0xB5 => MediaAction.NextTrack, 0xB6 => MediaAction.PreviousTrack, _ => null,
    };

    void Handle(byte[] r)
    {
        if (r[1] == DialReport)
        {
            int turn = (sbyte)r[4]; // sağa artı, sola eksi
            if (turn != 0) Act(turn > 0 ? _right : _left, Math.Min(Math.Abs(turn), 10));
        }
        else if (r[1] == KeysReport)
        {
            bool Down(int key) => (r[2 + key / 8] >> (key % 8) & 1) != 0;
            int held = Down(DialPress) ? 1 : 0;
            if (Down(Fn))
                for (int i = 0; i < _fnRow.Length; i++)
                    if (Down(F7 + i)) held |= 2 << i;
            int pressed = held & ~_held;
            _held = held;
            if ((pressed & 1) != 0) Act(_press);
            for (int i = 0; i < _fnRow.Length; i++)
                if ((pressed & 2 << i) != 0) Act(_fnRow[i]);
        }
    }

    void Act(Button b, int times = 1)
    {
        if (b.By != Doer.Raytopus)
        {
            bool keyboard = SentByKeyboard(b.Action);
            b.By = keyboard ? Doer.Keyboard : Doer.Raytopus;
            Log.State("Keyboard · " + b.Name, keyboard ? "handled by the keyboard" : "handled by Raytopus");
            if (keyboard) return;
        }
        Volatile.Write(ref b.DoneAt, Environment.TickCount64);
        for (int i = 0; i < times; i++) _do(b.Action);
    }

    // raporu az önce gelmiş ya da birazdan gelecek olabilir
    bool SentByKeyboard(MediaAction action)
    {
        if (_media == null) return false;
        long start = Environment.TickCount64;
        while (true)
        {
            if (Volatile.Read(ref _sentAt[(int)action]) > start - _sameMomentMs) return true;
            int left = (int)(start + _sameMomentMs - Environment.TickCount64);
            if (left <= 0) return false;
            _mediaSeen.WaitOne(left);
        }
    }

    public void Dispose()
    {
        _stop = true;
        _events.Dispose(); // bekleyen okuma o anda biter
        _media?.Dispose();
        foreach (var t in _threads) t.Join(300);
    }
}
