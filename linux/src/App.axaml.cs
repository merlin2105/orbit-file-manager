using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Orbit;

public partial class App : Application
{
    public static string[] Args = Array.Empty<string>();

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Dispatcher.UIThread.UnhandledException += (_, a) =>
            {
                AppSettings.LogError(a.Exception);
                a.Handled = true;
                (desktop.MainWindow as MainWindow)?.Toast("Something went wrong: " + a.Exception.Message);
            };

            // orbit [folder or file]            — open there (a file is selected in its folder)
            // orbit --preview <file or folder>  — open there and show the quick preview
            string start = null, preview = null;
            var args = Args;
            if (PickSession.Active)
            {
                // picker mode: its own arguments (socket + payload) are not a path to open
                preview = null;
                if (!string.IsNullOrEmpty(PickSession.StartFolder) && System.IO.Directory.Exists(PickSession.StartFolder))
                    start = PickSession.StartFolder;
            }
            else
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "--preview" && i + 1 < args.Length) preview = args[++i];
                    else if (args[i] == "--space" && i + 1 < args.Length) MainWindow.PendingSpacePath = args[++i];
                    else if (args[i] == "--convert" && i + 1 < args.Length) MainWindow.PendingConvertPath = args[++i];
                    else if ((args[i] == "--lock" || args[i] == "--unlock") && i + 1 < args.Length) { MainWindow.PendingLock = (args[i] == "--lock", args[i + 1]); i++; }
                    else if (args[i].StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(args[i], UriKind.Absolute, out var u)) start ??= u.LocalPath;
                    else start ??= args[i];
                }
            }
            // One-shot runs (extra windows, the scripted test driver, the portal picker) neither hand over nor stay in the background.
            bool oneShot = PickSession.Active
                || (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ORBIT_TEST_SCRIPT"))
                    && Environment.GetEnvironmentVariable("ORBIT_TEST_BG") != "1")
                || MainWindow.PendingSpacePath != null || MainWindow.PendingConvertPath != null || MainWindow.PendingLock != null;
            MainWindow.BackgroundEnabled = !oneShot;
            if (!oneShot && MainWindow.TryHandOver(preview ?? start))
            {
                // another Orbit is already running (maybe hidden in the background): it opens a new window
                Environment.Exit(0);
            }
            if (!oneShot) AppSettings.RestorePending();
            AppSettings.Load();
            Loc.Use(AppSettings.Current.Language);
            Themes.Apply(AppSettings.Current.Theme, AppSettings.Current.Translucent ? AppSettings.Current.Transparency : 0);
            MainWindow.ApplySidebarMetrics(AppSettings.Current.SidebarFontSize, AppSettings.Current.SidebarRowHeight);
            IconService.Init();

            var w = new MainWindow(preview ?? start, preview);
            desktop.MainWindow = w;
            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            desktop.ShutdownRequested += (_, _) => MainWindow.AllowExit();
            if (!oneShot) MainWindow.StartListener(path => MainWindow.OpenFromInstance(path));
            if (!oneShot) FileManager1.Start(MainWindow.ShowUris);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
