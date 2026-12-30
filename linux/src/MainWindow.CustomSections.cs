using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;

namespace Orbit;

/// <summary>
/// Sidebar sections the user made: created in the settings (name, delete), filled by dragging folders onto them,
/// and moved around the sidebar like the built-in sections (their key is "custom:&lt;id&gt;" in SectionOrder).
/// </summary>
public partial class MainWindow
{
    readonly Dictionary<string, Control> customSectionRoots = new();
    readonly Dictionary<string, ObservableCollection<SideItem>> customSectionItems = new();

    static string CustomKey(CustomSection cs) => "custom:" + cs.Id;

    /// <summary>Builds one panel per custom section (header + its pinned folders) and adds it to the sidebar stack.</summary>
    void RebuildCustomSections()
    {
        foreach (var root in customSectionRoots.Values) SideSections.Children.Remove(root);
        customSectionRoots.Clear();
        customSectionItems.Clear();

        IDataTemplate template = this.FindResource("SideTemplate") as IDataTemplate;

        foreach (var cs in S.CustomSections)
        {
            var key = CustomKey(cs);
            var items = new ObservableCollection<SideItem>();
            foreach (var p in cs.Paths)
                items.Add(new SideItem { Name = Display(p), Glyph = "", Path = Norm(p), Kind = "custom", ToolTipText = p });

            var list = new ItemsControl { ItemsSource = items, ItemTemplate = template };
            var hint = new TextBlock { Text = Loc.T("Drop folders here"), FontSize = 12.5, Margin = new Thickness(10, 4, 0, 4), IsVisible = items.Count == 0 };
            hint.Brush(TextBlock.ForegroundProperty, "MutedBrush");
            items.CollectionChanged += (_, _) => hint.IsVisible = items.Count == 0;
            var toggle = new ToggleButton { Content = cs.Name, IsChecked = !S.HiddenSections.Contains(key), Tag = items.Count, IsVisible = true };
            toggle.Classes.Add("section");
            ToolTip.SetTip(toggle, Loc.T("Click to show or hide"));
            var shown = toggle;
            toggle.IsCheckedChanged += (_, _) => list.IsVisible = shown.IsChecked == true;
            list.IsVisible = toggle.IsChecked == true;

            var panel = new StackPanel();
            panel.Children.Add(toggle);
            panel.Children.Add(list);
            panel.Children.Add(hint);
            panel.IsVisible = !S.HiddenSections.Contains(key);

            customSectionRoots[key] = panel;
            customSectionItems[key] = items;
            SideSections.Children.Add(panel);
        }
    }

    internal void AddCustomSection()
    {
        var cs = new CustomSection { Id = Guid.NewGuid().ToString("N")[..8], Name = Loc.T("New section") };
        S.CustomSections.Add(cs);
        if (!S.SectionOrder.Contains(CustomKey(cs))) S.SectionOrder.Add(CustomKey(cs));
        RebuildCustomSections();
        ApplySectionOrder();
        SaveSoon();
    }

    internal void RemoveCustomSection(string id)
    {
        var cs = S.CustomSections.FirstOrDefault(c => c.Id == id);
        if (cs == null) return;
        S.CustomSections.Remove(cs);
        S.SectionOrder.Remove(CustomKey(cs));
        S.HiddenSections.Remove(CustomKey(cs));
        RebuildCustomSections();
        ApplySectionOrder();
        SaveSoon();
    }

    internal void RenameCustomSection(string id, string name)
    {
        var cs = S.CustomSections.FirstOrDefault(c => c.Id == id);
        if (cs == null) return;
        name = (name ?? "").Trim();
        if (name.Length == 0) name = Loc.T("Section");
        if (cs.Name == name) return;
        cs.Name = name;
        if (customSectionRoots.TryGetValue(CustomKey(cs), out var root) && root is StackPanel sp &&
            sp.Children.Count > 0 && sp.Children[0] is ToggleButton tb) tb.Content = name;
        SaveSoon();
    }

    void AddCustomPath(string id, string path)
    {
        var cs = S.CustomSections.FirstOrDefault(c => c.Id == id);
        if (cs == null) return;
        path = Norm(path);
        if (cs.Paths.Any(p => Same(p, path))) { Toast($"“{Display(path)}” {Loc.T("is already in this section")}"); return; }
        cs.Paths.Add(path);
        RebuildCustomSections();
        ApplySectionOrder();
        SaveSoon();
    }

    string SectionIdOfPath(string path)
    {
        foreach (var cs in S.CustomSections)
            if (cs.Paths.Any(p => Same(p, path))) return cs.Id;
        return null;
    }

    string CustomIdOfSection(Control section)
    {
        foreach (var kv in customSectionRoots)
            if (ReferenceEquals(kv.Value, section)) return kv.Key["custom:".Length..];
        return null;
    }

    void BuildCustomItemMenu(ContextMenu menu, SideItem s)
    {
        menu.Items.Add(MI(Loc.T("Open"), "", () => OpenSide(s, false)));
        menu.Items.Add(MI(Loc.T("Open in new tab"), "", () => OpenSide(s, true)));
        menu.Items.Add(MI(Loc.T("Copy path"), "", () => SetClipboardText(s.Path)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MI(Loc.T("Remove from section"), "", () => RemoveCustomItem(s.Path)));
    }

    void RemoveCustomItem(string path)
    {
        foreach (var cs in S.CustomSections)
            cs.Paths.RemoveAll(p => Same(p, path));
        RebuildCustomSections();
        ApplySectionOrder();
        SaveSoon();
    }

    /// <summary>Folders dropped onto a custom section are pinned into it.</summary>
    bool CustomSectionDropTarget(DragEventArgs e, out string id, out string[] folders)
    {
        id = null;
        folders = null;
        var section = e.Source is Avalonia.Visual v ? SectionAt(v) : null;
        if (section == null) return false;
        id = CustomIdOfSection(section);
        if (id == null) return false;
        if (!TryGetDropFiles(e.DataTransfer, out var files)) return false;
        folders = files.Where(f => { try { return System.IO.Directory.Exists(f); } catch { return false; } }).ToArray();
        return folders.Length > 0;
    }
}
