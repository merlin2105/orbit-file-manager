using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using IOPath = System.IO.Path;

namespace Orbit;

public sealed record ListRow(string Name, string Size, string Extra, IImage Icon);

/// <summary>Quick preview: press Space on a file to look inside it without opening an app.</summary>
public partial class MainWindow
{
    bool previewOpen;
    FileItem previewItem;
    string previewLocalPath;
    CancellationTokenSource previewCts;
    DispatcherTimer mediaTimer;
    bool mediaPlaying, seekFromCode;
    IMediaPreviewPlayer player;
    WriteableBitmap videoBitmap;
    byte[] videoFrameBuf;
    readonly object videoFrameLock = new();
    int videoFramePosted;
    string pdfPath;
    int pdfTotalPages, pdfCurrentPage;
    readonly Dictionary<int, Bitmap> pdfCache = new();
    CancellationTokenSource pdfPageCts;

    static readonly HashSet<string> TextExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".log", ".json", ".jsonc", ".xml", ".xaml", ".axaml", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf",
        ".csv", ".tsv", ".js", ".mjs", ".cjs", ".ts", ".tsx", ".jsx", ".py", ".cs", ".csproj", ".sln", ".props", ".targets", ".cpp",
        ".cc", ".c", ".h", ".hpp", ".java", ".kt", ".go", ".rs", ".rb", ".php", ".swift", ".dart", ".lua", ".r", ".sh", ".bash",
        ".zsh", ".fish", ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".html", ".htm", ".css", ".scss", ".sass", ".less", ".vue", ".svelte",
        ".sql", ".gitignore", ".gitattributes", ".gitconfig", ".editorconfig", ".env", ".properties", ".gradle", ".srt", ".vtt",
        ".svg", ".manifest", ".reg", ".nfo", ".diff", ".patch", ".tex", ".rst", ".adoc", ".lock", ".desktop", ".service", ".timer",
        ".rules", ".nix", ".cmake", ".mk", ".pkgbuild"
    };
    static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".jfif", ".png", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".webp", ".heic", ".heif", ".avif", ".wbmp" };
    static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm", ".mpg", ".mpeg", ".3gp", ".flv", ".ogv" };
    static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".wma", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".aiff", ".mid" };

    const long MaxRemotePreview = 64L * 1024 * 1024;
    const int MaxTextBytes = 1024 * 1024;

    void WirePreview()
    {
        PvSeek.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty && !seekFromCode && player != null)
            {
                player.Seek(PvSeek.Value);
                PvTime.Text = $"{FormatTime(TimeSpan.FromSeconds(PvSeek.Value))} / {FormatTime(TimeSpan.FromSeconds(player.State.dur))}";
            }
        };
    }

    // =====================================================================
    // Open / close
    // =====================================================================
    void TogglePreview()
    {
        if (previewOpen) ClosePreview();
        else OpenPreview();
    }

    void OpenPreview()
    {
        var list = ActiveList;
        var f = list.SelectedItem as FileItem;
        if (FocusManager?.GetFocusedElement() is ListBoxItem lbi && lbi.DataContext is FileItem focused && list.SelectedItems.Contains(focused)) f = focused;
        if (f == null) { Toast(Loc.T("Select a file, then press Space to preview it")); return; }
        previewOpen = true;
        PreviewOverlay.IsVisible = true;
        ShowPreview(f);
    }

    void ClosePreview()
    {
        if (!previewOpen) return;
        previewOpen = false;
        previewCts?.Cancel();
        StopMedia();
        PreviewOverlay.IsVisible = false;
        previewItem = null;
        FocusList();
    }

    void PvClose_Click(object sender, RoutedEventArgs e) => ClosePreview();

    void PvOpen_Click(object sender, RoutedEventArgs e)
    {
        var f = previewItem;
        if (f == null) return;
        ClosePreview();
        OpenItems(new List<FileItem> { f });
    }

    void PvOpenWith_Click(object sender, RoutedEventArgs e)
    {
        var path = previewLocalPath ?? previewItem?.FullPath;
        if (path != null && !IsRemote(path) && File.Exists(path)) OpenWith(path);
    }

    /// <summary>Follow the selection while the preview is open (arrow keys in the list).</summary>
    void PreviewFollowSelection()
    {
        if (!previewOpen) return;
        if (ActiveList.SelectedItem is FileItem f && !ReferenceEquals(f, previewItem)) ShowPreview(f);
    }

    // =====================================================================
    // Rendering
    // =====================================================================
    void ResetPreviewViews()
    {
        StopMedia();
        pdfPageCts?.Cancel();
        foreach (var b in pdfCache.Values) { try { b.Dispose(); } catch { } }
        pdfCache.Clear();
        pdfPath = null; pdfTotalPages = 0; pdfCurrentPage = 0;
        PvImage.Source = null;
        PvText.Text = "";
        PvCodeText.Inlines?.Clear();
        PvCodeLines.Text = "";
        PvPagesPanel.Children.Clear();
        PvListBox.ItemsSource = null;
        PvInfoImage.Source = null;
        PvPoster.Source = null;
        PvVideo.Source = null;
        PvNote.Text = "";
        foreach (var el in new Control[] { PvImage, PvText, PvCodeScroll, PvMediaHost, PvPages, PvList, PvInfo, PvMediaBar, PvPdfBar, PvImgBar, PvAudioGlyph, PvPoster, PvVideo })
            el.IsVisible = false;
        PvLoading.IsVisible = true;
    }

    void Show(Control el)
    {
        PvLoading.IsVisible = false;
        el.IsVisible = true;
    }

    async void ShowPreview(FileItem f)
    {
        previewCts?.Cancel();
        var cts = new CancellationTokenSource();
        previewCts = cts;
        var ct = cts.Token;
        previewItem = f;
        previewLocalPath = null;
        ResetPreviewViews();

        PvName.Text = f.Name;
        var meta = new List<string> { f.TypeName };
        if (!f.IsDir) meta.Add(f.SizeText);
        if (f.ModifiedText.Length > 0) meta.Add("Modified " + f.ModifiedText);
        if (f.IsRemote && !f.InArchive) meta.Add(Sftp.Parse(f.FullPath).Host);
        PvMeta.Text = string.Join("  ·  ", meta.Where(m => !string.IsNullOrEmpty(m)));
        PvIcon.Bind(Image.SourceProperty, new Avalonia.Data.Binding(nameof(FileItem.LargeIcon)) { Source = f });
        PvOpenBtn.Content = f.IsDir ? "Open folder" : Loc.T("Open");

        try
        {
            if (f.IsDir) { await PreviewFolder(f, ct); return; }

            var ext = f.Ext;
            string local = f.FullPath;
            if (f.IsRemote && !f.InArchive)
            {
                if (f.Size > MaxRemotePreview)
                {
                    ShowInfo(null, $"This file is {f.SizeText} — too large to preview from the server.\nUse Download, then open it.");
                    return;
                }
                local = Sftp.TempPathFor(f.FullPath);
                var url = f.FullPath;
                await Task.Run(() => Sftp.Download(url, local), ct);
                if (ct.IsCancellationRequested) return;
            }
            if (f.InArchive)
            {
                var url = f.FullPath;
                local = (await Task.Run(() => Archives.ExtractToTemp(new[] { url }), ct)).FirstOrDefault() ?? local;
                if (ct.IsCancellationRequested) return;
            }
            previewLocalPath = local;

            if (ImageExts.Contains(ext)) await PreviewImage(local, ct);
            else if (VideoExts.Contains(ext) || AudioExts.Contains(ext)) await PreviewMedia(local, AudioExts.Contains(ext), ct);
            else if (ext == ".pdf") await PreviewPdf(local, ct);
            else if (ext is ".zip" or ".jar" or ".nupkg" or ".apk" or ".whl" or ".cbz" or ".vsix" or ".xpi") await PreviewZip(local, ct);
            else if (TextExts.Contains(ext) || await LooksLikeText(local, f.Size, ct)) await PreviewText(local, ct);
            else await PreviewFallback(f, local, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            var msg = f.IsRemote ? Sftp.Describe(ex) : ex.Message;
            try { await PreviewFallback(f, previewLocalPath ?? f.FullPath, ct, "Couldn't preview this file: " + msg); }
            catch { ShowInfo(null, "Couldn't preview this file: " + msg); }
        }
    }

    void ShowInfo(IImage img, string text)
    {
        PvInfoImage.Source = img ?? previewItem?.LargeIcon;
        PvInfoImage.IsVisible = PvInfoImage.Source != null;
        PvInfoText.Text = text;
        Show(PvInfo);
    }

    // ---------- images ----------
    async Task PreviewImage(string path, CancellationToken ct)
    {
        var (img, w, h) = await Task.Run(() =>
        {
            var (pw, ph) = Orbit.Render.Dimensions(path);
            Bitmap bmp = null;
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                bmp = Orbit.Render.Fit(fs, 2600); // keep huge photos light on memory
            }
            catch { }
            if (bmp == null)
            {
                // HEIC / AVIF and other formats Skia can't read: let ffmpeg decode them
                var ff = Converter.FindFfmpeg();
                var png = ff == null ? null : IconService.RunBytes(ff, new[] { "-v", "error", "-i", path, "-frames:v", "1", "-vf", "scale='min(2600,iw)':-2", "-f", "image2pipe", "-vcodec", "png", "-" }, 20000);
                if (png is { Length: > 0 }) { bmp = new Bitmap(new MemoryStream(png)); if (pw == 0) { pw = bmp.PixelSize.Width; ph = bmp.PixelSize.Height; } }
            }
            return (bmp, pw, ph);
        }, ct);
        if (ct.IsCancellationRequested) return;
        if (img == null) { await PreviewFallback(previewItem, path, ct, "This picture's format can't be shown here. Press Open to use its app."); return; }
        PvImage.Source = img;
        if (w > 0) PvMeta.Text += $"  ·  {w} × {h}";
        bool editable = previewItem != null && !previewItem.IsRemote && !previewItem.InArchive && !previewItem.IsRecycled && FindMagick() != null;
        PvImgBar.IsVisible = editable;
        Show(PvImage);
    }

    static string FindMagick() => IconService.Which("magick") ?? IconService.Which("convert");

    void PvRotateLeft_Click(object sender, RoutedEventArgs e) => RunImageEdit(new[] { "-rotate", "-90" }, Loc.T("Rotated left 90°"));
    void PvRotateRight_Click(object sender, RoutedEventArgs e) => RunImageEdit(new[] { "-rotate", "90" }, Loc.T("Rotated right 90°"));

    async void PvStripExif_Click(object sender, RoutedEventArgs e)
    {
        var path = previewLocalPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        long before = new FileInfo(path).Length;
        if (await ApplyMagickEdit(path, new[] { "-strip" }))
        {
            long after = new FileInfo(path).Length;
            long saved = Math.Max(0, before - after);
            Toast(saved > 0 ? string.Format(Loc.T("EXIF removed · saved {0}"), Fmt.Size(saved)) : Loc.T("EXIF metadata removed"));
            if (previewItem != null) ShowPreview(previewItem);
        }
    }

    async void PvCrop_Click(object sender, RoutedEventArgs e)
    {
        var path = previewLocalPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        var (imgW, imgH) = Orbit.Render.Dimensions(path);
        if (imgW <= 0 || imgH <= 0) { Toast(Loc.T("Couldn't read image dimensions")); return; }

        var win = new OrbitWindow { Title = Loc.T("Crop image"), Width = 560, SizeToContent = SizeToContent.Height, CanResize = false };
        var root = new StackPanel { Children = { Ui.TitleBar(win, "\ue91b", Loc.T("Crop image"), out _, out _, win.Close), Ui.Line() } };
        var body = new StackPanel { Spacing = 12, Margin = new Thickness(20, 14, 20, 18) };
        body.Children.Add(Ui.Sub(string.Format(Loc.T("Original size: {0} × {1} px"), imgW, imgH)));

        var previewBorder = new Border { Height = 200, CornerRadius = new CornerRadius(8), ClipToBounds = true }.Brush(Border.BackgroundProperty, "SidebarBg");
        var previewImg = new Image { Source = PvImage.Source, Stretch = Stretch.Uniform };
        previewBorder.Child = previewImg;
        body.Children.Add(previewBorder);

        var leftPct = new TextBox { Classes = { "field", "input" }, Text = "0", Height = 30 };
        var topPct = new TextBox { Classes = { "field", "input" }, Text = "0", Height = 30 };
        var widthPct = new TextBox { Classes = { "field", "input" }, Text = "100", Height = 30 };
        var heightPct = new TextBox { Classes = { "field", "input" }, Text = "100", Height = 30 };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*"), ColumnSpacing = 8 };
        void Col(int idx, string label, TextBox tb)
        {
            var sp = new StackPanel { Spacing = 4, Children = { Ui.Sub(label), tb } };
            Grid.SetColumn(sp, idx); grid.Children.Add(sp);
        }
        Col(0, Loc.T("X (%)"), leftPct);
        Col(1, Loc.T("Y (%)"), topPct);
        Col(2, Loc.T("Width (%)"), widthPct);
        Col(3, Loc.T("Height (%)"), heightPct);
        body.Children.Add(grid);

        var presets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        void Preset(string label, double rw, double rh)
        {
            var b = Ui.Dlg(label); b.MinWidth = 0; b.Padding = new Thickness(10, 4);
            b.Click += (_, _) =>
            {
                double curRatio = (double)imgW / imgH;
                double targetRatio = rw / rh;
                double w = 100, h = 100;
                if (curRatio > targetRatio) w = 100 * targetRatio / curRatio;
                else h = 100 * curRatio / targetRatio;
                leftPct.Text = ((100 - w) / 2).ToString("0.#", CultureInfo.InvariantCulture);
                topPct.Text = ((100 - h) / 2).ToString("0.#", CultureInfo.InvariantCulture);
                widthPct.Text = w.ToString("0.#", CultureInfo.InvariantCulture);
                heightPct.Text = h.ToString("0.#", CultureInfo.InvariantCulture);
            };
            presets.Children.Add(b);
        }
        Preset("1:1", 1, 1);
        Preset("16:9", 16, 9);
        Preset("4:3", 4, 3);
        Preset("9:16", 9, 16);
        body.Children.Add(presets);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = Ui.Dlg(Loc.T("Cancel")); cancel.Click += (_, _) => win.Close();
        var apply = Ui.Dlg(Loc.T("Apply crop"), primary: true);
        (int x, int y, int w, int h)? cropRect = null;
        apply.Click += (_, _) =>
        {
            if (!double.TryParse(leftPct.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var lx)
                || !double.TryParse(topPct.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var ty)
                || !double.TryParse(widthPct.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var wp)
                || !double.TryParse(heightPct.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var hp))
                return;
            int x = Math.Clamp((int)Math.Round(imgW * lx / 100.0), 0, imgW - 2);
            int y = Math.Clamp((int)Math.Round(imgH * ty / 100.0), 0, imgH - 2);
            int w = Math.Clamp((int)Math.Round(imgW * wp / 100.0), 2, imgW - x);
            int h = Math.Clamp((int)Math.Round(imgH * hp / 100.0), 2, imgH - y);
            cropRect = (x, y, w, h);
            win.Close();
        };
        btns.Children.Add(cancel); btns.Children.Add(apply);
        body.Children.Add(btns);
        root.Children.Add(body);
        win.SetBody(root);
        await win.ShowDialog(this);
        if (cropRect is not { } r) return;
        if (await ApplyMagickEdit(path, new[] { "-crop", $"{r.w}x{r.h}+{r.x}+{r.y}", "+repage" }))
        {
            Toast(string.Format(Loc.T("Cropped to {0} × {1}"), r.w, r.h));
            if (previewItem != null) ShowPreview(previewItem);
        }
    }

    async void RunImageEdit(string[] args, string okMessage)
    {
        var path = previewLocalPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        if (await ApplyMagickEdit(path, args))
        {
            Toast(okMessage);
            if (previewItem != null) ShowPreview(previewItem);
        }
    }

    async Task<bool> ApplyMagickEdit(string path, string[] ops)
    {
        var magick = FindMagick();
        if (magick == null) { Toast(Loc.T("Install ImageMagick to edit images here")); return false; }
        var ext = IOPath.GetExtension(path);
        var tmp = path + ".orbit-edit" + ext;
        try
        {
            var (ok, err) = await Task.Run(() =>
            {
                var psi = new ProcessStartInfo(magick) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
                psi.ArgumentList.Add(path);
                psi.ArgumentList.Add("-auto-orient"); // what is edited is what was shown; removing EXIF first would leave photos sideways
                foreach (var a in ops) psi.ArgumentList.Add(a);
                psi.ArgumentList.Add(tmp);
                using var p = Process.Start(psi);
                var eOut = p.StandardError.ReadToEnd();
                p.WaitForExit(30000);
                return (p.ExitCode == 0 && File.Exists(tmp), eOut.Trim());
            });
            if (!ok) { try { File.Delete(tmp); } catch { } Toast(Loc.T("Image edit failed") + (string.IsNullOrEmpty(err) ? "" : ": " + err)); return false; }
            File.Move(tmp, path, true);
            return true;
        }
        catch (Exception ex)
        {
            try { File.Delete(tmp); } catch { }
            Toast(Loc.T("Image edit failed") + ": " + ex.Message);
            return false;
        }
    }

    // ---------- text / code ----------
    static async Task<bool> LooksLikeText(string path, long size, CancellationToken ct)
    {
        if (size <= 0 || size > 8L * 1024 * 1024) return false;
        return await Task.Run(() =>
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buf = new byte[Math.Min(8192, (int)Math.Min(size, 8192))];
            int n = fs.Read(buf, 0, buf.Length);
            if (n >= 2 && ((buf[0] == 0xFF && buf[1] == 0xFE) || (buf[0] == 0xFE && buf[1] == 0xFF))) return true; // UTF-16 BOM
            int control = 0;
            for (int i = 0; i < n; i++)
            {
                if (buf[i] == 0) return false;
                if (buf[i] < 8 || (buf[i] > 13 && buf[i] < 32 && buf[i] != 27)) control++;
            }
            return n > 0 && control < n / 50 + 1;
        }, ct);
    }

    async Task PreviewText(string path, CancellationToken ct)
    {
        var (text, truncated) = await Task.Run(() =>
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            bool cut = fs.Length > MaxTextBytes;
            var buf = new byte[Math.Min(fs.Length, MaxTextBytes)];
            int read = 0;
            while (read < buf.Length) { int n = fs.Read(buf, read, buf.Length - read); if (n == 0) break; read += n; }
            using var reader = new StreamReader(new MemoryStream(buf, 0, read), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
            return (reader.ReadToEnd(), cut);
        }, ct);
        if (ct.IsCancellationRequested) return;
        int lines = 1;
        foreach (var ch in text) if (ch == '\n') lines++;
        PvMeta.Text += $"  ·  {lines:N0} lines";
        if (truncated) PvNote.Text = Loc.T("Showing the first 1 MB");

        var ext = previewItem?.Ext ?? IOPath.GetExtension(path);
        if (CodeHighlighter.Supports(ext) && text.Length <= 200_000 && lines <= 4000)
        {
            bool dark = Application.Current?.ActualThemeVariant != Avalonia.Styling.ThemeVariant.Light;
            var (inlines, lineNums) = CodeHighlighter.Build(text, ext, dark);
            PvCodeLines.Text = lineNums;
            PvCodeText.Inlines?.Clear();
            if (PvCodeText.Inlines != null)
                foreach (var inline in inlines) PvCodeText.Inlines.Add(inline);
            PvCodeScroll.Offset = Vector.Zero;
            Show(PvCodeScroll);
            return;
        }

        PvText.Text = text;
        PvText.CaretIndex = 0;
        Show(PvText);
    }

    // ---------- video (ffmpeg frame pipe + mpv audio / stopwatch clock) & audio (mpv) ----------
    async Task PreviewMedia(string path, bool audio, CancellationToken ct)
    {
        var mpv = IconService.Which("mpv");
        mediaTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) => UpdateMediaTime());

        if (audio)
        {
            PvAudioGlyph.IsVisible = true;
            Show(PvMediaHost);
            if (mpv == null)
            {
                PvNote.Text = Loc.T("Install mpv to play videos and music right here — or press Open to use your player");
                return;
            }
            PvMediaBar.IsVisible = true;
            seekFromCode = true; PvSeek.Value = 0; PvSeek.Maximum = 1; seekFromCode = false;
            PvTime.Text = "";
            var ap = new MpvPlayer(mpv);
            player = ap;
            ap.Start(path, audio: true);
            mediaPlaying = true;
            PvPlayBtn.Content = "\ue769"; // pause
            mediaTimer.Start();
            bool metaShown = false;
            ap.Info += (_, _, dur) => Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(player, ap) || metaShown) return;
                metaShown = true;
                if (dur > 0)
                {
                    PvSeek.Maximum = Math.Max(1, dur);
                    PvMeta.Text += "  ·  " + FormatTime(TimeSpan.FromSeconds(dur));
                    PvTime.Text = $"0:00 / {FormatTime(TimeSpan.FromSeconds(dur))}";
                }
            });
            ap.Failed += () => Dispatcher.UIThread.Post(async () =>
            {
                if (!ReferenceEquals(player, ap) || previewItem == null) return;
                StopMedia();
                await PreviewFallback(previewItem, previewLocalPath ?? previewItem.FullPath, previewCts?.Token ?? default,
                    "This format can't be played here. Press Open to use your media player.");
            });
            return;
        }

        // Video: native Wayland-safe playback via ffmpeg raw BGRA frames rendered into an Avalonia WriteableBitmap.
        // Audio (when present) is played by mpv --vid=no, which also acts as the master clock.
        var ffmpeg = Converter.FindFfmpeg();
        var ffprobe = IconService.Which("ffprobe");
        if (ffmpeg == null || ffprobe == null)
        {
            if (ffmpeg != null)
            {
                var poster = await Task.Run(() => IconServiceThumb(path, 1280), ct);
                if (ct.IsCancellationRequested) return;
                if (poster != null) { PvPoster.Source = poster; PvPoster.IsVisible = true; }
            }
            Show(PvMediaHost);
            PvNote.Text = Loc.T("Install ffmpeg to play videos right here — or press Open to use your player");
            return;
        }

        var info = await Task.Run(() => ProbeMedia(path, ffprobe), ct);
        if (ct.IsCancellationRequested) return;
        if (info == null)
        {
            await PreviewFallback(previewItem, path, ct, "This format can't be played here. Press Open to use your media player.");
            return;
        }
        if (!info.HasVideo)
        {
            if (info.HasAudio) { await PreviewMedia(path, audio: true, ct); return; }
            await PreviewFallback(previewItem, path, ct, "This format can't be played here. Press Open to use your media player.");
            return;
        }

        Show(PvMediaHost);
        PvMediaBar.IsVisible = true;
        if (info.Width > 0 && info.Height > 0) PvMeta.Text += $"  ·  {info.Width} × {info.Height}";
        if (info.Duration > 0) PvMeta.Text += "  ·  " + FormatTime(TimeSpan.FromSeconds(info.Duration));
        seekFromCode = true;
        PvSeek.Maximum = Math.Max(1, info.Duration > 0 ? info.Duration : 1);
        PvSeek.Value = 0;
        seekFromCode = false;
        PvTime.Text = $"0:00 / {FormatTime(TimeSpan.FromSeconds(Math.Max(0, info.Duration)))}";

        var bmp = new WriteableBitmap(
            new PixelSize(info.OutWidth, info.OutHeight),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);
        var frameLen = info.OutWidth * info.OutHeight * 4;
        lock (videoFrameLock)
        {
            videoBitmap = bmp;
            videoFrameBuf = new byte[frameLen];
            videoFramePosted = 0;
        }
        PvVideo.Source = bmp;
        PvVideo.IsVisible = true;
        PvPoster.IsVisible = false;

        VideoPreviewPlayer vp = null;
        vp = new VideoPreviewPlayer(ffmpeg, mpv, path, info, frame =>
        {
            if (!ReferenceEquals(player, vp)) return;
            lock (videoFrameLock)
            {
                if (!ReferenceEquals(videoBitmap, bmp) || videoFrameBuf == null || frame.Length != videoFrameBuf.Length) return;
                Buffer.BlockCopy(frame, 0, videoFrameBuf, 0, frame.Length);
                if (Interlocked.Exchange(ref videoFramePosted, 1) != 0) return;
            }
            Dispatcher.UIThread.Post(() =>
            {
                byte[] snap = null;
                lock (videoFrameLock)
                {
                    Interlocked.Exchange(ref videoFramePosted, 0);
                    if (!ReferenceEquals(player, vp) || !ReferenceEquals(videoBitmap, bmp) || videoFrameBuf == null) return;
                    snap = videoFrameBuf;
                    using (var fb = bmp.Lock())
                    {
                        if (fb.RowBytes == info.OutWidth * 4)
                            Marshal.Copy(snap, 0, fb.Address, snap.Length);
                        else
                        {
                            int srcStride = info.OutWidth * 4;
                            for (int y = 0; y < info.OutHeight; y++)
                                Marshal.Copy(snap, y * srcStride, fb.Address + y * fb.RowBytes, srcStride);
                        }
                    }
                }
                PvPoster.IsVisible = false;
                PvVideo.InvalidateVisual();
            }, DispatcherPriority.Render);
        });
        player = vp;
        vp.Failed += () => Dispatcher.UIThread.Post(async () =>
        {
            if (!ReferenceEquals(player, vp) || previewItem == null) return;
            StopMedia();
            await PreviewFallback(previewItem, previewLocalPath ?? previewItem.FullPath, previewCts?.Token ?? default,
                "This format can't be played here. Press Open to use your media player.");
        });
        if (info.HasAudio && mpv == null)
            PvNote.Text = Loc.T("Install mpv to hear audio in video previews");
        vp.Start();
        mediaPlaying = true;
        PvPlayBtn.Content = "\ue769"; // pause
        mediaTimer.Start();
    }

    static IImage IconServiceThumb(string path, int px)
    {
        var ff = Converter.FindFfmpeg();
        if (ff == null) return null;
        foreach (var seek in new[] { "3", "0" })
        {
            var bytes = IconService.RunBytes(ff, new[] { "-v", "error", "-ss", seek, "-i", path, "-frames:v", "1", "-an", "-vf", $"scale='min({px},iw)':-2", "-f", "image2pipe", "-vcodec", "png", "-" }, 10000);
            if (bytes is { Length: > 100 }) return new Bitmap(new MemoryStream(bytes));
        }
        return null;
    }

    static MediaInfo ProbeMedia(string path, string ffprobe)
    {
        var bytes = IconService.RunBytes(ffprobe, new[]
        {
            "-v", "error",
            "-show_entries", "format=duration:stream=codec_type,width,height,r_frame_rate,avg_frame_rate:stream_disposition=attached_pic:stream_side_data=rotation:stream_tags=rotate",
            "-of", "json",
            path
        }, 10000);
        if (bytes == null || bytes.Length == 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            double dur = 0;
            if (root.TryGetProperty("format", out var fmt) && fmt.TryGetProperty("duration", out var dEl))
                double.TryParse(dEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out dur);

            bool hasVideo = false, hasAudio = false;
            int w = 0, h = 0, rotation = 0;
            double fps = 24;
            if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var st in streams.EnumerateArray())
                {
                    var type = st.TryGetProperty("codec_type", out var ctEl) ? ctEl.GetString() : null;
                    if (type == "audio") { hasAudio = true; continue; }
                    if (type != "video" || hasVideo) continue;
                    if (st.TryGetProperty("disposition", out var disp) && disp.TryGetProperty("attached_pic", out var ap) && ap.ValueKind == JsonValueKind.Number && ap.GetInt32() == 1)
                        continue;
                    int sw = st.TryGetProperty("width", out var wEl) && wEl.ValueKind == JsonValueKind.Number ? wEl.GetInt32() : 0;
                    int sh = st.TryGetProperty("height", out var hEl) && hEl.ValueKind == JsonValueKind.Number ? hEl.GetInt32() : 0;
                    if (sw <= 0 || sh <= 0) continue;
                    hasVideo = true;
                    w = sw;
                    h = sh;
                    if (st.TryGetProperty("side_data_list", out var sdl) && sdl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var sd in sdl.EnumerateArray())
                            if (sd.TryGetProperty("rotation", out var rotEl) && rotEl.ValueKind == JsonValueKind.Number)
                                rotation = (int)Math.Round(rotEl.GetDouble());
                    }
                    if (rotation == 0 && st.TryGetProperty("tags", out var tags) && tags.TryGetProperty("rotate", out var rTag))
                        int.TryParse(rTag.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out rotation);
                    double parsedFps = 0;
                    if (st.TryGetProperty("avg_frame_rate", out var avg)) parsedFps = ParseRate(avg.GetString());
                    if (parsedFps <= 0 && st.TryGetProperty("r_frame_rate", out var rf)) parsedFps = ParseRate(rf.GetString());
                    if (parsedFps > 0) fps = Math.Clamp(parsedFps, 10, 30);
                }
            }
            if (!hasVideo && !hasAudio) return null;
            if (Math.Abs(rotation) % 180 == 90) (w, h) = (h, w);

            const int MaxSide = 960;
            int outW = 0, outH = 0;
            if (hasVideo)
            {
                double scale = Math.Min(1.0, (double)MaxSide / Math.Max(w, h));
                outW = Math.Max(2, ((int)Math.Round(w * scale)) & ~1);
                outH = Math.Max(2, ((int)Math.Round(h * scale)) & ~1);
            }
            return new MediaInfo(hasVideo, hasAudio, w, h, outW, outH, Math.Max(0, dur), fps);
        }
        catch { return null; }
    }

    static double ParseRate(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        var parts = s.Split('/');
        if (parts.Length == 2
            && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den)
            && den > 0)
            return num / den;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    void PvPlay_Click(object sender, RoutedEventArgs e)
    {
        if (player == null) return;
        player.TogglePause();
        var (_, _, paused, ended) = player.State;
        mediaPlaying = !paused && !ended;
        PvPlayBtn.Content = mediaPlaying ? "\ue769" : "\ue768";
    }

    void UpdateMediaTime()
    {
        if (player == null || !PvMediaHost.IsVisible) return;
        var (pos, dur, paused, ended) = player.State;
        if (dur > 0 && Math.Abs(PvSeek.Maximum - dur) > 0.5) PvSeek.Maximum = dur;
        seekFromCode = true;
        PvSeek.Value = Math.Clamp(pos, PvSeek.Minimum, PvSeek.Maximum);
        seekFromCode = false;
        PvTime.Text = $"{FormatTime(TimeSpan.FromSeconds(Math.Max(0, pos)))} / {FormatTime(TimeSpan.FromSeconds(Math.Max(0, dur)))}";
        mediaPlaying = !paused && !ended;
        PvPlayBtn.Content = mediaPlaying ? "\ue769" : "\ue768";
    }

    static string FormatTime(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    void StopMedia()
    {
        mediaTimer?.Stop();
        mediaPlaying = false;
        var p = player;
        player = null;
        WriteableBitmap oldBmp;
        lock (videoFrameLock)
        {
            oldBmp = videoBitmap;
            videoBitmap = null;
            videoFrameBuf = null;
            videoFramePosted = 0;
        }
        PvVideo.Source = null;
        PvVideo.IsVisible = false;
        try { p?.Dispose(); } catch { }
        try { oldBmp?.Dispose(); } catch { }
    }

    // ---------- PDF (poppler's pdftoppm with multi-page navigation + cache) ----------
    async Task PreviewPdf(string path, CancellationToken ct)
    {
        var pdftoppm = IconService.Which("pdftoppm");
        if (pdftoppm == null) { await PreviewFallback(previewItem, path, ct, "Install poppler (pdftoppm) to preview PDFs here."); return; }
        int pages = await Task.Run(() => PdfPages(path), ct);
        if (ct.IsCancellationRequested) return;
        pdfPath = path;
        pdfTotalPages = Math.Max(1, pages);
        pdfCurrentPage = 1;
        if (pages > 0) PvMeta.Text += $"  ·  {pages} page{(pages == 1 ? "" : "s")}";
        PvPdfBar.IsVisible = true;
        PvPdfPageTotal.Text = $"/ {pdfTotalPages}";
        Show(PvPages);
        await ShowPdfPage(1);
    }

    void PvPdfPrev_Click(object sender, RoutedEventArgs e) { if (pdfCurrentPage > 1) _ = ShowPdfPage(pdfCurrentPage - 1); }
    void PvPdfNext_Click(object sender, RoutedEventArgs e) { if (pdfCurrentPage < pdfTotalPages) _ = ShowPdfPage(pdfCurrentPage + 1); }

    void PvPdfPageBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (int.TryParse(PvPdfPageBox.Text?.Trim(), out var p))
            _ = ShowPdfPage(Math.Clamp(p, 1, Math.Max(1, pdfTotalPages)));
        e.Handled = true;
    }

    async Task ShowPdfPage(int page)
    {
        if (string.IsNullOrEmpty(pdfPath)) return;
        var pdftoppm = IconService.Which("pdftoppm");
        if (pdftoppm == null) return;
        page = Math.Clamp(page, 1, Math.Max(1, pdfTotalPages));
        pdfCurrentPage = page;
        PvPdfPageBox.Text = page.ToString();
        PvPdfPrev.IsEnabled = page > 1;
        PvPdfNext.IsEnabled = page < pdfTotalPages;

        pdfPageCts?.Cancel();
        var cts = new CancellationTokenSource();
        pdfPageCts = cts;
        var ct = cts.Token;

        if (!pdfCache.TryGetValue(page, out var bmp))
        {
            var path = pdfPath;
            var bytes = await Task.Run(() => IconService.RunBytes(pdftoppm, new[] { "-png", "-singlefile", "-f", page.ToString(), "-l", page.ToString(), "-scale-to-x", "1600", "-scale-to-y", "-1", path }, 20000), ct);
            if (ct.IsCancellationRequested || pdfPath != path) return;
            if (bytes == null || bytes.Length < 100)
            {
                if (page == 1) await PreviewFallback(previewItem, path, ct, "Couldn't render this PDF.");
                return;
            }
            bmp = new Bitmap(new MemoryStream(bytes));
            if (pdfCache.Count >= 8)
            {
                var evict = pdfCache.Keys.OrderByDescending(k => Math.Abs(k - page)).First();
                try { pdfCache[evict].Dispose(); } catch { }
                pdfCache.Remove(evict);
            }
            pdfCache[page] = bmp;
        }
        PvPagesPanel.Children.Clear();
        double availH = PvHost.Bounds.Height > 120 ? PvHost.Bounds.Height - 36 : 560;
        PvPagesPanel.Children.Add(new Border
        {
            Margin = new Thickness(0, 4, 0, 12), Background = Brushes.White, CornerRadius = new CornerRadius(4),
            MaxWidth = 960, MaxHeight = availH, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            BoxShadow = BoxShadows.Parse("0 2 14 0 #59000000"),
            Child = new Image { Source = bmp, Stretch = Stretch.Uniform }
        });
        PvPages.Offset = Vector.Zero;
    }

    static int PdfPages(string path)
    {
        var info = IconService.Which("pdfinfo");
        if (info == null) return 0;
        var bytes = IconService.RunBytes(info, new[] { path }, 8000);
        if (bytes == null) return 0;
        foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n'))
            if (line.StartsWith("Pages:") && int.TryParse(line[6..].Trim(), out var n)) return n;
        return 0;
    }

    // ---------- ZIP contents ----------
    async Task PreviewZip(string path, CancellationToken ct)
    {
        var (rows, count, total) = await Task.Run(() =>
        {
            using var zip = ZipFile.OpenRead(path);
            var entries = zip.Entries.ToList();
            long t = entries.Sum(x => x.Length);
            var r = entries.OrderBy(x => x.FullName, StringComparer.CurrentCultureIgnoreCase).Take(1000)
                .Select(x => new ListRow(x.FullName, x.FullName.EndsWith('/') ? "" : Fmt.Size(x.Length),
                                         x.FullName.EndsWith('/') ? "" : Fmt.Size(x.CompressedLength),
                                         IconPack.IsActive ? IconPack.Render(IconPack.Resolve(IOPath.GetFileName(x.FullName.TrimEnd('/')), x.FullName.EndsWith('/')), 32)
                                                           : IconService.Themed(x.FullName.EndsWith('/') ? new[] { "folder" } : Mime.IconNames(Mime.ForName(IOPath.GetFileName(x.FullName))), 32)))
                .ToList();
            return (r, entries.Count, t);
        }, ct);
        if (ct.IsCancellationRequested) return;
        PvListExtraCol.Text = Loc.T("Packed");
        PvListBox.ItemsSource = rows;
        PvMeta.Text += $"  ·  {count:N0} items  ·  {Fmt.Size(total)} unpacked";
        if (count > rows.Count) PvNote.Text = $"Showing the first {rows.Count:N0} items";
        Show(PvList);
    }

    // ---------- folders ----------
    async Task PreviewFolder(FileItem f, CancellationToken ct)
    {
        var path = f.FullPath;
        List<FileItem> children = await Task.Run(() =>
        {
            if (f.InArchive) return Archives.List(path);
            if (f.IsRemote) return Sftp.List(path);
            if (f.IsRecycled) return new List<FileItem>();
            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
            var list = new List<FileItem>();
            foreach (var fsi in new DirectoryInfo(path).EnumerateFileSystemInfos("*", opts))
            {
                try { list.Add(FileItem.From(fsi)); } catch { }
                if (list.Count >= 5000) break;
            }
            return list;
        }, ct);
        if (ct.IsCancellationRequested) return;
        var visible = children.Where(c => S.ShowHidden || !c.IsHidden).ToList();
        visible.Sort(new ItemComparer("name", false));
        int dirs = visible.Count(c => c.IsDir), files = visible.Count - dirs;
        long size = visible.Where(c => !c.IsDir).Sum(c => c.Size);
        PvMeta.Text += $"  ·  {dirs:N0} folders, {files:N0} files" + (size > 0 ? $"  ·  {Fmt.Size(size)} in files here" : "");
        if (visible.Count == 0) { ShowInfo(null, "This folder is empty."); return; }
        PvListExtraCol.Text = Loc.T("Modified");
        PvListBox.ItemsSource = visible.Take(1000).Select(c => new ListRow(c.Name, c.SizeText, c.Modified.Year < 1700 ? "" : c.Modified.ToString("d"),
            IconPack.IsActive ? IconPack.Render(IconPack.Resolve(c.Name, c.IsDir), 32) : IconService.Themed(c.IsDir ? new[] { "folder" } : Mime.IconNames(Mime.ForName(c.Name)), 32))).ToList();
        if (visible.Count > 1000) PvNote.Text = Loc.T("Showing the first 1,000 items");
        Show(PvList);
    }

    // ---------- anything else: a big icon + details ----------
    async Task PreviewFallback(FileItem f, string localPath, CancellationToken ct, string message = null)
    {
        if (f == null) return;
        IImage big = await Task.Run(() => IconPack.IsActive
            ? IconPack.Render(IconPack.Resolve(f.Name, f.IsDir), 256)
            : IconService.Themed(f.IsDir ? new[] { "folder" } : Mime.IconNames(Mime.ForName(f.Name)), 256), ct);
        if (ct.IsCancellationRequested) return;
        var lines = new List<string>();
        if (message != null) lines.Add(message);
        else lines.Add("No built-in preview for this type — press Open to use its app.");
        try
        {
            if (!IsRemote(localPath) && File.Exists(localPath))
            {
                var fi = new FileInfo(localPath);
                lines.Add($"\nCreated {fi.CreationTime:g}\nLocation {IOPath.GetDirectoryName(f.FullPath)}");
            }
        }
        catch { }
        ShowInfo(big, string.Join("\n", lines));
    }
}

sealed record MediaInfo(bool HasVideo, bool HasAudio, int Width, int Height, int OutWidth, int OutHeight, double Duration, double Fps);

interface IMediaPreviewPlayer : IDisposable
{
    (double pos, double dur, bool paused, bool ended) State { get; }
    void TogglePause();
    void Seek(double seconds);
    event Action Failed;
}

/// <summary>
/// Plays video inside the Avalonia preview on both Wayland and X11 by piping raw BGRA frames from ffmpeg
/// into a reusable WriteableBitmap. When an audio stream exists and mpv is available, mpv plays audio only
/// (--vid=no) and acts as master clock; silent videos use a Stopwatch clock.
/// </summary>
public sealed class VideoPreviewPlayer : IMediaPreviewPlayer
{
    readonly string ffmpegExe, mpvExe, file;
    readonly MediaInfo info;
    readonly Action<byte[]> onFrame;
    readonly object clockLock = new();
    readonly ManualResetEventSlim wake = new(false);
    readonly Stopwatch wall = new();
    MpvPlayer audioClock;
    Process ffmpegProc;
    volatile bool disposed;
    volatile bool paused;
    volatile bool ended;
    volatile bool audioFailed;
    int seekVersion;
    double seekTarget;
    double clockBase;
    long ignoreAudioUntilMs;
    public event Action Failed;

    internal VideoPreviewPlayer(string ffmpegExe, string mpvExe, string file, MediaInfo info, Action<byte[]> onFrame)
    {
        this.ffmpegExe = ffmpegExe;
        this.mpvExe = mpvExe;
        this.file = file;
        this.info = info;
        this.onFrame = onFrame;
    }

    public (double pos, double dur, bool paused, bool ended) State => (CurrentPos(), info.Duration, paused, ended);

    double CurrentPos()
    {
        double p;
        var ac = audioClock;
        if (ac != null && ac.Connected && !audioFailed && Environment.TickCount64 >= Interlocked.Read(ref ignoreAudioUntilMs))
        {
            p = ac.State.pos;
        }
        else
        {
            lock (clockLock)
            {
                p = paused || ended ? clockBase : clockBase + wall.Elapsed.TotalSeconds;
            }
        }
        if (info.Duration > 0) p = Math.Clamp(p, 0, info.Duration);
        else if (p < 0) p = 0;
        return p;
    }

    void SetClock(double pos, bool running)
    {
        lock (clockLock)
        {
            clockBase = info.Duration > 0 ? Math.Clamp(pos, 0, info.Duration) : Math.Max(0, pos);
            wall.Reset();
            if (running) wall.Start();
        }
    }

    public void Start()
    {
        SetClock(0, running: true);
        if (info.HasAudio && mpvExe != null)
        {
            var ac = new MpvPlayer(mpvExe);
            ac.Failed += () =>
            {
                audioFailed = true;
                var cur = CurrentPos();
                SetClock(cur, running: !paused && !ended);
            };
            audioClock = ac;
            ac.Start(file, audio: true);
        }
        new Thread(PumpLoop) { IsBackground = true, Name = "video-preview-ffmpeg" }.Start();
    }

    void PumpLoop()
    {
        int frameBytes = info.OutWidth * info.OutHeight * 4;
        var buf = new byte[frameBytes];
        double startPos = 0;
        int mySeekVer = 0;
        bool anyFrameEver = false;

        while (!disposed)
        {
            int curVer = Volatile.Read(ref seekVersion);
            if (curVer != mySeekVer)
            {
                // Coalesce rapid slider drags so ffmpeg is only restarted for the settled position.
                while (Volatile.Read(ref seekVersion) != mySeekVer && !disposed)
                {
                    mySeekVer = Volatile.Read(ref seekVersion);
                    Thread.Sleep(25);
                }
                if (disposed) break;
                lock (clockLock) startPos = seekTarget;
                var ac = audioClock;
                if (ac != null && !audioFailed)
                {
                    Interlocked.Exchange(ref ignoreAudioUntilMs, Environment.TickCount64 + 400);
                    ac.SeekExact(startPos);
                    if (!paused && !ended) ac.SetPaused(false);
                }
                SetClock(startPos, running: !paused && !ended);
            }

            Process proc = StartFfmpeg(startPos);
            if (proc == null)
            {
                if (!anyFrameEver && !disposed) Failed?.Invoke();
                return;
            }
            lock (clockLock) ffmpegProc = proc;

            bool gotFrame = false;
            bool seekInterrupted = false;
            long frameIdx = 0;
            double lastFrameTime = startPos;

            try
            {
                var stdout = proc.StandardOutput.BaseStream;
                while (!disposed)
                {
                    if (Volatile.Read(ref seekVersion) != mySeekVer) { seekInterrupted = true; break; }

                    int read = 0;
                    while (read < frameBytes && !disposed)
                    {
                        if (Volatile.Read(ref seekVersion) != mySeekVer) { seekInterrupted = true; break; }
                        int n = stdout.Read(buf, read, frameBytes - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (seekInterrupted || disposed) break;
                    if (read < frameBytes) break;

                    gotFrame = true;
                    anyFrameEver = true;
                    double frameTime = startPos + frameIdx / info.Fps;
                    lastFrameTime = frameTime;

                    if (frameIdx == 0)
                    {
                        // Show frame 0 right away so opening or seeking gives instant feedback.
                        onFrame(buf);
                        if (Volatile.Read(ref seekVersion) == mySeekVer && !paused && !ended && audioClock?.Connected != true)
                            SetClock(startPos, running: true);
                    }
                    else
                    {
                        double lateLimit = 2.0 / info.Fps;
                        while (!disposed && Volatile.Read(ref seekVersion) == mySeekVer)
                        {
                            if (paused)
                            {
                                wake.Wait(30);
                                wake.Reset();
                                continue;
                            }
                            double now = CurrentPos();
                            double waitSec = frameTime - now;
                            if (waitSec <= 0.005)
                            {
                                if (waitSec >= -lateLimit) onFrame(buf);
                                break;
                            }
                            int ms = (int)Math.Clamp(waitSec * 1000, 2, 25);
                            wake.Wait(ms);
                            wake.Reset();
                        }
                        if (Volatile.Read(ref seekVersion) != mySeekVer) { seekInterrupted = true; break; }
                    }
                    frameIdx++;
                }
            }
            catch { }
            finally
            {
                KillProcess(proc);
                lock (clockLock) { if (ReferenceEquals(ffmpegProc, proc)) ffmpegProc = null; }
            }

            if (disposed) break;
            if (seekInterrupted || Volatile.Read(ref seekVersion) != mySeekVer) continue;
            if (!gotFrame && !anyFrameEver) { Failed?.Invoke(); return; }

            // ffmpeg reached EOF (often ahead of realtime). Wait until the clock reaches the end before flipping to ended.
            double endAt = info.Duration > 0 ? Math.Max(info.Duration, lastFrameTime) : lastFrameTime + 1.0 / info.Fps;
            while (!disposed && Volatile.Read(ref seekVersion) == mySeekVer)
            {
                if (paused)
                {
                    wake.Wait(40);
                    wake.Reset();
                    continue;
                }
                double now = CurrentPos();
                if (now >= endAt - 0.05 || (audioClock != null && audioClock.Connected && !audioFailed && audioClock.State.ended))
                {
                    ended = true;
                    paused = true;
                    SetClock(endAt, running: false);
                    audioClock?.SetPaused(true);
                    break;
                }
                wake.Wait(30);
                wake.Reset();
            }

            // Hold here until disposed or a seek (including replay) arrives.
            while (!disposed && Volatile.Read(ref seekVersion) == mySeekVer)
            {
                wake.Wait(60);
                wake.Reset();
            }
        }
    }

    Process StartFfmpeg(double startSeconds)
    {
        var psi = new ProcessStartInfo(ffmpegExe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-v"); psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-nostdin");
        if (startSeconds > 0.01)
        {
            psi.ArgumentList.Add("-ss");
            psi.ArgumentList.Add(startSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        }
        psi.ArgumentList.Add("-i"); psi.ArgumentList.Add(file);
        psi.ArgumentList.Add("-an");
        psi.ArgumentList.Add("-vf");
        psi.ArgumentList.Add($"scale={info.OutWidth}:{info.OutHeight}:flags=fast_bilinear,fps={info.Fps.ToString("0.###", CultureInfo.InvariantCulture)}");
        psi.ArgumentList.Add("-f"); psi.ArgumentList.Add("rawvideo");
        psi.ArgumentList.Add("-pix_fmt"); psi.ArgumentList.Add("bgra");
        psi.ArgumentList.Add("-");
        try
        {
            var p = Process.Start(psi);
            p?.StandardError.ReadToEndAsync();
            return p;
        }
        catch { return null; }
    }

    public void TogglePause()
    {
        if (ended)
        {
            ended = false;
            paused = false;
            Seek(0);
            wake.Set();
            return;
        }
        bool nextPaused = !paused;
        double cur = CurrentPos();
        paused = nextPaused;
        SetClock(cur, running: !nextPaused);
        audioClock?.SetPaused(nextPaused);
        wake.Set();
    }

    public void Seek(double seconds)
    {
        double target = info.Duration > 0 ? Math.Clamp(seconds, 0, info.Duration) : Math.Max(0, seconds);
        Process toKill;
        lock (clockLock)
        {
            seekTarget = target;
            ended = false;
            toKill = ffmpegProc;
        }
        SetClock(target, running: !paused);
        Interlocked.Increment(ref seekVersion);
        if (toKill != null) { try { toKill.Kill(true); } catch { } }
        wake.Set();
    }

    static void KillProcess(Process proc)
    {
        if (proc == null) return;
        try { if (!proc.HasExited) proc.Kill(true); } catch { }
        try { proc.WaitForExit(300); } catch { }
        try { proc.Dispose(); } catch { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        wake.Set();
        Process p;
        lock (clockLock) { p = ffmpegProc; ffmpegProc = null; }
        KillProcess(p);
        try { audioClock?.Dispose(); } catch { }
        audioClock = null;
    }
}

/// <summary>Plays one file (audio-only) with mpv and talks to it over its JSON IPC socket (play / pause / seek / position).</summary>
public sealed class MpvPlayer : IMediaPreviewPlayer
{
    readonly string exe;
    Process proc;
    Socket sock;
    readonly string socketPath;
    volatile bool disposed;
    volatile bool connected;
    double pos, dur;
    bool paused, ended;
    public event Action<int, int, double> Info;
    public event Action Failed;

    public MpvPlayer(string exe)
    {
        this.exe = exe;
        socketPath = IOPath.Combine(Xdg.Runtime, $"orbit-mpv-{Environment.ProcessId}-{Guid.NewGuid():N}.sock");
    }

    public bool Connected => connected;
    public (double pos, double dur, bool paused, bool ended) State => (pos, dur, paused, ended);

    public void Start(string file, bool audio = true)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var a in new[] { "--no-terminal", "--keep-open=yes", "--input-ipc-server=" + socketPath, "--osc=no", "--no-input-default-bindings",
                                  "--input-vo-keyboard=no", "--really-quiet", "--force-window=no", "--vid=no" })
            psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(file);
        try { proc = Process.Start(psi); }
        catch { Failed?.Invoke(); return; }
        proc!.StandardOutput.ReadToEndAsync();
        proc.StandardError.ReadToEndAsync();
        new Thread(Loop) { IsBackground = true, Name = "mpv-ipc" }.Start();
    }

    void Loop()
    {
        // wait for the socket
        for (int i = 0; i < 50 && !disposed; i++)
        {
            if (proc.HasExited) { if (!disposed) Failed?.Invoke(); return; }
            try
            {
                var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                s.Connect(new UnixDomainSocketEndPoint(socketPath));
                sock = s;
                connected = true;
                break;
            }
            catch { Thread.Sleep(50); }
        }
        if (sock == null) { if (!disposed) Failed?.Invoke(); return; }
        foreach (var (prop, id) in new[] { ("time-pos", 1), ("duration", 2), ("pause", 3), ("eof-reached", 4), ("width", 5), ("height", 6) })
            Send($"{{\"command\":[\"observe_property\",{id},\"{prop}\"]}}");
        int w = 0, h = 0;
        bool infoSent = false;
        var buf = new byte[8192];
        var pending = new StringBuilder();
        try
        {
            while (!disposed)
            {
                int n = sock.Receive(buf);
                if (n <= 0) break;
                pending.Append(Encoding.UTF8.GetString(buf, 0, n));
                string all = pending.ToString();
                int nl;
                while ((nl = all.IndexOf('\n')) >= 0)
                {
                    var line = all[..nl];
                    all = all[(nl + 1)..];
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        var r = doc.RootElement;
                        if (r.TryGetProperty("event", out var ev))
                        {
                            var evName = ev.GetString();
                            if (evName == "property-change" && r.TryGetProperty("name", out var nm) && r.TryGetProperty("data", out var data))
                            {
                                switch (nm.GetString())
                                {
                                    case "time-pos" when data.ValueKind == JsonValueKind.Number: pos = data.GetDouble(); break;
                                    case "duration" when data.ValueKind == JsonValueKind.Number: dur = data.GetDouble(); break;
                                    case "pause" when data.ValueKind is JsonValueKind.True or JsonValueKind.False: paused = data.GetBoolean(); break;
                                    case "eof-reached" when data.ValueKind is JsonValueKind.True or JsonValueKind.False: ended = data.GetBoolean(); break;
                                    case "width" when data.ValueKind == JsonValueKind.Number: w = data.GetInt32(); break;
                                    case "height" when data.ValueKind == JsonValueKind.Number: h = data.GetInt32(); break;
                                }
                                if (!infoSent && dur > 0) { infoSent = true; Info?.Invoke(w, h, dur); }
                            }
                            else if (evName == "end-file" && r.TryGetProperty("reason", out var reason) && reason.GetString() == "error") Failed?.Invoke();
                        }
                    }
                    catch { }
                }
                pending.Clear().Append(all);
            }
        }
        catch { }
    }

    void Send(string json)
    {
        try { sock?.Send(Encoding.UTF8.GetBytes(json + "\n")); } catch { }
    }

    public void TogglePause()
    {
        if (ended) { Send("{\"command\":[\"seek\",0,\"absolute\"]}"); Send("{\"command\":[\"set_property\",\"pause\",false]}"); ended = false; paused = false; return; }
        paused = !paused;
        Send("{\"command\":[\"cycle\",\"pause\"]}");
    }

    public void SetPaused(bool value)
    {
        paused = value;
        Send($"{{\"command\":[\"set_property\",\"pause\",{(value ? "true" : "false")}]}}");
    }

    public void Seek(double seconds) =>
        Send($"{{\"command\":[\"seek\",{seconds.ToString(CultureInfo.InvariantCulture)},\"absolute\"]}}");

    public void SeekExact(double seconds) =>
        Send($"{{\"command\":[\"seek\",{seconds.ToString(CultureInfo.InvariantCulture)},\"absolute+exact\"]}}");

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        connected = false;
        Send("{\"command\":[\"quit\"]}");
        try { sock?.Dispose(); } catch { }
        try { if (proc != null && !proc.WaitForExit(300)) proc.Kill(true); } catch { }
        try { File.Delete(socketPath); } catch { }
    }
}
