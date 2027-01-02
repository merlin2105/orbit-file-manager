using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Orbit;

/// <summary>
/// Test command "speedtest DIR": copying by sharing data, a large folder while files pour in, and a drive that hangs.
/// Optional: ORBIT_TEST_HANG="folder|pid" is a FUSE mount and the process behind it, which is stopped for a while.
/// </summary>
public partial class MainWindow
{
    async Task RunSpeedTest(string root, Action<string> log)
    {
        void Check(bool ok, string what) => log((ok ? "  PASS " : "  FAIL ") + what);
        // the longest time the window didn't react while something ran
        long waited = 0; // all pauses over 50 ms added up
        async Task<long> Stall(Func<Task> work)
        {
            waited = 0;
            long worst = 0, last = Environment.TickCount64;
            var beat = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Input, (_, _) => { var now = Environment.TickCount64; worst = Math.Max(worst, now - last); if (now - last > 50) waited += now - last; last = now; });
            beat.Start();
            await work();
            await Task.Delay(50);
            beat.Stop();
            return worst;
        }

        log("  -- copying a large file");
        var src = Directory.CreateDirectory(root + "/src").FullName; var dst = Directory.CreateDirectory(root + "/dst").FullName;
        var data = new byte[1 << 20]; new Random(1).NextBytes(data);
        using (var o = File.Create(src + "/big")) { for (int i = 0; i < 600; i++) o.Write(data); o.Flush(true); }
        File.SetUnixFileMode(src + "/big", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.SetLastWriteTime(src + "/big", new DateTime(2020, 1, 2, 3, 4, 5));
        var sw = Stopwatch.StartNew();
        var finished = new TaskCompletionSource();
        FileOps.Copy(new List<string> { src + "/big" }, dst, this, false, () => finished.SetResult());
        await finished.Task;
        log($"  600 MB copied in {sw.ElapsedMilliseconds} ms");
        bool same = await Task.Run(() => { using var a = File.OpenRead(src + "/big"); using var b = File.OpenRead(dst + "/big"); return System.Security.Cryptography.SHA256.HashData(a).SequenceEqual(System.Security.Cryptography.SHA256.HashData(b)); });
        Check(same && File.GetLastWriteTime(dst + "/big").Year == 2020 && File.GetUnixFileMode(dst + "/big").HasFlag(UnixFileMode.UserExecute), "same content, date and rights");
        using (var w = new FileStream(dst + "/big", FileMode.Open)) w.Write(new byte[10]);
        using (var r = File.OpenRead(src + "/big")) Check(r.ReadByte() == data[0], "changing the copy leaves the original alone");

        foreach (var (name, recent, group) in new[] { ("recently added", true, "none"), ("groups", false, "name"), ("plain", false, "none") })
        {
            log($"  -- files pouring into a large folder ({name})");
            var big = Directory.CreateDirectory($"{root}/many-{name.Split(' ')[0]}").FullName;
            for (int i = 0; i < 8000; i++) File.WriteAllText($"{big}/old{i:00000}.txt", "x");
            S.ShowRecentAdded = recent; S.GroupBy = group; S.RecentAddedMinutes = 1;
            foreach (var f in Directory.GetFiles(big)) File.SetLastWriteTime(f, DateTime.Now.AddDays(-9));
            Navigate(big);
            for (int i = 0; i < 100 && items.Count < 8000; i++) await Task.Delay(100);
            await Task.Delay(500);
            var mine = view.Where(f => f.IsFile).Skip(3).Take(2).ToList();
            foreach (var f in mine) ActiveList.SelectedItems.Add(f);
            int resets = 0;
            NotifyCollectionChangedEventHandler count = (_, e) => { if (e.Action == NotifyCollectionChangedAction.Reset) resets++; };
            view.CollectionChanged += count;
            long stall = await Stall(async () =>
            {
                await Task.Run(async () => { for (int i = 0; i < 300; i++) { File.WriteAllText($"{big}/new{i * 7 % 300:000}.txt", "y"); await Task.Delay(10); } for (int i = 0; i < 20; i++) File.Delete($"{big}/old{i + 100:00000}.txt"); });
                for (int i = 0; i < 100 && items.Count != 8280; i++) await Task.Delay(100);
                await Task.Delay(300);
            });
            view.CollectionChanged -= count;
            log($"  longest pause {stall} ms, {waited} ms in all, list filled again {resets} times");
            var expected = Sorted(items.Where(FilterItem)).ToList();
            Check(items.Count == 8280 && view.Count == expected.Count && view.Zip(expected).All(p => p.First.IsGroupHeader ? p.First.FullPath == p.Second.FullPath && p.First.GroupCount == p.Second.GroupCount : ReferenceEquals(p.First, p.Second)), $"the list is complete, sorted and counted right ({items.Count}, {view.Count})");
            Check(Selected().OrderBy(f => f.Name).SequenceEqual(mine.OrderBy(f => f.Name)), $"the selection stays ({Selected().Count})");
            sw.Restart(); ActiveList.SelectAll(); var all = Selected().Count; Refill(ActiveList, () => view.ReplaceAll(expected)); sw.Stop();
            Check(Selected().Count == all, $"everything selected stays selected ({all}, {sw.ElapsedMilliseconds} ms)");
            ActiveList.UnselectAll();
        }
        S.GroupBy = "none";

        if (Environment.GetEnvironmentVariable("ORBIT_TEST_HANG") is { Length: > 0 } hang)
        {
            log("  -- a drive that hangs");
            var (folder, pid) = (hang.Split('|')[0], hang.Split('|')[1]);
            async Task Signal(string s) => await Process.Start("kill", new[] { s, pid }).WaitForExitAsync();
            Navigate(Home); await Task.Delay(500);
            await Signal("-STOP"); await Task.Delay(1500); // what the mount remembers runs out
            sw.Restart(); var exists = SafeDirExists(folder); var first = sw.ElapsedMilliseconds;
            sw.Restart(); SafeDirExists(folder + "/sub"); var second = sw.ElapsedMilliseconds;
            Check(!exists && first < 1500 && second < 50, $"asking costs a second once, then nothing ({first}, {second} ms)");
            long stall = await Stall(async () => { Navigate(folder); await Task.Delay(1200); });
            Check(stall < 400 && current.Path == folder && loading, $"opening it doesn't block the window ({stall} ms)");
            stall = await Stall(async () => { Navigate(root); await Task.Delay(800); });
            Check(stall < 400 && items.Count > 0, $"and you can leave it again ({stall} ms)");
            await Task.Delay(3500);
            var d = Drives.FirstOrDefault(x => x.Path == folder);
            Check(d?.Detail == Loc.T("not responding"), $"the sidebar says so ({d?.Detail})");
            await Signal("-CONT"); await Task.Delay(4000);
            Check(SafeDirExists(folder) && d?.Detail != Loc.T("not responding"), $"it works again afterwards ({d?.Detail})");
            Navigate(folder); await Task.Delay(1000);
            Check(items.Any(f => f.Name == "sub"), "and opens");
        }
        log("  speedtest done");
    }
}
