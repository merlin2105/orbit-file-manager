using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace Orbit;

/// <summary>
/// xdg-desktop-portal backend for the file chooser (org.freedesktop.impl.portal.FileChooser).
/// Apps like the browser ask the portal for an "Open file" dialog and the portal delegates here,
/// so the picker is an Orbit window instead of the desktop's file dialog.
/// </summary>
static class PortalBackend
{
    public const string BusName = "org.freedesktop.impl.portal.desktop.orbit";

    /// <summary>Headless service entry point (orbit --portal); started by D-Bus activation.</summary>
    public static int Run()
    {
        try
        {
            var address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
            if (string.IsNullOrEmpty(address)) return 1;
            var conn = new DBusConnection(address);
            conn.ConnectAsync().GetAwaiter().GetResult();
            conn.AddMethodHandler(new PortalChooserHandler());
            conn.AddMethodHandler(new PortalRequestHandler());
            var ok = conn.TryRequestNameAsync(BusName, RequestNameOptions.ReplaceExisting).GetAwaiter().GetResult();
            if (!ok) return 1;
            conn.DisconnectedAsync().GetAwaiter().GetResult(); // serves until the session bus goes away, then ends with it
            return 0;
        }
        catch (Exception ex)
        {
            AppSettings.LogError(ex);
            return 1;
        }
    }
}

sealed class PortalChooserHandler : IPathMethodHandler
{
    public const string Iface = "org.freedesktop.impl.portal.FileChooser";

    static readonly string Xml = """
<interface name="org.freedesktop.impl.portal.FileChooser">
  <method name="OpenFile">
    <arg type="o" name="handle" direction="in"/>
    <arg type="s" name="app_id" direction="in"/>
    <arg type="s" name="parent_window" direction="in"/>
    <arg type="s" name="title" direction="in"/>
    <arg type="a{sv}" name="options" direction="in"/>
    <arg type="u" name="response" direction="out"/>
    <arg type="a{sv}" name="results" direction="out"/>
  </method>
  <method name="SaveFile">
    <arg type="o" name="handle" direction="in"/>
    <arg type="s" name="app_id" direction="in"/>
    <arg type="s" name="parent_window" direction="in"/>
    <arg type="s" name="title" direction="in"/>
    <arg type="a{sv}" name="options" direction="in"/>
    <arg type="u" name="response" direction="out"/>
    <arg type="a{sv}" name="results" direction="out"/>
  </method>
</interface>
""";

    public string Path => "/org/freedesktop/portal/desktop";
    public bool HandlesChildPaths => false;

    public ValueTask HandleMethodAsync(MethodContext context)
    {
        if (context.IsDBusIntrospectRequest)
        {
            context.ReplyIntrospectXml(new ReadOnlyMemory<byte>[] { Encoding.UTF8.GetBytes(Xml) });
            return default;
        }
        var req = context.Request;
        string member = req.MemberAsString;
        if (member is not ("OpenFile" or "SaveFile"))
        {
            context.ReplyUnknownMethodError();
            return default;
        }
        try
        {
            var r = req.GetBodyReader();
            string handle = r.ReadObjectPathAsString();
            r.ReadString();                 // app_id
            r.ReadString();                 // parent_window
            string title = r.ReadString();
            var options = r.ReadDictionaryOfStringToVariantValue() ?? new Dictionary<string, VariantValue>();
            PortalRequest.Start(context, handle, title, options, member == "SaveFile");
        }
        catch (Exception ex)
        {
            context.ReplyError("org.freedesktop.DBus.Error.Failed", ex.Message);
        }
        return default;
    }
}

/// <summary>org.freedesktop.impl.portal.Request: the portal can Close() a pending picker.</summary>
sealed class PortalRequestHandler : IPathMethodHandler
{
    public const string Iface = "org.freedesktop.impl.portal.Request";

    static readonly string Xml = """
<interface name="org.freedesktop.impl.portal.Request">
  <method name="Close"/>
</interface>
""";

    public string Path => "/org/freedesktop/portal/desktop/request";
    public bool HandlesChildPaths => true;

    public ValueTask HandleMethodAsync(MethodContext context)
    {
        if (context.IsDBusIntrospectRequest)
        {
            context.ReplyIntrospectXml(new ReadOnlyMemory<byte>[] { Encoding.UTF8.GetBytes(Xml) });
            return default;
        }
        var req = context.Request;
        if (req.InterfaceAsString == Iface && req.MemberAsString == "Close")
        {
            PortalRequest.Close(req.PathAsString);
            context.Reply(context.CreateReplyWriter(null).CreateMessage());
            return default;
        }
        context.ReplyUnknownMethodError();
        return default;
    }
}

/// <summary>One pending OpenFile/SaveFile call: launches the Orbit picker and answers the portal when it returns.</summary>
sealed class PortalRequest
{
    static readonly object gate = new();
    static readonly Dictionary<string, PortalRequest> live = new(StringComparer.Ordinal);

    readonly MethodContext context;
    readonly string handle;
    readonly CancellationTokenSource cts = new();
    Process picker;

    PortalRequest(MethodContext context, string handle)
    {
        this.context = context;
        this.handle = handle;
    }

    public static void Start(MethodContext context, string handle, string title, Dictionary<string, VariantValue> options, bool save)
    {
        bool multiple = BoolOpt(options, "multiple");
        bool directory = BoolOpt(options, "directory");
        string accept = StringOpt(options, "accept_label");
        string name = StringOpt(options, "current_name");
        string folder = PathOpt(options, "current_folder") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var req = new PortalRequest(context, handle);
        lock (gate) live[handle] = req;
        context.DisposesAsynchronously = true;
        ThreadPool.QueueUserWorkItem(_ => req.Run(save, title, accept, folder, name, multiple, directory));
    }

    public static void Close(string handle)
    {
        PortalRequest req;
        lock (gate) live.TryGetValue(handle, out req);
        req?.Cancel();
    }

    void Cancel()
    {
        try { cts.Cancel(); } catch { }
        try { picker?.Kill(true); } catch { }
    }

    void Run(bool save, string title, string accept, string folder, string name, bool multiple, bool directory)
    {
        string[] uris = null;
        bool cancelled = true;
        string sockPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"orbit-pick-{Environment.ProcessId}-{Guid.NewGuid():N}.sock");
        try
        {
            using var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            server.Bind(new UnixDomainSocketEndPoint(sockPath));
            server.Listen(1);

            var payload = JsonSerializer.Serialize(new
            {
                save, title, accept, folder, name, multiple, directory,
                test = Environment.GetEnvironmentVariable("ORBIT_PICK_TEST")
            });
            var psi = new ProcessStartInfo(Environment.ProcessPath ?? "orbit")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("--pick");
            psi.ArgumentList.Add(sockPath);
            psi.ArgumentList.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)));
            picker = Process.Start(psi);
            if (picker != null)
            {
                picker.OutputDataReceived += (_, _) => { };
                picker.ErrorDataReceived += (_, _) => { };
                picker.BeginOutputReadLine();
                picker.BeginErrorReadLine();
            }

            // wait for the picker to connect (or for Close())
            while (!cts.IsCancellationRequested)
            {
                if (server.Poll(200_000, SelectMode.SelectRead)) break;
                if (picker is { HasExited: true })
                {
                    // it may have connected right before exiting; give it one short poll
                    if (server.Poll(200, SelectMode.SelectRead)) break;
                    break;
                }
            }
            if (!cts.IsCancellationRequested && server.Poll(0, SelectMode.SelectRead))
            {
                using var client = server.Accept();
                using var ns = new NetworkStream(client, true);
                using var rd = new StreamReader(ns, Encoding.UTF8);
                var line = rd.ReadLine();
                if (!string.IsNullOrEmpty(line))
                {
                    using var doc = JsonDocument.Parse(line);
                    if (doc.RootElement.TryGetProperty("uris", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        uris = arr.EnumerateArray().Select(e => e.GetString()).Where(s => !string.IsNullOrEmpty(s)).ToArray();
                        if (uris.Length > 0) cancelled = false;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppSettings.LogError(ex);
            cancelled = true;
        }
        finally
        {
            try { picker?.Kill(true); } catch { }
            try { File.Delete(sockPath); } catch { }
            lock (gate) live.Remove(handle);
        }
        SendReply(cancelled ? 1u : 0u, uris);
    }

    void SendReply(uint response, string[] uris)
    {
        try
        {
            using var w = context.CreateReplyWriter("ua{sv}");
            w.WriteUInt32(response);
            var results = new Dictionary<string, VariantValue>();
            if (response == 0 && uris != null) results["uris"] = VariantValue.Array(uris);
            w.WriteDictionary(results);
            context.Reply(w.CreateMessage());
        }
        catch (Exception ex)
        {
            AppSettings.LogError(ex);
        }
        try { context.Dispose(); } catch { }
    }

    static bool BoolOpt(Dictionary<string, VariantValue> o, string key)
    {
        try { return o.TryGetValue(key, out var v) && v.Type == VariantValueType.Bool && v.GetBool(); }
        catch { return false; }
    }

    static string StringOpt(Dictionary<string, VariantValue> o, string key)
    {
        try { return o.TryGetValue(key, out var v) && v.Type == VariantValueType.String ? v.GetString() : null; }
        catch { return null; }
    }

    static string PathOpt(Dictionary<string, VariantValue> o, string key)
    {
        try
        {
            if (!o.TryGetValue(key, out var v) || v.Type != VariantValueType.Array) return null;
            var bytes = v.GetArray<byte>();
            int n = Array.IndexOf(bytes, (byte)0);
            if (n < 0) n = bytes.Length;
            return n > 0 ? Encoding.UTF8.GetString(bytes, 0, n) : null;
        }
        catch { return null; }
    }
}
