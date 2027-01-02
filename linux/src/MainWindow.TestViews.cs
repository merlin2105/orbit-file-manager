using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Orbit;

/// <summary>
/// "viewstest DIR": lists, tree, renaming, sizes, workspaces, windows and text recognition; "indextest DIR": the search index.
/// Both on throwaway files below DIR, which has to be inside the (throwaway) home; see MainWindow.Test.cs.
/// </summary>
public partial class MainWindow
{
    static async Task<bool> Until(Func<bool> done, int ms = 5000)
    {
        for (int i = 0; i < ms / 50 && !done(); i++) await Task.Delay(50);
        return done();
    }

    async Task RunIndexTest(string root, Action<string> log)
    {
        void Check(bool ok, string what) => log((ok ? "  PASS " : "  FAIL ") + what);
        List<string> Find(string q) => FuzzySearch.Run(q, "all", 80, default).hits.Select(h => h.Path).Where(p => p.StartsWith(Home) && p.Contains(q)).ToList();
        var old = Path.Combine(root, "marker-restart.txt"); // written by an earlier run of this test
        bool second = File.Exists(old);
        Check(await Until(() => SearchService.Current != null && !SearchService.Indexing, 45000), $"index ready ({SearchService.Current?.Count:N0} items, {(DateTime.UtcNow - SearchService.Current!.BuiltUtc).TotalSeconds:0} s old)");
        if (second)
        {
            Check(await Until(() => Find("marker-restart").Contains(old)), "found after a restart without a new full index");
            Check(await Until(() => Find("marker-closed").Count == 1), "created while Orbit was closed: found");
            Check(await Until(() => Find("package.json").Count == 0), "deleted while Orbit was closed: gone");
        }
        Directory.CreateDirectory(root + "/deep/er");
        File.WriteAllText(root + "/deep/er/marker-live.txt", "x");
        File.WriteAllText(old, "x");
        var sw = Stopwatch.StartNew();
        await Task.Run(SearchService.CatchUp);
        log($"  catching up took {sw.ElapsedMilliseconds} ms");
        Check(Find("marker-live").Count == 1, "new file in an unwatched folder is found");
        Directory.Move(root + "/deep", root + "/moved");
        await Task.Run(SearchService.CatchUp);
        Check(Find("marker-live").SequenceEqual(new[] { root + "/moved/er/marker-live.txt" }), "moved folder: only the new place is found");
        Directory.Delete(root + "/moved", true);
        await Task.Run(SearchService.CatchUp);
        Check(Find("marker-live").Count == 0, "deleted folder: nothing is found");

        // the selected result stays when newer results come in
        for (int i = 0; i < 30; i++) File.WriteAllText($"{root}/picked-{i:00}-long.txt", "x");
        await Task.Run(SearchService.CatchUp);
        FindBox.Text = "picked"; OpenFind();
        await Until(() => FindResults.ItemCount >= 30);
        FindResults.SelectedIndex = 20; FindResults.ScrollIntoView(20); await Task.Delay(300);
        var chosen = ((SearchHit)FindResults.SelectedItem).Path;
        var offset = ScrollOf(FindResults).Offset;
        File.WriteAllText(root + "/picked.txt", "x");
        await Task.Run(SearchService.CatchUp);
        Check(await Until(() => FindResults.ItemCount >= 31), "new result arrives by itself");
        await Task.Delay(300);
        Check((FindResults.SelectedItem as SearchHit)?.Path == chosen && offset.Y > 0 && ScrollOf(FindResults).Offset == offset, "the selected result and the scroll position stay");
        FindBox.Text = "picked-1"; await Task.Delay(700);
        Check(FindResults.SelectedIndex == 0, "a new search starts at the top");
        CloseFind();

        // changes during a rebuild
        SearchService.Rebuild();
        var docs = Xdg.UserDir("DOCUMENTS", "Documents");
        int made = 0;
        while (SearchService.Indexing && made < 2000) { File.WriteAllText($"{docs}/marker-during-{made++}.txt", "x"); await Task.Delay(20); }
        await Task.Delay(500);
        Check(made > 2 && Find($"marker-during-{made - 1}.txt").Count > 0 && Find("marker-during-0.txt").Count > 0, $"files created during a rebuild survive it ({made})");
        foreach (var f in Directory.GetFiles(docs, "marker-during-*")) File.Delete(f);
        Check(!SearchIndex.NoEnter().Contains("/") && RecycleBin.Mounts().Where(m => m.Fs.StartsWith("fuse") && m.Fs != "fuseblk").All(m => SearchIndex.NoEnter().Contains(m.Mount)), "FUSE mounts are not entered: " + string.Join(", ", RecycleBin.Mounts().Where(m => m.Fs.StartsWith("fuse.")).Select(m => m.Fs)));
        File.WriteAllText(old, "x");
        log("  indextest done");
    }

    async Task RunViewsTest(string root, Action<string> log)
    {
        void Check(bool ok, string what) => log((ok ? "  PASS " : "  FAIL ") + what);
        string Dir(params string[] p) => Directory.CreateDirectory(Path.Combine(new[] { root }.Concat(p).ToArray())).FullName;
        string Put(string path, string text = "x") { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); return path; }
        void Press(Key k) => GridList_PreviewKeyDown(GridList, new KeyEventArgs { Key = k, RoutedEvent = KeyDownEvent, Source = GridList });
        string Sel() => string.Join(",", Selected().Select(f => f.Name));
        TextBox NameBox() => ActiveList.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Classes.Contains("rename") && t.IsEffectivelyVisible);
        S.ShowRecentAdded = false;

        log("  -- new files while a folder loads");
        var race = Dir("race");
        bool all = true;
        string late = "";
        for (int i = 0; i < 25; i++)
        {
            var d = Dir("race", i.ToString("00"));
            for (int k = 0; k < 200; k++) Put($"{d}/f{k}");
            Navigate(d);
            var t = Task.Run(async () => { for (int k = 0; k < 12; k++) { File.WriteAllText($"{d}/late{k}", ""); await Task.Delay(2); } });
            await t;
            var wait = Stopwatch.StartNew();
            bool came = await Until(() => items.Count == 212, 1500);
            if (!came) late += await Until(() => items.Count == 212, 4000) ? $" {i}: after {wait.ElapsedMilliseconds} ms" : $" {i}: {212 - items.Count} missing";
            all &= came;
        }
        Check(all, "every file that appears during loading shows up" + late);

        log("  -- grid keys across groups");
        var g = Dir("grid");
        foreach (var n in new[] { "a1", "a2", "a3", "b1", "c1", "c2", "c3" }) Put(g + "/" + n + ".txt");
        for (int i = 0; i < 30; i++) Put($"{g}/d{i:00}.txt");
        SetView("grid"); S.GroupBy = "name"; S.SortBy = "name"; S.SortDesc = false;
        Navigate(g); await Until(() => items.Count == 37 && !loading); await Task.Delay(400);
        void Pick(string n) { ActiveList.SelectedItem = view.First(f => f.Name == n); ActiveList.ScrollIntoView(ActiveList.SelectedItem); }
        async Task<string> Go(string from, Key key) { Pick(from); await Task.Delay(60); (ActiveList.ContainerFromItem(view.First(f => f.Name == from)) as Control)?.Focus(); Press(key); return Sel(); }
        var walk = new List<string>();
        foreach (var (want, from, key) in new[] {
            ("b1.txt", "a3.txt", Key.Right), ("a3.txt", "b1.txt", Key.Left), ("b1.txt", "a2.txt", Key.Down), ("c1.txt", "b1.txt", Key.Down),
            ("b1.txt", "c3.txt", Key.Up), ("d02.txt", "c3.txt", Key.Down), ("a1.txt", "a1.txt", Key.Up), ("a1.txt", "a1.txt", Key.Left),
            ("a1.txt", "d05.txt", Key.Home), ("d29.txt", "a1.txt", Key.End), ("d29.txt", "d29.txt", Key.Right) })
        {
            var got = await Go(from, key);
            if (got != want) walk.Add($"{from} {key} -> “{got}” instead of {want}");
        }
        Check(walk.Count == 0, "arrow keys, Home and End skip the group titles " + string.Join("; ", walk));
        string up = await Go("d29.txt", Key.PageUp), down = await Go("a1.txt", Key.PageDown);
        Check(up is not ("" or "d29.txt") && down is not ("" or "a1.txt"), $"Page Up and Down stay on files ({up}, {down})");
        S.GroupBy = "none"; ApplySort(); await Task.Delay(200);
        int cols = GridList.GetVisualDescendants().OfType<VirtualizingWrapPanel>().First().Columns;
        down = await Go("a1.txt", Key.Down);
        string right = await Go("a1.txt", Key.Right);
        Check(down == view[cols].Name && right == "a2.txt", $"and work as before without groups ({down}, {right})");

        log("  -- renaming while the folder changes");
        foreach (var mode in new[] { "grid", "details", "tree" })
        {
            SetView(mode); await Task.Delay(300);
            var f = (mode == "tree" ? treeRows : (IEnumerable<FileItem>)view).First(x => x.Name.StartsWith("a1"));
            BeginRename(f); await Task.Delay(300);
            var box = NameBox();
            if (box != null) box.Text = "a1-" + mode + ".txt";
            Put(g + "/new-" + mode); await Task.Delay(700);
            LoadCurrent(keepSelection: true); await Task.Delay(300);
            Check(box != null && f.IsRenaming && ReferenceEquals(NameBox(), box) && box.Text == "a1-" + mode + ".txt", mode + ": typing a name is not interrupted");
            CommitRename(f);
            Check(await Until(() => items.Any(i => i.Name == "new-" + mode) && items.Any(i => i.Name == "a1-" + mode + ".txt"), 2000), mode + ": renamed, and the new file shows afterwards");
        }
        CreateNew(true); await Task.Delay(300);
        Check(NameBox() != null, "tree: a new folder can be named right away");
        CommitAnyRename();

        log("  -- tree");
        var tr = Dir("tree", "sub"); Put(tr + "/1.txt"); Put(tr + "/2.txt", "longer");
        Navigate(root + "/tree"); await Task.Delay(500);
        ToggleTreeRow(treeRows.First(r => r.Name == "sub")); await Task.Delay(400);
        string Rows() => string.Join(" ", treeRows.Select(r => r.Name));
        S.SortDesc = true; ApplySort(); await Task.Delay(700);
        Check(Rows() == "sub 2.txt 1.txt", "a new sort order reaches open subfolders: " + Rows());
        S.SortDesc = false; ApplySort(); await Task.Delay(700);
        StopTreeWatchers(); // like a network folder, where changes aren't reported
        Put(tr + "/3.txt"); LoadCurrent(keepSelection: true);
        Check(await Until(() => Rows() == "sub 1.txt 2.txt 3.txt", 2000), "F5 reads open subfolders again: " + Rows());
        Put(tr + "/.hid"); ToggleHidden();
        Check(await Until(() => Rows().Contains(".hid") == S.ShowHidden, 2000), "hidden items follow the switch: " + Rows());
        ToggleHidden();

        log("  -- folder sizes");
        SetView("details");
        var sz = Dir("size"); var big = Dir("size", "big");
        for (int a = 0; a < 60; a++) for (int b = 0; b < 250; b++) Put($"{big}/{a}/{b}", "0123456789");
        foreach (var grouped in new[] { false, true })
        {
            S.GroupBy = grouped ? "type" : "none"; S.InfoPanel = true; SetInfoPanel(true);
            Navigate(sz); await Until(() => items.Count > 0 && !loading); await Task.Delay(300);
            ActiveList.SelectedItem = view.First(x => x.Name == "big");
            var first = selCts;
            var texts = new HashSet<string>();
            for (int i = 0; i < 12; i++) { Put($"{sz}/tick{grouped}{i}"); await Task.Delay(230); texts.Add(SelText.Text); }
            Check(ReferenceEquals(first, selCts) && folderSum?.bytes == 150_000 && SelText.Text.Contains(Fmt.Size(150_000)), $"grouped={grouped}: one count, not restarted by changes next to the folder ({string.Join(" / ", texts)})");
            Check(InfoRows.Children.Count >= 6 && !infoBusy, $"grouped={grouped}: the information panel finishes too ({InfoRows.Children.Count} rows)");
            Check(Sel() == "big", "the folder stays selected");
        }
        Put(big + "/more", new string('x', 1000)); LoadCurrent(keepSelection: true);
        Check(await Until(() => folderSum?.bytes == 151_000, 4000), "F5 counts again");
        SetInfoPanel(false); S.GroupBy = "none";

        log("  -- names, smart folders, workspaces");
        Check(ViewModes[0].Label == Loc.T("Grid") && Kinds[1].Label == Loc.T("Documents") && DateFilters[0].Label == Loc.T("Today") && Shortcuts[0].Group == Loc.T("General"), $"names in the chosen language ({Loc.Language}): {ViewModes[0].Label}, {Kinds[1].Label}, {DateFilters[0].Label}, {Shortcuts[0].Group}");
        Navigate("smart:" + S.SavedSearches[0].Id); await Task.Delay(300);
        var path = string.Join(" › ", Crumbs.Select(c => c.Name));
        Check(path == Loc.T("Smart Folders") + " › " + Loc.T(S.SavedSearches[0].Name), "path of a smart folder: " + path);
        Navigate("tag:" + TagPalette.Names.First()); await Task.Delay(200);
        Check(Crumbs[0].Name == Loc.T("Tags"), "path of a tag: " + string.Join(" › ", Crumbs.Select(c => c.Name)));
        var w = new WorkspaceEntry { Id = "t", Name = "t", Tabs = new() { root + "/gone", g, sz, race, root }, ActiveIndex = 2 };
        OpenWorkspace(w); await Task.Delay(300);
        Check(Tabs.Select(t => t.Path).SequenceEqual(new[] { g, sz, race, root }) && current.Path == sz, "a workspace opens its tabs in order, with the right one in front: " + string.Join(", ", Tabs.Select(t => Display(t.Path))) + " / " + Display(current.Path));

        log("  -- closed windows");
        Environment.SetEnvironmentVariable("ORBIT_TEST_SCRIPT", null); // a second Orbit window must not run the script again
        foreach (var (name, open) in new (string, Func<Window>)[] {
            ("settings", () => { var x = new SettingsWindow(this, null); x.Show(this); return x; }),
            ("text search", () => { var x = new OcrSearchWindow(this, root); x.Show(); return x; }),
            ("duplicates", () => { var x = new DuplicateWindow(this, g); x.Show(); return x; }),
            ("properties", () => { var x = new PropertiesWindow(this, new() { FileItem.TryFromPath(g) }); x.Show(this); return x; }),
            ("Orbit", () => { var x = new MainWindow(g); x.Show(); return x; }) })
        {
            var gone = new List<WeakReference>();
            for (int i = 0; i < 3; i++) { gone.Add(await OpenAndClose(open)); }
            await Until(() => { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); return gone.Count(r => r.IsAlive) <= 1; }, 4000);
            Check(gone.Count(r => r.IsAlive) <= 1, $"{name}: {gone.Count(r => r.IsAlive)} of 3 closed windows still in memory (the last one may be held by the focus)");
        }

        log("  -- text recognition");
        var sw = Stopwatch.StartNew();
        var noise = await Task.Run(() => OcrIndex.RunText("sh", new[] { "-c", "head -c 3000000 /dev/zero | tr '\\0' x >&2; echo done" }, 5000));
        Check(noise == "done\n" && sw.ElapsedMilliseconds < 4000, "a program that writes a lot of errors doesn't block");
        sw.Restart();
        Check(await Task.Run(() => OcrIndex.RunText("sleep", new[] { "20" }, 500)) == null && sw.ElapsedMilliseconds < 3000, "a program that hangs is stopped");
        Check(await Task.Run(() => OcrIndex.RunText("sh", new[] { "-c", "echo x; exit 3" }, 2000)) == null, "a failed program counts as failed, not as empty");
        var ocr = Dir("ocr"); Put(ocr + "/broken.pdf", "no pdf"); Put(ocr + "/broken.png", "no picture");
        OcrIndex.Clear();
        await Task.Run(() => OcrIndex.ScanFolders(new[] { ocr }, default, null));
        Check(OcrIndex.Count == 0, "files that couldn't be read are tried again next time");
        if (File.Exists(Home + "/Documents/invoice_Q4_final.pdf") && OcrIndex.DetectTools().PdfToText != null)
        {
            File.Copy(Home + "/Documents/notes.txt", ocr + "/x.txt", true);
            for (int i = 0; i < 4; i++) Put($"{ocr}/n{i}.pdf", TinyPdf("progress marker number " + i + " in a text"));
            using var stop = new CancellationTokenSource();
            try { await Task.Run(() => OcrIndex.ScanFolders(new[] { ocr }, stop.Token, (n, _, _) => { if (OcrIndex.Count == 2) stop.Cancel(); })); } catch (OperationCanceledException) { }
            var saved = File.ReadAllText(Path.Combine(Xdg.Data, "Orbit", "ocr-index.json"));
            Check(OcrIndex.Count >= 2 && saved.Contains("progress marker"), $"a stopped scan keeps what it has read ({OcrIndex.Count} entries)");
        }
        log("  viewstest done");
    }

    static async Task<WeakReference> OpenAndClose(Func<Window> open)
    {
        var w = open();
        await Task.Delay(500);
        w.Close();
        await Task.Delay(200);
        return new WeakReference(w);
    }

    static string TinyPdf(string text)
    {
        var stream = $"BT /F1 12 Tf 20 100 Td ({text}) Tj ET";
        var objs = new[] { "<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 400 200]/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>>>>>",
            $"<</Length {stream.Length}>>stream\n{stream}\nendstream", "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>" };
        var s = "%PDF-1.4\n";
        var at = new List<int>();
        for (int i = 0; i < objs.Length; i++) { at.Add(s.Length); s += $"{i + 1} 0 obj{objs[i]}endobj\n"; }
        int x = s.Length;
        return s + $"xref\n0 {objs.Length + 1}\n0000000000 65535 f \n" + string.Concat(at.Select(a => $"{a:0000000000} 00000 n \n")) + $"trailer<</Size {objs.Length + 1}/Root 1 0 R>>\nstartxref\n{x}\n%%EOF";
    }
}
