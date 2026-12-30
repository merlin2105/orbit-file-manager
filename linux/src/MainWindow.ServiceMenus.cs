using System;
using System.Collections.Generic;
using System.Linq;

namespace Orbit;

public partial class MainWindow
{
    /// <summary>"Actions" submenu built from the installed KDE service menus (kio/servicemenus) for the selected local items.</summary>
    void AddServiceMenuItems(Avalonia.Controls.ContextMenu menu, List<FileItem> sel)
    {
        var paths = sel.Where(f => !f.IsGroupHeader && !f.InArchive && !f.IsRemote && !f.IsRecycled && !IsTag(f.FullPath))
                       .Select(f => f.FullPath).ToList();
        if (paths.Count == 0) return;
        var actions = ServiceMenus.For(paths);
        if (actions.Count == 0) return;
        var parent = MI(Loc.T("Actions"), "\ue713", null);
        foreach (var a in actions)
        {
            var act = a;
            parent.Items.Add(MI(act.Label, null, () =>
            {
                var err = ServiceMenus.Run(act, paths);
                if (err != null) Toast(err);
            }));
        }
        menu.Items.Add(parent);
    }
}
