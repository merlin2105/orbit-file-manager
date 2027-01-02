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
    static string PortalConfDir => Path.Combine(ConfigHome, "xdg-desktop-portal");
    static string DbusServicePath => Path.Combine(DataHome, "dbus-1/services/org.freedesktop.impl.portal.desktop.orbit.service");
    static string FileManager1ServicePath => Path.Combine(DataHome, "dbus-1/services/org.freedesktop.FileManager1.service");
    static string DesktopFilePath => Path.Combine(DataHome, "applications", DesktopId);

    /// <summary>True when Orbit is the folder handler and the portal file dialog backend.</summary>
    public static bool IsDefault()
    {
        try
        {
            if (!File.Exists(PortalPath) || !File.Exists(DbusServicePath)) return false;
            if (ConfIn(PortalConfDir) is not { } conf || !File.ReadLines(conf).Any(IsPortalLine)) return false;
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

    // The portal reads one file only: the first it finds, in your folder before the system's, and "<desktop>-portals.conf"
    // before "portals.conf". What that file doesn't list is not looked up elsewhere, so ours has to repeat the desktop's defaults.
    static string[] Desktops => (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").ToLowerInvariant().Split(':', StringSplitOptions.RemoveEmptyEntries);

    static string ConfIn(string dir) =>
        Desktops.Select(d => d + "-portals.conf").Append("portals.conf").Select(n => Path.Combine(dir, n)).FirstOrDefault(File.Exists);

    static IEnumerable<string> SystemConfDirs()
    {
        static string[] Dirs(string variable, string fallback) => (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } v ? v : fallback).Split(':', StringSplitOptions.RemoveEmptyEntries);
        return Dirs("XDG_CONFIG_DIRS", "/etc/xdg").Append("/etc").Append(DataHome).Concat(Dirs("XDG_DATA_DIRS", "/usr/local/share:/usr/share")).Append("/usr/share")
            .Select(d => Path.Combine(d, "xdg-desktop-portal"));
    }

    const string Mark = "# Made by Orbit from the desktop's own defaults ", Kept = "#orbit# ";

    static bool IsPortalLine(string line) => line.Trim().TrimEnd(';') == PortalLine;
    static string Hash(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16];

    /// <summary>"orbit --portal-conf on|off|update" for the install scripts, so they set up the same as the switch in Settings.</summary>
    public static int PortalConf(string mode)
    {
        try
        {
            if (mode != "update") EnsurePortalConf(mode == "on");
            else if (RemoveOldConf()) { EnsurePortalConf(true); RestartPortal(); }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    /// <summary>Earlier versions wrote a file that forced KDE's portals on every desktop. True when it was there.</summary>
    static bool RemoveOldConf()
    {
        var old = Path.Combine(PortalConfDir, "portals.conf");
        if (!File.Exists(old) || File.ReadAllText(old).Trim() is not ("[preferred]\ndefault=kde;gtk;\n" + PortalLine + ";" or "[preferred]\n" + PortalLine + ";\ndefault=kde;gtk;")) return false;
        File.Delete(old);
        return true;
    }

    /// <summary>Makes Orbit the file dialog in the portal configuration, or takes only that back. Everything else stays as it is.</summary>
    static void EnsurePortalConf(bool on)
    {
        RemoveOldConf();
        if (on)
        {
            Directory.CreateDirectory(PortalConfDir);
            if (ConfIn(PortalConfDir) is { } own)
            {
                if (!File.ReadLines(own).Any(IsPortalLine)) File.WriteAllText(own, WithOrbit(File.ReadAllText(own)));
                return;
            }
            if (Desktops.Length > 0) Write(Desktops[0] + "-portals.conf", SystemConfDirs().Select(ConfIn).FirstOrDefault(f => f != null));
            else // installed from outside the desktop (SSH): for every desktop that is there
                foreach (var f in SystemConfDirs().Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*portals.conf")).DistinctBy(Path.GetFileName)) Write(Path.GetFileName(f), f);
            return;

            void Write(string name, string defaults)
            {
                var text = WithOrbit(defaults != null ? File.ReadAllText(defaults) : "");
                File.WriteAllText(Path.Combine(PortalConfDir, name), Mark + Hash(text) + "\n" + text);
            }
        }
        if (!Directory.Exists(PortalConfDir)) return;
        foreach (var file in Directory.GetFiles(PortalConfDir, "*portals.conf"))
        {
            var text = File.ReadAllText(file);
            if (!text.Split('\n').Any(IsPortalLine)) continue;
            if (text.StartsWith(Mark, StringComparison.Ordinal))
            {
                int end = text.IndexOf('\n');
                var body = text[(end + 1)..];
                if (text[Mark.Length..end] == Hash(body)) { File.Delete(file); continue; }
                text = body; // you changed it since: keep that
            }
            File.WriteAllText(file, string.Join('\n', text.Split('\n').Where(l => !IsPortalLine(l)).Select(l => l.StartsWith(Kept, StringComparison.Ordinal) ? l[Kept.Length..] : l)));
        }
    }

    static string WithOrbit(string text)
    {
        var lines = text.Split('\n')
            .Select(l => l.Split('=')[0].Trim() == PortalLine.Split('=')[0] ? Kept + l : l).ToList();
        int at = lines.FindIndex(l => l.Trim() == "[preferred]");
        if (at < 0) { lines.Insert(0, "[preferred]"); at = 0; }
        lines.Insert(at + 1, PortalLine + ";");
        return string.Join('\n', lines);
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
