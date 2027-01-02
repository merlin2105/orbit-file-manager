using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Orbit;

/// <summary>Sidebar extras: pin folders to Places by drag &amp; drop, and show/hide whole sections. Also the Settings window's bridge.</summary>
public partial class MainWindow
{
    public static readonly (string Id, string Label)[] SidebarSections =
    {
        ("Bookmarks", "Bookmarks"), ("Tags", "Tags"), ("SmartFolders", "Smart Folders"), ("Workspaces", "Workspaces"), ("Drives", "Drives"),
        ("Network", "Network"), ("Recent", "Recent"), ("Activity", "Activity"), ("Dropzone", "Dropzone"),
    };

    // ---------- section visibility ----------
    void ApplySidebarSections()
    {
        var map = new Dictionary<string, Control>
        {
            ["Bookmarks"] = SecBookmarks, ["Tags"] = SecTags, ["SmartFolders"] = SecSmartFolders, ["Workspaces"] = SecWorkspaces, ["Drives"] = SecDrives,
            ["Network"] = SecNetwork, ["Recent"] = SecRecent, ["Activity"] = FileActivityCard, ["Dropzone"] = DropzoneBorder,
        };
        foreach (var kv in map)
            kv.Value.IsVisible = !S.HiddenSections.Contains(kv.Key);
    }

    internal bool IsSectionVisible(string id) => !S.HiddenSections.Contains(id);

    // ---------- section order (drag & drop in the sidebar) ----------
    Control SectionByKey(string key)
    {
        if (customSectionRoots.TryGetValue(key, out var custom)) return custom;
        return key switch
        {
            "Places" => SecPlaces, "Bookmarks" => SecBookmarks, "Tags" => SecTags, "SmartFolders" => SecSmartFolders, "Workspaces" => SecWorkspaces,
            "Drives" => SecDrives, "Network" => SecNetwork, "Recent" => SecRecent, _ => null
        };
    }

    string SectionKeyOf(Control c)
    {
        foreach (var kv in customSectionRoots)
            if (ReferenceEquals(kv.Value, c)) return kv.Key;
        return ReferenceEquals(c, SecPlaces) ? "Places" : ReferenceEquals(c, SecBookmarks) ? "Bookmarks" :
            ReferenceEquals(c, SecTags) ? "Tags" : ReferenceEquals(c, SecSmartFolders) ? "SmartFolders" :
            ReferenceEquals(c, SecWorkspaces) ? "Workspaces" :
            ReferenceEquals(c, SecDrives) ? "Drives" :
            ReferenceEquals(c, SecNetwork) ? "Network" : ReferenceEquals(c, SecRecent) ? "Recent" : null;
    }

    /// <summary>Puts the sidebar sections into the saved order.</summary>
    void ApplySectionOrder()
    {
        var kids = SideSections.Children;
        kids.Clear();
        foreach (var key in S.SectionOrder)
            if (SectionByKey(key) is { } c) kids.Add(c);
        foreach (var key in new[] { "Places", "Bookmarks", "Tags", "SmartFolders", "Workspaces", "Drives", "Network", "Recent" })
            if (SectionByKey(key) is { } c && !kids.Contains(c)) kids.Add(c);
        foreach (var key in customSectionRoots.Keys)
            if (customSectionRoots[key] is { } c && !kids.Contains(c)) kids.Add(c);
    }

    void SaveSectionOrder()
    {
        S.SectionOrder = SideSections.Children.Select(SectionKeyOf).Where(k => k != null).ToList();
        SaveSoon();
    }

    /// <summary>The section (direct child of the sidebar stack) that a visual belongs to.</summary>
    Control SectionAt(Visual v)
    {
        for (; v != null; v = v.GetVisualParent())
            if (v is Control c && ReferenceEquals(c.GetVisualParent(), SideSections)) return c;
        return null;
    }

    internal void SetSectionVisible(string id, bool visible)
    {
        S.HiddenSections.RemoveAll(x => x == id);
        if (!visible) S.HiddenSections.Add(id);
        ApplySidebarSections();
        SaveSoon();
    }

    // ---------- pinned places ----------
    bool IsPinned(string path) => S.CustomPlaces.Any(p => Same(p, path));

    void RebuildPlaces()
    {
        Places.Clear();
        BuildPlaces();
        MarkActive();
    }

    void TogglePin(string path)
    {
        if (IsPinned(path)) UnpinPlace(path);
        else PinPlace(path);
    }

    void PinPlace(string path)
    {
        if (!SafeDirExists(path) || IsRemote(path) || IsTag(path)) { Toast(Loc.T("Only folders on this computer can be added to Places")); return; }
        path = Norm(path);
        if (IsPinned(path) || Places.Any(p => Same(p.Path, path))) { Toast($"“{Display(path)}” is already in Places"); return; }
        S.CustomPlaces.Add(path);
        RebuildPlaces();
        SaveSoon();
        Toast($"Added “{Display(path)}” to Places");
    }

    void UnpinPlace(string path)
    {
        S.CustomPlaces.RemoveAll(p => Same(p, path));
        RebuildPlaces();
        SaveSoon();
    }

    void MovePinned(string path, int delta)
    {
        int i = S.CustomPlaces.FindIndex(p => Same(p, path));
        int j = i + delta;
        if (i < 0 || j < 0 || j >= S.CustomPlaces.Count) return;
        (S.CustomPlaces[i], S.CustomPlaces[j]) = (S.CustomPlaces[j], S.CustomPlaces[i]);
        RebuildPlaces();
        SaveSoon();
    }

    void BuildPinnedMenu(ContextMenu menu, SideItem s)
    {
        int i = S.CustomPlaces.FindIndex(p => Same(p, s.Path));
        menu.Items.Add(MI(Loc.T("Open"), "", () => OpenSide(s, false)));
        menu.Items.Add(MI(Loc.T("Open in new tab"), "", () => OpenSide(s, true)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MI(Loc.T("Move up"), "", () => MovePinned(s.Path, -1), null, i > 0));
        menu.Items.Add(MI(Loc.T("Move down"), "", () => MovePinned(s.Path, 1), null, i >= 0 && i < S.CustomPlaces.Count - 1));
        menu.Items.Add(MI(Loc.T("Copy path"), "", () => SetClipboardText(s.Path)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MI(Loc.T("Remove from Places"), "", () => UnpinPlace(s.Path)));
    }

    // =====================================================================
    // Settings window bridge
    // =====================================================================
    SettingsWindow settingsWindow;

    void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings(null);

    internal void OpenSettings(string page)
    {
        if (settingsWindow != null)
        {
            settingsWindow.Activate();
            return;
        }
        settingsWindow = new SettingsWindow(this, page);
        settingsWindow.Closed += (_, _) => settingsWindow = null;
        settingsWindow.Show(this); // modeless: changes preview live in the main window
    }

    internal void SetTheme(string name) => ApplyTheme(name, S.Translucent);

    ThemeEditor themeEditor;

    internal void OpenThemeEditor(string name)
    {
        if (themeEditor is { } open)
        {
            if (!open.Dirty && open.EditedName != name) open.Close();
            else { open.Activate(); return; }
        }
        themeEditor = new ThemeEditor(this, Themes.Find(name));
        themeEditor.Closed += (s, _) => { if (ReferenceEquals(themeEditor, s)) themeEditor = null; };
        themeEditor.Show(this);
    }

    /// <summary>Deletes an own theme. When it's in use, the theme it was made from takes over.</summary>
    internal void DeleteTheme(ThemeDef t)
    {
        if (themeEditor?.EditedName == t.Name) themeEditor.Discard();
        S.CustomThemes.RemoveAll(x => x.Name == t.Name);
        if (S.Theme == t.Name) SetTheme(t.Description); // (Find falls back to the default theme)
        else SaveSoon();
    }
    internal void SetTranslucent(bool on) => ApplyTheme(S.Theme, on);

    /// <summary>Sidebar text/row metrics live in the app resources so the Button.side style and the template pick them up.</summary>
    internal static void ApplySidebarMetrics(double fontSize, double rowHeight)
    {
        var res = Application.Current?.Resources;
        if (res == null) return;
        res["SidebarFontSize"] = fontSize;
        res["SidebarRowHeight"] = rowHeight;
        res["SidebarGlyphSize"] = Math.Round(fontSize + 1.5, 1);
        res["SidebarDetailSize"] = Math.Max(8.0, Math.Round(fontSize - 1.5, 1));
    }

    internal void SetSidebarFontSize(double size)
    {
        S.SidebarFontSize = Math.Clamp(Math.Round(size * 2) / 2, 9, 22);
        ApplySidebarMetrics(S.SidebarFontSize, S.SidebarRowHeight);
        SaveSoon();
    }

    internal void SetSidebarRowHeight(double height)
    {
        S.SidebarRowHeight = Math.Clamp(Math.Round(height), 22, 64);
        ApplySidebarMetrics(S.SidebarFontSize, S.SidebarRowHeight);
        SaveSoon();
    }

    /// <summary>Live while the slider moves: only the colours change, so the window doesn't flicker.</summary>
    internal void SetTransparency(int percent)
    {
        S.Transparency = Math.Clamp(percent, 5, 90);
        if (!S.Translucent) { ApplyTheme(S.Theme, true); return; }
        Themes.Apply(S.Theme, S.Transparency);
        SaveSoon();
    }

    internal void SetShowHidden(bool on)
    {
        HiddenToggle.IsChecked = on;
        HiddenToggle_Click(null, null);
    }

    internal void SetViewMode(string mode) => SetView(mode);

    internal void SetSort(string by, bool desc)
    {
        S.SortBy = by;
        S.SortDesc = desc;
        ApplySort();
    }

    internal void SetFoldersFirst(bool on)
    {
        S.FoldersFirst = on;
        ApplySort();
    }

    internal void SetHiddenLast(bool on)
    {
        S.HiddenLast = on;
        ApplySort();
    }

    internal void SetRecentAdded(bool on, int minutes)
    {
        S.ShowRecentAdded = on;
        S.RecentAddedMinutes = Math.Clamp(minutes, 1, 1440);
        ApplySort();
        ScanSubRecent();
    }

    /// <summary>Switches the UI language and restarts Orbit so every label is rebuilt in it.</summary>
    internal async void SetLanguage(string code)
    {
        code = code == "de" ? "de" : "en";
        if (S.Language == code) return;
        S.Language = code;
        S.Save();
        if (!await ConfirmQuit()) { Toast(Loc.T("The language changes the next time Orbit starts.")); return; }
        RestartWanted = true;
        if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    internal void SetIconPack(string id)
    {
        if (S.IconPack == id) return;
        S.IconPack = id;
        RefreshIcons();
    }

    internal void SetPackThumbnails(bool on)
    {
        S.PackThumbnails = on;
        RefreshIcons();
    }

    internal void SetModelThumbnails(bool on)
    {
        S.ModelThumbnails = on;
        RefreshIcons();
    }

    void RefreshIcons()
    {
        IconService.ClearAll();
        foreach (var f in items) f.ResetIcons();
        foreach (var f in treeRows) f.ResetIcons();
        foreach (var f in DropItems) f.ResetIcons();
        SaveSoon();
    }

    /// <summary>Use a freedesktop icon theme folder. Returns an error message, or null when it worked.</summary>
    internal string SetCustomIconTheme(string dir)
    {
        var old = S.CustomIconTheme;
        S.CustomIconTheme = dir;
        IconPack.Unload(IconPack.Custom);
        if (IconPack.ErrorFor(IconPack.Custom) is { } err)
        {
            S.CustomIconTheme = old;
            IconPack.Unload(IconPack.Custom);
            return err;
        }
        S.IconPack = IconPack.Custom;
        RefreshIcons();
        return null;
    }

    internal void OpenConnectDialog() => ShowConnectDialog(null);
    internal void RedetectNetwork() { RebuildNetwork(); Toast(Loc.T("Cloud folders refreshed")); }
    internal void SaveSettingsSoon() => SaveSoon();
}
