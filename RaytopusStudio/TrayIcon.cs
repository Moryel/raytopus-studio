using System.Drawing;
using WinForms = System.Windows.Forms;

namespace RaytopusStudio;

public sealed class TrayIcon : IDisposable
{
    readonly WinForms.NotifyIcon _icon;
    readonly WinForms.ToolStripMenuItem _autostart;
    readonly Icon _image;
    Action? _hintClick;

    public TrayIcon(Action open, Action rescan, Func<bool> autostartOn, Action<bool> setAutostart, Action exit)
    {
        _image = (Environment.ProcessPath is { } exe ? Icon.ExtractIcon(exe, 0, WinForms.SystemInformation.SmallIconSize.Width) : null) ?? SystemIcons.Application;
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(T("Open Raytopus"), null, (_, _) => open());
        menu.Items.Add(T("Rescan devices"), null, (_, _) => rescan());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        _autostart = new WinForms.ToolStripMenuItem(T("Start with Windows")) { CheckOnClick = true };
        _autostart.Click += (_, _) => setAutostart(_autostart.Checked);
        menu.Items.Add(_autostart);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(T("Exit"), null, (_, _) => exit());
        menu.Opening += (_, _) => _autostart.Checked = autostartOn();
        ((WinForms.ToolStripMenuItem)menu.Items[0]).Font = new Font(menu.Font, System.Drawing.FontStyle.Bold);

        _icon = new WinForms.NotifyIcon { Icon = _image, Text = "Raytopus Studio", ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) open(); };
        _icon.BalloonTipClicked += (_, _) => _hintClick?.Invoke();
    }

    // Windows en fazla 127 karakter alıyor
    public void SetStatus(string text)
    {
        var t = "Raytopus Studio · " + text;
        _icon.Text = t.Length > 127 ? t[..126] + "…" : t;
    }

    public void ShowHint(string title, string text, Action? click = null)
    {
        _hintClick = click;
        _icon.ShowBalloonTip(4000, title, text, WinForms.ToolTipIcon.None);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _image.Dispose();
    }
}
