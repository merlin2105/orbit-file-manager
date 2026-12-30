using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Orbit;

/// <summary>
/// Owner and permission string of a path. .NET exposes the file mode (UnixFileMode) but not the uid, so the uid comes
/// from libc's stat() and is resolved to a user name through getpwuid(). The struct layout is the x86-64 glibc one;
/// on other architectures <see cref="Stat"/> reports failure and the owner column stays empty.
/// </summary>
public static class Posix
{
    [DllImport("libc", EntryPoint = "stat", SetLastError = true)]
    static extern int stat_call(string path, [Out] byte[] buf);

    [DllImport("libc", EntryPoint = "getpwuid")]
    static extern IntPtr getpwuid(uint uid);

    const int StatBufSize = 144, UidOffset = 28;

    static readonly Dictionary<uint, string> users = new();

    public static bool Stat(string path, out uint uid)
    {
        uid = 0;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || RuntimeInformation.ProcessArchitecture != Architecture.X64) return false;
        try
        {
            var buf = new byte[StatBufSize];
            if (stat_call(path, buf) != 0) return false;
            uid = BitConverter.ToUInt32(buf, UidOffset);
            return true;
        }
        catch { return false; }
    }

    public static string UserName(uint uid)
    {
        lock (users)
        {
            if (users.TryGetValue(uid, out var name)) return name;
            try
            {
                var p = getpwuid(uid);
                if (p != IntPtr.Zero)
                {
                    var np = Marshal.ReadIntPtr(p); // struct passwd { char *pw_name; ... }
                    name = np != IntPtr.Zero ? Marshal.PtrToStringUTF8(np) : null;
                }
            }
            catch { }
            name ??= uid.ToString();
            users[uid] = name;
            return name;
        }
    }

    /// <summary>"drwxr-xr-x" style text for a file mode.</summary>
    public static string FormatMode(UnixFileMode m, bool dir, bool link)
    {
        var sb = new StringBuilder(10);
        sb.Append(link ? 'l' : dir ? 'd' : '-');
        bool su = (m & UnixFileMode.SetUser) != 0, sg = (m & UnixFileMode.SetGroup) != 0, st = (m & UnixFileMode.StickyBit) != 0;
        sb.Append((m & UnixFileMode.UserRead) != 0 ? 'r' : '-');
        sb.Append((m & UnixFileMode.UserWrite) != 0 ? 'w' : '-');
        sb.Append((m & UnixFileMode.UserExecute) != 0 ? (su ? 's' : 'x') : (su ? 'S' : '-'));
        sb.Append((m & UnixFileMode.GroupRead) != 0 ? 'r' : '-');
        sb.Append((m & UnixFileMode.GroupWrite) != 0 ? 'w' : '-');
        sb.Append((m & UnixFileMode.GroupExecute) != 0 ? (sg ? 's' : 'x') : (sg ? 'S' : '-'));
        sb.Append((m & UnixFileMode.OtherRead) != 0 ? 'r' : '-');
        sb.Append((m & UnixFileMode.OtherWrite) != 0 ? 'w' : '-');
        sb.Append((m & UnixFileMode.OtherExecute) != 0 ? (st ? 't' : 'x') : (st ? 'T' : '-'));
        return sb.ToString();
    }
}
