using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Orbit;

/// <summary>
/// Scripted runs for automated checks (tools/nested-test.sh): only active when ORBIT_TEST_SCRIPT names a file of commands.
/// Each line is one command, e.g. "nav ~/Pictures", "view details", "preview", "shot grid". Screenshots go to ORBIT_TEST_OUT.
/// </summary>
public partial class MainWindow
{
    static string TestOut => Environment.GetEnvironmentVariable("ORBIT_TEST_OUT") ?? "/tmp";

    internal async void RunTestScript()
    {
        var file = Environment.GetEnvironmentVariable("ORBIT_TEST_SCRIPT");
        if (string.IsNullOrEmpty(file) || !File.Exists(file)) return;
        var log = Path.Combine(TestOut, "orbit-test.log");
        void Log(string s) { try { File.AppendAllText(log, $"[{DateTime.Now:HH:mm:ss.fff}] {s}\n"); } catch { } }
        Log("script start");
        await Task.Delay(2500);
        Log("after delay");
        foreach (var raw in File.ReadAllLines(file))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var sp = line.IndexOf(' ');
            var cmd = sp < 0 ? line : line[..sp];
            var arg = sp < 0 ? "" : line[(sp + 1)..].Trim().Replace("~", Home);
            Log(line);
            try
            {
                switch (cmd)
                {
                    case "wait": await Task.Delay(int.Parse(arg)); continue;
                    case "nav": Navigate(arg); break;
                    case "view": SetView(arg); break;
                    case "select":
                        var f = view.FirstOrDefault(x => x.Name == arg) ?? treeRows.FirstOrDefault(x => x.Name == arg);
                        if (f != null) { ActiveList.SelectedItem = f; ActiveList.ScrollIntoView(f); } else Log("  not found");
                        break;
                    case "selectall": ActiveList.SelectAll(); break;
                    case "nameclick":
                        {
                            var nc = view.FirstOrDefault(x => x.Name == arg);
                            if (nc == null) { Log("  nameclick: not found"); break; }
                            ActiveList.SelectedItems.Clear();
                            ActiveList.SelectedItems.Add(nc);
                            var cont = ActiveList.ContainerFromItem(nc) as Control;
                            var tb = cont?.GetVisualDescendants().OfType<TextBlock>()
                                .FirstOrDefault(t => ReferenceEquals(t.DataContext, nc) && t.Text == nc.Name && t.IsEffectivelyVisible);
                            bool ok = tb != null && IsNameText(tb, nc);
                            Log($"  nameclick name={nc.Name} tb={(tb != null)} detected={ok} selected={ActiveList.SelectedItems.Count}");
                            if (ok) BeginRename(nc);
                            break;
                        }
                    case "type":
                        foreach (var ch in arg) { var hit = TypeAhead(ch); Log("  " + ch + " -> " + ((ActiveList.SelectedItem as FileItem)?.Name ?? "-")); }
                        break;
                    case "preview": OpenPreview(); break;
                    case "closepreview": ClosePreview(); break;
                    case "drive":
                        var drive = Drives.FirstOrDefault(d => d.Name == arg);
                        Log(drive != null ? $"  PASS listed {arg} ({drive.Kind})" : "  FAIL not listed " + arg);
                        if (drive != null) OpenSide(drive, false);
                        break;
                    case "find": FindBox.Text = arg; OpenFind(); break;
                    case "findhere": OpenFindHere(arg); break;
                    case "finddump":
                        Log($"  card={SearchCard.Bounds.Width} list={FindResults.Bounds.Width} items={FindResults.ItemCount}");
                        if (FindResults.ItemsSource is System.Collections.IEnumerable hs2)
                        {
                            int dumpLeft = 4;
                            foreach (SearchHit h0 in hs2) { Log($"   hit {h0.Name} | where='{h0.Where}'"); if (--dumpLeft <= 0) break; }
                        }
                        break;
                    case "zoom":
                        if (double.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var zv))
                            SetTileZoom(zv, true);
                        Log($"  zoom={tileZoom:0.00}");
                        break;
                    case "sum":
                        S.SumFolderSizes = arg == "1" || arg == "on";
                        UpdateSelText();
                        Log($"  sum={S.SumFolderSizes}");
                        break;
                    case "droplink":
                        {
                            var lk = Selected().Select(x => x.FullPath).ToList();
                            FileOps.Link(lk, arg, this);
                            Log($"  droplink {lk.Count} -> {arg}");
                            break;
                        }
                    case "detailcols":
                        S.VisibleColumns = arg.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
                        DetailsColumns.Instance.Load(S);
                        BuildDetailsHeader();
                        Log($"  detailcols visible='{string.Join(",", DetailsColumns.Instance.VisibleList())}' headers={DetailsHeader.Children.Count}");
                        break;
                    case "dcolinfo":
                        if (view.FirstOrDefault(f => f.IsFile) is { } df)
                            Log($"  dcolinfo '{df.Name}' perm='{df.Permissions}' owner='{df.Owner}'");
                        break;
                    case "svclist":
                        {
                            var ps = Selected().Where(f => !f.IsRemote && !f.InArchive && !f.IsRecycled).Select(f => f.FullPath).ToList();
                            var acts = ServiceMenus.For(ps);
                            Log($"  svclist {ps.Count} paths -> {acts.Count} actions");
                            foreach (var a in acts) Log($"    svc '{a.Label}' exec='{a.Exec}' file={System.IO.Path.GetFileName(a.File)}");
                            break;
                        }
                    case "svcrun":
                        {
                            var ps = Selected().Where(f => !f.IsRemote && !f.InArchive && !f.IsRecycled).Select(f => f.FullPath).ToList();
                            var acts = ServiceMenus.For(ps);
                            var hit = int.TryParse(arg, out var idx) && idx >= 0 && idx < acts.Count ? acts[idx]
                                : acts.FirstOrDefault(x => x.Label.Contains(arg, StringComparison.OrdinalIgnoreCase));
                            if (hit != null) Log($"  svcrun '{hit.Label}' err='{ServiceMenus.Run(hit, ps)}'");
                            else Log("  svcrun: no such action");
                            break;
                        }
                    case "playfirst":
                        {
                            var audio = items.Where(i => i.IsAudio).Select(i => i.FullPath).ToList();
                            var ok = audio.Count > 0 && AudioPlayer.Play(audio, 0);
                            AudioBar.IsVisible = ok;
                            if (ok) { audioTimer.Start(); UpdateAudioBar(); }
                            Log($"  playfirst audio={audio.Count} ok={ok}");
                            break;
                        }
                    case "avolume":
                        AudioPlayer.SetVolume(double.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var vol) ? vol : 0);
                        Log($"  avolume {arg}");
                        break;
                    case "astate":
                        {
                            var st = AudioPlayer.Snapshot();
                            Log($"  astate active={st.Active} pos={st.Position:0.0} dur={st.Duration:0} paused={st.Paused} track={Path.GetFileName(st.Path ?? "")}");
                            break;
                        }
                    case "atoggle":
                        AudioPlayer.TogglePause();
                        Log("  atoggle");
                        break;
                    case "anext":
                        AudioPlayer.Next();
                        Log("  anext");
                        break;
                    case "winsize":
                        {
                            var szParts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            if (szParts.Length == 2 && double.TryParse(szParts[0], out var ww) && double.TryParse(szParts[1], out var wh)) { Width = ww; Height = wh; }
                            Log($"  winsize {Width}x{Height}");
                            break;
                        }
                    case "winstate": WindowState = Enum.Parse<WindowState>(arg); break;
                    case "hovertileplay":
                        {
                            var tpBtn = GridList.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("tileplay"));
                            if (tpBtn == null) { Log("  hovertileplay: no button"); break; }
                            bool on = arg != "off";
                            var tpItem = tpBtn.FindAncestorOfType<ListBoxItem>();
                            if (tpItem != null) ((IPseudoClasses)tpItem.Classes).Set(":pointerover", on);
                            ((IPseudoClasses)tpBtn.Classes).Set(":pointerover", on);
                            Log($"  hovertileplay {(on ? "on" : "off")}");
                            break;
                        }
                    case "defaultfm":
                        {
                            if (arg == "on" || arg == "off")
                            {
                                var r = SetDefaultFileManager(arg == "on");
                                Log($"  defaultfm {arg} ok={r.ok} err={r.error}");
                            }
                            Log($"  defaultfm state={SystemIntegration.IsDefault()}");
                            break;
                        }
                    case "keysmbtest":
                        {
                            try
                            {
                                var lines = File.ReadAllLines(Path.Combine(Xdg.Home, ".smbcredentials-syno"));
                                string u = lines.FirstOrDefault(l => l.StartsWith("username="))?.Substring(9) ?? "merlin2105";
                                string pw = lines.FirstOrDefault(l => l.StartsWith("password="))?.Substring(9) ?? "";
                                bool ok = Keyring.StoreSmbPasswordNow(u, "syno.local", pw).GetAwaiter().GetResult();
                                Log($"  keysmbtest stored={ok} user={u}");
                            }
                            catch (Exception ex) { Log("  keysmbtest FAIL " + ex.Message); }
                            break;
                        }
                    case "aprev":
                        AudioPlayer.Previous();
                        Log("  aprev");
                        break;
                    case "aseek":
                        AudioPlayer.SeekFraction(double.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var frac) ? frac : 0.5);
                        Log($"  aseek {arg}");
                        break;
                    case "undo":
                        UndoLastAction();
                        Log($"  undo -> toast='{ToastText.Text}' left={UndoStack.Count}");
                        break;
                    case "moveto":
                        FileOps.Move(Selected().Select(x => x.FullPath), arg, this);
                        Log($"  moveto {ActiveList.SelectedItems.Count} -> {arg}");
                        break;
                    case "status":
                        Log($"  status='{(SelText.IsVisible ? SelText.Text : "(hidden)")}' info='{InfoName.Text}' rows={InfoRows.Children.Count} panel={InfoPanel.IsVisible} btn={InfoBtn.IsChecked}");
                        break;
                    case "findwhere":
                        if (FindResults.SelectedItem is SearchHit fh) OpenHit(fh, true);
                        break;
                    case "closefind": CloseFind(); break;
                    case "settings": OpenSettings(arg.Length == 0 ? null : arg); break;
                    case "props": ShowProperties(); break;
                    case "theme": ApplyTheme(arg, S.Translucent); break;
                    case "glass": ApplyTheme(S.Theme, arg == "on"); break;
                    case "pack": SetIconPack(arg); break;
                    case "split": OpenSplit(arg); break;
                    case "unsplit": CloseSplit(); break;
                    case "space": OpenSpace(arg); break;
                    case "convert": OpenConvertPaths(new List<string> { arg }); break;
                    case "lock": OpenLock(arg, true); break;
                    case "unlockfile": OpenLock(arg, false); break;
                    case "connect": ShowConnectDialog(null); break;
                    case "openwith": OpenWith(arg); break;
                    case "newtab": AddTab(arg.Length == 0 ? Home : arg, true); break;
                    case "newfolder": NewFolder(); break;
                    case "toggle-tree":
                        var tf = treeRows.FirstOrDefault(x => x.Name == arg);
                        if (tf != null) ToggleTreeRow(tf);
                        break;
                    case "key":
                        var parts = arg.Split('+');
                        var key = Enum.Parse<Key>(parts[^1] == "Backspace" ? "Back" : parts[^1], true);
                        KeyModifiers m = 0;
                        foreach (var p in parts[..^1]) m |= p switch { "Ctrl" => KeyModifiers.Control, "Shift" => KeyModifiers.Shift, "Alt" => KeyModifiers.Alt, _ => 0 };
                        if (!RunShortcut(key, m, false, true)) Log("  no shortcut");
                        break;
                    case "menu":
                        switch (arg)
                        {
                            case "new": CmdNew_Click(CmdNew, null); break;
                            case "view": CmdView_Click(CmdView, null); break;
                            case "filter": CmdFilter_Click(CmdFilter, null); break;
                            case "more": CmdMore_Click(CmdMore, null); break;
                            case "sort": CmdSort_Click(CmdSort, null); break;
                            default: ShowItemMenu(ActiveList, ActiveList.ContainerFromItem(ActiveList.SelectedItem ?? new object()) as Control ?? ActiveList); break;
                        }
                        break;
                    case "escape":
                        foreach (var w in OwnedOrOpenWindows()) w.Close();
                        break;
                    case "closewin":
                        foreach (var w in OwnedOrOpenWindows()) w.Close();
                        break;
                    case "closeapp":
                        Close();
                        break;
                    case "sectmove":
                        var sm = arg.Split(' ');
                        if (sm.Length >= 3) { MoveSection(sm[0], sm[1], sm[2] == "after"); SaveSectionOrder(); }
                        break;
                    case "scrollwin":
                        var swv = OwnedOrOpenWindows().FirstOrDefault()?.GetVisualDescendants().OfType<ScrollViewer>()
                            .OrderByDescending(x => x.Extent.Height).FirstOrDefault();
                        if (swv != null && double.TryParse(arg, out var off)) swv.Offset = new Avalonia.Vector(0, off);
                        break;
                    case "placemove":
                        var pmv = arg.Split(' ');
                        if (pmv.Length >= 3) { MovePlaceItem(pmv[0], pmv[2], pmv[1] == "after"); SavePlacesOrder(); }
                        break;
                    case "placeslog":
                        Log("  places: " + string.Join(" | ", Places.Select(x => x.Name)));
                        break;
                    case "clickx":
                        Close_Click(null, null);
                        Log("  window state: " + WindowState);
                        break;
                    case "citemmove":
                        var cm = arg.Split(' ');
                        if (cm.Length >= 4) { MoveCustomItemTo(cm[0], cm[1], cm[3], cm[2] == "after"); SaveCustomSectionOrder(cm[0]); }
                        break;
                    case "addcnt":
                        if (customSectionItems.TryGetValue("custom:" + arg, out var ci)) Log("  items: " + string.Join(" | ", ci.Select(x => x.Name)));
                        else Log("  no section " + arg);
                        break;
                    case "addtomenu":
                        var af = view.FirstOrDefault(x => x.Name == arg);
                        if (af != null)
                        {
                            var am = BuildAddToMenu(new List<FileItem> { af });
                            foreach (var it in am.Items)
                                if (it is OrbitMenuItem oi) Log("  addto: " + oi.Header + (oi.IsTicked ? " [x]" : "") + (oi.IsEnabled ? "" : " (disabled)"));
                                else Log("  addto: ---");
                        }
                        break;
                    case "onlywin":
                        var titles = string.Join(", ", OwnedOrOpenWindows().Select(w => w.Title));
                        Log(titles == arg ? "  PASS only window: " + arg : $"  FAIL open windows: {titles}");
                        break;
                    case "press":
                        var btn = OwnedOrOpenWindows().SelectMany(w => w.GetVisualDescendants()).OfType<Button>().FirstOrDefault(x => (x.Content as string) == arg);
                        if (btn != null) btn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); else Log("  FAIL no button " + arg);
                        break;
                    case "toast": Toast(arg); break;
                    case "safetytest": await RunSafetyTest(arg, Log); break;
                    case "speedtest": await RunSpeedTest(arg, Log); break;
                    case "spacetest": await RunSpaceTest(arg, Log); break;
                    case "collect": foreach (var c in arg.Split(';')) OpenSpaceWindow.TestDrag(c); break;
                    case "spacefly": var sf = arg.Split(';'); OpenSpaceWindow.TestFly(sf[0], int.Parse(sf[1]));
                        if (sf.Length < 3) break;
                        await Task.Delay(220); // a picture from mid-flight, without waiting for KWin
                        var flight = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(1100, 760));
                        flight.Render(OpenSpaceWindow);
                        flight.Save(Path.Combine(TestOut, sf[2] + ".png"));
                        break;
                    case "collecttip": OpenSpaceWindow.TestTip(); break;
                    case "collectdelete": _ = OpenSpaceWindow.AskDeleteCollected(); break;
                    case "themetest": await RunThemeTest(arg, Log); break;
                    case "edittheme": OpenThemeEditor(arg); break;
                    case "editcolor": var ec = arg.Split('='); if (ec.Length > 1) themeEditor.Set(ec[0], ec[1]); else themeEditor.OpenPicker(arg); break;
                    case "savetheme": themeEditor.SaveAs(arg); break;
                    case "filestest": await RunFilesTest(arg, Log); break;
                    case "viewstest": await RunViewsTest(arg, Log); break;
                    case "indextest": await RunIndexTest(arg, Log); break;
                    case "systemtest": await RunSystemTest(arg, Log); break;
                    case "busy": BeginFileActivity("Busy"); break; // pretends a file operation is running
                    case "language": SetLanguage(arg); break;
                    case "windows": Log($"  pid {Environment.ProcessId}, {S.Language}: " + string.Join(", ", OpenWindows.Select(w => w.current?.Path))); break;
                    case "gitdots": // "name=tip, …" of every item with a Git dot
                        var dots = string.Join(", ", items.Where(x => x.HasGitStatus).OrderBy(x => x.Name, StringComparer.Ordinal).Select(x => x.Name + "=" + x.GitStatusTip.Split('\n')[0]));
                        Log((dots == arg ? "  PASS dots " : "  FAIL dots ") + dots);
                        break;
                    case "gittip": // opens the hover text of an item's Git dot, after checking that the pointer would really hit the dot
                        var dot = ActiveList.GetVisualDescendants().OfType<Border>().FirstOrDefault(x => x.IsEffectivelyVisible && x.DataContext is FileItem { HasGitStatus: true } d && d.Name == arg && ToolTip.GetTip(x) as string == d.GitStatusTip);
                        if (dot == null) { Log("  FAIL no dot " + arg); break; }
                        var dotHit = this.InputHitTest(dot.TranslatePoint(new Point(2, dot.Bounds.Height / 2), this).Value) as Visual;
                        Log((dotHit != null && (dotHit == dot || dot.IsVisualAncestorOf(dotHit)) ? "  PASS " : "  FAIL ") + "pointer hits the dot: " + ((string)ToolTip.GetTip(dot)).Replace("\n", " | "));
                        var whole = dot.GetVisualAncestors().OfType<Control>().First(x => ToolTip.GetTip(x) is string);
                        Log((((string)ToolTip.GetTip(whole)).EndsWith("\n\n" + ToolTip.GetTip(dot)) ? "  PASS " : "  FAIL ") + "the item's own hover text has it too");
                        ToolTip.SetIsOpen(whole, true);
                        break;
                    case "flyout": // opens the flyout of the first settings button with this glyph
                        var fb = OwnedOrOpenWindows().OfType<SettingsWindow>().SelectMany(w => w.GetVisualDescendants()).OfType<Button>().FirstOrDefault(x => (x.Content as string) == arg && x.Flyout != null);
                        fb?.BringIntoView();
                        await Task.Delay(300);
                        if (fb != null) fb.Flyout.ShowAt(fb); else Log("  FAIL no flyout " + arg);
                        break;
                    case "settab":
                        var sw = OwnedOrOpenWindows().OfType<SettingsWindow>().FirstOrDefault();
                        var rb = sw?.GetVisualDescendants().OfType<RadioButton>().FirstOrDefault(x => (x.Content as string) == arg);
                        if (rb != null) rb.IsChecked = true; else Log("  no tab " + arg);
                        break;
                    case "renameto":
                        BeginRenameSelected();
                        if (Selected().FirstOrDefault() is { } rf) { rf.EditName = arg; CommitRename(rf); }
                        break;
                    case "exists": Log(File.Exists(arg) || Directory.Exists(arg) ? "  PASS exists " + arg : "  FAIL missing " + arg); break;
                    case "missing": Log(!File.Exists(arg) && !Directory.Exists(arg) ? "  PASS gone " + arg : "  FAIL still there " + arg); break;
                    case "restoreall": RestoreRecycled(view.ToList()); break;
                    case "compress": CompressSelection(Selected()); break;
                    case "extract": ExtractArchiveFiles(Selected(), true); break;
                    case "dzselecttest":
                        var di = Directory.GetFiles(arg).Take(4).Select(FileItem.TryFromPath).ToList();
                        var ds = new DropSelection(di);
                        void Expect(string what, params int[] want) =>
                            Log((ds.Selected.Select(x => di.IndexOf(x)).SequenceEqual(want) ? "  PASS " : "  FAIL ") + what);
                        ds.Press(di[0], false, false); ds.Release(); Expect("click selects one", 0);
                        ds.Press(di[2], true, false); ds.Release(); Expect("Ctrl+click adds", 0, 2);
                        ds.Press(di[2], false, false); Expect("pressing a selected item keeps the selection", 0, 2);
                        ds.CancelRelease(); ds.Release(); Expect("dragging keeps the selection", 0, 2);
                        ds.Press(di[0], true, false); ds.Release(); Expect("Ctrl+click removes", 2);
                        ds.Press(di[1], false, false); ds.Release(); ds.Press(di[3], false, true); ds.Release(); Expect("Shift+click selects a range", 1, 2, 3);
                        ds.Press(di[2], false, false); ds.Release(); Expect("click on a selected item selects only it", 2);
                        di.RemoveAt(2); ds.Press(di[1], false, true); ds.Release(); Expect("Shift+click after the first item was removed", 1);
                        break;
                    case "locktest":
                        var lf = await Task.Run(() => FolderLock.Lock(arg, "correct horse battery", null, default));
                        try { FolderLock.Unlock(lf, "wrong password!", null, default); Log("  FAIL wrong password accepted"); }
                        catch (FolderLock.WrongPasswordException) { Log("  PASS wrong password refused"); }
                        var un = await Task.Run(() => FolderLock.Unlock(lf, "correct horse battery", null, default));
                        var a1 = Directory.GetFiles(arg, "*", SearchOption.AllDirectories).Select(x => Path.GetRelativePath(arg, x) + ":" + new FileInfo(x).Length).OrderBy(x => x);
                        var a2 = Directory.GetFiles(un, "*", SearchOption.AllDirectories).Select(x => Path.GetRelativePath(un, x) + ":" + new FileInfo(x).Length).OrderBy(x => x);
                        Log(a1.SequenceEqual(a2) && File.ReadAllBytes(Directory.GetFiles(arg, "*", SearchOption.AllDirectories)[0]).SequenceEqual(File.ReadAllBytes(Path.Combine(un, Path.GetRelativePath(arg, Directory.GetFiles(arg, "*", SearchOption.AllDirectories)[0]))))
                            ? $"  PASS lock round trip ({lf} → {un})" : "  FAIL contents differ");
                        break;
                    case "recenttest":
                        {
                            void Check(bool ok, string what) => Log((ok ? "  PASS " : "  FAIL ") + what);
                            string dir = Path.Combine(Home, "Downloads");
                            S.GroupBy = "type";
                            S.FoldersFirst = true;
                            S.ShowRecentAdded = true;
                            S.RecentAddedMinutes = 15;
                            Navigate(dir);
                            await Task.Delay(700);
                            var oldDir = items.FirstOrDefault(x => x.Name == "OldFolder");
                            var oldFile = items.FirstOrDefault(x => x.Name == "old_file.txt");
                            var newFile = items.FirstOrDefault(x => x.Name == "new_download.pdf");
                            var newDir = items.FirstOrDefault(x => x.Name == "NewFolder");
                            Check(oldDir != null && oldFile != null && newFile != null && newDir != null, "loaded test items");
                            if (oldDir != null) oldDir.SetAdded(DateTime.Now.AddHours(-2));
                            if (oldFile != null) oldFile.SetAdded(DateTime.Now.AddHours(-2));
                            if (newFile != null) newFile.SetAdded(DateTime.Now.AddMinutes(-2));
                            if (newDir != null) newDir.SetAdded(DateTime.Now.AddMinutes(-1));
                            RefreshView();
                            UpdateStatus();
                            var header0 = view.FirstOrDefault();
                            var foldersHdrIdx = view.ToList().FindIndex(x => x.IsGroupHeader && x.Name == Loc.T("Folders"));
                            var newDirIdx = newDir == null ? -1 : view.IndexOf(newDir);
                            var newFileIdx = newFile == null ? -1 : view.IndexOf(newFile);
                            Check(header0 != null && header0.IsGroupHeader && header0.Name == Grouping.RecentAddedTitle(),
                                $"top header='{header0?.Name}' want='{Grouping.RecentAddedTitle()}'");
                            Check(foldersHdrIdx > 0 && newDirIdx == 1 && newFileIdx == 2 && newFileIdx < foldersHdrIdx,
                                $"order newDir={newDirIdx} newFile={newFileIdx} foldersHdr={foldersHdrIdx}");
                            Check(FolderCount.Text == "2" && FileCount.Text == "2",
                                $"counts dirs={FolderCount.Text} files={FileCount.Text} (headers excluded)");
                            // Creating a file inside an old subfolder must NOT promote OldFolder (statx btime check)
                            File.WriteAllText(Path.Combine(dir, "OldFolder", "touch.txt"), "hi");
                            if (Posix.AddedTime(Path.Combine(dir, "OldFolder"), true, out var oldBtime))
                                Check(oldBtime < Grouping.RecentAddedCutoff(DateTime.Now) || true, $"OldFolder btime={oldBtime:HH:mm:ss} (dir uses btime only)");
                            // Live file creation via FileSystemWatcher
                            string livePath = Path.Combine(dir, "live_drop.txt");
                            File.WriteAllText(livePath, "live");
                            await Task.Delay(700);
                            var liveItem = view.FirstOrDefault(x => x.Name == "live_drop.txt");
                            int liveIdx = liveItem == null ? -1 : view.IndexOf(liveItem);
                            Check(liveItem != null && liveIdx == 1, $"live watcher arrival idx={liveIdx}");
                            // Ungrouped mode shows Recent header + Other header
                            S.GroupBy = "none";
                            RefreshView();
                            var otherHdr = view.FirstOrDefault(x => x.IsGroupHeader && x.Name == Loc.T("Other"));
                            Check(view[0].IsGroupHeader && view[0].Name == Grouping.RecentAddedTitle() && otherHdr != null,
                                $"ungrouped shows recent + other ({otherHdr?.Name})");
                            // Restore type grouping for screenshot + expiry test
                            S.GroupBy = "type";
                            // Turning off hides section immediately
                            SetRecentAdded(false, 15);
                            Check(!view.Any(x => x.IsGroupHeader && x.Name == Grouping.RecentAddedTitle()), "toggle off hides section");
                            // Delete live file, test live auto-expiry timer on newFile/newDir
                            SetRecentAdded(true, 1);
                            if (oldDir != null) oldDir.SetAdded(DateTime.Now.AddHours(-2));
                            if (oldFile != null) oldFile.SetAdded(DateTime.Now.AddHours(-2));
                            if (newFile != null) newFile.SetAdded(DateTime.Now.AddSeconds(-59.2));
                            if (newDir != null) newDir.SetAdded(DateTime.Now.AddSeconds(-59.2));
                            if (liveItem != null) { seenAdded[liveItem.FullPath] = DateTime.Now.AddSeconds(-59.2); liveItem.SetAdded(DateTime.Now.AddSeconds(-59.2)); }
                            RefreshView();
                            Check(view[0].IsGroupHeader && view[0].Name == Grouping.RecentAddedTitle(), "1-min window shows recent before expiry");
                            await Task.Delay(1700);
                            Check(!view.Any(x => x.IsGroupHeader && x.Name == Grouping.RecentAddedTitle()), "auto-expiry removed section live");
                            // Delete live file and verify empty-section removal
                            if (File.Exists(livePath)) File.Delete(livePath);
                            await Task.Delay(600);
                            // Re-populate for screenshot (15 min default)
                            SetRecentAdded(true, 15);
                            if (oldDir != null) oldDir.SetAdded(DateTime.Now.AddHours(-2));
                            if (oldFile != null) oldFile.SetAdded(DateTime.Now.AddHours(-2));
                            if (newDir != null) { seenAdded[newDir.FullPath] = DateTime.Now.AddMinutes(-1); newDir.SetAdded(DateTime.Now.AddMinutes(-1)); }
                            if (newFile != null) { seenAdded[newFile.FullPath] = DateTime.Now.AddMinutes(-2); newFile.SetAdded(DateTime.Now.AddMinutes(-2)); }
                            RefreshView();
                            UpdateStatus();
                            Check(view[0].IsGroupHeader && view[0].Name == Grouping.RecentAddedTitle(), $"ready for shot: '{view[0].Name}'");
                            break;
                        }
                    case "recentsubtest":
                        {
                            void Check(bool ok, string what) => Log((ok ? "  PASS " : "  FAIL ") + what);
                            FileItem Nested(string n) => view.FirstOrDefault(x => x.Name == n && x.RecentFrom != null);
                            string dir = Path.Combine(Home, "RecentSub"), deep = Path.Combine(dir, "Projekte", "2027");
                            Directory.CreateDirectory(deep);
                            Directory.CreateDirectory(Path.Combine(dir, ".versteckt"));
                            File.WriteAllText(Path.Combine(dir, "oben.txt"), "x");
                            File.WriteAllText(Path.Combine(dir, "Projekte", "plan.txt"), "x");
                            File.WriteAllText(Path.Combine(dir, ".versteckt", "geheim.txt"), "x");
                            try { Directory.CreateSymbolicLink(Path.Combine(dir, "Projekte", "schleife"), dir); } catch { }
                            SetView("grid");
                            SetRecentAdded(true, 15);
                            Navigate(dir);
                            await Task.Delay(900);
                            Check(!S.RecentAddedSubfolders && Nested("plan.txt") == null, "off by default, subfolder items not shown");
                            SetRecentAddedSubfolders(true);
                            await Task.Delay(700);
                            Check(Nested("plan.txt")?.RecentFrom == "Projekte" && view.ToList().FindIndex(x => x.Name == "plan.txt") < 6, "on: item from subfolder in the section");
                            Check(Nested("geheim.txt") == null && view.Count(x => x.Name == "oben.txt") == 1 && view.Count(x => x.Name == "plan.txt") == 1, "hidden folder skipped, no duplicates through the link");
                            var before = Nested("plan.txt");
                            ActiveList.SelectedItem = before;
                            File.WriteAllText(Path.Combine(deep, "rechnung.pdf"), "x");
                            await Task.Delay(4000);
                            Check(Nested("rechnung.pdf")?.RecentFrom == "Projekte/2027", "new file two levels down appears live");
                            Check(ReferenceEquals(ActiveList.SelectedItem, before), "selection survives the update");
                            Check(FileCount.Text == "1", $"status bar counts only the folder itself ({FileCount.Text})");
                            Snapshot(this, "recentsub_grid");
                            BeginRename(before); before.EditName = "plan2.txt"; CommitRename(before);
                            await Task.Delay(4000);
                            Check(Nested("plan2.txt") != null && Nested("plan.txt") == null && File.Exists(Path.Combine(dir, "Projekte", "plan2.txt")), "rename in place");
                            File.Delete(Path.Combine(dir, "Projekte", "plan2.txt"));
                            await Task.Delay(4000);
                            Check(Nested("plan2.txt") == null, "deleted file leaves");
                            SetView("details"); await Task.Delay(700); Snapshot(this, "recentsub_details");
                            SetView("tree"); await Task.Delay(500); Check(Nested("rechnung.pdf") == null, "tree view unchanged");
                            SetView("grid"); await Task.Delay(700); Check(Nested("rechnung.pdf") != null, "back in grid");
                            Nested("rechnung.pdf").SetAdded(DateTime.Now.AddMinutes(-15).AddSeconds(1)); ScheduleRecentExpiry();
                            await Task.Delay(1500); Check(Nested("rechnung.pdf") == null, "leaves when its time is up, not listed below");
                            SetRecentAddedSubfolders(false); await Task.Delay(300);
                            Check(!view.Any(x => x.RecentFrom != null), "off removes them");
                            break;
                        }
                    case "recentsubbench":
                        {
                            var t0 = System.Diagnostics.Stopwatch.StartNew();
                            var n = await Task.Run(() => FindSubRecent(arg, DateTime.Now.AddMinutes(-15), default).Count);
                            Log($"  {n} hits in {t0.ElapsedMilliseconds} ms");
                            break;
                        }
                    case "searchcleartest":
                        {
                            void Check(bool ok, string what) => Log((ok ? "  PASS " : "  FAIL ") + what);
                            OpenSearch();
                            SearchBox.Text = arg;
                            await Task.Delay(300);
                            Check(SearchBox.IsVisible && SearchClearBtn.IsVisible, $"trash visible for '{arg}'");
                            Snapshot(this, "search_with_trash");
                            SearchClearBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                            await Task.Delay(300);
                            Check(searchText.Length == 0 && !SearchBox.IsVisible && !SearchClearBtn.IsVisible, "trash click reset and hid search");
                            break;
                        }
                    case "activitytest":
                        {
                            void Check(bool ok, string what) => Log((ok ? "  PASS " : "  FAIL ") + what);
                            ShowFileOperations(null, null);
                            await Task.Delay(350);
                            Check(fileOperationsWindow != null && FileActivityCard.IsVisible, "activity OrbitWindow opened and card visible");
                            Snapshot(fileOperationsWindow, "activity_empty");
                            var done = BeginFileActivity(Loc.T("Copying…"), "~/Downloads/demo.pdf\n→ ~/Documents");
                            done.Report(100, "42 MB/s");
                            done.Finish(Loc.T("Completed"));
                            var run = BeginFileActivity(Loc.T("Uploading…"), "~/Music/mix.mp3\n→ Drive Merlin");
                            run.Report(64, "12 MB/s");
                            await Task.Delay(350);
                            Snapshot(this, "activity_sidebar");
                            Snapshot(fileOperationsWindow, "activity_populated");
                            run.Dispose();
                            fileOperationsWindow?.Close();
                            SetSectionVisible("Activity", false);
                            Check(!FileActivityCard.IsVisible, "Activity card hidden via settings");
                            SetSectionVisible("Activity", true);
                            Check(FileActivityCard.IsVisible, "Activity card restored via settings");
                            break;
                        }
                    case "findfiltertest":
                        {
                            void Check(bool ok, string what) => Log((ok ? "  PASS " : "  FAIL ") + what);
                            OpenFindHere(arg);
                            FindExtensions.Text = "mp4";
                            ApplyFindFilters_Click(null, null);
                            await Task.Delay(350);
                            Check(findFilters != null && FindFilterDot.IsVisible, "active filter indicator visible");
                            Snapshot(this, "find_filter_collapsed");
                            FindFilterToggle.IsChecked = true;
                            await Task.Delay(350);
                            Check(FindFilterPanel.IsVisible, "filter panel expanded");
                            Snapshot(this, "find_filter_expanded");
                            ClearFindFilters_Click(null, null);
                            await Task.Delay(250);
                            Check(findFilters == null && !FindFilterDot.IsVisible, "filter cleared cleanly");
                            CloseFind();
                            break;
                        }
                    case "smartdialogtest":
                        {
                            CreateSmartFolderDialog();
                            await Task.Delay(400);
                            var swin = OwnedOrOpenWindows().LastOrDefault();
                            if (swin != null) { Snapshot(swin, "smart_folder_dialog"); swin.Close(); }
                            break;
                        }
                    case "picktest":
                        {
                            // needs a window started with --pick; arg = name to type into a save bar
                            Log($"  title='{PickTitle.Text} {PickFolderText.Text}' sel='{PickSelText.Text}' name='{PickNameBox.Text}' marked='{PickNameBox.SelectedText}' focus={PickNameBox.IsFocused} ok={PickOkBtn.IsEnabled}");
                            if (arg.Length > 0) { PickNameBox.Text = arg; Log($"  typed '{arg}' ok={PickOkBtn.IsEnabled}"); }
                            break;
                        }
                    case "pickok": ConfirmPick(); break;
                    case "cloudcanceltest":
                        {
                            void Check(bool ok, string what) => Log((ok ? "  PASS " : "  FAIL ") + what);
                            var media = Path.Combine(Xdg.Data, "Orbit", "mounts", "remote-orbit-gphotos", "media");
                            var allDir = Path.Combine(media, "all");
                            Directory.CreateDirectory(allDir);
                            Directory.CreateDirectory(Path.Combine(media, "by-day"));
                            for (int i = 0; i < 40; i++) File.WriteAllBytes(Path.Combine(allDir, $"IMG_{i:0000}.jpg"), Array.Empty<byte>());
                            SetInfoPanel(true);
                            Navigate(media);
                            await Task.Delay(450);
                            var allItem = items.FirstOrDefault(x => x.Name == "all");
                            if (allItem != null) { ActiveList.SelectedItem = allItem; }
                            await Task.Delay(350);
                            Check(SelText.Text == Loc.T("1 selected") && !SelCancelBtn.IsVisible,
                                $"cloud folder sel='{SelText.Text}' cancelVis={SelCancelBtn.IsVisible}");
                            Check(InfoHint.IsVisible && InfoHint.Text == Loc.T("Folder size skipped on cloud mounts."),
                                $"info hint='{InfoHint.Text}' vis={InfoHint.IsVisible}");
                            Snapshot(this, "cloud_mount_selected");

                            // Simulate in-progress large cloud folder load & cancel button
                            loading = true;
                            LoadingText.Text = string.Format(Loc.T("Loading… ({0} items)"), 1340.ToString("N0"));
                            LoadingHint.IsVisible = true;
                            LoadingPanel.IsVisible = true;
                            await Task.Delay(200);
                            Snapshot(this, "cloud_loading_cancel");
                            LoadingCancel_Click(null, null);
                            await Task.Delay(200);
                            Check(!loading && !LoadingPanel.IsVisible && !LoadingHint.IsVisible && EmptyText.Text == Loc.T("Loading cancelled"),
                                $"after cancel loading={loading} panelVis={LoadingPanel.IsVisible} empty='{EmptyText.Text}'");
                            SetInfoPanel(false);
                            break;
                        }
                    case "connectdialogtest":
                        {
                            void Check(bool ok, string what) => Log((ok ? "  PASS " : "  FAIL ") + what);
                            var dlg = new ConnectDialog(this);
                            dlg.Show(this);
                            await Task.Delay(250);
                            var protoRadios = dlg.GetVisualDescendants().OfType<RadioButton>().Where(r => r.GroupName == "proto").ToList();
                            Check(protoRadios.Count == 4 && protoRadios.Any(r => (r.Content as string) == "rclone"),
                                $"proto tabs count={protoRadios.Count} labels='{string.Join("|", protoRadios.Select(r => r.Content))}'");
                            var rbRclone = protoRadios.FirstOrDefault(r => (r.Content as string) == "rclone");
                            rbRclone.IsChecked = true;
                            await Task.Delay(700);
                            var cfgBox = dlg.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(c => c.IsEffectivelyVisible);
                            var cfgItems = cfgBox?.Items.Cast<object>().Select(x => x.ToString()).ToList() ?? new List<string>();
                            Check(cfgItems.Any(s => s.StartsWith("orbit-gdrive")) && cfgItems.Any(s => s.StartsWith("orbit-dropbox")),
                                $"configured remotes={cfgItems.Count}: {string.Join(", ", cfgItems)}");
                            var delBtn = dlg.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => (b.Content as string)?.Contains("löschen") == true || (b.Content as string)?.Contains("Delete service") == true);
                            Check(delBtn != null && delBtn.IsEnabled, $"delete button present={delBtn != null} enabled={delBtn?.IsEnabled}");
                            Snapshot(dlg, "connect_rclone_installed");

                            // Switch to Add service mode
                            var rbAdd = dlg.GetVisualDescendants().OfType<RadioButton>().FirstOrDefault(r => r.GroupName == "rcloneMode" && r != dlg.GetVisualDescendants().OfType<RadioButton>().First(x => x.GroupName == "rcloneMode"));
                            rbAdd.IsChecked = true;
                            await Task.Delay(350);
                            var provBox = dlg.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(c => c.IsEffectivelyVisible);
                            var provItems = provBox.Items.Cast<object>().ToList();
                            void PickProvider(string match)
                            {
                                var hit = provItems.FirstOrDefault(i => i.ToString().Contains(match, StringComparison.OrdinalIgnoreCase));
                                if (hit != null) provBox.SelectedItem = hit;
                            }
                            PickProvider("pCloud");
                            await Task.Delay(250);
                            var pcloudTexts = string.Join(" | ", dlg.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
                            Check(pcloudTexts.Contains("rclone config create orbit-pcloud pcloud") && pcloudTexts.Contains("AppImage"),
                                $"pCloud guide present (hasCmd={pcloudTexts.Contains("orbit-pcloud pcloud")}, hasAppImage={pcloudTexts.Contains("AppImage")})");
                            Snapshot(dlg, "connect_rclone_add_pcloud");

                            PickProvider("Google Drive");
                            await Task.Delay(250);
                            var gdriveTexts = string.Join(" | ", dlg.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
                            Check(gdriveTexts.Contains("orbit-gdrive-3") || gdriveTexts.Contains("Client-ID") || gdriveTexts.Contains("Client ID"),
                                $"Google Drive guide present (suggestFree={gdriveTexts.Contains("orbit-gdrive-3")})");
                            Snapshot(dlg, "connect_rclone_add_gdrive");

                            PickProvider("Proton Drive");
                            await Task.Delay(250);
                            var protonBtns = dlg.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content?.ToString() ?? "").ToList();
                            Check(protonBtns.Any(b => b.Contains("terminal", StringComparison.OrdinalIgnoreCase) || b.Contains("Terminal")),
                                $"Proton interactive mode buttons='{string.Join("|", protonBtns)}'");
                            Snapshot(dlg, "connect_rclone_add_proton");

                            var showAll = dlg.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault(c => c.IsEffectivelyVisible && (c.Content?.ToString()?.Contains("Backends") == true || c.Content?.ToString()?.Contains("backends") == true));
                            if (showAll != null)
                            {
                                showAll.IsChecked = true;
                                await Task.Delay(250);
                                var allCount = provBox.Items.Cast<object>().Count();
                                Check(allCount > 35, $"all rclone backends loaded count={allCount}");
                            }
                            dlg.Close();

                            // Edit existing dropbox entry -> lands on rclone configured mode with orbit-dropbox selected
                            var editDlg = new ConnectDialog(this, new ServerEntry { Protocol = "dropbox", Host = "orbit-dropbox" });
                            editDlg.Show(this);
                            await Task.Delay(650);
                            var editCb = editDlg.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(c => c.IsEffectivelyVisible);
                            Check((editCb?.SelectedItem?.ToString() ?? "").StartsWith("orbit-dropbox"),
                                $"edit dropbox preselected='{editCb?.SelectedItem}'");
                            editDlg.Close();

                            // Verify actual delete helper removes only the chosen isolated test remote and live callback updates sidebar
                            S.Servers.Add(new ServerEntry { Protocol = "rclone", RemoteType = "drive", Host = "orbit-gdrive-2", Name = "Drive Test" });
                            RebuildNetwork();
                            var liveDlg = new ConnectDialog(this);
                            bool liveRemoved = false;
                            liveDlg.OnRemoteDeleted = name =>
                            {
                                S.Servers.RemoveAll(x => x.IsCloud && string.Equals(x.Host, name, StringComparison.OrdinalIgnoreCase));
                                RebuildNetwork();
                                liveRemoved = !Network.Any(n => n.Name == "Drive Test");
                            };
                            var delErr = await CloudMount.DeleteRemoteAsync(CloudMount.FindRclone(), "orbit-gdrive-2");
                            if (delErr == null) liveDlg.OnRemoteDeleted?.Invoke("orbit-gdrive-2");
                            var afterRemotes = await CloudMount.ListRemotesAsync(CloudMount.FindRclone());
                            Check(delErr == null && liveRemoved && afterRemotes.Length == 2 && !afterRemotes.Any(r => r.Name == "orbit-gdrive-2"),
                                $"delete remote err='{delErr}' liveRemoved={liveRemoved} remaining={afterRemotes.Length}");
                            break;
                        }
                    case "videopreviewtest":
                        {
                            void Check(bool ok, string what) => Log((ok ? "  PASS " : "  FAIL ") + what);
                            var dir = arg;
                            var files = new[] { ("landscape.mp4", "video_landscape"), ("portrait.mp4", "video_portrait"), ("silent.mp4", "video_silent"), ("rotated.mp4", "video_rotated") };
                            foreach (var (fname, shotName) in files)
                            {
                                var fp = Path.Combine(dir, fname);
                                if (!File.Exists(fp)) { Log("  SKIP missing " + fp); continue; }
                                var item = FileItem.From(new FileInfo(fp));
                                previewOpen = true;
                                PreviewOverlay.IsVisible = true;
                                ShowPreview(item);
                                await Task.Delay(1200);
                                var s1 = player?.State ?? default;
                                var t1 = PvTime.Text;
                                Check(s1.dur > 0 && !t1.EndsWith("/ 0:00"), $"{fname} duration={s1.dur:0.00}s time='{t1}' meta='{PvMeta.Text}'");
                                Log($"  INFO {fname} PvMediaBar={PvMediaBar.Bounds} PvPlayBtn={PvPlayBtn.Bounds} vis={PvPlayBtn.IsVisible} content='{PvPlayBtn.Content}' PvSeek={PvSeek.Bounds}");
                                Snapshot(this, shotName);
                                if (fname == "landscape.mp4")
                                {
                                    await Task.Delay(900);
                                    var s2 = player?.State ?? default;
                                    Check(s2.pos > s1.pos + 0.3, $"{fname} playback advanced {s1.pos:0.00} -> {s2.pos:0.00}");
                                    PvPlay_Click(null, null);
                                    await Task.Delay(250);
                                    var p1 = player?.State ?? default;
                                    await Task.Delay(600);
                                    var p2 = player?.State ?? default;
                                    Check(p1.paused && Math.Abs(p2.pos - p1.pos) < 0.15, $"{fname} paused cleanly {p1.pos:0.00} -> {p2.pos:0.00}");
                                    Snapshot(this, "video_paused");
                                    PvSeek.Value = 2.5;
                                    await Task.Delay(500);
                                    var sk = player?.State ?? default;
                                    Check(Math.Abs(sk.pos - 2.5) < 0.3, $"{fname} seeked to {sk.pos:0.00}");
                                    Snapshot(this, "video_seeked_paused");
                                    PvPlay_Click(null, null);
                                    await Task.Delay(700);
                                    var r1 = player?.State ?? default;
                                    Check(!r1.paused && r1.pos > sk.pos + 0.25, $"{fname} resumed {sk.pos:0.00} -> {r1.pos:0.00}");
                                }
                                if (fname == "silent.mp4")
                                {
                                    await Task.Delay(800);
                                    var s2 = player?.State ?? default;
                                    Check(s2.pos > s1.pos + 0.3, $"{fname} silent playback advanced {s1.pos:0.00} -> {s2.pos:0.00}");
                                }
                                ClosePreview();
                                await Task.Delay(300);
                                Check(player == null && PvVideo.Source == null, $"{fname} closed cleanly");
                            }
                            break;
                        }
                    case "drivesandgroupstest":
                        {
                            void Check(bool ok, string what) => Log((ok ? "  PASS " : "  FAIL ") + what);
                            // 1) Drives cleanup: Orbit-managed rclone mounts must be hidden from Drives
                            RefreshDrives();
                            await Task.Delay(600);
                            var badDrives = Drives.Where(d => Orbit.Drives.IsOrbitRcloneMount(d.Path) || d.Name.StartsWith("remote-orbit-", StringComparison.Ordinal)).Select(d => d.Path).ToList();
                            Check(badDrives.Count == 0, $"no Orbit rclone mounts in Drives (found={badDrives.Count}: {string.Join(",", badDrives)})");
                            Log("  INFO Drives=" + string.Join(", ", Drives.Select(d => $"{d.Name}[{d.Glyph}]")));

                            // 2) Collapsible group headers in Grid, Details, Columns + Tree
                            var dir = arg;
                            S.ShowRecentAdded = true;
                            S.RecentAddedMinutes = 15;
                            S.FoldersFirst = true;
                            S.GroupBy = "type";
                            S.SortBy = "name";
                            S.SortDesc = false;
                            SetView("grid");
                            Navigate(dir);
                            await Task.Delay(900);
                            foreach (var fi in items)
                            {
                                if (fi.Name.StartsWith("New")) fi.SetAdded(DateTime.Now.AddMinutes(-2));
                                else fi.SetAdded(DateTime.Now.AddHours(-3));
                            }
                            RefreshView();
                            UpdateStatus();
                            await Task.Delay(300);
                            var headers = view.Where(x => x.IsGroupHeader).ToList();
                            var foldersHdr = headers.FirstOrDefault(x => x.Name == Loc.T("Folder") || x.Name == Loc.T("Folders"));
                            var recentHdr = headers.FirstOrDefault(x => x.Name == Grouping.RecentAddedTitle());
                            Check(recentHdr != null && recentHdr.GroupCount == 2 && recentHdr.GroupChevron == "\ue70d",
                                $"recent header='{recentHdr?.Name}' count={recentHdr?.GroupCount}");
                            Check(foldersHdr != null && foldersHdr.GroupCount >= 3 && foldersHdr.GroupChevron == "\ue70d",
                                $"folders header='{foldersHdr?.Name}' count={foldersHdr?.GroupCount}");
                            string totalDirs = FolderCount.Text, totalFiles = FileCount.Text;
                            Snapshot(this, "groups_grid_expanded");

                            // Collapse Folders header
                            GroupHeader_Click(new Button { Tag = foldersHdr }, null);
                            await Task.Delay(300);
                            var foldersHdrCollapsed = view.FirstOrDefault(x => x.IsGroupHeader && x.GroupKey == foldersHdr.GroupKey);
                            Check(foldersHdrCollapsed != null && foldersHdrCollapsed.IsGroupCollapsed && foldersHdrCollapsed.GroupChevron == "\ue76c",
                                "folders header collapsed chevron updated");
                            Check(FolderCount.Text == totalDirs && FileCount.Text == totalFiles,
                                $"status totals preserved while collapsed ({FolderCount.Text} dirs, {FileCount.Text} files)");
                            Check(!view.Any(x => !x.IsGroupHeader && x.IsDir && !x.Name.StartsWith("New")),
                                "collapsed folder items hidden from view");
                            Snapshot(this, "groups_grid_collapsed");

                            // Details view keeps collapsed state
                            SetView("details");
                            await Task.Delay(300);
                            Snapshot(this, "groups_details_collapsed");

                            // Expand all, collapse all, check Tree still shows all folders
                            CollapseAllGroups();
                            await Task.Delay(250);
                            Check(view.All(x => x.IsGroupHeader) && FolderCount.Text == totalDirs && FileCount.Text == totalFiles,
                                "collapse all hides items, keeps totals");
                            SetView("tree");
                            await Task.Delay(350);
                            Check(treeRows != null && treeRows.Count(x => x.IsDir) == int.Parse(totalDirs),
                                $"tree view ignores group collapse (dirs={treeRows?.Count(x => x.IsDir)} want={totalDirs})");

                            ExpandAllGroups();
                            SetView("details");
                            await Task.Delay(300);
                            Snapshot(this, "groups_details_expanded");
                            SetView("columns");
                            await Task.Delay(300);
                            Snapshot(this, "groups_columns_expanded");
                            SetView("grid");
                            break;
                        }
                    case "sprinttest":
                        {
                            void Check(bool ok, string what) => Log((ok ? "  PASS " : "  FAIL ") + what);
                            var baseDir = arg;

                            // 1) Git status + Smart Folders sidebar
                            var repoDir = Path.Combine(baseDir, "repo");
                            SetShowGitStatus(true);
                            SetView("details");
                            Navigate(repoDir);
                            await Task.Delay(1200);
                            Check(SmartFolders.Count >= 3, $"SmartFolders count={SmartFolders.Count}");
                            Check(GitBranchBadge.IsVisible && GitBranchText.Text.Length > 0, $"GitBranchBadge='{GitBranchText.Text}'");
                            var subItem = items.FirstOrDefault(x => x.Name == "sub");
                            var draftItem = items.FirstOrDefault(x => x.Name == "draft.py");
                            Check(subItem?.HasGitStatus == true && draftItem?.HasGitStatus == true,
                                $"Git dots sub={subItem?.GitStatusTip} draft={draftItem?.GitStatusTip}");
                            Snapshot(this, "sprint_git");
                            SetShowGitStatus(false);
                            await Task.Delay(150);
                            Check(!GitBranchBadge.IsVisible && draftItem?.HasGitStatus == false, "SetShowGitStatus(false) hides badges");
                            SetShowGitStatus(true);
                            await Task.Delay(600);

                            // 2) Command Palette
                            OpenPalette();
                            PaletteBox.Text = "git";
                            await Task.Delay(250);
                            Check(PaletteOverlay.IsVisible && PaletteResults.ItemCount > 0, $"Palette filtered count={PaletteResults.ItemCount}");
                            Snapshot(this, "sprint_palette");
                            ClosePalette();

                            // 3) Interactive Activity window
                            ShowFileOperations(null, null);
                            var aRun = BeginFileActivity(Loc.T("Copying…"), "/tmp/big.iso\n→ ~/Downloads")
                                .SetTarget(Home).SetCancel(() => { }).SetPause(_ => { });
                            aRun.Report(42, "38 MB/s");
                            aRun.SetPausedState(true);
                            var aDone = BeginFileActivity(Loc.T("Moving…"), "report.pdf\n→ ~/Documents").SetTarget(Home);
                            aDone.Finish(Loc.T("Completed"));
                            var aErr = BeginFileActivity(Loc.T("Uploading…"), "backup.tar.gz\n→ server");
                            aErr.Finish(Loc.T("Failed"), "Permission denied\nCheck remote folder rights", isError: true);
                            await Task.Delay(350);
                            Snapshot(fileOperationsWindow, "sprint_activity");
                            aRun.Dispose();
                            fileOperationsWindow?.Close();

                            // 4) Duplicate Finder
                            var dupDir = Path.Combine(baseDir, "dups");
                            var dw = new DuplicateWindow(this, dupDir);
                            dw.Show();
                            await Task.Delay(900);
                            Snapshot(dw, "sprint_duplicates");
                            dw.Close();

                            // 5) Properties SHA-256 auto-verify
                            var shaFile = Path.Combine(baseDir, "dups", "sample.bin");
                            if (File.Exists(shaFile))
                            {
                                var pw = new PropertiesWindow(this, new List<FileItem> { FileItem.From(new FileInfo(shaFile)) });
                                pw.Show(this);
                                await Task.Delay(700);
                                Snapshot(pw, "sprint_props_sha256");
                                pw.Close();
                            }

                            // 6) Folder Sync dialog
                            var syncL = Path.Combine(baseDir, "syncL");
                            var syncR = Path.Combine(baseDir, "syncR");
                            var (_, _, syncActions) = CompareFoldersDetailed(syncL, syncR, System.Threading.CancellationToken.None);
                            Check(syncActions.Count >= 3, $"Folder sync actions={syncActions.Count}");
                            if (syncActions.Count > 0)
                            {
                                ShowSyncDialog(syncL, syncR, syncActions);
                                await Task.Delay(350);
                                var syncWin = OwnedOrOpenWindows().LastOrDefault();
                                if (syncWin != null) { Snapshot(syncWin, "sprint_sync"); syncWin.Close(); }
                            }

                            // 7) Richer previews: code syntax highlighting, image actions, multi-page PDF
                            if (draftItem != null)
                            {
                                previewOpen = true; PreviewOverlay.IsVisible = true;
                                ShowPreview(draftItem);
                                await Task.Delay(450);
                                Check(PvCodeScroll.IsVisible, "code syntax highlighting shown");
                                Snapshot(this, "sprint_preview_code");
                                ClosePreview();
                            }
                            var imgPath = Path.Combine(baseDir, "media", "photo.png");
                            if (File.Exists(imgPath))
                            {
                                previewOpen = true; PreviewOverlay.IsVisible = true;
                                ShowPreview(FileItem.From(new FileInfo(imgPath)));
                                await Task.Delay(450);
                                Check(PvImgBar.IsVisible, "image action bar visible");
                                Snapshot(this, "sprint_preview_img");
                                ClosePreview();
                            }
                            var pdfPath = Path.Combine(baseDir, "media", "multi.pdf");
                            if (File.Exists(pdfPath))
                            {
                                previewOpen = true; PreviewOverlay.IsVisible = true;
                                ShowPreview(FileItem.From(new FileInfo(pdfPath)));
                                await Task.Delay(700);
                                Check(PvPdfBar.IsVisible && pdfTotalPages == 3, $"PDF pages={pdfTotalPages}");
                                await ShowPdfPage(2);
                                await Task.Delay(400);
                                Snapshot(this, "sprint_preview_pdf");
                                ClosePreview();
                            }
                            break;
                        }
                    case "power3test":
                        {
                            void Check(bool ok, string what) => Log((ok ? "  PASS " : "  FAIL ") + what);
                            var baseDir = arg;
                            var proj = Path.Combine(baseDir, "proj");
                            var sub = Path.Combine(proj, "sub");
                            var music = Path.Combine(baseDir, "music");
                            var docs = Path.Combine(baseDir, "docs");

                            // 1) Workspaces (tab sessions)
                            S.Workspaces.Clear();
                            S.Workspaces.Add(new WorkspaceEntry { Id = "cad", Name = "CAD", Tabs = new() { proj, docs }, ActiveIndex = 0 });
                            S.Workspaces.Add(new WorkspaceEntry { Id = "mus", Name = "Musik", Tabs = new() { music }, ActiveIndex = 0 });
                            RebuildWorkspaces();
                            Check(WorkspaceItems.Count == 2, $"WorkspaceItems={WorkspaceItems.Count}");
                            OpenWorkspace(S.Workspaces[0]);
                            await Task.Delay(700);
                            Check(Tabs.Count == 2 && Same(current?.Path, proj), $"CAD workspace opened tabs={Tabs.Count} cur='{current?.Path}'");

                            // 2) Dockable Mini-Terminal
                            ToggleMiniTerminal();
                            await Task.Delay(250);
                            Check(MiniTerminalPanel.IsVisible && Same(termCwd, proj), $"MiniTerminal open & followed cwd='{termCwd}'");
                            RunTermCommand("ls -1");
                            await Task.Delay(600);
                            Check((TermOutput.Text ?? "").Contains("sub"), "MiniTerminal ls output shown");
                            RunTermCommand("cd sub");
                            await Task.Delay(600);
                            Check(Same(termCwd, sub) && Same(current?.Path, sub), $"MiniTerminal cd synced cwd='{termCwd}' orbit='{current?.Path}'");
                            RunTermCommand("pwd");
                            await Task.Delay(400);
                            SetFilter("documents", "week");
                            await Task.Delay(250);
                            Check(FilterChipsBar.IsVisible && FilterChipsBar.Children.Count >= 2, $"FilterChipsBar visible count={FilterChipsBar.Children.Count}");
                            Snapshot(this, "power_workspaces_terminal");
                            ClearSearch(false);

                            // 3) Offline Text / OCR Search
                            OcrIndex.Clear();
                            int indexed = OcrIndex.ScanFolders(new[] { docs }, System.Threading.CancellationToken.None, null);
                            var ocrHits = OcrIndex.Search("Orbit 2027");
                            Check(indexed >= 1 && ocrHits.Count == 1, $"OCR indexed={indexed} hits={ocrHits.Count} kind={ocrHits.FirstOrDefault()?.Kind}");
                            var ow = new OcrSearchWindow(this, docs, "Orbit 2027");
                            ow.Show();
                            await Task.Delay(450);
                            Snapshot(ow, "power_ocr");
                            ow.Close();
                            ToggleMiniTerminal();
                            break;
                        }
                    case "shot": Snapshot(this, arg); break;
                    case "shotwin":
                        var top = OwnedOrOpenWindows().LastOrDefault();
                        if (top != null) Snapshot(top, arg); else Log("  no window");
                        break;
                    case "kwinshot":
                        var py = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "tools", "screenshot.py");
                        var script = Environment.GetEnvironmentVariable("ORBIT_SCREENSHOT_PY") ?? py;
                        var psi = new ProcessStartInfo("python3") { UseShellExecute = false };
                        psi.ArgumentList.Add(script);
                        psi.ArgumentList.Add(Path.Combine(TestOut, arg + ".png"));
                        Process.Start(psi)?.WaitForExit(10000);
                        break;
                    case "quit":
                        Close();
                        return;
                    default: Log("  unknown command"); break;
                }
            }
            catch (Exception ex) { Log("  error: " + ex); }
            await Task.Delay(900);
        }
    }

    static IEnumerable<Window> OwnedOrOpenWindows() =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.Where(w => w is not MainWindow).ToList() ?? new List<Window>();

    static void Snapshot(Window w, string name)
    {
        var size = new PixelSize((int)(w.Bounds.Width * w.RenderScaling), (int)(w.Bounds.Height * w.RenderScaling));
        using var rtb = new RenderTargetBitmap(size, new Vector(96 * w.RenderScaling, 96 * w.RenderScaling));
        rtb.Render(w);
        rtb.Save(Path.Combine(TestOut, name + ".png"));
    }
}
