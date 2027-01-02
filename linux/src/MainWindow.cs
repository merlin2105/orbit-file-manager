using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using IOPath = System.IO.Path;

namespace Orbit;

/// <summary>A list that can be replaced in one go (one Reset instead of thousands of Add notifications).</summary>
public sealed class BulkCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        Items.Clear();
        foreach (var i in items) Items.Add(i);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>Takes items out and puts new ones in until the list matches <paramref name="rows"/>, so everything else stays as
    /// it is on screen. False, and nothing done, when that would be too many steps or the order changed.</summary>
    public bool TryUpdate(IReadOnlyList<T> rows, int maxSteps = 30)
    {
        var wanted = new HashSet<T>(rows);
        var have = new HashSet<T>(Items);
        var gone = new List<int>();
        int at = 0, added = 0;
        for (int i = 0; i < Count; i++)
        {
            if (!wanted.Contains(Items[i])) { gone.Add(i); continue; }
            while (at < rows.Count && !have.Contains(rows[at])) { at++; added++; }
            if (at >= rows.Count || !ReferenceEquals(rows[at], Items[i])) return false;
            at++;
        }
        added += rows.Count - at;
        if (gone.Count + added > maxSteps) return false;
        for (int i = gone.Count - 1; i >= 0; i--) RemoveAt(gone[i]);
        for (int i = 0; i < rows.Count; i++)
            if (i >= Count || !ReferenceEquals(Items[i], rows[i])) Insert(i, rows[i]);
        return true;
    }
}

public partial class MainWindow : Window
{
    // ---------- bound collections ----------
    public ObservableCollection<TabState> Tabs { get; } = new();
    public ObservableCollection<SideItem> Places { get; } = new();
    public ObservableCollection<SideItem> Bookmarks { get; } = new();
    public ObservableCollection<SideItem> TagItems { get; } = new();
    public ObservableCollection<SideItem> Drives { get; } = new();
    public ObservableCollection<SideItem> Network { get; } = new();
    public ObservableCollection<SideItem> Recent { get; } = new();
    public ObservableCollection<Crumb> Crumbs { get; } = new();
    public ObservableCollection<FileItem> DropItems { get; } = new();

    static readonly string Home = Xdg.Home;
    static AppSettings S => AppSettings.Current;
    public static WindowIcon AppIcon { get; } = LoadIcon();

    static WindowIcon LoadIcon()
    {
        try { return new WindowIcon(AssetLoader.Open(new Uri("avares://orbit/Assets/orbit.png"))); } catch { return null; }
    }

    TabState current, startTab;
    List<FileItem> items = new();
    readonly BulkCollection<FileItem> view = new();
    Dictionary<string, FileItem> index = new(StringComparer.Ordinal);
    int loadVersion;
    bool loading;
    string loadError;
    string searchText = "";
    bool suppressSearch;
    FileSystemWatcher watcher;
    readonly ConcurrentQueue<(int ver, string path, bool overflow)> fsEvents = new();
    readonly DispatcherTimer fsTimer, driveTimer, toastTimer, saveTimer, recentTimer;
    readonly HashSet<string> cutPaths = new(StringComparer.Ordinal);
    readonly Dictionary<string, DateTime> seenAdded = new(StringComparer.Ordinal);
    bool drivesBusy;
    int anchorIndex = -1;
    /// <summary>Modifier keys as last seen by a key or pointer event (Avalonia has no global keyboard state).</summary>
    KeyModifiers mods;

    // drag state
    Point? dragStart;
    FileItem dragItem, pendingSingle, dropTarget, renameClickItem;
    PointerPressedEventArgs dragPress;

    ColumnDefinition SidebarCol => RootGrid.ColumnDefinitions[0];
    ListBox ActiveList => S.ViewMode switch { "details" => DetailsList, "tree" => TreeList, "columns" => ColumnsList, _ => GridList };
    ToggleButton[] SectionToggles => new[] { TglPlaces, TglBookmarks, TglTags, TglSmartFolders, TglWorkspaces, TglDrives, TglNetwork, TglRecent };
    ListBox[] AllLists => new[] { GridList, DetailsList, TreeList, ColumnsList };

    string pendingSelect;
    bool pendingPreview;

    public MainWindow() : this(null) { }

    public MainWindow(string startPath, string previewPath = null)
    {
        InitializeComponent();
        DataContext = this;
        Icon = AppIcon;
        OpenWindows.Add(this);
        Closing += Window_Closing;

        fsTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => FlushFsEvents());
        driveTimer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => RefreshDrives());
        FileOps.Failed += OnFileOpFailed;
        springTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(S.SpringDelaySeconds, 0.3, 10)) };
        springTimer.Tick += SpringTimer_Tick;
        toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        toastTimer.Tick += (_, _) => { toastTimer.Stop(); ToastBorder.IsVisible = false; };
        saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        saveTimer.Tick += (_, _) => { saveTimer.Stop(); if (PickSession.Active) return; CaptureState(); S.Save(); };
        recentTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
        recentTimer.Tick += (_, _) => OnRecentTimerTick();

        RestorePlacement();
        BuildPlaces();
        RebuildNetwork();
        RebuildBookmarks();
        RebuildTags();
        RebuildSmartFolders();
        RebuildWorkspaces();
        RebuildRecent();
        LoadDropzone();
        RefreshDrives();
        HiddenToggle.IsChecked = S.ShowHidden;
        ApplySidebar();
        ApplySectionStates();
        ApplySidebarSections();
        RebuildCustomSections();
        ApplySectionOrder();
        BuildDetailsHeader();
        ApplyViewVisibility();
        InitZoom();
        WireEvents();
        WireAudioPlayer();
        InitPickMode();
        WireColumnsPan();
        InitInfoPanel();

        var paths = new List<string>();
        if (!string.IsNullOrWhiteSpace(startPath))
        {
            var p = startPath.Trim('"');
            if (p is "trash:" or "trash:/" or "trash:///") p = RecycleBin.Path;
            if (RecycleBin.Is(p)) { paths.Add(p); p = null; }
            else if (!Archives.IsArc(p) && !Sftp.IsSftp(p) && !NetMount.IsNetUri(p)) { try { p = IOPath.GetFullPath(p); } catch { } }
            if (p == null) { /* Trash */ }
            else if (previewPath == null && File.Exists(p) && Archives.IsArchiveFile(p))
                p = Archives.Make(p, ""); // "Open with Orbit" on an archive opens it like a folder
            if (p == null) { }
            else if (Archives.IsArc(p))
            {
                if (File.Exists(Archives.Parse(p).archive)) paths.Add(p);
            }
            else if (Sftp.IsSftp(p)) paths.Add(p);
            else if (NetMount.IsNetUri(p)) pendingNet = p;
            else
            {
                bool selectIt = File.Exists(p) || (previewPath != null && Directory.Exists(p) && IOPath.GetDirectoryName(p) != null);
                if (selectIt)
                {
                    pendingSelect = p;
                    pendingPreview = previewPath != null;
                    p = IOPath.GetDirectoryName(p);
                }
                if (Directory.Exists(p)) paths.Add(p);
            }
        }
        bool fromArgs = paths.Count > 0;
        if (!fromArgs && S.RestoreTabs)
            foreach (var p in S.OpenTabs)
                if (IsTag(p) || MayExist(p)) paths.Add(p);
        if (paths.Count == 0) paths.Add(Home);
        foreach (var p in paths) Tabs.Add(new TabState { Path = Norm(p) });
        startTab = Tabs[fromArgs ? 0 : Math.Clamp(S.ActiveTab, 0, Tabs.Count - 1)];

        TabArea.SizeChanged += (_, _) => FitTabs();
        SizeChanged += (_, _) => FitTabs();
        Opened += OnOpened;
        PrepareIntro();
        Closing += OnClosing;
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) UpdateMaxState(); };
        ScalingChanged += (_, _) => { IconService.Scale = RenderScaling; };
        ApplyBackdrop();
    }

    string pendingNet;

    // =====================================================================
    // Window lifecycle
    // =====================================================================
    void OnOpened(object sender, EventArgs e)
    {
        PlayIntro();
        IconService.Scale = RenderScaling;
        SwitchTo(startTab);
        RestoreSplit();
        UpdateMaxState();
        if (AppSettings.LoadProblem is { } broken)
        {
            AppSettings.LoadProblem = null;
            Dispatcher.UIThread.Post(() => _ = Dialog.Info(this, Loc.T("Settings"), string.Format(Loc.T("Your settings file couldn't be read, so Orbit uses the last settings that worked. The unreadable file was kept:\n\n{0}"), broken), warning: true), DispatcherPriority.Loaded);
        }
        if (PendingSpacePath != null) { var sp = PendingSpacePath; PendingSpacePath = null; Dispatcher.UIThread.Post(() => OpenSpace(sp), DispatcherPriority.Loaded); }
        if (PendingConvertPath != null) { var cp = PendingConvertPath; PendingConvertPath = null; Dispatcher.UIThread.Post(() => OpenConvertPaths(new List<string> { cp }), DispatcherPriority.Loaded); }
        // the watch outlives this window, so it must not hold on to it
        WallpaperTheme.Watch(static () => Dispatcher.UIThread.Post(static () => { if (S.Theme == Themes.WallpaperName) OpenWindows.LastOrDefault()?.ApplyTheme(S.Theme, S.Translucent); }));
        if (PendingLock is { } pl) { PendingLock = null; Dispatcher.UIThread.Post(() => OpenLock(pl.Path, pl.Locking), DispatcherPriority.Loaded); }
        if (pendingNet != null) { var u = pendingNet; pendingNet = null; Dispatcher.UIThread.Post(() => Navigate(u), DispatcherPriority.Loaded); }
        Dispatcher.UIThread.Post(() => SearchService.Start(), DispatcherPriority.ApplicationIdle);
        Task.Run(PrivateTemp.CleanUp);
        if (BackgroundEnabled && !editsOffered) { editsOffered = true; Dispatcher.UIThread.Post(() => _ = OfferUnsavedEdits(), DispatcherPriority.Loaded); }
        StartClipboardWatch();
        FitTabs();
        RunTestScript();
    }

    void OnClosing(object sender, WindowClosingEventArgs e)
    {
        if (e.Cancel) return;
        recentTimer.Stop();
        StopSubRecent();
        loadVersion++; // a folder that is still loading must not start its watcher any more
        loadCts?.Cancel();
        StopWatcher();
        previewCts?.Cancel(); // a preview that is still loading would start playing after this
        StopMedia();
        StopAudio();
        StopTreeWatchers();
        StopSplitWatcher();
        // running timers and static events would keep the closed window alive
        foreach (var t in new[] { fsTimer, driveTimer, clipTimer, audioTimer, treeDebounce, splitDebounce }) t?.Stop();
        FileOps.Failed -= OnFileOpFailed;
        SearchService.StatusChanged -= OnIndexChanged;
        selCts?.Cancel();
        infoCts?.Cancel();
    }

    void OnFileOpFailed(string msg) => Dispatcher.UIThread.Post(() => Toast(msg));

    // =====================================================================
    // Themes and window chrome
    // =====================================================================
    void ApplyTheme(string name, bool translucent)
    {
        S.Theme = Themes.Find(name).Name;
        S.Translucent = translucent;
        Themes.Apply(S.Theme, S.Translucent ? S.Transparency : 0);
        if (IconPack.Tinted && IsLoaded) RefreshIcons();
        ApplyBackdrop();
        UpdateStar();
        BuildDetailsHeader();
        SaveSoon();
    }

    /// <summary>Translucent mode: ask the compositor to blur what's behind the window (KWin, Hyprland, picom…).</summary>
    void ApplyBackdrop()
    {
        // The compositor blurs the whole window rectangle, so a blur request leaks out of the rounded
        // corners as a soft glow. Only ask for blur while the window is square (maximized / fullscreen).
        bool square = WindowState == WindowState.Maximized || WindowState == WindowState.FullScreen;
        if (S.Translucent && square)
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent, WindowTransparencyLevel.None };
        else
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent, WindowTransparencyLevel.None };
        Background = Brushes.Transparent;
    }

    void UpdateMaxState()
    {
        bool max = WindowState == WindowState.Maximized || WindowState == WindowState.FullScreen;
        Root.BorderThickness = new Thickness(max ? 0 : 1);
        Root.CornerRadius = new CornerRadius(max ? 0 : 12);
        Grips.IsVisible = !max;
        MaxBtn.Content = max ? "⤣" : "⤢";
        ApplyBackdrop();
    }

    void RestorePlacement()
    {
        Width = S.Width;
        Height = S.Height;
        if (S.Left is double l && S.Top is double t && l > -50 && t > -20)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint((int)l, (int)t);
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (S.Maximized) WindowState = WindowState.Maximized;
        // automated tests (tools/) place windows explicitly: ORBIT_TEST_GEOMETRY="x,y,width,height"
        if (Environment.GetEnvironmentVariable("ORBIT_TEST_GEOMETRY") is { } g && g.Split(',') is { Length: 4 } p)
        {
            WindowState = WindowState.Normal;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(int.Parse(p[0]), int.Parse(p[1]));
            Width = double.Parse(p[2]);
            Height = double.Parse(p[3]);
        }
        OrbitWindow.KeepHeight(this);
    }

    void CaptureState()
    {
        S.OpenTabs = Tabs.Select(t => t.Path).ToList();
        S.ActiveTab = Math.Max(0, Tabs.IndexOf(current));
        S.Maximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal && Width > 0 && !double.IsNaN(Width))
        {
            S.Left = Position.X; S.Top = Position.Y;
            // fractional scaling rounds the size up at every start; saving that would make the window grow each time
            if (Math.Abs(Width - S.Width) >= 3) S.Width = Width;
            if (Math.Abs(Height - S.Height) >= 3) S.Height = Height;
        }
        if (!S.SidebarCollapsed && SidebarCol.ActualWidth >= 180) S.SidebarWidth = SidebarCol.ActualWidth;
        foreach (var t in SectionToggles) S.Sections[(string)t.Content] = t.IsChecked == true;
        S.Columns = DetailsColumns.Instance.Widths;
        S.VisibleColumns = DetailsColumns.Instance.VisibleList();
    }

    void SaveSoon() { if (PickSession.Active) return; saveTimer.Stop(); saveTimer.Start(); }

    void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Max_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    /// <summary>The title-bar X minimises to the taskbar and keeps Orbit running (like Dolphin's window closing);
    /// really quit with the taskbar's "Close", Ctrl+Q or ⋯ › Quit Orbit.</summary>
    void Close_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void FitTabs()
    {
        if (TabArea.Bounds.Width > 0) TabStrip.MaxWidth = Math.Max(80, TabArea.Bounds.Width - 46);
    }

    /// <summary>Title-bar dragging, double-click to maximize and the resize grips (Orbit draws its own frame).</summary>
    void WireChrome()
    {
        void Caption(Control c)
        {
            c.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                if (e.Source is Visual v && (v.FindAncestorOfType<Button>(true) != null || v.FindAncestorOfType<Border>(true) is { } b && b.Classes.Contains("tab"))) return;
                if (e.ClickCount == 2) { Max_Click(null, null); e.Handled = true; return; }
                BeginMoveDrag(e);
                e.Handled = true;
            };
        }
        Caption(TitleBar);
        Caption(SidebarHead);
        foreach (var g in Grips.Children.OfType<Border>())
        {
            var edge = (string)g.Tag switch
            {
                "N" => WindowEdge.North, "S" => WindowEdge.South, "W" => WindowEdge.West, "E" => WindowEdge.East,
                "NW" => WindowEdge.NorthWest, "NE" => WindowEdge.NorthEast, "SW" => WindowEdge.SouthWest, _ => WindowEdge.SouthEast
            };
            g.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && WindowState == WindowState.Normal) { BeginResizeDrag(edge, e); e.Handled = true; }
            };
        }
    }

    // =====================================================================
    // Path helpers
    // =====================================================================
    /// <summary>A virtual list of real files rather than a folder: a tag view, smart folder, or the Trash.</summary>
    static bool IsTag(string p) => p != null && (p.StartsWith("tag:", StringComparison.Ordinal) || IsSmart(p) || RecycleBin.Is(p));
    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.Ordinal);
    static bool SafeDirExists(string p) => !string.IsNullOrWhiteSpace(p) && global::Orbit.Drives.FolderExists(p) == true;
    /// <summary>The same, but true as well when the drive doesn't answer and nobody can tell.</summary>
    static bool MayExist(string p) => !string.IsNullOrWhiteSpace(p) && global::Orbit.Drives.FolderExists(p) != false;

    static bool IsRemote(string p) => Sftp.IsSftp(p);
    static bool LocationExists(string p) => IsTag(p) || IsRemote(p) || Archives.IsArc(p) || global::Orbit.Drives.IsOrbitRcloneMount(p) || MayExist(p);

    static string Norm(string p)
    {
        if (string.IsNullOrWhiteSpace(p) || IsTag(p)) return p;
        if (p.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase)) p = "sftp://" + p[6..];
        if (Archives.IsArc(p) || NetMount.IsNetUri(p)) return p;
        if (Sftp.IsSftp(p)) { try { return Sftp.Normalize(p); } catch { return p; } }
        try { p = IOPath.GetFullPath(p); } catch { return p; }
        if (p.Length > 1) p = p.TrimEnd('/');
        return p;
    }

    public static string Display(string p)
    {
        if (string.IsNullOrEmpty(p)) return "";
        if (RecycleBin.Is(p)) return Loc.T("Trash");
        if (IsSmart(p)) return (Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow is MainWindow mw ? mw.SmartDisplayName(p) : Loc.T("Smart Folder");
        if (IsTag(p)) return p[4..];
        if (Archives.IsArc(p)) { try { return Archives.NameOf(p); } catch { return p; } }
        if (IsRemote(p)) { try { return Sftp.NameOf(p); } catch { return p; } }
        if (Same(p, Home)) return Loc.T("Home");
        if (p == "/") return Loc.T("File System");
        var gvfs = GvfsName(p);
        if (gvfs != null) return gvfs;
        var name = IOPath.GetFileName(p.TrimEnd('/'));
        return string.IsNullOrEmpty(name) ? p : name;
    }

    /// <summary>"smb-share:server=nas,share=media" → "media on nas".</summary>
    static string GvfsName(string p)
    {
        var name = IOPath.GetFileName(p);
        if (!IOPath.GetDirectoryName(p)?.EndsWith("/gvfs") ?? true) return null;
        var m = System.Text.RegularExpressions.Regex.Match(name, @"(?:server|host)=([^,]+)");
        var s = System.Text.RegularExpressions.Regex.Match(name, @"share=([^,]+)");
        if (!m.Success) return null;
        return s.Success ? $"{s.Groups[1].Value} on {m.Groups[1].Value}" : m.Groups[1].Value;
    }

    static string ParentOf(string p)
    {
        if (IsTag(p)) return null;
        if (Archives.IsArc(p)) { try { return Archives.ParentOf(p); } catch { return null; } }
        if (IsRemote(p)) { try { return Sftp.ParentOf(p); } catch { return null; } }
        if (p == "/") return null;
        try { return Directory.GetParent(p)?.FullName; } catch { return null; }
    }

    static string UniqueName(ICollection<string> taken, string baseName, string ext)
    {
        string candidate = baseName + ext;
        for (int i = 2; taken.Contains(candidate); i++) candidate = $"{baseName} ({i}){ext}";
        return candidate;
    }

    static string UniqueName(string dir, string baseName, string ext)
    {
        string candidate = baseName + ext;
        for (int i = 2; File.Exists(IOPath.Combine(dir, candidate)) || Directory.Exists(IOPath.Combine(dir, candidate)); i++)
            candidate = $"{baseName} ({i}){ext}";
        return candidate;
    }

    // =====================================================================
    // Sidebar
    // =====================================================================
    void BuildPlaces()
    {
        void Add(string name, string glyph, string path)
        {
            if (SafeDirExists(path) && (path == Home || !Places.Any(p => Same(p.Path, Norm(path)))))
                Places.Add(new SideItem { Name = name, Glyph = glyph, Path = Norm(path), Kind = "place" });
        }
        Add(Loc.T("Home"), "", Home);
        Add(Loc.T("Desktop"), "", Xdg.UserDir("DESKTOP", "Desktop"));
        Add(Loc.T("Documents"), "", Xdg.UserDir("DOCUMENTS", "Documents"));
        Add(Loc.T("Downloads"), "", Xdg.UserDir("DOWNLOAD", "Downloads"));
        Add(Loc.T("Pictures"), "", Xdg.UserDir("PICTURES", "Pictures"));
        Add(Loc.T("Music"), "", Xdg.UserDir("MUSIC", "Music"));
        Add(Loc.T("Videos"), "", Xdg.UserDir("VIDEOS", "Videos"));
        Places.Add(new SideItem { Name = Loc.T("Trash"), Glyph = "", Path = RecycleBin.Path, Kind = "recycle", ToolTipText = Loc.T("Restore or permanently delete items; drop files here to delete them") });
        foreach (var p in S.CustomPlaces)
            if (MayExist(p)) Places.Add(new SideItem { Name = Display(p), Glyph = "", Path = Norm(p), Kind = "pinned", ToolTipText = p });
        ApplyPlacesOrder();
    }

    /// <summary>Stable key for a Place so a drag &amp; drop order can be saved and restored.</summary>
    static string PlaceKey(SideItem s) => s.Kind == "recycle" ? "trash" : s.Kind == "pinned" ? "pin:" + s.Path : "place:" + s.Path;

    /// <summary>Brings the Places list into the order the user dragged it into.</summary>
    void ApplyPlacesOrder()
    {
        if (S.PlacesOrder == null || S.PlacesOrder.Count == 0) return;
        var ordered = new List<SideItem>();
        foreach (var key in S.PlacesOrder)
        {
            var hit = Places.FirstOrDefault(p => PlaceKey(p) == key);
            if (hit != null && !ordered.Contains(hit)) ordered.Add(hit);
        }
        foreach (var p in Places) if (!ordered.Contains(p)) ordered.Add(p);
        Places.Clear();
        foreach (var p in ordered) Places.Add(p);
    }

    /// <summary>Moves a place (or pinned folder) before/after another one after a drag &amp; drop.</summary>
    internal void MovePlaceItem(string path, string targetPath, bool after)
    {
        int from = -1, to = -1;
        for (int i = 0; i < Places.Count; i++)
        {
            if (Places[i].Path == path) from = i;
            if (Places[i].Path == targetPath) to = i;
        }
        if (from < 0 || to < 0 || from == to) return;
        var moving = Places[from];
        Places.RemoveAt(from);
        if (from < to) to--;
        if (after) to++;
        Places.Insert(Math.Clamp(to, 0, Places.Count), moving);
    }

    void SavePlacesOrder()
    {
        S.PlacesOrder = Places.Select(PlaceKey).ToList();
        SaveSoon();
    }

    void RebuildBookmarks()
    {
        Bookmarks.Clear();
        foreach (var p in S.Bookmarks)
            Bookmarks.Add(new SideItem { Name = Display(p), Glyph = "", Path = p, Kind = "bookmark" });
        NoBookmarks.IsVisible = Bookmarks.Count == 0;
        MarkActive();
    }

    void RebuildRecent()
    {
        Recent.Clear();
        foreach (var p in S.Recent.Take(6))
            Recent.Add(new SideItem { Name = Display(p), Glyph = "", Path = p, Kind = "recent" });
        RecentBlock.IsVisible = Recent.Count > 0;
        MarkActive();
    }

    void RebuildTags()
    {
        TagItems.Clear();
        var used = new HashSet<string>(S.Tags.Values.SelectMany(v => v));
        foreach (var t in TagPalette.Names.Where(used.Contains))
            TagItems.Add(new SideItem { Name = t, Path = "tag:" + t, TagBrush = TagPalette.Brush(t), Kind = "tag" });
        NoTags.IsVisible = TagItems.Count == 0;
        MarkActive();
    }

    void AddRecent(string path)
    {
        S.Recent.RemoveAll(r => Same(r, path));
        S.Recent.Insert(0, path);
        if (S.Recent.Count > 12) S.Recent.RemoveRange(12, S.Recent.Count - 12);
        RebuildRecent();
        SaveSoon();
    }

    async void RefreshDrives()
    {
        if (drivesBusy) return;
        drivesBusy = true;
        try
        {
            var list = (await Task.Run(Orbit.Drives.List))
                .Where(d => !(d.Fs == "fuse.rclone" && Orbit.Drives.IsOrbitRcloneMount(d.Mount)))
                .ToList();
            list.AddRange(await Task.Run(Orbit.Drives.Unmounted));
            bool sameSet = list.Count == Drives.Count && list.Select(x => x.Mount).SequenceEqual(Drives.Select(d => d.Path), StringComparer.Ordinal);
            if (!sameSet)
            {
                Drives.Clear();
                foreach (var d in list)
                {
                    bool unmounted = d.Mount == d.Device;
                    var glyph = d.Optical ? "" : d.Removable ? "" : d.Network ? (d.Fs == "fuse.rclone" ? "\ue753" : "\ue774") : "";
                    Drives.Add(new SideItem
                    {
                        Name = d.Name,
                        Path = d.Mount,
                        Glyph = glyph,
                        Kind = unmounted ? "unmounted" : "drive",
                        Device = d.Device,
                        Removable = d.Removable || d.Optical || d.Device.Contains("/loop"),
                        ShowUsage = !unmounted && d.Total > 0,
                        ToolTipText = unmounted ? $"{d.Name} ({d.Device}) — click to mount and open" : string.IsNullOrEmpty(d.Label) ? $"{d.Mount} ({d.Fs})" : $"{d.Label} ({d.Mount})"
                    });
                }
                MarkActive();
                RefreshDropzone();
            }
            for (int i = 0; i < list.Count && i < Drives.Count; i++)
            {
                if (Drives[i].Kind == "unmounted") { Drives[i].Detail = Fmt.Size(list[i].Total); continue; }
                if (list[i].Total == global::Orbit.Drives.NoAnswer) { Drives[i].Detail = Drives[i].ToolTipText = Loc.T("not responding"); Drives[i].Usage = 0; continue; }
                Drives[i].Detail = Fmt.Size(list[i].Free) + " " + Loc.T("free");
                double used = list[i].Total > 0 ? 1.0 - (double)list[i].Free / list[i].Total : 0;
                Drives[i].Usage = used;
                Drives[i].UsageWarn = used >= 0.85 && used < 0.95;
                Drives[i].UsageCrit = used >= 0.95;
                Drives[i].ToolTipText = $"{list[i].Name} — {string.Format(Loc.T("{0} of {1} used"), Fmt.Size(Math.Max(0, list[i].Total - list[i].Free)), Fmt.Size(list[i].Total))} ({used * 100:0} %) · {Fmt.Size(list[i].Free)} {Loc.T("free")}";
            }
        }
        catch { }
        finally { drivesBusy = false; }
    }

    void MarkActive()
    {
        var p = current?.Path;
        foreach (var col in new[] { Places, Bookmarks, TagItems, SmartFolders, Drives, Network, Recent })
            foreach (var s in col) s.IsActive = p != null && Same(s.Path, p);
    }

    void ApplySectionStates()
    {
        foreach (var t in SectionToggles)
            t.IsChecked = !S.Sections.TryGetValue((string)t.Content, out var open) || open;
    }

    void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        if (!S.SidebarCollapsed && SidebarCol.ActualWidth >= 180) S.SidebarWidth = SidebarCol.ActualWidth;
        S.SidebarCollapsed = !S.SidebarCollapsed;
        ApplySidebar();
        SaveSoon();
    }

    void ApplySidebar()
    {
        if (S.SidebarCollapsed)
        {
            SidebarCol.MinWidth = 0;
            SidebarCol.Width = new GridLength(0);
            Sidebar.IsVisible = false;
            Splitter.IsVisible = false;
            ShowSidebarBtn.IsVisible = true;
        }
        else
        {
            Sidebar.IsVisible = true;
            Splitter.IsVisible = true;
            SidebarCol.MinWidth = 180;
            SidebarCol.Width = new GridLength(S.SidebarWidth);
            ShowSidebarBtn.IsVisible = false;
        }
    }

    void SideItem_Click(object sender, RoutedEventArgs e)
    {
        if (DateTime.UtcNow < sideClickBlockedUntil) return; // the click that ends a drag in a section must not navigate
        if (((Control)sender).Tag is SideItem s) OpenSide(s, false);
    }

    void OpenSide(SideItem s, bool newTab)
    {
        if (s.Kind == "recycle")
        {
            if (newTab) AddTab(RecycleBin.Path, true); else Navigate(RecycleBin.Path);
            return;
        }
        if (s.Kind == "connect") { ShowConnectDialog(null); return; }
        if (s.Kind == "workspace") { OpenWorkspace(FindWorkspace(s.Path)); return; }
        if (s.Kind == "server") { _ = ConnectServer(s.Server, newTab, null); return; }
        if (s.Kind == "unmounted") { MountDrive(s, newTab); return; }
        if (!LocationExists(s.Path) && !NetMount.IsNetUri(s.Path))
        {
            Toast($"“{s.Name}” is not available");
            return;
        }
        if (newTab) AddTab(s.Path, true);
        else Navigate(s.Path);
    }

    void SideItem_PointerReleased(object sender, PointerReleasedEventArgs e)
    {
        if (((Control)sender).Tag is not SideItem s) return;
        if (e.InitialPressMouseButton == MouseButton.Middle && s.Kind is not ("recycle" or "connect"))
        {
            if (s.Kind == "server") _ = ConnectServer(s.Server, true, null);
            else if (s.Kind == "unmounted") MountDrive(s, true);
            else AddTab(s.Path, false);
            e.Handled = true;
        }
        else if (e.InitialPressMouseButton == MouseButton.Right)
        {
            e.Handled = true;
            ShowSideMenu((Control)sender, s);
        }
    }

    void ShowSideMenu(Control anchor, SideItem s)
    {
        var menu = new ContextMenu();
        if (s.Kind == "custom")
        {
            BuildCustomItemMenu(menu, s);
            OpenMenu(menu, anchor, null);
            return;
        }
        if (s.Kind == "smart")
        {
            BuildSmartMenu(menu, s);
            OpenMenu(menu, anchor, null);
            return;
        }
        if (s.Kind == "workspace")
        {
            BuildWorkspaceMenu(menu, s);
            OpenMenu(menu, anchor, null);
            return;
        }
        if (s.Kind is "server" or "connect" or "pinned")
        {
            if (s.Kind == "pinned") BuildPinnedMenu(menu, s);
            else BuildServerMenu(menu, s);
            OpenMenu(menu, anchor, null);
            return;
        }
        if (s.Kind == "recycle")
        {
            AddRecycleSideItems(menu, s);
        }
        else
        {
            menu.Items.Add(MI(Loc.T("Open"), "", () => OpenSide(s, false)));
            menu.Items.Add(MI(Loc.T("Open in new tab"), "", () => OpenSide(s, true)));
            AddDriveMenuItems(menu, s);
            if (s.Kind == "unmounted")
                menu.Items.Add(MI(Loc.T("Eject"), "", () => EjectDrive(s)));
            else if (!IsTag(s.Path))
            {
                menu.Items.Add(new Separator());
                bool marked = S.Bookmarks.Any(b => Same(b, s.Path));
                menu.Items.Add(MI(marked ? Loc.T("Remove bookmark") : Loc.T("Add bookmark"), marked ? "" : "", () => ToggleBookmark(s.Path)));
                if (s.Kind == "recent")
                    menu.Items.Add(MI(Loc.T("Remove from Recent"), "", () => { S.Recent.RemoveAll(r => Same(r, s.Path)); RebuildRecent(); SaveSoon(); }));
                menu.Items.Add(MI(Loc.T("Copy path"), "", () => SetClipboardText(s.Path)));
                menu.Items.Add(MI(Loc.T("Open in Terminal"), "", () => Try(() => Shell.OpenTerminal(s.Path))));
                menu.Items.Add(MI(Loc.T("Open in File Manager"), "", () => Try(() => Shell.OpenInFileManager(s.Path))));
                menu.Items.Add(new Separator());
                menu.Items.Add(MI(Loc.T("Properties"), "", () => ShowPropertiesFor(s.Path)));
            }
            else
            {
                var tag = s.Path[4..];
                menu.Items.Add(new Separator());
                menu.Items.Add(MI($"Remove “{tag}” from all items", "", () => RemoveTagEverywhere(tag)));
            }
        }
        OpenMenu(menu, anchor, null);
    }

    // =====================================================================
    // Tabs
    // =====================================================================
    TabState AddTab(string path, bool activate)
    {
        var t = new TabState { Path = Norm(path) };
        int i = current != null ? Tabs.IndexOf(current) + 1 : Tabs.Count;
        Tabs.Insert(Math.Clamp(i, 0, Tabs.Count), t);
        if (activate) SwitchTo(t);
        SaveSoon();
        return t;
    }

    void SwitchTo(TabState t)
    {
        if (t == null || ReferenceEquals(current, t)) return;
        CommitAnyRename();
        if (current != null) current.IsActive = false;
        current = t;
        t.IsActive = true;
        ClearSearch(false);
        LoadCurrent();
        SaveSoon();
    }

    void CloseTab(TabState t)
    {
        if (t == null) return;
        if (Tabs.Count == 1)
        {
            t.Back.Clear();
            t.Forward.Clear();
            Navigate(Home, history: false);
            return;
        }
        int i = Tabs.IndexOf(t);
        Tabs.Remove(t);
        if (ReferenceEquals(t, current))
        {
            current = null;
            SwitchTo(Tabs[Math.Min(i, Tabs.Count - 1)]);
        }
        SaveSoon();
    }

    void CycleTab(int dir)
    {
        if (Tabs.Count < 2) return;
        int i = (Tabs.IndexOf(current) + dir + Tabs.Count) % Tabs.Count;
        SwitchTo(Tabs[i]);
    }

    void NewTab_Click(object sender, RoutedEventArgs e) => AddTab(IsTag(current?.Path) ? Home : current?.Path ?? Home, true);

    void TabClose_Click(object sender, RoutedEventArgs e)
    {
        if (((Control)sender).Tag is TabState t) CloseTab(t);
        e.Handled = true;
    }

    // =====================================================================
    // Navigation
    // =====================================================================
    void Navigate(string path, string select = null, bool history = true)
    {
        if (current == null || string.IsNullOrWhiteSpace(path)) return;
        path = Norm(path);
        if (NetMount.IsNetUri(path)) { _ = ConnectNetAndGo(path, select, history); return; }
        if (!LocationExists(path))
        {
            try
            {
                if (File.Exists(path)) { Navigate(IOPath.GetDirectoryName(path), path, history); return; }
            }
            catch { }
            Toast($"Can't find “{path}”");
            return;
        }
        CommitAnyRename();
        if (history && current.Path != null && !Same(current.Path, path))
        {
            current.Back.Push(current.Path);
            current.Forward.Clear();
        }
        current.Path = path;
        if (!IsTag(path)) AddRecent(path);
        ClearSearch(false);
        LoadCurrent(select);
        SaveSoon();
    }

    void GoBack()
    {
        if (current == null || current.Back.Count == 0) return;
        CommitAnyRename();
        var from = current.Path;
        current.Forward.Push(from);
        current.Path = current.Back.Pop();
        ClearSearch(false);
        LoadCurrent(from);
    }

    void GoForward()
    {
        if (current == null || current.Forward.Count == 0) return;
        CommitAnyRename();
        current.Back.Push(current.Path);
        current.Path = current.Forward.Pop();
        ClearSearch(false);
        LoadCurrent();
    }

    void GoUp()
    {
        if (current == null) return;
        var parent = ParentOf(current.Path);
        if (parent != null) Navigate(parent, Archives.IsArc(current.Path) ? ArchiveSelectOnUp(current.Path) : current.Path);
    }

    void Back_Click(object sender, RoutedEventArgs e) => GoBack();
    void Forward_Click(object sender, RoutedEventArgs e) => GoForward();
    void Up_Click(object sender, RoutedEventArgs e) => GoUp();
    void Refresh_Click(object sender, RoutedEventArgs e) => LoadCurrent(keepSelection: true);
    void Star_Click(object sender, RoutedEventArgs e) => ToggleBookmark(null);

    FileActivity trashLoadActivity;
    CancellationTokenSource trashLoadCancellation;
    CancellationTokenSource loadCts;

    void LoadingCancel_Click(object sender, RoutedEventArgs e)
    {
        if (!loading) return;
        loadVersion++;
        loadCts?.Cancel();
        trashLoadCancellation?.Cancel();
        trashLoadActivity?.Dispose();
        trashLoadActivity = null;
        loading = false;
        LoadingPanel.IsVisible = false;
        LoadingHint.IsVisible = false;
        loadError = Loc.T("Loading cancelled");
        UpdateStatus();
        FocusList();
    }

    void SelCancel_Click(object sender, RoutedEventArgs e)
    {
        selCts?.Cancel();
        folderSumSkipped = true;
        ShowSelText();
    }

    async void LoadCurrent(string select = null, bool keepSelection = false)
    {
        if (keepSelection && Renaming) { reloadAfterRename = true; return; }
        reloadAfterRename = refreshAfterRename = false;
        ClearFolderComparison();
        if (current == null) return;
        if (keepSelection)
        {
            gitCache.Clear(); // a refresh (F5) also reads the Git status again
            ReloadTreeChildren();
            folderSumStamp = null;
            folderSumSkipped = false;
            infoKey = null;
        }
        int ver = ++loadVersion;
        fsNotBefore = 0;
        string path = current.Path;
        loadCts?.Cancel();
        var currentLoadCts = new CancellationTokenSource();
        loadCts = currentLoadCts;
        var loadToken = currentLoadCts.Token;
        trashLoadActivity?.Dispose();
        trashLoadCancellation?.Cancel();
        var trashCancellation = RecycleBin.Is(path) ? new CancellationTokenSource() : null;
        trashLoadCancellation = trashCancellation;
        using var activity = RecycleBin.Is(path) ? BeginFileActivity(Loc.T("Loading Trash…"), changesFiles: false) : null;
        trashLoadActivity = activity;
        var list0 = ActiveList;
        double keepOffset = keepSelection ? (ScrollOf(list0)?.Offset.Y ?? 0) : 0;
        if (!keepSelection) ClosePreview();

        StopWatcher();
        IconService.CancelPending();
        UpdateChrome();
        UpdatePickBar();
        loading = true;
        loadError = null;
        if (!keepSelection) ShowItems(new List<FileItem>());
        EmptyPanel.IsVisible = false;

        _ = Task.Delay(180).ContinueWith(_ => Dispatcher.UIThread.Post(() => { if (ver == loadVersion && loading) LoadingPanel.IsVisible = true; }));

        List<string> tagPaths = null;
        SavedSearch smartSearch = null;
        if (IsSmart(path))
            smartSearch = FindSmart(path);
        else if (IsTag(path) && !RecycleBin.Is(path))
        {
            var tag = path[4..];
            tagPaths = S.Tags.Where(kv => kv.Value.Contains(tag)).Select(kv => kv.Key).ToList();
        }

        List<FileItem> result = null;
        string err = null;
        bool remote = IsRemote(path);
        if (remote && !Sftp.IsConnected(path))
        {
            LoadingText.Text = Loc.T("Connecting…");
            LoadingPanel.IsVisible = true;
            var cerr = await EnsureSftp(path);
            if (ver != loadVersion) return;
            if (cerr != null) err = cerr.Length == 0 ? "Not signed in to this server. Press F5 to try again." : cerr;
        }
        LoadingText.Text = Loc.T("Loading…");
        bool isCloudMount = !remote && !IsTag(path) && !Archives.IsArc(path) && global::Orbit.Drives.IsOrbitRcloneMount(path);
        LoadingHint.IsVisible = isCloudMount;
        Action<int> reportCount = count => Dispatcher.UIThread.Post(() =>
        {
            if (ver == loadVersion && loading)
                LoadingText.Text = string.Format(Loc.T("Loading… ({0} items)"), count.ToString("N0"));
        });
        // watching starts before the folder is read, so nothing that appears in between is missed
        bool watch = !IsTag(path) && !remote && !Archives.IsArc(path) && !isCloudMount;
        FileSystemWatcher early = null;
        if (err == null)
        {
            try
            {
                result = await Task.Run(() =>
                {
                    if (watch) early = MakeWatcher(path, ver);
                    return trashCancellation != null ? RecycleBin.List(trashCancellation.Token) : smartSearch != null ? LoadSmartItems(smartSearch, loadToken) : tagPaths != null ? FromPaths(tagPaths) : Archives.IsArc(path) ? Archives.List(path) : remote ? Sftp.List(path) : Enumerate(path, loadToken, reportCount);
                });
            }
            catch (OperationCanceledException) when (loadToken.IsCancellationRequested || trashCancellation?.IsCancellationRequested == true) { early?.Dispose(); return; }
            catch (Exception ex) when (remote) { err = Sftp.Describe(ex); }
            catch (Exception ex) when (Archives.IsArc(path)) { err = ArchiveError(ex); }
            catch (UnauthorizedAccessException) { err = "You don't have permission to view this folder."; }
            catch (DirectoryNotFoundException) { err = "This folder no longer exists."; }
            catch (Exception ex) { err = ex.Message; }
        }

        if (ReferenceEquals(loadCts, currentLoadCts))
            loadCts = null;
        if (trashCancellation != null && ReferenceEquals(trashLoadCancellation, trashCancellation))
            trashLoadCancellation = null;
        if (ver != loadVersion || err != null) early?.Dispose();
        if (ver != loadVersion) return; // user navigated somewhere else meanwhile

        loading = false;
        LoadingPanel.IsVisible = false;
        LoadingHint.IsVisible = false;
        loadError = err;
        result ??= new List<FileItem>();
        foreach (var f in result)
        {
            ApplyTags(f);
            if (cutPaths.Contains(f.FullPath)) f.IsCut = true;
        }
        if (err == null) watcher = early;
        var list = ActiveList;
        if (keepSelection)
        {
            Refill(list, () => ShowItems(result));
            UpdateColumnPreview();
        }
        else ShowItems(result);
        ScanSubRecent();
        if (select != null && index.TryGetValue(select, out var s) && ListContains(list, s))
        {
            list.SelectedItem = s;
            list.ScrollIntoView(s);
        }
        else if (keepSelection && keepOffset > 0)
        {
            Dispatcher.UIThread.Post(() => { if (ScrollOf(list) is { } sv) sv.Offset = new Vector(sv.Offset.X, keepOffset); }, DispatcherPriority.Loaded);
        }
        UpdateStatus();
        FocusList();

        // file passed on the command line: select it (and preview it with --preview)
        if (pendingSelect != null)
        {
            var want = pendingSelect;
            bool show = pendingPreview;
            pendingSelect = null;
            pendingPreview = false;
            if (index.TryGetValue(want, out var target))
            {
                list.SelectedItem = target;
                list.ScrollIntoView(target);
                if (show) Dispatcher.UIThread.Post(OpenPreview, DispatcherPriority.Loaded);
            }
        }
    }

    static bool ListContains(ListBox l, FileItem f) => l.ItemsSource is System.Collections.IList il && il.Contains(f);

    static List<FileItem> Enumerate(string path, CancellationToken ct = default, Action<int> reportCount = null)
    {
        var di = new DirectoryInfo(path);
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false
        };
        var list = new List<FileItem>();
        long lastReportMs = 0;
        Stopwatch sw = reportCount != null ? Stopwatch.StartNew() : null;
        foreach (var fsi in di.EnumerateFileSystemInfos("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            try { list.Add(FileItem.From(fsi)); } catch { }
            if (sw != null && (list.Count & 63) == 0 && sw.ElapsedMilliseconds - lastReportMs >= 200)
            {
                lastReportMs = sw.ElapsedMilliseconds;
                reportCount(list.Count);
            }
        }
        return list;
    }

    static List<FileItem> FromPaths(IEnumerable<string> paths)
    {
        var list = new List<FileItem>();
        foreach (var p in paths)
        {
            var f = FileItem.TryFromPath(p);
            if (f != null) list.Add(f);
        }
        return list;
    }

    void ShowItems(List<FileItem> list)
    {
        items = list;
        index = new Dictionary<string, FileItem>(StringComparer.Ordinal);
        foreach (var f in list)
        {
            ApplySeenAdded(f);
            index[f.FullPath] = f;
        }
        view.ReplaceAll(Sorted(items.Where(FilterItem)));
        BindActiveView();
        ScheduleRecentExpiry();
        RefreshGitStatusAsync(current?.Path);
        SyncTerminalFolder(current?.Path);
        anchorIndex = -1;
    }

    bool CanShowRecentAdded() =>
        Grouping.RecentAddedActive() && current != null &&
        !RecycleBin.Is(current.Path) && !IsTag(current.Path) &&
        !Archives.IsArc(current.Path) && !IsRemote(current.Path) &&
        !global::Orbit.Drives.IsOrbitRcloneMount(current.Path);

    void ApplySeenAdded(FileItem f)
    {
        if (!seenAdded.TryGetValue(f.FullPath, out var seen)) return;
        if (seen >= Grouping.RecentAddedCutoff(DateTime.Now))
        {
            if (seen > f.Added) f.SetAdded(seen);
        }
        else seenAdded.Remove(f.FullPath);
    }

    void ScheduleRecentExpiry()
    {
        recentTimer.Stop();
        if (!CanShowRecentAdded() || items.Count == 0) return;
        var now = DateTime.Now;
        var cutoff = Grouping.RecentAddedCutoff(now);
        if (seenAdded.Count > 256)
            foreach (var k in seenAdded.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList())
                seenAdded.Remove(k);
        DateTime? oldestRecent = null;
        foreach (var f in items.Concat(VisibleSubRecent(now)))
        {
            if (!FilterItem(f) || !Grouping.IsRecentAdded(f, cutoff)) continue;
            if (oldestRecent == null || f.Added < oldestRecent.Value)
                oldestRecent = f.Added;
        }
        if (oldestRecent == null) return;
        var window = TimeSpan.FromMinutes(Math.Clamp(S.RecentAddedMinutes, 1, 1440));
        var delay = (oldestRecent.Value + window) - now + TimeSpan.FromMilliseconds(200);
        if (delay < TimeSpan.FromMilliseconds(200)) delay = TimeSpan.FromMilliseconds(200);
        if (delay > TimeSpan.FromHours(1)) delay = TimeSpan.FromHours(1);
        recentTimer.Interval = delay;
        recentTimer.Start();
    }

    void OnRecentTimerTick()
    {
        recentTimer.Stop();
        if (loading || items.Concat(subRecent).Any(i => i.IsRenaming))
        {
            recentTimer.Interval = TimeSpan.FromSeconds(1);
            recentTimer.Start();
            return;
        }
        RefreshView();
        UpdateStatus();
    }

    readonly Dictionary<string, HashSet<string>> collapsedGroupsByPath = new(StringComparer.Ordinal);

    HashSet<string> CollapsedGroups(bool create = false)
    {
        var path = current?.Path;
        if (string.IsNullOrEmpty(path)) return null;
        if (collapsedGroupsByPath.TryGetValue(path, out var set)) return set;
        if (!create) return null;
        set = new HashSet<string>(StringComparer.Ordinal);
        collapsedGroupsByPath[path] = set;
        return set;
    }

    void GroupHeader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: FileItem { IsGroupHeader: true } hdr } || string.IsNullOrEmpty(hdr.GroupKey)) return;
        var set = CollapsedGroups(create: true);
        if (set == null) return;
        if (!set.Add(hdr.GroupKey)) set.Remove(hdr.GroupKey);
        if (set.Count == 0 && current?.Path != null) collapsedGroupsByPath.Remove(current.Path);
        RefreshView();
    }

    void CollapseAllGroups()
    {
        var set = CollapsedGroups(create: true);
        if (set == null) return;
        foreach (var f in view)
            if (f.IsGroupHeader && !string.IsNullOrEmpty(f.GroupKey)) set.Add(f.GroupKey);
        RefreshView();
    }

    void ExpandAllGroups()
    {
        if (current?.Path != null && collapsedGroupsByPath.Remove(current.Path))
            RefreshView();
    }

    IEnumerable<FileItem> Sorted(IEnumerable<FileItem> src, bool allowCollapse = true)
    {
        var now = DateTime.Now;
        var l = src.Concat(VisibleSubRecent(now)).ToList();
        l.Sort(new ItemComparer(S.SortBy, S.SortDesc));
        return Grouping.Apply(l, S.GroupBy, S.SortBy, S.SortDesc, CanShowRecentAdded(), now,
            collapsedGroups: allowCollapse ? CollapsedGroups() : null);
    }

    /// <summary>Re-applies filter and sort to the current folder, keeping the selection.</summary>
    void RefreshView()
    {
        if (Renaming) { refreshAfterRename = true; return; }
        refreshAfterRename = false;
        var rows = Sorted(items.Where(FilterItem));
        if (S.ViewMode == "tree") view.ReplaceAll(rows); // the tree has its own rows
        else if (UpdateRows(rows)) { if (ActiveList.SelectedItems.Count == 1) anchorIndex = ActiveList.SelectedIndex; }
        else Refill(ActiveList, () => view.ReplaceAll(rows));
        AfterViewChanged();
        ScheduleRecentExpiry();
    }

    /// <summary>Changes only the rows that differ; false when the list has to be filled again.</summary>
    bool UpdateRows(IEnumerable<FileItem> rows)
    {
        var headers = view.Where(f => f.IsGroupHeader).ToDictionary(f => f.GroupKey, StringComparer.Ordinal);
        var list = rows.ToList();
        for (int i = 0; i < list.Count; i++)
            if (list[i].IsGroupHeader && headers.TryGetValue(list[i].GroupKey, out var old))
            {
                if (!old.UpdateHeader(list[i])) return false;
                list[i] = old;
            }
        return view.TryUpdate(list);
    }

    bool refilling;

    /// <summary>Replaces a list's rows and selects the same items again, without acting on the empty selection in between.</summary>
    void Refill(ListBox list, Action fill)
    {
        var keep = list.SelectedItems.Cast<FileItem>().Select(f => f.FullPath).ToHashSet(StringComparer.Ordinal);
        bool nested = refilling;
        refilling = true;
        try
        {
            list.UnselectAll();
            fill();
            if (keep.Count > 0)
            {
                // by position: adding to SelectedItems searches the whole list each time
                list.Selection.BeginBatchUpdate();
                try
                {
                    int i = 0;
                    foreach (var f in (IEnumerable<FileItem>)list.ItemsSource)
                    {
                        if (!f.IsGroupHeader && keep.Contains(f.FullPath)) list.Selection.Select(i);
                        i++;
                    }
                }
                finally { list.Selection.EndBatchUpdate(); }
            }
        }
        finally { refilling = nested; }
        if (nested) return;
        if (list.SelectedItems.Count != keep.Count) List_SelectionChanged(list, null);
        else
        {
            if (keep.Count == 1) anchorIndex = list.SelectedIndex;
            PreviewFollowSelection();
        }
    }

    /// <summary>A name is being typed: refreshing the list now would end that, so refreshes wait until it's done.</summary>
    bool Renaming => items.Concat(subRecent).Concat(treeRows).Any(f => f.IsRenaming && ActiveList.ContainerFromItem(f) != null);
    bool reloadAfterRename, refreshAfterRename;

    /// <summary>Puts one new item into the visible list at its sorted position.</summary>
    void InsertSorted(FileItem f)
    {
        if (!FilterItem(f)) return;
        if (Grouping.Active(S.GroupBy) || CanShowRecentAdded()) { RefreshView(); return; }
        var cmp = new ItemComparer(S.SortBy, S.SortDesc);
        int lo = 0, hi = view.Count;
        while (lo < hi) { int mid = (lo + hi) / 2; if (cmp.Compare(view[mid], f) < 0) lo = mid + 1; else hi = mid; }
        view.Insert(lo, f);
    }

    bool FilterItem(FileItem f)
    {
        if (!S.ShowHidden && f.IsHidden && !f.IsRenaming) return false;
        if (!PassesFilters(f)) return false;
        if (searchText.Length > 0 && f.Name.IndexOf(searchText, StringComparison.CurrentCultureIgnoreCase) < 0) return false;
        return true;
    }

    void UpdateChrome()
    {
        var p = current.Path;
        Title = Display(p) + " — Orbit";
        BackBtn.IsEnabled = current.Back.Count > 0;
        FwdBtn.IsEnabled = current.Forward.Count > 0;
        UpBtn.IsEnabled = ParentOf(p) != null;
        UpdateStar();
        MarkActive();
        BuildDetailsHeader(); // the Trash shows Date deleted / Original location

        Crumbs.Clear();
        if (RecycleBin.Is(p)) Crumbs.Add(new Crumb { Name = Loc.T("Trash"), Path = p, IsLast = true });
        else if (IsSmart(p))
        {
            Crumbs.Add(new Crumb { Name = Loc.T("Smart Folders"), Path = null });
            Crumbs.Add(new Crumb { Name = SmartDisplayName(p), Path = p, IsLast = true });
        }
        else if (IsTag(p))
        {
            Crumbs.Add(new Crumb { Name = Loc.T("Tags"), Path = null });
            Crumbs.Add(new Crumb { Name = p[4..], Path = p, IsLast = true });
        }
        else if (Archives.IsArc(p)) { foreach (var c in ArchiveCrumbs(p)) Crumbs.Add(c); }
        else if (IsRemote(p))
        {
            var l = Sftp.Parse(p);
            var parts = new List<(string name, string path)> { ($"{l.User}@{l.Host}", Sftp.Make(l.User, l.Host, l.Port, "/")) };
            string acc = "";
            foreach (var seg in l.Path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                acc += "/" + seg;
                parts.Add((seg, Sftp.Make(l.User, l.Host, l.Port, acc)));
            }
            for (int i = 0; i < parts.Count; i++)
                Crumbs.Add(new Crumb { Name = parts[i].name, Path = parts[i].path, IsLast = i == parts.Count - 1 });
        }
        else foreach (var c in LocalCrumbs(p)) Crumbs.Add(c);
        Dispatcher.UIThread.Post(() => CrumbScroll.Offset = new Vector(double.MaxValue, 0), DispatcherPriority.Loaded);
    }

    /// <summary>Breadcrumbs for a local folder: inside Home they start at "Home", otherwise at "/".</summary>
    static IEnumerable<Crumb> LocalCrumbs(string p, bool lastIsLast = true)
    {
        var parts = new List<(string name, string path)>();
        string rest;
        if (Same(p, Home) || p.StartsWith(Home + "/", StringComparison.Ordinal))
        {
            parts.Add((Loc.T("Home"), Home));
            rest = p[Home.Length..];
        }
        else
        {
            parts.Add(("/", "/"));
            rest = p;
        }
        string acc = parts[0].path;
        foreach (var seg in rest.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            acc = acc == "/" ? "/" + seg : acc + "/" + seg;
            parts.Add((GvfsName(acc) ?? seg, acc));
        }
        for (int i = 0; i < parts.Count; i++)
            yield return new Crumb { Name = parts[i].name, Path = parts[i].path, IsLast = lastIsLast && i == parts.Count - 1 };
    }

    void UpdateStar()
    {
        bool marked = current != null && S.Bookmarks.Any(b => Same(b, current.Path));
        StarBtn.Content = marked ? "" : "";
        if (marked) StarBtn.Bind(ForegroundProperty, StarBtn.GetResourceObservable("AccentBrush"));
        else StarBtn.Bind(ForegroundProperty, StarBtn.GetResourceObservable("TextBrush"));
        StarBtn.IsEnabled = current != null && !IsTag(current.Path);
        ToolTip.SetTip(StarBtn, marked ? "Remove bookmark (Ctrl+D)" : Loc.T("Bookmark this folder (Ctrl+D)"));
    }

    void UpdateStatus()
    {
        int dirs = 0, files = 0;
        foreach (var f in items) { if (!FilterItem(f)) continue; if (f.IsDir) dirs++; else files++; }
        FolderCount.Text = dirs.ToString("N0");
        FileCount.Text = files.ToString("N0");
        UpdateSelText();

        string msg = null, glyph = "";
        if (loadError != null) { msg = loadError; glyph = ""; }
        else if (!loading && items.Count == 0)
            msg = RecycleBin.Is(current?.Path) ? Loc.T("The Trash is empty") : IsSmart(current?.Path) ? Loc.T("No files match this smart folder") : IsTag(current?.Path) ? "Nothing has this tag yet" : "This folder is empty";
        else if (!loading && dirs + files == 0 && !VisibleSubRecent(DateTime.Now).Any())
        {
            if (searchText.Length > 0 || FiltersActive)
            {
                if (searchText.Length > 0)
                {
                    msg = $"{Loc.T("No items match")} “{searchText}”";
                    if (CanSearchHere()) msg += " — " + Loc.T("press Enter to search the subfolders too");
                }
                else msg = Loc.T("Nothing here matches the filter — Filter › Clear filters");
                glyph = "";
            }
            else { msg = "All items here are hidden.\nPress Ctrl+H or the eye button to show them."; glyph = ""; }
        }
        EmptyText.Text = msg ?? "";
        EmptyGlyph.Text = glyph;
        EmptyPanel.IsVisible = msg != null;
    }

    void UpdateSelText()
    {
        UpdateCommandBar();
        UpdateInfoPanel();
        UpdatePickBar();
        var sel = ActiveList.SelectedItems;
        int n = sel?.Count ?? 0;
        long size = 0;
        var folders = new List<FileItem>();
        if (n > 0)
            foreach (FileItem f in sel)
            {
                if (f.IsDir)
                {
                    if (!f.IsGroupHeader && !f.InArchive && !f.IsRemote && !IsTag(f.FullPath) && !global::Orbit.Drives.IsOrbitRcloneMount(f.FullPath))
                        folders.Add(f);
                }
                else size += f.Size;
            }
        if (!S.SumFolderSizes) folders.Clear();
        SumFolders(folders);
        selLabel = n == 1 ? Loc.T("1 selected") : string.Format(Loc.T("{0} selected"), n.ToString("N0"));
        selFileBytes = size;
        SelText.IsVisible = n > 0;
        ShowSelText();
    }

    string selLabel = "", folderSumPaths = "", folderSumStamp;
    long selFileBytes;
    (long bytes, bool complete)? folderSum;
    bool folderSumBusy, folderSumSkipped;

    void ShowSelText()
    {
        // folder sizes are walked in the background; "…" marks the pending total
        bool pending = folderSumPaths.Length > 0 && folderSum == null && !folderSumSkipped;
        long total = selFileBytes + (folderSum?.bytes ?? 0);
        SelText.Text = selLabel + (total > 0 ? (folderSum is { complete: false } ? " · ≥ " : " · ") + Fmt.Size(total) : "") + (pending ? " · …" : "");
        SelCancelBtn.IsVisible = pending;
    }

    /// <summary>Adds up the selected folders. A refresh of the list lets a running count finish; the result stays until a newer one is there.</summary>
    void SumFolders(List<FileItem> folders)
    {
        var paths = string.Join("\n", folders.Select(f => f.FullPath));
        var stamp = string.Join(" ", folders.Select(f => f.Modified.Ticks));
        if (paths == folderSumPaths)
        {
            if (folderSumBusy || folderSumSkipped || stamp == folderSumStamp) return;
        }
        else
        {
            selCts?.Cancel();
            folderSumPaths = paths;
            folderSum = null;
            folderSumBusy = folderSumSkipped = false;
        }
        folderSumStamp = stamp;
        if (folders.Count == 0) return;
        folderSumBusy = true;
        var token = (selCts = new CancellationTokenSource()).Token;
        var list = folders.Select(f => f.FullPath).ToList();
        _ = Task.Run(() =>
        {
            long total = 0;
            bool complete = true;
            try
            {
                foreach (var p in list)
                {
                    if (token.IsCancellationRequested) return;
                    if (!Directory.Exists(p)) continue;
                    var scan = ScanFolder(p, token, 5000);
                    total += scan.bytes;
                    if (!scan.complete) { complete = false; break; }
                }
            }
            catch (OperationCanceledException) { return; }
            Dispatcher.UIThread.Post(() =>
            {
                if (token.IsCancellationRequested) return;
                folderSumBusy = false;
                folderSum = (total, complete);
                UpdateSelText(); // counts once more when the folders changed meanwhile
            });
        });
    }

    void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (refilling || !ReferenceEquals(sender, ActiveList)) return;
        var list = (ListBox)sender;
        if (list.SelectedItems != null)
        {
            var headers = list.SelectedItems.OfType<FileItem>().Where(f => f.IsGroupHeader).ToList();
            if (headers.Count > 0)
            {
                foreach (var h in headers) list.SelectedItems.Remove(h);
                return;
            }
        }
        if ((mods & KeyModifiers.Shift) == 0 && list.SelectedItems?.Count == 1)
            anchorIndex = list.SelectedIndex;
        UpdateSelText();
        PreviewFollowSelection();
        UpdateColumnPreview();
    }

    // =====================================================================
    // File system watcher (incremental, keeps selection & scroll)
    // =====================================================================
    FileSystemWatcher MakeWatcher(string path, int ver)
    {
        try
        {
            var w = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = false,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size |
                               NotifyFilters.LastWrite | NotifyFilters.Attributes
            };
            FileSystemEventHandler h = (_, e) => fsEvents.Enqueue((ver, e.FullPath, false));
            w.Created += h;
            w.Changed += h;
            w.Deleted += h;
            w.Renamed += (_, e) => { fsEvents.Enqueue((ver, e.OldFullPath, false)); fsEvents.Enqueue((ver, e.FullPath, false)); };
            w.Error += (_, _) => fsEvents.Enqueue((ver, null, true));
            w.EnableRaisingEvents = true;
            return w;
        }
        catch { return null; }
    }

    void StopWatcher()
    {
        var w = watcher;
        watcher = null;
        if (w == null) return;
        try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
    }

    long fsNotBefore;

    void FlushFsEvents()
    {
        if (current == null || loading || (fsEvents.IsEmpty && !reloadAfterRename && !refreshAfterRename) || Renaming || Environment.TickCount64 < fsNotBefore) return;
        // in a large folder updating takes its time: then less often, so the window stays usable while files pour in
        long began = Environment.TickCount64;
        int version = loadVersion; // another folder starts without a wait
        Dispatcher.UIThread.Post(() => { if (version == loadVersion) fsNotBefore = Environment.TickCount64 + Math.Min(1000, 4 * (Environment.TickCount64 - began)); }, DispatcherPriority.Background);
        if (reloadAfterRename) { LoadCurrent(keepSelection: true); return; }
        if (refreshAfterRename) { RefreshView(); UpdateStatus(); }
        var paths = new HashSet<string>(StringComparer.Ordinal);
        bool overflow = false;
        while (fsEvents.TryDequeue(out var ev))
        {
            if (ev.ver != loadVersion) continue;
            if (ev.overflow) overflow = true;
            else if (ev.path != null) paths.Add(ev.path);
        }
        if (overflow || paths.Count > 400)
        {
            if (!MayExist(current.Path)) GoToExistingParent();
            else { LoadCurrent(keepSelection: true); fsNotBefore = began + 1000; }
            return;
        }
        if (paths.Count == 0) return;

        bool needRefresh = false;
        bool useGroups = Grouping.Active(S.GroupBy);
        bool useRecent = CanShowRecentAdded();
        bool atOnce = useGroups || useRecent || paths.Count > 30; // many single steps take longer than one refresh
        var recentCutoff = useRecent ? Grouping.RecentAddedCutoff(DateTime.Now) : DateTime.MaxValue;

        foreach (var p in paths)
        {
            if (p.EndsWith(".orbit-part", StringComparison.Ordinal)) continue; // a copy in progress
            string dir;
            try { dir = IOPath.GetDirectoryName(p); } catch { continue; }
            if (!Same(dir, current.Path)) continue;

            FileSystemInfo info = null;
            try
            {
                if (Directory.Exists(p)) info = new DirectoryInfo(p);
                else if (File.Exists(p)) info = new FileInfo(p);
                else if (new FileInfo(p).LinkTarget != null) info = new FileInfo(p);
            }
            catch { }

            index.TryGetValue(p, out var existing);
            if (info == null)
            {
                seenAdded.Remove(p);
                if (existing != null && !existing.IsRenaming)
                {
                    items.Remove(existing);
                    index.Remove(p);
                    if (atOnce) needRefresh = true;
                    else view.Remove(existing);
                }
                continue;
            }

            FileItem fresh;
            try { fresh = FileItem.From(info); } catch { continue; }

            if (existing != null)
            {
                if (existing.IsRenaming) continue;
                bool wasVisible = view.Contains(existing);
                bool wasRecent = useRecent && Grouping.IsRecentAdded(existing, recentCutoff);
                ApplySeenAdded(fresh);
                existing.UpdateFrom(fresh);
                bool nowVisible = FilterItem(existing);
                bool nowRecent = useRecent && Grouping.IsRecentAdded(existing, recentCutoff);
                if (wasVisible != nowVisible)
                {
                    if (atOnce) needRefresh = true;
                    else if (wasVisible) view.Remove(existing);
                    else InsertSorted(existing);
                }
                else if (nowVisible && wasRecent != nowRecent)
                {
                    needRefresh = true;
                }
            }
            else
            {
                var arrival = DateTime.Now;
                seenAdded[fresh.FullPath] = arrival;
                if (arrival > fresh.Added) fresh.SetAdded(arrival);
                ApplyTags(fresh);
                if (cutPaths.Contains(fresh.FullPath)) fresh.IsCut = true;
                items.Add(fresh);
                index[fresh.FullPath] = fresh;
                if (FilterItem(fresh))
                {
                    if (atOnce) needRefresh = true;
                    else InsertSorted(fresh);
                }
            }
        }
        if (needRefresh) RefreshView();
        else { AfterViewChanged(); ScheduleRecentExpiry(); }
        UpdateStatus();
        RefreshGitStatusSoon();
    }

    void GoToExistingParent()
    {
        var p = current.Path;
        while (p != null && !MayExist(p)) p = ParentOf(p);
        Navigate(p ?? Home);
        Toast(Loc.T("The folder you were in was removed or renamed."));
    }

    // =====================================================================
    // Opening things
    // =====================================================================
    List<FileItem> Selected() => ActiveList.SelectedItems?.Cast<FileItem>().Where(f => !f.IsGroupHeader).ToList() ?? new List<FileItem>();

    /// <summary>Settings switch: hand the file-manager role (folders, portal dialogs, "Show in folder") to Orbit or give it back to Dolphin.</summary>
    internal (bool ok, string error) SetDefaultFileManager(bool on)
    {
        if (on)
        {
            var r = SystemIntegration.Enable();
            if (r.ok) FileManager1.Start(ShowUris);
            return r;
        }
        FileManager1.Stop();
        var d = SystemIntegration.Disable();
        try
        {
            if (File.Exists("/usr/bin/dolphin"))
            {
                var psi = new System.Diagnostics.ProcessStartInfo("/usr/bin/dolphin") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                psi.ArgumentList.Add("--daemon");
                System.Diagnostics.Process.Start(psi);
            }
        }
        catch { }
        return d;
    }

    async void OpenItems(List<FileItem> sel, bool newTab = false)
    {
        if (sel.Count == 0) return;
        if (!newTab && TryPickSelection(sel)) return;
        if (sel.Any(f => f.IsRecycled)) { Toast(RecycledHint); return; }
        if (sel.Count == 1 && sel[0].IsDir && !newTab)
        {
            Navigate(sel[0].FullPath);
            return;
        }
        var files = sel.Where(f => !f.IsDir).ToList();
        if (files.Count > 15 && !await Dialog.Ask(this, "Orbit", $"Open {files.Count} files at once?"))
            return;
        var dirs = sel.Where(f => f.IsDir).ToList();
        for (int i = 0; i < dirs.Count; i++) AddTab(dirs[i].FullPath, i == dirs.Count - 1 && files.Count == 0);
        foreach (var f in files)
        {
            if (f.InArchive) OpenArchivedFile(f);
            else if (!f.IsRemote && Archives.IsArchiveFile(f.FullPath)) Navigate(Archives.Make(f.FullPath, ""));
            else if (!f.IsRemote && Archives.IsIso(f.FullPath)) MountIso(f.FullPath);
            else if (!f.IsRemote && FolderLock.IsLockFile(f.FullPath)) OpenLock(f.FullPath, false);
            else if (f.IsRemote) OpenRemoteFile(f);
            else Try(() => Shell.Open(f.FullPath));
        }
    }

    // =====================================================================
    // Misc helpers
    // =====================================================================
    public void Toast(string msg)
    {
        ToastText.Text = msg;
        ToastBorder.IsVisible = true;
        toastTimer.Stop();
        toastTimer.Start();
    }

    void Try(Action a)
    {
        try { a(); }
        catch (Exception ex) { Toast(ex.Message); }
    }

    /// <summary>The list item (row / tile) under an event source, or null for empty space.</summary>
    static FileItem ItemFromSource(ItemsControl list, object src)
    {
        for (var v = src as Visual; v != null; v = v.GetVisualParent())
        {
            if (v is ListBoxItem lbi) return ReferenceEquals(lbi.FindAncestorOfType<ItemsControl>(), list) || list == null ? lbi.DataContext as FileItem : null;
            if (ReferenceEquals(v, list)) return null;
        }
        return null;
    }

    static ScrollViewer ScrollOf(Control c) => c?.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    static T FindAncestor<T>(object src) where T : class
    {
        for (var v = src as Visual; v != null; v = v.GetVisualParent())
            if (v is T t) return t;
        return null;
    }
}
