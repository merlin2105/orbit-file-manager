using System;
using System.Collections.Generic;
using System.IO;
using System.Formats.Tar;
using System.IO.Compression;
using System.Linq;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.Common.SevenZip;
using SharpCompress.Common.Zip;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Xz;
using SharpCompress.Readers;

namespace Orbit;

/// <summary>
/// Browse archives like folders. Locations look like  arc:/path/file.zip::folder/sub
/// Reading uses SharpCompress (ZIP, RAR, 7z, TAR, GZip/BZip2/XZ-compressed TAR).
/// </summary>
public static class Archives
{
    public const string Prefix = "arc:";
    const string Sep = "::";

    static readonly HashSet<string> Exts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".tar", ".tgz", ".tbz2", ".txz", ".jar", ".nupkg", ".cbz", ".cbr", ".cb7", ".apk", ".vsix", ".whl", ".xpi"
    };

    public static bool IsArc(string p) => p != null && p.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>True for files Orbit can open as a folder.</summary>
    public static bool IsArchiveFile(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var lower = path.ToLowerInvariant();
        if (lower.EndsWith(".tar.gz") || lower.EndsWith(".tar.bz2") || lower.EndsWith(".tar.xz")) return true;
        return Exts.Contains(Path.GetExtension(path));
    }

    public static bool IsIso(string path) =>
        path != null && (path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".img", StringComparison.OrdinalIgnoreCase));

    static bool IsCompressedTar(string archive)
    {
        var l = archive.ToLowerInvariant();
        return l.EndsWith(".tar.gz") || l.EndsWith(".tgz") || l.EndsWith(".tar.bz2") || l.EndsWith(".tbz2") || l.EndsWith(".tar.xz") || l.EndsWith(".txz");
    }

    public static string Make(string archive, string inner) => Prefix + archive + Sep + (inner ?? "").Replace('\\', '/').Trim('/');

    public static (string archive, string inner) Parse(string url)
    {
        var body = url.Substring(Prefix.Length);
        int i = body.IndexOf(Sep, StringComparison.Ordinal);
        return i < 0 ? (body, "") : (body[..i], body[(i + Sep.Length)..].Trim('/'));
    }

    public static string Combine(string url, string name)
    {
        var (a, inner) = Parse(url);
        return Make(a, inner.Length == 0 ? name : inner + "/" + name);
    }

    /// <summary>Parent location: the folder above inside the archive, or the folder holding the archive.</summary>
    public static string ParentOf(string url)
    {
        var (a, inner) = Parse(url);
        if (inner.Length == 0) return Path.GetDirectoryName(a);
        int i = inner.LastIndexOf('/');
        return Make(a, i < 0 ? "" : inner[..i]);
    }

    public static string NameOf(string url)
    {
        var (a, inner) = Parse(url);
        return inner.Length == 0 ? Path.GetFileName(a) : inner[(inner.LastIndexOf('/') + 1)..];
    }

    // ---------------------------------------------------------------------
    // Reading the table of contents (cached per archive, refreshed when the file changes)
    // ---------------------------------------------------------------------
    public sealed record Entry(string Path, bool IsDir, long Size, long Packed, DateTime Modified, bool Encrypted);

    static readonly Dictionary<string, (DateTime stamp, List<Entry> entries)> cache = new(StringComparer.Ordinal);

    static string Clean(string key)
    {
        key = (key ?? "").Replace('\\', '/');
        while (key.StartsWith("./", StringComparison.Ordinal)) key = key[2..]; // tar often stores "./dir/file"
        key = key.Trim('/');
        return key == "." ? "" : key;
    }

    public static List<Entry> Entries(string archive)
    {
        var stamp = File.GetLastWriteTimeUtc(archive);
        lock (cache)
            if (cache.TryGetValue(archive, out var c) && c.stamp == stamp) return c.entries;

        var list = new List<Entry>();
        if (IsCompressedTar(archive))
        {
            using var reader = ReaderFactory.OpenReader(archive, new ReaderOptions());
            while (reader.MoveToNextEntry())
            {
                var e = reader.Entry;
                list.Add(new Entry(Clean(e.Key), e.IsDirectory, e.Size, e.CompressedSize, e.LastModifiedTime ?? default, e.IsEncrypted));
            }
        }
        else
        {
            using var arc = ArchiveFactory.OpenArchive(archive, new ReaderOptions());
            foreach (var e in arc.Entries)
                list.Add(new Entry(Clean(e.Key), e.IsDirectory, e.Size, e.CompressedSize, e.LastModifiedTime ?? default, e.IsEncrypted));
        }

        // Many archives only store files; add the folders implied by their paths.
        var known = new HashSet<string>(list.Where(x => x.IsDir).Select(x => x.Path), StringComparer.Ordinal);
        foreach (var e in list.ToList())
        {
            var p = e.Path;
            for (int i = p.LastIndexOf('/'); i > 0; i = p.LastIndexOf('/', i - 1))
            {
                var dir = p[..i];
                if (known.Add(dir)) list.Add(new Entry(dir, true, 0, 0, e.Modified, false));
            }
        }
        list.RemoveAll(x => x.Path.Length == 0);
        lock (cache) cache[archive] = (stamp, list);
        return list;
    }

    static string ParentPath(string p) { int i = p.LastIndexOf('/'); return i < 0 ? "" : p[..i]; }

    /// <summary>Items directly inside a folder of the archive.</summary>
    public static List<FileItem> List(string url)
    {
        var (a, inner) = Parse(url);
        var entries = Entries(a);
        var result = new List<FileItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            if (!string.Equals(ParentPath(e.Path), inner, StringComparison.Ordinal) || !seen.Add(e.Path)) continue;
            var name = e.Path[(e.Path.LastIndexOf('/') + 1)..];
            long size = e.IsDir ? -1 : e.Size;
            result.Add(FileItem.Archived(Make(a, e.Path), name, e.IsDir, size, e.Packed, e.Modified, e.Encrypted));
        }
        return result;
    }

    public static (int files, long size, long packed) Totals(string url)
    {
        var (a, inner) = Parse(url);
        var prefix = inner.Length == 0 ? "" : inner + "/";
        int files = 0; long size = 0, packed = 0;
        foreach (var e in Entries(a))
            if (!e.IsDir && e.Path.StartsWith(prefix, StringComparison.Ordinal)) { files++; size += e.Size; packed += e.Packed; }
        return (files, size, packed);
    }

    // ---------------------------------------------------------------------
    // Extracting
    // ---------------------------------------------------------------------
    /// <summary>
    /// Extracts the given items (files or whole folders inside the archive) into <paramref name="destDir"/>.
    /// Folders keep their own name; files land directly in destDir. Returns the top-level paths created.
    /// </summary>
    /// <param name="onConflict">Called for a file that exists already: returns the path to write to, or null to skip it.</param>
    /// <param name="refused">Receives what was left out for safety: items and links that lead out of destDir.</param>
    public static List<string> Extract(string archive, IEnumerable<string> innerPaths, string destDir, Func<string, string> onConflict = null, List<string> refused = null)
    {
        var written = new HashSet<string>(StringComparer.Ordinal);
        var wanted = innerPaths.Select(Clean).ToList();
        var dirs = new HashSet<string>(Entries(archive).Where(e => e.IsDir).Select(e => e.Path), StringComparer.Ordinal);
        var destRoot = Path.GetFullPath(destDir);
        var created = new List<string>();
        foreach (var w in wanted)
            created.Add(Path.Combine(destRoot, SafeName(w.Length == 0 ? Path.GetFileNameWithoutExtension(archive) : w[(w.LastIndexOf('/') + 1)..])));

        string TargetFor(string key)
        {
            foreach (var w in wanted)
            {
                if (w.Length == 0) return key; // whole archive
                if (string.Equals(key, w, StringComparison.Ordinal))
                    return w[(w.LastIndexOf('/') + 1)..];
                if (dirs.Contains(w) && key.StartsWith(w + "/", StringComparison.Ordinal))
                    return key.Substring(ParentPath(w).Length).TrimStart('/');
            }
            return null;
        }

        Directory.CreateDirectory(destRoot);
        var landed = new Dictionary<string, string>(StringComparer.Ordinal);      // file in the archive → where it was written
        var late = new Dictionary<string, List<string>>(StringComparer.Ordinal);  // the same file → hard links to it, when it isn't extracted itself
        var ours = new HashSet<string>(StringComparer.Ordinal);                   // folders created here
        var ourDirs = new List<(string path, IEntry entry)>();
        HashSet<string> hardLinks = null;

        void MakeDir(string dir)
        {
            for (var d = dir; !Directory.Exists(d); d = Path.GetDirectoryName(d)) ours.Add(d);
            Directory.CreateDirectory(dir);
        }

        // asks about an existing item; null: skip it
        string Free(string target) => written.Contains(target) || onConflict == null ? target : onConflict(target);

        string Put(string target, IEntry e, Func<Stream> open)
        {
            if ((target = Free(target)) == null) return null;
            using (var src = open()) FileOps.WriteSafely(target, src.CopyTo);
            written.Add(target);
            try
            {
                var mode = ModeOf(e);
                var normal = File.GetUnixFileMode(target);
                normal |= (UnixFileMode)(((int)normal & 0b100_100_100) >> 2); // the archive's rights, but never more than new files and programs get here
                if (mode != 0) File.SetUnixFileMode(target, mode & normal);
                if (e.LastModifiedTime is { } t) File.SetLastWriteTime(target, t);
            }
            catch { } // drives without rights (FAT)
            return target;
        }

        void Write(IEntry e, Func<Stream> open)
        {
            var key = Clean(e.Key);
            var rel = TargetFor(key);
            if (rel == null) return;
            if (e.IsEncrypted) throw new InvalidOperationException("This archive is password-protected, which Orbit can't open yet.");
            var target = Path.GetFullPath(Path.Combine(destRoot, string.Join(Path.DirectorySeparatorChar, rel.Split('/').Select(SafeName))));
            // never write outside the destination ("zip slip")
            if (!target.StartsWith(destRoot.TrimEnd('/') + "/", StringComparison.Ordinal) && !string.Equals(target, destRoot, StringComparison.Ordinal)) { refused?.Add(key); return; }
            var parent = target == destRoot ? target : Path.GetDirectoryName(target)!;
            if (!Posix.IsInside(parent, destRoot)) { refused?.Add(key); return; } // … and not through a link either
            if (e.IsDirectory)
            {
                MakeDir(target);
                if (ours.Contains(target)) ourDirs.Add((target, e));
                return;
            }
            MakeDir(parent);
            if (e is SharpCompress.Common.Tar.TarEntry && !string.IsNullOrEmpty(e.LinkTarget))
            {
                hardLinks ??= HardLinks(archive);
                if (hardLinks.Contains(key))
                {
                    // stored as a copy: works on every drive, and nothing outside can be linked in
                    var of = Clean(e.LinkTarget);
                    if (landed.TryGetValue(of, out var file)) { if (Put(target, e, () => File.OpenRead(file)) is { } copy) landed[key] = copy; }
                    else if (late.TryGetValue(of, out var more)) more.Add(target);
                    else late[of] = new List<string> { target };
                }
                else if (!StaysInside(Posix.RealPath(parent), e.LinkTarget, Posix.RealPath(destRoot))) refused?.Add(key);
                else if ((target = Free(target)) != null) { FileOps.LinkSafely(target, e.LinkTarget); written.Add(target); landed.Remove(key); }
                return;
            }
            if (Put(target, e, open) is { } at) landed[key] = at;
        }

        void Each(Action<IEntry, Func<Stream>> use)
        {
            if (IsCompressedTar(archive))
            {
                using var reader = ReaderFactory.OpenReader(archive, new ReaderOptions());
                while (reader.MoveToNextEntry()) use(reader.Entry, () => reader.OpenEntryStream());
            }
            else
            {
                using var arc = ArchiveFactory.OpenArchive(archive, new ReaderOptions());
                foreach (var e in arc.Entries) use(e, () => e.OpenEntryStream());
            }
        }

        Each(Write);
        if (late.Count > 0)
            Each((e, open) =>
            {
                if (e.IsDirectory || !string.IsNullOrEmpty(e.LinkTarget) || !late.Remove(Clean(e.Key), out var targets)) return;
                string first = null;
                foreach (var t in targets) { var from = first; first = Put(t, e, from == null ? open : () => File.OpenRead(from)) ?? first; }
            });
        refused?.AddRange(late.Values.SelectMany(x => x).Select(Path.GetFileName));
        // folders last and from the inside out: writing into them changes their date
        foreach (var (path, e) in ourDirs.OrderByDescending(d => d.path.Length))
            try
            {
                if (ModeOf(e) is var mode && mode != 0) File.SetUnixFileMode(path, File.GetUnixFileMode(path) & (mode | (UnixFileMode)0b111_000_000));
                if (e.LastModifiedTime is { } t) Directory.SetLastWriteTime(path, t);
            }
            catch { }
        // folders implied only by file paths
        foreach (var w in wanted.Where(dirs.Contains)) Directory.CreateDirectory(Path.Combine(destRoot, SafeName(w[(w.LastIndexOf('/') + 1)..])));
        return created.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
    }

    /// <summary>The Unix rights stored with an entry; 0 when the archive has none (made on Windows).</summary>
    static UnixFileMode ModeOf(IEntry e)
    {
        long m = e switch
        {
            SharpCompress.Common.Tar.TarEntry t => t.Mode,
            ZipEntry z => (z.Attrib ?? 0) >> 16,
            SevenZipEntry s => (s.ExtendedAttrib ?? 0) >> 16,
            RarEntry r when ((r.Attrib ?? 0) & 0xC000) != 0 => r.Attrib.Value, // packed on Unix: has the file type bits
            _ => 0,
        };
        return (m & 0xF000) == 0xA000 ? 0 : (UnixFileMode)(m & 0b111_111_111);
    }

    /// <summary>The entries of a TAR that are hard links; SharpCompress doesn't tell them from symbolic links.</summary>
    static HashSet<string> HardLinks(string archive)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        using var file = File.OpenRead(archive);
        int magic = file.ReadByte();
        file.Position = 0;
        using Stream plain = magic switch
        {
            0x1F => new GZipStream(file, System.IO.Compression.CompressionMode.Decompress),
            0xFD => new XZStream(file),
            _ when IsCompressedTar(archive) => BZip2Stream.Create(file, SharpCompress.Compressors.CompressionMode.Decompress, true),
            _ => file,
        };
        using var tar = new TarReader(plain);
        try
        {
            while (tar.GetNextEntry() is { } e)
                if (e.EntryType == TarEntryType.HardLink) found.Add(Clean(e.Name));
        }
        catch (InvalidDataException) { } // stricter than SharpCompress: no reason to give up the whole archive
        return found;
    }

    /// <summary>
    /// True when a link in the (real) folder <paramref name="parent"/> can't lead out of <paramref name="root"/>: relative, and going up
    /// only at its start, because "other/.." may be anywhere when "other" is a link itself.
    /// </summary>
    static bool StaysInside(string parent, string target, string root)
    {
        if (parent == null || target.StartsWith('/')) return false;
        bool down = false;
        foreach (var part in target.Split('/'))
        {
            if (part is "" or ".") continue;
            if (part != "..") { down = true; continue; }
            if (down || parent == null) return false;
            parent = Path.GetDirectoryName(parent);
        }
        return parent != null && (parent == root || parent.StartsWith(root.TrimEnd('/') + "/", StringComparison.Ordinal));
    }

    /// <summary>Extract items to a fresh temp folder (for opening, dragging out, copying, previewing).</summary>
    public static List<string> ExtractToTemp(IEnumerable<string> urls)
    {
        var list = urls.ToList();
        var (a, _) = Parse(list[0]);
        var dir = PrivateTemp.NewFolder("extract");
        return Extract(a, list.Select(u => Parse(u).inner), dir);
    }

    static string SafeName(string name)
    {
        foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        return name.Trim().Length == 0 ? "_" : name;
    }

    // ---------------------------------------------------------------------
    // Creating ZIPs
    // ---------------------------------------------------------------------
    public static string CompressToZip(IReadOnlyList<string> paths, string zipPath, List<string> skipped = null)
    {
        var temporary = zipPath + ".orbit-part";
        try
        {
            CompressInto(paths, temporary, skipped);
            File.Move(temporary, zipPath);
            return zipPath;
        }
        catch { try { File.Delete(temporary); } catch { } throw; }
    }

    static void CompressInto(IReadOnlyList<string> paths, string zipPath, List<string> skipped)
    {
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var p in paths) Add(p.TrimEnd('/'), Path.GetFileName(p.TrimEnd('/')), new List<string>());

        void Add(string path, string name, List<string> parents)
        {
            // links are followed; broken ones, loops and special files can't be stored
            var real = Posix.RealPath(path);
            if (real == null || Posix.IsSpecialFile(real) || parents.Contains(real)) { skipped?.Add(path); return; }
            if (!Directory.Exists(path)) { zip.CreateEntryFromFile(path, name, CompressionLevel.Optimal); return; }
            var inside = Directory.EnumerateFileSystemEntries(path).ToList();
            if (inside.Count == 0) { zip.CreateEntry(name + "/"); return; }
            parents.Add(real);
            foreach (var e in inside) Add(e, name + "/" + Path.GetFileName(e), parents);
            parents.RemoveAt(parents.Count - 1);
        }
    }
}
