using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using IOPath = System.IO.Path;

namespace Orbit;

/// <summary>Orbit-styled Properties for one or more files/folders, with live folder-size calculation.</summary>
public sealed class PropertiesWindow : OrbitWindow
{
    readonly MainWindow main;
    readonly List<FileItem> items;
    readonly CancellationTokenSource cts = new();
    readonly Grid details = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(22, 16, 22, 4) };
    TextBox sizeBox, containsBox;
    CheckBox readOnlyCheck, hiddenCheck;
    TextBlock attrError;
    bool updatingChecks;

    public PropertiesWindow(MainWindow owner, List<FileItem> selection)
    {
        main = owner;
        items = selection;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Closed += (_, _) => cts.Cancel();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Build();
    }

    static string Bytes(long n) => n < 1024 ? $"{n:N0} bytes" : $"{Fmt.Size(n)}  ({n:N0} bytes)";
    static string When(DateTime d) => d.Year < 1700 ? "—" : d.ToString("dddd, d MMMM yyyy  ·  h:mm tt", CultureInfo.CurrentCulture);

    TextBox AddRow(string key, string value)
    {
        int row = details.RowDefinitions.Count;
        details.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var k = new TextBlock { Text = key, Margin = new Thickness(0, 0, 16, 10), VerticalAlignment = VerticalAlignment.Top }.Brush(TextBlock.ForegroundProperty, "MutedBrush");
        Grid.SetRow(k, row);
        var v = new TextBox { Text = value, Classes = { "val" } };
        Grid.SetRow(v, row);
        Grid.SetColumn(v, 1);
        details.Children.Add(k);
        details.Children.Add(v);
        return v;
    }

    /// <summary>The mounted drive a path is the root of, or null.</summary>
    static Drives.Drive DriveOf(FileItem f)
    {
        if (f.IsRemote || f.InArchive || !f.IsDir) return null;
        try
        {
            var p = f.FullPath.Length > 1 ? f.FullPath.TrimEnd('/') : f.FullPath;
            return Drives.List().FirstOrDefault(d => string.Equals(d.Mount.Length > 1 ? d.Mount.TrimEnd('/') : d.Mount, p, StringComparison.Ordinal) && d.Total > 0);
        }
        catch { return null; }
    }

    void Build()
    {
        bool single = items.Count == 1;
        var first = items[0];
        bool remote = items.Any(i => i.IsRemote);
        var drive = single ? DriveOf(first) : null;

        var stack = new StackPanel();
        var titleStr = drive != null ? $"{drive.Name} — Properties" : single ? $"{first.Name} — Properties" : $"{items.Count} items — Properties";
        stack.Children.Add(Ui.TitleBar(this, null, titleStr, out var titleText, out _, Close, 40, 18));
        Title = titleText.Text;

        // header
        var header = new DockPanel { Margin = new Thickness(22, 6, 22, 16) };
        var bigIcon = new Image { Width = 56, Height = 56, Margin = new Thickness(0, 0, 16, 0) };
        RenderOptions.SetBitmapInterpolationMode(bigIcon, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        bigIcon.Bind(Image.SourceProperty, new Avalonia.Data.Binding(nameof(FileItem.LargeIcon)) { Source = first });
        header.Children.Add(bigIcon);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameBox = new TextBox { Classes = { "val" }, FontSize = 16, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 2) };
        var kind = new TextBlock().Brush(TextBlock.ForegroundProperty, "MutedBrush");
        names.Children.Add(nameBox);
        names.Children.Add(kind);
        header.Children.Add(names);
        stack.Children.Add(header);
        stack.Children.Add(Ui.Line(new Thickness(22, 0)));
        stack.Children.Add(details);

        if (drive != null)
        {
            BuildDrive(drive, nameBox, kind, stack);
            return;
        }

        if (single)
        {
            nameBox.Text = first.Name;
            kind.Text = first.TypeName;
        }
        else
        {
            int dirs = items.Count(i => i.IsDir);
            nameBox.Text = $"{items.Count:N0} items selected";
            kind.Text = dirs == 0 ? $"{items.Count} files" : dirs == items.Count ? $"{dirs} folders" : $"{items.Count - dirs} files, {dirs} folders";
        }

        // location
        string parent = null;
        try
        {
            var parents = items.Select(i => i.InArchive ? Archives.ParentOf(i.FullPath) : i.IsRemote ? Sftp.ParentOf(i.FullPath) : IOPath.GetDirectoryName(i.FullPath)).Distinct(StringComparer.Ordinal).ToList();
            parent = parents.Count == 1 ? parents[0] : "Several folders";
        }
        catch { }
        if (single) AddRow(Loc.T("Type"), first.TypeName + (first.Ext.Length > 0 ? $"  ({first.Ext})" : ""));
        AddRow(Loc.T("Location"), parent ?? "—");

        // size: files are instant; folders are counted in the background
        long fileBytes = items.Where(i => !i.IsDir && i.Size > 0).Sum(i => i.Size);
        bool needsScan = items.Any(i => i.IsDir);
        sizeBox = AddRow(Loc.T("Size"), needsScan ? "Calculating…" : Bytes(fileBytes));
        if (needsScan) containsBox = AddRow(Loc.T("Contains"), "Calculating…");

        if (single)
        {
            if (!first.IsRemote)
            {
                try
                {
                    var info = first.IsDir ? (FileSystemInfo)new DirectoryInfo(first.FullPath) : new FileInfo(first.FullPath);
                    AddRow(Loc.T("Created"), When(info.CreationTime));
                    AddRow(Loc.T("Modified"), When(info.LastWriteTime));
                    AddRow(Loc.T("Accessed"), When(info.LastAccessTime));
                    if (info.LinkTarget != null) AddRow("Links to", info.LinkTarget);
                    AddRow(Loc.T("Permissions"), Permissions(info));
                }
                catch { AddRow(Loc.T("Modified"), When(first.Modified)); }
                TryAddImageInfo(first);
            }
            else
            {
                AddRow(Loc.T("Modified"), When(first.Modified));
                if (first.InArchive)
                {
                    AddRow("Packed size", first.IsDir ? "—" : Bytes(first.Packed));
                    AddRow(Loc.T("Archive"), Archives.Parse(first.FullPath).archive);
                }
                else AddRow("Server", Sftp.Parse(first.FullPath).Host);
            }
        }

        // attributes (local only)
        if (single && !first.IsDir && !first.IsRemote && !first.InArchive)
            AddChecksumSection(stack, first.FullPath);

        var attrPanel = new StackPanel { Margin = new Thickness(22, 4, 22, 0) };
        attrPanel.Children.Add(Ui.Line(new Thickness(0, 0, 0, 14)));
        var attrRow = new StackPanel { Orientation = Orientation.Horizontal };
        attrRow.Children.Add(new TextBlock { Text = Loc.T("Attributes"), Margin = new Thickness(0, 0, 22, 0), VerticalAlignment = VerticalAlignment.Center }.Brush(TextBlock.ForegroundProperty, "MutedBrush"));
        readOnlyCheck = Ui.Check(Loc.T("Read-only"));
        readOnlyCheck.Margin = new Thickness(0, 0, 22, 0);
        hiddenCheck = Ui.Check(Loc.T("Hidden"));
        ToolTip.SetTip(hiddenCheck, "On Linux a hidden item's name starts with a dot");
        readOnlyCheck.Click += Attr_Click;
        hiddenCheck.Click += Attr_Click;
        attrRow.Children.Add(readOnlyCheck);
        attrRow.Children.Add(hiddenCheck);
        attrPanel.Children.Add(attrRow);
        attrError = new TextBlock { Foreground = new SolidColorBrush(Color.Parse("#F38BA8")), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), IsVisible = false };
        attrPanel.Children.Add(attrError);
        bool noAttrs = remote || items.Any(i => i.IsRecycled);
        attrPanel.IsVisible = !noAttrs;
        stack.Children.Add(attrPanel);
        if (!noAttrs) LoadAttributes();

        // buttons
        var buttons = new DockPanel { Margin = new Thickness(22, 20, 22, 20) };
        var close = Ui.Dlg(Loc.T("Close"));
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(close);
        if (!remote && single)
        {
            var sys = Ui.Dlg(Loc.T("System properties…"));
            ToolTip.SetTip(sys, "Your desktop file manager's Properties dialog");
            sys.HorizontalAlignment = HorizontalAlignment.Left;
            sys.Click += (_, _) => main.ShowSystemProperties(items[0].FullPath);
            buttons.Children.Add(sys);
        }
        stack.Children.Add(buttons);
        SetBody(stack);

        if (needsScan) _ = ScanAsync(fileBytes);
    }

    // ---------- drives ----------
    /// <summary>A mounted drive: label, type, file system and a used / free ring — no file counting.</summary>
    void BuildDrive(Drives.Drive d, TextBox nameBox, TextBlock kind, StackPanel stack)
    {
        string driveKind = d.Optical ? "Optical Drive" : d.Removable ? "Removable Disk" : d.Network ? "Network Drive" : "Local Disk";
        nameBox.Text = d.Name;
        kind.Text = driveKind;

        long total = d.Total, free = d.Free, used = Math.Max(0, total - free);
        AddRow(Loc.T("Type"), driveKind);
        AddRow(Loc.T("File system"), d.Fs);
        if (!string.IsNullOrEmpty(d.Device)) AddRow(Loc.T("Device"), d.Device);
        AddRow(Loc.T("Mount"), d.Mount);

        var drivePanel = new StackPanel { Margin = new Thickness(22, 2, 22, 4) };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };

        var legend = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        legend.Children.Add(LegendRow("AccentBrush", "Used space", used));
        legend.Children.Add(LegendRow("TrackBrush", Loc.T("Free space"), free));
        legend.Children.Add(Ui.Line(new Thickness(0, 6, 0, 10)));
        legend.Children.Add(LegendRow(null, Loc.T("Capacity"), total));
        grid.Children.Add(legend);

        double frac = total > 0 ? (double)used / total : 0;
        var ring = new Grid { Width = 128, Height = 128, Margin = new Thickness(20, 0, 0, 0) };
        ring.Children.Add(RingArc(1.0, "TrackBrush"));
        if (frac > 0) ring.Children.Add(RingArc(Math.Max(frac, 0.005), "AccentBrush"));
        var pct = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        pct.Children.Add(new TextBlock { Text = $"{frac * 100:0}%", FontSize = 22, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
        pct.Children.Add(new TextBlock { Text = Loc.T("used"), HorizontalAlignment = HorizontalAlignment.Center }.Brush(TextBlock.ForegroundProperty, "MutedBrush"));
        ring.Children.Add(pct);
        Grid.SetColumn(ring, 1);
        grid.Children.Add(ring);
        drivePanel.Children.Add(grid);

        var analyze = Ui.Dlg(Loc.T("Analyze disk space"));
        analyze.HorizontalAlignment = HorizontalAlignment.Left;
        analyze.Margin = new Thickness(0, 14, 0, 0);
        analyze.Click += (_, _) => { main.OpenSpace(d.Mount); Close(); };
        drivePanel.Children.Add(analyze);
        stack.Children.Add(drivePanel);

        var buttons = new DockPanel { Margin = new Thickness(22, 20, 22, 20) };
        var close = Ui.Dlg(Loc.T("Close"));
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(close);
        var sys = Ui.Dlg(Loc.T("System properties…"));
        ToolTip.SetTip(sys, "Your desktop file manager's Properties dialog");
        sys.HorizontalAlignment = HorizontalAlignment.Left;
        sys.Click += (_, _) => main.ShowSystemProperties(d.Mount);
        buttons.Children.Add(sys);
        stack.Children.Add(buttons);
        SetBody(stack);
    }

    static Control LegendRow(string swatchKey, string label, long bytes)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var size = new TextBlock { Text = Fmt.Size(bytes), FontWeight = FontWeight.SemiBold, Margin = new Thickness(12, 0, 0, 0) };
        DockPanel.SetDock(size, Dock.Right);
        row.Children.Add(size);
        if (swatchKey != null)
        {
            var sw = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center }
                .Brush(Border.BackgroundProperty, swatchKey);
            row.Children.Add(sw);
        }
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = label });
        text.Children.Add(new TextBlock { Text = $"{bytes:N0} bytes", FontSize = 11.5 }.Brush(TextBlock.ForegroundProperty, "MutedBrush"));
        row.Children.Add(text);
        return row;
    }

    static Control RingArc(double fraction, string brushKey)
    {
        const double size = 128, thick = 18;
        if (fraction >= 0.9999)
            return new Ellipse { Width = size - thick, Height = size - thick, StrokeThickness = thick }.Brush(Shape.StrokeProperty, brushKey);
        return new Arc
        {
            Width = size - thick, Height = size - thick,
            StartAngle = -90, SweepAngle = fraction * 360,
            StrokeThickness = thick, StrokeLineCap = PenLineCap.Round
        }.Brush(Shape.StrokeProperty, brushKey);
    }

    static string Permissions(FileSystemInfo info)
    {
        try
        {
            var m = info.UnixFileMode;
            string Tri(UnixFileMode r, UnixFileMode w, UnixFileMode x) => $"{((m & r) != 0 ? 'r' : '-')}{((m & w) != 0 ? 'w' : '-')}{((m & x) != 0 ? 'x' : '-')}";
            var s = (info is DirectoryInfo ? "d" : "-") + Tri(UnixFileMode.UserRead, UnixFileMode.UserWrite, UnixFileMode.UserExecute)
                    + Tri(UnixFileMode.GroupRead, UnixFileMode.GroupWrite, UnixFileMode.GroupExecute)
                    + Tri(UnixFileMode.OtherRead, UnixFileMode.OtherWrite, UnixFileMode.OtherExecute);
            var you = (m & UnixFileMode.UserWrite) != 0 ? "you can read and change it" : (m & UnixFileMode.UserRead) != 0 ? "read-only for you" : "not readable";
            return $"{s}  ({you})";
        }
        catch { return "—"; }
    }

    void TryAddImageInfo(FileItem f)
    {
        if (!new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".ico", ".jfif" }.Contains(f.Ext)) return;
        var (w, h) = Orbit.Render.Dimensions(f.FullPath);
        if (w > 0) AddRow(Loc.T("Dimensions"), $"{w} × {h} pixels");
    }

    async Task ScanAsync(long baseBytes)
    {
        var ct = cts.Token;
        long bytes = baseBytes, files = items.Count(i => !i.IsDir), folders = 0;
        int skipped = 0;
        var progress = new Progress<(long b, long f, long d)>(p =>
        {
            sizeBox.Text = Bytes(p.b) + "  …";
            containsBox.Text = $"{p.f:N0} files, {p.d:N0} folders  …";
        });
        IProgress<(long, long, long)> report = progress;
        try
        {
            await Task.Run(() =>
            {
                var last = DateTime.UtcNow;
                foreach (var it in items.Where(i => i.IsDir))
                {
                    if (it.IsRemote)
                    {
                        CountRemote(it.FullPath, ref bytes, ref files, ref folders, ct);
                        continue;
                    }
                    // don't follow symlinks into other trees (avoids double counting and loops)
                    var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, ReturnSpecialDirectories = false };
                    foreach (var fsi in new DirectoryInfo(it.FullPath).EnumerateFileSystemInfos("*", opts))
                    {
                        ct.ThrowIfCancellationRequested();
                        if ((fsi.Attributes & FileAttributes.Directory) != 0) folders++;
                        else { files++; try { bytes += ((FileInfo)fsi).Length; } catch { skipped++; } }
                        if ((DateTime.UtcNow - last).TotalMilliseconds > 250) { last = DateTime.UtcNow; report.Report((bytes, files, folders)); }
                    }
                }
            }, ct);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { if (!ct.IsCancellationRequested) containsBox.Text = "Couldn't finish: " + ex.Message; return; }
        if (ct.IsCancellationRequested) return;
        sizeBox.Text = Bytes(bytes);
        containsBox.Text = $"{files:N0} files, {folders:N0} folders" + (skipped > 0 ? $"  ({skipped} couldn't be read)" : "");
    }

    static void CountRemote(string url, ref long bytes, ref long files, ref long folders, CancellationToken ct)
    {
        foreach (var f in Archives.IsArc(url) ? Archives.List(url) : Sftp.List(url))
        {
            ct.ThrowIfCancellationRequested();
            if (f.IsDir) { folders++; CountRemote(f.FullPath, ref bytes, ref files, ref folders, ct); }
            else { files++; bytes += Math.Max(0, f.Size); }
        }
    }

    // ---------- attributes: read-only = no write permission for you; hidden = name starts with a dot ----------
    void LoadAttributes()
    {
        updatingChecks = true;
        try
        {
            readOnlyCheck.IsChecked = Tri(items.Select(i => { try { return (File.GetUnixFileMode(i.FullPath) & UnixFileMode.UserWrite) == 0; } catch { return false; } }));
            hiddenCheck.IsChecked = Tri(items.Select(i => IOPath.GetFileName(i.FullPath).StartsWith('.')));
        }
        finally { updatingChecks = false; }
    }

    static bool? Tri(IEnumerable<bool> values)
    {
        var v = values.Distinct().ToList();
        return v.Count == 1 ? v[0] : null;
    }

    void AddChecksumSection(StackPanel stack, string path)
    {
        var panel = new StackPanel { Margin = new Thickness(22, 4, 22, 6), Spacing = 7 };
        panel.Children.Add(Ui.Line(new Thickness(0, 0, 0, 8)));

        var hdr = new DockPanel();
        var calcBtn = Ui.Dlg(Loc.T("Calculate SHA-256"));
        calcBtn.MinWidth = 0; calcBtn.Padding = new Thickness(10, 4);
        var copyBtn = Ui.Dlg(Loc.T("Copy"));
        copyBtn.MinWidth = 0; copyBtn.Padding = new Thickness(10, 4);
        copyBtn.IsVisible = false;
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { copyBtn, calcBtn } };
        DockPanel.SetDock(btns, Dock.Right);
        hdr.Children.Add(btns);
        hdr.Children.Add(new TextBlock { Text = "SHA-256", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Medium }.Brush(TextBlock.ForegroundProperty, "MutedBrush"));
        panel.Children.Add(hdr);

        var hashBox = new TextBox
        {
            Classes = { "val" },
            FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            FontSize = 11.5,
            Margin = new Thickness(0),
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap,
        };
        panel.Children.Add(hashBox);

        var verifyBox = Ui.Field("");
        verifyBox.PlaceholderText = Loc.T("Paste SHA-256 hash to verify…");
        verifyBox.Height = 30;
        verifyBox.FontSize = 11.5;
        verifyBox.FontFamily = (FontFamily)Application.Current.FindResource("MonoFont");
        var verifyStatus = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        panel.Children.Add(verifyBox);
        panel.Children.Add(verifyStatus);

        string computedHash = null;
        string expectedFromFile = TryReadExpectedSha256(path, out var shaSource);
        if (expectedFromFile != null)
        {
            verifyBox.Text = expectedFromFile;
            verifyStatus.Text = string.Format(Loc.T("Loaded checksum from {0}"), System.IO.Path.GetFileName(shaSource));
            verifyStatus.Brush(TextBlock.ForegroundProperty, "MutedBrush");
            verifyStatus.IsVisible = true;
        }

        void UpdateVerify()
        {
            if (computedHash == null) return;
            var expect = NormalizeHash(verifyBox.Text);
            if (expect.Length == 0) { verifyStatus.IsVisible = false; return; }
            bool match = string.Equals(computedHash, expect, StringComparison.OrdinalIgnoreCase);
            verifyStatus.Text = match ? "✓ " + Loc.T("SHA-256 matches") : "✕ " + Loc.T("SHA-256 mismatch!");
            verifyStatus.Foreground = new SolidColorBrush(Color.Parse(match ? "#A6E3A1" : "#F38BA8"));
            verifyStatus.IsVisible = true;
        }

        verifyBox.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) UpdateVerify(); };
        copyBtn.Click += async (_, _) =>
        {
            if (computedHash == null || TopLevel.GetTopLevel(this)?.Clipboard is not { } cb) return;
            await cb.SetTextAsync(computedHash);
            copyBtn.Content = Loc.T("Copied");
        };

        async void Calculate()
        {
            calcBtn.IsEnabled = false;
            hashBox.IsVisible = true;
            hashBox.Text = Loc.T("Calculating…");
            try
            {
                computedHash = await Task.Run(() => DuplicateWindow.ComputeSha256(path, cts.Token), cts.Token);
                hashBox.Text = computedHash;
                copyBtn.IsVisible = true;
                calcBtn.Content = Loc.T("Recalculate");
                UpdateVerify();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { hashBox.Text = ex.Message; }
            finally { calcBtn.IsEnabled = true; }
        }
        calcBtn.Click += (_, _) => Calculate();
        if (expectedFromFile != null) Opened += (_, _) => Calculate();

        // Also handle clicking a .sha256 file itself: offer one-click verification of referenced file
        if (path.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".sha256sum", StringComparison.OrdinalIgnoreCase))
        {
            var target = TryReadSha256FileTarget(path, out var expectedHash);
            if (target != null && expectedHash != null)
            {
                var sideInfo = Ui.Sub(string.Format(Loc.T("Verifies: {0}"), System.IO.Path.GetFileName(target)));
                panel.Children.Insert(1, sideInfo);
                verifyBox.Text = expectedHash;
                Opened += async (_, _) =>
                {
                    if (!File.Exists(target))
                    {
                        verifyStatus.Text = Loc.T("Target file not found");
                        verifyStatus.Foreground = new SolidColorBrush(Color.Parse("#F38BA8"));
                        verifyStatus.IsVisible = true;
                        return;
                    }
                    try
                    {
                        var actual = await Task.Run(() => DuplicateWindow.ComputeSha256(target, cts.Token), cts.Token);
                        bool ok = string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase);
                        verifyStatus.Text = ok ? "✓ " + Loc.T("Referenced file matches SHA-256") : "✕ " + Loc.T("Referenced file mismatch!");
                        verifyStatus.Foreground = new SolidColorBrush(Color.Parse(ok ? "#A6E3A1" : "#F38BA8"));
                        verifyStatus.IsVisible = true;
                    }
                    catch { }
                };
            }
        }
        stack.Children.Add(panel);
    }

    static string NormalizeHash(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var tok = s.Trim().Split(new[] { ' ', '\t', '*' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return tok.Length == 64 && tok.All(Uri.IsHexDigit) ? tok.ToLowerInvariant() : "";
    }

    static string TryReadExpectedSha256(string filePath, out string sourceFile)
    {
        sourceFile = null;
        var sidecar = filePath + ".sha256";
        if (File.Exists(sidecar))
        {
            try
            {
                var h = NormalizeHash(File.ReadAllText(sidecar));
                if (h.Length == 64) { sourceFile = sidecar; return h; }
            }
            catch { }
        }
        var name = System.IO.Path.GetFileName(filePath);
        var dir = System.IO.Path.GetDirectoryName(filePath);
        if (dir == null) return null;
        foreach (var sums in new[] { System.IO.Path.Combine(dir, "SHA256SUMS"), System.IO.Path.Combine(dir, "SHA256SUMS.txt") })
        {
            if (!File.Exists(sums)) continue;
            try
            {
                foreach (var line in File.ReadAllLines(sums))
                {
                    var parts = line.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2 && string.Equals(parts[^1].TrimStart('*'), name, StringComparison.Ordinal))
                    {
                        var h = NormalizeHash(parts[0]);
                        if (h.Length == 64) { sourceFile = sums; return h; }
                    }
                }
            }
            catch { }
        }
        return null;
    }

    static string TryReadSha256FileTarget(string shaPath, out string expectedHash)
    {
        expectedHash = null;
        try
        {
            var line = File.ReadLines(shaPath).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
            if (line == null) return null;
            var parts = line.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var h = NormalizeHash(parts[0]);
            if (h.Length != 64) return null;
            expectedHash = h;
            var dir = System.IO.Path.GetDirectoryName(shaPath)!;
            if (parts.Length >= 2) return System.IO.Path.Combine(dir, parts[^1].TrimStart('*'));
            if (shaPath.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                return shaPath[..^7];
        }
        catch { }
        return null;
    }

    void Attr_Click(object sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (updatingChecks) return;
        var box = (CheckBox)sender;
        bool on = box.IsChecked == true; // a mixed state turns on with the first click
        var errors = new List<string>();
        for (int k = 0; k < items.Count; k++)
        {
            var it = items[k];
            try
            {
                if (ReferenceEquals(box, readOnlyCheck))
                {
                    var m = File.GetUnixFileMode(it.FullPath);
                    var w = UnixFileMode.UserWrite | UnixFileMode.GroupWrite;
                    File.SetUnixFileMode(it.FullPath, on ? m & ~(w | UnixFileMode.OtherWrite) : m | UnixFileMode.UserWrite);
                }
                else
                {
                    var dir = IOPath.GetDirectoryName(it.FullPath)!;
                    var name = IOPath.GetFileName(it.FullPath);
                    var newName = on ? (name.StartsWith('.') ? name : "." + name) : name.TrimStart('.');
                    if (newName.Length == 0 || newName == name) continue;
                    var dest = IOPath.Combine(dir, newName);
                    if (File.Exists(dest) || Directory.Exists(dest)) { errors.Add($"{name}: “{newName}” already exists"); continue; }
                    if (Directory.Exists(it.FullPath) && !it.IsLink) Directory.Move(it.FullPath, dest); else File.Move(it.FullPath, dest);
                    it.Rebase(newName, dest);
                }
            }
            catch (Exception ex) { errors.Add($"{it.Name}: {ex.Message}"); }
        }
        attrError.Text = string.Join("\n", errors.Take(3));
        attrError.IsVisible = errors.Count > 0;
        LoadAttributes();
        main.AfterAttributesChanged();
    }
}
