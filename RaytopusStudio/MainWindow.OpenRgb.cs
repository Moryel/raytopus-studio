using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RaytopusStudio.Core.Diagnostics;
using RaytopusStudio.Core.Discovery;

namespace RaytopusStudio;

public partial class MainWindow
{
    sealed record CatalogRow(string Name, string Note);
    (string? Exe, List<CatalogRow> Rows, bool ServiceDisabled)? _openRgb;

    // hizmetini devre dışı bırakan OpenRGB'yi istemiyordur
    bool OpenRgbAllowed => _settings.OpenRgb == EngineMode.On || _settings.OpenRgb == EngineMode.Auto && _openRgb?.ServiceDisabled != true;

    async void RenderOpenRgb(bool reload = false)
    {
        if (_openRgb == null || reload || IsLive && _manager.Engine.Exe is { } found && found != _openRgb.Value.Exe)
        {
            string? remembered = _settings.OpenRgbPath;
            _openRgb = await Task.Run(() =>
            {
                var exe = OpenRgbInstall.FindExe(remembered);
                return (exe, OpenRgbInstall.Names(exe).Select(n => new CatalogRow(n, OpenRgbEngine.IsOwnName(n) ? T("Raytopus controls it itself")
                    : OpenRgbInstall.NeedsKernelDriver(n) ? T("needs a kernel driver, not used") : "")).ToList(), OpenRgbInstall.QueryService() == ServiceState.Disabled);
            });
            RenderCatalog();
        }
        var (installed, _, disabled) = _openRgb.Value;
        OpenRgbBox.IsChecked = OpenRgbAllowed;
        OpenRgbSite.Visibility = installed == null ? Visibility.Visible : Visibility.Collapsed;
        string live = _manager.Sources.FirstOrDefault(s => s.Name == OpenRgbInstall.ProcessName)?.Text ?? "";
        OpenRgbState.Text = installed == null ? T("OpenRGB was not found on this PC. If you install it, Raytopus will use it on its own.")
            : !OpenRgbAllowed ? disabled && _settings.OpenRgb == EngineMode.Auto
                ? T("Off right now: you have disabled the OpenRGB Windows service. If you turn this on, the service stays off and Raytopus runs the program only when it's needed.")
                : T("Off right now.")
            : !IsLive ? "" : _manager.Held ? T("Not running right now: Raytopus opened in safe start.") : _manager.Engine.State switch
            {
                EngineState.NotNeeded => T("Not running right now: none of the connected products need it."),
                EngineState.Own => T($"Using the OpenRGB you opened: {live}."),
                _ => T($"Right now {live}."),
            };
        OpenRgbState.Visibility = OpenRgbState.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void OpenRgb_Click(object sender, RoutedEventArgs e) => UseOpenRgb(OpenRgbBox.IsChecked == true);

    void UseOpenRgb(bool on)
    {
        _settings.OpenRgb = on ? EngineMode.On : EngineMode.Off;
        _settings.Save();
        _manager.SetEngineMode(_settings.OpenRgb);
        RenderOpenRgb();
    }

    void OpenRgbSite_Click(object sender, RoutedEventArgs e) => OpenOutside(OpenRgbInstall.Site);

    void Licenses_Click(object sender, RoutedEventArgs e) => OpenOutside(Core.About.Licenses);
    void Releases_Click(object sender, RoutedEventArgs e) => OpenOutside(Core.About.Releases);
    void Report_Click(object sender, RoutedEventArgs e) => OpenOutside(Core.About.Report);
    void Logs_Click(object sender, RoutedEventArgs e) => OpenOutside(Log.Folder);

    void OpenOutside(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Note(T("Could not open: ") + ex.Message, warn: true); }
    }

    void RenderCatalog()
    {
        var all = _openRgb?.Rows ?? new();
        var words = CatalogSearch.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = words.Length == 0 ? all : all.Where(r => words.All(w => r.Name.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        CatalogTitle.Text = T("Products OpenRGB knows") + (all.Count == 0 ? "" : words.Length == 0 ? $" ({all.Count})" : $" ({shown.Count} / {all.Count})");
        CatalogList.ItemsSource = shown;
        CatalogList.Visibility = shown.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CatalogEmpty.Visibility = shown.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        CatalogEmpty.Text = all.Count == 0
            ? T("OpenRGB is not installed or has never been run.")
            : T("This name is not in OpenRGB's list. It is still tried when plugged in: some products go by their family name.");
    }

    void CatalogSearch_Changed(object sender, TextChangedEventArgs e)
    {
        CatalogHint.Visibility = CatalogSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RenderCatalog();
    }

    void Catalog_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (CatalogList.Template.FindName("Scroll", CatalogList) is not ScrollViewer s) return;
        if (e.Delta > 0 ? s.VerticalOffset > 0 : s.VerticalOffset < s.ScrollableHeight) return;
        e.Handled = true;
        SettingsPage.ScrollToVerticalOffset(SettingsPage.VerticalOffset - e.Delta);
    }
}
