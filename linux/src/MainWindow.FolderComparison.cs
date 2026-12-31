using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Interactivity;

namespace Orbit;

public partial class MainWindow
{
    CancellationTokenSource folderComparison;
    readonly List<FileItem> comparisonMarks = new();

    void ClearFolderComparison()
    {
        folderComparison?.Cancel();
        folderComparison = null;
        foreach (var item in comparisonMarks) item.SetComparison(null);
        comparisonMarks.Clear();
    }

    async void CompareFolders_Click(object sender, RoutedEventArgs e)
    {
        var left = current?.Path;
        var right = splitPath;
        if (!SafeDirExists(left) || !SafeDirExists(right))
        {
            Toast(Loc.T("Select two filesystem folders to compare"));
            return;
        }

        ClearFolderComparison();
        using var cancellation = new CancellationTokenSource();
        folderComparison = cancellation;
        using var activity = BeginFileActivity(Loc.T("Comparing folders…"));
        try
        {
            var (leftMarks, rightMarks) = await Task.Run(() => CompareFolders(left, right, cancellation.Token));
            if (folderComparison != cancellation) return;
            ApplyComparison(left, leftMarks, view.Concat(treeRows));
            ApplyComparison(right, rightMarks, SplitList.ItemsSource?.OfType<FileItem>() ?? Enumerable.Empty<FileItem>());
            if (leftMarks.Count + rightMarks.Count == 0)
                Toast(Loc.T("No differences in size or modification time"));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (folderComparison == cancellation)
                Toast($"{Loc.T("Folder comparison failed")}: {ex.Message}");
        }
        finally
        {
            if (folderComparison == cancellation) folderComparison = null;
        }
    }

    void ApplyComparison(string root, Dictionary<string, string> marks, IEnumerable<FileItem> items)
    {
        foreach (var item in items)
        {
            if (string.IsNullOrEmpty(item.FullPath)) continue;
            if (!marks.TryGetValue(Path.GetRelativePath(root, item.FullPath), out var mark)) continue;
            item.SetComparison(Loc.T(mark));
            comparisonMarks.Add(item);
        }
    }

    internal static (Dictionary<string, string> left, Dictionary<string, string> right) CompareFolders(
        string left, string right, CancellationToken cancellation)
    {
        var leftMarks = new Dictionary<string, string>(StringComparer.Ordinal);
        var rightMarks = new Dictionary<string, string>(StringComparer.Ordinal);
        var pending = new Stack<(string relative, string left, string right)>();
        pending.Push(("", left, right));

        while (pending.TryPop(out var folder))
        {
            cancellation.ThrowIfCancellationRequested();
            var rightEntries = ReadComparisonEntries(folder.right, cancellation);
            foreach (var (name, entry) in ReadComparisonEntries(folder.left, cancellation))
            {
                cancellation.ThrowIfCancellationRequested();
                var relative = Path.Combine(folder.relative, name);
                if (!rightEntries.Remove(name, out var peer))
                {
                    Mark(leftMarks, relative, "Only left");
                    MarkParents(rightMarks, relative);
                    continue;
                }

                string difference = null;
                if (entry.IsDirectory != peer.IsDirectory || entry.IsLink != peer.IsLink)
                    difference = "Different entry type";
                else if (entry.IsLink)
                    difference = entry.LinkTarget == peer.LinkTarget ? null : "Different link target";
                else if (entry.IsDirectory)
                    pending.Push((relative, entry.Path, peer.Path));
                else if (entry.Size != peer.Size)
                    difference = entry.Modified == peer.Modified ? "Different size" : "Different size and modification time";
                else if (entry.Modified != peer.Modified)
                    difference = "Different modification time";

                if (difference == null) continue;
                Mark(leftMarks, relative, difference);
                Mark(rightMarks, relative, difference);
            }
            foreach (var name in rightEntries.Keys)
            {
                cancellation.ThrowIfCancellationRequested();
                var relative = Path.Combine(folder.relative, name);
                Mark(rightMarks, relative, "Only right");
                MarkParents(leftMarks, relative);
            }
        }
        return (leftMarks, rightMarks);
    }

    static void Mark(Dictionary<string, string> marks, string path, string reason)
    {
        marks[path] = reason;
        MarkParents(marks, path);
    }

    static void MarkParents(Dictionary<string, string> marks, string path)
    {
        for (var parent = Path.GetDirectoryName(path); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            if (!marks.TryAdd(parent, "Differences in subfolders")) break;
    }

    readonly record struct ComparisonEntry(string Path, bool IsDirectory, bool IsLink, string LinkTarget, long Size, DateTime Modified);

    static Dictionary<string, ComparisonEntry> ReadComparisonEntries(string path, CancellationToken token)
    {
        var entries = new Dictionary<string, ComparisonEntry>(StringComparer.Ordinal);
        foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            bool directory = item.Attributes.HasFlag(FileAttributes.Directory);
            bool link = item.Attributes.HasFlag(FileAttributes.ReparsePoint);
            entries.Add(item.Name, new(item.FullName, directory, link, link ? item.LinkTarget : null,
                !directory && !link && item is FileInfo file ? file.Length : 0,
                directory || link ? default : item.LastWriteTimeUtc));
        }
        return entries;
    }
}
