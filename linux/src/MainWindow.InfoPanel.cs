using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Orbit;

/// <summary>Dolphin-style tile zoom ("Vergrößerung") and the right-hand information panel (F11).</summary>
public partial class MainWindow
{
    // ======================= tile zoom =======================
    double tileZoom = 1, tileW = 118, tileH = 126;
    bool zoomSync;

    void InitZoom()
    {
        tileZoom = Math.Clamp(S.IconZoom <= 0 ? 1 : S.IconZoom, 0.6, 2.0);
        zoomSync = true;
        ZoomSlider.Value = tileZoom;
        zoomSync = false;
        ZoomSlider.ValueChanged += z => { if (!zoomSync) SetTileZoom(z, true); };
        ApplyTileZoom();
        // the wrap panel is created with the template — re-apply when it shows up
        GridList.LayoutUpdated += (_, _) =>
        {
            if (GridList.ItemsPanelRoot is VirtualizingWrapPanel vp && Math.Abs(vp.ItemWidth - tileW) > 0.5)
            {
                vp.ItemWidth = tileW;
                vp.ItemHeight = tileH;
            }
        };
        ApplyZoomVisibility();
    }

    /// <summary>Translates the zoom factor into tile/icon/font sizes (1.0 = the shipped 118×126 tile with a 64 px icon).</summary>
    void ApplyTileZoom()
    {
        double z = tileZoom;
        double icon = Math.Round(64 * z);
        double font = Math.Round(12.5 * (0.9 + 0.1 * z) * 2) / 2;
        double line = Math.Round(font * 1.36);
        tileW = Math.Max(96, Math.Round(icon * 1.844));
        tileH = icon + 6 + 2 * line + 22;
        var res = Application.Current!.Resources;
        res["TileIconSize"] = icon;
        res["TileNameFont"] = font;
        res["TileLineHeight"] = line;
        // the Miller columns stretch with the same zoom factor (rows, current column, preview column)
        res["ColumnsWidth"] = Math.Max(170, Math.Round(290 * z));
        res["ColumnsPreviewWidth"] = Math.Max(220, Math.Round(340 * z));
        res["ColumnsIconSize"] = Math.Max(12, Math.Round(16 * Math.Min(1.7, z)));
        res["ColumnsRowFont"] = Math.Round(12.5 * (0.9 + 0.1 * z) * 2) / 2;
        // details and tree rows scale as well
        res["RowIconSize"] = Math.Max(14, Math.Round(16 * Math.Min(1.8, z)));
        res["RowFont"] = font;
        if (S.ViewMode == "columns") Dispatcher.UIThread.Post(BuildAncestorColumns, DispatcherPriority.Background);
        if (GridList.ItemsPanelRoot is VirtualizingWrapPanel vp)
        {
            vp.ItemWidth = tileW;
            vp.ItemHeight = tileH;
        }
        GridList.InvalidateMeasure();
    }

    void SetTileZoom(double z, bool save)
    {
        z = Math.Clamp(Math.Round(z, 3), 0.6, 2.0);
        if (Math.Abs(z - tileZoom) < 0.001) return;
        tileZoom = z;
        zoomSync = true;
        ZoomSlider.Value = z;
        zoomSync = false;
        ApplyTileZoom();
        if (save) { S.IconZoom = z; SaveSoon(); }
    }

    void GridList_ZoomWheel(object sender, PointerWheelEventArgs e)
    {
        if ((e.KeyModifiers & KeyModifiers.Control) == 0) return;
        e.Handled = true;
        SetTileZoom(tileZoom + (e.Delta.Y > 0 ? 0.05 : -0.05), true);
    }

    void ApplyZoomVisibility()
    {
        if (ZoomBox != null) ZoomBox.IsVisible = true; // zoom works in every view now
    }

    /// <summary>Width of an ancestor column in the Miller columns view (follows the tile zoom).</summary>
    double ColAncestorWidth() => Math.Max(150, Math.Round(230 * tileZoom));

    /// <summary>Shift + wheel (or wheel over the gaps/preview) pans the Miller columns horizontally.</summary>
    void ColumnsScroll_Wheel(object sender, PointerWheelEventArgs e)
    {
        if ((e.KeyModifiers & KeyModifiers.Control) != 0) return; // Ctrl+wheel zooms (handled by the list)
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        bool overList = FindAncestor<Avalonia.Controls.ListBox>(e.Source) != null;
        if (!shift && overList) return; // plain wheel over a list scrolls that list vertically
        double d = Math.Abs(e.Delta.Y) > 0.01 ? e.Delta.Y : e.Delta.X;
        if (Math.Abs(d) < 0.01) return;
        e.Handled = true;
        var max = Math.Max(0, ColumnsScroll.Extent.Width - ColumnsScroll.Viewport.Width);
        ColumnsScroll.Offset = new Vector(Math.Clamp(ColumnsScroll.Offset.X - d * 110, 0, max), ColumnsScroll.Offset.Y);
    }

    // ======================= information panel =======================
    bool infoOpen;
    CancellationTokenSource infoCts, selCts;

    void InitInfoPanel()
    {
        infoOpen = S.InfoPanel;
        InfoPanel.IsVisible = InfoResizeGrip.IsVisible = infoOpen;
        ContentHost.SizeChanged += (_, _) => ApplyInfoPanelWidth();
        ApplyInfoPanelWidth();
        if (InfoBtn != null) InfoBtn.IsChecked = infoOpen;
        UpdateInfoPanel();
    }

    void ToggleInfoPanel() => SetInfoPanel(!infoOpen);

    void InfoBtn_Click(object sender, RoutedEventArgs e) => SetInfoPanel(InfoBtn.IsChecked == true);

    void InfoPanelClose_Click(object sender, RoutedEventArgs e) => SetInfoPanel(false);

    internal void SetSumFolderSizes(bool on)
    {
        S.SumFolderSizes = on;
        SaveSoon();
        UpdateSelText();
    }

    internal void SetInfoPanel(bool open)
    {
        infoOpen = open;
        InfoPanel.IsVisible = InfoResizeGrip.IsVisible = open;
        ApplyInfoPanelWidth();
        if (InfoBtn != null && InfoBtn.IsChecked != open) InfoBtn.IsChecked = open;
        S.InfoPanel = open;
        SaveSoon();
        UpdateInfoPanel();
    }

    double MaxInfoPanelWidth => Math.Clamp(ContentHost.Bounds.Width - 240, 220, 720);

    void ApplyInfoPanelWidth()
    {
        var preferred = double.IsFinite(S.InfoPanelWidth) ? S.InfoPanelWidth : 300;
        var width = Math.Clamp(preferred, 220, MaxInfoPanelWidth);
        InfoPanel.Width = width;
        InfoPreviewBox.Height = Math.Round(width * 190 / 300);
    }

    double infoResizeStartX, infoResizeStartWidth;

    void InfoResize_Pressed(object sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(InfoResizeGrip).Properties.IsLeftButtonPressed) return;
        infoResizeStartX = e.GetPosition(ContentHost).X;
        infoResizeStartWidth = InfoPanel.Width;
        e.Pointer.Capture(InfoResizeGrip);
        e.Handled = true;
    }

    void InfoResize_Moved(object sender, PointerEventArgs e)
    {
        if (e.Pointer.Captured != InfoResizeGrip) return;
        S.InfoPanelWidth = Math.Clamp(infoResizeStartWidth + infoResizeStartX - e.GetPosition(ContentHost).X,
            220, MaxInfoPanelWidth);
        ApplyInfoPanelWidth();
        SaveSoon();
        e.Handled = true;
    }

    void InfoResize_Released(object sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured != InfoResizeGrip) return;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    void AddInfoRow(string label, string value, bool mono = false)
    {
        if (string.IsNullOrEmpty(value)) return;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0) };
        var lab = new TextBlock
        {
            Text = label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Top,
            Foreground = Application.Current!.TryFindResource("MutedBrush", out var mb) ? mb as IBrush : null
        };
        var val = new TextBlock { Text = value, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 0, 0, 0) };
        if (mono) val.FontFamily = new FontFamily("monospace");
        Grid.SetColumn(val, 1);
        grid.Children.Add(lab);
        grid.Children.Add(val);
        InfoRows.Children.Add(grid);
    }

    (string path, DateTime modified, long size)? infoKey;
    string infoPath;
    bool infoBusy, infoChanged;

    void UpdateInfoPanel()
    {
        var sel = infoOpen ? Selected() : new List<FileItem>();
        (string path, DateTime modified, long size)? key = sel.Count == 1 ? (sel[0].FullPath, sel[0].Modified, sel[0].Size) : null;
        // a refresh of the list must not start reading the same item over and over
        if (key != null && infoBusy && key.Value.path == infoPath) { infoChanged |= key != infoKey; return; }
        if (key != null && key == infoKey) return;
        infoKey = key;
        infoPath = key?.path;
        infoBusy = infoChanged = false;
        infoCts?.Cancel();
        InfoCadView.SetMesh(null);
        InfoCadView.IsVisible = false;
        InfoImage.IsVisible = true;
        if (!infoOpen) return;
        var cts = infoCts = new CancellationTokenSource();
        InfoRows.Children.Clear();
        InfoImage.Source = null;
        InfoHint.IsVisible = false;
        InfoHint.Text = "";
        if (sel.Count == 0)
        {
            InfoName.Text = Loc.T("Nothing selected");
            InfoHint.Text = Loc.T("Select a file or folder to see its details here.");
            InfoHint.IsVisible = true;
            return;
        }
        if (sel.Count > 1)
        {
            InfoName.Text = string.Format(Loc.T("{0} selected"), sel.Count.ToString("N0"));
            long total = 0, folders = 0;
            foreach (var f in sel) { if (f.IsDir) folders++; else total += f.Size; }
            AddInfoRow(Loc.T("Folders"), folders.ToString("N0"));
            AddInfoRow(Loc.T("Files"), (sel.Count - folders).ToString("N0"));
            AddInfoRow(Loc.T("Size"), total > 0 ? Fmt.Size(total) : "");
            return;
        }
        var it = sel[0];
        InfoName.Text = it.Name;
        var kind = it.IsDir ? Loc.T("Folder") : (string.IsNullOrWhiteSpace(it.TypeName) ? Loc.T("File") : it.TypeName);
        AddInfoRow(Loc.T("Kind"), kind);
        if (!it.IsDir) AddInfoRow(Loc.T("Size"), Fmt.Size(it.Size));
        if (it.Modified.Year > 1700) AddInfoRow(Loc.T("Modified"), it.Modified.ToString("g", CultureInfo.CurrentCulture));
        try
        {
            var parent = Path.GetDirectoryName(it.FullPath);
            if (!string.IsNullOrEmpty(parent)) AddInfoRow(Loc.T("Location"), parent);
        }
        catch { }
        _ = Load();

        async Task Load()
        {
            infoBusy = true;
            await LoadInfoDetails(it, cts.Token);
            if (!ReferenceEquals(infoCts, cts) || cts.IsCancellationRequested) return;
            infoBusy = false;
            if (infoChanged) UpdateInfoPanel();
        }
    }

    async Task LoadInfoDetails(FileItem f, CancellationToken ct)
    {
        try
        {
            if (f.IsDir)
            {
                if (global::Orbit.Drives.IsOrbitRcloneMount(f.FullPath))
                {
                    InfoImage.Source = f.LargeIcon;
                    InfoHint.Text = Loc.T("Folder size skipped on cloud mounts.");
                    InfoHint.IsVisible = true;
                    return;
                }
                if (!await Task.Run(() => Directory.Exists(f.FullPath), ct)) { InfoImage.Source = f.LargeIcon; return; }
                InfoHint.Text = Loc.T("Counting files and size…");
                InfoHint.IsVisible = true;
                var scan = await Task.Run(() => ScanFolder(f.FullPath, ct, 5000), ct);
                if (ct.IsCancellationRequested) return;
                InfoImage.Source = f.LargeIcon;
                AddInfoRow(Loc.T("Folders"), scan.dirs.ToString("N0"));
                AddInfoRow(Loc.T("Files"), scan.files.ToString("N0"));
                AddInfoRow(Loc.T("Size"), Fmt.Size(scan.bytes));
                InfoHint.Text = Loc.T("Stopped after 5 s — the numbers are partial.");
                InfoHint.IsVisible = !scan.complete;
                return;
            }
            if (!f.IsRemote && !f.InArchive && CadPreviewMesh.Supports(f.FullPath))
            {
                InfoImage.Source = f.LargeIcon;
                InfoHint.Text = Loc.T("Loading 3D preview…");
                InfoHint.IsVisible = true;
                try
                {
                    var mesh = await Task.Run(() => CadPreviewView.Normalize(CadPreviewMesh.Load(f.FullPath, ct), ct), ct);
                    if (ct.IsCancellationRequested) return;
                    if (mesh.Length > 0)
                    {
                        InfoCadView.SetMesh(mesh);
                        InfoCadView.IsVisible = true;
                        InfoImage.IsVisible = false;
                        InfoHint.Text = Loc.T("Drag to rotate · Scroll to zoom · Double-click to reset");
                    }
                    else InfoHint.Text = Loc.T("Interactive 3D preview unavailable");
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    InfoHint.Text = Loc.T("Interactive 3D preview unavailable");
                }
                return;
            }
            var extra = await Task.Run(() => BuildExtra(f, ct), ct);
            if (ct.IsCancellationRequested) return;
            foreach (var (label, value) in extra.Rows) AddInfoRow(label, value);
            InfoImage.Source = (IImage)extra.Bitmap ?? f.LargeIcon;
            if (!string.IsNullOrEmpty(extra.Hint)) { InfoHint.Text = extra.Hint; InfoHint.IsVisible = true; }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    sealed class InfoExtra
    {
        public List<(string label, string value)> Rows = new();
        public Bitmap Bitmap;
        public string Hint = "";
    }

    InfoExtra BuildExtra(FileItem f, CancellationToken ct)
    {
        var ex = new InfoExtra();
        var path = f.FullPath;
        string mime = "";
        try { mime = Mime.ForName(path) ?? ""; } catch { }
        if (!File.Exists(path)) return ex;
        if (mime.StartsWith("image/", StringComparison.Ordinal))
        {
            var (w, h) = Orbit.Render.Dimensions(path);
            if (w > 0) ex.Rows.Add((Loc.T("Dimensions"), $"{w} × {h}"));
            if (w * (long)h > 40_000_000L)
                ex.Rows.Add((Loc.T("Megapixels"), ((w * (long)h) / 1_000_000.0).ToString("0.0", CultureInfo.CurrentCulture) + " MP"));
            ct.ThrowIfCancellationRequested();
            foreach (var (label, value) in ReadExif(path)) ex.Rows.Add((label, value));
            ct.ThrowIfCancellationRequested();
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                ex.Bitmap = Orbit.Render.Fit(fs, 560) ?? new Bitmap(fs);
            }
            catch { }
            return ex;
        }
        if (mime.StartsWith("video/", StringComparison.Ordinal) || mime.StartsWith("audio/", StringComparison.Ordinal))
        {
            var (w, h, dur) = ProbeMedia(path);
            if (w > 0) ex.Rows.Add((Loc.T("Resolution"), $"{w} × {h}"));
            if (dur > 0) ex.Rows.Add((Loc.T("Duration"), FormatDuration(dur)));
            return ex;
        }
        return ex;
    }

    static string FormatDuration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    /// <summary>Width, height and duration of a video/audio file via ffprobe (0 when unknown).</summary>
    static (int w, int h, double dur) ProbeMedia(string path)
    {
        int w = 0, h = 0;
        double dur = 0;
        try
        {
            var exe = IconService.Which("ffprobe");
            if (exe == null) return (0, 0, 0);
            var bytes = IconService.RunBytes(exe, new[]
            {
                "-v", "error", "-select_streams", "v:0",
                "-show_entries", "stream=width,height:format=duration",
                "-of", "default=noprint_wrappers=1", path
            }, 6000);
            if (bytes == null) return (0, 0, 0);
            foreach (var line in System.Text.Encoding.UTF8.GetString(bytes).Split('\n'))
            {
                var i = line.IndexOf('=');
                if (i <= 0) continue;
                var k = line[..i].Trim();
                var v = line[(i + 1)..].Trim();
                if (k == "width") int.TryParse(v, out w);
                else if (k == "height") int.TryParse(v, out h);
                else if (k == "duration") double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out dur);
            }
        }
        catch { }
        return (w, h, dur);
    }

    /// <summary>Camera and exposure data from the picture's EXIF block, read with ImageMagick.</summary>
    static IEnumerable<(string label, string value)> ReadExif(string path)
    {
        string raw = null;
        try
        {
            var magic = IconService.Which("magick");
            var bytes = magic != null
                ? IconService.RunBytes(magic, new[]
                {
                    "identify", "-format",
                    "%[EXIF:Make]|%[EXIF:Model]|%[EXIF:DateTimeOriginal]|%[EXIF:FNumber]|%[EXIF:ExposureTime]|%[EXIF:ISOSpeedRatings]|%[EXIF:FocalLength]|%[EXIF:PhotographicSensitivity]",
                    path + "[0]"
                }, 5000)
                : null;
            if (bytes == null || bytes.Length == 0) yield break;
            raw = System.Text.Encoding.UTF8.GetString(bytes).Trim();
        }
        catch { yield break; }
        var parts = raw.Split('|');
        string P(int i) => i < parts.Length ? parts[i].Trim() : "";
        var make = P(0);
        var model = P(1);
        var camera = (make.Length > 0 && model.StartsWith(make, StringComparison.OrdinalIgnoreCase)) ? model : (make + " " + model).Trim();
        if (camera.Length > 0) yield return (Loc.T("Camera"), camera);
        var taken = P(2);
        if (taken.Length > 0)
        {
            taken = taken.Replace(':', '-').Replace(" ", " ").Trim();
            yield return (Loc.T("Taken"), taken);
        }
        var lens = new List<string>();
        // stored as fractions (28/10, 10/1250)
        static double Value(string s)
        {
            var f = s.Split('/');
            if (!double.TryParse(f[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return 0;
            return f.Length < 2 ? n : double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d != 0 ? n / d : 0;
        }
        static string Short(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        var focal = Value(P(6));
        if (focal > 0) lens.Add(Short(focal) + " mm");
        var fnum = Value(P(3));
        if (fnum > 0) lens.Add("f/" + Short(fnum));
        var exp = Value(P(4));
        if (exp > 0) lens.Add(exp < 0.3 ? $"1/{Math.Round(1 / exp)} s" : Short(exp) + " s");
        var iso = P(5).Length > 0 ? P(5) : P(7); // ImageMagick 7 uses the tag's newer name
        if (iso.Length > 0) lens.Add("ISO " + iso);
        if (lens.Count > 0) yield return (Loc.T("Exposure"), string.Join("  ·  ", lens));
    }

    /// <summary>Recursive file/folder count and byte sum; budgetMs stops early (complete=false) so remote trees stay bearable.</summary>
    internal static (long dirs, long files, long bytes, bool complete) ScanFolder(string root, CancellationToken ct, int budgetMs)
    {
        long dirs = 0, files = 0, bytes = 0;
        bool complete = true;
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = 0,
            ReturnSpecialDirectories = false, BufferSize = 64 * 1024
        };
        var sw = Stopwatch.StartNew();
        var stack = new Stack<string>();
        stack.Push(root);
        int seen = 0;
        while (stack.Count > 0 && complete)
        {
            ct.ThrowIfCancellationRequested();
            if (budgetMs > 0 && sw.ElapsedMilliseconds > budgetMs) { complete = false; break; }
            var dir = stack.Pop();
            FileSystemEnumerable<(string name, bool isDir, bool link, long len)> en;
            try
            {
                en = new FileSystemEnumerable<(string, bool, bool, long)>(dir,
                    (ref FileSystemEntry e) => (e.FileName.ToString(), e.IsDirectory,
                        e.IsDirectory && (e.Attributes & FileAttributes.ReparsePoint) != 0,
                        e.IsDirectory ? 0 : e.Length), opts);
            }
            catch { continue; }
            try
            {
                foreach (var (name, isDir, link, len) in en)
                {
                    if ((++seen & 63) == 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (budgetMs > 0 && sw.ElapsedMilliseconds > budgetMs) { complete = false; break; }
                    }
                    if (isDir) { dirs++; if (!link) stack.Push(Path.Combine(dir, name)); }
                    else { files++; bytes += len; }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        return (dirs, files, bytes, complete);
    }
}
