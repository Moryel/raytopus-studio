using WinForms = System.Windows.Forms;

namespace RaytopusStudio;

// görünmeyen pencere: tepsideyken WPF penceresini, onunla ekran kartı belleğini ayırmadan USB değişikliğini duyar
sealed class HardwareEvents : WinForms.NativeWindow
{
    const int DeviceChange = 0x0219;
    readonly Action _changed;

    public HardwareEvents(Action changed)
    {
        _changed = changed;
        CreateHandle(new WinForms.CreateParams());
    }

    protected override void WndProc(ref WinForms.Message m)
    {
        if (m.Msg == DeviceChange) _changed();
        base.WndProc(ref m);
    }
}
