using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Orbit;

/// <summary>
/// "Undo (Ctrl+Z)" for the last file actions: moves, renames, batch renames and moving items to the Trash.
/// Entries are closures that put the files back on disk; there is no redo stack (kept simple on purpose).
/// </summary>
public static class UndoStack
{
    sealed class Entry
    {
        public string Label;
        public Func<string> Run;
    }

    static readonly List<Entry> entries = new();
    const int MaxDepth = 10;

    public static int Count { get { lock (entries) return entries.Count; } }

    public static void Push(string label, Func<string> undo)
    {
        if (undo == null) return;
        lock (entries)
        {
            entries.Add(new Entry { Label = label, Run = undo });
            if (entries.Count > MaxDepth) entries.RemoveAt(0);
        }
    }

    public static void Clear() { lock (entries) entries.Clear(); }

    /// <summary>What the running undo has moved back, in order.</summary>
    [ThreadStatic] static List<(string from, string to)> moved;

    /// <summary>Undoes the most recent entry. Returns the entry's label (null when the stack was empty), an error (null on success)
    /// and the items that changed their place.</summary>
    public static (string label, string error, List<(string from, string to)> moved) Undo()
    {
        Entry e;
        var back = moved = new List<(string from, string to)>();
        lock (entries)
        {
            if (entries.Count == 0) return (null, null, back);
            e = entries[^1];
            entries.RemoveAt(entries.Count - 1);
        }
        string error = null;
        try { error = e.Run(); }
        catch (Exception ex) { error = ex.Message; }
        // what couldn't be put back is reported; the entry is gone either way, or it would block the ones below it
        return (e.Label, error, back);
    }

    /// <summary>Moves <paramref name="from"/> back to <paramref name="to"/>, creating missing parent folders. Null on success.</summary>
    public static string MoveBack(string from, string to)
    {
        try
        {
            if (!Exists(from)) return Exists(to) ? null : string.Format(Loc.T("“{0}” no longer exists"), from); // already back, or gone
            if (FileOps.NameTaken(from, to)) return string.Format(Loc.T("“{0}” already exists"), to);
            var parent = Path.GetDirectoryName(to);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            try { FileOps.Rename(from, to); }
            catch (IOException)
            {
                // different drive: copy back, then remove the copy that sat in the wrong place
                if (Directory.Exists(from)) { FileOps.CopyTree(from, to); Directory.Delete(from, true); }
                else { File.Copy(from, to); File.Delete(from); }
            }
            moved?.Add((from, to));
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Moves every (from, to) pair back as far as possible; returns what went wrong or null.</summary>
    public static string MoveBackAll(List<(string from, string to)> pairs)
    {
        var errors = new List<string>();
        // reverse order: a rename chain A→B, B→C must put C back to B before B goes back to A
        for (int i = pairs.Count - 1; i >= 0; i--)
        {
            var e = MoveBack(pairs[i].to, pairs[i].from);
            if (e != null) errors.Add(e);
        }
        return Summary(errors);
    }

    /// <summary>The same for a batch rename, where items may have taken over each other's names.</summary>
    public static string RenameBackAll(List<(string from, string to)> pairs)
    {
        var (_, steps, errors) = FileOps.RenameAll(pairs.Select(p => (p.to, p.from)), parentsFirst: true);
        moved?.AddRange(steps);
        return Summary(errors);
    }

    public static string Summary(List<string> errors) =>
        errors.Count == 0 ? null : errors.Count == 1 ? errors[0] : string.Format(Loc.T("{0} (and {1} more)"), errors[0], errors.Count - 1);

    static bool Exists(string p)
    {
        try { return File.Exists(p) || Directory.Exists(p) || new FileInfo(p).LinkTarget != null; }
        catch { return false; }
    }
}
