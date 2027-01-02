using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Orbit;

/// <summary>
/// "safetytest DIR": plays the cases in which files could get lost, on throwaway files below DIR (see MainWindow.Test.cs).
/// Optional: ORBIT_TEST_OTHER (folder on another drive), ORBIT_TEST_SMALL (folder on a tiny drive),
/// ORBIT_TEST_SFTP ("port|keyfile|remote folder" of a throwaway SSH server on 127.0.0.1).
/// </summary>
public partial class MainWindow
{
    async Task RunSafetyTest(string root, Action<string> log)
    {
        void Check(bool ok, string what) => log((ok ? "  PASS " : "  FAIL ") + what);
        string Dir(params string[] p) => Directory.CreateDirectory(Path.Combine(new[] { root }.Concat(p).ToArray())).FullName;
        string Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); return path; }
        string Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;
        bool NoParts(string dir) => !Directory.EnumerateFiles(dir, "*.orbit-part", SearchOption.AllDirectories).Any();

        // presses a dialog button as soon as a dialog shows it; returns false when none came
        async Task<bool> Press(string text, int ms = 4000)
        {
            for (int i = 0; i < ms / 50; i++)
            {
                var b = OwnedOrOpenWindows().SelectMany(w => w.GetVisualDescendants()).OfType<Button>().FirstOrDefault(x => x.Content as string == text && x.IsEffectivelyVisible);
                if (b != null) { b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); return true; }
                await Task.Delay(50);
            }
            return false;
        }
        async Task Do(bool move, string src, string dest, string answer)
        {
            var done = new TaskCompletionSource();
            if (move) FileOps.Move(new[] { src }, dest, this, () => done.TrySetResult());
            else FileOps.Copy(new[] { src }, dest, this, false, () => done.TrySetResult());
            if (answer != null) Check(await Press(answer), $"asked, answered “{answer}”");
            if (await Task.WhenAny(done.Task, Task.Delay(15000)) != done.Task) Check(false, "finished in time: " + src);
        }

        log("  -- replace");
        var a = Dir("a"); var b = Dir("b");
        Put(a + "/x.txt", "new"); Put(b + "/x.txt", "old");
        await Do(false, a + "/x.txt", b, "Replace");
        Check(Read(b + "/x.txt") == "new" && Read(a + "/x.txt") == "new" && NoParts(b), "copy replaces");

        Put(a + "/locked.txt", "new"); Put(b + "/locked.txt", "old");
        File.SetUnixFileMode(a + "/locked.txt", UnixFileMode.None);
        await Do(false, a + "/locked.txt", b, "Replace");
        Check(Read(b + "/locked.txt") == "old" && NoParts(b), "unreadable source: the old file survives");

        File.CreateSymbolicLink(root + "/linkToA", a);
        Put(a + "/only.txt", "only copy");
        await Do(false, root + "/linkToA/only.txt", a, null);
        Check(Read(a + "/only.txt") == "only copy" && Read(a + "/only (2).txt") == "only copy", "copy onto itself through a link makes a second copy");
        await Do(true, root + "/linkToA/only.txt", a, null);
        Check(Read(a + "/only.txt") == "only copy", "move onto itself through a link keeps the file");

        var l1 = Dir("l1"); var l2 = Dir("l2");
        Put(l2 + "/f.txt", "target"); File.CreateSymbolicLink(l1 + "/f.txt", l2 + "/f.txt");
        await Do(false, l1 + "/f.txt", l2, null);
        Check(Read(l2 + "/f.txt") == "target", "copying a link onto its own target keeps the target");

        var c = Dir("c"); var d = Dir("d");
        Put(c + "/same", "file"); Put(d + "/same/inner.txt", "folder content");
        await Do(false, c + "/same", d, "Replace");
        Check(Read(d + "/same") == "file" && RecycleBin.List(default).Any(f => f.Name == "same"), "a file replacing a folder sends the folder to the Trash");

        File.CreateSymbolicLink(d + "/toDir", a); Put(c + "/toDir", "plain");
        await Do(false, c + "/toDir", d, "Replace");
        Check(Read(d + "/toDir") == "plain" && Directory.Exists(a) && File.Exists(a + "/x.txt"), "replacing a link to a folder leaves that folder alone");

        log("  -- folders");
        var outer = Dir("outer"); Put(outer + "/one.txt", "1"); var sub = Dir("outer", "sub");
        File.CreateSymbolicLink(root + "/linkToSub", sub);
        await Do(false, outer, root + "/linkToSub", null);
        Check(!Directory.Exists(sub + "/outer"), "a folder can't be copied into itself through a link");
        try { await Task.Run(() => FileOps.CopyTree(outer, sub + "/copy")); Check(false, "CopyTree into itself refused"); } catch (IOException) { Check(!Directory.Exists(sub + "/copy"), "CopyTree into itself refused"); }
        Navigate(outer); await Task.Delay(500);
        OpenSplit(sub); await Task.Delay(700);
        CompareFolders_Click(null, null); await Task.Delay(700);
        Check(!OwnedOrOpenWindows().Any(), "comparing a folder with its own subfolder is refused");

        var priv = Dir("priv"); Put(priv + "/s.txt", "secret"); File.SetUnixFileMode(priv, (UnixFileMode)0b111_000_000);
        await Task.Run(() => FileOps.CopyTree(priv, root + "/privCopy"));
        Check(File.GetUnixFileMode(root + "/privCopy") == (UnixFileMode)0b111_000_000, "a private folder stays private when copied");

        var outside = Dir("outside"); Put(outside + "/keep.txt", "keep"); File.SetUnixFileMode(outside, (UnixFileMode)0b101_000_000);
        var ro = Dir("ro", "in"); Put(ro + "/f", "x"); File.CreateSymbolicLink(ro + "/link", outside); File.SetUnixFileMode(ro, (UnixFileMode)0b101_000_000);
        await Task.Run(() => FileOps.DeletePermanently(root + "/ro"));
        Check(!Directory.Exists(root + "/ro") && Read(outside + "/keep.txt") == "keep" && File.GetUnixFileMode(outside) == (UnixFileMode)0b101_000_000, "deleting read-only folders doesn't touch what links point to");
        File.SetUnixFileMode(outside, (UnixFileMode)0b111_000_000);

        if (Environment.GetEnvironmentVariable("ORBIT_TEST_OTHER") is { Length: > 0 } other)
        {
            log("  -- other drive");
            var m = Dir("m"); Put(m + "/deep/f.txt", "moved"); File.CreateSymbolicLink(m + "/deep/l", "f.txt");
            File.SetUnixFileMode(m + "/deep/f.txt", (UnixFileMode)0b111_101_000);
            File.CreateSymbolicLink(root + "/toOther", other);
            Put(root + "/second.txt", "second");
            var done = new TaskCompletionSource();
            FileOps.Move(new[] { m + "/deep", root + "/second.txt" }, root + "/toOther", this, () => done.TrySetResult());
            await Task.WhenAny(done.Task, Task.Delay(15000));
            Check(Read(other + "/deep/f.txt") == "moved" && new FileInfo(other + "/deep/l").LinkTarget == "f.txt" && !Directory.Exists(m + "/deep") && File.GetUnixFileMode(other + "/deep/f.txt") == (UnixFileMode)0b111_101_000,
                "folder moves to another drive through a link, with rights and links");
            Check(Read(other + "/second.txt") == "second", "the rest of the selection moves too");
        }
        if (Environment.GetEnvironmentVariable("ORBIT_TEST_SMALL") is { Length: > 0 } small)
        {
            log("  -- full drive");
            Put(small + "/big.bin", "precious");
            File.WriteAllBytes(a + "/big.bin", new byte[20_000_000]);
            await Do(true, a + "/big.bin", small, "Replace");
            Check(Read(small + "/big.bin") == "precious" && new FileInfo(a + "/big.bin").Length == 20_000_000 && NoParts(small), "drive full: old file and source survive, no leftovers");
        }

        log("  -- archives");
        var z = Dir("z"); Put(z + "/in/n.txt", "from zip"); Directory.CreateDirectory(z + "/in/empty");
        File.CreateSymbolicLink(z + "/in/broken", "nowhere"); File.CreateSymbolicLink(z + "/in/loop", z + "/in");
        var skipped = new List<string>();
        await Task.Run(() => Archives.CompressToZip(new[] { z + "/in" }, z + "/t.zip", skipped));
        using (var zip = ZipFile.OpenRead(z + "/t.zip"))
            Check(zip.Entries.Any(e => e.FullName == "in/empty/") && zip.Entries.Any(e => e.FullName == "in/n.txt") && skipped.Count == 2, $"ZIP keeps empty folders and reports what it can't store ({skipped.Count})");
        foreach (var (answer, want, extra) in new[] { ("Skip", "mine", false), ("Keep both", "mine", true), ("Replace", "from zip", false), (Loc.T("Cancel"), "mine", false) })
        {
            var x = Dir("x-" + answer.Replace(" ", "")); File.Copy(z + "/t.zip", x + "/t.zip"); Put(x + "/in/n.txt", "mine");
            ExtractArchiveFiles(new List<FileItem> { FileItem.TryFromPath(x + "/t.zip") }, false);
            Check(await Press(answer), $"extract asks, answered “{answer}”");
            await Task.Delay(500);
            Check(Read(x + "/in/n.txt") == want && File.Exists(x + "/in/n (2).txt") == extra && NoParts(x), $"extract with “{answer}”");
        }
        var tempItem = Archives.ExtractToTemp(new[] { Archives.Make(z + "/t.zip", "in/n.txt") })[0];
        Check(tempItem.StartsWith(Xdg.Cache) && File.GetUnixFileMode(PrivateTemp.Root) == (UnixFileMode)0b111_000_000, "unpacked files are private");

        log("  -- service menus");
        var evil = Put(root + "/a$(touch PWNED)'\"`touch PWNED`.txt", "evil");
        foreach (var script in new[] { "sh -c 'cat \"%f\" > out'", "sh -c \"cat '%f' > out\"", "sh -c \"cat %f > out\"", "env X=1 bash -c \"cat %F > out\"" })
        {
            File.Delete(root + "/out");
            var psi = ServiceMenus.BuildStartInfo(new ServiceMenus.Action { Exec = script, Label = "t", File = "", Icon = "" }, new[] { evil });
            psi.WorkingDirectory = root;
            System.Diagnostics.Process.Start(psi)!.WaitForExit();
            Check(Read(root + "/out") == "evil" && !File.Exists(root + "/PWNED"), "no command from a file name: " + script);
        }

        log("  -- split pane and cancelled loading");
        Navigate(a); await Task.Delay(500);
        OpenSplit(b); await Task.Delay(700);
        SelectedList_Clear();
        HandleSplitKey(Key.A, KeyModifiers.Control);
        Check(SplitSelected().Count > 0 && Selected().Count == 0, $"Ctrl+A selects in the split pane ({SplitSelected().Count}), not in the main list");
        Check(HandleSplitKey(Key.F2, KeyModifiers.None) && !items.Any(i => i.IsRenaming), "F2 in the split pane renames nothing in the main list");
        LoadCurrent(); LoadingCancel_Click(null, null); await Task.Delay(500);
        Navigate(c); await Task.Delay(700);
        Check(Same(current.Path, c) && items.Count > 0 && loadError == null, "a folder loads after a cancelled one");

        if (Environment.GetEnvironmentVariable("ORBIT_TEST_SFTP") is { Length: > 0 } sftp) await SftpSafety(sftp.Split('|'), root, Check, Put, Read, Press, log);
        log("  safetytest done");

        void SelectedList_Clear() => ActiveList.UnselectAll();
    }

    async Task SftpSafety(string[] cfg, string root, Action<bool, string> Check, Func<string, string, string> Put, Func<string, string> Read, Func<string, int, Task<bool>> Press, Action<string> log)
    {
        log("  -- SFTP");
        var r = cfg[2]; // the server's folder, also readable directly: same machine
        var server = new ServerEntry { Protocol = "sftp", Host = "127.0.0.1", Port = int.Parse(cfg[0]), User = Environment.UserName, KeyFile = cfg[1] };
        await Task.Run(() => Sftp.Connect(server, null, (_, _) => true));
        string Url(string p) => Sftp.Make(server.User, server.Host, server.Port, r + p);

        Put(r + "/real/keep.txt", "keep"); Put(r + "/file.txt", "file");
        File.CreateSymbolicLink(r + "/linkDir", r + "/real"); File.CreateSymbolicLink(r + "/linkFile", r + "/file.txt");
        Directory.CreateDirectory(r + "/holder"); File.CreateSymbolicLink(r + "/holder/l", r + "/real"); Put(r + "/holder/sub/x", "x"); File.CreateSymbolicLink(r + "/holder/broken", "nowhere");
        await Task.Run(() => { Sftp.Rename(Url("/linkFile"), Url("/linkFile2")); });
        Check(Read(r + "/file.txt") == "file" && new FileInfo(r + "/linkFile2").LinkTarget != null, "renaming a link renames the link");
        await Task.Run(() => { Sftp.Delete(Url("/linkDir")); Sftp.Delete(Url("/linkFile2")); Sftp.Delete(Url("/holder")); });
        Check(Read(r + "/real/keep.txt") == "keep" && Read(r + "/file.txt") == "file", "deleting links keeps what they point to");
        Check(!Directory.Exists(r + "/linkDir") && new FileInfo(r + "/linkFile2").LinkTarget == null && !Directory.Exists(r + "/holder"), "links and folders are gone");

        var up = Put(root + "/up/real/keep.txt", "mine"); Put(root + "/up/real/new.txt", "new");
        UploadTo(new[] { root + "/up/real" }, Url(""));
        Check(await Press(Loc.T("Cancel"), 4000), "upload into a folder asks before it overwrites");
        await Task.Delay(500);
        Check(Read(r + "/real/keep.txt") == "keep" && !File.Exists(r + "/real/new.txt"), "cancelled upload changes nothing");
        UploadTo(new[] { root + "/up/real" }, Url(""));
        await Press("Replace", 4000); await Task.Delay(800);
        Check(Read(r + "/real/keep.txt") == "mine" && Read(r + "/real/new.txt") == "new", "confirmed upload arrives");

        var t1 = Sftp.TempPathFor(Sftp.Make("u", "h", 22, "/f")); var t2 = Sftp.TempPathFor(Sftp.Make("u", "h", 2222, "/f")); var t3 = Sftp.TempPathFor(Sftp.Make("v", "h", 22, "/f"));
        Check(new[] { t1, t2, t3 }.Distinct().Count() == 3, "same path on other ports and users gets its own local copy");

        var local = Put(Sftp.TempPathFor(Url("/file.txt")), "edited offline");
        File.SetUnixFileMode(r + "/file.txt", UnixFileMode.UserRead);
        await SaveBack(local, Url("/file.txt"), "file.txt");
        Check(UnsavedEdits.Has(local), "a failed save back is remembered");
        OpenRemoteFile(FileItem.Remote(Url("/file.txt"), "file.txt", false, 4, DateTime.Now));
        Check(await Press(Loc.T("Cancel"), 4000) && Read(local) == "edited offline", "opening it again asks first and keeps the changes");
        File.SetUnixFileMode(r + "/file.txt", UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await SaveBack(local, Url("/file.txt"), "file.txt");
        Check(!UnsavedEdits.Has(local) && Read(r + "/file.txt") == "edited offline", "the next save back reaches the server");
    }
}
