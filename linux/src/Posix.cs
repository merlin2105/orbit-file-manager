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

    [DllImport("libc", EntryPoint = "realpath", SetLastError = true)]
    static extern IntPtr realpath_call(string path, IntPtr resolved);

    [DllImport("libc", EntryPoint = "free")]
    static extern void free(IntPtr p);

    [DllImport("libc", EntryPoint = "execv", SetLastError = true)]
    static extern int execv(string path, string[] argv);

    /// <summary>Replaces this process with a fresh start of the program. Only returns when that fails.</summary>
    public static void Exec(string path) => execv(path, new[] { path, null });

    /// <summary>The path with every symbolic link resolved, or null when it doesn't exist.</summary>
    public static string RealPath(string path)
    {
        var p = realpath_call(path, IntPtr.Zero);
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(p); }
        finally { free(p); }
    }

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    static extern int ioctl_call(Microsoft.Win32.SafeHandles.SafeFileHandle fd, ulong request, Microsoft.Win32.SafeHandles.SafeFileHandle source);

    /// <summary>Lets the empty file <paramref name="target"/> share the data of <paramref name="source"/> (Btrfs, XFS, bcachefs…): done at once and
    /// without using space. False when the drive can't do that, or the files are on different drives.</summary>
    public static bool TryClone(Microsoft.Win32.SafeHandles.SafeFileHandle source, Microsoft.Win32.SafeHandles.SafeFileHandle target)
    {
        const ulong Ficlone = 0x40049409;
        try { return ioctl_call(target, Ficlone, source) == 0; } catch (EntryPointNotFoundException) { return false; }
    }

    [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
    static extern int rename_call(string from, string to);

    /// <summary>Renames a file or link; replaces an existing file or link in one step.</summary>
    public static void Rename(string from, string to)
    {
        if (rename_call(from, to) != 0) throw new IOException(Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError()));
    }

    /// <summary>What identifies a file on disk (device and inode) and its type bits; null when it can't be read.</summary>
    static (ulong Device, ulong Inode, int Type)? Identity(string path, bool follow)
    {
        var buf = new byte[StatxBufSize];
        if (statx_call(AtFdcwd, path, follow ? 0 : AtSymlinkNofollow, 0x7ff, buf) != 0) return null;
        return (BitConverter.ToUInt64(buf, 136), BitConverter.ToUInt64(buf, 32), BitConverter.ToUInt16(buf, 28) & 0xF000);
    }

    /// <summary>True when writing to <paramref name="target"/> would hit the very file that <paramref name="source"/> is (or links to).</summary>
    public static bool SameFile(string source, string target)
    {
        var t = Identity(target, false);
        if (t == null) return false;
        return Is(Identity(source, false)) || Is(Identity(source, true));
        bool Is((ulong Device, ulong Inode, int Type)? s) => s != null && s.Value.Device == t.Value.Device && s.Value.Inode == t.Value.Inode;
    }

    /// <summary>Pipes, sockets and devices: reading them can block forever, so they are never copied.</summary>
    public static bool IsSpecialFile(string path) => Identity(path, false) is { } i && i.Type is not (0x8000 or 0x4000 or 0xA000);

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or lies inside it, also through symbolic links.</summary>
    public static bool IsInside(string path, string folder)
    {
        var f = RealPath(folder);
        var p = path;
        while (!string.IsNullOrEmpty(p) && RealPath(p) == null) p = Path.GetDirectoryName(p.TrimEnd('/')); // not created yet: look at its parent
        p = string.IsNullOrEmpty(p) ? null : RealPath(p);
        return f != null && p != null && (p == f || p.StartsWith(f.TrimEnd('/') + "/", StringComparison.Ordinal));
    }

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

    /// <summary>When a file or folder itself last changed: contents, rights, or for a folder something added or removed in it.</summary>
    public static bool ChangedTime(string path, out DateTime changed)
    {
        changed = DateTime.MinValue;
        var buf = new byte[StatxBufSize];
        try { if (statx_call(AtFdcwd, path, AtSymlinkNofollow, StatxCtime, buf) != 0) return false; }
        catch (EntryPointNotFoundException) { return false; }
        changed = ReadStatxTime(buf, StatxCtimeOffset);
        return true;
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
