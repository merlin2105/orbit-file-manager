using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Orbit;

/// <summary>The collection below the bubbles: drag bubbles into it, from several folders if need be, and delete them together.</summary>
public sealed partial class SpaceWindow
{
    static readonly IBrush Red = new SolidColorBrush(Color.Parse("#E5484D"));

    readonly List<Node> collected = new(); // stays while the user looks into other folders
    readonly Canvas dragLayer = new() { IsHitTestVisible = false };
    readonly StackPanel collectedRow = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock collectedText = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock collectHint = new() { Text = Loc.T("Drag bubbles here to collect them for deletion"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Margin = new Thickness(12, 0) };
    readonly Rectangle zoneLine = new() { StrokeThickness = 1.5, StrokeDashArray = new() { 4, 3 }, RadiusX = 16, RadiusY = 16, IsHitTestVisible = false };
    Panel zone;
    Button binBtn;
    string collectNote;

    Control BuildCollection()
    {
        statusText.MaxWidth = double.PositiveInfinity;
        statusText.TextWrapping = TextWrapping.NoWrap;
        statusText.TextTrimming = TextTrimming.CharacterEllipsis;
        var top = new DockPanel { Margin = new Thickness(4, 0, 4, 6) };
        DockPanel.SetDock(collectedText, Dock.Right);
        collectedText.Margin = new Thickness(12, 0, 0, 0);
        top.Children.Add(collectedText);
        top.Children.Add(statusText);

        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = collectedRow, Margin = new Thickness(10, 0),
        };
        scroll.PointerWheelChanged += (_, e) => { scroll.Offset = new Vector(scroll.Offset.X - (e.Delta.Y + e.Delta.X) * 60, 0); e.Handled = true; };
        var back = new Border { CornerRadius = new CornerRadius(16), Opacity = 0.6 }.Brush(Border.BackgroundProperty, "PanelBg");
        collectHint.Brush(TextBlock.ForegroundProperty, "MutedBrush");
        zone = new Panel { Height = 78, Children = { back, zoneLine, collectHint, scroll } };

        binBtn = new Button { Classes = { "icon" }, Content = "\ue74d", FontSize = 22, Width = 48, Height = 48, Foreground = Red, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        ToolTip.SetTip(binBtn, Loc.T("Delete everything collected…"));
        Avalonia.Automation.AutomationProperties.SetName(binBtn, Loc.T("Delete everything collected…"));
        binBtn.Click += async (_, _) => await AskDeleteCollected();
        var row = new DockPanel();
        DockPanel.SetDock(binBtn, Dock.Right);
        row.Children.Add(binBtn);
        row.Children.Add(zone);
        return new StackPanel { Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center, Children = { top, row } };
    }

    // ---------- what's in it ----------
    static bool Inside(string path, string folder) => path == folder || path.StartsWith(folder.TrimEnd('/') + "/", StringComparison.Ordinal);

    bool IsCollected(string path) => collected.Exists(c => Inside(path, c.Path));

    /// <summary>Why this must not be deleted in one go, or null.</summary>
    static string NotAllowed(Node n)
    {
        if (Inside(Xdg.Home, n.Path)) return string.Format(Loc.T("“{0}” holds your home folder and can't be collected."), n.Name);
        // the sizes here leave other drives out, but deleting would go into them
        return n.IsDir && RecycleBin.Mounts().Any(m => Inside(m.Mount, n.Path)) ? string.Format(Loc.T("A drive is mounted in “{0}”, so it can't be collected."), n.Name) : null;
    }

    void Collect(Node n)
    {
        if (deleting || n.IsOther) return;
        collectNote = collected.Find(c => Inside(n.Path, c.Path)) is { } holder
            ? holder.Path == n.Path ? null : string.Format(Loc.T("“{0}” is already part of “{1}” in the collection."), n.Name, holder.Name)
            : NotAllowed(n);
        if (collectNote == null && !IsCollected(n.Path))
        {
            collected.RemoveAll(c => Inside(c.Path, n.Path)); // its contents come along anyway
            collected.Add(n);
            n.Selected = false;
        }
        Redraw();
        UpdateSelection();
    }

    void TakeOut(Node n)
    {
        if (deleting) return;
        collected.Remove(n);
        collectNote = null;
        Redraw();
        UpdateSelection();
    }

    void ShowCollection()
    {
        collectedRow.Children.Clear();
        foreach (var n in collected) collectedRow.Children.Add(SmallBubble(n));
        collectHint.IsVisible = collected.Count == 0 || collectNote != null;
        collectedRow.IsVisible = !collectHint.IsVisible;
        collectHint.Text = collectNote ?? Loc.T("Drag bubbles here to collect them for deletion");
        if (collectNote != null)
        {
            // a note takes the place of the bubbles for a moment
            var note = collectNote;
            DispatcherTimer.RunOnce(() => { if (collectNote == note) { collectNote = null; ShowCollection(); } }, TimeSpan.FromSeconds(4));
        }
        collectedText.Text = collected.Count == 0 ? "" : string.Format(Loc.T("Collected: {0} · {1}"), collected.Count.ToString("N0"), Fmt.Size(collected.Sum(c => c.Size)));
        binBtn.IsEnabled = collected.Count > 0 && !deleting;
        zone.Opacity = deleting ? 0.5 : 1;
        HighlightZone(false);
    }

    void HighlightZone(bool on)
    {
        zoneLine.Brush(Shape.StrokeProperty, on ? "AccentBrush" : "LineBrush");
        zoneLine.StrokeThickness = on ? 2.5 : 1.5;
    }

    Control SmallBubble(Node n)
    {
        var ball = new Panel { Width = 54, Height = 54, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
        ball.Children.Add(Ball(n.Shade, 54));
        var inside = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        inside.Children.Add(Picture(n, 22));
        inside.Children.Add(new TextBlock { Text = Fmt.Size(n.Size), FontSize = 9, HorizontalAlignment = HorizontalAlignment.Center });
        ball.Children.Add(inside);
        var remove = new Button
        {
            Width = 20, Height = 20, Padding = new Thickness(0), CornerRadius = new CornerRadius(10), Background = Red, Foreground = Brushes.White, BorderThickness = new Thickness(0),
            Content = new TextBlock { Text = "\ue711", Classes = { "icon" }, FontSize = 9, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(remove, Loc.T("Take out of the collection"));
        Avalonia.Automation.AutomationProperties.SetName(remove, Loc.T("Take out of the collection") + ": " + n.Name);
        remove.Click += (_, _) => TakeOut(n);
        var box = new Panel { Width = 62, Height = 60, Background = Brushes.Transparent, Children = { ball, remove }, Tag = n };
        ToolTip.SetTip(box, Details(n));
        ToolTip.SetPlacement(box, PlacementMode.Top);
        return box;
    }

    Control Details(Node n)
    {
        var rows = new StackPanel { Spacing = 3, MaxWidth = 420 };
        rows.Children.Add(new TextBlock { Text = n.Name, FontWeight = FontWeight.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        void Line(string text) => rows.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        Line($"{Loc.T("Size")}: {Fmt.Size(n.Size)}" + (driveTotal > 0 ? " · " + string.Format(Loc.T("{0}% of the drive"), (n.Size * 100.0 / driveTotal).ToString("0.#")) : ""));
        Line(n.IsDir ? $"{Loc.T("Folder")} · {n.Files:N0} {Loc.T("files")}" : Loc.T("File"));
        try { Line($"{Loc.T("Modified")}: {File.GetLastWriteTime(n.Path):g}"); } catch { }
        rows.Children.Add(new TextBlock { Text = n.Path, TextWrapping = TextWrapping.Wrap, FontSize = 12 }.Brush(TextBlock.ForegroundProperty, "MutedBrush"));
        return rows;
    }

    static Image Picture(Node n, double size)
    {
        n.Item ??= FileItem.TryFromPath(n.Path);
        var img = new Image { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
        if (n.Item != null) img.Bind(Image.SourceProperty, new Avalonia.Data.Binding(nameof(FileItem.LargeIcon)) { Source = n.Item });
        return img;
    }

    // ---------- dragging ----------
    Node pressed;
    Point pressedAt;
    Control ghost;

    bool OverZone(Point at) => zone.TranslatePoint(default, dragLayer) is { } corner && new Rect(corner, zone.Bounds.Size).Inflate(12).Contains(at);

    void DragMove(Point at)
    {
        if (pressed == null) return;
        if (ghost == null)
        {
            if (Math.Abs(at.X - pressedAt.X) < 6 && Math.Abs(at.Y - pressedAt.Y) < 6) return;
            if (IsCollected(pressed.Path)) { pressed = null; return; }
            var ball = new Panel { Width = 72, Height = 72, Opacity = 0.9 };
            ball.Children.Add(Ball(pressed.Shade, 72, selected: true));
            ball.Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                Children = { Picture(pressed, 28), new TextBlock { Text = Fmt.Size(pressed.Size), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center } },
            });
            ghost = ball;
            dragLayer.Children.Add(ghost);
            bubbles.Cursor = new Cursor(StandardCursorType.DragMove);
        }
        Canvas.SetLeft(ghost, at.X - 36);
        Canvas.SetTop(ghost, at.Y - 36);
        HighlightZone(OverZone(at));
    }

    void DragEnd(Point at)
    {
        var n = pressed;
        bool dragged = ghost != null;
        DragCancel();
        if (n == null || deleting) return;
        if (!dragged) Select(n);
        else if (OverZone(at)) Collect(n);
    }

    void DragCancel()
    {
        pressed = null;
        if (ghost == null) return;
        dragLayer.Children.Remove(ghost);
        ghost = null;
        bubbles.Cursor = null;
        HighlightZone(false);
    }

    // ---------- deleting ----------
    internal async Task AskDeleteCollected()
    {
        if (collected.Count == 0 || deleting || scanning) return;
        const int shown = 8;
        var names = string.Join("\n", collected.Take(shown).Select(c => $"• {c.Name} ({Fmt.Size(c.Size)})"));
        if (collected.Count > shown) names += "\n" + string.Format(Loc.T("… and {0} more"), collected.Count - shown);
        deleting = true; // nothing may change while the question is open
        UpdateSelection();
        var (choice, _) = await Dialog.Show(this, Loc.T("Delete collected items"),
            string.Format(Loc.T("Everything in the collection, {0} in total:"), Fmt.Size(collected.Sum(c => c.Size))) + "\n\n" + names + "\n\n"
            + Loc.T("Move it to the Trash for now, or delete it for good? Deleting for good can't be undone. In the Trash it keeps using space until you empty it."),
            new[] { Loc.T("Cancel"), Loc.T("Delete permanently"), Loc.T("Move to Trash") }, primary: 2, warning: true, cancel: 0, danger: 1);
        deleting = false;
        if (choice is 1 or 2 && IsVisible) DeleteCollected(permanently: choice == 1);
        else UpdateSelection();
    }

    void DeleteCollected(bool permanently)
    {
        // a drive may have been mounted in there since it was collected
        if (collected.Select(NotAllowed).FirstOrDefault(x => x != null) is { } no) { collectNote = no; UpdateSelection(); return; }
        deleting = true;
        UpdateSelection();
        statusText.Text = Loc.T("Deleting…");
        var ct = cts.Token;
        FileOps.Delete(collected.Select(c => c.Path).ToList(), !permanently, this, () => Dispatcher.UIThread.Post(() =>
        {
            if (!ct.IsCancellationRequested) AfterDeleting();
        }));
    }

    void AfterDeleting()
    {
        deleting = false;
        int before = collected.Count;
        collected.RemoveAll(c => !File.Exists(c.Path) && !Directory.Exists(c.Path));
        if (collected.Count > 0 && before > collected.Count) collectNote = string.Format(Loc.T("{0} could not be deleted and stayed in the collection."), string.Join(", ", collected.Take(3).Select(c => c.Name)));
        while (!Directory.Exists(root) && Directory.GetParent(root) is { } parent) root = parent.FullName; // looked into a folder that's gone now
        scan = null;
        Scan();
    }

    // ---------- tests ----------
    internal bool TestReady => !scanning && !deleting;
    internal string[] TestCollected => collected.Select(c => c.Path).ToArray();
    internal long TestSize => collected.Sum(c => c.Size);
    internal string TestNote => collectNote;
    internal string TestSelected => nodes.Find(n => n.Selected)?.Name;
    internal string TestRoot => root;
    internal void TestOpen(string path) { root = path; Scan(); }
    internal void TestTakeOut(string name) => TakeOut(collected.Find(c => c.Name == name));
    internal void TestDelete(bool permanently) => DeleteCollected(permanently);
    internal void TestTip() => ToolTip.SetIsOpen(collectedRow.Children[0], true);

    /// <summary>Drags a bubble the way the pointer does, by default into the collection.</summary>
    internal bool TestDrag(string name, bool drop = true, double distance = 100)
    {
        var bubble = bubbles.Children.FirstOrDefault(b => b.Tag is Node t && t.Name == name);
        if (bubble == null) return false;
        pressed = (Node)bubble.Tag;
        pressedAt = bubble.TranslatePoint(new Point(bubble.Width / 2, bubble.Height / 2), dragLayer).Value;
        DragMove(pressedAt + new Point(distance, 0));
        bool seen = ghost != null;
        var end = drop ? zone.TranslatePoint(new Point(40, 40), dragLayer).Value : pressedAt + new Point(distance, 0);
        DragMove(end);
        DragEnd(end);
        return seen && ghost == null;
    }
}
