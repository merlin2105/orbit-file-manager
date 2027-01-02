using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace Orbit;

/// <summary>
/// A wrap panel for equal-sized tiles that only creates containers for the rows on screen (plus one either side),
/// so folders with tens of thousands of items scroll smoothly. Containers that scroll away are reused.
/// A group header takes a whole row and is shorter than a tile.
/// </summary>
public sealed class VirtualizingWrapPanel : VirtualizingPanel
{
    public static readonly StyledProperty<double> ItemWidthProperty = AvaloniaProperty.Register<VirtualizingWrapPanel, double>(nameof(ItemWidth), 118);
    public static readonly StyledProperty<double> ItemHeightProperty = AvaloniaProperty.Register<VirtualizingWrapPanel, double>(nameof(ItemHeight), 126);

    public double ItemWidth { get => GetValue(ItemWidthProperty); set => SetValue(ItemWidthProperty, value); }
    public double ItemHeight { get => GetValue(ItemHeightProperty); set => SetValue(ItemHeightProperty, value); }

    const double HeaderHeight = 34;

    public int Columns { get; private set; } = 1;
    public int VisibleRows { get; private set; } = 4;

    readonly Dictionary<int, Control> realized = new();
    readonly Stack<Control> pool = new();
    readonly List<int> rowOf = new();
    readonly List<int> colOf = new();
    readonly List<double> rowY = new();
    readonly List<double> rowH = new();
    Rect viewport;
    double lastWidth;
    double totalHeight;
    bool anyHeader;

    static VirtualizingWrapPanel()
    {
        AffectsMeasure<VirtualizingWrapPanel>(ItemWidthProperty, ItemHeightProperty);
    }

    public VirtualizingWrapPanel()
    {
        EffectiveViewportChanged += (_, e) =>
        {
            var old = viewport;
            viewport = e.EffectiveViewport;
            if (Math.Abs(old.Y - viewport.Y) > 1 || Math.Abs(old.Height - viewport.Height) > 1 || Math.Abs(old.Width - viewport.Width) > 1)
                InvalidateMeasure();
        };
    }

    bool IsHeader(int i)
    {
        var items = Items;
        return i >= 0 && i < items.Count && items[i] is FileItem f && f.IsGroupHeader;
    }

    void BuildMap(int columns)
    {
        var items = Items;
        int count = items.Count;
        rowOf.Clear();
        colOf.Clear();
        anyHeader = false;
        int row = 0, col = 0;
        for (int i = 0; i < count; i++)
        {
            bool header = items[i] is FileItem f && f.IsGroupHeader;
            if (header) anyHeader = true;
            if (header && col != 0) { row++; col = 0; }
            rowOf.Add(row);
            colOf.Add(header ? 0 : col);
            if (header) { row++; col = 0; }
            else if (++col >= columns) { row++; col = 0; }
        }
        int rows = count == 0 ? 0 : row + (col > 0 ? 1 : 0);
        rowH.Clear();
        rowY.Clear();
        for (int r = 0; r < rows; r++) rowH.Add(ItemHeight);
        for (int i = 0; i < count; i++)
            if (items[i] is FileItem f && f.IsGroupHeader) rowH[rowOf[i]] = HeaderHeight;
        double y = 0;
        for (int r = 0; r < rows; r++) { rowY.Add(y); y += rowH[r]; }
        totalHeight = y;
    }

    (int first, int last) Range(int count)
    {
        if (count == 0 || rowOf.Count != count) return (0, -1);
        double top = Math.Max(0, viewport.Y);
        double bottom = top + (viewport.Height > 0 ? viewport.Height : 1000);
        int firstRow = 0, lastRow = Math.Max(0, rowY.Count - 1);
        for (int r = 0; r < rowY.Count; r++)
            if (rowY[r] + rowH[r] >= top - ItemHeight) { firstRow = r; break; }
        for (int r = firstRow; r < rowY.Count; r++)
            if (rowY[r] > bottom + ItemHeight) { lastRow = r; break; }
        int first = -1, last = -1;
        for (int i = 0; i < count; i++)
        {
            if (rowOf[i] < firstRow || rowOf[i] > lastRow) continue;
            if (first < 0) first = i;
            last = i;
        }
        return first < 0 ? (0, -1) : (first, last);
    }

    protected override Size MeasureOverride(Size available)
    {
        var items = Items;
        int count = items.Count;
        double width = double.IsInfinity(available.Width) ? Math.Max(viewport.Width, ItemWidth) : available.Width;
        lastWidth = width;
        Columns = Math.Max(1, (int)(width / ItemWidth));
        VisibleRows = Math.Max(1, (int)((viewport.Height > 0 ? viewport.Height : 600) / ItemHeight));
        BuildMap(Columns);

        var (first, last) = Range(count);
        foreach (var kv in realized.ToList())
            if (kv.Key < first || kv.Key > last || kv.Key >= count) { Recycle(kv.Value); realized.Remove(kv.Key); }
        for (int i = first; i <= last; i++)
        {
            if (!realized.TryGetValue(i, out var c)) realized[i] = c = Realize(i, items[i]);
            var rect = RectFor(i);
            c.Measure(new Size(rect.Width, rect.Height));
        }
        return new Size(width, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (i, c) in realized)
            if (i < rowOf.Count) c.Arrange(RectFor(i));
        return finalSize;
    }

    Rect RectFor(int i)
    {
        if (i < 0 || i >= rowOf.Count)
            return new Rect((i % Math.Max(1, Columns)) * ItemWidth, (i / Math.Max(1, Columns)) * ItemHeight, ItemWidth, ItemHeight);
        bool header = IsHeader(i);
        double w = header ? Math.Max(lastWidth, ItemWidth) : ItemWidth;
        double h = header ? HeaderHeight : ItemHeight;
        return new Rect(colOf[i] * ItemWidth, rowY[rowOf[i]], w, h);
    }

    Control Realize(int index, object item)
    {
        var gen = ItemContainerGenerator!;
        Control c;
        if (gen.NeedsContainer(item, index, out var recycleKey))
        {
            if (pool.Count > 0) { c = pool.Pop(); c.IsVisible = true; }
            else
            {
                c = gen.CreateContainer(item, index, recycleKey);
                AddInternalChild(c);
            }
            gen.PrepareItemContainer(c, item, index);
            gen.ItemContainerPrepared(c, item, index);
        }
        else
        {
            c = (Control)item;
            if (!Children.Contains(c)) AddInternalChild(c);
        }
        return c;
    }

    void Recycle(Control c)
    {
        if (c.IsKeyboardFocusWithin) (this.FindAncestorOfType<ListBox>())?.Focus();
        ItemContainerGenerator?.ClearItemContainer(c);
        c.IsVisible = false;
        pool.Push(c);
    }

    protected override void OnItemsChanged(IReadOnlyList<object> items, NotifyCollectionChangedEventArgs e)
    {
        foreach (var c in realized.Values) Recycle(c);
        realized.Clear();
        InvalidateMeasure();
    }

    protected override Control ScrollIntoView(int index)
    {
        var items = Items;
        if (index < 0 || index >= items.Count) return null;
        if (rowOf.Count != items.Count)
        {
            Columns = Math.Max(1, (int)(Math.Max(lastWidth, ItemWidth) / ItemWidth));
            BuildMap(Columns);
        }
        if (!realized.TryGetValue(index, out var c))
        {
            realized[index] = c = Realize(index, items[index]);
            var rect = RectFor(index);
            c.Measure(new Size(rect.Width, rect.Height));
            c.Arrange(rect);
        }
        this.BringIntoView(RectFor(index));
        return c;
    }

    protected override Control ContainerFromIndex(int index) => realized.TryGetValue(index, out var c) ? c : null;

    protected override int IndexFromContainer(Control container)
    {
        foreach (var (i, c) in realized) if (ReferenceEquals(c, container)) return i;
        return -1;
    }

    protected override IEnumerable<Control> GetRealizedContainers() => realized.Values;

    /// <summary>The next item left or right of this one; headers are skipped and the ends stay put.</summary>
    public int StepItem(int cur, int delta)
    {
        int next = StepOverHeaders(cur + delta, Math.Sign(delta), Items.Count);
        return next >= 0 && next < Items.Count ? next : cur;
    }

    /// <summary>The item some rows above (negative) or below, in the same column where possible. Header rows are no stops.</summary>
    public int StepRows(int cur, int rows)
    {
        if (cur < 0 || cur >= rowOf.Count || rowOf.Count != Items.Count || rows == 0) return cur;
        int from = rowOf[cur], last = rowY.Count - 1, dir = Math.Sign(rows), target = Math.Clamp(from + rows, 0, last);
        for (int r = target; r >= 0 && r <= last; r += dir)
            if (ItemInRow(r, colOf[cur]) is var i and >= 0) return i;
        for (int r = target - dir; r != from && r >= 0 && r <= last; r -= dir) // a header at the very top
            if (ItemInRow(r, colOf[cur]) is var i and >= 0) return i;
        return cur;
    }

    int ItemInRow(int row, int col)
    {
        int hit = -1;
        for (int i = 0; i < rowOf.Count && rowOf[i] <= row; i++)
        {
            if (rowOf[i] != row || IsHeader(i)) continue;
            hit = i;
            if (colOf[i] >= col) break;
        }
        return hit;
    }

    int StepOverHeaders(int index, int delta, int count)
    {
        while (index >= 0 && index < count && IsHeader(index)) index += delta;
        return index;
    }

    protected override IInputElement GetControl(NavigationDirection direction, IInputElement from, bool wrap)
    {
        int count = Items.Count;
        if (count == 0) return null;
        int cur = from is Control fc ? IndexFromContainer(fc) : -1;
        if (cur < 0) return ScrollIntoView(StepOverHeaders(0, 1, count));
        int next = cur;
        if (!anyHeader || rowOf.Count != count)
        {
            next = direction switch
            {
                NavigationDirection.Left or NavigationDirection.Previous => cur - 1,
                NavigationDirection.Right or NavigationDirection.Next => cur + 1,
                NavigationDirection.Up => cur - Columns,
                NavigationDirection.Down => cur + Columns,
                NavigationDirection.First => 0,
                NavigationDirection.Last => count - 1,
                _ => cur
            };
            int delta = next >= cur ? 1 : -1;
            next = StepOverHeaders(next, delta, count);
        }
        else if (direction is NavigationDirection.Left or NavigationDirection.Previous)
            next = StepOverHeaders(cur - 1, -1, count);
        else if (direction is NavigationDirection.Right or NavigationDirection.Next)
            next = StepOverHeaders(cur + 1, 1, count);
        else if (direction is NavigationDirection.First)
            next = StepOverHeaders(0, 1, count);
        else if (direction is NavigationDirection.Last)
            next = StepOverHeaders(count - 1, -1, count);
        else if (direction is NavigationDirection.Up or NavigationDirection.Down)
            next = StepRows(cur, direction == NavigationDirection.Up ? -1 : 1);
        if (next < 0 || next >= count) return null;
        return ScrollIntoView(next);
    }
}
