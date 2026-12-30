using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace Orbit;

/// <summary>The thin horizontal pan bar under the Miller columns view (the normal scroll bars are hidden).</summary>
public partial class MainWindow
{
    double panGrabX, panGrabOffset;

    void WireColumnsPan()
    {
        ColumnsScroll.ScrollChanged += (_, _) => UpdateColumnsPan();
        ColumnsScroll.SizeChanged += (_, _) => UpdateColumnsPan();
        ColumnsPan.SizeChanged += (_, _) => UpdateColumnsPan();
        ColumnsPan.PointerPressed += ColumnsPan_Pressed;
        ColumnsPanThumb.PointerPressed += ColumnsPanThumb_Pressed;
        ColumnsPanThumb.PointerMoved += ColumnsPanThumb_Moved;
        ColumnsPanThumb.PointerReleased += (_, e) => { e.Pointer.Capture(null); e.Handled = true; };
    }

    void UpdateColumnsPan()
    {
        if (ColumnsPan == null || ColumnsScroll == null) return;
        double extent = ColumnsScroll.Extent.Width, viewport = ColumnsScroll.Viewport.Width, track = ColumnsPan.Bounds.Width;
        bool needed = S.ViewMode == "columns" && extent > viewport + 1;
        ColumnsPan.IsVisible = needed;
        if (!needed || track <= 20) return; // not laid out yet: SizeChanged calls us again once it is
        double thumb = Math.Max(36, track * viewport / extent);
        ColumnsPanThumb.Width = thumb;
        double max = Math.Max(0, extent - viewport);
        double frac = max > 0.5 ? ColumnsScroll.Offset.X / max : 0;
        ColumnsPanThumb.Margin = new Thickness(Math.Clamp(frac, 0, 1) * Math.Max(0, track - thumb), 0, 0, 0);
    }

    void ColumnsPan_Pressed(object sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(ColumnsPan).Properties.IsLeftButtonPressed) return;
        // jump there so the thumb centres on the click
        double track = ColumnsPan.Bounds.Width, thumb = ColumnsPanThumb.Bounds.Width;
        SetColumnsPanX(e.GetPosition(ColumnsPan).X - thumb / 2);
        e.Handled = true;
    }

    void ColumnsPanThumb_Pressed(object sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(ColumnsPanThumb).Properties.IsLeftButtonPressed) return;
        panGrabX = e.GetPosition(ColumnsPan).X;
        panGrabOffset = ColumnsScroll.Offset.X;
        e.Pointer.Capture(ColumnsPanThumb);
        e.Handled = true;
    }

    void ColumnsPanThumb_Moved(object sender, PointerEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer.Captured, ColumnsPanThumb)) return;
        double dx = e.GetPosition(ColumnsPan).X - panGrabX;
        double track = ColumnsPan.Bounds.Width, thumb = ColumnsPanThumb.Bounds.Width;
        double span = Math.Max(1, track - thumb);
        double max = Math.Max(0, ColumnsScroll.Extent.Width - ColumnsScroll.Viewport.Width);
        ColumnsScroll.Offset = new Vector(Math.Clamp(panGrabOffset + dx / span * max, 0, max), ColumnsScroll.Offset.Y);
        e.Handled = true;
    }

    void SetColumnsPanX(double x)
    {
        double track = ColumnsPan.Bounds.Width, thumb = ColumnsPanThumb.Bounds.Width;
        double span = Math.Max(1, track - thumb);
        double max = Math.Max(0, ColumnsScroll.Extent.Width - ColumnsScroll.Viewport.Width);
        ColumnsScroll.Offset = new Vector(Math.Clamp(x / span * max, 0, max), ColumnsScroll.Offset.Y);
    }
}
