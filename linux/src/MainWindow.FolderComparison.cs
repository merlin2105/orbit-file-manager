using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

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

        if (Posix.IsInside(left, right) || Posix.IsInside(right, left))
        {
            Toast(Loc.T("One of these folders is inside the other, so they can't be compared."));
            return;
        }

        ClearFolderComparison();
        using var cancellation = new CancellationTokenSource();
        folderComparison = cancellation;
        var activity = BeginFileActivity(Loc.T("Comparing folders…"), $"{Display(left)} ↔ {Display(right)}", changesFiles: false);
        activity.SetCancel(() => cancellation.Cancel());
        try
        {
            var (leftMarks, rightMarks, actions) = await Task.Run(() => CompareFoldersDetailed(left, right, cancellation.Token));
            if (folderComparison != cancellation) { activity.Dispose(); return; }
            ApplyComparison(left, leftMarks, view.Concat(treeRows));
            ApplyComparison(right, rightMarks, SplitList.ItemsSource?.OfType<FileItem>() ?? Enumerable.Empty<FileItem>());
            activity.Finish(Loc.T("Completed"));
            if (leftMarks.Count + rightMarks.Count == 0)
            {
                Toast(Loc.T("No differences in size or modification time"));
                return;
            }
            if (actions.Count > 0)
                ShowSyncDialog(left, right, actions);
        }
        catch (OperationCanceledException) { activity.Finish(Loc.T("Cancelled"), cancelled: true); }
        catch (Exception ex)
        {
            activity.Finish(Loc.T("Failed"), ex.Message, isError: true);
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

    internal sealed record SyncAction(string Relative, string SourcePath, string TargetPath, bool IsDirectory, long Size, string Direction, string Reason, bool IsConflict);

    internal static (Dictionary<string, string> left, Dictionary<string, string> right) CompareFolders(
        string left, string right, CancellationToken cancellation)
    {
        var (l, r, _) = CompareFoldersDetailed(left, right, cancellation);
        return (l, r);
    }

    internal static (Dictionary<string, string> left, Dictionary<string, string> right, List<SyncAction> actions) CompareFoldersDetailed(
        string left, string right, CancellationToken cancellation)
    {
        var leftMarks = new Dictionary<string, string>(StringComparer.Ordinal);
        var rightMarks = new Dictionary<string, string>(StringComparer.Ordinal);
        var actions = new List<SyncAction>();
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
                    if (!entry.IsLink)
                        actions.Add(new SyncAction(relative, entry.Path, Path.Combine(folder.right, name), entry.IsDirectory, entry.Size, "L→R", "Only left", false));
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
                MarkParents(rightMarks, relative);
                Mark(rightMarks, relative, difference);
                if (!entry.IsDirectory && !peer.IsDirectory && !entry.IsLink && !peer.IsLink)
                {
                    if (entry.Modified > peer.Modified)
                        actions.Add(new SyncAction(relative, entry.Path, peer.Path, false, entry.Size, "L→R", "Newer on left", false));
                    else if (peer.Modified > entry.Modified)
                        actions.Add(new SyncAction(relative, peer.Path, entry.Path, false, peer.Size, "R→L", "Newer on right", false));
                    else
                        actions.Add(new SyncAction(relative, entry.Path, peer.Path, false, entry.Size, "L→R", "Same timestamp, different size", true));
                }
            }
            foreach (var (name, peer) in rightEntries)
            {
                cancellation.ThrowIfCancellationRequested();
                var relative = Path.Combine(folder.relative, name);
                Mark(rightMarks, relative, "Only right");
                MarkParents(leftMarks, relative);
                if (!peer.IsLink)
                    actions.Add(new SyncAction(relative, peer.Path, Path.Combine(folder.left, name), peer.IsDirectory, peer.Size, "R→L", "Only right", false));
            }
        }
        return (leftMarks, rightMarks, actions.OrderBy(a => a.Relative, StringComparer.CurrentCultureIgnoreCase).ToList());
    }

    void ShowSyncDialog(string left, string right, List<SyncAction> actions)
    {
        var win = new OrbitWindow
        {
            Title = Loc.T("Folder Sync"),
            Width = 760,
            Height = 520,
            MinWidth = 560,
            MinHeight = 360,
            CanResize = true,
        };
        var root = new DockPanel();
        var tb = Ui.TitleBar(win, "\ue8ab", Loc.T("Folder Sync"), out _, out _, win.Close);
        DockPanel.SetDock(tb, Dock.Top);
        root.Children.Add(tb);
        var l1 = Ui.Line();
        DockPanel.SetDock(l1, Dock.Top);
        root.Children.Add(l1);

        var header = new StackPanel { Spacing = 8, Margin = new Thickness(18, 12, 18, 10) };
        header.Children.Add(Ui.Sub($"{Display(left)}  ({left})\n↔  {Display(right)}  ({right})"));

        string mode = "both";
        var rowsPanel = new StackPanel { Spacing = 4, Margin = new Thickness(18, 10, 18, 12) };
        var activeChecks = new List<(SyncAction Action, CheckBox Check)>();
        var summary = Ui.Sub("");
        var applyBtn = Ui.Dlg(Loc.T("Apply sync"), primary: true);
        var modeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var segBoth = Ui.Seg(Loc.T("Two-way (newest)"), "syncmode", true);
        segBoth.Click += (_, _) => { mode = "both"; RebuildRows(); };
        var segLR = Ui.Seg(Loc.T("Left → Right"), "syncmode", false);
        segLR.Click += (_, _) => { mode = "lr"; RebuildRows(); };
        var segRL = Ui.Seg(Loc.T("Right → Left"), "syncmode", false);
        segRL.Click += (_, _) => { mode = "rl"; RebuildRows(); };
        modeRow.Children.Add(Ui.SegBar(segBoth, segLR, segRL));
        header.Children.Add(modeRow);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var l2 = Ui.Line();
        DockPanel.SetDock(l2, Dock.Top);
        root.Children.Add(l2);

        void UpdateSummary()
        {
            var sel = activeChecks.Where(x => x.Check.IsChecked == true).Select(x => x.Action).ToList();
            long bytes = sel.Sum(x => x.Size);
            summary.Text = sel.Count == 0
                ? Loc.T("No actions selected")
                : string.Format(Loc.T("{0} item(s)  ·  {1}"), sel.Count, Fmt.Size(bytes));
            applyBtn.IsEnabled = sel.Count > 0;
        }

        void RebuildRows()
        {
            rowsPanel.Children.Clear();
            activeChecks.Clear();
            var filtered = actions.Where(a => mode == "both" || (mode == "lr" ? a.Direction == "L→R" : a.Direction == "R→L")).ToList();
            if (filtered.Count == 0)
            {
                rowsPanel.Children.Add(Ui.Sub(Loc.T("Nothing to sync in this direction.")));
                UpdateSummary();
                return;
            }
            foreach (var a in filtered)
            {
                var chk = Ui.Check(null, !a.IsConflict);
                chk.VerticalAlignment = VerticalAlignment.Center;
                chk.Click += (_, _) => UpdateSummary();
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,48,*,Auto,Auto"), ColumnSpacing = 10 };
                row.Children.Add(chk);
                var dirTb = new TextBlock
                {
                    Text = a.Direction,
                    FontSize = 11.5,
                    FontWeight = FontWeight.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                }.Brush(TextBlock.ForegroundProperty, a.IsConflict ? "SectionBrush" : "AccentBrush");
                Grid.SetColumn(dirTb, 1);
                row.Children.Add(dirTb);
                var nameTb = new TextBlock
                {
                    Text = a.Relative,
                    FontSize = 12.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                }.Brush(TextBlock.ForegroundProperty, "TextBrush");
                Grid.SetColumn(nameTb, 2);
                row.Children.Add(nameTb);
                var reasonTb = Ui.Sub(Loc.T(a.Reason));
                reasonTb.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(reasonTb, 3);
                row.Children.Add(reasonTb);
                var sizeTb = Ui.Sub(a.IsDirectory ? Loc.T("Folder") : Fmt.Size(a.Size));
                sizeTb.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(sizeTb, 4);
                row.Children.Add(sizeTb);

                rowsPanel.Children.Add(Ui.Row(row, new Thickness(10, 6), new Thickness(0)));
                activeChecks.Add((a, chk));
            }
            UpdateSummary();
        }

        var footer = new DockPanel { Margin = new Thickness(18, 10, 18, 12) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var closeBtn = Ui.Dlg(Loc.T("Close"));
        closeBtn.Click += (_, _) => win.Close();
        btns.Children.Add(applyBtn);
        btns.Children.Add(closeBtn);
        DockPanel.SetDock(btns, Dock.Right);
        footer.Children.Add(btns);
        summary.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(summary);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var l3 = Ui.Line();
        DockPanel.SetDock(l3, Dock.Bottom);
        root.Children.Add(l3);

        applyBtn.Click += (_, _) =>
        {
            var chosen = activeChecks.Where(x => x.Check.IsChecked == true).Select(x => x.Action).ToList();
            if (chosen.Count == 0) return;
            win.Close();
            ExecuteSync(left, right, chosen);
        };

        root.Children.Add(new ScrollViewer { Content = rowsPanel });
        RebuildRows();
        win.SetBody(root);
        win.KeyDown += (_, ke) => { if (ke.Key == Key.Escape) { win.Close(); ke.Handled = true; } };
        win.Show(this);
    }

    void ExecuteSync(string left, string right, List<SyncAction> chosen)
    {
        var cts = new CancellationTokenSource();
        var activity = BeginFileActivity(Loc.T("Syncing folders…"), $"{Display(left)} ↔ {Display(right)} ({chosen.Count})");
        activity.SetTarget(right).SetCancel(() => cts.Cancel());
        _ = Task.Run(() =>
        {
            var errors = new List<string>();
            int done = 0;
            try
            {
                foreach (var a in chosen)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    try
                    {
                        if (a.IsDirectory)
                            FileOps.CopyTree(a.SourcePath, a.TargetPath);
                        else
                        {
                            var parent = Path.GetDirectoryName(a.TargetPath);
                            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                            var tmp = a.TargetPath + ".orbit-part";
                            File.Copy(a.SourcePath, tmp, true);
                            File.Move(tmp, a.TargetPath, true);
                            try
                            {
                                File.SetUnixFileMode(a.TargetPath, File.GetUnixFileMode(a.SourcePath));
                                File.SetLastWriteTimeUtc(a.TargetPath, File.GetLastWriteTimeUtc(a.SourcePath));
                            }
                            catch { }
                        }
                    }
                    catch (Exception ex) { errors.Add($"{a.Relative}: {ex.Message}"); }
                    done++;
                    activity.Report(100.0 * done / chosen.Count);
                }
            }
            catch (OperationCanceledException) { }
            Dispatcher.UIThread.Post(() =>
            {
                if (errors.Count > 0)
                    activity.Finish(Loc.T("Failed"), string.Join("\n", errors), isError: true);
                else if (cts.IsCancellationRequested)
                    activity.Finish(Loc.T("Cancelled"), cancelled: true);
                else
                {
                    activity.Finish(Loc.T("Completed"));
                    Toast(string.Format(Loc.T("Synced {0} item(s)"), done));
                }
                LoadCurrent(keepSelection: true);
                if (splitPath != null && Same(splitPath, right)) LoadSplit(keepSelection: true);
                ClearFolderComparison();
                cts.Dispose();
            });
        });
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
