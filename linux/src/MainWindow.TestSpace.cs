using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Orbit;

/// <summary>Test command "spacetest DIR": the collection in the disk space window.</summary>
public partial class MainWindow
{
    static SpaceWindow OpenSpaceWindow => (Avalonia.Application.Current.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<SpaceWindow>().LastOrDefault();

    async Task RunSpaceTest(string dir, Action<string> log)
    {
        void Check(bool ok, string what) => log((ok ? "  PASS " : "  FAIL ") + what);
        string Put(string path, int kb) { path = Path.Combine(dir, path); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, new byte[kb * 1024]); return path; }
        Put("a/one.bin", 300); Put("a/inner/two.bin", 100); Put("b/three.bin", 200); Put("c/four.bin", 150); Put("keep/five.bin", 250); Put("file.bin", 120); Put("d/x/six.bin", 90);
        string P(string n) => Path.Combine(dir, n);
        OpenSpace(dir);
        await Task.Delay(300);
        var w = OpenSpaceWindow;
        async Task Ready() { await Task.Delay(100); await Until(() => w.TestReady, 5000); await Task.Delay(150); }
        await Ready();

        log("  -- the numbers");
        var deep = P("numbers/one/two");
        Put("numbers/one/two/plain.bin", 64); Put("numbers/other/z.bin", 32); Put("numbers/secret/hidden.bin", 16);
        File.CreateSymbolicLink(P("numbers/link.bin"), P("keep/five.bin"));
        Directory.CreateSymbolicLink(P("numbers/linked"), P("keep"));
        using (var hole = File.Create(P("numbers/one/hole.bin"))) hole.SetLength(50_000_000);
        System.Diagnostics.Process.Start("ln", new[] { P("numbers/other/z.bin"), P("numbers/one/two/again.bin") })!.WaitForExit();
        File.SetUnixFileMode(P("numbers/secret"), UnixFileMode.None);
        SpaceScan Fresh(string at, SpaceScan s = null) { s ??= new SpaceScan(); s.Read(at, new(), null, default); return s; }
        var full = Fresh(P("numbers"));
        var sum = full.Find(P("numbers"));
        Check(sum.Size == 96 * 1024 && sum.Files == 4, $"holes, links and second names don't count ({sum.Size} bytes, {sum.Files} files)");
        Check(sum.Unreadable == 1 && full.Find(P("numbers/one")).Unreadable == 0, "a folder without permission is reported where it is");
        var climbing = Fresh(deep);
        long alone = climbing.Find(deep).Size;
        Fresh(P("numbers/one"), climbing); Fresh(P("numbers"), climbing);
        Check(alone == 96 * 1024 && climbing.Find(P("numbers")).Size == sum.Size && climbing.Find(P("numbers")).Files == 4 && climbing.Find(deep).Size == full.Find(deep).Size, "going up level by level gives the same as reading it at once");
        Check(full.FilesIn(deep).Sum(f => f.Size) + full.FilesIn(P("numbers/other")).Sum(f => f.Size) == 96 * 1024, "the bubbles of the files add up to the same");
        Check(Fresh(P("numbers/linked")).Find(P("numbers/linked")).Size is var linked and > 0 && linked == Fresh(P("keep")).Find(P("keep")).Size, "started on a link to a folder");
        File.SetUnixFileMode(P("numbers/secret"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(P("numbers"), true);

        log("  -- dragging");
        w.TestDrag("keep", drop: false, distance: 2);
        Check(w.TestSelected == "keep" && w.TestCollected.Length == 0, "a click still selects");
        Check(w.TestDrag("b", drop: false) && w.TestCollected.Length == 0 && w.TestSelected == "keep", "dropped next to the zone: nothing happens");
        Check(w.TestDrag("b") && w.TestDrag("file.bin") && w.TestCollected.SequenceEqual(new[] { P("b"), P("file.bin") }), "folders and files can be dragged in");
        w.TestDrag("b");
        Check(w.TestCollected.Length == 2, "nothing twice");
        w.TestTakeOut("b");
        Check(w.TestCollected.SequenceEqual(new[] { P("file.bin") }), "the red x takes it out again");

        log("  -- zooming");
        async Task Landed() { await Task.Delay(50); await Until(() => !w.TestFlying, 8000); }
        double small = w.TestRadius("d");
        var start = w.TestPlace("d");
        w.TestFly("d", 5); await Landed();
        var near = w.TestPlace("d");
        Check(w.TestZoom > 3 && Math.Abs(near.X - start.X) < 1 && Math.Abs(near.Y - start.Y) < 1, $"the wheel flies to the pointer (×{w.TestZoom:0.0})");
        Check(w.TestRadius("d") > small * 3 && w.TestReadable("d") && w.TestStars == 1, "close up its name can be read, among stars");
        w.TestPan(-30, 0);
        Check(Math.Abs(w.TestPlace("d").X - near.X + 30) < 1, "the view can be moved");
        double before = w.TestZoom;
        w.TestDrag("d", drop: false, distance: 2);
        Check(w.TestSelected == "d" && w.TestZoom == before, "selecting keeps the view");
        Check(w.TestDrag("d") && w.TestCollected.Contains(P("d")), "collecting works close up too");
        w.TestTakeOut("d");
        w.TestFly("d", 100); await Landed();
        Check(w.TestZoom <= 16, $"there is an end to it (×{w.TestZoom:0.0})");
        w.TestFly("d", -100); await Landed();
        Check(w.TestZoom == 1 && Math.Abs(w.TestPlace("d").X - start.X) < 1 && Math.Abs(w.TestPlace("d").Y - start.Y) < 1 && w.TestStars == 0, "and back to the same overview, everything at rest");
        w.TestFly("a", 4); await Landed();

        log("  -- across folders");
        w.TestOpen(P("a")); await Ready();
        await Landed();
        Check(w.TestZoom == 1 && w.TestStars == 0, "another folder starts with the overview");
        Check(w.TestDrag("inner") && w.TestCollected.Length == 2, "the collection stays in another folder");
        w.TestOpen(dir); await Ready();
        Check(w.TestDrag("a") && w.TestCollected.SequenceEqual(new[] { P("file.bin"), P("a") }) && w.TestSize == (400 + 120) * 1024, $"a folder takes its contents along, counted once ({Fmt.Size(w.TestSize)})");
        w.TestOpen(P("a")); await Ready();
        w.TestDrag("inner");
        Check(w.TestCollected.Length == 2, "what's inside a collected folder can't be added");

        log("  -- what must not be collected");
        w.TestOpen(Path.GetDirectoryName(Home)); await Ready();
        w.TestDrag(Path.GetFileName(Home));
        Check(w.TestCollected.Length == 2 && w.TestNote != null, $"the home folder ({w.TestNote})");

        log("  -- deleting");
        w.TestOpen(P("a")); await Ready();
        w.TestDelete(permanently: false); await Ready();
        Check(!Directory.Exists(P("a")) && !File.Exists(P("file.bin")) && Directory.Exists(P("keep")) && Directory.Exists(P("b")) && w.TestCollected.Length == 0, "only the collected items are gone");
        Check(RecycleBin.List().Count(f => f.OriginalPath == P("a") || f.OriginalPath == P("file.bin")) == 2, "they are in the Trash");
        Check(w.TestRoot == dir, "looking into a deleted folder: back to its parent");
        int inTrash = RecycleBin.List().Count;
        w.TestDrag("b"); w.TestDrag("c");
        w.TestDelete(permanently: true); await Ready();
        Check(!Directory.Exists(P("b")) && !Directory.Exists(P("c")) && Directory.Exists(P("keep")) && RecycleBin.List().Count == inTrash, "deleted for good: gone and not in the Trash");
        File.SetUnixFileMode(P("d"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        w.TestOpen(P("d")); await Ready();
        w.TestDrag("x");
        w.TestOpen(dir); await Ready();
        w.TestDelete(permanently: true); await Ready();
        Check(Directory.Exists(P("d/x")) && w.TestCollected.SequenceEqual(new[] { P("d/x") }), "what can't be deleted stays in the collection");
        File.SetUnixFileMode(P("d"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        w.Close();
        log("  spacetest done");
    }
}
