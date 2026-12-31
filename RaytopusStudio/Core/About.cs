using System.IO;
using System.Reflection;

namespace RaytopusStudio.Core;

public static class About
{
    static readonly Assembly Self = typeof(About).Assembly;

    public static string Version => Self.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
    public static string Copyright => Self.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "";

    public static readonly string[] Thanks = { "OpenRGB", "openrazer", "ckb-next", "Solaar", "liquidctl", "OpenLinkHub", "LibreHardwareMonitor", "nvapi-rs", "rivalcfg", "G-Helper" };

    public const string Site = "https://github.com/Moryel/raytopus-studio";
    public const string Releases = Site + "/releases", Report = Site + "/issues/new?template=problem.yml", NewDevice = Site + "/issues/new?template=device.yml";

    public static string Licenses => Path.Combine(AppContext.BaseDirectory, "lisanslar");
}
