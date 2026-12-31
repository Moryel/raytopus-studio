using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using RaytopusStudio.Core;
using RaytopusStudio.Core.Updates;

// sahte GitHub: gerçek ağa çıkılmaz, kurulum çalıştırılmaz
sealed class SahteGitHub : HttpMessageHandler
{
    public byte[] Setup = RandomNumberGenerator.GetBytes(2 << 20);
    public string Tag = "v1.0.5";
    public string? Json;
    public HttpStatusCode Code = HttpStatusCode.OK;
    public bool Offline, Silent;
    public Func<byte[], byte[]> Sent = b => b;
    public readonly List<HttpRequestMessage> Asked = new();

    public string Release(string? name = null, string? digest = null, long? size = null, bool draft = false, string? body = null) => JsonSerializer.Serialize(new
    {
        tag_name = Tag, draft, prerelease = false, body = body ?? "**English**\n\n- One **bold** [link](https://a.b)\n\n**Türkçe**\n\n- Bir\n- İki",
        assets = new[] { new { name = name ?? $"RaytopusStudio-{Tag[1..]}-setup.exe", size = size ?? Setup.Length, digest = digest ?? "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Setup)), browser_download_url = "https://kotu.example/x.exe" } },
    });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage q, CancellationToken stop)
    {
        Asked.Add(q);
        if (Offline) throw new HttpRequestException("ağ yok");
        if (Silent) await Task.Delay(Timeout.Infinite, stop);
        bool api = q.RequestUri!.Host == "api.github.com";
        return new(Code) { Content = api ? new StringContent(Json ?? Release()) : new ByteArrayContent(Sent(Setup)) };
    }
}

static class GuncellemeTestleri
{
    static readonly string Folder = Path.Combine(Path.GetTempPath(), "RaytopusTest", "guncelleme", "p" + Environment.ProcessId);
    static readonly Version Now = new(1, 0, 4);

    static Updater New(SahteGitHub hub, Func<ProcessStartInfo, Process?>? launch = null) =>
        new(Now, hub) { Folder = Folder, Patience = TimeSpan.FromSeconds(hub.Silent ? .2 : 10), Launch = launch ?? (_ => throw new InvalidOperationException("kurulum çalıştırılmamalıydı")) };

    public static async Task Run(Action<bool, string> Check)
    {
        try
        {
            await Checking(Check);
            await Installing(Check);
            Answers(Check);
        }
        finally { try { Directory.Delete(Folder, recursive: true); } catch (IOException) { } }
    }

    static async Task Checking(Action<bool, string> Check)
    {
        var hub = new SahteGitHub();
        using var u = New(hub);
        bool answered = await u.CheckAsync();
        Check(answered && u.State == UpdateState.Available && u.Newer == new Version(1, 0, 5) && u.Found!.Notes.SequenceEqual(new[] { "Bir", "İki" })
            && Release.Parse(hub.Release(), "en").Notes.SequenceEqual(new[] { "One bold link" }), "Güncelleme: yeni sürüm ve o dildeki yenilikler bulunuyor");
        var q = hub.Asked.Single();
        Check(q.RequestUri!.ToString() == Release.Latest && q.Method == HttpMethod.Get && q.Content == null && q.Headers.Select(h => h.Key).SequenceEqual(new[] { "User-Agent" }) && q.Headers.UserAgent.ToString() == "RaytopusStudio",
            "Güncelleme: istekte programın adından başka bilgi yok");

        async Task<UpdateState> State(string tag) { using var x = New(new SahteGitHub { Tag = tag }); await x.CheckAsync(); return x.State; }
        Check(await State("v1.0.4") == UpdateState.Latest && await State("v1.0.3") == UpdateState.Latest && await State("v1.0.10") == UpdateState.Available, "Güncelleme: aynı ve eski sürüm önerilmiyor, 1.0.10 1.0.4'ten yeni");

        using var off = New(new SahteGitHub { Offline = true });
        off.Remember("1.0.5");
        Check(!await off.CheckAsync() && off.State == UpdateState.Available && off.Error != null, "Güncelleme: internet yokken neden söyleniyor, bulunan sürüm unutulmuyor");
        using var slow = New(new SahteGitHub { Silent = true });
        Check(!await slow.CheckAsync() && slow.Error!.Contains(T("GitHub did not answer in time.")), "Güncelleme: susan sunucu beklenip bırakılıyor");
        using var full = New(new SahteGitHub { Code = HttpStatusCode.Forbidden });
        Check(await full.CheckAsync() && full.Error!.Contains("403"), "Güncelleme: GitHub'ın hatası gösteriliyor ve o gün yeniden sorulmuyor");

        var now = new DateTime(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);
        Check(Updater.IsDue(null, now) && !Updater.IsDue(now.AddHours(-23), now) && Updater.IsDue(now.AddHours(-24), now) && Updater.IsDue(now.AddDays(3), now), "Güncelleme: günde en çok bir kez, saat geri alınmışsa yine");
        using var old = New(new SahteGitHub());
        old.Remember("1.0.4"); old.Remember("1.0.9 & calc"); old.Remember(null);
        Check(old.State == UpdateState.None && old.Newer == null, "Güncelleme: ayar dosyasındaki eski ya da bozuk sürüm sayılmıyor");
        var s = AppSettings.Parse("""{ "UpdateChecked": "2027-01-02T12:00:00Z" }""")!;
        Check(s.CheckUpdates && s.UpdateChecked?.ToUniversalTime() == now && AppSettings.Parse("""{ "CheckUpdates": false }""")!.CheckUpdates == false, "Güncelleme: denetleme ayardan kapatılabiliyor, son zamanı saklanıyor");
    }

    static async Task Installing(Action<bool, string> Check)
    {
        async Task<(Updater U, SahteGitHub Hub, int Started)> Try(Action<SahteGitHub> how, Func<ProcessStartInfo, Process?>? launch = null)
        {
            var hub = new SahteGitHub();
            using var u = New(hub);
            await u.CheckAsync();
            how(hub);
            int started = 0;
            using var i = new Updater(Now, hub) { Folder = Folder, Scope = SetupScope.Machine, Patience = TimeSpan.FromSeconds(hub.Silent ? .2 : 10), Launch = p => { started++; return launch?.Invoke(p); } };
            i.Remember("1.0.5");
            await i.InstallAsync();
            return (i, hub, started);
        }

        bool same = false, locked = false, alone = false;
        string args = "";
        var good = await Try(_ => { }, p =>
        {
            same = File.ReadAllBytes(p.FileName).Length == 2 << 20 && Path.GetFileName(p.FileName) == "RaytopusStudio-1.0.5-setup.exe";
            alone = Directory.GetFileSystemEntries(Path.GetDirectoryName(p.FileName)!).Length == 1;
            try { File.WriteAllText(p.FileName, "x"); } catch (IOException) { locked = true; }
            try { File.Delete(p.FileName); locked = false; } catch (IOException) { }
            args = p.Arguments;
            return Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 5") { CreateNoWindow = true });
        });
        Check(good.Started == 1 && same && alone && args == "/SILENT /NORESTART /SP- /ALLUSERS /LANG=tr /update=1", "Güncelleme: denetlenen kurulum kendi klasöründe, sessiz ve seçilen dilde başlatılıyor");
        Check(locked, "Güncelleme: denetlenen dosya kurulum başlarken değiştirilemiyor, silinemiyor");
        Check(good.Hub.Asked[^1].RequestUri!.ToString() == "https://github.com/Moryel/raytopus-studio/releases/download/v1.0.5/RaytopusStudio-1.0.5-setup.exe", "Güncelleme: indirme adresi cevaptan alınmıyor");
        Check(good.U.State == UpdateState.Available && good.U.Error == T("The update was not installed. Raytopus is still on the old version.") && !Directory.Exists(Folder), "Güncelleme: kurulum yarıda kalınca söyleniyor, dosyası siliniyor");
        Check(Updater.Arguments(SetupScope.User, "tr") == "/SILENT /NORESTART /SP- /CURRENTUSER /LANG=tr /update=1", "Güncelleme: tek kullanıcıya kurulu olan yine öyle güncelleniyor");

        var wrong = new List<string>();
        foreach (var (what, how) in new (string, Action<SahteGitHub>)[]
        {
            ("değişmiş", h => h.Sent = b => { var c = (byte[])b.Clone(); c[1000] ^= 1; return c; }),
            ("yarım", h => h.Sent = b => b[..^10]),
            ("uzun", h => h.Sent = b => [.. b, 1]),
            ("çevrimdışı", h => h.Offline = true),
            ("susan", h => h.Silent = true),
            ("bulunamadı", h => h.Code = HttpStatusCode.NotFound),
        })
        {
            var r = await Try(how);
            if (r.Started != 0 || r.U.State != UpdateState.Available || r.U.Error == null || Directory.Exists(Folder)) wrong.Add(what);
        }
        Check(wrong.Count == 0, "Güncelleme: değişmiş, yarım, uzun ya da inmeyen dosya çalıştırılmıyor ve siliniyor" + (wrong.Count > 0 ? " · " + string.Join(", ", wrong) : ""));

        var denied = await Try(_ => { }, _ => throw new Win32Exception(1223));
        Check(denied.U.State == UpdateState.Available && denied.U.Error!.Contains(T("Windows was not given permission.")), "Güncelleme: yönetici izni verilmeyince eski sürüm çalışmaya devam ediyor");
        var gone = await Try(h => h.Tag = "v1.0.4");
        Check(gone.Started == 0 && gone.U.State == UpdateState.Latest && gone.U.Newer == null, "Güncelleme: geri çekilen sürüm kurulmuyor");
        Check(Updater.InstalledFor(AppContext.BaseDirectory) == SetupScope.None, "Güncelleme: kurulmamış kopya kendini güncellemiyor");
    }

    static void Answers(Action<bool, string> Check)
    {
        var hub = new SahteGitHub();
        bool Rejects(string json) { try { Release.Parse(json, "en"); return false; } catch (InvalidDataException) { return true; } }
        var bad = new[]
        {
            "", "[]", "null", "{}", "{\"tag_name\":5}", new string('[', 5000), hub.Release(name: "RaytopusStudio-1.0.5-setup.exe.exe"), hub.Release(digest: "sha256:abc"), hub.Release(digest: "md5:" + new string('a', 64)),
            hub.Release(digest: "sha256:" + new string('a', 64) + "\n"), hub.Release(size: 10), hub.Release(size: 1L << 40), hub.Release(size: -1), hub.Release(draft: true), new string(' ', Release.MaxJson + 1), hub.Release()[..200],
        };
        var passed = bad.Select((b, i) => (b, i)).Where(x => !Rejects(x.b)).Select(x => x.i).ToList();
        foreach (var tag in new[] { "v1.0", "v1.0.5-beta", "v1.0.5/../x", "v1.0.99999", "v١.٠.٥", "v1.0.5\n", "" }) if (Release.ParseVersion(tag) != null) passed.Add(100 + tag.Length);
        Check(passed.Count == 0, "Güncelleme: bozuk, eksik ya da uydurma cevap kabul edilmiyor" + (passed.Count > 0 ? " · " + string.Join(", ", passed) : ""));
        var notes = Release.Parse(hub.Release(body: "**Türkçe**\n" + string.Concat(Enumerable.Repeat("- \u202E" + new string('a', 5000) + "\u0007\n", 100))), "tr").Notes;
        Check(notes.Count == 12 && notes.All(n => n.Length == 400 && !n.Any(char.IsControl) && !n.Contains('\u202E')), "Güncelleme: sürüm notunun uzunluğu sınırlı, denetim karakteri gösterilmiyor");
        var rnd = new Random(11);
        var text = hub.Release().ToCharArray();
        int crashed = 0;
        for (int i = 0; i < 3000; i++)
        {
            var c = (char[])text.Clone();
            for (int k = 0; k < 3; k++) c[rnd.Next(c.Length)] = (char)rnd.Next(32, 127);
            try { Release.Parse(new(c), "en"); } catch (InvalidDataException) { } catch { crashed++; }
        }
        Check(crashed == 0, "Güncelleme: rastgele bozulmuş 3000 cevap programı düşürmüyor");
    }
}
