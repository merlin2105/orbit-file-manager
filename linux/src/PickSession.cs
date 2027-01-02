using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Orbit;

/// <summary>
/// State of a picker window started by the portal backend: `orbit --pick &lt;socket&gt; &lt;base64 json&gt;`.
/// The window shows a small bar with the dialog title and Open/Cancel; once the user confirms, the chosen
/// file URIs are written back over the socket and the picker process exits.
/// </summary>
static class PickSession
{
    public static bool Active, Save, Multiple, Directory;
    /// <summary>Saving or choosing a folder: the files in the list are only context.</summary>
    public static bool FoldersOnly => Active && (Save || Directory);
    public static string SocketPath, Title, AcceptLabel, StartFolder, ProposedName, TestPath;

    public static void Configure(string socket, string payloadB64)
    {
        SocketPath = socket;
        var json = Encoding.UTF8.GetString(Convert.FromBase64String(payloadB64));
        var d = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json) ?? new Dictionary<string, JsonElement>();
        string S(string k) => d.TryGetValue(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        bool B(string k) => d.TryGetValue(k, out var v) && v.ValueKind == JsonValueKind.True;
        Save = B("save");
        Multiple = B("multiple");
        Directory = B("directory");
        Title = S("title");
        AcceptLabel = S("accept");
        StartFolder = S("folder");
        ProposedName = S("name");
        TestPath = S("test");
        Active = true;
    }

    public static void Send(IEnumerable<string> uris)
    {
        var list = uris?.Where(u => !string.IsNullOrEmpty(u)).ToArray() ?? Array.Empty<string>();
        if (list.Length == 0) return;
        try
        {
            using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Connect(new UnixDomainSocketEndPoint(SocketPath));
            using var ns = new NetworkStream(s, true);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { uris = list });
            ns.Write(bytes, 0, bytes.Length);
            ns.WriteByte((byte)'\n');
            ns.Flush();
        }
        catch { }
        Environment.Exit(0);
    }

    public static void Cancel()
    {
        try
        {
            using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Connect(new UnixDomainSocketEndPoint(SocketPath));
            using var ns = new NetworkStream(s, true);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { cancel = true });
            ns.Write(bytes, 0, bytes.Length);
            ns.WriteByte((byte)'\n');
            ns.Flush();
        }
        catch { }
        Environment.Exit(0);
    }
}
