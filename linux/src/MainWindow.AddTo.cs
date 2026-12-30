using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;

namespace Orbit;

/// <summary>
/// The item context menu's "Add to" submenu: Places, Bookmarks and every sidebar section the user made.
/// A ticked entry is already there — clicking it again takes the item(s) back out.
/// </summary>
public partial class MainWindow
{
    OrbitMenuItem BuildAddToMenu(List<FileItem> sel)
    {
        bool dirs = sel.Count > 0 && sel.All(f => f.IsDir && !f.IsRemote && !IsTag(f.FullPath) && !f.InArchive && !f.IsRecycled);
        var root = MI(Loc.T("Add to"), "", null);

        var places = MI(Loc.T("Places"), "", () => TogglePlacesFor(sel), null, dirs);
        places.IsTicked = dirs && sel.All(f => Places.Any(p => Same(p.Path, f.FullPath)));
        root.Items.Add(places);

        var books = MI(Loc.T("Bookmarks"), "", () => ToggleBookmarksFor(sel), null, dirs);
        books.IsTicked = dirs && sel.All(f => S.Bookmarks.Any(b => Same(b, f.FullPath)));
        root.Items.Add(books);

        if (S.CustomSections.Count > 0)
        {
            root.Items.Add(new Separator());
            foreach (var cs in S.CustomSections)
            {
                var section = cs;
                var mi = MI(section.Name, "", () => ToggleCustomSectionFor(section, sel), null, dirs);
                mi.IsTicked = dirs && sel.All(f => section.Paths.Any(p => Same(p, f.FullPath)));
                root.Items.Add(mi);
            }
        }

        if (dirs)
        {
            root.Items.Add(new Separator());
            root.Items.Add(MI(Loc.T("New section…"), "", () => AddToNewSection(sel)));
        }
        return root;
    }

    bool AllInPlaces(List<FileItem> sel) => sel.All(f => Places.Any(p => Same(p.Path, f.FullPath)));

    void TogglePlacesFor(List<FileItem> sel)
    {
        if (AllInPlaces(sel)) { foreach (var f in sel) UnpinPlace(f.FullPath); }
        else { foreach (var f in sel) PinPlace(f.FullPath); }
    }

    void ToggleBookmarksFor(List<FileItem> sel)
    {
        bool all = sel.All(f => S.Bookmarks.Any(b => Same(b, f.FullPath)));
        foreach (var f in sel)
        {
            bool has = S.Bookmarks.Any(b => Same(b, f.FullPath));
            if (all ? has : !has) ToggleBookmark(f.FullPath);
        }
    }

    void ToggleCustomSectionFor(CustomSection cs, List<FileItem> sel)
    {
        bool all = sel.All(f => cs.Paths.Any(p => Same(p, f.FullPath)));
        if (all)
        {
            foreach (var f in sel) cs.Paths.RemoveAll(p => Same(p, f.FullPath));
            RebuildCustomSections();
            ApplySectionOrder();
            SaveSoon();
        }
        else
        {
            foreach (var f in sel) AddCustomPath(cs.Id, f.FullPath);
        }
    }

    void AddToNewSection(List<FileItem> sel)
    {
        string name = sel.Count == 1 ? Display(sel[0].FullPath) : Loc.T("New section");
        while (S.CustomSections.Any(c => c.Name == name)) name += " *";
        var cs = new CustomSection { Id = System.Guid.NewGuid().ToString("N")[..8], Name = name };
        foreach (var f in sel)
        {
            var p = Norm(f.FullPath);
            if (!cs.Paths.Any(x => Same(x, p))) cs.Paths.Add(p);
        }
        S.CustomSections.Add(cs);
        if (!S.SectionOrder.Contains(CustomKey(cs))) S.SectionOrder.Add(CustomKey(cs));
        RebuildCustomSections();
        ApplySectionOrder();
        SaveSoon();
        Toast($"{Loc.T("Added")} “{name}”");
    }
}
