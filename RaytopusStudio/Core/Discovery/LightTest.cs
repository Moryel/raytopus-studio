namespace RaytopusStudio.Core.Discovery;

public enum LightStep { Red, Green, Blue, White, OneByOne, Last }

// kişi ne gördüğünü söyler; Raytopus hangi rengi yaktığını önceden söylemez
public sealed class LightTest(int leds)
{
    // cevaplar rapora İngilizce yazılır
    public static readonly string[] Seen = ["Red", "Green", "Blue", "Other", "No light"], AllLit = ["All", "Some stay dark"], Order = ["In order", "Wrong place", "Some stay dark"], LastLit = ["Last one is on"];

    readonly Dictionary<LightStep, string> _answers = new();
    int _last;

    public LightStep Step { get; private set; } = LightStep.Red;
    public bool Done { get; private set; }

    public string[] Options => Step switch { LightStep.White => AllLit, LightStep.OneByOne => Order, LightStep.Last => LastLit, _ => Seen };

    // null: LED'ler sırayla yanar
    public Rgb? Color => Step switch
    {
        LightStep.Red => new Rgb(255, 0, 0),
        LightStep.Green => new Rgb(0, 255, 0),
        LightStep.Blue => new Rgb(0, 0, 255),
        LightStep.White => new Rgb(255, 255, 255),
        _ => null,
    };

    // led: sırayla yanarken o an yanan, 1'den başlar
    public void Answer(string answer, int led = 0)
    {
        if (Done || !Options.Contains(answer)) return;
        _answers[Step] = answer;
        // hiç yanmıyorsa ötekiler sorulmaz
        bool dark = Step == LightStep.Blue && _answers.Values.All(a => a == "No light");
        if (Step == LightStep.Last) _last = Math.Clamp(led, 0, leds);
        bool counted = Step == LightStep.OneByOne && !_answers.ContainsValue("Some stay dark");
        if (dark || counted || Step == LightStep.Last || Step == LightStep.White && leds < 2) Done = true;
        else Step++;
    }

    public string Summary()
    {
        string Color(LightStep s) => _answers.GetValueOrDefault(s) is not { } seen ? "-" : seen == s.ToString() ? "ok" : seen == "No light" ? "no light" : $"looked {seen.ToLowerInvariant()}";
        var parts = new List<string> { $"red {Color(LightStep.Red)}, green {Color(LightStep.Green)}, blue {Color(LightStep.Blue)}" };
        if (_answers.TryGetValue(LightStep.White, out var all)) parts.Add($"lit together: {all.ToLowerInvariant()}");
        if (_answers.TryGetValue(LightStep.OneByOne, out var order)) parts.Add($"one by one: {order.ToLowerInvariant()}");
        if (_last > 0) parts.Add($"last one lit: around LED {_last}");
        return $"{leds} {(leds == 1 ? "LED" : "LEDs")} · {string.Join(" · ", parts)}{(Done ? "" : " (not finished)")}";
    }
}
