using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Orbit;

/// <summary>
/// Like Dolphin, Orbit keeps running in the background after its window is closed: the window is hidden, the
/// process stays (it shows up in the process list), and starting Orbit again brings the window back instead of
/// opening a second copy. Quitting for good happens from the ⋯ menu (Quit Orbit) or when the session ends.
/// </summary>
public partial class MainWindow
{
    static bool exitForReal;
    static readonly System.Collections.Generic.List<MainWindow> OpenWindows = new();

    /// <summary>False for one-shot runs (auxiliary windows, the scripted test driver): then closing ends the process.</summary>
    internal static bool BackgroundEnabled = true;

    internal static string SocketPath
    {
        get
        {
            var rt = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (string.IsNullOrEmpty(rt)) rt = Path.GetTempPath();
            return Path.Combine(rt, "orbit-instance.sock");
        }
    }

    /// <summary>Hands the folder over to an Orbit that is already running (its window may be hidden); true when one answered.</summary>
    internal static bool TryHandOver(string path)
    {
        try
        {
            using var sock = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            sock.Connect(new UnixDomainSocketEndPoint(SocketPath));
            sock.Send(Encoding.UTF8.GetBytes((path ?? "") + "\n"));
            return true;
        }
        catch { return false; }
    }

    /// <summary>Listens for a later launch and shows the window again.</summary>
    internal static void StartListener(Action<string> onPath)
    {
        try { if (File.Exists(SocketPath)) File.Delete(SocketPath); } catch { }
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
            listener.Listen(4);
        }
        catch { return; }
        Task.Run(async () =>
        {
            while (true)
            {
                Socket client;
                try { client = await listener.AcceptAsync(); } catch { return; }
                _ = Task.Run(() =>
                {
                    try
                    {
                        using (client)
                        {
                            var buf = new byte[8 * 1024];
                            int n = client.Receive(buf);
                            var text = n > 0 ? Encoding.UTF8.GetString(buf, 0, n).Trim() : "";
                            Dispatcher.UIThread.Post(() => onPath(text));
                        }
                    }
                    catch { }
                });
            }
        });
    }

    /// <summary>A real close request (taskbar "Close", Alt+F4, Quit Orbit, session shutdown) ends the process:
    /// the state is saved and any owned windows (settings, dialogs) go with it.</summary>
    void Window_Closing(object? sender, WindowClosingEventArgs e)
    {
        exitForReal = true;
        bool last = OpenWindows.Count <= 1 && OpenWindows.Contains(this);
        OpenWindows.Remove(this);
        if (last)
        {
            try { CaptureState(); S.Save(); } catch { }
            Sftp.DisconnectAll();
            SearchService.Stop();
            CloudMount.UnmountAll();
        }
        foreach (var w in OwnedWindows.ToList()) w.Close();
    }

    /// <summary>Opens another Orbit window, starting in the current folder (Ctrl+N).</summary>
    internal void OpenNewWindow(string path = null)
    {
        var target = path;
        if (string.IsNullOrWhiteSpace(target))
            target = current != null && !IsTag(current.Path) ? current.Path : Home;
        var w = new MainWindow(target, null);
        try { w.Position = new PixelPoint(Position.X + 40, Position.Y + 40); } catch { }
        w.Show();
        w.Activate();
    }

    /// <summary>A later launch handed a path to this instance: open it in a new window.</summary>
    internal static void OpenFromInstance(string path)
    {
        var from = OpenWindows.LastOrDefault();
        var w = new MainWindow(string.IsNullOrWhiteSpace(path) ? null : path);
        if (from != null)
        {
            try { w.Position = new PixelPoint(from.Position.X + 40, from.Position.Y + 40); } catch { }
        }
        w.Show();
        w.Activate();
    }

    internal static void ShowUris(string[] uris)
    {
        var target = OpenWindows.LastOrDefault();
        if (target != null) target.ShowFromUris(uris);
    }

    /// <summary>Un-minimises the window and puts it in front of the other apps.</summary>
    async Task BringToFront()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        await KWinRaise.Raise(Title);
    }

    /// <summary>Brings the hidden window back and goes to the folder a later launch asked for.</summary>
    internal async void ShowFromBackground(string path)
    {
        await BringToFront(); // before navigating: KWin finds the window by its title
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var p = path.Trim('"');
            if (File.Exists(p)) Navigate(Path.GetDirectoryName(p), p); // select= takes the full path (index key)
            else if (Directory.Exists(p)) Navigate(p);
        }
        catch { }
    }

    /// <summary>Handles org.freedesktop.FileManager1 calls ("show in folder"): shows the first file or folder.</summary>
    internal void ShowFromUris(string[] uris)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => ShowFromUris(uris)); return; }
        string first = null;
        if (uris != null)
            foreach (var u in uris)
                if (!string.IsNullOrWhiteSpace(u)) { first = u; break; }
        if (first == null) { ShowFromBackground(""); return; }
        string path = first;
        try { if (Uri.TryCreate(first, UriKind.Absolute, out var uri) && uri.IsFile) path = uri.LocalPath; } catch { }
        ShowFromBackground(path);
    }

    /// <summary>Really ends the process: from the menu, or when the desktop session is shutting down.</summary>
    internal void QuitForReal()
    {
        exitForReal = true;
        var windows = OpenWindows.ToList();
        if (windows.Count == 0) { Close(); return; }
        foreach (var w in windows) w.Close();
    }

    internal static void AllowExit() => exitForReal = true;
}
