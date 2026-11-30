using System.Globalization;
using Avalonia;

namespace GridSim.SchemaEditor.Gui;

/// <summary>
/// The case editor's desktop entry point. Usage: <c>GridSim.SchemaEditor.Gui [case-folder | x.case.json | x.network.json]</c>;
/// with no argument the window opens empty (File, Open). For scripts and CI the console editor's --check stays the
/// tool (GridSim.SchemaEditor --check); this app is interactive only.
/// </summary>
internal static class Program
{
    /// <summary>The app's own assemblies, each of which must carry the TelemetryOff build marker (Directory.Build.targets).</summary>
    internal static readonly string[] AppAssemblies = ["GridSim.SchemaEditor.Gui", "GridSim.Core"];

    /// <summary>The case named on the command line, or null.</summary>
    internal static string? StartPath { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        // The telemetry guard runs before anything else, as in every GridSim app: exit 78 when a build marker is missing,
        // a telemetry assembly is loaded (or loads later), or an exporter / agent-injection variable is set.
        GridSim.Core.Diagnostics.TelemetryGuard.EnforceAtStartup("GridSim.SchemaEditor.Gui", AppAssemblies, foreignEntryAllowed: false);
        return Start(args);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int Start(string[] args)
    {
        // Invariant culture for the whole process, as the CLI and the console editor: every number typed or shown is culture-free.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        StartPath = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>The app builder; also the entry an IDE's Avalonia previewer looks for, so keep the name.</summary>
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
