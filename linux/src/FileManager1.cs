using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace Orbit;

/// <summary>
/// Serves org.freedesktop.FileManager1 ("Show in folder" in browsers, download shelves and other apps) so those
/// requests open Orbit instead of Dolphin's background daemon. Orbit takes the bus name over when it starts.
/// </summary>
sealed class FileManager1Service : IPathMethodHandler
{
    public const string BusName = "org.freedesktop.FileManager1";
    const string Interface = "org.freedesktop.FileManager1";

    readonly Action<string[]> show;
    public FileManager1Service(Action<string[]> show) => this.show = show;

    public string Path => "/org/freedesktop/FileManager1";
    public bool HandlesChildPaths => false;

    public ValueTask HandleMethodAsync(MethodContext context)
    {
        var request = context.Request;
        string member = request.MemberAsString;
        if (member is not ("ShowItems" or "ShowFolders" or "ShowItemProperties"))
        {
            context.ReplyUnknownMethodError();
            return default;
        }

        string[] uris = Array.Empty<string>();
        try
        {
            var reader = request.GetBodyReader();
            uris = reader.ReadArrayOfString() ?? uris;
            reader.ReadString(); // startup id, not needed
        }
        catch (Exception ex)
        {
            context.ReplyError(null, ex.Message);
            return default;
        }
        try { show(uris); } catch (Exception ex) { AppSettings.LogError(ex); }
        context.Reply(context.CreateReplyWriter(null).CreateMessage()); // void reply
        return default;
    }
}

static class FileManager1
{
    static DBusConnection keepAlive;

    /// <summary>Gives the org.freedesktop.FileManager1 name away again (Dolphin's daemon can take it over).</summary>
    public static void Stop()
    {
        var c = keepAlive;
        keepAlive = null;
        try { c?.Dispose(); } catch { }
    }

    /// <summary>Registers the service on the session bus; takes the name over from Dolphin's daemon if needed.</summary>
    public static void Start(Action<string[]> show)
    {
        Task.Run(async () =>
        {
            try
            {
                var address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
                if (string.IsNullOrEmpty(address)) return;
                var conn = await Connect(address, show);
                bool ok = await conn.TryRequestNameAsync(FileManager1Service.BusName, RequestNameOptions.ReplaceExisting);
                if (!ok)
                {
                    // Dolphin's daemon still owns the name and won't hand it over: drop our queued request, end the
                    // daemon, then ask again on a fresh connection.
                    conn.Dispose();
                    KillDolphinDaemon();
                    await Task.Delay(700);
                    conn = await Connect(address, show);
                    ok = await conn.TryRequestNameAsync(FileManager1Service.BusName, RequestNameOptions.ReplaceExisting);
                }
                if (ok) keepAlive = conn;
                else
                {
                    conn.Dispose();
                    AppSettings.LogError(new InvalidOperationException("FileManager1: could not take the bus name"));
                }
            }
            catch (Exception ex)
            {
                AppSettings.LogError(ex);
            }
        });
    }

    static async Task<DBusConnection> Connect(string address, Action<string[]> show)
    {
        var conn = new DBusConnection(address);
        await conn.ConnectAsync();
        conn.AddMethodHandler(new FileManager1Service(show));
        return conn;
    }

    static void KillDolphinDaemon()
    {
        try
        {
            var psi = new ProcessStartInfo("pkill") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("^/usr/bin/dolphin[ ]--daemon$");
            using var p = Process.Start(psi);
            p?.WaitForExit(1500);
        }
        catch { }
    }
}
