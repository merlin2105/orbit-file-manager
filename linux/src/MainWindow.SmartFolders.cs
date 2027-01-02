using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace Orbit;

/// <summary>Saved Searches ("Smart Folders"): virtual sidebar entries built on SearchFilters + SearchIndex / LocalSearch.</summary>
public partial class MainWindow
{
    public ObservableCollection<SideItem> SmartFolders { get; } = new();

    static bool IsSmart(string p) => p != null && p.StartsWith("smart:", StringComparison.Ordinal);

    SavedSearch FindSmart(string pathOrId)
    {
        if (string.IsNullOrEmpty(pathOrId)) return null;
        var id = IsSmart(pathOrId) ? pathOrId[6..] : pathOrId;
        return S.SavedSearches.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
    }

    string SmartDisplayName(string path)
    {
        var sf = FindSmart(path);
        return sf == null ? Loc.T("Smart Folder") : Loc.T(sf.Name);
    }

    void RebuildSmartFolders()
    {
        SmartFolders.Clear();
        foreach (var s in S.SavedSearches)
        {
            SmartFolders.Add(new SideItem
            {
                Name = Loc.T(s.Name),
                Path = "smart:" + s.Id,
                Glyph = "\ue71c",
                Kind = "smart",
                ToolTipText = DescribeSmartSearch(s),
            });
        }
        if (NoSmartFolders != null) NoSmartFolders.IsVisible = SmartFolders.Count == 0;
        MarkActive();
    }

    static string DescribeSmartSearch(SavedSearch s)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(s.Query)) parts.Add($"“{s.Query.Trim()}”");
        if (!string.IsNullOrWhiteSpace(s.Extensions)) parts.Add(s.Extensions.Trim());
        if (!string.IsNullOrWhiteSpace(s.MinMiB)) parts.Add($"≥ {s.MinMiB} MiB");
        if (!string.IsNullOrWhiteSpace(s.MaxMiB)) parts.Add($"≤ {s.MaxMiB} MiB");
        if (!string.IsNullOrWhiteSpace(s.ModifiedDays)) parts.Add(string.Format(Loc.T("last {0} days"), s.ModifiedDays.Trim()));
        if (s.Scope == "here" && !string.IsNullOrWhiteSpace(s.RootPath)) parts.Add(Display(s.RootPath));
        return parts.Count == 0 ? Loc.T("All indexed files") : string.Join("  ·  ", parts);
    }

    static SearchFilters BuildSmartFilters(SavedSearch s)
    {
        var exts = (s.Extensions ?? "").Split(new[] { ' ', ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(e => "." + e.TrimStart('*', '.'))
            .Where(e => e.Length > 1)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        long? min = null, max = null;
        if (!string.IsNullOrWhiteSpace(s.MinMiB) && decimal.TryParse(s.MinMiB, NumberStyles.Any, CultureInfo.InvariantCulture, out var minM) && minM >= 0)
            min = (long)(minM * 1048576m);
        if (!string.IsNullOrWhiteSpace(s.MaxMiB) && decimal.TryParse(s.MaxMiB, NumberStyles.Any, CultureInfo.InvariantCulture, out var maxM) && maxM >= 0)
            max = (long)(maxM * 1048576m);
        DateTime? since = int.TryParse(s.ModifiedDays, out var d) && d is >= 1 and <= 365000 ? DateTime.UtcNow.AddDays(-d) : null;
        return exts.Count == 0 && min == null && max == null && since == null ? null : new SearchFilters(exts, min, max, since);
    }

    List<FileItem> LoadSmartItems(SavedSearch s, System.Threading.CancellationToken ct)
    {
        var filters = BuildSmartFilters(s);
        var kind = string.IsNullOrWhiteSpace(s.Kind) ? "files" : s.Kind;
        var query = s.Query ?? "";
        List<SearchHit> hits;
        if (s.Scope == "here" && !string.IsNullOrWhiteSpace(s.RootPath) && Directory.Exists(s.RootPath))
            (hits, _) = LocalSearch.Run(s.RootPath, query, kind, 400, ct, filters);
        else
            (hits, _) = FuzzySearch.Run(query, kind, 400, ct, filters);
        return FromPaths(hits.Select(h => h.Path));
    }

    async void SaveSmartFolder_Click(object sender, RoutedEventArgs e)
    {
        var name = await Dialog.Prompt(this, Loc.T("New Smart Folder"), Loc.T("Name for this saved search"), Loc.T("Name"), password: false, initial: SuggestSmartName());
        if (string.IsNullOrWhiteSpace(name)) return;
        var s = new SavedSearch
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = name.Trim(),
            Query = (FindBox.Text ?? "").Trim(),
            Kind = findKind,
            Scope = findScope,
            RootPath = findScope == "here" && CanSearchHere() ? current.Path : "",
            Extensions = (FindExtensions.Text ?? "").Trim(),
            MinMiB = NormalizeNumber(FindMinimum.Text),
            MaxMiB = NormalizeNumber(FindMaximum.Text),
            ModifiedDays = (FindDays.Text ?? "").Trim(),
        };
        S.SavedSearches.Add(s);
        SaveSoon();
        RebuildSmartFolders();
        Toast(string.Format(Loc.T("Saved Smart Folder “{0}”"), s.Name));
    }

    string SuggestSmartName()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(FindExtensions.Text)) parts.Add(FindExtensions.Text.Trim());
        if (!string.IsNullOrWhiteSpace(FindBox.Text)) parts.Add(FindBox.Text.Trim());
        if (!string.IsNullOrWhiteSpace(FindMinimum.Text)) parts.Add($"> {FindMinimum.Text.Trim()} MiB");
        if (!string.IsNullOrWhiteSpace(FindDays.Text)) parts.Add($"{FindDays.Text.Trim()}d");
        return parts.Count > 0 ? string.Join(" ", parts) : Loc.T("Smart Folder");
    }

    static string NormalizeNumber(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        if (decimal.TryParse(s.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.GetCultureInfo(Loc.Language), out var v))
            return v.ToString(CultureInfo.InvariantCulture);
        if (decimal.TryParse(s.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v2))
            return v2.ToString(CultureInfo.InvariantCulture);
        return "";
    }

    void BuildSmartMenu(ContextMenu menu, SideItem s)
    {
        var sf = FindSmart(s.Path);
        if (sf == null) return;
        menu.Items.Add(MI(Loc.T("Open"), "\ue8e5", () => OpenSide(s, false)));
        menu.Items.Add(MI(Loc.T("Open in new tab"), "\ue8a7", () => OpenSide(s, true)));
        menu.Items.Add(MI(Loc.T("Open in Find"), "\ue721", () => OpenSmartInFind(sf)));
        menu.Items.Add(MI(Loc.T("Edit…"), "\ue70f", () => EditSmartFolderDialog(sf)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MI(Loc.T("Delete"), "\ue74d", () =>
        {
            S.SavedSearches.Remove(sf);
            SaveSoon();
            RebuildSmartFolders();
            if (current != null && Same(current.Path, "smart:" + sf.Id)) Navigate(Home);
        }));
    }

    void OpenSmartInFind(SavedSearch sf)
    {
        FindBox.Text = sf.Query ?? "";
        FindExtensions.Text = sf.Extensions ?? "";
        FindMinimum.Text = sf.MinMiB ?? "";
        FindMaximum.Text = sf.MaxMiB ?? "";
        FindDays.Text = sf.ModifiedDays ?? "";
        findKind = sf.Kind is "folders" or "files" ? sf.Kind : "all";
        FindAll.IsChecked = findKind == "all";
        FindFolders.IsChecked = findKind == "folders";
        FindFiles.IsChecked = findKind == "files";
        if (sf.Scope == "here" && !string.IsNullOrWhiteSpace(sf.RootPath) && SafeDirExists(sf.RootPath))
        {
            Navigate(sf.RootPath);
            findScope = "here";
            FindScopeHere.IsChecked = true;
            FindScopeAll.IsChecked = false;
        }
        else
        {
            findScope = "all";
            FindScopeAll.IsChecked = true;
            FindScopeHere.IsChecked = false;
        }
        ApplyFindFilters_Click(null, null);
        OpenFind();
    }

    void AddSmartFolder_Click(object sender, RoutedEventArgs e) => CreateSmartFolderDialog();

    void CreateSmartFolderDialog() => EditSmartFolderDialog(null);

    async void EditSmartFolderDialog(SavedSearch existing)
    {
        var win = new OrbitWindow { Title = Loc.T(existing == null ? "New Smart Folder" : "Edit Smart Folder"), Width = 500, SizeToContent = SizeToContent.Height, CanResize = false };
        var body = new StackPanel { Spacing = 10, Margin = new Thickness(20, 16, 20, 18) };
        var tb = Ui.TitleBar(win, "\ue71c", win.Title, out _, out _, win.Close);
        static TextBox MakeField(string text, string placeholder) => new() { Text = text, PlaceholderText = placeholder, Classes = { "field", "input" } };
        var nameBox = MakeField(existing?.Name ?? "", Loc.T("e.g. PDFs (last 30 days)"));
        var queryBox = MakeField(existing?.Query ?? "", Loc.T("Optional name match"));
        var extBox = MakeField(existing?.Extensions ?? "", ".pdf, .step, .3mf");
        var minBox = MakeField(existing?.MinMiB ?? "", "0");
        var maxBox = MakeField(existing?.MaxMiB ?? "", "—");
        var daysBox = MakeField(existing?.ModifiedDays ?? "", "30");
        var err = new TextBlock { FontSize = 12, Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#F38BA8")), IsVisible = false };

        body.Children.Add(Ui.Sub(Loc.T("Name")));
        body.Children.Add(nameBox);
        body.Children.Add(Ui.Sub(Loc.T("Search text")));
        body.Children.Add(queryBox);
        body.Children.Add(Ui.Sub(Loc.T("File extensions, e.g. .step, .stl")));
        body.Children.Add(extBox);
        var nums = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), ColumnSpacing = 10, RowSpacing = 4 };
        var lMin = Ui.Sub(Loc.T("Min. size (MiB)")); lMin.VerticalAlignment = VerticalAlignment.Bottom;
        var lMax = Ui.Sub(Loc.T("Max. size (MiB)")); lMax.VerticalAlignment = VerticalAlignment.Bottom;
        var lDays = Ui.Sub(Loc.T("Modified in last N days")); lDays.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetRow(lMin, 0); Grid.SetColumn(lMin, 0); nums.Children.Add(lMin);
        Grid.SetRow(lMax, 0); Grid.SetColumn(lMax, 1); nums.Children.Add(lMax);
        Grid.SetRow(lDays, 0); Grid.SetColumn(lDays, 2); nums.Children.Add(lDays);
        Grid.SetRow(minBox, 1); Grid.SetColumn(minBox, 0); nums.Children.Add(minBox);
        Grid.SetRow(maxBox, 1); Grid.SetColumn(maxBox, 1); nums.Children.Add(maxBox);
        Grid.SetRow(daysBox, 1); Grid.SetColumn(daysBox, 2); nums.Children.Add(daysBox);
        body.Children.Add(nums);
        body.Children.Add(err);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        var cancel = Ui.Dlg(Loc.T("Cancel"));
        cancel.Click += (_, _) => win.Close();
        var save = Ui.Dlg(Loc.T("Save"), primary: true);
        SavedSearch result = null;
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text)) { err.Text = Loc.T("Enter a name"); err.IsVisible = true; return; }
            result = existing ?? new SavedSearch { Id = Guid.NewGuid().ToString("N")[..8], Kind = "files", Scope = "all" };
            result.Name = nameBox.Text.Trim();
            result.Query = (queryBox.Text ?? "").Trim();
            result.Extensions = (extBox.Text ?? "").Trim();
            result.MinMiB = NormalizeNumber(minBox.Text);
            result.MaxMiB = NormalizeNumber(maxBox.Text);
            result.ModifiedDays = (daysBox.Text ?? "").Trim();
            win.Close();
        };
        btns.Children.Add(cancel);
        btns.Children.Add(save);
        body.Children.Add(btns);

        var root = new StackPanel { Children = { tb, Ui.Line(), body } };
        win.SetBody(root);
        await win.ShowDialog(this);
        if (result == null) return;
        if (existing == null) S.SavedSearches.Add(result);
        SaveSoon();
        RebuildSmartFolders();
        if (current != null && Same(current.Path, "smart:" + result.Id)) LoadCurrent();
    }
}
