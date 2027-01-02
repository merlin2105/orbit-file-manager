using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.VisualTree;
using SkiaSharp;

namespace Orbit;

/// <summary>
/// "filestest DIR": renaming, undo, archives and photos on throwaway files below DIR (see MainWindow.Test.cs).
/// "filestest DIR media": the slower half, conversion and playback. Cases that need a missing tool are logged as SKIP.
/// Optional: ORBIT_TEST_NOCASE (folder on a drive that ignores case, e.g. FAT or a casefold tmpfs).
/// </summary>
public partial class MainWindow
{
    async Task RunFilesTest(string arg, Action<string> log)
    {
        bool media = arg.EndsWith(" media");
        var root = media ? arg[..^6] : arg;
        void Check(bool ok, string what) => log((ok ? "  PASS " : "  FAIL ") + what);
        string Dir(params string[] p) => Directory.CreateDirectory(Path.Combine(new[] { root }.Concat(p).ToArray())).FullName;
        string Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); return path; }
        string Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;
        string Names(string dir) => string.Join(",", Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal));
        bool Tool(string name) { var ok = IconService.Which(name) != null; if (!ok) log("  SKIP needs " + name); return ok; }
        bool Run(string exe, params string[] args)
        {
            var psi = new ProcessStartInfo(exe) { RedirectStandardInput = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            p.StandardInput.Close();
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        // running child processes of this Orbit
        int Children(string name) => Directory.EnumerateDirectories("/proc").Count(d =>
        {
            try
            {
                var s = File.ReadAllText(d + "/stat");
                var rest = s[(s.LastIndexOf(')') + 2)..].Split(' ');
                return s.Contains("(" + name + ")") && rest[0] != "Z" && rest[1] == Environment.ProcessId.ToString();
            }
            catch { return false; }
        });
        async Task<bool> Until(Func<bool> ok, int ms = 8000) { for (int i = 0; i < ms / 50 && !ok(); i++) await Task.Delay(50); return ok(); }
        async Task<bool> Press(string text, int ms = 4000)
        {
            Button Find() => OwnedOrOpenWindows().SelectMany(w => w.GetVisualDescendants()).OfType<Button>().FirstOrDefault(x => x.Content as string == text && x.IsEffectivelyVisible && x.IsEffectivelyEnabled);
            if (!await Until(() => Find() != null, ms)) return false;
            Find().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            return true;
        }
        async Task Undo() { int n = UndoStack.Count; UndoLastAction(); await Until(() => UndoStack.Count < n); await Task.Delay(400); }
        async Task Batch(string dir, string template, string start)
        {
            Navigate(dir); await Task.Delay(600);
            ShowBatchRename(items.OrderBy(i => i.Name, StringComparer.Ordinal).ToList());
            await Task.Delay(300);
            var boxes = OwnedOrOpenWindows().OfType<BatchRenameDialog>().Single().GetVisualDescendants().OfType<TextBox>().Where(b => b.IsEffectivelyVisible).ToList();
            boxes[0].Text = template; boxes[1].Text = start;
            await Press(Loc.T("Rename"));
            await Task.Delay(600);
        }
        async Task RenameTo(string path, string name) { var f = index[path]; BeginRename(f); f.EditName = name; CommitRename(f); await Task.Delay(300); }

        Environment.SetEnvironmentVariable("ORBIT_TEST_SCRIPT", null); // further windows opened here must not play the script again
        if (media) await Media(); else await Files();
        log("  filestest done");

        async Task Files()
        {
            log("  -- batch rename");
            var n = Dir("n"); foreach (var i in new[] { 1, 2, 3 }) Put($"{n}/{i}.txt", "was " + i);
            S.Tags[n + "/1.txt"] = new() { TagPalette.Names[0] }; S.Tags[n + "/3.txt"] = new() { TagPalette.Names[1] };
            await Batch(n, "#", "2");
            Check(Names(n) == "2.txt,3.txt,4.txt" && Read(n + "/2.txt") == "was 1" && Read(n + "/4.txt") == "was 3", "a number chain moves up: " + Names(n));
            Check(S.Tags.ContainsKey(n + "/2.txt") && S.Tags.ContainsKey(n + "/4.txt") && !S.Tags.ContainsKey(n + "/1.txt") && !S.Tags.ContainsKey(n + "/3.txt"), "tags follow");
            await Undo();
            Check(Names(n) == "1.txt,2.txt,3.txt" && Read(n + "/2.txt") == "was 2" && Read(n + "/3.txt") == "was 3", "undo of the chain: " + Names(n));
            Check(S.Tags.ContainsKey(n + "/1.txt") && S.Tags.ContainsKey(n + "/3.txt") && S.Tags[n + "/3.txt"][0] == TagPalette.Names[1], "... and the tags are back");

            var fo = Dir("fo"); Put(fo + "/a/x", "in a"); Put(fo + "/b/x", "in b");
            await Batch(fo, "dir #", "1");
            Check(Read(fo + "/dir 1/x") == "in a" && Read(fo + "/dir 2/x") == "in b", "folders: " + Names(fo));
            Directory.Delete(fo + "/dir 1", true);
            await Undo();
            Check(Names(fo) == "b" && ToastText.Text.Contains("dir 1"), "undo with one item gone puts the other back and says so: " + ToastText.Text);

            var sw = Dir("sw"); Put(sw + "/a", "A"); Put(sw + "/b", "B"); Put(sw + "/c", "C"); Put(sw + "/other", "O");
            var r = FileOps.RenameAll(new[] { (sw + "/a", sw + "/b"), (sw + "/b", sw + "/a"), (sw + "/c", sw + "/other") });
            Check(Read(sw + "/a") == "B" && Read(sw + "/b") == "A" && Read(sw + "/c") == "C" && Read(sw + "/other") == "O" && r.Done.Count == 2 && r.Errors.Count == 1 && Names(sw) == "a,b,c,other", "swap works, an existing file is never overwritten");
            if (Environment.UserName != "root") // (root may write anywhere)
            {
                File.SetUnixFileMode(sw, (UnixFileMode)0b101_000_000);
                r = FileOps.RenameAll(new[] { (sw + "/a", sw + "/b"), (sw + "/b", sw + "/a") });
                File.SetUnixFileMode(sw, (UnixFileMode)0b111_000_000);
                Check(r.Done.Count == 0 && r.Errors.Count == 2 && Names(sw) == "a,b,c,other", "read-only folder: nothing renamed");
            }
            var ne = Dir("ne"); Put(ne + "/f/in", "x");
            r = FileOps.RenameAll(new[] { (ne + "/f", ne + "/g"), (ne + "/f/in", ne + "/f/out") });
            Check(Read(ne + "/g/out") == "x", "a folder and an item inside it");
            Check(UndoStack.RenameBackAll(r.Done) == null && Read(ne + "/f/in") == "x", "... and back");
            // a circle that breaks after its first steps: the last name is too long for the drive
            var cy = Dir("cy"); Put(cy + "/a", "A"); Put(cy + "/b", "B"); Directory.CreateDirectory(cy + "/b2");
            r = FileOps.RenameAll(new[] { (cy + "/a", cy + "/" + new string('x', 300)), (cy + "/b", cy + "/a") });
            Check(r.Done.Count == 0 && Names(cy) == "a,b,b2" && Read(cy + "/a") == "A" && Read(cy + "/b") == "B", "a failing link in the chain stops those behind it, nothing is lost");

            log("  -- hard links and case");
            var hl = Dir("hl"); Put(hl + "/a.txt", "one"); Run("ln", hl + "/a.txt", hl + "/A.txt");
            Check(FileOps.NameTaken(hl + "/a.txt", hl + "/A.txt"), "two hard links are two names");
            if (Environment.GetEnvironmentVariable("ORBIT_TEST_NOCASE") is { Length: > 0 } nc)
            {
                Put(nc + "/a.txt", "a"); Put(nc + "/b.txt", "b"); Put(nc + "/sub/x", "x");
                Navigate(nc); await Task.Delay(700);
                await RenameTo(nc + "/a.txt", "A.txt"); await RenameTo(nc + "/sub", "SUB");
                Check(Names(nc) == "A.txt,SUB,b.txt" && Read(nc + "/SUB/x") == "x", "only the case changes: " + Names(nc));
                await RenameTo(nc + "/A.txt", "B.txt");
                Check(Names(nc) == "A.txt,SUB,b.txt" && Read(nc + "/b.txt") == "b", "another file's name is refused");
                await Undo(); await Undo();
                Check(Names(nc) == "a.txt,b.txt,sub", "undo: " + Names(nc));
                r = FileOps.RenameAll(new[] { (nc + "/a.txt", nc + "/A.TXT"), (nc + "/b.txt", nc + "/B.TXT"), (nc + "/sub", nc + "/Sub") });
                Check(Names(nc) == "A.TXT,B.TXT,Sub" && r.Errors.Count == 0, "batch: " + Names(nc));
            }
            else log("  SKIP ORBIT_TEST_NOCASE not set");

            log("  -- links to folders");
            var lf = Dir("lf"); Put(lf + "/real/f", "f"); File.CreateSymbolicLink(lf + "/link", "real");
            Navigate(lf); await Task.Delay(600);
            await RenameTo(lf + "/link", "link2");
            Check(new FileInfo(lf + "/link2").LinkTarget == "real", "rename: " + Names(lf));
            var ld = Dir("ld");
            FileOps.Copy(new[] { lf + "/link2" }, ld, this, false); await Until(() => new FileInfo(ld + "/link2").LinkTarget != null);
            Check(new FileInfo(ld + "/link2").LinkTarget == "real" && Names(ld) == "link2", "copy: " + Names(ld));
            File.Delete(ld + "/link2");
            FileOps.Move(new[] { lf + "/link2" }, ld, this); await Until(() => Names(lf) == "real"); await Task.Delay(300);
            Check(new FileInfo(ld + "/link2").LinkTarget == "real" && Names(lf) == "real" && Read(lf + "/real/f") == "f", "move: " + Names(ld));
            await Undo(); Check(Names(lf) == "link2,real" && Names(ld) == "", "... and back"); await Undo();

            log("  -- undo");
            var u = Dir("u"); var v = Dir("v"); Put(u + "/t.txt", "t"); Put(u + "/gone.txt", "g"); Put(u + "/stays.txt", "s");
            Navigate(u); await Task.Delay(600);
            S.Tags[u + "/t.txt"] = new() { TagPalette.Names[0] };
            await RenameTo(u + "/t.txt", "t2.txt");
            Check(S.Tags.ContainsKey(u + "/t2.txt"), "a renamed file keeps its tag");
            int before = UndoStack.Count;
            FileOps.Move(new[] { u + "/gone.txt", u + "/stays.txt" }, v, this);
            await Until(() => UndoStack.Count > before);
            File.Delete(v + "/gone.txt");
            await Undo();
            Check(Read(u + "/stays.txt") == "s" && UndoStack.Count == before, "a move with a missing item: the rest comes back, the entry is gone");
            await Undo();
            Check(Read(u + "/t.txt") == "t" && S.Tags.ContainsKey(u + "/t.txt") && !S.Tags.ContainsKey(u + "/t2.txt") && index[u + "/t.txt"].Tags.Count == 1, "the entry below it works, with the tag");
            FileOps.Move(new[] { u + "/t.txt" }, v, this);
            await Until(() => File.Exists(v + "/t.txt")); await Task.Delay(300);
            await Undo();
            Check(Read(u + "/t.txt") == "t" && index[u + "/t.txt"].Tags.Count == 1, "undo of a move: the tag is there");

            log("  -- spaces");
            var sp = Dir(" lead and trail "); Put(sp + "/ f ", "f");
            Navigate(sp); await Task.Delay(600);
            Check(current.Path == sp && items.Count == 1, "a folder with spaces around its name opens: [" + current.Path + "]");
            await RenameTo(sp + "/ f ", " f ");
            Check(Names(sp) == " f ", "leaving the name box unchanged renames nothing");
            await RenameTo(sp + "/ f ", "g ");
            Check(Names(sp) == "g", "renaming: [" + Names(sp) + "]");
            var end = Dir("trail ");
            Navigate(root); await Task.Delay(500);
            GoToAddress(end); await Task.Delay(500);
            Check(current.Path == end, "... and opens from the address bar");
            Navigate(root); await Task.Delay(500);
            await RenameTo(sp, "trimmed");
            Check(Directory.Exists(root + "/trimmed"), "the folder itself can be renamed");

            log("  -- archives");
            var ar = Dir("ar");
            Put(ar + "/in/run.sh", "#!/bin/sh"); File.SetUnixFileMode(ar + "/in/run.sh", (UnixFileMode)0b111_101_101);
            Put(ar + "/in/private", "p"); File.SetUnixFileMode(ar + "/in/private", (UnixFileMode)0b110_000_000);
            Put(ar + "/in/README", "upper"); Put(ar + "/in/readme", "lower"); Put(ar + "/in/Docs/a", "1"); Put(ar + "/in/docs/a", "2");
            var when = new DateTime(2020, 5, 6, 7, 8, 10);
            foreach (var x in new[] { "/in/run.sh", "/in/README" }) File.SetLastWriteTime(ar + x, when);
            Archives.CompressToZip(new[] { ar + "/in" }, ar + "/t.zip");
            if (IconService.Which("7z") is { } z7) Run(z7, "a", "-bso0", ar + "/t.7z", ar + "/in");
            File.CreateSymbolicLink(ar + "/in/Docs/up", "../README"); Run("ln", ar + "/in/run.sh", ar + "/in/Docs/hard.sh"); Directory.SetLastWriteTime(ar + "/in/Docs", when);
            foreach (var (ext, flag) in new[] { ("tar", "-cf"), ("tar.gz", "-czf"), ("tar.bz2", "-cjf"), ("tar.xz", "-cJf") }) Run("tar", "-C", ar, flag, ar + "/t." + ext, "in");
            foreach (var file in Directory.GetFiles(ar, "t.*"))
            {
                var o = Dir("out" + Path.GetExtension(file)); var refused = new List<string>();
                try { await Task.Run(() => Archives.Extract(file, new[] { "" }, o, null, refused)); } catch (Exception ex) { Check(false, file + ": " + ex.Message); continue; }
                var i = o + "/in/"; var name = Path.GetFileName(file);
                Check(Read(i + "README") == "upper" && Read(i + "readme") == "lower" && Read(i + "Docs/a") == "1" && Read(i + "docs/a") == "2", name + ": README and readme");
                Check(File.GetUnixFileMode(i + "run.sh") == (UnixFileMode)0b111_101_101 && File.GetUnixFileMode(i + "private") == (UnixFileMode)0b110_000_000, $"{name}: rights {File.GetUnixFileMode(i + "run.sh")}");
                Check(Math.Abs((File.GetLastWriteTime(i + "README") - when).TotalSeconds) <= 2, name + ": date " + File.GetLastWriteTime(i + "README"));
                if (!file.Contains(".tar")) continue;
                Check(new FileInfo(i + "Docs/up").LinkTarget == "../README" && Read(i + "Docs/hard.sh") == "#!/bin/sh" && Read(i + "run.sh") == "#!/bin/sh" && refused.Count == 0, name + ": links");
                Check(Directory.GetLastWriteTime(i + "Docs") == when, name + ": folder date");
            }
            var one = Archives.Extract(ar + "/t.tar", new[] { "in/README" }, Dir("one"));
            Check(Names(root + "/one") == "README" && one.Count == 1 && Read(root + "/one/README") == "upper", "README alone: " + Names(root + "/one"));
            foreach (var hard in new[] { "in/run.sh", "in/Docs/hard.sh" }) // one of them is the stored file, the other only the link
                Check(Read(Archives.ExtractToTemp(new[] { Archives.Make(ar + "/t.tar.xz", hard) }).FirstOrDefault() ?? "") == "#!/bin/sh", "alone: " + hard);
            Check(Archives.List(Archives.Make(ar + "/t.zip", "in")).Count(f => f.Name.Equals("readme", StringComparison.OrdinalIgnoreCase)) == 2, "both are listed");

            var victim = Dir("victim"); Put(victim + "/keep", "keep"); var eo = Dir("evil", "x");
            using (var t = new TarWriter(File.Create(root + "/evil.tar")))
            {
                void Link(string name, string to, TarEntryType type = TarEntryType.SymbolicLink) => t.WriteEntry(new PaxTarEntry(type, name) { LinkName = to });
                void Data(string name) => t.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes("evil")) });
                Data("first");
                Link("abs", victim); Data("abs/keep2");
                Link("rel", "../../victim"); Data("rel/keep2");
                Link("here", "."); Link("here/up", ".."); Data("up/escaped1");
                Data("real/f"); Link("real/back", ".."); Link("real/back/up3", "../../victim"); Data("up3/keep");
                Link("trick", "here/../../victim"); Data("trick/keep2");
                Data("good/f"); Link("sub", "good"); Data("sub/g");
                Link("passwd", "../../victim/keep", TarEntryType.HardLink);
                Link("again", "first"); Data("again");
                Data("../../victim/slip");
            }
            var no = new List<string>();
            try { await Task.Run(() => Archives.Extract(root + "/evil.tar", new[] { "" }, eo, null, no)); } catch (Exception ex) { Check(false, "extraction stopped: " + ex.Message); }
            Check(Names(victim) == "keep" && Read(victim + "/keep") == "keep" && Names(root + "/evil") == "x", "nothing is written outside: " + Names(root + "/evil"));
            var outside = Directory.EnumerateFileSystemEntries(eo, "*", new EnumerationOptions { AttributesToSkip = 0 }).Where(x => new FileInfo(x).LinkTarget != null && !Posix.IsInside(x, eo)).ToList();
            Check(outside.Count == 0 && Read(eo + "/good/g") == "evil" && Read(eo + "/again") == "evil" && Read(eo + "/first") == "evil", "no link leads outside, links inside work; refused: " + string.Join(", ", no));
            Navigate(root); await Task.Delay(500);
            int windows = OwnedOrOpenWindows().Count();
            ExtractArchiveFiles(new List<FileItem> { FileItem.TryFromPath(root + "/evil.tar") }, true);
            Check(await Until(() => OwnedOrOpenWindows().Count() > windows, 5000), "the user is told what was left out");
            foreach (var w in OwnedWindows.ToList()) w.Close();

            log("  -- photos");
            if (Tool("magick") && Tool("exiv2"))
            {
                var ph = Dir("ph");
                Run("magick", "(", "-size", "60x40", "xc:red", "xc:blue", "+append", ")", "(", "-size", "60x40", "xc:green", "xc:yellow", "+append", ")", "-append", "-quality", "100", ph + "/base.jpg");
                static string Corners(SKBitmap b)
                {
                    string At(double x, double y) { var c = b.GetPixel((int)(b.Width * x), (int)(b.Height * y)); return c.Red > 150 ? c.Green > 150 ? "y" : "r" : c.Blue > 150 ? "b" : "g"; }
                    return $"{b.Width}x{b.Height} " + At(.1, .1) + At(.9, .1) + At(.1, .9) + At(.9, .9);
                }
                var bad = new List<string>();
                for (int o = 1; o <= 8; o++)
                {
                    var p = $"{ph}/o{o}.jpg"; File.Copy(ph + "/base.jpg", p);
                    Run("exiv2", "-M", "set Exif.Image.Orientation " + o, p);
                    Run("magick", p, "-auto-orient", $"{ph}/want{o}.png");
                    using var want = SKBitmap.Decode($"{ph}/want{o}.png");
                    using var got = SKBitmap.Decode(Converter.EncodeImage(p, Converter.ImageFormats[1], 90, 0));
                    using var small = SKBitmap.Decode(Converter.EncodeImage(p, Converter.ImageFormats[0], 90, 60));
                    using var ms = new MemoryStream();
                    using (var fs = File.OpenRead(p)) Orbit.Render.Fit(fs, 60).Save(ms);
                    using var fit = SKBitmap.Decode(ms.ToArray());
                    var d = Orbit.Render.Dimensions(p);
                    if (Corners(want) != Corners(got) || Corners(small) != Corners(fit) || Corners(small)[^4..] != Corners(want)[^4..] || d != (want.Width, want.Height))
                        bad.Add($"{o}: want {Corners(want)}, converted {Corners(got)}, small {Corners(small)}, shown {Corners(fit)}, size {d}");
                    await ApplyMagickEdit(p, new[] { "-strip" });
                    using var stripped = SKBitmap.Decode(p);
                    using var codec = SKCodec.Create(p);
                    if (Corners(stripped) != Corners(want) || codec.EncodedOrigin != SKEncodedOrigin.TopLeft) bad.Add($"{o}: stripped {Corners(stripped)} {codec.EncodedOrigin}");
                }
                Check(bad.Count == 0, "all 8 orientations: shown, shrunk, converted, EXIF removed " + string.Join(" | ", bad));
                var r6 = ph + "/rot.jpg"; File.Copy(ph + "/base.jpg", r6); Run("exiv2", "-M", "set Exif.Image.Orientation 6", r6);
                await ApplyMagickEdit(r6, new[] { "-rotate", "90" }); // base rbgy, upright gryb, turned once more ygbr
                using (var turned = SKBitmap.Decode(Converter.EncodeImage(r6, Converter.ImageFormats[1], 90, 0))) Check(Corners(turned) == "120x80 ygbr", "turning a sideways photo by 90 degrees: " + Corners(turned));

                string Exposure(params string[] set)
                {
                    var p = ph + "/exif.jpg"; File.Copy(ph + "/base.jpg", p, true);
                    foreach (var x in set) Run("exiv2", "-M", "set Exif.Photo." + x, p);
                    return ReadExif(p).FirstOrDefault(x => x.label == Loc.T("Exposure")).value;
                }
                var e1 = Exposure("FNumber 28/10", "ExposureTime 10/1250", "FocalLength 500/10", "ISOSpeedRatings 200");
                Check(e1 == "50 mm  ·  f/2.8  ·  1/125 s  ·  ISO 200", "EXIF: " + e1);
                var e2 = Exposure("FNumber 8/1", "ExposureTime 25/10", "FocalLength 0/0");
                Check(e2 == "f/8  ·  2.5 s", "EXIF: " + e2);
            }
        }

        async Task Media()
        {
            var c = Dir("conv");
            if (Tool("ffmpeg"))
            {
                log("  -- conversion");
                Run("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc=duration=1:size=321x241:rate=10", "-pix_fmt", "yuv444p", "-c:v", "ffv1", c + "/odd.mkv");
                var err = await Converter.RunFfmpegAsync(Converter.FindFfmpeg(), c + "/odd.mkv", c + "/odd.mp4", Converter.VideoFormats[0]);
                Check(err == null && new FileInfo(c + "/odd.mp4").Length > 1000, "odd video size to MP4: " + err);
                Run("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc2=duration=60:size=1920x1080:rate=30", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "40", c + "/long.mkv");
                OpenConvertPaths(new List<string> { c + "/long.mkv" });
                Check(await Press("Convert to MP4") && await Until(() => Children("ffmpeg") > 0 && File.Exists(c + "/long.mp4")), "conversion runs");
                await Task.Delay(700);
                await Press(Loc.T("Cancel"));
                Check(await Until(() => Children("ffmpeg") == 0 && !File.Exists(c + "/long.mp4"), 3000), "cancelled: ffmpeg is gone and so is the unfinished file");
                Check(await Press("Convert to MP4") && await Until(() => File.Exists(c + "/long.mp4")), "it can be started again");
                OwnedOrOpenWindows().OfType<ConvertWindow>().Single().Close();
                Check(await Until(() => Children("ffmpeg") == 0 && !File.Exists(c + "/long.mp4"), 3000), "closing the window cancels too");

                if (Tool("magick"))
                {
                    Run("magick", "-size", "4000x3000", "xc:gray", "+noise", "Random", "-quality", "95", c + "/big.jpg");
                    OpenConvertPaths(new List<string> { c + "/big.jpg" });
                    var win = OwnedOrOpenWindows().OfType<ConvertWindow>().Single();
                    Check(await Until(() => Children("magick") == 1, 15000), "the estimate runs");
                    var slider = win.GetVisualDescendants().OfType<Slider>().Single();
                    int most = 0;
                    for (int q = 45; q < 95; q++) { slider.Value = q; await Task.Delay(30); if (q > 55) most = Math.Max(most, Children("magick")); }
                    Check(most == 0, $"moving the slider stops it and starts nothing ({most})");
                    await Until(() => Children("magick") == 1, 15000);
                    win.Close(); await Task.Delay(1200);
                    Check(Children("magick") == 0, "closing the window ends the estimate");
                }
            }
            if (Tool("mpv") && Tool("ffmpeg"))
            {
                log("  -- music");
                Put(Xdg.Config + "/mpv/mpv.conf", "ao=null\nlog-file=" + root + "/mpv.log\n"); // silent
                var m = Dir("music");
                foreach (var i in new[] { 1, 2, 3 }) Run("ffmpeg", "-v", "error", "-f", "lavfi", "-i", $"sine=frequency={i * 200}:duration=60", $"{m}/{i}.mp3");
                var w = new MainWindow(m, null); w.Show();
                await Until(() => w.items.Count == 3); await Task.Delay(500);
                w.TilePlay_Click(new Button { Tag = w.index[m + "/3.mp3"] }, new Avalonia.Interactivity.RoutedEventArgs());
                await Task.Delay(500);
                var st = AudioPlayer.Snapshot();
                var played = File.ReadAllLines(root + "/mpv.log").Where(l => l.Contains("Playing: ")).Select(l => l[(l.LastIndexOf('/') + 1)..]).ToList();
                Check(st.Active && st.Path == m + "/3.mp3" && string.Join(",", played) == "3.mp3", "only the chosen track starts: " + string.Join(",", played));
                var order = w.view.Where(i => !i.IsGroupHeader).Select(i => i.FullPath).ToList();
                AudioPlayer.Next(); await Task.Delay(400);
                Check(order.Count == 3 && AudioPlayer.Snapshot().Path == order[(order.IndexOf(m + "/3.mp3") + 1) % 3], "next follows the order shown: " + string.Join(",", order.Select(Path.GetFileName)));
                w.Close(); await Task.Delay(500);
                Check(!AudioPlayer.Snapshot().Active, "music ends with its window");
                AudioPlayer.Shutdown(); await Task.Delay(300);

                Run("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc=duration=60:size=320x240:rate=10", "-f", "lavfi", "-i", "sine=duration=60", "-shortest", m + "/v.mp4");
                foreach (var (file, wait, how) in new[] { ("/v.mp4", 0, "window"), ("/v.mp4", 1500, "window"), ("/1.mp3", 0, "window"), ("/v.mp4", 0, "preview"), ("/v.mp4", 1500, "preview"), ("/1.mp3", 0, "preview") })
                {
                    w = new MainWindow(m, null); w.Show();
                    await Until(() => w.items.Count == 4); await Task.Delay(300);
                    w.ActiveList.SelectedItem = w.index[m + file]; w.OpenPreview();
                    await Task.Delay(wait);
                    int running = Children("mpv");
                    if (how == "window") w.Close(); else w.ClosePreview();
                    await Task.Delay(1500);
                    Check(Children("mpv") == 0 && Children("ffmpeg") == 0 && (wait == 0 || running == 1), $"{file} stops with its {how} after {wait} ms");
                    if (how != "window") w.Close();
                }
            }
        }
    }
}
