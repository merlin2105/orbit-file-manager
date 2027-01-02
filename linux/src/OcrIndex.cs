using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Orbit;

/// <summary>
/// 100% offline local text & OCR index for PDFs (pdftotext + tesseract fallback for scans) and screenshots/images (tesseract).
/// Stores extracted text in Xdg.Data/Orbit/ocr-index.json and skips unchanged files on rescans.
/// </summary>
public static class OcrIndex
{
    public sealed class Entry
    {
        public string Path { get; set; } = "";
        public long Size { get; set; }
        public long ModifiedUtcTicks { get; set; }
        public string Kind { get; set; } = "pdf";
        public string Text { get; set; } = "";
        /// <summary>False for an entry of an earlier version, whose empty text may have been a failed attempt.</summary>
        public bool Complete { get; set; }
    }

    public sealed record Hit(string Path, string Name, string Folder, string Kind, string Snippet);
    public sealed record ToolInfo(string Tesseract, string PdfToText, string PdfToPpm, string[] Languages, string ChosenLang);

    static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tif", ".tiff" };

    static readonly object Sync = new();
    static Dictionary<string, Entry> entries;

    static string IndexFile => Path.Combine(Xdg.Data, "Orbit", "ocr-index.json");

    public static ToolInfo DetectTools()
    {
        var tess = IconService.Which("tesseract");
        var pdftxt = IconService.Which("pdftotext");
        var pdftoppm = IconService.Which("pdftoppm");
        var langs = Array.Empty<string>();
        string chosen = null;
        if (tess != null)
        {
            var outStr = RunText(tess, new[] { "--list-langs" }, 5000) ?? "";
            langs = outStr.Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith("List of", StringComparison.OrdinalIgnoreCase) && !string.Equals(l, "osd", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (langs.Contains("deu", StringComparer.OrdinalIgnoreCase) && langs.Contains("eng", StringComparer.OrdinalIgnoreCase))
                chosen = "deu+eng";
            else if (langs.Contains("deu", StringComparer.OrdinalIgnoreCase))
                chosen = "deu";
            else if (langs.Contains("eng", StringComparer.OrdinalIgnoreCase))
                chosen = "eng";
            else if (langs.Length > 0)
                chosen = langs[0];
        }
        return new ToolInfo(tess, pdftxt, pdftoppm, langs, chosen);
    }

    static Dictionary<string, Entry> LoadLocked()
    {
        if (entries != null) return entries;
        entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(IndexFile))
            {
                var list = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(IndexFile));
                if (list != null)
                    foreach (var e in list)
                        if (e != null && !string.IsNullOrEmpty(e.Path)) entries[e.Path] = e;
            }
        }
        catch { }
        return entries;
    }

    public static int Count
    {
        get { lock (Sync) return LoadLocked().Count; }
    }

    public static void Clear()
    {
        lock (Sync)
        {
            entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
            try { if (File.Exists(IndexFile)) File.Delete(IndexFile); } catch { }
        }
    }

    /// <summary>Writes what has been read so far, e.g. when the window closes in the middle of a scan.</summary>
    public static void Save()
    {
        lock (Sync) SaveLocked();
    }

    static void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(IndexFile)!);
            var tmp = IndexFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(LoadLocked().Values.ToList()));
            File.Move(tmp, IndexFile, true);
        }
        catch { }
    }

    public static int ScanFolders(IEnumerable<string> folders, CancellationToken ct, Action<string, int, int> progress)
    {
        try { return Scan(folders, ct, progress); }
        finally { Save(); } // also after Stop, closing or an error
    }

    static int Scan(IEnumerable<string> folders, CancellationToken ct, Action<string, int, int> progress)
    {
        var tools = DetectTools();
        var targets = new List<string>();
        var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var root in folders.Distinct(StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach (var f in Directory.EnumerateFiles(root, "*", opts))
                {
                    ct.ThrowIfCancellationRequested();
                    var ext = Path.GetExtension(f);
                    if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase) || ImageExts.Contains(ext))
                        targets.Add(f);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        int added = 0;
        int total = targets.Count;
        var sinceSave = Stopwatch.StartNew();
        for (int i = 0; i < total; i++)
        {
            ct.ThrowIfCancellationRequested();
            var path = targets[i];
            progress?.Invoke(Path.GetFileName(path), i + 1, total);
            FileInfo fi;
            try { fi = new FileInfo(path); if (fi.Length <= 0 || fi.Length > 80L * 1024 * 1024) continue; }
            catch { continue; }

            lock (Sync)
            {
                if (LoadLocked().TryGetValue(path, out var existing)
                    && existing.Size == fi.Length
                    && existing.ModifiedUtcTicks == fi.LastWriteTimeUtc.Ticks
                    && (existing.Complete || existing.Text.Length > 0))
                    continue;
            }

            bool isPdf = string.Equals(fi.Extension, ".pdf", StringComparison.OrdinalIgnoreCase);
            var (text, kind) = isPdf ? ExtractPdf(path, tools, ct) : (ExtractImageOcr(path, tools, ct), "ocr");
            if (text == null) continue; // tool missing, failed or too slow: try again next time
            if (text.Length > 40_000) text = text[..40_000];
            lock (Sync)
            {
                LoadLocked()[path] = new Entry
                {
                    Path = path,
                    Size = fi.Length,
                    ModifiedUtcTicks = fi.LastWriteTimeUtc.Ticks,
                    Kind = kind,
                    Text = text,
                    Complete = true,
                };
            }
            added++;
            if (sinceSave.Elapsed.TotalSeconds > 30) { Save(); sinceSave.Restart(); }
        }

        lock (Sync)
        {
            // Prune deleted files
            var dead = LoadLocked().Keys.Where(k => !File.Exists(k)).ToList();
            foreach (var d in dead) LoadLocked().Remove(d);
        }
        return added;
    }

    static (string text, string kind) ExtractPdf(string path, ToolInfo tools, CancellationToken ct)
    {
        if (tools.PdfToText != null)
        {
            var txt = RunText(tools.PdfToText, new[] { "-q", "-enc", "UTF-8", path, "-" }, 15000, ct)?.Trim();
            if (txt != null && txt.Count(c => !char.IsWhiteSpace(c)) >= 20)
                return (txt, "pdf");
        }
        // Fallback for scanned PDFs: render up to 3 pages and run tesseract
        if (tools.PdfToPpm != null && tools.Tesseract != null && tools.ChosenLang != null)
        {
            var tmpDir = Path.Combine(Path.GetTempPath(), "orbit-ocr-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                Directory.CreateDirectory(tmpDir);
                var prefix = Path.Combine(tmpDir, "p");
                RunText(tools.PdfToPpm, new[] { "-png", "-r", "150", "-f", "1", "-l", "3", path, prefix }, 25000, ct);
                var sb = new System.Text.StringBuilder();
                bool failed = true;
                foreach (var img in Directory.GetFiles(tmpDir, "*.png").OrderBy(x => x, StringComparer.Ordinal))
                {
                    ct.ThrowIfCancellationRequested();
                    var pageTxt = ExtractImageOcr(img, tools, ct);
                    failed = pageTxt == null;
                    if (failed) break;
                    if (pageTxt.Length > 0) sb.AppendLine(pageTxt);
                }
                return (failed ? null : sb.ToString().Trim(), "ocr");
            }
            catch (OperationCanceledException) { throw; }
            catch { }
            finally { try { Directory.Delete(tmpDir, true); } catch { } }
        }
        return (null, "pdf");
    }

    static string ExtractImageOcr(string path, ToolInfo tools, CancellationToken ct)
    {
        if (tools.Tesseract == null || tools.ChosenLang == null) return null;
        return RunText(tools.Tesseract, new[] { path, "stdout", "-l", tools.ChosenLang, "--psm", "3", "quiet" }, 25000, ct)?.Trim();
    }

    public static List<Hit> Search(string query, int limit = 100)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return new List<Hit>();
        var terms = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = new List<Hit>();
        lock (Sync)
        {
            foreach (var e in LoadLocked().Values)
            {
                if (string.IsNullOrEmpty(e.Text)) continue;
                int first = -1;
                bool all = true;
                foreach (var t in terms)
                {
                    int idx = e.Text.IndexOf(t, StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) { all = false; break; }
                    if (first < 0 || idx < first) first = idx;
                }
                if (!all) continue;
                int start = Math.Max(0, first - 45);
                int len = Math.Min(e.Text.Length - start, 160);
                var snippet = e.Text.Substring(start, len).Replace('\r', ' ').Replace('\n', ' ');
                while (snippet.Contains("  ", StringComparison.Ordinal)) snippet = snippet.Replace("  ", " ");
                if (start > 0) snippet = "…" + snippet;
                if (start + len < e.Text.Length) snippet += "…";
                hits.Add(new Hit(e.Path, Path.GetFileName(e.Path), Path.GetDirectoryName(e.Path) ?? "", e.Kind.ToUpperInvariant(), snippet));
                if (hits.Count >= limit) break;
            }
        }
        return hits;
    }

    /// <summary>What the program prints, or null when it failed or took too long.</summary>
    internal static string RunText(string exe, string[] args, int timeoutMs, CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return null;
            // read both at once: a program stops as soon as either pipe is full
            var stdout = p.StandardOutput.ReadToEndAsync(ct);
            var stderr = p.StandardError.ReadToEndAsync(ct);
            try
            {
                if (!System.Threading.Tasks.Task.WaitAll(new System.Threading.Tasks.Task[] { stdout, stderr }, timeoutMs, ct) || !p.WaitForExit(timeoutMs)) return null;
                return p.ExitCode == 0 ? stdout.Result : null;
            }
            finally { if (!p.HasExited) try { p.Kill(true); } catch { } }
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }
}
