using System.Windows;
using System.Windows.Controls;
using RaytopusStudio.Core.Cooling;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Imza;

namespace RaytopusStudio;

public partial class MainWindow
{
    readonly CoolingSwitch _coolingSwitch;
    readonly bool _coolingClosed;
    string? _coolingWarned;

    async Task TurnCooling(bool on)
    {
        if (on && !Dialogs.Confirm(this, T("Turn on cooling control?"), CoolingQuestion(), okText: T("Turn on"))) return;
        if (await Task.Run(() => _coolingSwitch.Set(on)) is { } problem) Note(problem, warn: true);
    }

    string CoolingQuestion() =>
        T("While it's on, the settings you choose decide the fan and pump speeds and the graphics card's power and temperature limits. Low speeds heat up the PC: leave it off if you're not sure.\n\n") +
        (_coolingSwitch.Waiting is { Count: > 0 } saved ? T($"Saved choices that will be applied right away: {string.Join("; ", saved)}.\n\n")
            : T("No speed changes right now: after turning it on you pick profiles and curves on the product pages.\n\n")) +
        CoolingView.OffResult + "\n\n" + CoolingView.Untried;

    Button CoolingButton()
    {
        var b = new Button { Content = T("Turn on cooling control"), Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += async (_, _) =>
        {
            b.IsEnabled = false;
            await TurnCooling(true);
            b.IsEnabled = true;
        };
        return b;
    }

    void OnCoolingTurned()
    {
        _dashDrawn = DateTime.MinValue;
        _coolingWarned = null;
        RefreshInfoPages();
        if (_page == Page.Device && _pageTab == "settings" && AllProducts().FirstOrDefault(x => x.Key == _pageKey) is { } p) RefreshOptions(p, must: true);
    }

    void WatchCoolingDebts()
    {
        _coolingSwitch.Retry();
        string? text = _coolingSwitch.Debts.FirstOrDefault(d => d.NeedsAdmin)?.Text;
        if (text == _coolingWarned) return;
        _coolingWarned = text;
        if (text == null) return;
        Log.Warn("Cooling", text);
        _tray?.ShowHint(T("Cooling: attention"), text);
    }

    Border CoolingDebtCard(IReadOnlyList<CoolingDebt> debts)
    {
        var text = new StackPanel { MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        text.Children.Add(StatusLine(ImzaColors.Warn, T("Cooling")));
        foreach (var d in debts)
            text.Children.Add(new TextBlock { Text = d.Text, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, LineHeight = 20 });
        var row = new DockPanel();
        if (debts.Any(d => d.NeedsAdmin))
        {
            var button = ElevateButton();
            (button.VerticalAlignment, button.Margin) = (VerticalAlignment.Center, new Thickness(24, 0, 0, 0));
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
        }
        row.Children.Add(text);
        var card = Card(row, 20);
        card.Margin = new Thickness(0, 20, 0, 0);
        card.BorderBrush = Res("Warn");
        return card;
    }
}
