using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Orbit;

/// <summary>
/// Makes Orbit the system's file manager and gives the role back to Dolphin again:
/// inode/directory handler, xdg-desktop-portal FileChooser backend (browser open/save dialogs),
/// org.freedesktop.FileManager1 ("Show in folder") and the matching D-Bus activation files.
/// </summary>
static class SystemIntegration
{
    public const string DesktopId = "orbit-file-manager.desktop";
    const string PortalLine = "org.freedesktop.impl.portal.FileChooser=orbit";

    static string DataHome => Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d ? d : Path.Combine(Xdg.Home, ".local/share");
    static string ConfigHome => Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c ? c : Path.Combine(Xdg.Home, ".config");
    static string OrbitExe => Environment.ProcessPath ?? "orbit";

    static string PortalPath => Path.Combine(DataHome, "xdg-desktop-portal/portals/orbit.portal");
    static string PortalConfPath => Path.Combine(ConfigHome, "xdg-desktop-portal/portals.conf");
    static string DbusServicePath => Path.Combine(DataHome, "dbus-1/services/org.freedesktop.impl.portal.desktop.orbit.service");
    static string FileManager1ServicePath => Path.Combine(DataHome, "dbus-1/services/org.freedesktop.FileManager1.service");
    static string DesktopFilePath => Path.Combine(DataHome, "applications", DesktopId);

    /// <summary>True when Orbit is the folder handler and the portal file dialog backend.</summary>
    public static bool IsDefault()
    {
        try
        {
            if (!File.Exists(PortalPath) || !File.Exists(DbusServicePath)) return false;
            if (!File.Exists(PortalConfPath)) return false;
            if (!File.ReadAllText(PortalConfPath).Contains(PortalLine)) return false;
            return RunOut("xdg-mime", "query", "default", "inode/directory").Trim() == DesktopId;
        }
        catch { return false; }
    }

    public static (bool ok, string error) Enable()
    {
        try
        {
            EnsureDesktopFile();
            Directory.CreateDirectory(Path.GetDirectoryName(PortalPath)!);
            File.WriteAllText(PortalPath,
                "[portal]\nDBusName=org.freedesktop.impl.portal.desktop.orbit\nInterfaces=org.freedesktop.impl.portal.FileChooser;\nUseIn=KDE;GNOME;\n");
            Directory.CreateDirectory(Path.GetDirectoryName(DbusServicePath)!);
            File.WriteAllText(DbusServicePath,
                $"[D-BUS Service]\nName=org.freedesktop.impl.portal.desktop.orbit\nExec={OrbitExe} --portal\n");
            File.WriteAllText(FileManager1ServicePath,
                $"[D-BUS Service]\nName=org.freedesktop.FileManager1\nExec={OrbitExe}\n");
            EnsurePortalConf(true);
            RunOut("xdg-mime", "default", DesktopId, "inode/directory");
            RunQuiet("update-desktop-database", Path.Combine(DataHome, "applications"));
            // a session bus that started before this folder existed only sees the new services after a reload
            RunQuiet("dbus-send", "--session", "--print-reply", "--dest=org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus.ReloadConfig");
            RestartPortal();
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static (bool ok, string error) Disable()
    {
        try
        {
            if (RunOut("xdg-mime", "query", "default", "inode/directory").Trim() == DesktopId
                && File.Exists("/usr/share/applications/org.kde.dolphin.desktop"))
                RunOut("xdg-mime", "default", "org.kde.dolphin.desktop", "inode/directory");
            TryDelete(PortalPath);
            TryDelete(DbusServicePath);
            TryDelete(FileManager1ServicePath);
            EnsurePortalConf(false);
            RestartPortal();
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    static void EnsureDesktopFile()
    {
        if (File.Exists(DesktopFilePath)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(DesktopFilePath)!);
        File.WriteAllText(DesktopFilePath,
            "[Desktop Entry]\nType=Application\nName=Orbit\nGenericName=File Manager\nComment=A fast, modern file manager\n" +
            $"Exec={OrbitExe} %U\nIcon=orbit-file-manager\nTerminal=false\n" +
            "Categories=System;FileTools;FileManager;Utility;\nMimeType=inode/directory;\nKeywords=files;folders;explorer;browser;\nStartupWMClass=orbit\n");
    }

    /// <summary>Adds or removes our FileChooser line in ~/.config/xdg-desktop-portal/portals.conf, keeping the rest.</summary>
    static void EnsurePortalConf(bool on)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PortalConfPath)!);
        string text = File.Exists(PortalConfPath) ? File.ReadAllText(PortalConfPath) : "";
        var lines = text.Replace("\r", "").Split('\n').ToList();
        lines.RemoveAll(l => l.Trim().StartsWith("org.freedesktop.impl.portal.FileChooser=", StringComparison.Ordinal));
        if (on)
        {
            int idx = lines.FindIndex(l => l.Trim() == "[preferred]");
            if (idx < 0)
            {
                if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
                lines.Add("[preferred]");
                idx = lines.Count - 1;
            }
            if (!lines.Any(l => l.Trim().StartsWith("default=", StringComparison.Ordinal)))
                lines.Insert(idx + 1, "default=kde;gtk;");
            idx = lines.FindIndex(l => l.Trim() == "[preferred]");
            lines.Insert(idx + 1, PortalLine + ";");
        }
        while (lines.Count > 0 && lines[0].Trim().Length == 0) lines.RemoveAt(0);
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        string result = string.Join("\n", lines);
        if (!on && (result.Length == 0 || result == "[preferred]\ndefault=kde;gtk;" || result == "[preferred]"))
        {
            TryDelete(PortalConfPath);
            return;
        }
        if (result.Length == 0) { TryDelete(PortalConfPath); return; }
        File.WriteAllText(PortalConfPath, result + "\n");
    }

    public static void RestartPortal()
    {
        RunQuiet("systemctl", "--user", "restart", "xdg-desktop-portal");
        // give the portal a moment so the next browser dialog sees the new backend
        System.Threading.Thread.Sleep(400);
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    static string RunOut(string exe, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return "";
            var outp = p.StandardOutput.ReadToEnd();
            p.WaitForExit(4000);
            return outp ?? "";
        }
        catch { return ""; }
    }

    static void RunQuiet(string exe, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            p?.WaitForExit(4000);
        }
        catch { }
    }
}
