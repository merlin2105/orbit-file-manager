using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Orbit;

/// <summary>
/// Duplicate Finder (OrbitWindow): fast 3-stage pipeline (Size → Partial SHA-256 → Full SHA-256)
/// with smart selection and safe Move to Trash.
/// </summary>
public sealed class DuplicateWindow : OrbitWindow
{
    sealed record DupEntry(string Path, long Size, DateTime Modified, CheckBox Check);
    sealed record DupGroup(string Hash, long Size, List<DupEntry> Entries);

    readonly MainWindow main;
    string root;
    CancellationTokenSource cts;
    readonly TextBlock folderLabel, statusText, summaryText;
    readonly Button scanBtn, trashBtn;
    readonly ProgressBar progressBar;
    readonly StackPanel groupsHost;
    readonly List<DupGroup> groups = new();
    bool scanning;

    public DuplicateWindow(MainWindow main, string folder)
    {
        this.main = main;
        root = folder;
        Title = Loc.T("Duplicate Finder");
        Width = 860;
        Height = 620;
        MinWidth = 640;
        MinHeight = 420;
        CanResize = true;
        ShowInTaskbar = true;

        var rootPanel = new DockPanel();
        var tb = Ui.TitleBar(this, "\ue8c8", Loc.T("Duplicate Finder"), out _, out _, Close);
        DockPanel.SetDock(tb, Dock.Top);
        rootPanel.Children.Add(tb);
        var l1 = Ui.Line();
        DockPanel.SetDock(l1, Dock.Top);
        rootPanel.Children.Add(l1);

        // Top toolbar
        var topBar = new StackPanel { Spacing = 8, Margin = new Thickness(18, 12, 18, 10) };
        var pathRow = new DockPanel();
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        scanBtn = Ui.Dlg(Loc.T("Stop"));
        scanBtn.Classes.Add("primary");
        scanBtn.Click += (_, _) => { if (scanning) StopScan(); else StartScan(); };
        btnRow.Children.Add(scanBtn);
        DockPanel.SetDock(btnRow, Dock.Right);
        pathRow.Children.Add(btnRow);

        folderLabel = new TextBlock
        {
            Text = MainWindow.Display(root) + "  ·  " + root,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = FontWeight.Medium,
            Margin = new Thickness(0, 0, 12, 0),
        }.Brush(TextBlock.ForegroundProperty, "TextBrush");
        pathRow.Children.Add(folderLabel);
        topBar.Children.Add(pathRow);

        progressBar = new ProgressBar { Height = 4, CornerRadius = new CornerRadius(2), Minimum = 0, Maximum = 100 }
            .Brush(ProgressBar.ForegroundProperty, "AccentGradientBrush")
            .Brush(ProgressBar.BackgroundProperty, "TrackBrush");
        topBar.Children.Add(progressBar);

        statusText = Ui.Sub("");
        topBar.Children.Add(statusText);

        var quickRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        var keepNew = Ui.Dlg(Loc.T("Keep newest")); keepNew.MinWidth = 0; keepNew.Padding = new Thickness(10, 4);
        keepNew.Click += (_, _) => SelectExcept(keepNewest: true);
        var keepOld = Ui.Dlg(Loc.T("Keep oldest")); keepOld.MinWidth = 0; keepOld.Padding = new Thickness(10, 4);
        keepOld.Click += (_, _) => SelectExcept(keepNewest: false);
        var clearSel = Ui.Dlg(Loc.T("Clear")); clearSel.MinWidth = 0; clearSel.Padding = new Thickness(10, 4);
        clearSel.Click += (_, _) => { foreach (var g in groups) foreach (var e in g.Entries) e.Check.IsChecked = false; UpdateSummary(); };
        quickRow.Children.Add(keepNew);
        quickRow.Children.Add(keepOld);
        quickRow.Children.Add(clearSel);
        topBar.Children.Add(quickRow);

        DockPanel.SetDock(topBar, Dock.Top);
        rootPanel.Children.Add(topBar);
        var l2 = Ui.Line();
        DockPanel.SetDock(l2, Dock.Top);
        rootPanel.Children.Add(l2);

        // Footer
        var footer = new DockPanel { Margin = new Thickness(18, 10, 18, 12) };
        var footBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        trashBtn = Ui.Dlg(Loc.T("Move selected to Trash"), primary: true);
        trashBtn.IsEnabled = false;
        trashBtn.Click += DeleteSelected_Click;
        var closeBtn = Ui.Dlg(Loc.T("Close"));
        closeBtn.Click += (_, _) => Close();
        footBtns.Children.Add(trashBtn);
        footBtns.Children.Add(closeBtn);
        DockPanel.SetDock(footBtns, Dock.Right);
        footer.Children.Add(footBtns);
        summaryText = Ui.Sub("");
        summaryText.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(summaryText);
        DockPanel.SetDock(footer, Dock.Bottom);
        rootPanel.Children.Add(footer);
        var l3 = Ui.Line();
        DockPanel.SetDock(l3, Dock.Bottom);
        rootPanel.Children.Add(l3);

        groupsHost = new StackPanel { Spacing = 10, Margin = new Thickness(18, 12, 18, 14) };
        rootPanel.Children.Add(new ScrollViewer { Content = groupsHost });

        SetBody(rootPanel);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        EventHandler closeWithOrbit = (_, _) => Close();
        main.Closed += closeWithOrbit;
        Closed += (_, _) => { main.Closed -= closeWithOrbit; StopScan(); };
        Opened += (_, _) => StartScan();
    }

    void StopScan()
    {
        cts?.Cancel();
        scanning = false;
        scanBtn.Content = Loc.T("Rescan");
    }

    async void StartScan()
    {
        StopScan();
        var myCts = new CancellationTokenSource();
        cts = myCts;
        var ct = myCts.Token;
        scanning = true;
        scanBtn.Content = Loc.T("Stop");
        groups.Clear();
        groupsHost.Children.Clear();
        trashBtn.IsEnabled = false;
        summaryText.Text = "";
        progressBar.IsIndeterminate = true;
        statusText.Text = Loc.T("Scanning files by size…");

        try
        {
            var found = await Task.Run(() => FindDuplicates(root, ct, (stage, pct) =>
                Dispatcher.UIThread.Post(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    statusText.Text = stage;
                    progressBar.IsIndeterminate = pct < 0;
                    if (pct >= 0) progressBar.Value = Math.Clamp(pct, 0, 100);
                })), ct);

            if (ct.IsCancellationRequested) return;
            scanning = false;
            scanBtn.Content = Loc.T("Rescan");
            progressBar.IsIndeterminate = false;
            progressBar.Value = 100;

            if (found.Count == 0)
            {
                statusText.Text = Loc.T("No duplicate files found.");
                groupsHost.Children.Add(Ui.Sub(Loc.T("Every scanned file has unique content.")));
                return;
            }

            long wasted = found.Sum(g => g.Size * Math.Max(0, g.Files.Count - 1));
            statusText.Text = string.Format(Loc.T(found.Count == 1 ? "1 duplicate group  ·  {1} reclaimable" : "{0} duplicate groups  ·  {1} reclaimable"), found.Count, Fmt.Size(wasted));

            foreach (var g in found)
            {
                var entries = new List<DupEntry>();
                var card = new StackPanel { Spacing = 6 };
                var hdr = new DockPanel();
                var meta = Ui.Sub($"{g.Files.Count} × {Fmt.Size(g.Size)}  ·  SHA-256: {g.Hash[..12]}…");
                DockPanel.SetDock(meta, Dock.Right);
                hdr.Children.Add(meta);
                hdr.Children.Add(new TextBlock
                {
                    Text = $"{Fmt.Size(g.Size * (g.Files.Count - 1))} {Loc.T("reclaimable")}",
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 12.5,
                }.Brush(TextBlock.ForegroundProperty, "AccentBrush"));
                card.Children.Add(hdr);

                foreach (var fi in g.Files.OrderByDescending(x => x.Modified))
                {
                    var chk = Ui.Check(null, false);
                    chk.VerticalAlignment = VerticalAlignment.Center;
                    chk.Click += (_, _) => UpdateSummary();
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 8 };
                    row.Children.Add(chk);
                    var pBtn = new Button
                    {
                        Classes = { "crumb" },
                        Content = new TextBlock { Text = fi.Path, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5 },
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(4, 2),
                    };
                    pBtn.Click += (_, _) => main.ShowInOrbit(fi.Path);
                    Grid.SetColumn(pBtn, 1);
                    row.Children.Add(pBtn);
                    var dateTb = Ui.Sub(fi.Modified.ToString("g"));
                    dateTb.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(dateTb, 2);
                    row.Children.Add(dateTb);
                    card.Children.Add(row);
                    entries.Add(new DupEntry(fi.Path, g.Size, fi.Modified, chk));
                }
                groups.Add(new DupGroup(g.Hash, g.Size, entries));
                groupsHost.Children.Add(Ui.Row(card, new Thickness(14, 10), new Thickness(0)));
            }
            UpdateSummary();
        }
        catch (OperationCanceledException)
        {
            statusText.Text = Loc.T("Cancelled");
            progressBar.IsIndeterminate = false;
        }
        catch (Exception ex)
        {
            scanning = false;
            scanBtn.Content = Loc.T("Rescan");
            progressBar.IsIndeterminate = false;
            statusText.Text = ex.Message;
        }
    }

    void SelectExcept(bool keepNewest)
    {
        foreach (var g in groups)
        {
            var ordered = keepNewest
                ? g.Entries.OrderByDescending(e => e.Modified).ToList()
                : g.Entries.OrderBy(e => e.Modified).ToList();
            for (int i = 0; i < ordered.Count; i++)
                ordered[i].Check.IsChecked = i > 0;
        }
        UpdateSummary();
    }

    void UpdateSummary()
    {
        var sel = groups.SelectMany(g => g.Entries).Where(e => e.Check.IsChecked == true).ToList();
        long bytes = sel.Sum(e => e.Size);
        summaryText.Text = sel.Count == 0
            ? Loc.T("Select duplicates to move to Trash")
            : string.Format(Loc.T("{0} selected  ·  {1} freed"), sel.Count, Fmt.Size(bytes));
        trashBtn.IsEnabled = sel.Count > 0;
    }

    async void DeleteSelected_Click(object sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var allChecked = groups.Where(g => g.Entries.All(x => x.Check.IsChecked == true)).ToList();
        if (allChecked.Count > 0)
        {
            bool ok = await Dialog.Ask(this, Loc.T("Delete all copies?"),
                string.Format(Loc.T("In {0} group(s) every copy is selected. Move all of them to the Trash anyway?"), allChecked.Count),
                Loc.T("Move to Trash"), Loc.T("Cancel"), warning: true, yesIsDefault: false);
            if (!ok) return;
        }
        var paths = groups.SelectMany(g => g.Entries).Where(x => x.Check.IsChecked == true).Select(x => x.Path).ToList();
        if (paths.Count == 0) return;
        FileOps.Delete(paths, recycle: true, main, () => Dispatcher.UIThread.Post(StartScan));
    }

    sealed record RawFile(string Path, long Size, DateTime Modified);
    sealed record RawDupGroup(string Hash, long Size, List<RawFile> Files);

    static List<RawDupGroup> FindDuplicates(string root, CancellationToken ct, Action<string, double> progress)
    {
        var bySize = new Dictionary<long, List<RawFile>>();
        var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        int scanned = 0;
        foreach (var path in Directory.EnumerateFiles(root, "*", opts))
        {
            ct.ThrowIfCancellationRequested();
            if (++scanned % 250 == 0) progress(string.Format(Loc.T("Scanning… {0:N0} files"), scanned), -1);
            try
            {
                var fi = new FileInfo(path);
                if (fi.Length <= 0 || fi.LinkTarget != null) continue;
                if (!bySize.TryGetValue(fi.Length, out var list)) bySize[fi.Length] = list = new List<RawFile>();
                list.Add(new RawFile(path, fi.Length, fi.LastWriteTime));
            }
            catch { }
        }

        var sizeGroups = bySize.Values.Where(l => l.Count >= 2).OrderByDescending(l => l[0].Size * l.Count).ToList();
        var sizeCandidates = sizeGroups.Sum(l => l.Count);
        if (sizeCandidates == 0) return new List<RawDupGroup>();

        // Stage 2: partial hash (first 64 KB + last 64 KB)
        var byPartial = new Dictionary<string, List<RawFile>>(StringComparer.Ordinal);
        int done = 0;
        foreach (var sg in sizeGroups)
        {
            foreach (var f in sg)
            {
                ct.ThrowIfCancellationRequested();
                done++;
                if (done % 10 == 0 || done == sizeCandidates)
                    progress(string.Format(Loc.T("Checking partial hashes… {0}/{1}"), done, sizeCandidates), 50.0 * done / sizeCandidates);
                try
                {
                    var key = $"{f.Size}:{PartialHash(f.Path, f.Size)}";
                    if (!byPartial.TryGetValue(key, out var list)) byPartial[key] = list = new List<RawFile>();
                    list.Add(f);
                }
                catch { }
            }
        }

        var partialGroups = byPartial.Values.Where(l => l.Count >= 2).ToList();
        var fullCandidates = partialGroups.Sum(l => l.Count);
        if (fullCandidates == 0) return new List<RawDupGroup>();

        // Stage 3: full SHA-256
        var byFull = new Dictionary<string, List<RawFile>>(StringComparer.Ordinal);
        done = 0;
        foreach (var pg in partialGroups)
        {
            foreach (var f in pg)
            {
                ct.ThrowIfCancellationRequested();
                done++;
                progress(string.Format(Loc.T("Computing SHA-256… {0}/{1}"), done, fullCandidates), 50.0 + 50.0 * done / fullCandidates);
                try
                {
                    var hash = ComputeSha256(f.Path, ct);
                    if (!byFull.TryGetValue(hash, out var list)) byFull[hash] = list = new List<RawFile>();
                    list.Add(f);
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
        }

        return byFull
            .Where(kv => kv.Value.Count >= 2)
            .Select(kv => new RawDupGroup(kv.Key, kv.Value[0].Size, kv.Value))
            .OrderByDescending(g => g.Size * (g.Files.Count - 1))
            .ToList();
    }

    static string PartialHash(string path, long size)
    {
        const int Chunk = 64 * 1024;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sha = SHA256.Create();
        var buf = new byte[Chunk];
        int n = fs.Read(buf, 0, Math.Min(Chunk, (int)Math.Min(Chunk, size)));
        sha.TransformBlock(buf, 0, n, null, 0);
        if (size > Chunk * 2)
        {
            fs.Seek(-Chunk, SeekOrigin.End);
            n = fs.Read(buf, 0, Chunk);
            sha.TransformBlock(buf, 0, n, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexStringLower(sha.Hash!);
    }

    internal static string ComputeSha256(string path, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[1 << 20];
        int n;
        while ((n = fs.Read(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            sha.AppendData(buf, 0, n);
        }
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }
}
