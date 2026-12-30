using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Orbit;

/// <summary>
/// Sidebar sections (Places, Bookmarks, Tags, Drives, Network, Recent and the user's own) can be dragged by their
/// header and dropped anywhere in the sidebar: the dragged section moves while hovering, the order is saved.
/// Folders inside a user's section can be dragged up and down the same way, and folders dragged from the file
/// list onto a section are pinned into it.
/// </summary>
public partial class MainWindow
{
    static readonly DataFormat<string> SectionFormat = DataFormat.CreateInProcessFormat<string>("orbit-sidebar-section");

    /// <summary>A folder being dragged inside a user-made section.</summary>
    sealed class CustomItemDrag
    {
        public string SectionId;
        public string Path;
    }
    static readonly DataFormat<CustomItemDrag> CustomItemFormat = DataFormat.CreateInProcessFormat<CustomItemDrag>("orbit-custom-section-item");

    PointerPressedEventArgs secPress;
    Point? secDragStart;
    PointerPressedEventArgs ciPress;
    Point? ciDragStart;
    static DateTime sideClickBlockedUntil;

    void WireSectionDrag()
    {
        SideSections.AddHandler(PointerPressedEvent, Section_PointerPressed, RoutingStrategies.Tunnel);
        SideSections.AddHandler(PointerMovedEvent, Section_PointerMoved, RoutingStrategies.Tunnel);
        SideSections.AddHandler(PointerReleasedEvent, (_, _) => { secDragStart = null; secPress = null; ciDragStart = null; ciPress = null; }, RoutingStrategies.Tunnel);
        // the whole sidebar answers (tunnel), so the pointer never falls through to "not allowed" between sections
        Sidebar.AddHandler(DragDrop.DragOverEvent, Section_DragOver, RoutingStrategies.Tunnel);
        Sidebar.AddHandler(DragDrop.DropEvent, Section_Drop, RoutingStrategies.Tunnel);
        SideSections.AddHandler(DragDrop.DragOverEvent, Section_DragOver);
        SideSections.AddHandler(DragDrop.DropEvent, Section_Drop);
    }

    /// <summary>A place (Home, Downloads… or a pinned folder) is reordered inside the Places section.</summary>
    internal const string PlacesDragId = "@places";

    /// <summary>Negotiates the drag effect with what the source allows, so the cursor shows "ok" instead of a stop sign.</summary>
    DragDropEffects SectionEffect(DragEventArgs e, DragDropEffects want)
    {
        RememberAllowed(e);
        var allowed = allowedEffects ?? (DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        if ((allowed & want) != 0) return want;
        if ((allowed & DragDropEffects.Move) != 0) return DragDropEffects.Move;
        if ((allowed & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
        return DragDropEffects.None;
    }

    static ToggleButton SectionHeaderOf(object src) =>
        (src as Visual)?.FindAncestorOfType<Button>(true) is ToggleButton t && t.Classes.Contains("section") ? t : null;

    void Section_PointerPressed(object sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) return;
        if (SectionHeaderOf(e.Source) != null)
        {
            secDragStart = e.GetPosition(this);
            secPress = e;
            return;
        }
        // a folder inside one of the user's sections, or a place in Places: drag it to reorder
        if (SideItemFrom(e.Source) is { Kind: "custom" or "place" or "pinned" })
        {
            ciDragStart = e.GetPosition(this);
            ciPress = e;
        }
    }

    async void Section_PointerMoved(object sender, PointerEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            secDragStart = null;
            ciDragStart = null;
            return;
        }
        var p = e.GetPosition(this);

        if (ciDragStart != null && ciPress != null)
        {
            if (Math.Abs(p.X - ciDragStart.Value.X) < 8 && Math.Abs(p.Y - ciDragStart.Value.Y) < 8) return;
            var press = ciPress;
            ciDragStart = null;
            ciPress = null;
            var item = SideItemFrom(press.Source);
            if (item == null) return;
            var sectionId = item.Kind is "place" or "pinned" ? PlacesDragId : SectionIdOfPath(item.Path);
            if (sectionId == null) return;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(CustomItemFormat, new CustomItemDrag { SectionId = sectionId, Path = item.Path }));
            try { await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move); }
            catch { }
            sideClickBlockedUntil = DateTime.UtcNow.AddMilliseconds(400);
            SaveCustomSectionOrder(sectionId);
            return;
        }

        if (secDragStart == null || secPress == null)
        {
            secDragStart = null;
            return;
        }
        if (Math.Abs(p.X - secDragStart.Value.X) < 8 && Math.Abs(p.Y - secDragStart.Value.Y) < 8) return;
        var headerPress = secPress;
        secDragStart = null;
        secPress = null;
        var section = SectionAt(headerPress.Source as Visual);
        var key = section == null ? null : SectionKeyOf(section);
        if (key == null) return;
        var headerData = new DataTransfer();
        headerData.Add(DataTransferItem.Create(SectionFormat, key));
        try { await DragDrop.DoDragDropAsync(headerPress, headerData, DragDropEffects.Move); }
        catch { }
        SaveSectionOrder();
    }

    void Section_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(CustomItemFormat))
        {
            if (e.DataTransfer.TryGetValue(CustomItemFormat) is CustomItemDrag drag)
            {
                e.Handled = true;
                e.DragEffects = SectionEffect(e, DragDropEffects.Move);
                MoveCustomItem(drag, e);
            }
            return;
        }
        if (!e.DataTransfer.Contains(SectionFormat))
        {
            // a folder hovered over one of the user's sections would be pinned into it
            if (CustomSectionDropTarget(e, out _, out _)) { e.DragEffects = SectionEffect(e, DragDropEffects.Link); e.Handled = true; }
            return;
        }
        if (e.DataTransfer.TryGetValue(SectionFormat) is not string key) return;
        e.Handled = true;
        e.DragEffects = SectionEffect(e, DragDropEffects.Move);
        var target = SectionAt(e.Source as Visual);
        var targetKey = target == null ? null : SectionKeyOf(target);
        if (targetKey == null) return;
        // drop above or below the hovered section depending on which half the pointer is in
        MoveSection(key, targetKey, after: e.GetPosition(target).Y > target.Bounds.Height / 2);
    }

    /// <summary>Moves the folder being dragged so that it sits before or after the hovered folder of the same section.</summary>
    void MoveCustomItem(CustomItemDrag drag, DragEventArgs e)
    {
        var btn = (e.Source as Visual)?.FindAncestorOfType<Button>(true);
        var target = btn?.Tag as SideItem;
        if (target == null) return;
        bool after = e.GetPosition(btn).Y > btn.Bounds.Height / 2;
        if (drag.SectionId == PlacesDragId)
        {
            if (target.Kind is "place" or "pinned" or "recycle") MovePlaceItem(drag.Path, target.Path, after);
            return;
        }
        if (target.Kind != "custom") return;
        MoveCustomItemTo(drag.SectionId, drag.Path, target.Path, after);
    }

    /// <summary>Puts folder <paramref name="path"/> directly before or after <paramref name="targetPath"/> in the section.</summary>
    internal void MoveCustomItemTo(string sectionId, string path, string targetPath, bool after)
    {
        if (!customSectionItems.TryGetValue("custom:" + sectionId, out var items)) return;
        int from = -1, to = -1;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Path == path) from = i;
            if (items[i].Path == targetPath) to = i;
        }
        if (from < 0 || to < 0 || from == to) return;
        var moving = items[from];
        items.RemoveAt(from);
        if (from < to) to--;
        if (after) to++;
        items.Insert(Math.Clamp(to, 0, items.Count), moving);
    }

    /// <summary>Stores the order the folders now have in the section.</summary>
    void SaveCustomSectionOrder(string sectionId)
    {
        var cs = S.CustomSections.FirstOrDefault(c => c.Id == sectionId);
        if (cs == null) return;
        if (!customSectionItems.TryGetValue("custom:" + sectionId, out var items)) return;
        var order = items.Select(i => i.Path).ToList();
        cs.Paths = order;
        SaveSoon();
    }

    /// <summary>Moves the section <paramref name="key"/> so that it sits directly before or after <paramref name="targetKey"/>.</summary>
    internal void MoveSection(string key, string targetKey, bool after)
    {
        var dragged = SectionByKey(key);
        var target = SectionByKey(targetKey);
        if (dragged == null || target == null || ReferenceEquals(dragged, target)) return;
        var kids = SideSections.Children;
        int from = kids.IndexOf(dragged);
        if (from < 0) return;
        kids.RemoveAt(from);
        int to = kids.IndexOf(target);
        if (to < 0) { kids.Insert(Math.Min(from, kids.Count), dragged); return; }
        if (after) to++;
        kids.Insert(Math.Clamp(to, 0, kids.Count), dragged);
    }

    void Section_Drop(object sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(CustomItemFormat))
        {
            e.Handled = true;
            if (e.DataTransfer.TryGetValue(CustomItemFormat) is CustomItemDrag drag)
            {
                if (drag.SectionId == PlacesDragId) SavePlacesOrder();
                else SaveCustomSectionOrder(drag.SectionId);
            }
            return;
        }
        if (!e.DataTransfer.Contains(SectionFormat))
        {
            if (CustomSectionDropTarget(e, out var cid, out var adds))
            {
                e.Handled = true;
                foreach (var f in adds) AddCustomPath(cid, f);
            }
            return;
        }
        e.Handled = true;
        SaveSectionOrder();
    }
}
