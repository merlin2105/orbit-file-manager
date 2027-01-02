using System;
using Avalonia;

namespace Orbit;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (Array.IndexOf(args, "--portal") >= 0) return PortalBackend.Run();
        if (args.Length == 2 && args[0] == "--portal-conf") return SystemIntegration.PortalConf(args[1]); // used by install.sh and uninstall.sh
        var pick = Array.IndexOf(args, "--pick");
        if (pick >= 0 && pick + 2 < args.Length) PickSession.Configure(args[pick + 1], args[pick + 2]);
        App.Args = args;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => { if (a.ExceptionObject is Exception ex) AppSettings.LogError(ex); };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, a) => { AppSettings.LogError(a.Exception); a.SetObserved(); };
        int code = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        if (MainWindow.RestartWanted) MainWindow.Restart();
        return code;
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var b = AppBuilder.Configure<App>().UsePlatformDetect();
        // Native Wayland gives correct drag-and-drop cursors under KWin (XWayland shows KWin's no-drop glyph).
        // Escape hatch: ORBIT_USE_X11=1 forces the X11/XWayland backend again.
        if (Environment.GetEnvironmentVariable("ORBIT_USE_X11") != "1") b = b.UseWaylandWithFallback();
        return b.WithInterFont()
            .With(new X11PlatformOptions { WmClass = "orbit", EnableIme = true })
            .LogToTrace();
    }
}
