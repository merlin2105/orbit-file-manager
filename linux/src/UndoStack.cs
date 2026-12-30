using System;
using System.Collections.Generic;
using System.IO;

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

    /// <summary>Undoes the most recent entry. Returns the entry's label (null when the stack was empty) and an error (null on success).</summary>
    public static (string label, string error) Undo()
    {
        Entry e;
        lock (entries)
        {
            if (entries.Count == 0) return (null, null);
            e = entries[^1];
            entries.RemoveAt(entries.Count - 1);
        }
        string error = null;
        try { error = e.Run(); }
        catch (Exception ex) { error = ex.Message; }
        // a failed undo stays on the stack so the user can retry after fixing the cause
        if (error != null) lock (entries) entries.Add(e);
        return (e.Label, error);
    }

    /// <summary>Moves <paramref name="from"/> back to <paramref name="to"/>, creating missing parent folders. Null on success.</summary>
    public static string MoveBack(string from, string to)
    {
        try
        {
            if (!Exists(from)) return null;                       // already back (or gone): nothing to do
            if (Exists(to)) return string.Format(Loc.T("“{0}” already exists"), to);
            var parent = Path.GetDirectoryName(to);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            var fi = new FileInfo(from);
            try
            {
                if (fi.LinkTarget != null || File.Exists(from)) File.Move(from, to);
                else Directory.Move(from, to);
            }
            catch (IOException)
            {
                // different drive: copy back, then remove the copy that sat in the wrong place
                if (Directory.Exists(from)) { FileOps.CopyTree(from, to); Directory.Delete(from, true); }
                else { File.Copy(from, to); File.Delete(from); }
            }
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Moves every (from, to) pair back; returns the first error or null.</summary>
    public static string MoveBackAll(List<(string from, string to)> pairs)
    {
        string err = null;
        // reverse order: a rename chain A→B, B→C must put C back to B before B goes back to A
        for (int i = pairs.Count - 1; i >= 0; i--)
        {
            var e = MoveBack(pairs[i].to, pairs[i].from);
            if (e != null) err ??= e;
        }
        return err;
    }

    static bool Exists(string p)
    {
        try { return File.Exists(p) || Directory.Exists(p) || new FileInfo(p).LinkTarget != null; }
        catch { return false; }
    }
}
