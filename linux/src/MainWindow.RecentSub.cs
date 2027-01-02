using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Orbit;

/// <summary>
/// Optional extension of the "Recently added" section: also lists new files and folders from every subfolder.
/// The open folder is re-read in the background every few seconds instead of being watched recursively, because a
/// watch per subfolder would use up the system's inotify limit in big trees such as Home.
/// </summary>
public partial class MainWindow
{
    const int SubRecentMax = 200;
    static readonly TimeSpan SubScanBudget = TimeSpan.FromSeconds(3);

    List<FileItem> subRecent = new();
    string subRecentPath;
    DispatcherTimer subRecentTimer;
    CancellationTokenSource subRecentCts;

    bool CanShowSubRecent() => S.RecentAddedSubfolders && S.ViewMode != "tree" && CanShowRecentAdded();

    /// <summary>The subfolder items that belong into the section right now.</summary>
    IEnumerable<FileItem> VisibleSubRecent(DateTime now)
    {
        if (subRecent.Count == 0 || !CanShowSubRecent() || !Same(subRecentPath, current.Path)) return Enumerable.Empty<FileItem>();
        var cutoff = Grouping.RecentAddedCutoff(now);
        return subRecent.Where(f => FilterItem(f) && Grouping.IsRecentAdded(f, cutoff));
    }

    void StopSubRecent()
    {
        subRecentTimer?.Stop();
        subRecentCts?.Cancel();
    }

    internal void SetRecentAddedSubfolders(bool on)
    {
        S.RecentAddedSubfolders = on;
        SaveSoon();
        ScanSubRecent();
    }

    async void ScanSubRecent()
    {
        StopSubRecent();
        if (!CanShowSubRecent())
        {
            if (subRecent.Count == 0) return;
            subRecent = new();
            RefreshView();
            UpdateStatus();
            return;
        }
        var cts = subRecentCts = new CancellationTokenSource();
        var path = current.Path;
        var cutoff = Grouping.RecentAddedCutoff(DateTime.Now);
        var sw = Stopwatch.StartNew();
        var known = Same(subRecentPath, path) ? subRecent.ToDictionary(f => f.FullPath, StringComparer.Ordinal) : new();
        List<FileItem> found;
        try
        {
            found = await Task.Run(() =>
            {
                var l = new List<FileItem>();
                foreach (var (p, added) in FindSubRecent(path, cutoff, cts.Token))
                {
                    // unchanged items stay the same object, so selection and thumbnails survive
                    var f = known.TryGetValue(p, out var old) && old.Added == added ? old : FileItem.TryFromPath(p);
                    if (f == null) continue;
                    f.RecentFrom ??= Path.GetRelativePath(path, Path.GetDirectoryName(p)!);
                    l.Add(f);
                }
                return l;
            });
        }
        catch (Exception) { found = null; }
        if (cts.IsCancellationRequested || !CanShowSubRecent() || !Same(path, current.Path)) return;

        if (found != null && !loading && !subRecent.Any(f => f.IsRenaming) && !items.Any(f => f.IsRenaming)
            && !(Same(subRecentPath, path) && found.SequenceEqual(subRecent)))
        {
            subRecent = found;
            subRecentPath = path;
            foreach (var f in found)
            {
                ApplyTags(f);
                f.IsCut = cutPaths.Contains(f.FullPath);
            }
            RefreshView();
            UpdateStatus();
        }

        if (subRecentTimer == null)
        {
            subRecentTimer = new DispatcherTimer(DispatcherPriority.Background);
            subRecentTimer.Tick += (_, _) => { if (WindowState != WindowState.Minimized) ScanSubRecent(); };
        }
        // big trees are read less often, so this never takes more than a few percent of one core
        subRecentTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(3000, sw.ElapsedMilliseconds * 25));
        subRecentTimer.Start();
    }

    /// <summary>Newest first, nearest folders first when time runs out. Skips hidden folders, links and other mounts.</summary>
    static List<(string Path, DateTime Added)> FindSubRecent(string root, DateTime cutoff, CancellationToken ct)
    {
        var hits = new List<(string Path, DateTime Added)>();
        var mounts = new HashSet<string>(StringComparer.Ordinal);
        string rootMount = "", rootFs = "";
        foreach (var (m, _, fs) in RecycleBin.Mounts())
        {
            mounts.Add(m);
            if (m.Length >= rootMount.Length && (m == "/" || root == m || root.StartsWith(m + "/", StringComparison.Ordinal))) (rootMount, rootFs) = (m, fs);
        }
        // network shares and cloud drives: reading the whole tree would be slow or cause downloads
        if (rootFs is "nfs" or "nfs4" or "cifs" or "smb3" || rootFs.StartsWith("fuse.", StringComparison.Ordinal)) return hits;

        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
        var sw = Stopwatch.StartNew();
        var queue = new Queue<string>();
        queue.Enqueue(root);
        while (queue.Count > 0 && sw.Elapsed < SubScanBudget)
        {
            ct.ThrowIfCancellationRequested();
            var dir = queue.Dequeue();
            try
            {
                var entries = new FileSystemEnumerable<(string Path, bool IsDir, bool IsLink)>(dir,
                    (ref FileSystemEntry e) => (e.ToFullPath(), e.IsDirectory, e.IsDirectory && (e.Attributes & FileAttributes.ReparsePoint) != 0), opts);
                foreach (var (p, isDir, isLink) in entries)
                {
                    bool real = isDir && !isLink;
                    if (real && !mounts.Contains(p) && !Path.GetFileName(p.AsSpan()).StartsWith(".")) queue.Enqueue(p);
                    if (dir == root || p.EndsWith(".orbit-part", StringComparison.Ordinal)) continue; // the folder's own items are listed anyway
                    if (Posix.AddedTime(p, real, out var added) && added >= cutoff) hits.Add((p, added));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return hits.OrderByDescending(h => h.Added).ThenBy(h => h.Path, StringComparer.Ordinal).Take(SubRecentMax).ToList();
    }
}
