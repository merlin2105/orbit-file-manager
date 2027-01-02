using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Orbit;

/// <summary>"Where your space goes": a bubble map of what fills a folder or drive.</summary>
public sealed partial class SpaceWindow : OrbitWindow
{
    sealed class Node
    {
        public string Name, Path;
        public bool IsDir, IsOther;
        public long Size;
        public int Files;
        public bool Selected;
        public FileItem Item;
        public double Shade; // 0 … 1: its size next to the biggest bubble, as a colour
    }

    readonly MainWindow main;
    string root;
    CancellationTokenSource cts;
    List<Node> nodes = new();
    SpaceScan scan; // what was read so far
    int totalFiles;
    bool scanning, deleting;
    long driveTotal, driveUsed;

    const int MaxBubbles = 24;

    readonly Canvas bubbles = new() { ClipToBounds = true, Background = Brushes.Transparent };
    readonly TextBlock pathText, driveName, driveFree, scanText, statusText, selTitle, selSub;
    readonly Border driveUsedBar, driveSelectedBar;
    readonly Grid driveBar;
    readonly Button upBtn, showBtn, deleteBtn;

    public SpaceWindow(MainWindow owner, string path)
    {
        // Not an owned window: an owned window always sits on top of Orbit, which hid "Show in Orbit"'s result.
        // It gets its own taskbar button instead, opens centred over Orbit, and closes with it.
        main = owner;
        ShowInTaskbar = true;
        Title = Loc.T("Disk space");
        Width = 1100;
        Height = 760;
        MinWidth = 720;
        MinHeight = 520;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (owner.WindowState != WindowState.Minimized)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(owner.Position.X + (int)((owner.Bounds.Width - Width) / 2 * owner.RenderScaling), owner.Position.Y + (int)((owner.Bounds.Height - Height) / 2 * owner.RenderScaling));
        }
        EventHandler closeWithOrbit = (_, _) => Close();
        owner.Closed += closeWithOrbit;
        Closed += (_, _) => { owner.Closed -= closeWithOrbit; cts?.Cancel(); };
        root = path;

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        // title bar
        var title = new DockPanel { Height = 44, Margin = new Thickness(18, 0, 6, 0) };
        var close = Ui.Icon("", 11);
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        title.Children.Add(close);
        var max = Ui.Icon("", 10);
        max.Margin = new Thickness(0, 0, 2, 0);
        max.Click += (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        DockPanel.SetDock(max, Dock.Right);
        title.Children.Add(max);
        var tsp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        tsp.Children.Add(Ui.Glyph("", 15, "AccentBrush", new Thickness(0, 0, 10, 0)));
        tsp.Children.Add(new TextBlock { Text = Loc.T("Disk space"), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        title.Children.Add(tsp);
        DragArea(title);
        grid.Children.Add(title);

        // header
        var header = new Grid { Margin = new Thickness(32, 6, 32, 10), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetRow(header, 1);
        var hl = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        hl.Children.Add(new TextBlock { Text = Loc.T("Where your space goes"), FontSize = 26, FontWeight = FontWeight.SemiBold });
        hl.Children.Add(new TextBlock { Text = Loc.T("See what fills a drive or folder. Click a bubble to see what it is; double-click a folder to look inside."), FontSize = 14, Margin = new Thickness(0, 4, 0, 12), TextWrapping = TextWrapping.Wrap }.Brush(TextBlock.ForegroundProperty, "MutedBrush"));
        var pathRow = new StackPanel { Orientation = Orientation.Horizontal };
        upBtn = Ui.Icon("", 15, "Up one level");
        upBtn.Click += (_, _) => Up();
        pathRow.Children.Add(upBtn);
        pathText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 560 };
        pathRow.Children.Add(pathText);
        hl.Children.Add(pathRow);
        header.Children.Add(hl);
        var driveCard = new StackPanel();
        var driveTop = new DockPanel();
        driveFree = new TextBlock { VerticalAlignment = VerticalAlignment.Center }.Brush(TextBlock.ForegroundProperty, "MutedBrush");
        DockPanel.SetDock(driveFree, Dock.Right);
        driveTop.Children.Add(driveFree);
        driveTop.Children.Add(Ui.Glyph("", 15, null, new Thickness(0, 0, 10, 0)));
        driveName = new TextBlock { FontWeight = FontWeight.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        driveTop.Children.Add(driveName);
        driveCard.Children.Add(driveTop);
        driveBar = new Grid { Height = 8, Margin = new Thickness(0, 12, 0, 0) };
        driveBar.Children.Add(new Border { CornerRadius = new CornerRadius(4) }.Brush(Border.BackgroundProperty, "TrackBrush"));
        driveUsedBar = new Border { CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Opacity = 0.7 }.Brush(Border.BackgroundProperty, "MutedBrush");
        driveSelectedBar = new Border { CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left }.Brush(Border.BackgroundProperty, "AccentBrush");
        driveBar.Children.Add(driveUsedBar);
        driveBar.Children.Add(driveSelectedBar);
        driveCard.Children.Add(driveBar);
        var dc = new Border { Width = 420, Padding = new Thickness(18, 14), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top, Child = driveCard }
            .Brush(Border.BackgroundProperty, "PanelBg").Brush(Border.BorderBrushProperty, "LineBrush");
        Grid.SetColumn(dc, 1);
        header.Children.Add(dc);
        grid.Children.Add(header);

        // bubbles
        var mid = new Grid { Margin = new Thickness(1, 0) };
        Grid.SetRow(mid, 2);
        mid.Children.Add(BuildSky());
        scanText = new TextBlock { FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false }.Brush(TextBlock.ForegroundProperty, "MutedBrush");
        mid.Children.Add(scanText);
        grid.Children.Add(mid);
        bubbles.SizeChanged += (_, _) => Redraw();

        // footer
        var footer = new DockPanel { Margin = new Thickness(32, 10, 32, 24) };
        Grid.SetRow(footer, 3);
        statusText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 }.Brush(TextBlock.ForegroundProperty, "MutedBrush");
        var selPanel = new StackPanel { Orientation = Orientation.Horizontal };
        var selText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 26, 0) };
        selTitle = new TextBlock { Text = Loc.T("Nothing selected"), FontWeight = FontWeight.SemiBold, FontSize = 15, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis };
        selSub = new TextBlock { FontSize = 12.5 }.Brush(TextBlock.ForegroundProperty, "MutedBrush");
        selText.Children.Add(selTitle);
        selText.Children.Add(selSub);
        selPanel.Children.Add(selText);
        var showContent = new StackPanel { Orientation = Orientation.Horizontal };
        showContent.Children.Add(Ui.Glyph("", 14, null, new Thickness(0, 0, 10, 0)));
        showContent.Children.Add(new TextBlock { Text = Loc.T("Show in Orbit") });
        showBtn = Ui.Dlg(null, true);
        showBtn.Content = showContent;
        showBtn.Padding = new Thickness(22, 11);
        showBtn.FontSize = 14;
        showBtn.IsEnabled = false;
        showBtn.Click += (_, _) => ShowSelected();
        selPanel.Children.Add(showBtn);
        deleteBtn = Ui.Dlg(Loc.T("Delete"), false);
        deleteBtn.Margin = new Thickness(8, 0, 0, 0);
        deleteBtn.Padding = new Thickness(16, 11);
        deleteBtn.IsVisible = false;
        deleteBtn.Click += async (_, _) => await DeleteSelection();
        selPanel.Children.Add(deleteBtn);
        var selCard = new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(22, 10, 10, 10), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Right, Child = selPanel }
            .Brush(Border.BackgroundProperty, "PanelBg").Brush(Border.BorderBrushProperty, "LineBrush");
        DockPanel.SetDock(selCard, Dock.Right);
        footer.Children.Add(selCard);
        footer.Children.Add(BuildCollection());
        grid.Children.Add(footer);
        SetBody(WithResizeGrips(new Panel { Children = { grid, dragLayer } }));
        bubbles.PointerMoved += (_, e) => DragMove(e.GetPosition(dragLayer));
        bubbles.PointerReleased += (_, e) => { DragEnd(e.GetPosition(dragLayer)); e.Pointer.Capture(null); };
        bubbles.PointerCaptureLost += (_, _) => DragCancel();

        Opened += (_, _) => Scan();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { if (ghost != null) DragCancel(); else Close(); }
            else if (e.Key == Key.Back) Up();
        };
    }

    /// <summary>Edges to resize the window by (Orbit draws its own frame).</summary>
    Control WithResizeGrips(Control body)
    {
        var p = new Panel();
        p.Children.Add(body);
        void Grip(WindowEdge edge, double? w, double? h, HorizontalAlignment ha, VerticalAlignment va, StandardCursorType cursor)
        {
            var b = new Border { Background = Brushes.Transparent, HorizontalAlignment = ha, VerticalAlignment = va, Cursor = new Cursor(cursor) };
            if (w != null) b.Width = w.Value;
            if (h != null) b.Height = h.Value;
            b.PointerPressed += (_, e) => { if (WindowState == WindowState.Normal) { BeginResizeDrag(edge, e); e.Handled = true; } };
            p.Children.Add(b);
        }
        Grip(WindowEdge.East, 5, null, HorizontalAlignment.Right, VerticalAlignment.Stretch, StandardCursorType.RightSide);
        Grip(WindowEdge.West, 5, null, HorizontalAlignment.Left, VerticalAlignment.Stretch, StandardCursorType.LeftSide);
        Grip(WindowEdge.South, null, 5, HorizontalAlignment.Stretch, VerticalAlignment.Bottom, StandardCursorType.BottomSide);
        Grip(WindowEdge.SouthEast, 10, 10, HorizontalAlignment.Right, VerticalAlignment.Bottom, StandardCursorType.BottomRightCorner);
        Grip(WindowEdge.SouthWest, 10, 10, HorizontalAlignment.Left, VerticalAlignment.Bottom, StandardCursorType.BottomLeftCorner);
        return p;
    }

    void Up()
    {
        if (deleting) return;
        var parent = Directory.GetParent(root.Length > 1 ? root.TrimEnd('/') : root)?.FullName;
        if (parent == null) return;
        root = parent;
        Scan();
    }

    // =====================================================================
    // Scanning
    // =====================================================================
    async void Scan()
    {
        cts?.Cancel();
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        nodes = new List<Node>();
        totalFiles = 0;
        ResetZoom();
        scanning = true;
        statusText.Text = "";
        pathText.Text = root;
        upBtn.IsEnabled = root != "/";
        UpdateDrive();
        UpdateSelection();
        Redraw();
        scanText.IsVisible = true;
        scanText.Text = Loc.T("Scanning…");

        var progress = new Progress<int>(files =>
        {
            if (!ct.IsCancellationRequested && scanning)
                scanText.Text = $"{Loc.T("Scanning…")} {files:N0}";
        });
        var dir = root;
        var known = scan;
        List<Node> result;
        try
        {
            if (known?.Find(dir) == null) scan = null; // comes back when it's complete
            (result, known) = await Task.Run(() =>
            {
                known ??= new SpaceScan();
                if (known.Find(dir) == null)
                {
                    // going up keeps what was read below; a folder somewhere else starts anew
                    var excluded = ExcludedMounts(dir, RecycleBin.Mounts());
                    if (known.Top is { } top && (excluded.Contains(top) || !top.StartsWith(dir.TrimEnd('/') + "/", StringComparison.Ordinal))) known = new SpaceScan();
                    known.Read(dir, excluded, progress, ct);
                }
                if (known.Find(dir).Failed) throw new UnauthorizedAccessException(Loc.T("This folder can't be read."));
                return (ReadFolder(known, dir), known);
            }, ct);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            scanning = false;
            scanText.Text = ex.Message;
            return;
        }
        if (ct.IsCancellationRequested) return;
        scan = known;
        scanning = false;
        nodes = result;
        totalFiles = result.Sum(n => n.Files);
        scanText.IsVisible = nodes.Count == 0;
        scanText.Text = nodes.Count == 0 ? Loc.T("This folder is empty") : "";
        int unreadable = scan.Find(dir).Unreadable;
        statusText.Text = $"{Loc.T("Space used on the drive")} · {Fmt.Size(nodes.Sum(n => n.Size))} · {totalFiles:N0} {Loc.T("files")}"
            + (unreadable > 0 ? " · " + string.Format(Loc.T("{0} folders can't be read"), unreadable.ToString("N0")) : "");
        ToolTip.SetTip(statusText, unreadable > 0 ? Loc.T("You don't have permission for some folders, so what's in them is missing here.") : null);
        Redraw();
        UpdateSelection();
    }

    static HashSet<string> ExcludedMounts(string dir, List<(string Mount, string Device, string Fs)> mounts)
    {
        var origin = mounts.Where(m => dir == m.Mount ||
            dir.StartsWith(m.Mount.TrimEnd('/') + "/", StringComparison.Ordinal))
            .OrderByDescending(m => m.Mount.Length).FirstOrDefault();
        return mounts.Where(m => m.Mount != origin.Mount &&
            !(m.Fs == "btrfs" && origin.Fs == "btrfs" && m.Device == origin.Device))
            .Select(m => m.Mount).ToHashSet(StringComparer.Ordinal);
    }

    static List<Node> ReadFolder(SpaceScan scan, string dir)
    {
        var result = scan.Find(dir).Folders.Select(f => new Node { Name = System.IO.Path.GetFileName(f.Path), Path = f.Path, IsDir = true, Size = f.Size, Files = f.Files }).ToList();
        result.AddRange(scan.FilesIn(dir).Select(f => new Node { Name = f.Name, Path = f.Path, Size = f.Size, Files = 1 }));
        return result;
    }

    void UpdateDrive()
    {
        try
        {
            var mount = RecycleBin.MountOf(root);
            var d = new DriveInfo(mount);
            var drive = Drives.List().FirstOrDefault(x => x.Mount == mount);
            driveName.Text = drive != null ? $"{drive.Name} ({mount})" : mount;
            long used = d.TotalSize - d.TotalFreeSpace;
            driveFree.Text = string.Format(Loc.T("{0} of {1}"), Fmt.Size(used), Fmt.Size(d.TotalSize));
            driveTotal = d.TotalSize;
            driveUsed = used;
        }
        catch { driveName.Text = root; driveFree.Text = ""; driveTotal = 0; }
    }

    // =====================================================================
    // Bubble layout
    // =====================================================================
    List<Node> Visible()
    {
        var sorted = nodes.Where(n => n.Size > 0).OrderByDescending(n => n.Size).ToList();
        if (sorted.Count <= MaxBubbles) return sorted;
        var shown = sorted.Take(MaxBubbles - 1).ToList();
        var rest = sorted.Skip(MaxBubbles - 1).ToList();
        shown.Add(new Node { Name = Loc.T("Other items"), IsOther = true, Size = rest.Sum(r => r.Size), Files = rest.Sum(r => r.Files) });
        return shown;
    }

    void Redraw()
    {
        bubbles.Children.Clear();
        shown.Clear();
        zoomHint.IsVisible = overviewBtn.IsVisible = false;
        double W = bubbles.Bounds.Width, H = bubbles.Bounds.Height;
        var vis = Visible();
        if (vis.Count == 0 || W < 50 || H < 50) return;

        // place circles on a widened spiral, then scale to fit
        double aspect = Math.Clamp(W / H, 1, 3);
        // a gentler curve than √size keeps small items readable next to huge ones
        var radii = vis.Select(n => Math.Pow(n.Size, 0.4)).ToList();
        for (int i = 1; i < radii.Count; i++) radii[i] = Math.Max(radii[i], radii[0] * 0.035); // big enough to hit
        double pad = radii.Max() * 0.06;
        var pos = new List<(double x, double y, double r)>();
        foreach (var r in radii)
        {
            if (pos.Count == 0) { pos.Add((0, 0, r)); continue; }
            bool placed = false;
            for (double d = r * 0.5; !placed && d < 1e9; d += Math.Max(r * 0.15, radii[0] * 0.02))
            {
                for (double a = 0; a < Math.PI * 2; a += 0.22)
                {
                    double x = Math.Cos(a) * d * aspect, y = Math.Sin(a) * d;
                    if (pos.All(p => (p.x - x) * (p.x - x) + (p.y - y) * (p.y - y) >= (p.r + r + pad) * (p.r + r + pad)))
                    {
                        pos.Add((x, y, r));
                        placed = true;
                        break;
                    }
                }
            }
        }
        double minX = pos.Min(p => p.x - p.r), maxX = pos.Max(p => p.x + p.r);
        double minY = pos.Min(p => p.y - p.r), maxY = pos.Max(p => p.y + p.r);
        const double margin = 32; // room for the shadows
        double s = Math.Min((W - margin * 2) / (maxX - minX), (H - margin * 2) / (maxY - minY));
        double ox = (W - (maxX - minX) * s) / 2 - minX * s, oy = (H - (maxY - minY) * s) / 2 - minY * s;

        for (int i = 0; i < vis.Count; i++)
        {
            var n = vis[i];
            var (x, y, r) = pos[i];
            double R = Math.Max(10, r * s), cx = ox + x * s, cy = oy + y * s;
            n.Shade = Math.Pow(n.Size / (double)vis[0].Size, 0.3);
            var g = new Grid { Cursor = new Cursor(n.IsOther ? StandardCursorType.Arrow : StandardCursorType.Hand), Tag = n, RenderTransformOrigin = RelativePoint.TopLeft };
            ToolTip.SetTip(g, n.IsOther
                ? $"{n.Files:N0} {Loc.T("files")} · {Fmt.Size(n.Size)}"
                : $"{n.Name}\n{Fmt.Size(n.Size)}" + (n.IsDir ? $" · {n.Files:N0} {Loc.T("files")}\n{Loc.T("Double-click to look inside, drag down to collect")}" : ""));
            g.PointerPressed += Bubble_PointerPressed;
            if (!n.IsOther && IsCollected(n.Path)) g.Opacity = 0.25; // it's down in the collection
            bubbles.Children.Add(g);
            shown.Add(new Bubble { Node = n, X = cx, Y = cy, R = R, View = g });
            Draw(shown[^1], R * zoom);
        }
        maxZoom = Math.Clamp(110 / shown.Min(b => b.R), 4, 16);
        zoom = Math.Min(zoom, maxZoom);
        zoomTarget = Math.Min(zoomTarget, maxZoom);
        Place();
    }

    /// <summary>Draws a bubble for the size it has on screen: the more room, the more it tells.</summary>
    void Draw(Bubble b, double R)
    {
        var n = b.Node;
        b.DrawnR = R;
        b.View.Width = b.View.Height = R * 2;
        b.View.Children.Clear();
        var g = new Grid();
        b.View.Children.Add(g);
        var accent = Themes.ColorOf("AccentBrush");
        var muted = Themes.Brush("TextBrush");
        g.Children.Add(Ball(n.Shade, R * 2, n.Selected, n.IsOther));
        g.RenderTransformOrigin = RelativePoint.Center;
        g.Transitions = new() { new Avalonia.Animation.TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(140), Easing = new Avalonia.Animation.Easings.CubicEaseOut() } };
        if (!n.IsOther)
        {
            g.PointerEntered += (_, _) => g.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("scale(1.04)");
            g.PointerExited += (_, _) => g.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("scale(1)");
        }

        var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = R * 1.55 };
        double iconSize = Math.Min(56, R * 0.45);
        if (n.IsOther)
            content.Children.Add(new TextBlock { Text = "•••", FontSize = Math.Min(26, R * 0.3), Foreground = muted, HorizontalAlignment = HorizontalAlignment.Center });
        else
        {
            n.Item ??= FileItem.TryFromPath(n.Path);
            var img = new Image { Width = iconSize, Height = iconSize, HorizontalAlignment = HorizontalAlignment.Center };
            if (n.Item != null) img.Bind(Image.SourceProperty, new Avalonia.Data.Binding(nameof(FileItem.LargeIcon)) { Source = n.Item });
            content.Children.Add(img);
        }
        if (R > 44)
            content.Children.Add(new TextBlock
            {
                Text = n.Name, FontWeight = FontWeight.SemiBold, FontSize = Math.Clamp(R / 6.5, 11, 17), TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0)
            });
        if (R > 30)
            content.Children.Add(new TextBlock
            {
                Text = Fmt.Size(n.Size), FontSize = Math.Clamp(R / 8, 10.5, 15), Foreground = muted, Opacity = 0.8,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0)
            });
        g.Children.Add(content);

        if (n.Selected)
        {
            var badge = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(R + R * 0.7071 - 13, R - R * 0.7071 - 13, 0, 0),
                Child = new TextBlock { Text = "", Classes = { "icon" }, FontSize = 13, Foreground = new SolidColorBrush(accent), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            g.Children.Add(badge);
        }
    }

    // =====================================================================
    // Interaction
    // =====================================================================
    void Bubble_PointerPressed(object sender, PointerPressedEventArgs e)
    {
        if (deleting || ((Control)sender).Tag is not Node n || n.IsOther) return;
        var pt = e.GetCurrentPoint(this);
        if (pt.Properties.IsMiddleButtonPressed) return; // moves the view
        e.Handled = true;
        if (pt.Properties.IsRightButtonPressed)
        {
            var menu = new ContextMenu();
            void Add(string text, string glyph, Action a)
            {
                var mi = new OrbitMenuItem(text, null) { Icon = Ui.Glyph(glyph, 14) };
                mi.Click += (_, _) => a();
                menu.Items.Add(mi);
            }
            if (n.IsDir) Add(Loc.T("Look inside"), "", () => { root = n.Path; Scan(); });
            Add(Loc.T("Show in Orbit"), "", () => { main.Activate(); main.ShowInOrbit(n.Path); });
            if (!IsCollected(n.Path)) Add(Loc.T("Collect for deletion"), "\ue74d", () => Collect(n));
            menu.Open((Control)sender);
            return;
        }
        if (!pt.Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2)
        {
            if (n.IsDir && !scanning) { root = n.Path; Scan(); }
            return;
        }
        // a click selects when the button goes up again, otherwise the bubble is being dragged
        pressed = n;
        pressedAt = e.GetPosition(dragLayer);
        e.Pointer.Capture(bubbles); // (not the bubble itself: it's drawn anew when the window changes)
    }

    void Select(Node n)
    {
        // one highlighted bubble at a time
        bool was = n.Selected;
        foreach (var o in nodes) o.Selected = false;
        n.Selected = !was;
        Redraw();
        UpdateSelection();
    }

    void UpdateSelection()
    {
        var sel = nodes.Where(n => n.Selected).ToList();
        long size = sel.Sum(n => n.Size);
        long all = nodes.Sum(n => n.Size);
        if (sel.Count == 1)
        {
            selTitle.Text = sel[0].Name;
            selSub.Text = Fmt.Size(size) + (all > 0 ? $" · {size * 100.0 / all:0.#}% {Loc.T("of this folder")}" : "");
        }
        else
        {
            selTitle.Text = Loc.T("Click a bubble");
            selSub.Text = $"{nodes.Count:N0} {Loc.T("items")}" + (totalFiles > 0 ? $" · {totalFiles:N0} {Loc.T("files")}" : "");
        }
        showBtn.IsEnabled = sel.Count == 1 && !sel[0].IsOther && !deleting;
        deleteBtn.IsVisible = sel.Count == 1 && !sel[0].IsOther;
        deleteBtn.IsEnabled = !deleting;
        ShowCollection();

        double w = driveBar.Bounds.Width > 0 ? driveBar.Bounds.Width : 384;
        if (driveTotal > 0)
        {
            // the highlighted item's share of the drive, shown inside the used part of the bar
            driveUsedBar.Width = Math.Max(0, driveUsed * w / driveTotal);
            driveSelectedBar.Width = Math.Max(size > 0 ? 6 : 0, size * w / driveTotal);
        }
    }

    async Task DeleteSelection()
    {
        var selected = nodes.FirstOrDefault(n => n.Selected && !n.IsOther);
        if (selected == null || scanning || deleting) return;

        deleting = true;
        UpdateSelection();
        var ct = cts.Token;
        if (!await Dialog.Ask(this, Loc.T("Move to Trash"),
            string.Format(Loc.T("Move “{0}” to the Trash?"), selected.Name),
            Loc.T("Delete"), Loc.T("Cancel"), warning: true, yesIsDefault: false) || ct.IsCancellationRequested)
        {
            deleting = false;
            if (!ct.IsCancellationRequested) UpdateSelection();
            return;
        }

        FileOps.Delete(new[] { selected.Path }, true, this, () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (ct.IsCancellationRequested) return;
            AfterDeleting();
        }));
    }

    void ShowSelected()
    {
        var n = nodes.FirstOrDefault(x => x.Selected);
        if (n == null || n.IsOther) return;
        main.Activate();
        main.ShowInOrbit(n.Path);
    }
}
