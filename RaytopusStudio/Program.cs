using System.Runtime.CompilerServices;
using RaytopusStudio.Core.Cooling;

namespace RaytopusStudio;

// bekçi ve kaldırma kipi arayüz kitaplıklarını yüklemesin diye App'ten önce ayrılıyor
static class Program
{
    [STAThread]
    static int Main(string[] args) =>
        FanGuardProcess.Handles(args) ? FanGuardProcess.Run(args)
        : CoolingHandBack.Handles(args) ? CoolingHandBack.Run(args)
        : RunApp();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int RunApp()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
