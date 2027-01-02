using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using IOPath = System.IO.Path;

namespace Orbit;

public sealed record PaletteItem(string Id, string Group, string Title, string Subtitle, string Glyph, string Shortcut, bool IsActive, Action Run);

/// <summary>Command Palette (Ctrl+Shift+P): quick launcher for actions, views, themes, icon packs, tools, and folders.</summary>
public partial class MainWindow
{
    bool paletteOpen;
    List<PaletteItem> allPaletteItems = new();

    void WirePalette()
    {
        PaletteBox.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) FilterPalette(); };
        PaletteBox.AddHandler(KeyDownEvent, PaletteBox_PreviewKeyDown, RoutingStrategies.Tunnel);
        PaletteResults.DoubleTapped += (_, _) => RunSelectedPaletteItem();
        PaletteOverlay.PointerPressed += (_, e) => { if (ReferenceEquals(e.Source, PaletteOverlay)) { ClosePalette(); e.Handled = true; } };
    }

    internal void OpenPalette()
    {
        if (previewOpen) ClosePreview();
        if (findOpen) CloseFind();
        allPaletteItems = BuildPaletteItems();
        paletteOpen = true;
        PaletteOverlay.IsVisible = true;
        PaletteBox.Text = "";
        FilterPalette();
        Dispatcher.UIThread.Post(() => { PaletteBox.Focus(); PaletteBox.SelectAll(); }, DispatcherPriority.Input);
    }

    void ClosePalette()
    {
        if (!paletteOpen) return;
        paletteOpen = false;
        PaletteOverlay.IsVisible = false;
        FocusList();
    }

    void FilterPalette()
    {
        var q = (PaletteBox.Text ?? "").Trim();
        List<PaletteItem> hits;
        if (q.Length == 0)
        {
            hits = allPaletteItems;
        }
        else
        {
            var terms = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            hits = allPaletteItems
                .Select(it => (Item: it, Score: ScorePalette(it, q, terms)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Item.Title, StringComparer.CurrentCultureIgnoreCase)
                .Select(x => x.Item)
                .ToList();
        }
        PaletteResults.ItemsSource = hits;
        PaletteResults.SelectedIndex = hits.Count > 0 ? 0 : -1;
        if (hits.Count > 0) PaletteResults.ScrollIntoView(0);
        PaletteCount.Text = hits.Count == 1 ? Loc.T("1 command") : string.Format(Loc.T("{0} commands"), hits.Count);
        PaletteEmpty.IsVisible = hits.Count == 0;
    }

    static int ScorePalette(PaletteItem it, string full, string[] terms)
    {
        int score = 0;
        var title = it.Title ?? "";
        var sub = it.Subtitle ?? "";
        var group = it.Group ?? "";
        var hay = $"{group} {title} {sub}";
        if (title.StartsWith(full, StringComparison.OrdinalIgnoreCase)) score += 120;
        else if (title.Contains(full, StringComparison.OrdinalIgnoreCase)) score += 70;
        foreach (var t in terms)
        {
            if (title.StartsWith(t, StringComparison.OrdinalIgnoreCase)) score += 45;
            else if (title.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 30;
            else if (group.Contains(t, StringComparison.OrdinalIgnoreCase) || sub.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 15;
            else if (FuzzySubsequence(hay, t)) score += 6;
            else return 0;
        }
        return score;
    }

    static bool FuzzySubsequence(string hay, string needle)
    {
        int ni = 0;
        for (int hi = 0; hi < hay.Length && ni < needle.Length; hi++)
            if (char.ToLowerInvariant(hay[hi]) == char.ToLowerInvariant(needle[ni])) ni++;
        return ni == needle.Length;
    }

    void PaletteBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        int n = PaletteResults.ItemCount;
        void Move(int to)
        {
            PaletteResults.SelectedIndex = to;
            PaletteResults.ScrollIntoView(to);
            e.Handled = true;
        }
        switch (e.Key)
        {
            case Key.Down when n > 0: Move(Math.Min(n - 1, PaletteResults.SelectedIndex + 1)); break;
            case Key.Up when n > 0: Move(Math.Max(0, PaletteResults.SelectedIndex - 1)); break;
            case Key.PageDown when n > 0: Move(Math.Min(n - 1, PaletteResults.SelectedIndex + 8)); break;
            case Key.PageUp when n > 0: Move(Math.Max(0, PaletteResults.SelectedIndex - 8)); break;
            case Key.Enter:
                RunSelectedPaletteItem();
                e.Handled = true;
                break;
            case Key.Escape:
                ClosePalette();
                e.Handled = true;
                break;
        }
    }

    void RunSelectedPaletteItem()
    {
        if (PaletteResults.SelectedItem is not PaletteItem it) return;
        ClosePalette();
        it.Run?.Invoke();
    }

    List<PaletteItem> BuildPaletteItems()
    {
        var items = new List<PaletteItem>();
        void Add(string group, string title, string sub, string glyph, string shortcut, Action run, bool active = false) =>
            items.Add(new PaletteItem($"{group}:{title}:{sub}", group, title, sub ?? "", glyph, shortcut ?? "", active, run));

        string gAct = Loc.T("Actions");
        string gView = Loc.T("View");
        string gTools = Loc.T("Tools");
        string gNav = Loc.T("Navigation");
        string gTheme = Loc.T("Theme");
        string gIcons = Loc.T("Icons");
        string gSmart = Loc.T("Smart Folders");

        // Actions & Tools
        Add(gAct, Loc.T("Find anything"), Loc.T("Search files and folders everywhere"), "\ue721", "Ctrl+K", OpenFind);
        Add(gAct, Loc.T("New folder"), "", "\ue8f4", "Ctrl+Shift+N", NewFolder);
        Add(gAct, Loc.T("New tab"), "", "\ue8a7", "Ctrl+T", () => AddTab(IsTag(current?.Path) ? Home : current?.Path ?? Home, true));
        Add(gAct, Loc.T("New window"), "", "\ue8a7", "Ctrl+N", () => OpenNewWindow());
        Add(gAct, Loc.T("Open Settings"), "", "\ue713", "Ctrl+,", () => OpenSettings(null));
        Add(gAct, Loc.T("Activity"), Loc.T("Show running and recent transfers"), "\ue8ab", "", () => ShowFileOperations(null, null));
        Add(gAct, Loc.T("Connect to server…"), "SFTP · SMB · Google Drive · Dropbox", "\ue753", "", () => ShowConnectDialog(null));
        Add(gAct, Loc.T("Bookmark this folder"), current?.Path != null ? Display(current.Path) : "", "\ue734", "Ctrl+D", () => ToggleBookmark(null));
        Add(gAct, Loc.T("New Smart Folder"), Loc.T("Save a reusable search in the sidebar"), "\ue71c", "", CreateSmartFolderDialog);
        Add(gAct, Loc.T("Save workspace…"), Loc.T("Save open tabs as a reusable session"), "\ue8a7", "", SaveCurrentWorkspaceDialog);
        Add(gAct, Loc.T("Refresh"), "", "\ue72c", "F5", () => LoadCurrent(keepSelection: true));
        Add(gAct, Loc.T("Expand all groups"), "", "\ue70d", "", ExpandAllGroups);
        Add(gAct, Loc.T("Collapse all groups"), "", "\ue76c", "", CollapseAllGroups);

        var sel = Selected();
        Add(gTools, Loc.T("Analyze disk space"), current?.Path != null && SafeDirExists(current.Path) ? Display(current.Path) : Display(Home), "\ue958", "", () => OpenSpace(SafeDirExists(current?.Path) ? current.Path : Home));
        Add(gTools, Loc.T("Find duplicates…"), current?.Path != null && SafeDirExists(current.Path) ? Display(current.Path) : Display(Home), "\ue8c8", "", () => OpenDuplicates(SafeDirExists(current?.Path) ? current.Path : Home));
        Add(gTools, Loc.T("Offline Text / OCR Search…"), Loc.T("Search inside PDFs and screenshots offline"), "\ue721", "", () => OpenOcrSearch());
        Add(gTools, Loc.T("Toggle Mini-Terminal"), Loc.T("Dockable shell that follows the open folder"), "\ue756", "Ctrl+`", ToggleMiniTerminal, MiniTerminalPanel.IsVisible);
        if (sel.Count > 1)
            Add(gTools, Loc.T("Batch rename…"), string.Format(Loc.T("{0} selected"), sel.Count), "\ue8ac", "", () => ShowBatchRename(sel));
        Add(gTools, Loc.T("Compare folders"), Loc.T("Compare the two split-view panes"), "\ue8ab", "", () =>
        {
            if (splitPath == null) { ToggleSplit(); Toast(Loc.T("Open the second folder in Split View, then compare")); }
            else CompareFolders_Click(null, null);
        });
        Add(gTools, Loc.T("Properties"), sel.Count == 1 ? sel[0].Name : Display(current?.Path), "\ue946", "Alt+Enter", ShowProperties);
        if (sel.Count > 0)
            Add(gTools, Loc.T("Quick preview"), sel[0].Name, "\ue7b3", "Space", TogglePreview);

        // View / Layout / Sort / Grouping
        Add(gView, Loc.T("Grid view"), "", "\ue8a9", "Ctrl+Shift+1", () => { SetView("grid"); UpdateCommandBar(); }, S.ViewMode == "grid");
        Add(gView, Loc.T("Details view"), "", "\ue8fd", "Ctrl+Shift+2", () => { SetView("details"); UpdateCommandBar(); }, S.ViewMode == "details");
        Add(gView, Loc.T("Columns view"), "", "\ue81e", "Ctrl+Shift+3", () => { SetView("columns"); UpdateCommandBar(); }, S.ViewMode == "columns");
        Add(gView, Loc.T("Tree view"), "", "\ue8fd", "Ctrl+Shift+4", () => { SetView("tree"); UpdateCommandBar(); }, S.ViewMode == "tree");
        Add(gView, Loc.T("Split view"), "", "\ue8a0", "Ctrl+\\", ToggleSplit, splitPath != null);
        Add(gView, Loc.T("Show / hide hidden items"), "", "\ue7b3", "Ctrl+H", ToggleHidden, S.ShowHidden);
        Add(gView, Loc.T("Information panel"), "", "\ue946", "F11", ToggleInfoPanel, infoOpen);
        Add(gView, Loc.T("Toggle sidebar"), "", "\ue89f", "", () => ToggleSidebar_Click(null, null), !S.SidebarCollapsed);
        Add(gView, Loc.T("Toggle Git status"), Loc.T("Show local branch and file status badges"), "\ue943", "", () => SetShowGitStatus(!S.ShowGitStatus), S.ShowGitStatus);

        foreach (var (id, label) in new[] { ("name", Loc.T("Name")), ("date", Loc.T("Date modified")), ("size", Loc.T("Size")), ("type", Loc.T("Type")) })
        {
            var sortId = id;
            Add(gView, $"{Loc.T("Sort by")}: {label}", S.SortBy == sortId ? (S.SortDesc ? "↓" : "↑") : "", "\ue8cb", "", () => SetSort(sortId, S.SortBy == sortId && !S.SortDesc), S.SortBy == sortId);
        }
        foreach (var (id, label) in Grouping.Modes)
        {
            var grpId = id;
            Add(gView, $"{Loc.T("Group by")}: {label}", "", "\ue81e", "", () => { S.GroupBy = grpId; ApplySort(); }, S.GroupBy == grpId);
        }

        // Standard folders + Bookmarks + Smart Folders
        Add(gNav, Loc.T("Home"), Home, "\ue80f", "", () => Navigate(Home));
        Add(gNav, Loc.T("Desktop"), Xdg.UserDir("DESKTOP", "Desktop"), "\ue7f4", "", () => Navigate(Xdg.UserDir("DESKTOP", "Desktop")));
        Add(gNav, Loc.T("Documents"), Xdg.UserDir("DOCUMENTS", "Documents"), "\ue8a5", "", () => Navigate(Xdg.UserDir("DOCUMENTS", "Documents")));
        Add(gNav, Loc.T("Downloads"), Xdg.UserDir("DOWNLOAD", "Downloads"), "\ue896", "", () => Navigate(Xdg.UserDir("DOWNLOAD", "Downloads")));
        Add(gNav, Loc.T("Pictures"), Xdg.UserDir("PICTURES", "Pictures"), "\ue91b", "", () => Navigate(Xdg.UserDir("PICTURES", "Pictures")));
        Add(gNav, Loc.T("Music"), Xdg.UserDir("MUSIC", "Music"), "\ue8d6", "", () => Navigate(Xdg.UserDir("MUSIC", "Music")));
        Add(gNav, Loc.T("Videos"), Xdg.UserDir("VIDEOS", "Videos"), "\ue714", "", () => Navigate(Xdg.UserDir("VIDEOS", "Videos")));
        Add(gNav, Loc.T("Trash"), "", "\ue74d", "", () => Navigate(RecycleBin.Path));

        foreach (var bm in S.Bookmarks)
        {
            var path = bm;
            if (!LocationExists(path)) continue;
            Add(gNav, Display(path), path, "\ue735", "", () => Navigate(path));
        }

        foreach (var sf in S.SavedSearches)
        {
            var smart = sf;
            Add(gSmart, Loc.T(smart.Name), DescribeSmartSearch(smart), "\ue71c", "", () => Navigate("smart:" + smart.Id));
        }

        string gWs = Loc.T("Workspaces");
        foreach (var ws in S.Workspaces)
        {
            var workspace = ws;
            Add(gWs, workspace.Name, DescribeWorkspace(workspace), "\ue8a7", "", () => OpenWorkspace(workspace));
        }

        // Themes
        foreach (var t in Themes.All)
        {
            var tName = t.Name;
            Add(gTheme, $"{Loc.T("Theme")}: {tName}", Themes.Describe(t), "\ue790", "", () => SetTheme(tName), string.Equals(S.Theme, tName, StringComparison.OrdinalIgnoreCase));
        }

        // Icon packs
        foreach (var p in IconPack.All)
        {
            var packId = p.Id;
            Add(gIcons, $"{Loc.T("Icons")}: {p.Name}", p.Description, "\ue8b7", "", () => SetIconPack(packId), string.Equals(S.IconPack, packId, StringComparison.OrdinalIgnoreCase));
        }

        return items;
    }
}
