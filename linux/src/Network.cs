using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Orbit;

/// <summary>A saved server. Passwords are never stored. (Same settings format as the Windows app.)</summary>
public sealed class ServerEntry
{
    public string Name { get; set; }
    public string Protocol { get; set; } = "smb"; // smb | webdav | sftp | gdrive | dropbox | rclone
    public string Host { get; set; }
    public int Port { get; set; }
    public string User { get; set; }
    public string Path { get; set; }
    public bool Https { get; set; } = true;
    public string KeyFile { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string RemoteType { get; set; }

    [JsonIgnore]
    public bool IsCloud => Protocol is "gdrive" or "dropbox" or "rclone";

    [JsonIgnore]
    public string EffectiveRemoteType => CloudMount.RcloneType(Protocol, RemoteType);

    [JsonIgnore]
    public string Location => IsCloud
        ? CloudMount.MountedPath(Host) ?? Path ?? ""
        : Protocol == "sftp"
            ? Sftp.Make(string.IsNullOrWhiteSpace(User) ? Environment.UserName : User, Host, Port > 0 ? Port : 22,
                        string.IsNullOrWhiteSpace(Path) ? "/" : Path)
            : NetMount.UriFor(this);

    [JsonIgnore]
    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name : Protocol switch
    {
        "gdrive" => Host == "orbit-gdrive" ? Loc.T("Google Drive") : $"Google Drive ({Host})",
        "dropbox" => Host == "orbit-dropbox" ? Loc.T("Dropbox") : $"Dropbox ({Host})",
        "rclone" => CloudProviders.DisplayNameFor(RemoteType, Host),
        "sftp" => $"{(string.IsNullOrEmpty(User) ? "" : User + "@")}{Host}",
        "webdav" => Host,
        _ => $"{Host}/{(Path ?? "").Replace('\\', '/').Trim('/')}".TrimEnd('/')
    };

    [JsonIgnore]
    public string Glyph => Protocol switch { "sftp" => "", "webdav" => "", "gdrive" or "dropbox" or "rclone" => "", _ => "" };

    [JsonIgnore]
    public string Badge => CloudProviders.BadgeFor(Protocol, RemoteType);

    public ServerEntry Clone() => (ServerEntry)MemberwiseClone();
}

// =====================================================================
// SMB + WebDAV: mounted by GVfs (the same as Dolphin and Files use), then browsed as ordinary folders
// =====================================================================
public static class NetMount
{
    public static bool IsNetUri(string p) => p != null && (p.StartsWith("smb://", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("dav://", StringComparison.OrdinalIgnoreCase) || p.StartsWith("davs://", StringComparison.OrdinalIgnoreCase));

    static string CleanPath(ServerEntry s) => (s.Path ?? "").Replace('\\', '/').Trim('/');

    public static string UriFor(ServerEntry s)
    {
        var path = CleanPath(s);
        var user = string.IsNullOrWhiteSpace(s.User) ? "" : Uri.EscapeDataString(s.User) + "@";
        if (s.Protocol == "smb") return $"smb://{user}{s.Host}/{path}".TrimEnd('/');
        var scheme = s.Https ? "davs" : "dav";
        var port = s.Port > 0 && s.Port != (s.Https ? 443 : 80) ? ":" + s.Port : "";
        return $"{scheme}://{user}{s.Host}{port}/{path}".TrimEnd('/');
    }

    static string GvfsRoot => System.IO.Path.Combine(Xdg.Runtime, "gvfs");

    /// <summary>The folder GVfs shows a mounted smb:// or dav(s):// location at, or null when it isn't mounted.</summary>
    public static string LocalPathFor(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) return null;
        var host = u.Host.ToLowerInvariant();
        var parts = Uri.UnescapeDataString(u.AbsolutePath).Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        string[] mounts;
        try { mounts = Directory.Exists(GvfsRoot) ? Directory.GetDirectories(GvfsRoot) : Array.Empty<string>(); } catch { return null; }
        if (u.Scheme == "smb")
        {
            if (parts.Length == 0) return null;
            var share = parts[0].ToLowerInvariant();
            foreach (var m in mounts)
            {
                var n = System.IO.Path.GetFileName(m).ToLowerInvariant();
                if (n.StartsWith("smb-share:") && Field(n, "server") == host && Field(n, "share") == share)
                    return parts.Length > 1 ? System.IO.Path.Combine(new[] { m }.Concat(parts.Skip(1)).ToArray()) : m;
            }
        }
        else
        {
            foreach (var m in mounts)
            {
                var n = System.IO.Path.GetFileName(m).ToLowerInvariant();
                var port = u.Port > 0 && u.Port != (u.Scheme == "davs" ? 443 : 80) ? u.Port.ToString() : null;
                if (!n.StartsWith("dav:") || Field(n, "host") != host || Field(n, "port") != port) continue;
                var prefix = (Field(n, "prefix") ?? "").Trim('/');
                var rest = string.Join('/', parts);
                if (prefix.Length > 0)
                {
                    if (!(rest + "/").StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)) continue;
                    rest = rest[prefix.Length..].Trim('/');
                }
                return rest.Length > 0 ? System.IO.Path.Combine(m, rest) : m;
            }
        }
        return null;
    }

    /// <summary>One value of a GVfs mount name like "smb-share:server=nas,share=photos,user=me".</summary>
    static string Field(string mount, string key)
    {
        var hit = mount[(mount.IndexOf(':') + 1)..].Split(',').FirstOrDefault(f => f.StartsWith(key + "=", StringComparison.Ordinal));
        return hit == null ? null : Uri.UnescapeDataString(hit[(key.Length + 1)..]);
    }

    /// <summary>The address with this user name in it: gio only asks for a user when the address has none.</summary>
    public static string WithUser(string uri, string user)
    {
        if (string.IsNullOrWhiteSpace(user)) return uri;
        int start = uri.IndexOf("://", StringComparison.Ordinal) + 3, end = uri.IndexOf('/', start);
        if (end < 0) end = uri.Length;
        var host = uri[start..end];
        return uri[..start] + Uri.EscapeDataString(user) + "@" + host[(host.LastIndexOf('@') + 1)..] + uri[end..];
    }

    public static bool HaveGio => IconService.Which("gio") != null;

    /// <summary>Mounts with gio. Returns (path, null) on success, (null, "") when a password is needed, else (null, error).</summary>
    public static async Task<(string path, string error)> Connect(string uri, string user, string password)
    {
        var existing = LocalPathFor(uri);
        if (existing != null && Directory.Exists(existing)) return (existing, null);
        if (!HaveGio) return (null, "Opening network shares needs GVfs (the gio command and gvfs-smb / gvfs-dav). Install them with your package manager.");
        var root = MountRoot(uri);
        // Guest shares work without a password; otherwise gio asks for one.
        var (code, output) = await GioMount(root, string.IsNullOrEmpty(user) ? Environment.UserName : user, password);
        var path = LocalPathFor(uri);
        if (path != null && Directory.Exists(path)) return (path, null);
        if (code == 0 && path == null) path = LocalPathFor(uri);
        if (path != null) return (path, null);
        if (code == LoginRefused) return (null, "");
        var msg = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .LastOrDefault(l => !l.EndsWith(':') && !l.Contains("[")) ?? "";
        if (password == null && (msg.Contains("anonymous", StringComparison.OrdinalIgnoreCase) || msg.Contains("denied", StringComparison.OrdinalIgnoreCase) ||
                                 msg.Contains("password", StringComparison.OrdinalIgnoreCase) || msg.Contains("Permission", StringComparison.OrdinalIgnoreCase) || code != 0))
            return (null, "");
        return (null, msg.Length > 0 ? msg.Replace("gio: ", "") : "The server didn't accept the connection.");
    }

    /// <summary>smb://host/share/folder → smb://host/share (gio mounts whole shares).</summary>
    static string MountRoot(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || u.Scheme != "smb") return uri;
        var parts = u.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var auth = u.UserInfo.Length > 0 ? u.UserInfo + "@" : "";
        return parts.Length == 0 ? uri : $"smb://{auth}{u.Authority}/{parts[0]}";
    }

    public static async void Disconnect(ServerEntry s)
    {
        try { await Gio(new[] { "mount", "-u", MountRoot(UriFor(s)) }); } catch { }
    }

    const int LoginRefused = -2;

    /// <summary>Runs "gio mount" and answers what it really asks for: SMB wants user, domain and password, WebDAV no domain,
    /// and the user only when the address has none. Asked for the password (again), the login is missing or wrong.</summary>
    static async Task<(int, string)> GioMount(string uri, string user, string password)
    {
        var psi = new ProcessStartInfo("gio") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.Environment["LC_ALL"] = "C"; // the questions in English
        foreach (var a in password == null ? new[] { "mount", "-a", uri } : new[] { "mount", uri }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var e = p.StandardError.ReadToEndAsync();
        var o = new System.Text.StringBuilder();
        var buf = new char[1024];
        bool answered = false;
        using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(40));
        try
        {
            for (int n; (n = await p.StandardOutput.ReadAsync(buf, cts.Token)) > 0;)
            {
                o.Append(buf, 0, n);
                var text = o.ToString();
                var question = text[(text.LastIndexOf('\n') + 1)..];
                if (!question.EndsWith(": ")) continue;
                string answer = null;
                if (password != null && question.StartsWith("User")) answer = user;
                else if (password != null && question.StartsWith("Domain")) answer = "WORKGROUP";
                else if (password != null && !answered && question.StartsWith("Password")) { answer = password; answered = true; }
                if (answer == null)
                {
                    try { p.Kill(true); } catch { }
                    bool login = question.StartsWith("User") || question.StartsWith("Domain") || question.StartsWith("Password");
                    return login ? (LoginRefused, "") : (-1, text[..^question.Length]); // e.g. an untrusted certificate
                }
                await p.StandardInput.WriteAsync(answer + "\n");
                await p.StandardInput.FlushAsync();
                o.Append('\n');
            }
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } return (-1, "The server took too long to respond."); }
        catch (IOException) { } // gio ended while we answered
        return (p.HasExited ? p.ExitCode : -1, o + "\n" + await e);
    }

    static async Task<(int, string)> Gio(string[] args)
    {
        var psi = new ProcessStartInfo("gio") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(40));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } return (-1, "The server took too long to respond."); }
        return (p.ExitCode, (await o) + "\n" + (await e));
    }
}

// =====================================================================
// Cloud storage: sync folders made by desktop clients (Dropbox, Insync, onedrive, Nextcloud…) and GNOME Online Accounts
// =====================================================================
public static class CloudFolders
{
    public sealed record Cloud(string Name, string Path, string Glyph);

    public static List<Cloud> Detect()
    {
        var list = new List<Cloud>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string name, string path, string glyph = "")
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
                path = System.IO.Path.GetFullPath(path).TrimEnd('/');
                if (path.Length == 0) path = "/";
                if (seen.Add(path)) list.Add(new Cloud(name, path, glyph));
            }
            catch { }
        }
        var home = Xdg.Home;

        Add("OneDrive", System.IO.Path.Combine(home, "OneDrive"));
        foreach (var n in new[] { Loc.T("Google Drive"), "GoogleDrive", "My Drive", "gdrive" }) Add(Loc.T("Google Drive"), System.IO.Path.Combine(home, n));

        // Dropbox writes its folder locations to ~/.dropbox/info.json
        try
        {
            var info = System.IO.Path.Combine(home, ".dropbox", "info.json");
            if (File.Exists(info))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(info));
                foreach (var acct in doc.RootElement.EnumerateObject())
                    if (acct.Value.ValueKind == JsonValueKind.Object && acct.Value.TryGetProperty("path", out var p))
                        Add(acct.Name == "business" ? "Dropbox (Business)" : Loc.T("Dropbox"), p.GetString());
            }
        }
        catch { }
        Add(Loc.T("Dropbox"), System.IO.Path.Combine(home, Loc.T("Dropbox")));
        Add("Nextcloud", System.IO.Path.Combine(home, "Nextcloud"));
        Add("ownCloud", System.IO.Path.Combine(home, "ownCloud"));
        Add("MEGA", System.IO.Path.Combine(home, "MEGA"));
        Add("pCloud", System.IO.Path.Combine(home, "pCloudDrive"));
        Add("iCloud Drive", System.IO.Path.Combine(home, "iCloudDrive"));

        // Google Drive added in GNOME Online Accounts appears as a GVfs mount
        try
        {
            var gvfs = System.IO.Path.Combine(Xdg.Runtime, "gvfs");
            if (Directory.Exists(gvfs))
                foreach (var d in Directory.GetDirectories(gvfs, "google-drive:*"))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(System.IO.Path.GetFileName(d), "user=([^,]+)");
                    Add(m.Success ? $"Google Drive ({m.Groups[1].Value})" : Loc.T("Google Drive"), d);
                }
        }
        catch { }
        return list;
    }
}

// =====================================================================
// SFTP over SSH (SSH.NET). Locations look like  sftp://user@host:22/home/user
// =====================================================================
public sealed class SftpNotConnectedException : Exception
{
    public SftpNotConnectedException(string key) : base($"Not connected to {key}") { Key = key; }
    public string Key { get; }
}

public static class Sftp
{
    public sealed record Loc(string User, string Host, int Port, string Path)
    {
        public string Key => $"{User}@{Host}:{Port}";
    }

    static readonly ConcurrentDictionary<string, SftpClient> clients = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsSftp(string p) => p != null && p.StartsWith("sftp://", StringComparison.OrdinalIgnoreCase);

    public static string Make(string user, string host, int port, string path)
    {
        if (string.IsNullOrEmpty(path)) path = "/";
        if (!path.StartsWith('/')) path = "/" + path;
        return $"sftp://{(string.IsNullOrEmpty(user) ? "" : user + "@")}{host}:{port}{path}";
    }

    public static Loc Parse(string url)
    {
        var rest = url.Substring("sftp://".Length);
        int slash = rest.IndexOf('/');
        var auth = slash < 0 ? rest : rest[..slash];
        var path = slash < 0 ? "/" : rest[slash..];
        string user = "";
        int at = auth.LastIndexOf('@');
        if (at >= 0) { user = auth[..at]; auth = auth[(at + 1)..]; }
        if (user.Length == 0) user = Environment.UserName;
        int port = 22;
        int colon = auth.LastIndexOf(':');
        if (colon > 0 && !auth.EndsWith(']') && int.TryParse(auth[(colon + 1)..], out var pp)) { port = pp; auth = auth[..colon]; }
        if (path.Length > 1) path = path.TrimEnd('/');
        return new Loc(user, auth, port, path);
    }

    public static string Normalize(string url)
    {
        var l = Parse(url);
        return Make(l.User, l.Host, l.Port, l.Path);
    }

    public static string Combine(string url, string name) => url.TrimEnd('/') + "/" + name;

    public static string ParentOf(string url)
    {
        var l = Parse(url);
        if (l.Path == "/") return null;
        int i = l.Path.LastIndexOf('/');
        return Make(l.User, l.Host, l.Port, i <= 0 ? "/" : l.Path[..i]);
    }

    public static string NameOf(string url)
    {
        var l = Parse(url);
        if (l.Path == "/") return l.Host;
        return l.Path[(l.Path.LastIndexOf('/') + 1)..];
    }

    public static bool IsConnected(string url) =>
        clients.TryGetValue(Parse(url).Key, out var c) && c.IsConnected;

    static SftpClient Client(Loc l)
    {
        if (clients.TryGetValue(l.Key, out var c) && c.IsConnected) return c;
        throw new SftpNotConnectedException(l.Key);
    }

    /// <summary>
    /// Connects using SSH keys (the entry's key file, or ~/.ssh/id_*) and/or the password.
    /// <paramref name="trustHost"/> decides whether an unknown/changed host key is accepted.
    /// Throws SshAuthenticationException when credentials are needed or wrong.
    /// </summary>
    public static void Connect(ServerEntry s, string password, Func<string, string, bool> trustHost)
    {
        int port = s.Port > 0 ? s.Port : 22;
        var user = string.IsNullOrWhiteSpace(s.User) ? Environment.UserName : s.User;
        var key = $"{user}@{s.Host}:{port}";
        var methods = new List<AuthenticationMethod>();

        var keyFiles = new List<IPrivateKeySource>();
        var candidates = !string.IsNullOrWhiteSpace(s.KeyFile)
            ? new[] { s.KeyFile.StartsWith("~/") ? System.IO.Path.Combine(Xdg.Home, s.KeyFile[2..]) : s.KeyFile }
            : new[] { "id_ed25519", "id_ecdsa", "id_rsa" }.Select(n => System.IO.Path.Combine(Xdg.Home, ".ssh", n)).ToArray();
        foreach (var f in candidates.Where(File.Exists))
        {
            try { keyFiles.Add(new PrivateKeyFile(f)); }
            catch
            {
                if (!string.IsNullOrEmpty(password))
                    try { keyFiles.Add(new PrivateKeyFile(f, password)); } catch { }
            }
        }
        if (keyFiles.Count > 0) methods.Add(new PrivateKeyAuthenticationMethod(user, keyFiles.ToArray()));

        if (!string.IsNullOrEmpty(password))
        {
            methods.Add(new PasswordAuthenticationMethod(user, password));
            var kb = new KeyboardInteractiveAuthenticationMethod(user);
            kb.AuthenticationPrompt += (_, e) =>
            {
                foreach (var p in e.Prompts)
                    if (p.Request.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0) p.Response = password;
            };
            methods.Add(kb);
        }
        if (methods.Count == 0) methods.Add(new NoneAuthenticationMethod(user));

        var ci = new ConnectionInfo(s.Host, port, user, methods.ToArray()) { Timeout = TimeSpan.FromSeconds(15) };
        var c = new SftpClient(ci) { OperationTimeout = TimeSpan.FromSeconds(60) };
        c.HostKeyReceived += (_, e) => e.CanTrust = trustHost($"[{s.Host}]:{port}", $"{e.HostKeyName} SHA256:{e.FingerPrintSHA256}");
        try
        {
            c.Connect();
        }
        catch
        {
            c.Dispose();
            throw;
        }
        if (clients.TryRemove(key, out var old)) { try { old.Dispose(); } catch { } }
        clients[key] = c;
    }

    public static void Disconnect(string url)
    {
        if (clients.TryRemove(Parse(url).Key, out var c))
        {
            try { c.Disconnect(); c.Dispose(); } catch { }
        }
    }

    public static void DisconnectAll()
    {
        foreach (var k in clients.Keys.ToList())
            if (clients.TryRemove(k, out var c)) { try { c.Dispose(); } catch { } }
    }

    public static string HomeOf(string url)
    {
        var l = Parse(url);
        var c = Client(l);
        lock (c) return Make(l.User, l.Host, l.Port, c.WorkingDirectory ?? "/");
    }

    public static List<FileItem> List(string url)
    {
        var l = Parse(url);
        var c = Client(l);
        var list = new List<FileItem>();
        lock (c)
        {
            foreach (var f in c.ListDirectory(l.Path))
            {
                if (f.Name == "." || f.Name == "..") continue;
                bool dir = f.IsDirectory;
                long size = f.Length;
                var mod = f.LastWriteTime;
                if (f.IsSymbolicLink)
                {
                    try { var a = c.GetAttributes(f.FullName); dir = a.IsDirectory; size = a.Size; mod = a.LastWriteTime; } catch { }
                }
                list.Add(FileItem.Remote(Combine(url, f.Name), f.Name, dir, size, mod));
            }
        }
        return list;
    }

    public static bool Exists(string url)
    {
        var l = Parse(url);
        var c = Client(l);
        lock (c) return c.Exists(l.Path);
    }

    public static void CreateDirectory(string url)
    {
        var l = Parse(url);
        var c = Client(l);
        lock (c) c.CreateDirectory(l.Path);
    }

    public static void CreateFile(string url)
    {
        var l = Parse(url);
        var c = Client(l);
        lock (c) using (c.Create(l.Path)) { }
    }

    public static void Rename(string url, string newUrl)
    {
        var l = Parse(url);
        var c = Client(l);
        lock (c) Raw(c, "RequestRename", l.Path, Parse(newUrl).Path);
    }

    public static void Delete(string url)
    {
        var l = Parse(url);
        var c = Client(l);
        lock (c) DeleteRec(c, l.Path);
    }

    static void DeleteRec(SftpClient c, string path)
    {
        var a = (Renci.SshNet.Sftp.SftpFileAttributes)Raw(c, "RequestLStat", path);
        if (a.IsDirectory && !a.IsSymbolicLink)
        {
            foreach (var f in c.ListDirectory(path).ToList())
            {
                if (f.Name is "." or "..") continue;
                DeleteRec(c, path.TrimEnd('/') + "/" + f.Name);
            }
            Raw(c, "RequestRmDir", path);
        }
        else Raw(c, "RequestRemove", path);
    }

    /// <summary>Sends an SFTP request for exactly this path. SSH.NET's own DeleteFile, RenameFile and GetAttributes first
    /// resolve symbolic links, so they would delete or rename what a link points to instead of the link.</summary>
    static object Raw(SftpClient c, string request, params object[] args)
    {
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var session = typeof(SftpClient).GetField("_sftpSession", any)?.GetValue(c) ?? throw new SshConnectionException("Client not connected.");
        var method = session.GetType().GetMethod(request, any, args.Select(a => a.GetType()).ToArray()) ?? throw new NotSupportedException(request);
        try { return method.Invoke(session, args); }
        catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex.InnerException);
            throw;
        }
    }

    /// <summary>Names (relative to the remote folder) of files an upload would overwrite, including those inside folders.</summary>
    public static List<string> Clashes(IEnumerable<string> localPaths, string remoteDirUrl)
    {
        var l = Parse(remoteDirUrl);
        var c = Client(l);
        var found = new List<string>();
        lock (c) Walk(localPaths, l.Path, "");
        return found;

        void Walk(IEnumerable<string> locals, string remoteDir, string prefix)
        {
            var there = c.ListDirectory(remoteDir).ToDictionary(f => f.Name, f => f);
            foreach (var p in locals)
            {
                var name = System.IO.Path.GetFileName(p.TrimEnd('/'));
                if (!there.TryGetValue(name, out var r)) continue;
                bool remoteIsDir = r.IsDirectory;
                if (r.IsSymbolicLink) { try { remoteIsDir = c.GetAttributes(r.FullName).IsDirectory; } catch { } }
                if (remoteIsDir && Directory.Exists(p)) Walk(Directory.EnumerateFileSystemEntries(p), remoteDir.TrimEnd('/') + "/" + name, prefix + name + "/");
                else found.Add(prefix + name);
            }
        }
    }

    /// <summary>Download a file or folder (recursively) to a local path.</summary>
    public static void Download(string url, string localPath)
    {
        var l = Parse(url);
        var c = Client(l);
        lock (c) DownloadRec(c, l.Path, localPath);
    }

    static void DownloadRec(SftpClient c, string remote, string local)
    {
        var a = c.GetAttributes(remote);
        if (a.IsDirectory)
        {
            Directory.CreateDirectory(local);
            foreach (var f in c.ListDirectory(remote).ToList())
            {
                if (f.Name is "." or "..") continue;
                DownloadRec(c, f.FullName, System.IO.Path.Combine(local, SafeLocalName(f.Name)));
            }
        }
        else
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(local)!);
            using var fs = File.Create(local);
            c.DownloadFile(remote, fs);
        }
    }

    /// <summary>Upload a local file or folder (recursively) into a remote directory.</summary>
    public static void Upload(string localPath, string remoteDirUrl)
    {
        var l = Parse(remoteDirUrl);
        var c = Client(l);
        lock (c) UploadRec(c, localPath, l.Path.TrimEnd('/') + "/" + System.IO.Path.GetFileName(localPath.TrimEnd('/')));
    }

    /// <summary>Overwrite one remote file with a local file (used to save edits back).</summary>
    public static void UploadFileTo(string localFile, string remoteFileUrl)
    {
        var l = Parse(remoteFileUrl);
        var c = Client(l);
        lock (c)
        {
            using var fs = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            PutFile(c, fs, l.Path);
        }
    }

    /// <summary>Uploads next to the target and puts the file in place once it is complete, so a broken connection leaves the
    /// old file as it was. Writes directly where that isn't possible (folder not writable, file of another owner).</summary>
    static void PutFile(SftpClient c, Stream fs, string path)
    {
        path = (string)Raw(c, "GetCanonicalPath", path); // a link keeps pointing to its file
        Renci.SshNet.Sftp.SftpFileAttributes old = null;
        try { old = (Renci.SshNet.Sftp.SftpFileAttributes)Raw(c, "RequestLStat", path); } catch (SftpPathNotFoundException) { }
        var tmp = path + ".orbit-part";
        bool aside = old == null || old.IsRegularFile;
        if (aside)
        {
            if (old != null) c.Open(path, FileMode.Open, FileAccess.Write).Dispose(); // a write-protected file stays protected
            try
            {
                Drop(tmp); // left over from a broken connection
                c.Open(tmp, FileMode.CreateNew, FileAccess.Write).Dispose();
                if (old != null) aside = TakeRights(c, tmp, old);
            }
            catch (Exception ex) when (Refused(ex)) { aside = false; }
            if (!aside) Drop(tmp);
        }
        if (!aside) { c.UploadFile(fs, path, true); return; }
        try
        {
            c.UploadFile(fs, tmp, true);
            try { Raw(c, "RequestPosixRename", tmp, path); return; }
            catch (Exception ex) when (ex is NotSupportedException || Refused(ex)) { }
            if (old == null) { Raw(c, "RequestRename", tmp, path); return; }
            // no replacing rename on this server: the old file steps aside and comes back if the new one can't take its place
            var backup = path + ".orbit-old";
            for (int i = 2; c.Exists(backup); i++) backup = $"{path}.{i}.orbit-old";
            Raw(c, "RequestRename", path, backup);
            try { Raw(c, "RequestRename", tmp, path); }
            catch { Raw(c, "RequestRename", backup, path); throw; }
            Drop(backup);
        }
        catch { Drop(tmp); throw; }

        static bool Refused(Exception ex) => ex is SshException and not SshConnectionException and not SshOperationTimeoutException;
        void Drop(string p) { try { Raw(c, "RequestRemove", p); } catch { } }
    }

    /// <summary>Gives the new file the permissions and group of the old one; false when it can't get the same owner and rights.</summary>
    static bool TakeRights(SftpClient c, string file, Renci.SshNet.Sftp.SftpFileAttributes old)
    {
        var a = c.GetAttributes(file);
        if (a.UserId != old.UserId) return false;
        a.GroupId = old.GroupId;
        (a.OwnerCanRead, a.OwnerCanWrite, a.OwnerCanExecute) = (old.OwnerCanRead, old.OwnerCanWrite, old.OwnerCanExecute);
        (a.GroupCanRead, a.GroupCanWrite, a.GroupCanExecute) = (old.GroupCanRead, old.GroupCanWrite, old.GroupCanExecute);
        (a.OthersCanRead, a.OthersCanWrite, a.OthersCanExecute) = (old.OthersCanRead, old.OthersCanWrite, old.OthersCanExecute);
        c.SetAttributes(file, a);
        return true;
    }

    static void UploadRec(SftpClient c, string local, string remote)
    {
        if (Directory.Exists(local))
        {
            if (!c.Exists(remote)) c.CreateDirectory(remote);
            foreach (var e in Directory.EnumerateFileSystemEntries(local))
                UploadRec(c, e, remote.TrimEnd('/') + "/" + System.IO.Path.GetFileName(e));
        }
        else
        {
            using var fs = File.OpenRead(local);
            PutFile(c, fs, remote);
        }
    }

    public static string SafeLocalName(string name)
    {
        foreach (var ch in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        return name;
    }

    public static string TempPathFor(string url)
    {
        var l = Parse(url);
        var parts = l.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(SafeLocalName);
        return System.IO.Path.Combine(new[] { PrivateTemp.Root, "sftp", SafeLocalName($"{l.User}@{l.Host}_{l.Port}") }.Concat(parts).ToArray());
    }

    /// <summary>The server address a local copy made by <see cref="TempPathFor"/> belongs to.</summary>
    public static string UrlOfTemp(string local)
    {
        var rest = System.IO.Path.GetRelativePath(System.IO.Path.Combine(PrivateTemp.Root, "sftp"), local);
        int slash = rest.IndexOf('/');
        int port = rest.LastIndexOf('_', slash);
        return "sftp://" + rest[..port] + ":" + rest[(port + 1)..];
    }

    public static string Describe(Exception ex) => ex switch
    {
        SftpNotConnectedException => "Not connected to this server.",
        SshAuthenticationException => "The server rejected the username, password or key.",
        SftpPathNotFoundException => "That folder doesn't exist on the server.",
        SftpPermissionDeniedException => "You don't have permission to do that on the server.",
        SshConnectionException => "The connection to the server was lost.",
        SshOperationTimeoutException => "The server took too long to respond.",
        System.Net.Sockets.SocketException se => "Couldn't reach the server: " + se.Message,
        AggregateException ae when ae.InnerException != null => Describe(ae.InnerException),
        _ => ex.Message
    };
}

// =====================================================================
// Cloud storage catalog & rclone remotes (mounted as folders via rclone + FUSE).
// Signing in happens in the provider's own page or rclone's interactive CLI — Orbit never sees passwords.
// =====================================================================
public enum CloudAuthKind
{
    BrowserOAuth,
    OAuthWithClientIdHint,
    Interactive
}

public sealed record CloudRemote(string Name, string Type);

public sealed record CloudBackendInfo(string Type, string Description);

public sealed record CloudProvider(
    string Type,
    string Name,
    string Badge,
    string DefaultProfile,
    CloudAuthKind Auth,
    string[] SyncMatch,
    string DownloadUrl,
    string DownloadLabel,
    string ConsoleUrl,
    string ConsoleLabel,
    string DocsUrl,
    string Summary,
    string Steps,
    string DesktopInstallCmd = null,
    string DesktopInstallHint = null);

public static class CloudProviders
{
    public static readonly CloudProvider[] Curated =
    {
        new("drive", "Google Drive", "DRIVE", "orbit-gdrive", CloudAuthKind.OAuthWithClientIdHint,
            new[] { "Google Drive" },
            "https://support.google.com/drive/answer/10838124", "Ways to sync Google Drive",
            "https://console.cloud.google.com/apis/library/drive.googleapis.com", "Google Cloud Console",
            "https://rclone.org/drive/#making-your-own-client-id",
            "Connect Google Drive via rclone. For reliable access without 403 rate limits, use your own OAuth Desktop client ID.",
            "1. Open Google Cloud Console, create a project and enable Google Drive API.\n2. Under Google Auth Platform choose External and add your Google account as a test user.\n3. Create an OAuth Client ID of type Desktop app.\n4. Click Set up in terminal to paste Client ID and secret, or click Sign in & mount for an existing profile.",
            null, null),
        new("dropbox", "Dropbox", "DROPBOX", "orbit-dropbox", CloudAuthKind.BrowserOAuth,
            new[] { "Dropbox" },
            "https://www.dropbox.com/install-linux", "Get Dropbox for Linux",
            null, null,
            "https://rclone.org/dropbox/",
            "Connect Dropbox with one-click browser sign-in via rclone, or use the Linux desktop app (~/Dropbox is detected automatically).",
            "1. Click Sign in & mount — your browser opens Dropbox's login page.\n2. Approve access and close the tab.\n3. Optional desktop app: download the Linux package from dropbox.com or install dropbox via your package manager.",
            null, null),
        new("onedrive", "Microsoft OneDrive", "ONEDRIVE", "orbit-onedrive", CloudAuthKind.BrowserOAuth,
            new[] { "OneDrive" },
            "https://abraunegg.github.io/", "OneDrive Linux client",
            null, null,
            "https://rclone.org/onedrive/",
            "Connect personal or Microsoft 365 OneDrive via browser login, or sync locally to ~/OneDrive.",
            "1. Click Sign in & mount to open Microsoft's sign-in page in your browser.\n2. Or run Set up in terminal to choose Personal / Business / SharePoint.\n3. Optional local sync: install the community onedrive client (~/OneDrive is picked up automatically).",
            PackageInstallCmd("onedrive"), "Optional Linux sync client"),
        new("pcloud", "pCloud", "PCLOUD", "orbit-pcloud", CloudAuthKind.BrowserOAuth,
            new[] { "pCloud" },
            "https://www.pcloud.com/how-to-install-pcloud-drive-linux.html", "pCloud for Linux",
            null, null,
            "https://rclone.org/pcloud/",
            "Use pCloud via the official desktop app (~/pCloudDrive is detected automatically) or mount it with rclone.",
            "1. rclone: Click Sign in & mount and approve access in your browser (EU and US accounts are supported).\n2. Desktop app (Linux): Download the pCloud AppImage from pcloud.com, make it executable and launch it — Orbit automatically lists ~/pCloudDrive under Network.\n3. Note: AppImages need FUSE 2 (fuse2 / libfuse2). On Arch/CachyOS, pcloud-drive is also available via AUR.",
            "chmod +x ~/Downloads/pcloud && ~/Downloads/pcloud", "Launch downloaded pCloud AppImage"),
        new("mega", "MEGA", "MEGA", "orbit-mega", CloudAuthKind.Interactive,
            new[] { "MEGA" },
            "https://mega.io/desktop", "MEGAsync for Linux",
            null, null,
            "https://rclone.org/mega/",
            "Connect MEGA using your email, password and optional 2FA code, or install MEGAsync (~/MEGA is detected automatically).",
            "1. Click Set up in terminal — rclone asks for your MEGA email, password and 2FA code (if enabled).\n2. Enter n (new remote), the profile name below, and storage type mega.\n3. Optional desktop app: download MEGAsync from mega.io/desktop.",
            null, null),
        new("protondrive", "Proton Drive", "PROTON", "orbit-proton", CloudAuthKind.Interactive,
            new[] { "Proton" },
            "https://proton.me/drive/download", "Proton Drive info",
            null, null,
            "https://rclone.org/protondrive/",
            "Connect Proton Drive interactively via rclone (email, password and 2FA).",
            "1. Click Set up in terminal and enter n (new remote), the profile name below, and storage type protondrive.\n2. Sign in with your Proton username, password and 2FA code (or mailbox password if two-password mode is enabled).\n3. Note: Proton Drive in rclone is marked beta — refresh or re-auth if a session expires.",
            null, null),
        new("box", "Box", "BOX", "orbit-box", CloudAuthKind.BrowserOAuth,
            new[] { "Box" },
            null, null,
            null, null,
            "https://rclone.org/box/",
            "Connect Box with browser OAuth via rclone.",
            "1. Click Sign in & mount to open Box's sign-in page in your browser.\n2. Approve access — Orbit mounts Box as a folder while running.",
            null, null),
        new("iclouddrive", "iCloud Drive", "ICLOUD", "orbit-icloud", CloudAuthKind.Interactive,
            new[] { "iCloud" },
            null, null,
            null, null,
            "https://rclone.org/iclouddrive/",
            "Connect Apple iCloud Drive interactively via rclone (Apple ID, password and 2FA trust token).",
            "1. Click Set up in terminal and enter n (new remote), the profile name below, and storage type iclouddrive.\n2. Enter your Apple ID, password and the 2FA code sent to your Apple device.\n3. Note: Apple trust tokens expire after about 30 days and must be renewed with rclone config reconnect.",
            null, null),
        new("filen", "Filen", "FILEN", "orbit-filen", CloudAuthKind.Interactive,
            new[] { "Filen" },
            "https://filen.io/products/desktop", "Filen desktop app",
            null, null,
            "https://rclone.org/filen/",
            "End-to-end encrypted cloud storage. Requires interactive login via rclone (email, password, 2FA / API key).",
            "1. Click Set up in terminal and enter n (new remote), the profile name below, and storage type filen.\n2. Enter your Filen email, password and 2FA code when prompted.\n3. Optional: install the Filen Linux desktop app from filen.io.",
            null, null),
        new("internxt", "Internxt", "INTERNXT", "orbit-internxt", CloudAuthKind.Interactive,
            new[] { "Internxt" },
            "https://internxt.com/drive", "Internxt desktop app",
            null, null,
            "https://rclone.org/internxt/",
            "Privacy-focused cloud storage, configured interactively with email, password and optional 2FA.",
            "1. Click Set up in terminal and enter n (new remote), the profile name below, and storage type internxt.\n2. Follow the prompts for your Internxt credentials and 2FA code.",
            null, null),
        new("koofr", "Koofr", "KOOFR", "orbit-koofr", CloudAuthKind.Interactive,
            new[] { "Koofr" },
            "https://koofr.eu/desktop-apps/", "Koofr desktop app",
            null, null,
            "https://rclone.org/koofr/",
            "EU cloud storage. Requires an app-specific password generated in Koofr's web settings.",
            "1. In Koofr web UI open Preferences › Password › App passwords and generate a new password.\n2. Click Set up in terminal and enter n (new remote), the profile name below, and storage type koofr.\n3. Enter your email and the generated app password (not your main password).",
            null, null),
        new("jottacloud", "Jottacloud", "JOTTA", "orbit-jottacloud", CloudAuthKind.Interactive,
            new[] { "Jottacloud" },
            "https://www.jottacloud.com/", "Jottacloud website",
            null, null,
            "https://rclone.org/jottacloud/",
            "Norwegian cloud storage. Configured interactively with a one-time personal login token.",
            "1. In Jottacloud web settings create a Personal login token.\n2. Click Set up in terminal and enter n (new remote), the profile name below, and storage type jottacloud.\n3. Choose standard authentication and paste the token.",
            null, null),
        new("kdrive", "Infomaniak kDrive", "KDRIVE", "orbit-kdrive", CloudAuthKind.Interactive,
            new[] { "kDrive" },
            "https://www.infomaniak.com/en/kdrive", "kDrive website",
            null, null,
            "https://rclone.org/kdrive/",
            "Swiss cloud storage by Infomaniak, configured interactively via rclone.",
            "1. Click Set up in terminal and enter n (new remote), the profile name below, and storage type kdrive.\n2. Follow the prompts for your kDrive ID and login.",
            null, null),
        new("hidrive", "STRATO HiDrive", "HIDRIVE", "orbit-hidrive", CloudAuthKind.BrowserOAuth,
            new[] { "HiDrive" },
            null, null,
            null, null,
            "https://rclone.org/hidrive/",
            "STRATO HiDrive cloud storage with browser OAuth via rclone.",
            "1. Click Sign in & mount to open STRATO HiDrive's authorization page in your browser.\n2. Approve access — Orbit mounts HiDrive as a folder while running.",
            null, null),
        new("gphotos", "Google Photos", "GPHOTOS", "orbit-gphotos", CloudAuthKind.OAuthWithClientIdHint,
            new[] { "Google Photos" },
            null, null,
            "https://console.cloud.google.com/apis/library/photoslibrary.googleapis.com", "Google Cloud Console",
            "https://rclone.org/googlephotos/",
            "Mount Google Photos via rclone. Using your own Google Cloud OAuth Client ID is strongly recommended.",
            "1. Enable Google Photos Library API in Google Cloud Console and add your account as a test user.\n2. Create a Desktop OAuth Client ID.\n3. Click Set up in terminal to paste Client ID and secret, then approve in your browser.",
            null, null),
        new("yandex", "Yandex Disk", "YANDEX", "orbit-yandex", CloudAuthKind.BrowserOAuth,
            new[] { "Yandex" },
            null, null,
            null, null,
            "https://rclone.org/yandex/",
            "Connect Yandex Disk with browser OAuth via rclone.",
            "1. Click Sign in & mount to open Yandex's authorization page in your browser.\n2. Approve access and return to Orbit.",
            null, null),
        new("webdav", "Nextcloud / ownCloud / WebDAV", "WEBDAV", "orbit-webdav", CloudAuthKind.Interactive,
            new[] { "Nextcloud", "ownCloud" },
            "https://nextcloud.com/install/#install-clients", "Nextcloud client",
            null, null,
            "https://rclone.org/webdav/",
            "Mount Nextcloud, ownCloud, Hetzner Storage Box or MagentaCLOUD via rclone WebDAV (with VFS cache).",
            "1. Click Set up in terminal and enter n (new remote), the profile name below, and storage type webdav.\n2. Enter the WebDAV URL, select vendor (nextcloud / owncloud / other), username and app password.\n3. Tip: Simple WebDAV shares can also use the WebDAV tab directly via GVfs.",
            null, null),
        new("seafile", "Seafile", "SEAFILE", "orbit-seafile", CloudAuthKind.Interactive,
            new[] { "Seafile" },
            "https://www.seafile.com/en/download/", "Seafile client",
            null, null,
            "https://rclone.org/seafile/",
            "Self-hosted or managed Seafile server, configured interactively via rclone.",
            "1. Click Set up in terminal and enter n (new remote), the profile name below, and storage type seafile.\n2. Enter your Seafile server URL, username, password and optional 2FA code.",
            null, null),
        new("s3", "S3 (AWS / R2 / Hetzner / MinIO)", "S3", "orbit-s3", CloudAuthKind.Interactive,
            Array.Empty<string>(),
            null, null,
            null, null,
            "https://rclone.org/s3/",
            "Any S3-compatible object storage (AWS S3, Cloudflare R2, Hetzner, Wasabi, MinIO, DigitalOcean Spaces).",
            "1. Prepare your Access Key ID, Secret Access Key, region and endpoint URL.\n2. Click Set up in terminal and enter n (new remote), the profile name below, and storage type s3.\n3. Choose the matching provider entry and paste your keys.",
            null, null),
        new("b2", "Backblaze B2", "B2", "orbit-b2", CloudAuthKind.Interactive,
            Array.Empty<string>(),
            null, null,
            null, null,
            "https://rclone.org/b2/",
            "Backblaze B2 cloud object storage, configured with an Application Key.",
            "1. Create an Application Key (keyID + applicationKey) in Backblaze B2 web console.\n2. Click Set up in terminal and enter n (new remote), the profile name below, and storage type b2.",
            null, null),
        new("azureblob", "Azure Blob Storage", "AZURE", "orbit-azure", CloudAuthKind.Interactive,
            Array.Empty<string>(),
            null, null,
            null, null,
            "https://rclone.org/azureblob/",
            "Microsoft Azure Blob Storage, configured with account name and key or SAS URL.",
            "1. Click Set up in terminal and enter n (new remote), the profile name below, and storage type azureblob.\n2. Enter your storage account name and key or SAS URL.",
            null, null),
        new("storj", "Storj", "STORJ", "orbit-storj", CloudAuthKind.Interactive,
            Array.Empty<string>(),
            null, null,
            null, null,
            "https://rclone.org/storj/",
            "Decentralized S3-compatible object storage, configured with an access grant or passphrase.",
            "1. Create an Access Grant in Storj Satellite.\n2. Click Set up in terminal and enter n (new remote), the profile name below, and storage type storj.",
            null, null),
        new("crypt", "Crypt (encrypted folder)", "CRYPT", "orbit-crypt", CloudAuthKind.Interactive,
            Array.Empty<string>(),
            null, null,
            null, null,
            "https://rclone.org/crypt/",
            "Client-side encryption layer on top of any existing rclone remote (e.g. orbit-gdrive:Encrypted).",
            "1. First make sure the underlying remote (e.g. orbit-gdrive or orbit-dropbox) exists.\n2. Click Set up in terminal and enter n (new remote), the profile name below, and storage type crypt.\n3. Enter remote path like orbit-gdrive:Vault and store your encryption password safely — without it files cannot be recovered.",
            null, null),
    };

    public static CloudProvider Find(string type) =>
        string.IsNullOrWhiteSpace(type) ? null : Curated.FirstOrDefault(p => p.Type.Equals(type, StringComparison.OrdinalIgnoreCase));

    public static CloudProvider ForBackend(string type, string description = null)
    {
        var known = Find(type);
        if (known != null) return known;
        var clean = string.IsNullOrWhiteSpace(type) ? "remote" : type.Trim().ToLowerInvariant();
        var name = string.IsNullOrWhiteSpace(description) ? clean : $"{description} ({clean})";
        var badge = clean.Length <= 8 ? clean.ToUpperInvariant() : clean[..8].ToUpperInvariant();
        return new CloudProvider(
            clean, name, badge, "orbit-" + clean, CloudAuthKind.Interactive,
            Array.Empty<string>(), null, null, null, null,
            $"https://rclone.org/{clean}/",
            "Generic rclone backend — configured interactively in your terminal.",
            $"1. Click Set up in terminal and enter n (new remote), the profile name below, and storage type {clean}.\n2. Follow rclone's prompts (see rclone docs for backend-specific options).",
            null, null);
    }

    public static string ProtocolForType(string rcloneType) => rcloneType?.ToLowerInvariant() switch
    {
        "drive" => "gdrive",
        "dropbox" => "dropbox",
        _ => "rclone"
    };

    public static string BadgeFor(string protocol, string remoteType) => protocol switch
    {
        "sftp" => "SFTP",
        "webdav" => "WEBDAV",
        "gdrive" => "DRIVE",
        "dropbox" => "DROPBOX",
        "rclone" => Find(remoteType)?.Badge ?? (!string.IsNullOrWhiteSpace(remoteType) ? remoteType.ToUpperInvariant()[..Math.Min(8, remoteType.Length)] : "RCLONE"),
        _ => "SMB"
    };

    public static string DisplayNameFor(string remoteType, string host)
    {
        var p = Find(remoteType);
        if (p == null) return string.IsNullOrWhiteSpace(host) ? "rclone" : host;
        var shortName = p.Name.Split('(')[0].Trim();
        return string.Equals(host, p.DefaultProfile, StringComparison.OrdinalIgnoreCase) ? shortName : $"{shortName} ({host})";
    }

    public static string NextFreeProfile(string baseName, IEnumerable<CloudRemote> existing)
    {
        var used = new HashSet<string>(existing.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(baseName)) return baseName;
        for (int i = 2; i < 100; i++)
        {
            var candidate = $"{baseName}-{i}";
            if (!used.Contains(candidate)) return candidate;
        }
        return baseName + "-new";
    }

    public static string PackageInstallCmd(params string[] packages)
    {
        var joined = string.Join(' ', packages);
        if (IconService.Which("pacman") != null) return $"sudo pacman -S {joined}";
        if (IconService.Which("apt-get") != null) return $"sudo apt update && sudo apt install -y {joined}";
        if (IconService.Which("dnf") != null) return $"sudo dnf install -y {joined}";
        if (IconService.Which("zypper") != null) return $"sudo zypper install -y {joined}";
        return null;
    }

    public static string ToolsInstallCmd(bool needRclone, bool needFuse)
    {
        var pkgs = new List<string>();
        if (needRclone) pkgs.Add("rclone");
        if (needFuse) pkgs.Add("fuse3");
        return pkgs.Count == 0 ? null : PackageInstallCmd(pkgs.ToArray());
    }
}

public static class CloudMount
{
    sealed record Mount(Process Proc, string Root);
    static readonly Dictionary<string, Mount> mounts = new(StringComparer.OrdinalIgnoreCase);

    public static string RcloneType(string protocol, string remoteType = null) =>
        !string.IsNullOrWhiteSpace(remoteType) ? remoteType.Trim()
        : protocol == "gdrive" ? "drive"
        : protocol == "dropbox" ? "dropbox"
        : null;

    public static string FindRclone() => IconService.Which("rclone") ?? (File.Exists(System.IO.Path.Combine(Xdg.Home, ".local/bin/rclone")) ? System.IO.Path.Combine(Xdg.Home, ".local/bin/rclone") : null);

    public static bool FuseInstalled() => IconService.Which("fusermount3") != null || IconService.Which("fusermount") != null;

    static async Task<(int code, string output)> RunAsync(string exe, IEnumerable<string> args, TimeSpan timeout)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        using var cts = new System.Threading.CancellationTokenSource(timeout);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } return (-1, "Timed out waiting for sign-in."); }
        return (p.ExitCode, (await outTask) + (await errTask));
    }

    internal static async Task<CloudRemote[]> ListRemotesAsync(string rclone)
    {
        var (code, output) = await RunAsync(rclone, new[] { "listremotes", "--long" }, TimeSpan.FromSeconds(8));
        if (code != 0) throw new IOException("rclone listremotes failed");
        var list = new List<CloudRemote>();
        foreach (var raw in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var name = line[..colon].Trim();
            var type = line[(colon + 1)..].Trim().Split(' ', '\t')[0].Trim();
            if (name.Length > 0) list.Add(new CloudRemote(name, type));
        }
        return list.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static async Task<CloudBackendInfo[]> ListBackendsAsync(string rclone)
    {
        var (code, output) = await RunAsync(rclone, new[] { "help", "backends" }, TimeSpan.FromSeconds(8));
        if (code != 0) return Array.Empty<CloudBackendInfo>();
        var list = new List<CloudBackendInfo>();
        bool started = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (!started)
            {
                if (line.TrimStart().StartsWith("All rclone backends", StringComparison.OrdinalIgnoreCase)) started = true;
                continue;
            }
            if (list.Count > 0 && string.IsNullOrWhiteSpace(line)) break;
            if (!line.StartsWith("  ")) continue;
            var trimmed = line.Trim();
            int sp = trimmed.IndexOfAny(new[] { ' ', '\t' });
            if (sp <= 0) continue;
            var name = trimmed[..sp].Trim();
            var desc = trimmed[(sp + 1)..].Trim();
            if (name is "local" or "memory" || name.Length == 0) continue;
            list.Add(new CloudBackendInfo(name, desc));
        }
        return list.OrderBy(b => b.Type, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static async Task<string[]> ProfilesForTypeAsync(string rclone, string rcloneType)
    {
        var remotes = await ListRemotesAsync(rclone);
        return remotes.Where(r => r.Type.Equals(rcloneType, StringComparison.OrdinalIgnoreCase)).Select(r => r.Name).ToArray();
    }

    internal static Task<string[]> GoogleDriveProfilesAsync(string rclone) => ProfilesForTypeAsync(rclone, "drive");

    /// <summary>Creates the rclone remote if needed; this opens the provider's sign-in page in the browser.</summary>
    public static async Task<string> EnsureRemoteAsync(string rclone, string name, string protocol, string remoteType = null)
    {
        var (code, output) = await RunAsync(rclone, new[] { "listremotes" }, TimeSpan.FromSeconds(20));
        if (code == 0 && output.Split('\n').Any(l => l.Trim().Equals(name + ":", StringComparison.OrdinalIgnoreCase))) return null;
        var type = RcloneType(protocol, remoteType);
        if (string.IsNullOrWhiteSpace(type)) return "Missing rclone backend type for this remote.";
        (code, output) = await RunAsync(rclone, new[] { "config", "create", name, type }, TimeSpan.FromMinutes(10));
        if (code != 0) return "Sign-in didn't complete. " + LastLine(output);
        return null;
    }

    static string LastLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? "";

    static bool IsMountPoint(string dir)
    {
        try { return File.ReadLines("/proc/self/mountinfo").Any(l => l.Split(' ').Length > 4 && Unescape(l.Split(' ')[4]) == dir); }
        catch { return false; }
    }

    static string Unescape(string s) => s.Replace("\\040", " ").Replace("\\011", "\t").Replace("\\012", "\n").Replace("\\134", "\\");

    public static string MountPathFor(string name) =>
        System.IO.Path.Combine(Xdg.Data, "Orbit", "mounts", "remote-" + Uri.EscapeDataString(name));

    /// <summary>Unmounts (including orphaned mounts from earlier sessions) and deletes the remote from rclone.conf.</summary>
    internal static async Task<string> DeleteRemoteAsync(string rclone, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Missing remote name.";
        Unmount(name);
        try
        {
            var root = MountPathFor(name);
            if (IsMountPoint(root))
                Process.Start("fusermount3", new[] { "-u", "-z", root })?.WaitForExit(3000);
        }
        catch { }
        var (code, output) = await RunAsync(rclone, new[] { "config", "delete", name }, TimeSpan.FromSeconds(15));
        if (code != 0) return LastLine(output) is { Length: > 0 } err ? err : "rclone config delete failed.";
        return null;
    }

    /// <summary>Starts "rclone mount" in the background and waits for the folder to appear.</summary>
    public static async Task<(string root, string error)> MountAsync(string rclone, string name, string label)
    {
        var existing = MountedPath(name);
        if (existing != null) return (existing, null);
        var root = MountPathFor(name);
        try { Directory.CreateDirectory(root); } catch (Exception ex) { return (null, ex.Message); }
        if (IsMountPoint(root)) { try { Process.Start("fusermount3", new[] { "-u", root })?.WaitForExit(3000); } catch { } }
        var psi = new ProcessStartInfo(rclone) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "mount", name + ":", root, "--vfs-cache-mode", "full", "--volname", label }) psi.ArgumentList.Add(a);
        Process p;
        try { p = Process.Start(psi)!; }
        catch (Exception ex) { return (null, ex.Message); }
        var err = new System.Text.StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (err) err.AppendLine(e.Data); };
        p.BeginErrorReadLine();
        for (int i = 0; i < 60; i++)
        {
            await Task.Delay(500);
            if (p.HasExited) { lock (err) return (null, "Mount failed: " + LastLine(err.ToString())); }
            if (IsMountPoint(root)) { lock (mounts) mounts[name] = new Mount(p, root); return (root, null); }
        }
        try { p.Kill(true); } catch { }
        return (null, "The folder didn't appear in time.");
    }

    public static bool AnyMounted { get { lock (mounts) return mounts.Values.Any(m => !m.Proc.HasExited); } }

    /// <summary>How many changed files rclone still holds back in its cache (it notes that per file). Remotes of the type
    /// "alias" are not covered: their cache carries the name of the remote they point to.</summary>
    public static int PendingUploads()
    {
        string[] names;
        lock (mounts) names = mounts.Where(m => !m.Value.Proc.HasExited).Select(m => m.Key).ToArray();
        var cache = Environment.GetEnvironmentVariable("RCLONE_CACHE_DIR") is { Length: > 0 } dir ? dir : System.IO.Path.Combine(Xdg.Cache, "rclone");
        int n = 0;
        try
        {
            foreach (var d in Directory.GetDirectories(System.IO.Path.Combine(cache, "vfsMeta")))
            {
                // rclone adds "{…}" to the name when options differ from its configuration
                if (!names.Contains(System.IO.Path.GetFileName(d).Split('{')[0], StringComparer.OrdinalIgnoreCase)) continue;
                foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
                    try { if (System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), "\"Dirty\"\\s*:\\s*true")) n++; } catch { }
            }
        }
        catch { }
        return n;
    }

    public static string MountedPath(string name)
    {
        lock (mounts)
        {
            if (name != null && mounts.TryGetValue(name, out var m) && !m.Proc.HasExited) return m.Root;
            return null;
        }
    }

    public static void Unmount(string name)
    {
        lock (mounts)
        {
            if (name != null && mounts.Remove(name, out var m)) Stop(m);
        }
    }

    static void Stop(Mount m)
    {
        try { Process.Start("fusermount3", new[] { "-u", "-z", m.Root })?.WaitForExit(3000); } catch { }
        // unmounted, rclone finishes by itself; ask it first and only then end it the hard way
        try
        {
            if (m.Proc.WaitForExit(3000)) return;
            Process.Start("kill", new[] { "-TERM", m.Proc.Id.ToString() })?.WaitForExit(1000);
            if (!m.Proc.WaitForExit(3000)) m.Proc.Kill(true);
        }
        catch { }
    }

    public static void UnmountAll()
    {
        lock (mounts)
        {
            foreach (var m in mounts.Values) Stop(m);
            mounts.Clear();
        }
    }
}
