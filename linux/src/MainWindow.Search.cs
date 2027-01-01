using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using IOPath = System.IO.Path;

namespace Orbit;

/// <summary>"Find anything": Ctrl+K palette that searches every indexed file and folder as you type.</summary>
public partial class MainWindow
{
    bool findOpen;
    string findKind = "all";
    /// <summary>"all" = the drive index (everywhere) · "here" = recursively below the current folder.</summary>
    string findScope = "all";
    CancellationTokenSource findCts;
    DispatcherTimer findDebounce;
    DateTime lastFindRun;
    bool findHooked;
    SearchFilters findFilters;

    void ApplyFindFilters_Click(object sender, RoutedEventArgs e)
    {
        var extensions = (FindExtensions.Text ?? "").Split(new[] { ' ', ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(ext => "." + ext.TrimStart('*', '.'))
            .Where(ext => ext.Length > 1)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!TrySize(FindMinimum.Text, out var minimum) || !TrySize(FindMaximum.Text, out var maximum) || minimum > maximum
            || (!string.IsNullOrWhiteSpace(FindDays.Text) &&
                (!int.TryParse(FindDays.Text, out var days) || days < 1 || days > 365000)))
        {
            FindFilterError.Text = Loc.T("Enter valid filter values");
            FindFilterError.IsVisible = true;
            return;
        }

        FindFilterError.Text = "";
        FindFilterError.IsVisible = false;
        DateTime? since = int.TryParse(FindDays.Text, out var parsedDays) ? DateTime.UtcNow.AddDays(-parsedDays) : null;
        findFilters = extensions.Count == 0 && minimum == null && maximum == null && since == null
            ? null : new SearchFilters(extensions, minimum, maximum, since);
        bool hasFilters = findFilters != null;
        FindFilterLabel.Text = Loc.T(hasFilters ? "Search filters active" : "Search filters");
        FindFilterDot.IsVisible = hasFilters;
        FindFilterToggle.Classes.Set("active", hasFilters);
        if (findFilters != null && findKind == "folders")
        {
            FindFiles.IsChecked = true;
            findKind = "files";
        }
        RunFind();
    }

    void ClearFindFilters_Click(object sender, RoutedEventArgs e)
    {
        FindExtensions.Text = FindMinimum.Text = FindMaximum.Text = FindDays.Text = "";
        ApplyFindFilters_Click(sender, e);
    }

    static bool TrySize(string text, out long? bytes)
    {
        bytes = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
            CultureInfo.GetCultureInfo(Loc.Language), out var size) || size < 0 || size > long.MaxValue / 1048576m) return false;
        bytes = (long)(size * 1048576m);
        return true;
    }

    void FindEverywhere_Click(object sender, RoutedEventArgs e) => OpenFind();

    internal void OpenFind()
    {
        if (!findHooked)
        {
            SearchService.StatusChanged += () => Dispatcher.UIThread.Post(OnIndexStatus);
            findHooked = true;
        }
        if (previewOpen) ClosePreview();
        findOpen = true;
        SearchOverlay.IsVisible = true;
        UpdateFindStatus();
        Dispatcher.UIThread.Post(() => { FindBox.Focus(); FindBox.SelectAll(); }, DispatcherPriority.Input);
        if ((FindBox.Text ?? "").Trim().Length > 0 || findFilters != null) RunFind();
        else ShowFindHint();
    }

    void CloseFind()
    {
        if (!findOpen) return;
        findOpen = false;
        findCts?.Cancel();
        SearchOverlay.IsVisible = false;
        FocusList();
    }

    void FindBox_TextChanged()
    {
        findDebounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Input, (_, _) => { findDebounce.Stop(); RunFind(); });
        findDebounce.Stop();
        findDebounce.Start();
    }

    void FindKind_Click(object sender, RoutedEventArgs e)
    {
        findKind = FindFolders.IsChecked == true ? "folders" : FindFiles.IsChecked == true ? "files" : "all";
        RunFind();
        FindBox.Focus();
    }

    void FindScope_Click(object sender, RoutedEventArgs e)
    {
        findScope = FindScopeHere.IsChecked == true ? "here" : "all";
        RunFind();
        FindBox.Focus();
    }

    /// <summary>Opens the find palette limited to the current folder and its subfolders (Dolphin's "from here").</summary>
    internal void OpenFindHere(string query)
    {
        findScope = "here";
        FindScopeHere.IsChecked = true;
        FindScopeAll.IsChecked = false;
        if (!string.IsNullOrEmpty(query)) FindBox.Text = query;
        OpenFind();
    }

    /// <summary>True when the current folder can be walked for a "from here" search.</summary>
    bool CanSearchHere() =>
        current != null && !string.IsNullOrEmpty(current.Path) && !IsTag(current.Path) && !IsRemote(current.Path)
        && !Archives.IsArc(current.Path) && Directory.Exists(current.Path);

    void ShowFindHint()
    {
        FindResults.ItemsSource = null;
        FindTime.Text = "";
        var idx = SearchService.Current;
        FindCount.Text = idx == null ? "" : FormatCount(idx.Count + SearchService.Added.Count) + " items";
        FindEmpty.Text = "Type part of a name. Letters can be spread out — “invq4” finds “invoice_Q4_final.pdf”. " +
                         "Add more words to narrow it down, including folder names (“finance invoice”).";
        FindEmpty.IsVisible = true;
    }

    async void RunFind()
    {
        var query = FindBox.Text ?? "";
        findCts?.Cancel();
        if (!findOpen) return;
        var filters = findFilters;
        if (query.Trim().Length == 0 && filters == null) { ShowFindHint(); return; }
        var cts = new CancellationTokenSource();
        findCts = cts;
        var ct = cts.Token;
        var kind = findKind;
        var scope = findScope;
        var root = current?.Path;
        bool here = scope == "here" && CanSearchHere();
        var sw = Stopwatch.StartNew();
        lastFindRun = DateTime.UtcNow;
        if (here)
        {
            // walking a (remote) folder tree can take a few seconds — say so instead of looking empty
            FindResults.ItemsSource = null;
            FindCount.Text = "";
            FindTime.Text = "";
            FindEmpty.Text = $"Searching {Display(root)} and its subfolders…";
            FindEmpty.IsVisible = true;
        }
        List<SearchHit> hits;
        int searched;
        try
        {
            (hits, searched) = here
                ? await Task.Run(() => LocalSearch.Run(root, query, kind, 80, ct, filters), ct)
                : await Task.Run(() => FuzzySearch.Run(query, kind, 80, ct, filters), ct);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { AppSettings.LogError(ex); return; }
        if (ct.IsCancellationRequested || !findOpen) return;
        sw.Stop();

        FindResults.ItemsSource = hits;
        FindResults.SelectedIndex = hits.Count > 0 ? 0 : -1;
        if (hits.Count > 0) FindResults.ScrollIntoView(0);
        FindTime.Text = $"{Math.Max(1, sw.ElapsedMilliseconds)} ms";
        FindCount.Text = FormatCount(searched) + " items";
        if (hits.Count == 0)
        {
            FindEmpty.Text = filters != null && (here || SearchService.Current != null) ? Loc.T("No files match the filters") : here
                ? $"Nothing matches “{query.Trim()}” in {Display(root)} or its subfolders."
                : SearchService.Current == null
                    ? Loc.T("Building the index for the first time — results will appear as your drives are scanned.")
                    : $"Nothing matches “{query.Trim()}”" + (kind != "all" ? $" in {kind}." : ".");
            FindEmpty.IsVisible = true;
        }
        else FindEmpty.IsVisible = false;
    }

    void FindBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        int n = FindResults.ItemCount;
        bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        void Move(int to)
        {
            FindResults.SelectedIndex = to;
            FindResults.ScrollIntoView(to);
            e.Handled = true;
        }
        switch (e.Key)
        {
            case Key.Down when n > 0: Move(Math.Min(n - 1, FindResults.SelectedIndex + 1)); break;
            case Key.Up when n > 0: Move(Math.Max(0, FindResults.SelectedIndex - 1)); break;
            case Key.PageDown when n > 0: Move(Math.Min(n - 1, FindResults.SelectedIndex + 8)); break;
            case Key.PageUp when n > 0: Move(Math.Max(0, FindResults.SelectedIndex - 8)); break;
            case Key.Enter:
                if (FindResults.SelectedItem is SearchHit hit) OpenHit(hit, ctrl);
                e.Handled = true;
                break;
            case Key.Escape:
                CloseFind();
                e.Handled = true;
                break;
        }
    }

    void FindResults_DoubleClick(object sender, TappedEventArgs e)
    {
        if (FindResults.SelectedItem is SearchHit hit) OpenHit(hit, (e.KeyModifiers & KeyModifiers.Control) != 0);
    }

    void FindWhere_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Avalonia.Controls.Control)?.DataContext is SearchHit hit) OpenHit(hit, true);
    }

    void OpenHit(SearchHit hit, bool showInFolder)
    {
        bool exists;
        try { exists = hit.IsDir ? Directory.Exists(hit.Path) : File.Exists(hit.Path); } catch { exists = false; }
        if (!exists)
        {
            SearchService.Removed[hit.Path] = 0;
            Toast($"“{hit.Name}” no longer exists — it was moved or deleted.");
            RunFind();
            return;
        }
        CloseFind();
        if (showInFolder)
        {
            var parent = IOPath.GetDirectoryName(hit.Path);
            if (parent != null) Navigate(parent, hit.Path);
        }
        else if (hit.IsDir) Navigate(hit.Path);
        else Try(() => Shell.Open(hit.Path));
    }

    void OnIndexStatus()
    {
        UpdateFindStatus();
        // keep results fresh while the first index is still being built
        if (findOpen && (SearchService.Indexing || findFilters != null) && ((FindBox.Text ?? "").Trim().Length > 0 || findFilters != null) && (DateTime.UtcNow - lastFindRun).TotalSeconds > 1.5)
            RunFind();
    }

    void UpdateFindStatus()
    {
        var idx = SearchService.Current;
        if (SearchService.Indexing)
            FindStatus.Text = $"Indexing… {SearchService.IndexingCount:N0} items scanned";
        else if (idx == null)
            FindStatus.Text = Loc.T("Index not built yet");
        else
        {
            var age = DateTime.UtcNow - idx.BuiltUtc;
            var ago = age.TotalMinutes < 1 ? "just now" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago" :
                      age.TotalDays < 1 ? $"{(int)age.TotalHours} h ago" : $"{(int)age.TotalDays} d ago";
            FindStatus.Text = $"Index updated {ago} · live changes on";
        }
    }

    static string FormatCount(int n) =>
        n >= 1_000_000 ? $"{n / 1_000_000.0:0.#}M" : n >= 10_000 ? $"{n / 1000}K" : n.ToString("N0");
}
