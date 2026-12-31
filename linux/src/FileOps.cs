using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Orbit;

/// <summary>
/// Copy / move / delete with a progress window, conflict prompts and the Trash. (On Windows the shell does this;
/// here Orbit does it itself: permissions, times and symlinks are kept, moves on the same drive are instant renames.)
/// </summary>
public static class FileOps
{
    /// <summary>Raised when an operation fails for a reason other than the user cancelling.</summary>
    public static event Action<string> Failed;

    enum Conflict { Ask, Replace, Skip, KeepBoth }

    public static void Copy(IEnumerable<string> src, string dest, Window owner, bool renameOnCollision, Action done = null) =>
        Run(Loc.T("Copying"), src.ToList(), dest, false, renameOnCollision, owner, done);

    public static void Move(IEnumerable<string> src, string dest, Window owner, Action done = null) =>
        Run(Loc.T("Moving"), src.ToList(), dest, true, false, owner, done);

    /// <summary>Creates symbolic links for the given items inside <paramref name="dest"/> ("drop as link").</summary>
    public static void Link(IEnumerable<string> src, string dest, Window owner)
    {
        var list = src.ToList();
        _ = Task.Run(() =>
        {
            int made = 0;
            string error = null;
            foreach (var s in list)
            {
                try
                {
                    if (string.IsNullOrEmpty(s)) continue;
                    var name = Path.GetFileName(s.TrimEnd('/'));
                    if (name.Length == 0) continue;
                    var target = Path.Combine(dest, name);
                    int n = 1;
                    var stem = Path.GetFileNameWithoutExtension(name);
                    var ext = Path.GetExtension(name);
                    while (Exists(target)) target = Path.Combine(dest, $"{stem} ({n++}){ext}");
                    File.CreateSymbolicLink(target, s);
                    made++;
                }
                catch (Exception ex) { error ??= ex.Message; }
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (owner is MainWindow mw)
                {
                    if (error != null) mw.Toast(Loc.T("Couldn't create the link:") + " " + error);
                    else if (made > 0) mw.Toast(made == 1 ? Loc.T("Link created") : string.Format(Loc.T("{0} links created"), made.ToString("N0")));
                }
                if (error != null) Failed?.Invoke(error);
            });
        });
    }

    public static void Delete(IEnumerable<string> src, bool recycle, Window owner, Action done = null)
    {
        var list = src.ToList();
        if (list.Count == 0) return;
        var activity = (owner as MainWindow)?.BeginFileActivity(Loc.T("Deleting…"));
        _ = Task.Run(async () =>
        {
            using var deleteActivity = activity;
            var failed = new List<(string path, string error)>();
            var trashed = new List<(string orig, string data, string info)>();
            foreach (var p in list)
            {
                try
                {
                    if (recycle)
                    {
                        var t = RecycleBin.Trash(p);
                        trashed.Add((p, t.Data, t.Info));
                    }
                    else DeletePermanently(p);
                }
                catch (Exception ex)
                {
                    if (recycle && RecycleBin.GioTrash(p)) continue;
                    failed.Add((p, ex.Message));
                }
            }
            if (failed.Count > 0 && recycle)
            {
                // like Windows' "too big for the Recycle Bin" warning: offer to delete for good instead
                var names = string.Join("\n", failed.Take(5).Select(f => "• " + Path.GetFileName(f.path)));
                bool nuke = await Dispatcher.UIThread.InvokeAsync(() => Dialog.Ask(owner, "Can't move to the Trash",
                    $"{(failed.Count == 1 ? "This item" : $"These {failed.Count} items")} can't be moved to the Trash:\n\n{names}\n\n{failed[0].error}\n\nDelete {(failed.Count == 1 ? "it" : "them")} permanently instead? This can't be undone.",
                    Loc.T("Delete permanently"), Loc.T("Cancel"), warning: true, yesIsDefault: false));
                var still = new List<(string, string)>();
                if (nuke)
                    foreach (var (p, _) in failed)
                        try { DeletePermanently(p); } catch (Exception ex) { still.Add((p, ex.Message)); }
                failed = nuke ? still : new List<(string, string)>();
            }
            if (recycle && trashed.Count > 0)
            {
                // the trash locations are remembered here, so undo never has to scan the trash bins
                // (a scan walks every mount — pCloud/FUSE would block the UI)
                var entries = trashed.ToList();
                UndoStack.Push(Loc.T("Trash"), () =>
                {
                    var pick = new List<FileItem>();
                    foreach (var (orig, data, info) in entries)
                    {
                        bool isDir;
                        try { isDir = Directory.Exists(data); } catch { isDir = false; }
                        long size = 0;
                        if (!isDir) { try { size = new FileInfo(data).Length; } catch { } }
                        pick.Add(FileItem.Recycled(data, info, orig, DateTime.Now, size, isDir));
                    }
                    var (restored, errors) = RecycleBin.Restore(pick);
                    return errors.Count > 0 ? errors[0] : null;
                });
            }
            if (failed.Count > 0)
                Failed?.Invoke(failed.Count == 1 ? $"Couldn't delete “{Path.GetFileName(failed[0].path)}”: {failed[0].error}" : $"Couldn't delete {failed.Count} items: {failed[0].error}");
            try { done?.Invoke(); } catch { }
        });
    }

    public static void DeletePermanently(string p)
    {
        var fi = new FileInfo(p);
        if (fi.LinkTarget != null || File.Exists(p)) { File.Delete(p); return; }
        if (!Directory.Exists(p)) return;
        try { Directory.Delete(p, true); }
        catch (UnauthorizedAccessException)
        {
            // read-only folders inside: make them writable and try again
            foreach (var d in Directory.EnumerateDirectories(p, "*", SearchOption.AllDirectories).Prepend(p))
                try { File.SetUnixFileMode(d, File.GetUnixFileMode(d) | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.UserRead); } catch { }
            Directory.Delete(p, true);
        }
    }

    // ------------------------------------------------------------------
    // Copy / move
    // ------------------------------------------------------------------
    sealed class Job
    {
        public string Verb;
        public long TotalBytes, DoneBytes, CopiedBytes;
        public int DoneFiles;
        public volatile bool Measured;
        public string Current;
        public CancellationTokenSource Cts = new();
        public Conflict Policy = Conflict.Ask;
        public Window Owner;
        public Action HideProgress, ShowProgressSoon;
        public List<string> Errors = new();
    }

    static void Run(string verb, List<string> src, string dest, bool move, bool renameOnCollision, Window owner, Action done)
    {
        if (src.Count == 0 || dest == null) return;
        var job = new Job { Verb = verb, Owner = owner, Policy = renameOnCollision ? Conflict.KeepBoth : Conflict.Ask };
        var activity = (owner as MainWindow)?.BeginFileActivity(verb, $"{string.Join("\n", src.Take(3))}{(src.Count > 3 ? "\n…" : "")}\n→ {dest}");
        ProgressWindow win = null;
        var showTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        showTimer.Tick += (_, _) =>
        {
            showTimer.Stop();
            win = new ProgressWindow(job.Verb, src.Count, dest, () => job.Cts.Cancel());
            win.Show(owner);
            win.Update(job.DoneBytes, job.TotalBytes, job.Current);
        };
        var sample = System.Diagnostics.Stopwatch.StartNew();
        long lastCopiedBytes = 0;
        string speed = null;
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        tick.Tick += (_, _) =>
        {
            long doneBytes = Interlocked.Read(ref job.DoneBytes);
            long totalBytes = job.Measured ? job.TotalBytes : 0;
            if (sample.ElapsedMilliseconds >= 1000)
            {
                long copiedBytes = Interlocked.Read(ref job.CopiedBytes);
                speed = copiedBytes > 0
                    ? Fmt.Size((long)((copiedBytes - lastCopiedBytes) / sample.Elapsed.TotalSeconds)) + "/s"
                    : null;
                lastCopiedBytes = copiedBytes;
                sample.Restart();
            }
            win?.Update(doneBytes, totalBytes, job.Current, speed);
            activity?.Report(totalBytes > 0 ? Math.Clamp(100.0 * doneBytes / totalBytes, 0, 100) : null, speed);
        };
        job.HideProgress = () => { showTimer.Stop(); win?.Close(); win = null; };
        job.ShowProgressSoon = showTimer.Start;
        showTimer.Start();
        tick.Start();

        _ = Task.Run(() =>
        {
            var movedPairs = new List<(string from, string to)>();
            try
            {
                // sizes first, so the bar means something
                var sources = src.Select(path => (Path: path, Size: Measure(path, job.Cts.Token))).ToList();
                job.TotalBytes = sources.Sum(source => source.Size);
                job.Measured = true;
                foreach (var (s, size) in sources)
                {
                    job.Cts.Token.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(s.TrimEnd('/'));
                    var target = Path.Combine(dest, name);
                    if (!move && string.Equals(Path.GetDirectoryName(s), dest, StringComparison.Ordinal)) target = UniqueName(target);
                    if (move && RecycleBin.MountOf(s) == RecycleBin.MountOf(dest) && !Exists(target))
                    {
                        job.Current = name;
                        if (Directory.Exists(s) && new DirectoryInfo(s).LinkTarget == null) Directory.Move(s, target); else File.Move(s, target);
                        movedPairs.Add((s, target));
                        Interlocked.Add(ref job.DoneBytes, size);
                        continue;
                    }
                    var landed = Transfer(s, target, job, move);
                    if (move && landed != null) movedPairs.Add((s, landed));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { job.Errors.Add(ex.Message); }
            finally
            {
                if (move && movedPairs.Count > 0)
                {
                    var pairs = movedPairs;
                    UndoStack.Push(Loc.T("Move"), () => UndoStack.MoveBackAll(pairs));
                }
            }
            Dispatcher.UIThread.Post(() =>
            {
                showTimer.Stop();
                tick.Stop();
                win?.Close();
                activity?.Finish(job.Errors.Count > 0 ? $"{Loc.T("Failed")} · {job.Errors[0]}"
                    : job.Cts.IsCancellationRequested ? Loc.T("Cancelled") : Loc.T("Completed"));
            });
            if (job.Errors.Count > 0)
                Failed?.Invoke(job.Errors.Count == 1 ? $"Couldn't {(move ? "move" : "copy")}: {job.Errors[0]}" : $"{job.Errors.Count} items couldn't be {(move ? "moved" : "copied")}: {job.Errors[0]}");
            try { done?.Invoke(); } catch { }
        });
    }

    static bool Exists(string p) => File.Exists(p) || Directory.Exists(p) || new FileInfo(p).LinkTarget != null;

    static long Measure(string p, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        long bytes = 0;
        try
        {
            var fi = new FileInfo(p);
            if (fi.LinkTarget != null) return 0;
            if (fi.Exists) return fi.Length;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var f in new DirectoryInfo(p).EnumerateFiles("*", options))
            {
                ct.ThrowIfCancellationRequested();
                try { bytes += f.Length; } catch { }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return bytes;
    }

    static string Transfer(string src, string target, Job job, bool move)
    {
        var ct = job.Cts.Token;
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(src);
        bool isLink = info.LinkTarget != null;
        bool isDir = !isLink && Directory.Exists(src);

        if (isDir)
        {
            if (target == src || target.StartsWith(src.TrimEnd('/') + "/", StringComparison.Ordinal))
                throw new IOException($"“{Path.GetFileName(src)}” can't be put inside itself.");
            if (File.Exists(target))
            {
                var c = Resolve(job, target, true);
                if (c == Conflict.Skip) return null;
                if (c == Conflict.KeepBoth) target = UniqueName(target);
                else File.Delete(target);
            }
            // folders merge into an existing folder of the same name, like on Windows
            bool created = !Directory.Exists(target);
            Directory.CreateDirectory(target);
            foreach (var e in Directory.EnumerateFileSystemEntries(src).ToList())
                Transfer(e, Path.Combine(target, Path.GetFileName(e)), job, move);
            try
            {
                if (created) File.SetUnixFileMode(target, File.GetUnixFileMode(src));
                Directory.SetLastWriteTime(target, Directory.GetLastWriteTime(src));
            }
            catch { }
            if (move) { try { Directory.Delete(src, false); } catch (Exception ex) { job.Errors.Add($"{Path.GetFileName(src)}: {ex.Message}"); } }
            return created ? target : null;   // merged folders can't be moved back cleanly: no undo entry
        }

        job.Current = Path.GetFileName(src);
        if (Exists(target))
        {
            if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(src), StringComparison.Ordinal)) target = UniqueName(target);
            else
            {
                var c = Resolve(job, target, false);
                if (c == Conflict.Skip) { Interlocked.Add(ref job.DoneBytes, isLink ? 0 : info.Length); return null; }
                if (c == Conflict.KeepBoth) target = UniqueName(target);
                else if (Directory.Exists(target) && new FileInfo(target).LinkTarget == null) Directory.Delete(target, true);
                else File.Delete(target);
            }
        }
        try
        {
            if (isLink)
            {
                File.CreateSymbolicLink(target, info.LinkTarget!);
            }
            else
            {
                var tmp = target + ".orbit-part";
                using (var i = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20))
                using (var o = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    var buf = new byte[1 << 20];
                    int n;
                    while ((n = i.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (ct.IsCancellationRequested) break;
                        o.Write(buf, 0, n);
                        Interlocked.Add(ref job.DoneBytes, n);
                        Interlocked.Add(ref job.CopiedBytes, n);
                    }
                }
                if (ct.IsCancellationRequested) { try { File.Delete(tmp); } catch { } ct.ThrowIfCancellationRequested(); }
                File.Move(tmp, target, true);
                try
                {
                    File.SetUnixFileMode(target, File.GetUnixFileMode(src));
                    File.SetLastWriteTime(target, info.LastWriteTime);
                }
                catch { }
            }
            job.DoneFiles++;
            if (move) File.Delete(src);
            return target;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { job.Errors.Add($"{Path.GetFileName(src)}: {ex.Message}"); return null; }
    }

    static Conflict Resolve(Job job, string target, bool folderOverFile)
    {
        if (job.Policy != Conflict.Ask) return job.Policy;
        var name = Path.GetFileName(target);
        var where = Path.GetDirectoryName(target);
        var (choice, all) = Dialog.OnUi(async () =>
        {
            // the progress window would open on top of the question and hide its buttons
            job.HideProgress();
            var answer = await Dialog.Show(job.Owner, "Replace or skip",
                $"“{name}” already exists in {MainWindow.Display(where)}." + (folderOverFile ? "\nA file there has the same name as the folder you're copying." : ""),
                new[] { Loc.T("Cancel"), "Skip", "Keep both", "Replace" }, primary: 3, checkText: Loc.T("Do this for all conflicts"), cancel: 0);
            job.ShowProgressSoon();
            return answer;
        });
        var c = choice switch { 1 => Conflict.Skip, 2 => Conflict.KeepBoth, 3 => Conflict.Replace, _ => Conflict.Ask };
        if (c == Conflict.Ask) { job.Cts.Cancel(); job.Cts.Token.ThrowIfCancellationRequested(); }
        if (all) job.Policy = c;
        return c;
    }

    /// <summary>"name (2).ext" next to an existing item.</summary>
    public static string UniqueName(string path)
    {
        if (!Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var file = Path.GetFileName(path);
        var ext = Directory.Exists(path) ? "" : Path.GetExtension(file);
        var stem = file[..^ext.Length];
        for (int i = 2; ; i++)
        {
            var p = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!Exists(p)) return p;
        }
    }

    /// <summary>Plain recursive copy without UI (used by restore across drives).</summary>
    public static void CopyTree(string src, string dest)
    {
        if (File.Exists(src)) { File.Copy(src, dest); return; }
        Directory.CreateDirectory(dest);
        foreach (var e in Directory.EnumerateFileSystemEntries(src))
        {
            var t = Path.Combine(dest, Path.GetFileName(e));
            var fi = new FileInfo(e);
            if (fi.LinkTarget != null) File.CreateSymbolicLink(t, fi.LinkTarget);
            else if (Directory.Exists(e)) CopyTree(e, t);
            else File.Copy(e, t);
        }
    }
}

/// <summary>The small "Copying 3 items to Downloads" window with a progress bar and Cancel.</summary>
public sealed class ProgressWindow : OrbitWindow
{
    readonly ProgressBar bar;
    readonly TextBlock detail, title;
    readonly int count;
    readonly string verb, dest;

    public ProgressWindow(string verb, int count, string dest, Action cancel)
    {
        this.verb = verb;
        this.count = count;
        this.dest = dest;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Title = verb;
        var stack = new StackPanel { Margin = new Thickness(22, 16, 22, 18) };
        title = new TextBlock { FontWeight = FontWeight.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis,
            Text = $"{verb} {(count == 1 ? "1 item" : $"{count} items")} to “{MainWindow.Display(dest)}”" };
        DragArea(title);
        stack.Children.Add(title);
        bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 6, Margin = new Thickness(0, 14, 0, 0), CornerRadius = new CornerRadius(3) };
        stack.Children.Add(bar);
        detail = new TextBlock { FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        detail.Bind(TextBlock.ForegroundProperty, detail.GetResourceObservable("MutedBrush"));
        stack.Children.Add(detail);
        var b = new Button { Content = Loc.T("Cancel"), Classes = { "dlg" }, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        b.Click += (_, _) => { cancel(); detail.Text = Loc.T("Stopping…"); };
        stack.Children.Add(b);
        SetBody(stack);
    }

    public void Update(long done, long total, string current, string speed = null)
    {
        bar.Value = total > 0 ? Math.Min(1, (double)done / total) : 0;
        bar.IsIndeterminate = total == 0;
        detail.Text = (total > 0 ? $"{Fmt.Size(done)} of {Fmt.Size(total)}" : "Preparing…") + (speed == null ? "" : "  ·  " + speed)
            + (string.IsNullOrEmpty(current) ? "" : "  ·  " + current);
    }
}
