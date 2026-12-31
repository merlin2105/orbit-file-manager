using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;

namespace Orbit;

/// <summary>
/// Recursive name search starting at a folder ("from here"), the way Dolphin's search works: it also walks the
/// subfolders and mounts the drive index leaves out — pCloud, SMB and other FUSE shares.
/// </summary>
public static class LocalSearch
{
    public static (List<SearchHit> hits, int scanned) Run(string root, string query, string kind, int limit, CancellationToken ct) => Run(root, query, kind, limit, ct, null);

    internal static (List<SearchHit> hits, int scanned) Run(string root, string query, string kind, int limit, CancellationToken ct, SearchFilters filters)
    {
        var tokens = query.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if ((tokens.Length == 0 && filters == null) || string.IsNullOrEmpty(root)) return (new List<SearchHit>(), 0);
        var hits = new List<SearchHit>();
        int scanned = 0;
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = 0,
            ReturnSpecialDirectories = false, BufferSize = 64 * 1024
        };
        var stack = new Stack<(string dir, int depth)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = stack.Pop();
            FileSystemEnumerable<(string name, bool isDir, bool link)> entries;
            try
            {
                entries = new FileSystemEnumerable<(string, bool, bool)>(dir,
                    (ref FileSystemEntry e) => (e.FileName.ToString(), e.IsDirectory, e.IsDirectory && (e.Attributes & FileAttributes.ReparsePoint) != 0),
                    opts);
            }
            catch { continue; }
            try
            {
                foreach (var (name, isDir, link) in entries)
                {
                    if ((++scanned & 1023) == 0) ct.ThrowIfCancellationRequested();
                    bool want = kind == "folders" ? isDir : kind == "files" ? !isDir : true;
                    if (want && (filters == null || filters.MatchesName(name, isDir)))
                    {
                        string lower = name.ToLowerInvariant();
                        var path = Path.Combine(dir, name);
                        if (tokens.All(t => lower.Contains(t)) && (filters == null || filters.MatchesMetadata(path)))
                        {
                            int score = 0;
                            foreach (var t in tokens) score += 100 + (lower.StartsWith(t, StringComparison.Ordinal) ? 60 : 0);
                            score -= depth * 4 + name.Length / 4;
                            hits.Add(new SearchHit { Path = path, Name = name, IsDir = isDir, Score = score });
                        }
                    }
                    if (isDir && !link && !name.StartsWith(".Trash-", StringComparison.Ordinal))
                        stack.Push((dir == "/" ? "/" + name : dir + "/" + name, depth + 1));
                }
            }
            catch { }
        }
        var top = hits.OrderByDescending(h => h.Score).ThenBy(h => h.Name.Length).Take(limit).ToList();
        foreach (var h in top)
        {
            h.Segments = FuzzySearch.Highlight(h.Name, tokens);
            var parent = Path.GetDirectoryName(h.Path) ?? "";
            string rel = parent;
            if (root != "/" && rel.Length >= root.Length && rel.StartsWith(root, StringComparison.Ordinal)) rel = rel[root.Length..].TrimStart('/');
            if (rel.Length == 0) rel = Path.GetFileName(root.TrimEnd('/'));
            h.Where = rel;
        }
        return (top, scanned);
    }
}
