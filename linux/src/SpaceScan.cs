using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Orbit;

/// <summary>Adds up how much disk space every folder below a starting point takes. Like "du": the space really used on the
/// drive (a file with holes counts less than its length), and a file with several names (hard links) counts once.</summary>
public sealed unsafe class SpaceScan
{
    static readonly List<Folder> None = new(0); // most folders have no subfolders

    public sealed class Folder
    {
        public string Path;
        public long Own, Size; // files directly in it; with everything below
        public int OwnFiles, Files;
        public bool Failed; // couldn't be read, so its contents are missing
        public int Unreadable; // how many such folders, with everything below
        public List<Folder> Folders = None;
    }

    readonly record struct Inode(uint Major, uint Minor, ulong Number);

    readonly record struct Name(Inode Inode, Folder In, string Path, long Size);

    readonly List<Name> links = new(); // files with more than one name
    HashSet<string> countedElsewhere = new(StringComparer.Ordinal); // further names of a file that's already in the sums
    Folder top;
    int files;

    /// <summary>The highest folder that was read.</summary>
    public string Top => top?.Path;

    /// <summary>A folder that was read, or null.</summary>
    public Folder Find(string path)
    {
        var at = top;
        while (at != null && at.Path != path)
        {
            var above = at.Path == "/" ? "/" : at.Path + "/";
            if (!path.StartsWith(above, StringComparison.Ordinal)) return null;
            at = at.Folders.Find(f => path.StartsWith(f.Path, StringComparison.Ordinal) && (path.Length == f.Path.Length || path[f.Path.Length] == '/'));
        }
        return at;
    }

    // as many as the processor has, but not so many that a hard disk only moves its head back and forth
    static readonly int Workers = Math.Clamp(Environment.ProcessorCount, 2, 12);

    /// <summary>Reads everything below <paramref name="dir"/>. What was read before is kept, so going up a level only reads what's new.</summary>
    public void Read(string dir, HashSet<string> excluded, IProgress<int> progress, CancellationToken ct)
    {
        var known = top;
        var start = new Folder { Path = dir };
        // Every thread works through its own stack and only gives something away when another one has nothing to do.
        var shared = new ConcurrentStack<Folder>();
        shared.Push(start);
        int open = 1, idle = 0;
        long lastReport = Environment.TickCount64;
        Exception failure = null;

        void Work()
        {
            var buffer = (byte*)NativeMemory.Alloc(BufferSize);
            var mine = new Stack<Folder>();
            var found = new List<Name>();
            int read = 0;
            bool waiting = false;
            void Wait(bool on) { if (waiting != on) { waiting = on; Interlocked.Add(ref idle, on ? 1 : -1); } }
            try
            {
                while (failure == null && !ct.IsCancellationRequested)
                {
                    if (!mine.TryPop(out var folder) && !shared.TryPop(out folder))
                    {
                        if (Volatile.Read(ref open) == 0) break;
                        Wait(true);
                        Thread.Sleep(0);
                        if (shared.IsEmpty) Thread.SpinWait(200);
                        continue;
                    }
                    Wait(false);
                    folder.Failed = !Each(folder.Path, buffer, folder, known, found, null, excluded, follow: folder == start);
                    foreach (var child in folder.Folders)
                        if (!ReferenceEquals(child, known)) { Interlocked.Increment(ref open); mine.Push(child); }
                    while (mine.Count > 1 && Volatile.Read(ref idle) > shared.Count) shared.Push(mine.Pop());
                    Interlocked.Decrement(ref open);

                    read += folder.OwnFiles;
                    long now = Environment.TickCount64, previous = Volatile.Read(ref lastReport);
                    if (read > 2000) { Interlocked.Add(ref files, read); read = 0; }
                    if (now - previous >= 250 && Interlocked.CompareExchange(ref lastReport, now, previous) == previous) progress?.Report(files);
                }
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                Wait(false);
                NativeMemory.Free(buffer);
                lock (links) links.AddRange(found);
            }
        }
        var threads = Enumerable.Range(0, Workers).Select(_ => new Thread(Work) { IsBackground = true, Name = "disk space" }).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        ct.ThrowIfCancellationRequested();
        if (failure != null) throw failure;
        top = start;

        // a file with several names belongs to the first one, whichever was read first
        var extra = new Dictionary<Folder, long>();
        countedElsewhere = new(StringComparer.Ordinal);
        var firsts = new Dictionary<Inode, Name>();
        foreach (var n in links)
        {
            if (!firsts.TryGetValue(n.Inode, out var first)) { firsts[n.Inode] = n; continue; }
            bool earlier = string.CompareOrdinal(n.Path, first.Path) < 0;
            if (earlier) firsts[n.Inode] = n;
            countedElsewhere.Add(earlier ? first.Path : n.Path);
        }
        foreach (var n in firsts.Values) extra[n.In] = extra.GetValueOrDefault(n.In) + n.Size;
        void AddUp(Folder f)
        {
            f.Size = f.Own + extra.GetValueOrDefault(f);
            f.Files = f.OwnFiles;
            f.Unreadable = f.Failed ? 1 : 0;
            foreach (var child in f.Folders) { AddUp(child); f.Size += child.Size; f.Files += child.Files; f.Unreadable += child.Unreadable; }
        }
        AddUp(start);
    }

    /// <summary>The files directly in a folder, as they count in its sum.</summary>
    public List<(string Name, string Path, long Size)> FilesIn(string dir)
    {
        var found = new List<(string, string, long)>();
        var buffer = (byte*)NativeMemory.Alloc(BufferSize);
        try { Each(dir, buffer, null, null, null, found, null, follow: true); }
        finally { NativeMemory.Free(buffer); }
        return found;
    }

    // ---------- system calls ----------
    // .NET's own enumeration asks for every file by its full path, which the kernel has to look up each time;
    // asking relative to the open folder takes a fraction of that.
    const int BufferSize = 64 * 1024;
    const byte TypeUnknown = 0, TypeFolder = 4, TypeFile = 8;

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    static extern int open_call(string path, int flags, int mode);
    [DllImport("libc", EntryPoint = "close")]
    static extern int close_call(int fd);
    [DllImport("libc", EntryPoint = "syscall")]
    static extern nint syscall(nint number, nint fd, byte* buffer, nint size);
    [DllImport("libc", EntryPoint = "statx")]
    static extern int statx(int dirfd, byte* name, int flags, uint mask, byte* result);

    static readonly bool Arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
    static readonly int OpenFolder = 0x80000 /* close on exec */ | (Arm ? 0x4000 : 0x10000) /* only a folder */, NoLink = Arm ? 0x8000 : 0x20000;
    static readonly nint ReadEntries = Arm ? 61 : 217; // getdents64

    /// <summary>Goes through a folder's entries: into <paramref name="folder"/>, or only its files into <paramref name="found"/>.</summary>
    bool Each(string dir, byte* buffer, Folder folder, Folder known, List<Name> severalNames, List<(string, string, long)> found, HashSet<string> excluded, bool follow)
    {
        int fd = open_call(dir, follow ? OpenFolder : OpenFolder | NoLink, 0);
        if (fd < 0) return false;
        var prefix = dir == "/" ? "/" : dir + "/";
        byte* info = stackalloc byte[256];
        try
        {
            nint got;
            while ((got = syscall(ReadEntries, fd, buffer, BufferSize)) > 0)
                for (nint at = 0; at < got; at += *(ushort*)(buffer + at + 16))
                {
                    byte type = buffer[at + 18];
                    byte* name = buffer + at + 19;
                    if (name[0] == '.' && (name[1] == 0 || name[1] == '.' && name[2] == 0)) continue;
                    if (type != TypeFolder && type != TypeFile && type != TypeUnknown) continue; // links, pipes, devices take no space
                    if (type != TypeFolder)
                    {
                        const int noFollow = 0x100, noAutomount = 0x800, cached = 0x4000;
                        const uint typeModeLinksInodeSizeBlocks = 0x1 | 0x2 | 0x4 | 0x100 | 0x200 | 0x400;
                        if (statx(fd, name, noFollow | noAutomount | cached, typeModeLinksInodeSizeBlocks, info) != 0) continue; // just gone
                        if (type == TypeUnknown) type = (*(ushort*)(info + 28) & 0xF000) switch { 0x4000 => TypeFolder, 0x8000 => TypeFile, _ => 255 };
                        if (type == 255) continue;
                    }
                    if (type == TypeFolder)
                    {
                        if (folder == null) continue;
                        var path = prefix + Marshal.PtrToStringUTF8((nint)name);
                        if (excluded.Contains(path)) continue;
                        if (folder.Folders.Count == 0) folder.Folders = new();
                        folder.Folders.Add(known?.Path == path ? known : new Folder { Path = path });
                        continue;
                    }
                    bool blocksKnown = (*(uint*)info & 0x400) != 0;
                    long size = blocksKnown ? (long)*(ulong*)(info + 48) * 512 : (long)*(ulong*)(info + 40);
                    if (found != null)
                    {
                        var text = Marshal.PtrToStringUTF8((nint)name);
                        found.Add((text, prefix + text, countedElsewhere.Contains(prefix + text) ? 0 : size));
                        continue;
                    }
                    folder.OwnFiles++;
                    if (*(uint*)(info + 16) > 1)
                        severalNames.Add(new Name(new Inode(*(uint*)(info + 136), *(uint*)(info + 140), *(ulong*)(info + 32)), folder, prefix + Marshal.PtrToStringUTF8((nint)name), size));
                    else folder.Own += size;
                }
            return got == 0;
        }
        finally { close_call(fd); }
    }
}
