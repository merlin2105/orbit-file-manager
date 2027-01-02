using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Controls;

namespace Orbit;

/// <summary>Workspaces (saved tab sessions): save sets like "CAD", "AI Projects", or "Music" and switch in one click.</summary>
public partial class MainWindow
{
    public ObservableCollection<SideItem> WorkspaceItems { get; } = new();

    void RebuildWorkspaces()
    {
        WorkspaceItems.Clear();
        foreach (var w in S.Workspaces)
        {
            WorkspaceItems.Add(new SideItem
            {
                Name = w.Name,
                Path = "ws:" + w.Id,
                Glyph = "\ue8a7",
                Kind = "workspace",
                Detail = w.Tabs.Count == 1 ? "1" : w.Tabs.Count.ToString(),
                ToolTipText = DescribeWorkspace(w),
            });
        }
        if (NoWorkspaces != null) NoWorkspaces.IsVisible = WorkspaceItems.Count == 0;
    }

    static string DescribeWorkspace(WorkspaceEntry w)
    {
        var names = w.Tabs.Where(t => !string.IsNullOrEmpty(t)).Take(4).Select(Display).ToList();
        var s = string.Join(" · ", names);
        if (w.Tabs.Count > 4) s += $" (+{w.Tabs.Count - 4})";
        if (!string.IsNullOrEmpty(w.SplitPath)) s += $"  |  {Display(w.SplitPath)}";
        return s.Length == 0 ? Loc.T("Empty workspace") : s;
    }

    WorkspaceEntry FindWorkspace(string pathOrId)
    {
        if (string.IsNullOrEmpty(pathOrId)) return null;
        var id = pathOrId.StartsWith("ws:", StringComparison.Ordinal) ? pathOrId[3..] : pathOrId;
        return S.Workspaces.FirstOrDefault(w => string.Equals(w.Id, id, StringComparison.Ordinal));
    }

    void AddWorkspace_Click(object sender, Avalonia.Interactivity.RoutedEventArgs e) => SaveCurrentWorkspaceDialog();

    internal async void SaveCurrentWorkspaceDialog()
    {
        var defName = current != null ? Display(current.Path) : Loc.T("Workspace");
        var name = await Dialog.Prompt(this, Loc.T("Save workspace"), Loc.T("Save the open tabs as a named workspace you can switch back to anytime."), Loc.T("Name"), password: false, initial: defName);
        if (string.IsNullOrWhiteSpace(name)) return;
        var tabs = Tabs.Select(t => t.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (tabs.Count == 0) tabs.Add(Home);
        var w = new WorkspaceEntry
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = name.Trim(),
            Tabs = tabs,
            ActiveIndex = Math.Clamp(Tabs.IndexOf(current), 0, tabs.Count - 1),
            SplitPath = SplitHost.IsVisible ? (splitPath ?? "") : "",
        };
        S.Workspaces.Add(w);
        SaveSoon();
        RebuildWorkspaces();
        Toast(string.Format(Loc.T("Saved workspace “{0}”"), w.Name));
    }

    internal void OpenWorkspace(WorkspaceEntry w)
    {
        if (w == null || w.Tabs.Count == 0) return;
        var valid = w.Tabs.Where(LocationExists).ToList();
        if (valid.Count == 0)
        {
            Toast(Loc.T("None of this workspace's folders are available"));
            return;
        }
        CommitAnyRename();
        Tabs.Clear();
        current = null;
        // folders that are gone are left out, so the remembered tab may have moved to the front
        int active = Math.Clamp(w.Tabs.Take(w.ActiveIndex).Count(LocationExists), 0, valid.Count - 1);
        foreach (var p in valid) Tabs.Add(new TabState { Path = Norm(p) });
        SwitchTo(Tabs[active]);
        if (!string.IsNullOrEmpty(w.SplitPath) && LocationExists(w.SplitPath))
            OpenSplit(w.SplitPath);
        else if (SplitHost.IsVisible)
            CloseSplit();
        Toast(string.Format(Loc.T("Switched to “{0}”"), w.Name));
        SaveSoon();
    }

    void BuildWorkspaceMenu(ContextMenu menu, SideItem s)
    {
        var w = FindWorkspace(s.Path);
        if (w == null) return;
        menu.Items.Add(MI(Loc.T("Open"), "\ue8e5", () => OpenWorkspace(w)));
        menu.Items.Add(MI(Loc.T("Update with open tabs"), "\ue72c", () =>
        {
            w.Tabs = Tabs.Select(t => t.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
            w.ActiveIndex = Math.Clamp(Tabs.IndexOf(current), 0, Math.Max(0, w.Tabs.Count - 1));
            w.SplitPath = SplitHost.IsVisible ? (splitPath ?? "") : "";
            SaveSoon();
            RebuildWorkspaces();
            Toast(string.Format(Loc.T("Updated workspace “{0}”"), w.Name));
        }));
        menu.Items.Add(MI(Loc.T("Rename…"), "\ue70f", async () =>
        {
            var next = await Dialog.Prompt(this, Loc.T("Rename workspace"), "", Loc.T("Name"), password: false, initial: w.Name);
            if (string.IsNullOrWhiteSpace(next)) return;
            w.Name = next.Trim();
            SaveSoon();
            RebuildWorkspaces();
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(MI(Loc.T("Delete"), "\ue74d", () =>
        {
            S.Workspaces.Remove(w);
            SaveSoon();
            RebuildWorkspaces();
        }));
    }
}
