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

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    static extern int statx_call(int dirfd, string path, int flags, uint mask, [Out] byte[] buf);

    [DllImport("libc", EntryPoint = "getpwuid")]
    static extern IntPtr getpwuid(uint uid);

    const int StatBufSize = 144, UidOffset = 28;
    const int AtFdcwd = -100, AtSymlinkNofollow = 0x100;
    const int StatxBufSize = 256, StatxBtimeOffset = 80, StatxCtimeOffset = 96;
    const uint StatxCtime = 0x80, StatxBtime = 0x800;

    static readonly Dictionary<uint, string> users = new();

    /// <summary>
    /// Best "added to this folder" timestamp on Linux via statx().
    /// Files use the newer of birth time and status-change time (catching downloads, copies, extracts and moves).
    /// Directories use birth time only so changes inside a subfolder don't push the subfolder into "recently added".
    /// </summary>
    public static bool AddedTime(string path, bool isDir, out DateTime added)
    {
        added = DateTime.MinValue;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || string.IsNullOrEmpty(path)) return false;
        try
        {
            var buf = new byte[StatxBufSize];
            if (statx_call(AtFdcwd, path, AtSymlinkNofollow, StatxCtime | StatxBtime, buf) != 0) return false;
            uint mask = BitConverter.ToUInt32(buf, 0);
            DateTime btime = (mask & StatxBtime) != 0 ? ReadStatxTime(buf, StatxBtimeOffset) : DateTime.MinValue;
            if (isDir)
            {
                if (btime == DateTime.MinValue) return false;
                added = btime;
                return true;
            }
            DateTime ctime = (mask & StatxCtime) != 0 ? ReadStatxTime(buf, StatxCtimeOffset) : DateTime.MinValue;
            var best = ctime > btime ? ctime : btime;
            if (best == DateTime.MinValue) return false;
            added = best;
            return true;
        }
        catch { return false; }
    }

    static DateTime ReadStatxTime(byte[] buf, int offset)
    {
        long sec = BitConverter.ToInt64(buf, offset);
        uint nsec = BitConverter.ToUInt32(buf, offset + 8);
        if (sec <= 0) return DateTime.MinValue;
        try { return DateTimeOffset.FromUnixTimeSeconds(sec).AddTicks(nsec / 100).LocalDateTime; }
        catch { return DateTime.MinValue; }
    }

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
