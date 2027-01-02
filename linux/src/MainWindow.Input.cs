using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using IOPath = System.IO.Path;

namespace Orbit;

/// <summary>A menu entry laid out like the Windows app: icon · label · shortcut · tick.</summary>
public sealed class OrbitMenuItem : MenuItem
{
    readonly TextBlock tick;
    protected override Type StyleKeyOverride => typeof(MenuItem);

    public OrbitMenuItem(string header, string gesture)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,20"), MinWidth = 180 };
        g.Children.Add(new TextBlock { Text = header, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 460 });
        if (!string.IsNullOrEmpty(gesture))
        {
            var t = new TextBlock { Text = gesture, Margin = new Thickness(24, 0, 0, 0), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("MutedBrush"));
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
        }
        tick = new TextBlock { Text = "", Classes = { "icon" }, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        tick.Bind(TextBlock.ForegroundProperty, tick.GetResourceObservable("AccentBrush"));
        Grid.SetColumn(tick, 2);
        g.Children.Add(tick);
        Header = g;
    }

    public bool IsTicked { get => tick.IsVisible; set => tick.IsVisible = value; }
    public object TipText { set => ToolTip.SetTip(this, value); }
}

public partial class MainWindow
{
    // =====================================================================
    // Event wiring (Avalonia has no Preview* events: tunnelling handlers do the same job)
    // =====================================================================
    void WireEvents()
    {
        WireChrome();
        AddHandler(KeyDownEvent, Window_PreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => mods = e.KeyModifiers, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, Window_PreviewPointerPressed, RoutingStrategies.Tunnel, true);
        AddHandler(PointerMovedEvent, (_, e) => mods = e.KeyModifiers, RoutingStrategies.Tunnel, true);
        AddHandler(TextInputEvent, Window_TextInput, RoutingStrategies.Tunnel);

        foreach (var list in AllLists)
        {
            list.AddHandler(PointerPressedEvent, List_PreviewPointerPressed, RoutingStrategies.Tunnel, true);
            list.AddHandler(PointerMovedEvent, List_PreviewPointerMoved, RoutingStrategies.Tunnel, true);
            list.AddHandler(PointerReleasedEvent, List_PreviewPointerReleased, RoutingStrategies.Tunnel, true);
            list.DoubleTapped += Item_DoubleTapped;
            list.ContextRequested += List_ContextRequested;
            list.SelectionChanged += List_SelectionChanged;
            list.AddHandler(KeyDownEvent, RenameBox_KeyDown, RoutingStrategies.Tunnel);
            list.AddHandler(LostFocusEvent, RenameBox_LostFocus, RoutingStrategies.Bubble);
            list.ContainerPrepared += (_, e) =>
                e.Container.Classes.Set("grouphead", e.Container.DataContext is FileItem gf && gf.IsGroupHeader);
            list.ContainerClearing += (_, e) =>
                e.Container.Classes.Remove("grouphead");
            list.ItemsSource = view;
        }
        GridList.AddHandler(KeyDownEvent, GridList_PreviewKeyDown, RoutingStrategies.Tunnel);
        GridList.AddHandler(PointerWheelChangedEvent, GridList_ZoomWheel, RoutingStrategies.Tunnel);
        ColumnsList.AddHandler(PointerWheelChangedEvent, GridList_ZoomWheel, RoutingStrategies.Tunnel);
        DetailsList.AddHandler(PointerWheelChangedEvent, GridList_ZoomWheel, RoutingStrategies.Tunnel);
        TreeList.AddHandler(PointerWheelChangedEvent, GridList_ZoomWheel, RoutingStrategies.Tunnel);
        ColumnsScroll.AddHandler(PointerWheelChangedEvent, ColumnsScroll_Wheel, RoutingStrategies.Tunnel);
        TreeList.AddHandler(KeyDownEvent, TreeList_PreviewKeyDown, RoutingStrategies.Tunnel);
        ColumnsList.AddHandler(KeyDownEvent, ColumnsList_PreviewKeyDown, RoutingStrategies.Tunnel);

        AddressArea.PointerPressed += AddressArea_MouseDown;
        AddressArea.ContextRequested += AddressArea_ContextRequested;
        AddressBox.KeyDown += AddressBox_KeyDown;
        AddressBox.LostFocus += (_, _) => EndEditAddress();
        SearchBox.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) SearchBox_TextChanged(); };
        SearchBox.KeyDown += SearchBox_KeyDown;
        SearchBox.LostFocus += (_, _) => { if (string.IsNullOrEmpty(SearchBox.Text)) SearchBox.IsVisible = false; };

        FindBox.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) FindBox_TextChanged(); };
        FindBox.AddHandler(KeyDownEvent, FindBox_PreviewKeyDown, RoutingStrategies.Tunnel);
        FindResults.DoubleTapped += FindResults_DoubleClick;
        SearchOverlay.PointerPressed += (_, e) => { if (ReferenceEquals(e.Source, SearchOverlay)) { CloseFind(); e.Handled = true; } };
        PreviewOverlay.PointerPressed += (_, e) => { if (ReferenceEquals(e.Source, PreviewOverlay)) { ClosePreview(); e.Handled = true; } };

        WireDragDrop();
        WireSplit();
        WireDropzone();
        WirePreview();
        WirePalette();
        WireMiniTerminal();
        Splitter.DragCompleted += (_, _) => { if (SidebarCol.ActualWidth >= 180) S.SidebarWidth = SidebarCol.ActualWidth; SaveSoon(); };
    }

    // =====================================================================
    // List mouse handling: click-to-clear, drag out, multi-select drag
    // =====================================================================
    void Item_DoubleTapped(object sender, TappedEventArgs e)
    {
        if (FindAncestor<TextBox>(e.Source) != null) return;
        var list = (ListBox)sender;
        if (ItemFromSource(list, e.Source) is not FileItem f || f.IsRenaming || f.IsGroupHeader) return;
        e.Handled = true;
        if (ReferenceEquals(list, TreeList) && f.IsDir && e.KeyModifiers == KeyModifiers.None) { ToggleTreeRow(f); return; }
        var sel = Selected();
        OpenItems(sel.Contains(f) ? sel : new List<FileItem> { f });
    }

    void List_PreviewPointerPressed(object sender, PointerPressedEventArgs e)
    {
        var list = (ListBox)sender;
        var pt = e.GetCurrentPoint(list);
        mods = e.KeyModifiers;
        dragStart = null;
        dragItem = null;
        pendingSingle = null;
        renameClickItem = null;
        if (FindAncestor<ScrollBar>(e.Source) != null || FindAncestor<TextBox>(e.Source) != null) return;

        var item = ItemFromSource(list, e.Source);
        if (item?.IsGroupHeader == true)
        {
            if (pt.Properties.IsRightButtonPressed) { CommitAnyRename(); e.Handled = true; }
            else if (pt.Properties.IsMiddleButtonPressed) e.Handled = true;
            return;
        }
        if (pt.Properties.IsMiddleButtonPressed)
        {
            if (item != null)
            {
                e.Handled = true;
                if (item.IsDir) { AddTab(item.FullPath, false); Toast($"Opened “{item.Name}” in a new tab"); }
                else Try(() => Shell.Open(item.FullPath));
            }
            return;
        }
        if (pt.Properties.IsRightButtonPressed)
        {
            // right-click selects what's under the pointer (the menu opens on release, via ContextRequested)
            CommitAnyRename();
            if (item == null) list.UnselectAll();
            else if (!list.SelectedItems.Contains(item)) list.SelectedItem = item;
            e.Handled = true;
            return;
        }
        if (!pt.Properties.IsLeftButtonPressed) return;
        if (item == null)
        {
            if (e.ClickCount == 1)
            {
                CommitAnyRename();
                if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) == 0) list.UnselectAll();
                list.Focus();
                BeginMarquee(list, e);
            }
            return;
        }
        // a second click on the name of the only selected item renames it (Windows Explorer style)
        if (e.ClickCount == 1 && e.KeyModifiers == KeyModifiers.None
            && list.SelectedItems.Count == 1 && list.SelectedItems.Contains(item)
            && !item.IsRenaming && !item.IsGroupHeader && !item.IsRecycled && IsNameText(e.Source, item))
            renameClickItem = item;
        dragStart = e.GetPosition(list);
        dragItem = item;
        dragPress = e;
        if (e.ClickCount == 1 && e.KeyModifiers == KeyModifiers.None && list.SelectedItems.Count > 1 && list.SelectedItems.Contains(item))
        {
            pendingSingle = item; // keep the multi-selection so it can be dragged; collapse on release
            e.Handled = true;
            list.Focus();
        }
    }

    void List_PreviewPointerMoved(object sender, PointerEventArgs e)
    {
        if (marqueeList != null) { UpdateMarquee(e); return; }
        var list = (ListBox)sender;
        if (dragStart == null || dragItem == null || !e.GetCurrentPoint(list).Properties.IsLeftButtonPressed) return;
        var pos = e.GetPosition(list);
        if (Math.Abs(pos.X - dragStart.Value.X) < 5 && Math.Abs(pos.Y - dragStart.Value.Y) < 5) return;
        renameClickItem = null;
        if (dragItem.IsRenaming || dragItem.IsGroupHeader) { dragStart = null; dragItem = null; return; }
        if (dragItem.IsRecycled) { dragStart = null; dragItem = null; return; }
        var press = dragPress;
        if (dragItem.InArchive)
        {
            var arcSel = list.SelectedItems.Contains(dragItem) ? Selected() : new List<FileItem> { dragItem };
            dragStart = null; dragItem = null; pendingSingle = null;
            StartArchiveDrag(list, arcSel, press);
            return;
        }
        if (dragItem.IsRemote)
        {
            dragStart = null;
            Toast(Loc.T("Server files can't be dragged out yet. Right-click › Download, or Copy and paste them."));
            return;
        }

        var paths = list.SelectedItems.Contains(dragItem)
            ? Selected().Select(f => f.FullPath).ToArray()
            : new[] { dragItem.FullPath };
        dragStart = null;
        dragItem = null;
        pendingSingle = null;
        StartFileDrag(list, paths, press);
    }

    void List_PreviewPointerReleased(object sender, PointerReleasedEventArgs e)
    {
        if (marqueeList != null) { EndMarquee(e); e.Handled = true; return; }
        if (pendingSingle != null)
        {
            var list = (ListBox)sender;
            list.SelectedItem = pendingSingle;
        }
        var renameItem = renameClickItem;
        renameClickItem = null;
        pendingSingle = null;
        dragStart = null;
        dragItem = null;
        if (renameItem != null && !renameItem.IsRenaming) BeginRename(renameItem);
    }

    /// <summary>True when the pointer went down on the item's name text (not its icon), so a second click can rename.</summary>
    static bool IsNameText(object source, FileItem item)
    {
        for (var v = source as Visual; v != null; v = v.GetVisualParent())
        {
            if (v is ListBoxItem) break;
            if (v is TextBox) return false;
            if (v is TextBlock tb && ReferenceEquals(tb.DataContext, item) && tb.Text == item.Name) return true;
        }
        return false;
    }

    void List_ContextRequested(object sender, ContextRequestedEventArgs e)
    {
        var list = (ListBox)sender;
        if (FindAncestor<TextBox>(e.Source) != null) return;
        e.Handled = true;
        CommitAnyRename();
        if (ItemFromSource(list, e.Source)?.IsGroupHeader == true)
        {
            var gmenu = new ContextMenu();
            gmenu.Items.Add(MI(Loc.T("Expand all groups"), "\ue70d", ExpandAllGroups, "", CollapsedGroups()?.Count > 0));
            gmenu.Items.Add(MI(Loc.T("Collapse all groups"), "\ue76c", CollapseAllGroups));
            gmenu.Open(list);
            return;
        }
        // keyboard (Menu key / Shift+F10): anchor to the focused item
        bool keyboard = !e.TryGetPosition(list, out _);
        Control anchor = keyboard ? (list.ContainerFromItem(list.SelectedItem ?? new object()) as Control ?? list) : null;
        ShowItemMenu(list, anchor);
    }

    void Window_PreviewPointerPressed(object sender, PointerPressedEventArgs e)
    {
        mods = e.KeyModifiers;
        var p = e.GetCurrentPoint(this).Properties;
        if (p.IsXButton1Pressed) { GoBack(); e.Handled = true; }
        else if (p.IsXButton2Pressed) { GoForward(); e.Handled = true; }
    }

    void GridList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Source is TextBox) return;
        if ((e.KeyModifiers & KeyModifiers.Alt) != 0) return;
        var list = GridList;
        int count = view.Count;
        if (count == 0) return;
        var panel = list.GetVisualDescendants().OfType<VirtualizingWrapPanel>().FirstOrDefault();
        if (panel == null) return;

        int cur = -1;
        if (FocusManager?.GetFocusedElement() is ListBoxItem lbi) cur = list.IndexFromContainer(lbi);
        if (cur < 0) cur = list.SelectedIndex;

        int next;
        switch (e.Key)
        {
            case Key.Left: next = panel.StepItem(cur, -1); break;
            case Key.Right: next = panel.StepItem(cur, 1); break;
            case Key.Up: next = panel.StepRows(cur, -1); break;
            case Key.Down: next = panel.StepRows(cur, 1); break;
            case Key.Home: next = panel.StepItem(-1, 1); break;
            case Key.End: next = panel.StepItem(count, -1); break;
            case Key.PageUp: next = panel.StepRows(cur, -panel.VisibleRows); break;
            case Key.PageDown: next = panel.StepRows(cur, panel.VisibleRows); break;
            default: return;
        }
        if (cur < 0) next = panel.StepItem(-1, 1); // nothing focused yet: start at the first item
        e.Handled = true;
        if (next < 0 || next >= count || view[next].IsGroupHeader) return; // every group is collapsed

        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        if (shift)
        {
            if (anchorIndex < 0 || anchorIndex >= count) anchorIndex = Math.Max(cur, 0);
            int a = Math.Min(anchorIndex, next), b = Math.Max(anchorIndex, next);
            list.Selection.BeginBatchUpdate();
            list.Selection.Clear();
            list.Selection.SelectRange(a, b);
            list.Selection.EndBatchUpdate();
        }
        else if (!ctrl)
        {
            list.SelectedIndex = next;
            anchorIndex = next;
        }
        FocusIndex(list, next);
    }

    static void FocusIndex(ListBox list, int i)
    {
        if (i < 0 || list.ItemCount <= i) return;
        list.ScrollIntoView(i);
        Dispatcher.UIThread.Post(() => (list.ContainerFromIndex(i) as ListBoxItem)?.Focus(), DispatcherPriority.Loaded);
    }

    void FocusList()
    {
        if (pickFocusName) { pickFocusName = false; FocusPickName(); return; }
        Dispatcher.UIThread.Post(() =>
        {
            if (AddressBox.IsKeyboardFocusWithin || SearchBox.IsKeyboardFocusWithin || FindBox.IsKeyboardFocusWithin) return;
            if (FocusManager?.GetFocusedElement() is TextBox) return;
            var l = ActiveList;
            var sel = l.SelectedItem;
            if (sel != null)
            {
                l.ScrollIntoView(sel);
                if (l.ContainerFromItem(sel) is ListBoxItem c) { c.Focus(); return; }
            }
            l.Focus();
        }, DispatcherPriority.Input);
    }

    // =====================================================================
    // Keyboard
    // =====================================================================
    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (PickSession.Active && e.Key == Key.Escape) { PickSession.Cancel(); e.Handled = true; return; }
        var key = e.Key;
        var m = e.KeyModifiers;
        mods = m;
        bool ctrl = (m & KeyModifiers.Control) != 0, shift = (m & KeyModifiers.Shift) != 0, alt = (m & KeyModifiers.Alt) != 0;
        var focused = FocusManager?.GetFocusedElement();
        bool inText = focused is TextBox;
        bool inList = !inText && (ActiveList.IsKeyboardFocusWithin || focused is null || ReferenceEquals(focused, this)
            || (ActiveList.SelectedItems?.Count ?? 0) > 0);

        // Find anything palette: while open, keys belong to it.
        if (findOpen)
        {
            if (key == Key.Escape) { CloseFind(); e.Handled = true; }
            return;
        }

        // Quick preview: Space / Esc close it; arrow keys keep working in the list behind it.
        if (previewOpen && (key == Key.Escape || (key == Key.Space && m == KeyModifiers.None && !inText)))
        {
            ClosePreview();
            e.Handled = true;
            return;
        }
        if (previewOpen && !inList && !inText && key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)
            FocusList();

        // Keys for the split pane when it has focus
        if (SplitList.IsKeyboardFocusWithin && !inText && HandleSplitKey(key, m))
        {
            e.Handled = true;
            return;
        }

        // Reassignable shortcuts (Settings › Shortcuts)
        if (RunShortcut(key, m, inText, inList))
        {
            e.Handled = true;
            return;
        }

        // Fixed keys
        bool handled = true;
        if (alt && key == Key.D) BeginEditAddress();
        else if (ctrl && shift && key == Key.F) OpenFind();
        else if (key == Key.F3) OpenSearch();
        else if (!inText)
        {
            if (key == Key.Back) GoBack();
            else if (key == Key.Enter && inList) OpenItems(Selected());
            else if (key == Key.Apps || (shift && key == Key.F10)) ShowItemMenu(ActiveList, focused as Control);
            else if (ctrl && key == Key.A && !inList) { ActiveList.SelectAll(); ActiveList.Focus(); }
            else if (ctrl && key == Key.A && inList) { ActiveList.SelectAll(); }
            else if (key == Key.Escape)
            {
                if (searchText.Length > 0) ClearSearch(true);
                else ActiveList.UnselectAll();
            }
            else handled = false;
        }
        else handled = false;

        if (handled) e.Handled = true;
    }

    // =====================================================================
    // Address bar & breadcrumbs
    // =====================================================================
    void AddressArea_MouseDown(object sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(AddressArea).Properties.IsLeftButtonPressed) return;
        if (FindAncestor<Button>(e.Source) != null || AddressBox.IsVisible) return;
        BeginEditAddress();
        e.Handled = true;
    }

    void BeginEditAddress()
    {
        if (current == null) return;
        AddressBox.Text = IsTag(current.Path) ? "" : current.Path;
        CrumbFrame.IsVisible = false;
        AddressBox.IsVisible = true;
        Dispatcher.UIThread.Post(() => { AddressBox.Focus(); AddressBox.SelectAll(); }, DispatcherPriority.Input);
    }

    void EndEditAddress()
    {
        AddressBox.IsVisible = false;
        CrumbFrame.IsVisible = true;
    }

    void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            var text = AddressBox.Text;
            EndEditAddress();
            GoToAddress(text);
            FocusList();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndEditAddress();
            FocusList();
            e.Handled = true;
        }
    }

    void GoToAddress(string text)
    {
        if (text != null && text != text.Trim() && text.StartsWith('/') && IOPath.Exists(text)) { Navigate(text); return; } // a name that really ends in a space
        var t = Environment.ExpandEnvironmentVariables((text ?? "").Trim().Trim('"'));
        if (t.Length == 0) return;
        if (t.StartsWith("$HOME", StringComparison.Ordinal)) t = Home + t[5..];
        if (Sftp.IsSftp(t) || t.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase)) { Navigate(t); return; }
        if (t.StartsWith(@"\\")) t = "smb://" + t[2..].Replace('\\', '/');
        if (NetMount.IsNetUri(t)) { Navigate(t); return; }
        if (t.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(t, UriKind.Absolute, out var fu)) t = fu.LocalPath;
        else if (t is "trash:" or "trash:/" or "trash:///") { Navigate(RecycleBin.Path); return; }
        else if (t.Contains("://"))
        {
            Try(() => Shell.Open(t));
            return;
        }
        if (t == "~") t = Home;
        else if (t.StartsWith("~/")) t = IOPath.Combine(Home, t[2..]);
        try
        {
            if (!IOPath.IsPathRooted(t) && current != null && !IsTag(current.Path) && !IsRemote(current.Path) && !Archives.IsArc(current.Path)) t = IOPath.Combine(current.Path, t);
        }
        catch { Toast($"“{text}” isn't a valid path"); return; }
        Navigate(t);
    }

    void Crumb_Click(object sender, RoutedEventArgs e)
    {
        if (((Control)sender).Tag is Crumb c && c.Path != null && !Same(c.Path, current?.Path))
        {
            var child = current?.Path;
            Navigate(c.Path, child != null && !IsTag(child) ? ChildToward(c.Path, child) : null);
        }
    }

    static string ChildToward(string ancestor, string descendant)
    {
        var a = ancestor.TrimEnd('/');
        if (!descendant.StartsWith(a + "/", StringComparison.Ordinal)) return null;
        var rest = descendant[(a.Length + 1)..];
        var first = rest.Split('/')[0];
        return first.Length == 0 ? null : (a.Length == 0 ? "/" : a + "/") + first;
    }

    void CrumbChevron_Click(object sender, RoutedEventArgs e)
    {
        if (((Control)sender).Tag is not Crumb c || c.Path == null || IsTag(c.Path)) return;
        var anchor = (Control)sender;
        if (IsRemote(c.Path)) { ShowRemoteSubfolders(anchor, c.Path); return; }
        if (Archives.IsArc(c.Path)) { ShowArchiveSubfolders(anchor, c.Path); return; }
        var menu = new ContextMenu { MaxHeight = 520 };
        List<string> dirs;
        try
        {
            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
            dirs = new DirectoryInfo(c.Path).EnumerateDirectories("*", opts)
                .Where(d => S.ShowHidden || !d.Name.StartsWith('.'))
                .Select(d => d.FullName)
                .ToList();
            dirs.Sort((a, b) => Natural.Compare(IOPath.GetFileName(a), IOPath.GetFileName(b)));
        }
        catch (Exception ex) { Toast(ex.Message); return; }
        if (dirs.Count == 0) menu.Items.Add(MI(Loc.T("No subfolders"), null, null, enabled: false));
        foreach (var d in dirs.Take(400))
        {
            var target = d;
            menu.Items.Add(MI(IOPath.GetFileName(d), "", () => Navigate(target)));
        }
        OpenMenu(menu, anchor, true);
    }

    // =====================================================================
    // Search / filter
    // =====================================================================
    void SearchBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SearchBox.IsVisible && searchText.Length == 0) { SearchBox.IsVisible = false; return; }
        OpenSearch();
    }

    void OpenSearch()
    {
        SearchBox.IsVisible = true;
        Dispatcher.UIThread.Post(() => { SearchBox.Focus(); SearchBox.SelectAll(); }, DispatcherPriority.Input);
    }

    void SearchBox_TextChanged()
    {
        if (suppressSearch) return;
        searchText = (SearchBox.Text ?? "").Trim();
        SearchClearBtn.IsVisible = !string.IsNullOrEmpty(SearchBox.Text);
        RefreshView();
        UpdateStatus();
        UpdateFilterChips();
    }

    void SearchClearBtn_Click(object sender, RoutedEventArgs e)
    {
        ClearSearch(true);
    }

    void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { ClearSearch(true); e.Handled = true; }
        else if (e.Key == Key.Enter || e.Key == Key.Down)
        {
            var l = ActiveList;
            if (l.ItemCount > 0) { l.SelectedIndex = 0; FocusIndex(l, 0); }
            // nothing in this folder matches: search its subfolders (Dolphin's "from here")
            else if (e.Key == Key.Enter && searchText.Length > 0 && CanSearchHere()) OpenFindHere(searchText);
            e.Handled = true;
        }
    }

    void ClearSearch(bool focusList)
    {
        ResetFilters();
        bool had = searchText.Length > 0;
        suppressSearch = true;
        SearchBox.Text = "";
        suppressSearch = false;
        searchText = "";
        SearchClearBtn.IsVisible = false;
        if (!SearchBox.IsKeyboardFocusWithin) SearchBox.IsVisible = false;
        if (had) { RefreshView(); UpdateStatus(); }
        UpdateFilterChips();
        if (focusList) { SearchBox.IsVisible = false; FocusList(); }
    }

    // =====================================================================
    // View / sort / hidden
    // =====================================================================
    void HiddenToggle_Click(object sender, RoutedEventArgs e)
    {
        S.ShowHidden = HiddenToggle.IsChecked == true;
        RefreshView();
        ReloadTreeChildren();
        UpdateStatus();
        SaveSoon();
    }

    void ToggleHidden()
    {
        HiddenToggle.IsChecked = !(HiddenToggle.IsChecked == true);
        HiddenToggle_Click(null, null);
        Toast(S.ShowHidden ? Loc.T("Showing hidden items") : Loc.T("Hiding hidden items"));
    }

    void Sort_Click(object sender, RoutedEventArgs e) => OpenMenu(SortMenu(), (Control)sender, true, top: true);

    ContextMenu SortMenu()
    {
        var menu = new ContextMenu();
        foreach (var (key, label) in new[] { ("name", Loc.T("Name")), ("date", Loc.T("Date modified")), ("size", Loc.T("Size")), ("type", Loc.T("Type")) })
        {
            var k = key;
            var mi = MI(label, null, () => { S.SortBy = k; ApplySort(); });
            mi.IsTicked = S.SortBy == k;
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var asc = MI("A-Z", "", () => { S.SortDesc = false; ApplySort(); });
        asc.IsTicked = !S.SortDesc;
        var desc = MI("Z-A", "", () => { S.SortDesc = true; ApplySort(); });
        desc.IsTicked = S.SortDesc;
        menu.Items.Add(asc);
        menu.Items.Add(desc);
        menu.Items.Add(new Separator());
        var foldersFirst = MI(Loc.T("Folders first"), null, () => SetFoldersFirst(!S.FoldersFirst));
        foldersFirst.IsTicked = S.FoldersFirst;
        menu.Items.Add(foldersFirst);
        var hiddenLast = MI(Loc.T("Hidden items last"), null, () => SetHiddenLast(!S.HiddenLast));
        hiddenLast.IsTicked = S.HiddenLast;
        menu.Items.Add(hiddenLast);
        var recentFirst = MI(Loc.T("Recently added first"), null, () => SetRecentAdded(!S.ShowRecentAdded, S.RecentAddedMinutes));
        recentFirst.IsTicked = S.ShowRecentAdded;
        menu.Items.Add(recentFirst);
        menu.Items.Add(new Separator());
        var group = new OrbitMenuItem(Loc.T("Group by"), null);
        foreach (var (id, label) in Grouping.Modes)
        {
            var key = id;
            var mi = MI(label, null, () => { S.GroupBy = key; ApplySort(); });
            mi.IsTicked = (S.GroupBy ?? "none") == key;
            group.Items.Add(mi);
        }
        menu.Items.Add(group);
        return menu;
    }

    void ApplySort()
    {
        RefreshView();
        ReloadTreeChildren();
        BuildDetailsHeader();
        SaveSoon();
    }

    // =====================================================================
    // Clipboard (works with Dolphin, Files, Thunar…: text/uri-list + the GNOME and KDE cut markers)
    // =====================================================================

    async void SetClipboardText(string text)
    {
        try { await Clipboard!.SetTextAsync(text); Toast(Loc.T("Path copied")); } catch { Toast(Loc.T("Couldn't access the clipboard")); }
    }

    async void CopyPaths(IEnumerable<string> paths)
    {
        var list = paths.Where(p => p != null && !IsTag(p)).ToList();
        if (list.Count == 0) return;
        try
        {
            await Clipboard!.SetTextAsync(string.Join("\n", list));
            Toast(list.Count == 1 ? Loc.T("Path copied") : $"{list.Count} paths copied");
        }
        catch { }
    }

    async Task<bool> PutFilesOnClipboard(IReadOnlyList<string> paths, bool cut)
    {
        try
        {
            // the formats Dolphin, Files, Thunar and other file managers read (and Orbit reads back)
            var item = new DataTransferItem();
            var uris = paths.Select(IconService.FileUri).ToList();
            item.Set(UriListFormat, Encoding.UTF8.GetBytes(string.Join("\r\n", uris) + "\r\n"));
            item.Set(GnomeFilesFormat, Encoding.UTF8.GetBytes((cut ? "cut\n" : "copy\n") + string.Join("\n", uris)));
            item.Set(KdeCutFormat, Encoding.UTF8.GetBytes(cut ? "1" : "0"));
            item.SetText(string.Join("\n", paths));
            var data = new DataTransfer();
            data.Add(item);
            await Clipboard!.SetDataAsync(data);
            clipboardHasFiles = true;
            UpdateCommandBar();
            return true;
        }
        catch (Exception ex) { AppSettings.LogError(ex); return false; }
    }

    async void CopyToClipboard(bool cut)
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        if (sel.Any(f => f.IsRecycled)) { Toast(RecycledHint); return; }
        if (sel.Any(f => f.InArchive)) { if (cut) Toast(ReadOnlyArchive); else CopyArchivedToClipboard(sel); return; }
        if (sel.Any(f => f.IsRemote))
        {
            if (cut) Toast(Loc.T("Cut isn't available for server files. Use Copy, then Delete."));
            else CopyRemoteToClipboard(sel);
            return;
        }
        if (!await PutFilesOnClipboard(sel.Select(f => f.FullPath).ToList(), cut)) { Toast(Loc.T("Couldn't access the clipboard")); return; }

        foreach (var p in cutPaths) if (index.TryGetValue(p, out var old)) old.IsCut = false;
        cutPaths.Clear();
        if (cut)
            foreach (var f in sel) { cutPaths.Add(f.FullPath); f.IsCut = true; }
        Toast($"{(cut ? Loc.T("Cut") : Loc.T("Copied"))} {(sel.Count == 1 ? $"“{sel[0].Name}”" : sel.Count + " items")}");
    }

    /// <summary>Files on the clipboard (from Orbit or another file manager) and whether they were cut.</summary>
    async Task<(string[] files, bool move)> ClipboardFiles()
    {
        try
        {
            var cb = Clipboard!;
            var formats = await cb.GetDataFormatsAsync();
            string[] files = null;
            bool move = false;
            if (formats.Contains(GnomeFilesFormat) && await cb.TryGetValueAsync(GnomeFilesFormat) is { } g)
            {
                var lines = AsText(g).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (lines.Length > 1) { move = lines[0] == "cut"; files = lines.Skip(1).Select(UriToPath).Where(p => p != null).ToArray(); }
            }
            if ((files == null || files.Length == 0) && formats.Contains(UriListFormat) && await cb.TryGetValueAsync(UriListFormat) is { } u)
                files = AsText(u).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                 .Where(l => !l.StartsWith('#')).Select(UriToPath).Where(p => p != null).ToArray();
            if ((files == null || files.Length == 0) && formats.Contains(DataFormat.File) && await cb.TryGetFilesAsync() is { } items)
                files = items.Select(i => i.TryGetLocalPath()).Where(p => p != null).ToArray();
            if (formats.Contains(KdeCutFormat) && await cb.TryGetValueAsync(KdeCutFormat) is { } k) move |= AsText(k).Trim() == "1";
            return (files ?? Array.Empty<string>(), move);
        }
        catch { return (Array.Empty<string>(), false); }
    }

    static string AsText(object o) => o switch { byte[] b => Encoding.UTF8.GetString(b), string s => s, _ => o?.ToString() ?? "" };

    static string UriToPath(string u)
    {
        u = u.Trim().TrimEnd('\0');
        if (u.StartsWith('/')) return u;
        return Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : null;
    }

    async Task<bool> CanPaste() => (await ClipboardFiles()).files.Length > 0;

    async void Paste(string targetDir)
    {
        if (targetDir == null || IsTag(targetDir)) return;
        if (Archives.IsArc(targetDir)) { Toast(ReadOnlyArchive); return; }
        var (files, move) = await ClipboardFiles();
        if (files.Length == 0) { Toast(Loc.T("Nothing to paste")); return; }
        if (IsRemote(targetDir)) { UploadTo(files, targetDir); return; }

        if (move)
        {
            if (files.All(f => Same(SafeParent(f), targetDir))) { ClearCut(); return; }
            FileOps.Move(files, targetDir, this, () => Dispatcher.UIThread.Post(async () =>
            {
                try { await Clipboard!.ClearAsync(); } catch { }
                clipboardHasFiles = false;
                UpdateCommandBar();
                ClearCut();
            }));
        }
        else
        {
            FileOps.Copy(files, targetDir, this, files.All(f => Same(SafeParent(f), targetDir)));
        }
    }

    void ClearCut()
    {
        foreach (var p in cutPaths) if (index.TryGetValue(p, out var f)) f.IsCut = false;
        cutPaths.Clear();
    }

    // =====================================================================
    // Create / rename / delete
    // =====================================================================
    void NewFolder() => CreateNew(true);
    void NewTextFile() => CreateNew(false);

    void CreateNew(bool folder, string baseName = null, string ext = ".txt")
    {
        if (current == null || IsTag(current.Path)) return;
        if (Archives.IsArc(current.Path)) { Toast(ReadOnlyArchive); return; }
        if (IsRemote(current.Path)) { CreateNewRemote(folder, baseName, ext); return; }
        CommitAnyRename();
        string name = folder ? UniqueName(current.Path, baseName ?? "New Folder", "") : UniqueName(current.Path, baseName ?? "New Text Document", ext);
        var p = IOPath.Combine(current.Path, name);
        try
        {
            if (folder) Directory.CreateDirectory(p);
            else using (File.Create(p)) { }
        }
        catch (Exception ex) { Toast(ex.Message); return; }

        var f = FileItem.TryFromPath(p);
        if (f == null) return;
        if (!index.ContainsKey(p)) { items.Add(f); index[p] = f; InsertSorted(f); }
        else f = index[p];
        ClearSearch(false);
        RebuildTree(); // the name is typed in its row, so the tree needs it right away
        ActiveList.SelectedItem = f;
        BeginRename(f);
        UpdateStatus();
    }

    void BeginRenameSelected()
    {
        var sel = Selected();
        if (sel.Count == 1) BeginRename(sel[0]);
        else if (sel.Count > 1) ShowBatchRename(sel);
    }

    /// <summary>Dolphin-style "Rename…" dialog for several items; only local items take part.</summary>
    internal void ShowBatchRename(List<FileItem> sel)
    {
        var usable = sel.Where(f => !f.IsGroupHeader && !f.InArchive && !f.IsRemote && !f.IsRecycled && !IsTag(f.FullPath)).ToList();
        if (usable.Count == 0) { Toast(Loc.T("Server files can't be batch renamed yet.")); return; }
        new BatchRenameDialog(this, usable).ShowDialog(this);
    }

    internal void RefreshAfterBatchRename(List<(string from, string to)> steps)
    {
        MovePathReferences(steps);
        LoadCurrent();
    }

    void BeginRename(FileItem f)
    {
        CommitAnyRename();
        var l = ActiveList;
        l.ScrollIntoView(f);
        f.EditName = f.Name;
        f.IsRenaming = true;
        // focus the name box once it's on screen, with the name (not the extension) selected
        void Focus(int tries)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!f.IsRenaming) return;
                var box = (l.ContainerFromItem(f) as Control)?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Classes.Contains("rename"));
                if (box == null || !box.IsEffectivelyVisible) { if (tries > 0) Focus(tries - 1); return; }
                box.Focus();
                int dot = f.IsDir ? -1 : (box.Text ?? "").LastIndexOf('.');
                box.SelectionStart = 0;
                box.SelectionEnd = dot > 0 ? dot : (box.Text ?? "").Length;
            }, DispatcherPriority.Loaded);
        }
        Focus(5);
    }

    void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Source is not TextBox tb || !tb.Classes.Contains("rename") || tb.DataContext is not FileItem f) return;
        if (e.Key == Key.Enter) { CommitRename(f); FocusList(); e.Handled = true; }
        else if (e.Key == Key.Escape) { f.IsRenaming = false; FocusList(); e.Handled = true; }
        else if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown) e.Handled = true; // never let keystrokes move the list while typing a name
    }

    void RenameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (e.Source is TextBox tb && tb.Classes.Contains("rename") && tb.DataContext is FileItem f && f.IsRenaming && IsActive)
            CommitRename(f);
    }

    void CommitAnyRename()
    {
        foreach (var f in items.Concat(subRecent).Where(i => i.IsRenaming).ToList()) CommitRename(f);
        foreach (var f in treeRows.Where(i => i.IsRenaming).ToList()) CommitRename(f);
    }

    void CommitRename(FileItem f)
    {
        if (!f.IsRenaming) return;
        f.IsRenaming = false;
        if (f.EditName == f.Name) return; // untouched, even when it starts or ends with a space
        var newName = (f.EditName ?? "").Trim();
        if (newName.Length == 0 || newName == f.Name) return;
        if (newName.Contains('/') || newName.Contains('\0') || newName is "." or "..")
        {
            Toast(Loc.T("A name can't contain “/” or be “.” or “..”"));
            return;
        }
        if (f.IsRecycled) { Toast(RecycledHint); return; }
        if (f.InArchive) { Toast(ReadOnlyArchive); return; }
        if (f.IsRemote) { CommitRemoteRename(f, newName); return; }
        var dir = SafeParent(f.FullPath);
        if (dir == null) return;
        var src = f.FullPath;
        var dest = IOPath.Combine(dir, newName);
        try
        {
            if (FileOps.NameTaken(src, dest))
            {
                Toast($"“{newName}” already exists here");
                return;
            }
            FileOps.Rename(src, dest);
        }
        catch (Exception ex)
        {
            Toast("Couldn't rename: " + ex.Message);
            return;
        }

        UndoStack.Push(Loc.T("Rename"), () => UndoStack.MoveBack(dest, src));
        index.Remove(src);
        f.Rebase(newName, dest);
        index[dest] = f;
        MovePathReferences(src, dest);
        if (view.Remove(f)) InsertSorted(f);
        ActiveList.SelectedItem = f;
        ActiveList.ScrollIntoView(f);
    }

    void MovePathReferences(string oldPath, string newPath) => MovePathReferences(new() { (oldPath, newPath) });

    /// <summary>Tags, bookmarks and recent locations follow items that were renamed, one step after the other.</summary>
    void MovePathReferences(List<(string from, string to)> steps)
    {
        bool changed = false;
        foreach (var (from, to) in steps) changed |= MoveReferences(from, to);
        if (changed) { RebuildBookmarks(); RebuildRecent(); SaveSoon(); }
    }

    static bool MoveReferences(string oldPath, string newPath)
    {
        string Map(string p) =>
            Same(p, oldPath) ? newPath :
            p.StartsWith(oldPath + "/", StringComparison.Ordinal) ? newPath + p[oldPath.Length..] : null;

        bool changed = false;
        foreach (var k in S.Tags.Keys.ToList())
        {
            var m = Map(k);
            if (m != null) { var v = S.Tags[k]; S.Tags.Remove(k); S.Tags[m] = v; changed = true; }
        }
        for (int i = 0; i < S.Bookmarks.Count; i++) { var m = Map(S.Bookmarks[i]); if (m != null) { S.Bookmarks[i] = m; changed = true; } }
        for (int i = 0; i < S.Recent.Count; i++) { var m = Map(S.Recent[i]); if (m != null) { S.Recent[i] = m; changed = true; } }
        return changed;
    }

    async void DeleteSelected(bool permanent)
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        if (sel.Any(f => f.IsRecycled)) { DeleteRecycled(sel); return; }
        if (sel.Any(f => f.InArchive)) { Toast(ReadOnlyArchive); return; }
        if (sel.Any(f => f.IsRemote)) { DeleteRemote(sel); return; }
        if (permanent)
        {
            var msg = sel.Count == 1 ? $"Permanently delete “{sel[0].Name}”?\n\nThis can't be undone." : $"Permanently delete {sel.Count} items?\n\nThis can't be undone.";
            if (!await Dialog.Ask(this, Loc.T("Delete permanently"), msg, Loc.T("Delete"), Loc.T("Cancel"), warning: true, yesIsDefault: false)) return;
        }
        // pre-select the neighbour so focus lands somewhere sensible after the item vanishes
        var l = ActiveList;
        int idx = view.IndexOf(sel[0]);
        FileOps.Delete(sel.Select(f => f.FullPath), !permanent, this, () => Dispatcher.UIThread.Post(() =>
        {
            if (l.SelectedItems.Count == 0 && l.ItemCount > 0)
            {
                int i = Math.Clamp(idx, 0, l.ItemCount - 1);
                l.SelectedIndex = i;
                FocusIndex(l, i);
            }
        }, DispatcherPriority.Background));
    }

    /// <summary>Orbit's own Properties window for the selection (or the current folder when nothing is selected).</summary>
    void ShowProperties()
    {
        var sel = Selected();
        if (sel.Count == 0)
        {
            if (current == null || IsTag(current.Path)) return;
            var here = IsRemote(current.Path)
                ? FileItem.Remote(current.Path, Display(current.Path), true, -1, default)
                : FileItem.TryFromPath(current.Path);
            if (here == null) return;
            sel = new List<FileItem> { here };
        }
        new PropertiesWindow(this, sel).Show(this);
    }

    void ShowPropertiesFor(string path)
    {
        var item = path == null || IsTag(path) || IsRemote(path) ? null : FileItem.TryFromPath(path);
        if (item != null) new PropertiesWindow(this, new List<FileItem> { item }).Show(this);
    }

    internal void ShowSystemProperties(string path)
    {
        if (path != null && !IsTag(path) && !IsRemote(path)) Try(() => Shell.Properties(path));
    }

    internal void AfterAttributesChanged() => LoadCurrent(keepSelection: true);

    // =====================================================================
    // Bookmarks & tags
    // =====================================================================
    void ToggleBookmark(string path)
    {
        path ??= current?.Path;
        if (path == null || IsTag(path)) return;
        int i = S.Bookmarks.FindIndex(b => Same(b, path));
        if (i >= 0) { S.Bookmarks.RemoveAt(i); Toast($"Removed “{Display(path)}” from bookmarks"); }
        else { S.Bookmarks.Add(path); Toast($"Bookmarked “{Display(path)}”"); }
        RebuildBookmarks();
        UpdateStar();
        SaveSoon();
    }

    void ApplyTags(FileItem f) => f.SetTags(S.Tags.TryGetValue(f.FullPath, out var l) ? l : null);

    void SetTag(List<FileItem> sel, string tag, bool on)
    {
        foreach (var f in sel)
        {
            var list = S.Tags.TryGetValue(f.FullPath, out var l) ? l.ToList() : new List<string>();
            if (on && !list.Contains(tag)) list.Add(tag);
            if (!on) list.Remove(tag);
            list = TagPalette.Names.Where(list.Contains).ToList();
            if (list.Count == 0) S.Tags.Remove(f.FullPath); else S.Tags[f.FullPath] = list;
            f.SetTags(list);
        }
        AfterTagChange();
    }

    void ClearTags(List<FileItem> sel)
    {
        foreach (var f in sel) { S.Tags.Remove(f.FullPath); f.SetTags(null); }
        AfterTagChange();
    }

    void RemoveTagEverywhere(string tag)
    {
        foreach (var k in S.Tags.Keys.ToList())
        {
            S.Tags[k].Remove(tag);
            if (S.Tags[k].Count == 0) S.Tags.Remove(k);
        }
        foreach (var f in items) ApplyTags(f);
        if (current != null && current.Path == "tag:" + tag) Navigate(Home);
        AfterTagChange();
    }

    void AfterTagChange()
    {
        RebuildTags();
        SaveSoon();
        if (IsTag(current?.Path)) LoadCurrent(keepSelection: true);
    }

    // =====================================================================
    // Context menu
    // =====================================================================
    OrbitMenuItem MI(string header, string glyph, Action act, string gesture = null, bool enabled = true)
    {
        var mi = new OrbitMenuItem(header, gesture) { IsEnabled = enabled };
        if (glyph != null)
            mi.Icon = new TextBlock
            {
                Text = glyph,
                Classes = { "icon" },
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        if (act != null) mi.Click += (_, e) => { e.Handled = true; Dispatcher.UIThread.Post(() => Try(act)); };
        return mi;
    }

    /// <summary>Opens a menu below <paramref name="anchor"/>, or at the pointer when <paramref name="below"/> isn't set.</summary>
    void OpenMenu(ContextMenu menu, Control anchor, bool? below, bool top = false)
    {
        anchor ??= ActiveList;
        menu.Placement = below == true ? (top ? PlacementMode.TopEdgeAlignedLeft : PlacementMode.BottomEdgeAlignedLeft) : PlacementMode.Pointer;
        menu.PlacementTarget = anchor;
        menu.Open(anchor);
    }

    async void ShowItemMenu(ListBox list, Control anchor)
    {
        if (current == null) return;
        var sel = Selected();
        var menu = new ContextMenu();
        bool tagView = IsTag(current.Path);
        if (RecycleBin.Is(current.Path)) { ShowRecycleMenu(list, anchor, sel); return; }
        if (Archives.IsArc(current.Path)) { ShowArchiveMenu(list, anchor, sel); return; }
        if (IsRemote(current.Path)) { ShowRemoteMenu(list, anchor, sel); return; }
        bool canPaste = await CanPaste();

        if (sel.Count == 0)
        {
            if (!tagView)
            {
                var nw = MI(Loc.T("New"), "", null);
                nw.Items.Add(MI(Loc.T("Folder"), "", NewFolder, "Ctrl+Shift+N"));
                nw.Items.Add(MI(Loc.T("Text document"), "", NewTextFile));
                menu.Items.Add(nw);
                menu.Items.Add(MI(Loc.T("Paste"), "", () => Paste(current.Path), "Ctrl+V", canPaste));
                menu.Items.Add(new Separator());
            }
            menu.Items.Add(MI(Loc.T("Refresh"), "", () => LoadCurrent(keepSelection: true), "F5"));
            var hid = MI(Loc.T("Show hidden items"), "", ToggleHidden, "Ctrl+H");
            hid.IsTicked = S.ShowHidden;
            menu.Items.Add(hid);
            menu.Items.Add(MI(Loc.T("Select all"), "", () => ActiveList.SelectAll(), "Ctrl+A"));
            if (!tagView)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(MI(Loc.T("Copy path"), "", () => SetClipboardText(current.Path), "Ctrl+Shift+C"));
                menu.Items.Add(await PasteAndGoItem(GoToLocation));
                menu.Items.Add(MI(Loc.T("Open in Terminal"), "", () => Shell.OpenTerminal(current.Path)));
                menu.Items.Add(MI(Loc.T("Open in File Manager"), "", () => Shell.OpenInFileManager(current.Path)));
                menu.Items.Add(new Separator());
                menu.Items.Add(MI(Loc.T("Properties"), "", () => ShowPropertiesFor(current.Path), "Alt+Enter"));
            }
        }
        else
        {
            var first = sel[0];
            bool allDirs = sel.All(f => f.IsDir);
            menu.Items.Add(MI(Loc.T("Open"), "", () => OpenItems(sel), "Enter"));
            if (allDirs) menu.Items.Add(MI(sel.Count == 1 ? Loc.T("Open in new tab") : "Open in new tabs", "", () => OpenItems(sel, true)));
            if (allDirs && sel.Count == 1) menu.Items.Add(MI(Loc.T("Open in split view"), "", () => OpenSplit(first.FullPath), "Ctrl+\\"));
            if (sel.Count == 1 && !first.IsDir) menu.Items.Add(MI(Loc.T("Open with…"), "", () => OpenWith(first.FullPath)));
            AddArchiveItemsToMenu(menu, sel);
            AddServiceMenuItems(menu, sel);
            if (tagView || first.RecentFrom != null) menu.Items.Add(MI(Loc.T("Show in folder"), "", () => Navigate(SafeParent(first.FullPath), first.FullPath)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MI(Loc.T("Cut"), "", () => CopyToClipboard(true), "Ctrl+X"));
            menu.Items.Add(MI(Loc.T("Copy"), "", () => CopyToClipboard(false), "Ctrl+C"));
            if (sel.Count == 1 && first.IsDir)
                menu.Items.Add(MI(Loc.T("Paste into folder"), "", () => Paste(first.FullPath), null, canPaste));
            menu.Items.Add(MI(Loc.T("Copy path"), "", () => CopyPaths(sel.Select(f => f.FullPath)), "Ctrl+Shift+C"));
            menu.Items.Add(new Separator());
            menu.Items.Add(MI(sel.Count > 1 ? Loc.T("Rename…") : Loc.T("Rename"), "", () => { if (sel.Count == 1) BeginRename(first); else ShowBatchRename(sel); }, "F2", true));
            menu.Items.Add(MI(Loc.T("Delete"), "", () => DeleteSelected(false), "Del"));
            menu.Items.Add(new Separator());

            var tags = MI(Loc.T("Tags"), "", null);
            foreach (var t in TagPalette.Names)
            {
                var tag = t;
                bool all = sel.All(f => f.Tags.Contains(tag));
                var mi = MI(tag, null, () => SetTag(sel, tag, !all));
                mi.Icon = new Avalonia.Controls.Shapes.Ellipse { Width = 10, Height = 10, Fill = TagPalette.Brush(tag) };
                mi.IsTicked = all;
                tags.Items.Add(mi);
            }
            tags.Items.Add(new Separator());
            tags.Items.Add(MI(Loc.T("Clear tags"), "", () => ClearTags(sel), null, sel.Any(f => f.Tags.Count > 0)));
            menu.Items.Add(tags);

            if (sel.Count > 0 && sel.All(f => f.IsDir && !f.IsRemote && !IsTag(f.FullPath) && !f.InArchive && !f.IsRecycled))
                menu.Items.Add(BuildAddToMenu(sel));
            menu.Items.Add(MI(Loc.T("Add to Dropzone"), "", () => AddToDropzone(sel.Select(f => f.FullPath))));
            menu.Items.Add(MI(Loc.T("Show in File Manager"), "", () => Shell.ShowInFileManager(first.FullPath)));
            if (sel.Count == 1 && first.IsDir)
                menu.Items.Add(MI(Loc.T("Open in Terminal"), "", () => Shell.OpenTerminal(first.FullPath)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MI(Loc.T("Properties"), "", ShowProperties, "Alt+Enter"));
        }
        OpenMenu(menu, anchor ?? list, anchor != null);
    }

    void OpenWith(string path)
    {
        if (path == null || IsRemote(path) || !File.Exists(path)) return;
        new OpenWithDialog(path).ShowDialog(this);
    }

    // =====================================================================
    // Dropzone
    // =====================================================================
    void LoadDropzone()
    {
        DropItems.Clear();
        S.Dropzone.RemoveAll(IsGone);
        foreach (var p in S.Dropzone)
        {
            var f = SafeDirExists(SafeParent(p)) ? FileItem.TryFromPath(p) : null;
            if (f != null) DropItems.Add(f);
        }
        UpdateDropzoneChrome();
    }

    /// <summary>Shows entries again whose drive has come back.</summary>
    void RefreshDropzone()
    {
        foreach (var p in S.Dropzone)
            if (!DropItems.Any(f => Same(f.FullPath, p)) && SafeDirExists(SafeParent(p)) && FileItem.TryFromPath(p) is { } f) DropItems.Add(f);
        UpdateDropzoneChrome();
    }

    /// <summary>Deleted or moved for good. When its folder is missing or empty as well, the drive may just not be connected.</summary>
    static bool IsGone(string p)
    {
        if (SafeParent(p) is { } at && global::Orbit.Drives.FolderExists(at) == null) return false; // its drive doesn't answer
        if (File.Exists(p) || Directory.Exists(p)) return false;
        try { return SafeParent(p) is { } dir && Directory.EnumerateFileSystemEntries(dir).Any(); } catch { return false; }
    }

    void UpdateDropzoneChrome()
    {
        DzEmpty.IsVisible = DropItems.Count == 0;
        DzClearBtn.IsVisible = DropItems.Count > 0;
    }

    void AddToDropzone(IEnumerable<string> paths)
    {
        int added = 0;
        foreach (var p in paths)
        {
            if (DropItems.Any(x => Same(x.FullPath, p))) continue;
            var f = FileItem.TryFromPath(p);
            if (f == null) continue;
            if (!S.Dropzone.Any(x => Same(x, f.FullPath))) S.Dropzone.Add(f.FullPath);
            DropItems.Add(f);
            added++;
        }
        if (added > 0) Toast(added == 1 ? Loc.T("Added to Dropzone") : $"Added {added} items to Dropzone");
        UpdateDropzoneChrome();
        SaveSoon();
    }

    void PruneDropzone()
    {
        foreach (var f in DropItems.ToList())
            if (!File.Exists(f.FullPath) && !Directory.Exists(f.FullPath)) DropItems.Remove(f);
        S.Dropzone.RemoveAll(IsGone);
        UpdateDropzoneChrome();
        SaveSoon();
    }

    void ShowDropzoneMenu(Control anchor, FileItem f)
    {
        if (!f.IsDzSelected) dzSel.Press(f, false, false);
        var sel = dzSel.Selected;
        var paths = sel.Select(x => x.FullPath).ToList();
        var movable = paths.Where(p => !Same(SafeParent(p), current?.Path)).ToList();
        var menu = new ContextMenu();
        menu.Items.Add(MI(Loc.T("Open"), "", () => { if (f.IsDir) Navigate(f.FullPath); else Shell.Open(f.FullPath); }));
        menu.Items.Add(MI(Loc.T("Show in folder"), "", () => Navigate(f.IsDir ? f.FullPath : SafeParent(f.FullPath), f.FullPath)));
        menu.Items.Add(MI(Loc.T("Copy here"), "", () => FileOps.Copy(paths, current.Path, this, paths.All(p => Same(SafeParent(p), current.Path))), null, !IsTag(current?.Path)));
        menu.Items.Add(MI(Loc.T("Move here"), "", () => FileOps.Move(movable, current.Path, this, () => Dispatcher.UIThread.Post(PruneDropzone)), null, !IsTag(current?.Path) && movable.Count > 0));
        menu.Items.Add(new Separator());
        menu.Items.Add(MI(Loc.T("Remove from Dropzone"), "", () => sel.ForEach(RemoveDz)));
        OpenMenu(menu, anchor, null);
    }

    void DzRemove_Click(object sender, RoutedEventArgs e)
    {
        if (((Control)sender).Tag is FileItem f) RemoveDz(f);
        e.Handled = true;
    }

    void RemoveDz(FileItem f)
    {
        DropItems.Remove(f);
        S.Dropzone.RemoveAll(p => Same(p, f.FullPath));
        UpdateDropzoneChrome();
        SaveSoon();
    }

    void DzClear_Click(object sender, RoutedEventArgs e)
    {
        DropItems.Clear();
        S.Dropzone.Clear();
        UpdateDropzoneChrome();
        SaveSoon();
    }

    static string SafeParent(string p) { try { return IOPath.GetDirectoryName(p); } catch { return null; } }
}
