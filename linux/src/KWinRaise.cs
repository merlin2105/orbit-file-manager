using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace Orbit;

/// <summary>
/// Un-minimises and focuses an Orbit window through KWin. Needed on Wayland: an app can't un-minimise itself there,
/// and Avalonia's Wayland backend has an empty Activate(). Does nothing on other desktops.
/// Uses KWin's window runner, not a KWin script: script ids can clash with scripts that are already loaded, and then
/// "run" silently reaches the wrong one.
/// </summary>
static class KWinRaise
{
    const string Dest = "org.kde.KWin";
    const string ActivatePrefix = "0_"; // match ids are "<action>_<window uuid>", 0 = activate

    /// <summary>Waits at most a second, so a busy desktop never holds up the caller.</summary>
    public static Task Raise(string title) => Task.WhenAny(Task.Run(() => Activate(title ?? "")), Task.Delay(1000));

    static async Task Activate(string title)
    {
        var address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
        if (string.IsNullOrEmpty(address)) return;
        try
        {
            using var conn = new DBusConnection(address);
            await conn.ConnectAsync();
            var matches = await conn.CallMethodAsync(Call(conn, "/WindowsRunner", "org.kde.krunner1", "Match", "Orbit"),
                static (m, _) => ReadMatches(m), null);

            // the newest window with this title (KWin appends " <2>" to duplicates), else the newest Orbit window
            string named = null, any = null;
            foreach (var (id, caption) in matches)
            {
                if (!id.StartsWith(ActivatePrefix)) continue;
                int pid = await conn.CallMethodAsync(Call(conn, "/KWin", "org.kde.KWin", "getWindowInfo", id[ActivatePrefix.Length..]),
                    static (m, _) => m.GetBodyReader().ReadDictionaryOfStringToVariantValue().TryGetValue("pid", out var v) ? v.GetInt32() : 0, null);
                if (pid != Environment.ProcessId) continue;
                any = id;
                if (caption.StartsWith(title, StringComparison.Ordinal)) named = id;
            }
            if ((named ?? any) is { } win)
                await conn.CallMethodAsync(Call(conn, "/WindowsRunner", "org.kde.krunner1", "Run", win, ""));
        }
        catch (DBusErrorReplyException) { } // not KWin
        catch (Exception ex) { AppSettings.LogError(ex); }
    }

    /// <summary>a(sssuda{sv}): id, caption, icon, category, relevance, properties.</summary>
    static List<(string Id, string Caption)> ReadMatches(Message m)
    {
        var list = new List<(string, string)>();
        var r = m.GetBodyReader();
        var end = r.ReadArrayStart(DBusType.Struct);
        while (r.HasNext(end))
        {
            r.AlignStruct();
            list.Add((r.ReadString(), r.ReadString()));
            r.ReadString();
            r.ReadUInt32();
            r.ReadDouble();
            r.ReadDictionaryOfStringToVariantValue();
        }
        return list;
    }

    static MessageBuffer Call(DBusConnection conn, string path, string iface, string member, params string[] args)
    {
        using var w = conn.GetMessageWriter();
        w.WriteMethodCallHeader(Dest, path, iface, member, new string('s', args.Length));
        foreach (var a in args) w.WriteString(a);
        return w.CreateMessage();
    }
}
