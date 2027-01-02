using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using IOPath = System.IO.Path;

namespace Orbit;

/// <summary>Archive browsing (open ZIP/RAR/7z/TAR like folders), extraction, compression and disk-image mounting.</summary>
public partial class MainWindow
{
    static string ReadOnlyArchive => Loc.T("Archives are read-only here. Extract first to change their contents.");

    static string ArchiveError(Exception ex) => ex switch
    {
        InvalidOperationException ioe when ioe.Message.Contains("password") => ioe.Message,
        System.Security.Cryptography.CryptographicException => "This archive is password-protected, which Orbit can't open yet.",
        FileNotFoundException => "The archive no longer exists.",
        IOException io => "Couldn't read the archive: " + io.Message,
        _ => "Couldn't read the archive: " + ex.Message
    };

    // ---------- breadcrumbs: folders → archive → folders inside ----------
    IEnumerable<Crumb> ArchiveCrumbs(string url)
    {
        var (archive, inner) = Archives.Parse(url);
        var folder = IOPath.GetDirectoryName(archive) ?? "/";
        foreach (var c in LocalCrumbs(folder, false)) yield return c;
        var parts = new List<(string name, string path)> { ("📦 " + IOPath.GetFileName(archive), Archives.Make(archive, "")) };
        string innerAcc = "";
        foreach (var seg in inner.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            innerAcc = innerAcc.Length == 0 ? seg : innerAcc + "/" + seg;
            parts.Add((seg, Archives.Make(archive, innerAcc)));
        }
        for (int i = 0; i < parts.Count; i++)
            yield return new Crumb { Name = parts[i].name, Path = parts[i].path, IsLast = i == parts.Count - 1 };
    }

    /// <summary>Folder to select when going up from inside an archive's root.</summary>
    static string ArchiveSelectOnUp(string url)
    {
        var (archive, inner) = Archives.Parse(url);
        return inner.Length == 0 ? archive : url;
    }

    async Task<string> PickFolder(string title)
    {
        var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return r.Count > 0 ? r[0].TryGetLocalPath() : null;
    }

    // ---------- opening ----------
    async void OpenArchivedFile(FileItem f)
    {
        Toast($"Extracting “{f.Name}”…");
        try
        {
            var paths = await Task.Run(() => Archives.ExtractToTemp(new[] { f.FullPath }));
            if (paths.Count > 0) Try(() => Shell.Open(paths[0]));
        }
        catch (Exception ex) { Toast(ArchiveError(ex)); }
    }

    // ---------- drag files out of an archive (extracts first) ----------
    async void StartArchiveDrag(ListBox list, List<FileItem> sel, PointerPressedEventArgs press)
    {
        Cursor = new Cursor(StandardCursorType.Wait);
        List<string> paths;
        try { paths = await Task.Run(() => Archives.ExtractToTemp(sel.Select(f => f.FullPath))); }
        catch (Exception ex) { Cursor = null; Toast(ArchiveError(ex)); return; }
        finally { Cursor = null; }
        if (paths.Count == 0) return;
        StartFileDrag(list, paths.ToArray(), press, copyOnly: true);
    }

    async void CopyArchivedToClipboard(List<FileItem> sel)
    {
        Toast(Loc.T("Extracting so you can paste it anywhere…"));
        try
        {
            var paths = await Task.Run(() => Archives.ExtractToTemp(sel.Select(f => f.FullPath)));
            if (await PutFilesOnClipboard(paths, false))
                Toast(paths.Count == 1 ? $"Copied “{sel[0].Name}”" : $"Copied {paths.Count} items");
        }
        catch (Exception ex) { Toast(ArchiveError(ex)); }
    }

    // ---------- extract / compress ----------
    async void ExtractItemsTo(List<FileItem> sel, string destDir)
    {
        if (destDir == null) return;
        Toast(sel.Count == 1 ? $"Extracting “{sel[0].Name}”…" : $"Extracting {sel.Count} items…");
        var activity = BeginFileActivity(Loc.T("Extracting…"), $"→ {Display(destDir)}").SetTarget(destDir);
        try
        {
            var (archive, _) = Archives.Parse(sel[0].FullPath);
            var refused = new List<string>();
            var made = await Task.Run(() => Archives.Extract(archive, sel.Select(f => Archives.Parse(f.FullPath).inner), destDir, FileOps.ConflictAsker(this), refused));
            activity.Finish(Loc.T("Completed"));
            Toast($"Extracted to {Display(destDir)}");
            Navigate(destDir, made.FirstOrDefault());
            ReportRefused(refused);
        }
        catch (OperationCanceledException) { activity.Finish(Loc.T("Cancelled"), cancelled: true); }
        catch (Exception ex) { var msg = ArchiveError(ex); activity.Finish(Loc.T("Failed"), msg, isError: true); Toast(msg); }
    }

    void ReportRefused(List<string> refused)
    {
        if (refused.Count > 0)
            _ = Dialog.Info(this, Loc.T("Extract"), Loc.T("These items weren't extracted because they point outside the destination folder or to something missing in the archive:") + "\n\n" + string.Join("\n", refused.Take(10).Select(x => "• " + x)) + (refused.Count > 10 ? "\n…" : ""), warning: true);
    }

    /// <summary>Extract whole archive files: into a new folder named after each (default) or straight into the folder.</summary>
    async void ExtractArchiveFiles(List<FileItem> archives, bool intoOwnFolder)
    {
        var activity = BeginFileActivity(Loc.T("Extracting…"), string.Join("\n", archives.Take(3).Select(a => a.Name)));
        string last = null;
        var refused = new List<string>();
        var ask = FileOps.ConflictAsker(this);
        foreach (var f in archives)
        {
            var dir = IOPath.GetDirectoryName(f.FullPath)!;
            var dest = dir;
            if (intoOwnFolder)
            {
                var baseName = f.Name;
                foreach (var ext in new[] { ".tar.gz", ".tar.bz2", ".tar.xz", ".tar.zst" })
                    if (baseName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { baseName = baseName[..^ext.Length]; break; }
                if (baseName == f.Name) baseName = IOPath.GetFileNameWithoutExtension(f.Name);
                dest = IOPath.Combine(dir, UniqueName(dir, baseName, ""));
            }
            Toast($"Extracting “{f.Name}”…");
            try
            {
                var path = f.FullPath;
                await Task.Run(() => { Directory.CreateDirectory(dest); Archives.Extract(path, new[] { "" }, dest, ask, refused); });
                last = dest;
                activity.SetTarget(dest);
            }
            catch (OperationCanceledException) { activity.Finish(Loc.T("Cancelled"), cancelled: true); return; }
            catch (Exception ex) { var msg = ArchiveError(ex); activity.Finish(Loc.T("Failed"), msg, isError: true); Toast(msg); return; }
        }
        activity.Finish(Loc.T("Completed"));
        if (last != null) Toast(archives.Count == 1 ? $"Extracted to “{Display(last)}”" : $"Extracted {archives.Count} archives");
        if (last != null && intoOwnFolder && Same(IOPath.GetDirectoryName(last), current?.Path)) LoadCurrent(last);
        ReportRefused(refused);
    }

    async void CompressSelection(List<FileItem> sel)
    {
        if (sel.Count == 0 || current == null) return;
        var dir = IOPath.GetDirectoryName(sel[0].FullPath)!;
        var baseName = sel.Count == 1 ? (sel[0].IsDir ? sel[0].Name : IOPath.GetFileNameWithoutExtension(sel[0].Name)) : Loc.T("Archive");
        var zip = IOPath.Combine(dir, UniqueName(dir, baseName, ".zip"));
        var activity = BeginFileActivity(Loc.T("Compressing…"), IOPath.GetFileName(zip)).SetTarget(dir);
        Toast($"Compressing into “{IOPath.GetFileName(zip)}”…");
        try
        {
            var paths = sel.Select(f => f.FullPath).ToList();
            var skipped = new List<string>();
            await Task.Run(() => Archives.CompressToZip(paths, zip, skipped));
            long before = sel.Where(f => !f.IsDir).Sum(f => Math.Max(0, f.Size));
            long after = new FileInfo(zip).Length;
            activity.Finish(Loc.T("Completed"));
            Toast($"Created “{IOPath.GetFileName(zip)}” · {Fmt.Size(after)}" + (before > after && before > 0 ? $" ({100 - after * 100 / before}% smaller)" : ""));
            if (skipped.Count > 0)
                await Dialog.Info(this, Loc.T("Compress to ZIP"), Loc.T("These items couldn't be added (broken links or special files):") + "\n\n" + string.Join("\n", skipped.Take(10).Select(x => "• " + Display(x))) + (skipped.Count > 10 ? "\n…" : ""), warning: true);
            if (Same(dir, current?.Path)) LoadCurrent(zip);
        }
        catch (Exception ex)
        {
            try { File.Delete(zip); } catch { }
            activity.Finish(Loc.T("Failed"), ex.Message, isError: true);
            Toast("Couldn't compress: " + ex.Message);
        }
    }

    void ShowArchiveSubfolders(Control anchor, string url)
    {
        List<FileItem> kids;
        try { kids = Archives.List(url); }
        catch (Exception ex) { Toast(ArchiveError(ex)); return; }
        var menu = new ContextMenu { MaxHeight = 520 };
        var dirs = kids.Where(k => k.IsDir).OrderBy(k => k.Name, StringComparer.CurrentCultureIgnoreCase).Take(400).ToList();
        if (dirs.Count == 0) menu.Items.Add(MI(Loc.T("No subfolders"), null, null, enabled: false));
        foreach (var d in dirs)
        {
            var target = d.FullPath;
            menu.Items.Add(MI(d.Name, "", () => Navigate(target)));
        }
        OpenMenu(menu, anchor, true);
    }

    // ---------- menus ----------
    void AddArchiveItemsToMenu(ContextMenu menu, List<FileItem> sel)
    {
        var localFiles = sel.Where(f => !f.IsRemote && !f.InArchive).ToList();
        if (localFiles.Count == 0) return;
        var archives = localFiles.Where(f => !f.IsDir && Archives.IsArchiveFile(f.FullPath)).ToList();
        if (archives.Count == localFiles.Count)
        {
            if (archives.Count == 1) menu.Items.Add(MI(Loc.T("Open archive"), "", () => Navigate(Archives.Make(archives[0].FullPath, ""))));
            var name = archives.Count == 1 ? Loc.T("Extract to") + $" “{IOPath.GetFileNameWithoutExtension(archives[0].Name)}/”" : Loc.T("Extract each to its own folder");
            menu.Items.Add(MI(name, "", () => ExtractArchiveFiles(archives, true)));
            menu.Items.Add(MI(Loc.T("Extract here"), "", () => ExtractArchiveFiles(archives, false)));
        }
        if (localFiles.Count == 1 && Archives.IsIso(localFiles[0].FullPath))
            menu.Items.Add(MI(Loc.T("Mount"), "", () => MountIso(localFiles[0].FullPath)));
        menu.Items.Add(MI(Loc.T("Compress to ZIP"), "", () => CompressSelection(localFiles)));
        AddFileToolItems(menu, localFiles);
    }

    void ShowArchiveMenu(ListBox list, Control anchor, List<FileItem> sel)
    {
        var menu = new ContextMenu();
        var here = current.Path;
        var (archive, _) = Archives.Parse(here);
        if (sel.Count == 0)
        {
            var (files, size, packed) = Archives.Totals(here);
            menu.Items.Add(MI($"{files:N0} files · {Fmt.Size(size)} ({Fmt.Size(packed)} packed)", "", null, null, false));
            menu.Items.Add(new Separator());
            menu.Items.Add(MI(Loc.T("Extract everything here…"), "", () => ExtractItemsTo(view.ToList(), IOPath.GetDirectoryName(archive)!)));
            menu.Items.Add(MI(Loc.T("Extract everything to…"), "", async () => ExtractItemsTo(view.ToList(), await PickFolder(Loc.T("Extract to")))));
            menu.Items.Add(new Separator());
            menu.Items.Add(MI(Loc.T("Show archive in its folder"), "", () => Navigate(IOPath.GetDirectoryName(archive), archive)));
            menu.Items.Add(MI(Loc.T("Select all"), "", () => ActiveList.SelectAll(), "Ctrl+A"));
        }
        else
        {
            menu.Items.Add(MI(Loc.T("Open"), "", () => OpenItems(sel), "Enter"));
            menu.Items.Add(MI(Loc.T("Preview"), "", TogglePreview, "Space", sel.Count == 1));
            menu.Items.Add(new Separator());
            menu.Items.Add(MI(Loc.T("Extract to the archive's folder"), "", () => ExtractItemsTo(sel, IOPath.GetDirectoryName(archive)!)));
            menu.Items.Add(MI(Loc.T("Extract to…"), "", async () => ExtractItemsTo(sel, await PickFolder(Loc.T("Extract to")))));
            menu.Items.Add(MI(Loc.T("Copy"), "", () => CopyArchivedToClipboard(sel), "Ctrl+C"));
            menu.Items.Add(new Separator());
            menu.Items.Add(MI(Loc.T("Properties"), "", ShowProperties, "Alt+Enter"));
        }
        OpenMenu(menu, anchor ?? list, anchor != null);
    }
}
