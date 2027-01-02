using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Orbit;

/// <summary>
/// "systemtest DIR": plays cases around servers, quitting, the Dropzone and the split pane on throwaway files below DIR
/// (see MainWindow.Test.cs). Optional: ORBIT_TEST_SFTP as in safetytest, ORBIT_TEST_SFTP_PLAIN for a server on the same
/// folder that can't replace files when renaming ("sftp-server -P posix-rename"), ORBIT_TEST_RCLONE for
/// the name of an rclone "crypt" remote (an "alias" is cached under the name it points to).
/// </summary>
public partial class MainWindow
{
    async Task RunSystemTest(string root, Action<string> log)
    {
        void Check(bool ok, string what) => log((ok ? "  PASS " : "  FAIL ") + what);
        string Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); return path; }
        string Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;
        async Task<Button> Find(string text, int ms = 4000)
        {
            for (int i = 0; i < ms / 50; i++)
            {
                if (OwnedOrOpenWindows().SelectMany(w => w.GetVisualDescendants()).OfType<Button>().FirstOrDefault(x => x.Content as string == text && x.IsEffectivelyVisible) is { } b) return b;
                await Task.Delay(50);
            }
            return null;
        }
        async Task<bool> Press(string text, int ms = 4000)
        {
            var b = await Find(text, ms);
            b?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return b != null;
        }

        log("  -- network mounts");
        string runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"), path = Environment.GetEnvironmentVariable("PATH");
        var gvfs = root + "/run/gvfs/";
        foreach (var m in new[] { "smb-share:server=nas2,share=foto", "smb-share:server=nas,share=fotos", "smb-share:server=nas,share=my%20files,user=me",
                                  "dav:host=cloud,ssl=true,prefix=%2Fdav2", "dav:host=cloud,port=8443,ssl=true,prefix=%2Fdav" }) Directory.CreateDirectory(gvfs + m);
        Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", root + "/run");
        try
        {
            Check(NetMount.LocalPathFor("smb://nas/foto") == null, "share “foto” isn't taken for “fotos” or another server");
            Check(NetMount.LocalPathFor("smb://nas/Fotos/a") == gvfs + "smb-share:server=nas,share=fotos/a" && NetMount.LocalPathFor("smb://nas/my files") == gvfs + "smb-share:server=nas,share=my%20files,user=me", "mounted shares are found");
            Check(NetMount.LocalPathFor("davs://cloud/dav/x") == null && NetMount.LocalPathFor("davs://cloud:8443/dav/x") == gvfs + "dav:host=cloud,port=8443,ssl=true,prefix=%2Fdav/x", "WebDAV mounts match port and folder");

            // a stand-in for gio that asks like the real one and only accepts the right answers
            var gio = Put(root + "/bin/gio", "#!/bin/bash\nuri=${@: -1}\n[ \"$LC_ALL\" = C ] || exit 9\nn=0\nwhile :; do n=$((n+1)); [ $n -gt 3 ] && sleep 60\necho 'Authentication Required'; echo 'Enter user and password:'\n" +
                "u=${uri#*://}; case \"$u\" in *@*) u=${u%%@*};; *) printf 'User [x]: '; read -r u;; esac\n[ \"${uri%%:*}\" = smb ] && { printf 'Domain [WORKGROUP]: '; read -r d; }\nprintf 'Password: '; read -r p || exit 2\n" +
                "echo \"$u|$p\" >> '" + root + "/gio.log'\n[ \"$u|$p\" = 'eva|geheim' ] && break; done\nt='dav:host=web,ssl=true,prefix=%2Fd'; [ \"${uri%%:*}\" = smb ] && t='smb-share:server=web,share=d'\nmkdir -p '" + gvfs + "'\"$t\"\n");
            File.SetUnixFileMode(gio, (UnixFileMode)0b111_101_101);
            Environment.SetEnvironmentVariable("PATH", root + "/bin:" + path);
            Check(await NetMount.Connect("davs://web/d", null, null) == (null, ""), "a server that wants a login says so");
            var sw = Stopwatch.StartNew();
            Check(await NetMount.Connect("davs://web/d", "eva", "falsch") == (null, "") && sw.ElapsedMilliseconds < 5000, "a wrong password is recognised at once");
            var mount = MountNet("davs://alt@web/d", "alt", "falsch", "web");
            await Find(Loc.T("Connect"));
            foreach (var box in OwnedOrOpenWindows().OfType<ConnectDialog>().SelectMany(w => w.GetVisualDescendants()).OfType<TextBox>().Where(b => b.IsEffectivelyVisible))
                box.Text = box.PasswordChar != default ? "geheim" : "eva";
            await Press(Loc.T("Connect"));
            Check(await Task.WhenAny(mount, Task.Delay(8000)) == mount && mount.Result == gvfs + "dav:host=web,ssl=true,prefix=%2Fd", "WebDAV: another user and the right password are used (" + Read(root + "/gio.log")?.Trim().Replace('\n', ' ') + ")");
            Check((await NetMount.Connect("smb://web/d", "eva", "geheim")).path == gvfs + "smb-share:server=web,share=d", "SMB: user, domain and password");
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", runtime);
            Environment.SetEnvironmentVariable("PATH", path);
        }

        log("  -- Dropzone");
        Put(root + "/dz/here.txt", "x"); Put(root + "/dz/other.txt", "x");
        S.Dropzone = new List<string> { root + "/dz/here.txt", root + "/stick/file.txt", root + "/dz/deleted.txt" };
        LoadDropzone();
        Check(DropItems.Count == 1 && S.Dropzone.SequenceEqual(new[] { root + "/dz/here.txt", root + "/stick/file.txt" }), "an entry on a missing drive is kept, a deleted file isn't");
        PruneDropzone();
        Check(S.Dropzone.Count == 2, "tidying up keeps it too");
        Put(root + "/stick/file.txt", "x"); RefreshDropzone();
        Check(DropItems.Count == 2, "it shows up again with its drive");
        DzClear_Click(null, null);

        log("  -- split pane");
        for (int i = 0; i < 5; i++) Put(root + "/sp/f" + i, "x");
        Directory.CreateDirectory(root + "/locked"); File.SetUnixFileMode(root + "/locked", UnixFileMode.None);
        Navigate(root); await Task.Delay(500);
        OpenSplit(root + "/locked"); await Task.Delay(600);
        Check(SplitEmpty.Text == Loc.T("You don't have permission to view this folder.") && loadError == null, "no access is shown in the split pane: " + SplitEmpty.Text);
        File.SetUnixFileMode(root + "/locked", (UnixFileMode)0b111_000_000);
        SplitNavigate(root + "/nothere"); await Task.Delay(600);
        Check(SplitEmpty.Text == Loc.T("This folder no longer exists."), "a missing folder is shown in the split pane: " + SplitEmpty.Text);
        SplitNavigate(root + "/sp"); await Task.Delay(600);
        foreach (var f in SplitList.ItemsSource.Cast<FileItem>().Take(3)) SplitList.SelectedItems.Add(f);
        SplitRefresh_Click(null, null); await Task.Delay(500);
        Check(SplitSelected().Count == 3, $"refreshing keeps the selection ({SplitSelected().Count})");
        Put(root + "/sp/new", "x"); await Task.Delay(1200);
        Check(SplitSelected().Count == 3 && SplitList.ItemCount == 6, $"so does a change in the folder ({SplitSelected().Count})");
        CloseSplit();

        log("  -- drive usage bar");
        var side = new SideItem { Name = "t", Path = "/", Kind = "drive", Glyph = "", ShowUsage = true };
        ProgressBar bar = null;
        driveTimer.Stop(); await Task.Delay(800); // its refresh would take the made-up drive out again
        for (int i = 0; i < 40 && bar == null; i++)
        {
            if (!Drives.Contains(side)) Drives.Add(side);
            await Task.Delay(100);
            bar = this.GetVisualDescendants().OfType<ProgressBar>().FirstOrDefault(b => ReferenceEquals(b.DataContext, side));
        }
        string Colour() => (bar?.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "PART_Indicator")?.Background as ISolidColorBrush)?.Color.ToString();
        side.UsageWarn = true; await Task.Delay(100); var warn = Colour();
        side.UsageWarn = false; side.UsageCrit = true; await Task.Delay(100); var crit = Colour();
        side.UsageCrit = false; await Task.Delay(100);
        Check(warn == "#ffe5a000" && crit == "#ffe5484d" && Colour() == null, $"the bar changes colour while it fills up ({warn}, {crit}, {Colour() ?? "gradient"})");
        Drives.Remove(side);
        driveTimer.Start();

        log("  -- activity cards");
        int a = 0, b2 = 0;
        var one = BeginFileActivity("One").SetCancel(() => a++); var two = BeginFileActivity("Two").SetCancel(() => b2++);
        ShowFileOperations(null, null); await Task.Delay(400);
        var before = await Find(Loc.T("Cancel"));
        for (int i = 1; i < 5; i++) { one.Report(i * 10); two.Report(i); await Task.Delay(20); }
        var texts = fileOperationsWindow.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Check(before != null && ReferenceEquals(before, await Find(Loc.T("Cancel"))) && texts.Contains("40 %") && texts.Contains("4 %"), "progress doesn't replace the buttons and is shown");
        before?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(a == 1 && b2 == 0, "Cancel stops its own job only");

        log("  -- quitting");
        fileOperationsWindow.Close();
        Close();
        Check(await Find(Loc.T("Quit anyway")) != null && IsVisible, "closing asks while something runs");
        Check(await Press(Loc.T("Keep running")) && IsVisible && !quitConfirmed, "“Keep running” keeps the window");
        one.Dispose(); two.Dispose();
        Check(FileActivity.Working.Count == 0, "finished jobs don't count");

        if (Environment.GetEnvironmentVariable("ORBIT_TEST_RCLONE") is { Length: > 0 } remote)
        {
            log("  -- cloud drive");
            await ConnectCloud(new ServerEntry { Protocol = "rclone", Host = remote, RemoteType = "crypt" }, false);
            var at = CloudMount.MountedPath(remote);
            Check(at != null, "mounted");
            Check(CloudMount.PendingUploads() == 0, "nothing to upload yet");
            await Task.Run(() => File.WriteAllText(at + "/changed.txt", "x")); await Task.Delay(300);
            Check(CloudMount.PendingUploads() == 1, $"a changed file waits for its upload ({CloudMount.PendingUploads()})");
            Close();
            Check(await Press(Loc.T("Keep running")) && IsVisible, "closing asks because of it");
            await Task.Delay(8000);
            Check(CloudMount.PendingUploads() == 0, "after the upload it doesn't count any more");
            Navigate(Home); await Task.Delay(500); CloudMount.Unmount(remote);
        }
        if (Environment.GetEnvironmentVariable("ORBIT_TEST_SFTP") is { Length: > 0 } cfg) await SftpSystem(cfg.Split('|'), root, Check, Put, Read, Find, Press, log);
        log("  systemtest done");
    }

    async Task SftpSystem(string[] cfg, string root, Action<bool, string> Check, Func<string, string, string> Put, Func<string, string> Read, Func<string, int, Task<Button>> Find, Func<string, int, Task<bool>> Press, Action<string> log)
    {
        log("  -- SFTP");
        var r = cfg[2] + "/sys";
        Directory.CreateDirectory(r);
        ServerEntry Server(string port) => new() { Protocol = "sftp", Host = "127.0.0.1", Port = int.Parse(port), User = Environment.UserName, KeyFile = cfg[1] };
        var server = Server(cfg[0]);
        string Url(string p, int port = 0) => Sftp.Make(server.User, server.Host, port > 0 ? port : server.Port, r + p);

        S.KnownHosts.Clear();
        var connect = ConnectSftp(server, null);
        Check(await Find("Trust", 5000) != null, "asks for an unknown server");
        await Task.Delay(17000);
        await Press("Trust", 1000);
        Check(await connect == null && Sftp.IsConnected(Url("")), "answering after 17 seconds still connects");

        Put(r + "/old.txt", "old"); File.SetUnixFileMode(r + "/old.txt", (UnixFileMode)0b110_100_000);
        File.CreateSymbolicLink(r + "/link.txt", "old.txt");
        var local = Put(root + "/new.txt", "new");
        await Task.Run(() => Sftp.UploadFileTo(local, Url("/link.txt")));
        Check(Read(r + "/old.txt") == "new" && new FileInfo(r + "/link.txt").LinkTarget == "old.txt" && File.GetUnixFileMode(r + "/old.txt") == (UnixFileMode)0b110_100_000, "an upload keeps rights and links");
        Put(r + "/closed/f.txt", "old"); File.SetUnixFileMode(r + "/closed", (UnixFileMode)0b101_000_000);
        await Task.Run(() => Sftp.UploadFileTo(local, Url("/closed/f.txt")));
        Check(Read(r + "/closed/f.txt") == "new", "a file in a write-protected folder can still be saved");
        File.SetUnixFileMode(r + "/closed", (UnixFileMode)0b111_000_000);

        var big = root + "/big.bin"; using (var f = File.Create(big)) f.SetLength(3_000_000_000);
        Put(r + "/up/big.bin", "precious");
        var upload = Task.Run(() => Sftp.UploadFileTo(big, Url("/up/big.bin")));
        for (int i = 0; i < 100 && !(File.Exists(r + "/up/big.bin.orbit-part") && new FileInfo(r + "/up/big.bin.orbit-part").Length > 1_000_000); i++) await Task.Delay(20);
        Check(new FileInfo(r + "/up/big.bin").Length == 8 && !upload.IsCompleted, "the old file stays while the new one arrives");

        // the connection is busy with the upload now: nothing may make the window wait for it
        Navigate(Url("")); var sw = Stopwatch.StartNew();
        items.Clear(); index.Clear(); view.ReplaceAll(items);
        var item = FileItem.Remote(Url("/old.txt"), "old.txt", false, 3, DateTime.Now); items.Add(item); index[item.FullPath] = item;
        CreateNewRemote(true, "made"); CommitRemoteRename(item, "renamed.txt");
        Check(sw.ElapsedMilliseconds < 500 && !upload.IsCompleted && !Directory.Exists(r + "/made"), $"creating and renaming don't block the window ({sw.ElapsedMilliseconds} ms)");

        Sftp.Disconnect(Url("")); // cuts the connection under the running upload
        Exception broken = null; try { await upload.WaitAsync(TimeSpan.FromSeconds(20)); } catch (Exception ex) { broken = ex; }
        Check(broken is not null and not TimeoutException && Read(r + "/up/big.bin") == "precious", "a broken upload leaves the old file alone: " + broken?.GetType().Name);
        await Task.Delay(500);
        Check(await ConnectSftp(server, null) == null, "connects again without asking");
        await Task.Run(() => Sftp.UploadFileTo(local, Url("/up/big.bin")));
        Check(Read(r + "/up/big.bin") == "new" && Directory.GetFiles(r + "/up").Length == 1, "the next upload works and leaves no leftovers");

        Navigate(Url("")); await Task.Delay(800);
        CreateNewRemote(true, "made"); await Task.Delay(500); CommitAnyRename(); await Task.Delay(300);
        Check(Directory.Exists(r + "/made") && items.Count(i => i.Name == "made") == 1, "new folder on the server");
        CommitRemoteRename(items.First(i => i.Name == "made"), "renamed"); await Task.Delay(500);
        Check(Directory.Exists(r + "/renamed") && items.Any(i => i.Name == "renamed") && !items.Any(i => i.Name == "made"), "rename on the server");

        if (Environment.GetEnvironmentVariable("ORBIT_TEST_SFTP_PLAIN") is { Length: > 0 } plain)
        {
            var s2 = Server(plain); int port = s2.Port;
            await Task.Run(() => Sftp.Connect(s2, null, (_, _) => true));
            Put(r + "/plain/f.txt", "old");
            await Task.Run(() => { Sftp.UploadFileTo(local, Url("/plain/f.txt", port)); Sftp.Upload(local, Url("/plain", port)); });
            Check(Read(r + "/plain/f.txt") == "new" && Read(r + "/plain/new.txt") == "new" && Directory.GetFiles(r + "/plain").Length == 2, "uploads to a server without replacing rename");
        }

        var act = BeginFileActivity("Up").SetTarget(Url("/up")); act.Finish("ok");
        Navigate(root); ShowFileOperations(null, null);
        await Press(Loc.T("Open target folder"), 2000); await Task.Delay(800);
        Check(Same(current.Path, Url("/up")), "“Open target folder” opens a folder on a server");
        fileOperationsWindow?.Close(); recentFileActivities.Clear();

        log("  -- edits made while Orbit was closed");
        Put(r + "/doc.txt", "v1");
        var copy = Sftp.TempPathFor(Url("/doc.txt"));
        await Task.Run(() => Sftp.Download(Url("/doc.txt"), copy));
        UnsavedEdits.Synced(copy, UnsavedEdits.Stamp(copy));
        Check(Sftp.UrlOfTemp(copy) == Url("/doc.txt") && !UnsavedEdits.Has(copy) && !UnsavedEdits.Open().Contains(copy), "an unchanged copy isn't offered");
        await Task.Delay(50); Put(copy, "v2 offline");
        var offer = OfferUnsavedEdits();
        Check(await Press(Loc.T("Later"), 4000) && Read(r + "/doc.txt") == "v1", "asks about a changed copy, “Later” does nothing");
        await offer;
        Sftp.Disconnect(Url(""));
        S.Servers.Add(server);
        offer = OfferUnsavedEdits();
        await Press(Loc.T("Upload now"), 4000); await Task.WhenAny(offer, Task.Delay(8000));
        Check(Read(r + "/doc.txt") == "v2 offline" && !UnsavedEdits.Has(copy) && UnsavedEdits.Open().Count == 0, "“Upload now” connects and brings it to the server");
        Navigate(Home);
    }
}
