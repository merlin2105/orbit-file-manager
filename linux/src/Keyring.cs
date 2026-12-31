using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace Orbit;

/// <summary>
/// Saves SMB logins in the Secret Service (GNOME Keyring) with exactly the attributes GVfs looks them up with
/// (protocol=smb, user, server, xdg:schema=org.gnome.keyring.NetworkPassword).
/// KDE's KWallet entries (smb-host:-1) are not read by GVfs, which is why gio asked for the password again
/// after every reboot; with this entry "gio mount smb://…" works silently in Orbit and everywhere else.
/// </summary>
static class Keyring
{
    const string Dest = "org.freedesktop.secrets";
    const string Root = "/org/freedesktop/secrets";
    const string Svc = "org.freedesktop.Secret.Service";
    const string Col = "org.freedesktop.Secret.Collection";

    public static void StoreSmbPassword(string user, string server, string password)
        => _ = StoreSmbPasswordNow(user, server, password);

    public static Task<bool> StoreSmbPasswordNow(string user, string server, string password)
    {
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(server) || string.IsNullOrEmpty(password))
            return Task.FromResult(false);
        return Task.Run(async () =>
        {
            try { return await StoreAsync(user, server.Trim().ToLowerInvariant(), password); }
            catch (Exception ex) { AppSettings.LogError(ex); return false; }
        });
    }

    static async Task<bool> StoreAsync(string user, string server, string password)
    {
        var address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
        if (string.IsNullOrEmpty(address)) return false;
        using var conn = new DBusConnection(address);
        await conn.ConnectAsync();

        // OpenSession("plain", "") -> (session path, output variant)
        string session;
        {
            var w = conn.GetMessageWriter();
            w.WriteMethodCallHeader(Dest, Root, Svc, "OpenSession", "sv");
            w.WriteString("plain");
            w.WriteVariantString("");
            var msg = w.CreateMessage();
            w.Dispose();
            session = await conn.CallMethodAsync(msg, static (m, _) =>
            {
                var r = m.GetBodyReader();
                r.ReadVariantValue();                     // output (empty for "plain")
                return r.ReadObjectPathAsString();        // session object path
            }, null);
        }
        if (string.IsNullOrEmpty(session) || session == "/") return false;

        // ReadAlias("default") -> collection path
        string collection;
        {
            var w = conn.GetMessageWriter();
            w.WriteMethodCallHeader(Dest, Root, Svc, "ReadAlias", "s");
            w.WriteString("default");
            var msg = w.CreateMessage();
            w.Dispose();
            collection = await conn.CallMethodAsync(msg,
                static (m, _) => m.GetBodyReader().ReadObjectPathAsString(), null);
        }
        if (string.IsNullOrEmpty(collection) || collection == "/") return false;

        // CreateItem(properties{ Label, Attributes(a{ss}) }, secret(session, [], password, "text/plain"), replace=true)
        var attrs = new Dictionary<string, string>
        {
            ["user"] = user,
            ["protocol"] = "smb",
            ["server"] = server,
            ["xdg:schema"] = "org.gnome.keyring.NetworkPassword",
        };
        (string item, string prompt) result;
        {
            var w = conn.GetMessageWriter();
            w.WriteMethodCallHeader(Dest, collection, Col, "CreateItem", "a{sv}(oayays)b");
            var props = w.WriteDictionaryStart();
            w.WriteDictionaryEntryStart();
            w.WriteString("org.freedesktop.Secret.Item.Label");
            w.WriteVariantString($"SMB {user}@{server}");
            w.WriteDictionaryEntryStart();
            w.WriteString("org.freedesktop.Secret.Item.Attributes");
            w.WriteSignature("a{ss}");
            var dict = w.WriteDictionaryStart();
            foreach (var kv in attrs)
            {
                w.WriteDictionaryEntryStart();
                w.WriteString(kv.Key);
                w.WriteString(kv.Value);
            }
            w.WriteDictionaryEnd(dict);
            w.WriteDictionaryEnd(props);
            w.WriteStructureStart();
            w.WriteObjectPath(session);
            w.WriteArray(ReadOnlySpan<byte>.Empty);
            w.WriteArray(Encoding.UTF8.GetBytes(password));
            w.WriteString("text/plain");
            w.WriteBool(true);
            var msg = w.CreateMessage();
            w.Dispose();
            result = await conn.CallMethodAsync(msg, static (m, _) =>
            {
                var r = m.GetBodyReader();
                var item = r.ReadObjectPathAsString();
                var prompt = r.ReadObjectPathAsString();
                return (item, prompt);
            }, null);
        }
        // gnome-keyring with an unlocked default collection answers prompt "/" right away.
        return !string.IsNullOrEmpty(result.item) && result.item != "/";
    }
}
