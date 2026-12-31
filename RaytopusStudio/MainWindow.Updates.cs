using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RaytopusStudio.Core.Updates;

namespace RaytopusStudio;

public partial class MainWindow
{
    Updater? _updater;
    readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromMinutes(1) };

    void StartUpdates()
    {
        if (!IsRealRun)
        {
            if (Environment.GetCommandLineArgs().Contains("--demo-update")) (_updater = new(new(1, 0, 4))).Remember("1.0.5");
            RenderUpdate();
            return;
        }
        if (Release.ParseVersion(Core.About.Version) is not { } current) return;
        _updater = new(current) { Scope = Updater.InstalledFor(AppContext.BaseDirectory) };
        _updater.Remember(_settings.UpdateVersion);
        _updater.Changed += RenderUpdate;
        _ = Task.Run(_updater.Clean);
        RenderUpdate();
        // ilk dakika cihazlara kalsın
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(1);
            if (!_settings.CheckUpdates || !Updater.IsDue(_settings.UpdateChecked, DateTime.UtcNow)) return;
            await CheckUpdatesAsync();
            if (_updater.Newer?.ToString() is not { } version || version == _settings.UpdateNotified) return;
            _settings.UpdateNotified = version;
            ScheduleSave();
            _tray?.ShowHint(T($"Raytopus {version} is available"), T("Click to see what's new and update."), ShowUpdates);
        };
        _updateTimer.Start();
    }

    async Task CheckUpdatesAsync()
    {
        if (!await _updater!.CheckAsync()) return;
        (_settings.UpdateChecked, _settings.UpdateVersion) = (DateTime.UtcNow, _updater.Newer?.ToString());
        ScheduleSave();
    }

    void ShowUpdates()
    {
        ShowFromTray();
        ShowPage(Page.Settings);
        Dispatcher.BeginInvoke(() => UpdatesLabel.BringIntoView(new Rect(0, 0, 1, SettingsPage.ActualHeight)), DispatcherPriority.Loaded);
    }

    void RenderUpdate()
    {
        var state = _updater?.State ?? UpdateState.None;
        var newer = _updater?.Newer;
        UpdatesBox.IsChecked = _settings.CheckUpdates;
        NewVersionButton.Visibility = newer != null ? Visibility.Visible : Visibility.Collapsed;
        NewVersionButton.Content = newer != null ? T($"Update to {newer}") : "";
        UpdateTitle.Text = state switch
        {
            UpdateState.Checking => T("Checking for updates…"),
            UpdateState.Downloading => T($"Downloading the update… {Percent(_updater!.Progress * 100)}"),
            UpdateState.Installing => T("Starting the setup. Raytopus will close and open again."),
            _ when newer != null => T($"Raytopus {newer} is available"),
            UpdateState.Latest => T("You have the latest version"),
            _ => AboutVersion.Text,
        };
        var checkedAt = _settings.UpdateChecked?.ToLocalTime();
        string? detail = _updater?.Error ?? (newer != null || state == UpdateState.Checking ? null : checkedAt is { } at ? T($"Last checked on {at:g}") : T("Not checked yet"));
        UpdateDetail.Text = detail ?? "";
        UpdateDetail.Foreground = Res(_updater?.Error != null ? "Warn" : "Muted");
        UpdateDetail.Visibility = detail != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateNotes.ItemsSource = newer != null ? _updater!.Found?.Notes : null;
        UpdateNotes.Visibility = UpdateNotes.HasItems ? Visibility.Visible : Visibility.Collapsed;
        UpdateNews.Visibility = UpdateButton.Visibility = newer != null ? Visibility.Visible : Visibility.Collapsed;
        CheckButton.Visibility = newer == null ? Visibility.Visible : Visibility.Collapsed;
        CheckButton.IsEnabled = UpdateButton.IsEnabled = _updater?.Busy == false;
    }

    async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_updater != null && IsRealRun) await CheckUpdatesAsync();
    }

    void NewVersionButton_Click(object sender, RoutedEventArgs e) => ShowUpdates();

    void UpdateNews_Click(object sender, RoutedEventArgs e) => OpenOutside(_updater?.Newer is { } v ? Release.PageOf(v) : Core.About.Releases);

    async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_updater is not { Newer: { } version, Busy: false } updater || !IsRealRun) return;
        if (updater.Scope == SetupScope.None)
        {
            if (Dialogs.Confirm(this, T($"Update to {version}?"), T("This copy of Raytopus was not installed with its setup, so it cannot update itself. You can download the new version from its page on GitHub."), T("Open GitHub")))
                OpenOutside(Release.PageOf(version));
            return;
        }
        string message = T("The setup is downloaded from GitHub and compared with the size and SHA-256 listed there. Then Raytopus closes, updates and opens again. Your settings stay; your lights pause meanwhile.")
            + "\n\n" + T("The setup is not digitally signed yet, so Windows will say that its publisher is unknown when it asks for permission.");
        if (Dialogs.Confirm(this, T($"Update to {version}?"), message, T("Update"))) await updater.InstallAsync();
    }

    void Updates_Click(object sender, RoutedEventArgs e)
    {
        _settings.CheckUpdates = UpdatesBox.IsChecked == true;
        _settings.Save();
    }
}
