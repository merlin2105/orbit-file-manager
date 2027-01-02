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
        var cts = new CancellationTokenSource();
        var activity = (owner as MainWindow)?.BeginFileActivity(Loc.T("Deleting…"),
            string.Join("\n", list.Take(3)) + (list.Count > 3 ? "\n…" : ""));
        activity?.SetCancel(() => cts.Cancel());
        _ = Task.Run(async () =>
        {
            var failed = new List<(string path, string error)>();
            var trashed = new List<(string orig, string data, string info)>();
            int processed = 0;
            bool cancelled = false;
            foreach (var p in list)
            {
                if (cts.IsCancellationRequested) { cancelled = true; break; }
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
                    if (recycle && RecycleBin.GioTrash(p)) { processed++; continue; }
                    failed.Add((p, ex.Message));
                }
                processed++;
                activity?.Report(100.0 * processed / list.Count);
            }
            if (failed.Count > 0 && recycle && !cancelled)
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
                    return UndoStack.Summary(errors);
                });
            }
            if (failed.Count > 0)
            {
                var details = string.Join("\n", failed.Select(f => $"{Path.GetFileName(f.path)}: {f.error}"));
                activity?.Finish(Loc.T("Failed"), details, isError: true);
                Failed?.Invoke(failed.Count == 1 ? $"Couldn't delete “{Path.GetFileName(failed[0].path)}”: {failed[0].error}" : $"Couldn't delete {failed.Count} items: {failed[0].error}");
            }
            else if (cancelled)
                activity?.Finish(Loc.T("Cancelled"), cancelled: true);
            else
                activity?.Finish(Loc.T("Completed"));
            cts.Dispose();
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
            Unlock(p);
            Directory.Delete(p, true);
        }
        static void Unlock(string dir)
        {
            try { File.SetUnixFileMode(dir, File.GetUnixFileMode(dir) | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.UserRead); } catch { }
            try
            {
                foreach (var d in new DirectoryInfo(dir).EnumerateDirectories())
                    if (d.LinkTarget == null) Unlock(d.FullName); // a link's target is none of our business
            }
            catch { }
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
        public bool FlushMoves;
        public string Current;
        public CancellationTokenSource Cts = new();
        public ManualResetEventSlim PauseGate = new(true);
        public volatile bool Paused;
        public Conflict Policy = Conflict.Ask;
        public Window Owner;
        public Action HideProgress, ShowProgressSoon;
        public List<string> Errors = new();
    }

    static void Run(string verb, List<string> src, string dest, bool move, bool renameOnCollision, Window owner, Action done)
    {
        if (src.Count == 0 || dest == null) return;
        var job = new Job { Verb = verb, Owner = owner, Policy = renameOnCollision ? Conflict.KeepBoth : Conflict.Ask };
        job.FlushMoves = move && OnNetwork(dest);
        var activity = (owner as MainWindow)?.BeginFileActivity(verb, $"{string.Join("\n", src.Take(3))}{(src.Count > 3 ? "\n…" : "")}\n→ {dest}");
        var sample = System.Diagnostics.Stopwatch.StartNew();
        long lastCopiedBytes = 0;
        string speed = null;
        void SetPaused(bool p)
        {
            job.Paused = p;
            if (p) { job.PauseGate.Reset(); speed = null; }
            else { lastCopiedBytes = Interlocked.Read(ref job.CopiedBytes); sample.Restart(); job.PauseGate.Set(); }
            activity?.SetPausedState(p);
        }
        activity?.SetTarget(dest)
            .SetCancel(() => { job.Paused = false; job.PauseGate.Set(); job.Cts.Cancel(); })
            .SetPause(SetPaused);
        ProgressWindow win = null;
        var showTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        showTimer.Tick += (_, _) =>
        {
            showTimer.Stop();
            win = new ProgressWindow(job.Verb, src.Count, dest, () => { job.Paused = false; job.PauseGate.Set(); job.Cts.Cancel(); }, p => SetPaused(p));
            win.Show(owner);
            win.Update(job.DoneBytes, job.TotalBytes, job.Current, speed, job.Paused);
        };
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        tick.Tick += (_, _) =>
        {
            long doneBytes = Interlocked.Read(ref job.DoneBytes);
            long totalBytes = job.Measured ? job.TotalBytes : 0;
            if (!job.Paused && sample.ElapsedMilliseconds >= 1000)
            {
                long copiedBytes = Interlocked.Read(ref job.CopiedBytes);
                speed = copiedBytes > 0
                    ? Fmt.Size((long)((copiedBytes - lastCopiedBytes) / sample.Elapsed.TotalSeconds)) + "/s"
                    : null;
                lastCopiedBytes = copiedBytes;
                sample.Restart();
            }
            win?.Update(doneBytes, totalBytes, job.Current, job.Paused ? null : speed, job.Paused);
            activity?.Report(totalBytes > 0 ? Math.Clamp(100.0 * doneBytes / totalBytes, 0, 100) : null, job.Paused ? null : speed);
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
                    job.PauseGate.Wait(job.Cts.Token);
                    job.Cts.Token.ThrowIfCancellationRequested();
                    try { One(s, size); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { job.Errors.Add(ex.Message); } // the other items still get their turn
                }
                void One(string s, long size)
                {
                    var name = Path.GetFileName(s.TrimEnd('/'));
                    var target = Path.Combine(dest, name);
                    if (!move && string.Equals(Path.GetDirectoryName(s), dest, StringComparison.Ordinal)) target = UniqueName(target);
                    if (move && RecycleBin.MountOf(s) == RecycleBin.MountOf(dest) && !Exists(target))
                    {
                        job.Current = name;
                        try
                        {
                            if (Directory.Exists(s) && new DirectoryInfo(s).LinkTarget == null) Directory.Move(s, target); else File.Move(s, target);
                            movedPairs.Add((s, target));
                            Interlocked.Add(ref job.DoneBytes, size);
                            return;
                        }
                        catch (IOException) when (!Exists(target)) { } // really another drive (reached through a link, Btrfs subvolume): copy instead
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
                if (job.Errors.Count > 0)
                    activity?.Finish(Loc.T("Failed"), string.Join("\n", job.Errors), isError: true);
                else if (job.Cts.IsCancellationRequested)
                    activity?.Finish(Loc.T("Cancelled"), cancelled: true);
                else
                    activity?.Finish(Loc.T("Completed"));
            });
            job.PauseGate.Dispose();
            job.Cts.Dispose();
            if (job.Errors.Count > 0)
                Failed?.Invoke(job.Errors.Count == 1 ? $"Couldn't {(move ? "move" : "copy")}: {job.Errors[0]}" : $"{job.Errors.Count} items couldn't be {(move ? "moved" : "copied")}: {job.Errors[0]}");
            try { done?.Invoke(); } catch { }
        });
    }

    static bool Exists(string p) => File.Exists(p) || Directory.Exists(p) || new FileInfo(p).LinkTarget != null;

    // ------------------------------------------------------------------
    // Renaming
    // ------------------------------------------------------------------
    /// <summary>True when <paramref name="dest"/> is only another spelling of <paramref name="src"/> (a.txt → A.txt on a drive that ignores case).</summary>
    static bool SameEntry(string src, string dest) =>
        string.Equals(src, dest, StringComparison.OrdinalIgnoreCase) && Posix.SameFile(src, dest) && Posix.SameFile(dest, src)
        && !Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(dest)!).Contains(dest); // both names listed: two hard links, not one file

    /// <summary>True when renaming to <paramref name="dest"/> would hit another item.</summary>
    public static bool NameTaken(string src, string dest) => Exists(dest) && !SameEntry(src, dest);

    /// <summary>Renames a file, folder or link; never overwrites anything.</summary>
    public static void Rename(string src, string dest)
    {
        if (!Exists(src)) throw new FileNotFoundException(string.Format(Loc.T("“{0}” no longer exists"), Path.GetFileName(src)));
        if (NameTaken(src, dest)) throw new IOException(string.Format(Loc.T("“{0}” already exists"), Path.GetFileName(dest)));
        if (!Exists(dest)) { Put(src, dest); return; }
        // the kernel ignores a rename that only changes the case, so take a detour
        var tmp = DetourName(src);
        Put(src, tmp);
        try { Put(tmp, dest); } catch { Put(tmp, src); throw; }

        static void Put(string a, string b)
        {
            if (Directory.Exists(a)) Directory.Move(a, b); else File.Move(a, b); // (File.Move refuses links to folders)
        }
    }

    static string DetourName(string path) => Path.Combine(Path.GetDirectoryName(path)!, ".orbit-" + Guid.NewGuid().ToString("N")[..12]);

    /// <summary>
    /// Renames several items, also when they take over each other's names (1→2, 2→3, or a swap). Never overwrites; what can't be
    /// renamed keeps its name. Done: the renamed items. Steps: every rename as it happened, detours included.
    /// </summary>
    /// <param name="parentsFirst">For undoing: a renamed folder comes back before the items inside it.</param>
    public static (List<(string from, string to)> Done, List<(string from, string to)> Steps, List<string> Errors) RenameAll(IEnumerable<(string from, string to)> pairs, bool parentsFirst = false)
    {
        var done = new List<(string from, string to)>();
        var steps = new List<(string from, string to)>();
        var errors = new List<string>();
        var folders = pairs.GroupBy(p => Path.GetDirectoryName(p.from)).OrderBy(g => parentsFirst ? g.Key.Length : -g.Key.Length);
        foreach (var folder in folders)
        {
            var left = new Dictionary<string, string>(StringComparer.Ordinal);
            var taken = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (from, to) in folder)
                if (taken.Add(to)) left[from] = to;
                else errors.Add(string.Format(Loc.T("“{0}” already exists"), Path.GetFileName(to)));
            foreach (var first in left.Keys.ToList())
            {
                if (!left.ContainsKey(first)) continue;
                // everything that has to make room before this one, up to a free name or back to the start
                var chain = new List<string> { first };
                while (left.TryGetValue(left[chain[^1]], out _) && left[chain[^1]] != first) chain.Add(left[chain[^1]]);
                if (left[chain[^1]] == first && chain.Count > 1) Circle(chain.Select(from => (from, left[from])).ToList());
                else
                    for (int i = chain.Count - 1; i >= 0; i--)
                        try { Rename(chain[i], left[chain[i]]); done.Add((chain[i], left[chain[i]])); steps.Add(done[^1]); }
                        catch (Exception ex) { errors.Add(ex.Message); }
                foreach (var from in chain) left.Remove(from);
            }
        }
        return (done, steps, errors);

        void Circle(List<(string from, string to)> circle)
        {
            var tmp = DetourName(circle[0].from);
            var plan = circle.Skip(1).Reverse().Prepend((circle[0].from, tmp)).Append((tmp, circle[0].to)).ToList();
            int n = 0;
            try
            {
                for (; n < plan.Count; n++) Rename(plan[n].Item1, plan[n].Item2);
                done.AddRange(circle);
                steps.AddRange(plan);
            }
            catch (Exception ex)
            {
                while (--n >= 0) try { Rename(plan[n].Item2, plan[n].Item1); } catch { } // all or nothing: no temporary name stays behind
                errors.AddRange(Enumerable.Repeat(ex.Message, circle.Count));
            }
        }
    }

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

    static bool OnNetwork(string path)
    {
        var mount = RecycleBin.MountOf(Posix.RealPath(path) ?? path);
        return RecycleBin.Mounts().LastOrDefault(m => m.Mount == mount).Fs is { } fs &&
               (fs.StartsWith("nfs", StringComparison.Ordinal) || fs is "cifs" or "smb3" or "9p" || (fs.StartsWith("fuse", StringComparison.Ordinal) && fs != "fuseblk"));
    }

    /// <summary>Puts a finished item in its place. What it replaces is only touched now; a whole folder goes to the Trash.</summary>
    static void Land(string tmp, string target)
    {
        if (Directory.Exists(target) && new FileInfo(target).LinkTarget == null) RecycleBin.Trash(target);
        if (Directory.Exists(tmp)) Posix.Rename(tmp, target); // a link to a folder: File.Move doesn't take it for a file
        else File.Move(tmp, target, true);
    }

    /// <summary>A free name for an unfinished copy next to its target.</summary>
    static string PartName(string target)
    {
        var tmp = target + ".orbit-part";
        for (int i = 2; Exists(tmp); i++) tmp = $"{target}.{i}.orbit-part";
        return tmp;
    }

    /// <summary>For writers outside this class (archives): asks what to do about an existing item. Returns the path to
    /// write to, or null to skip it; cancelling throws OperationCanceledException.</summary>
    public static Func<string, string> ConflictAsker(Window owner)
    {
        var job = new Job { Owner = owner, HideProgress = () => { }, ShowProgressSoon = () => { } };
        return target => !Exists(target) ? target : Resolve(job, target, false) switch
        {
            Conflict.Skip => null,
            Conflict.KeepBoth => UniqueName(target),
            _ => target,
        };
    }

    /// <summary>Writes a file through a temporary neighbour, so an existing one survives when writing fails.</summary>
    public static void WriteSafely(string target, Action<Stream> write)
    {
        var tmp = PartName(target);
        try
        {
            using (var o = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) write(o);
            Land(tmp, target);
        }
        catch { try { File.Delete(tmp); } catch { } throw; }
    }

    /// <summary>The same for a symbolic link.</summary>
    public static void LinkSafely(string target, string linkTarget)
    {
        var tmp = PartName(target);
        try
        {
            File.CreateSymbolicLink(tmp, linkTarget);
            Land(tmp, target);
        }
        catch { try { File.Delete(tmp); } catch { } throw; }
    }

    static string Transfer(string src, string target, Job job, bool move)
    {
        var ct = job.Cts.Token;
        job.PauseGate.Wait(ct);
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(src);
        bool isLink = info.LinkTarget != null;
        bool isDir = !isLink && Directory.Exists(src);

        if (isDir)
        {
            if (move && Posix.RealPath(target) is { } there && there == Posix.RealPath(src)) return null; // already is where it should go
            if (target == src || Posix.IsInside(target, src))
                throw new IOException($"“{Path.GetFileName(src)}” can't be put inside itself.");
            if (File.Exists(target))
            {
                var c = Resolve(job, target, true);
                if (c == Conflict.Skip) return null;
                if (c == Conflict.KeepBoth) target = UniqueName(target);
                else RecycleBin.Trash(target);
            }
            // folders merge into an existing folder of the same name, like on Windows
            bool created = !Directory.Exists(target);
            if (created) CreateLike(src, target);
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
            if (Posix.SameFile(src, target))
            {
                // the same file, maybe reached through a link: replacing it would destroy the only copy
                Interlocked.Add(ref job.DoneBytes, isLink ? 0 : info.Length);
                if (move) return null;
                target = UniqueName(target);
            }
            else
            {
                var c = Resolve(job, target, false);
                if (c == Conflict.Skip) { Interlocked.Add(ref job.DoneBytes, isLink ? 0 : info.Length); return null; }
                if (c == Conflict.KeepBoth) target = UniqueName(target);
            }
        }
        string tmp = null;
        try
        {
            if (Posix.IsSpecialFile(src)) throw new IOException(Loc.T("Pipes, sockets and devices can't be copied."));
            tmp = PartName(target);
            if (isLink)
            {
                File.CreateSymbolicLink(tmp, info.LinkTarget!);
                Land(tmp, target);
            }
            else
            {
                using (var i = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20))
                using (var o = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    long whole = i.Length;
                    bool cloned = whole > 0 && Posix.TryClone(i.SafeFileHandle, o.SafeFileHandle);
                    if (cloned) Interlocked.Add(ref job.DoneBytes, whole);
                    var buf = cloned ? null : new byte[1 << 20];
                    int n;
                    while (!cloned && (n = i.Read(buf, 0, buf.Length)) > 0)
                    {
                        job.PauseGate.Wait(ct);
                        ct.ThrowIfCancellationRequested();
                        o.Write(buf, 0, n);
                        Interlocked.Add(ref job.DoneBytes, n);
                        Interlocked.Add(ref job.CopiedBytes, n);
                    }
                    // network drives may report a failed write only now; the source is deleted next
                    if (job.FlushMoves) o.Flush(true);
                }
                try
                {
                    File.SetUnixFileMode(tmp, File.GetUnixFileMode(src));
                    File.SetLastWriteTime(tmp, info.LastWriteTime);
                }
                catch { }
                Land(tmp, target);
            }
            tmp = null;
            job.DoneFiles++;
            if (move) File.Delete(src);
            return target;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { job.Errors.Add($"{Path.GetFileName(src)}: {ex.Message}"); return null; }
        finally { if (tmp != null) try { File.Delete(tmp); } catch { } }
    }

    /// <summary>Creates a folder that is no more open to others than the one it copies, from the first moment on.</summary>
    static void CreateLike(string src, string target)
    {
        var own = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        UnixFileMode mode;
        try { mode = File.GetUnixFileMode(src) | own; } catch { mode = own; }
        Directory.CreateDirectory(target, mode);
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
        if (new FileInfo(src).LinkTarget is { } link) { File.CreateSymbolicLink(dest, link); return; }
        if (Posix.IsSpecialFile(src)) throw new IOException($"{Path.GetFileName(src)}: {Loc.T("Pipes, sockets and devices can't be copied.")}");
        if (File.Exists(src)) { File.Copy(src, dest); return; }
        if (Posix.IsInside(dest, src)) throw new IOException($"“{Path.GetFileName(src)}” can't be put inside itself.");
        CreateLike(src, dest);
        foreach (var e in Directory.EnumerateFileSystemEntries(src).ToList()) CopyTree(e, Path.Combine(dest, Path.GetFileName(e)));
        try
        {
            File.SetUnixFileMode(dest, File.GetUnixFileMode(src));
            Directory.SetLastWriteTime(dest, Directory.GetLastWriteTime(src));
        }
        catch { }
    }
}

/// <summary>The small "Copying 3 items to Downloads" window with a progress bar and Cancel.</summary>
public sealed class ProgressWindow : OrbitWindow
{
    readonly ProgressBar bar;
    readonly TextBlock detail, title;
    readonly int count;
    readonly string verb, dest;

    readonly Button pauseBtn;
    bool paused;

    public ProgressWindow(string verb, int count, string dest, Action cancel, Action<bool> setPaused = null)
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
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        if (setPaused != null)
        {
            pauseBtn = new Button { Content = Loc.T("Pause"), Classes = { "dlg" } };
            pauseBtn.Click += (_, _) =>
            {
                paused = !paused;
                pauseBtn.Content = Loc.T(paused ? "Resume" : "Pause");
                setPaused(paused);
            };
            btns.Children.Add(pauseBtn);
        }
        var b = new Button { Content = Loc.T("Cancel"), Classes = { "dlg" } };
        b.Click += (_, _) => { cancel(); detail.Text = Loc.T("Stopping…"); };
        btns.Children.Add(b);
        stack.Children.Add(btns);
        SetBody(stack);
    }

    public void Update(long done, long total, string current, string speed = null, bool isPaused = false)
    {
        if (pauseBtn != null && isPaused != paused)
        {
            paused = isPaused;
            pauseBtn.Content = Loc.T(paused ? "Resume" : "Pause");
        }
        bar.Value = total > 0 ? Math.Min(1, (double)done / total) : 0;
        bar.IsIndeterminate = total == 0 && !isPaused;
        var state = isPaused ? Loc.T("Paused") + "  ·  " : "";
        detail.Text = state + (total > 0 ? $"{Fmt.Size(done)} of {Fmt.Size(total)}" : "Preparing…") + (speed == null ? "" : "  ·  " + speed)
            + (string.IsNullOrEmpty(current) ? "" : "  ·  " + current);
    }
}
