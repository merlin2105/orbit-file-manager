using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;

namespace Orbit;

/// <summary>
/// Local Git status indicator (read-only, async, cached — zero network or GitHub login required).
/// Runs local `git status --porcelain=v2 --branch` when inside a repository and shows branch + subtle status dots.
/// </summary>
public partial class MainWindow
{
    sealed record GitRepoState(
        string Root,
        string Branch,
        int Ahead,
        int Behind,
        int Modified,
        int Untracked,
        int Staged,
        int Conflict,
        Dictionary<string, string> StatusByRelPath,
        HashSet<string> Deleted,
        DateTime FetchedUtc);

    readonly Dictionary<string, GitRepoState> gitCache = new(StringComparer.Ordinal);
    int gitVersion;
    DispatcherTimer gitTimer;

    /// <summary>Files in the open folder changed: read the status again once things have been quiet for a moment.</summary>
    void RefreshGitStatusSoon()
    {
        if (!S.ShowGitStatus) return;
        if (gitTimer == null)
        {
            gitTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            gitTimer.Tick += (_, _) =>
            {
                gitTimer.Stop();
                gitCache.Clear();
                RefreshGitStatusAsync(current?.Path);
            };
        }
        gitTimer.Stop();
        gitTimer.Start();
    }

    internal void SetShowGitStatus(bool on)
    {
        S.ShowGitStatus = on;
        SaveSoon();
        if (!on)
        {
            gitVersion++;
            ClearGitBadges();
        }
        else
        {
            gitCache.Clear();
            RefreshGitStatusAsync(current?.Path);
        }
    }

    void ClearGitBadges()
    {
        if (GitBranchBadge != null) GitBranchBadge.IsVisible = false;
        foreach (var f in items) f.SetGitStatus(null);
    }

    void RefreshGitStatusAsync(string folderPath)
    {
        int ver = ++gitVersion;
        if (!S.ShowGitStatus || string.IsNullOrEmpty(folderPath) || IsTag(folderPath) || IsRemote(folderPath) || Archives.IsArc(folderPath) || global::Orbit.Drives.IsOrbitRcloneMount(folderPath) || !SafeDirExists(folderPath))
        {
            ClearGitBadges();
            return;
        }
        var gitExe = IconService.Which("git");
        if (gitExe == null)
        {
            ClearGitBadges();
            return;
        }
        var repoRoot = FindGitRoot(folderPath);
        if (repoRoot == null)
        {
            ClearGitBadges();
            return;
        }

        if (gitCache.TryGetValue(repoRoot, out var cached) && (DateTime.UtcNow - cached.FetchedUtc).TotalSeconds < 15)
        {
            ApplyGitState(folderPath, cached);
            return;
        }

        var snapshotItems = items.ToList();
        _ = Task.Run(() =>
        {
            var state = ReadGitState(gitExe, repoRoot);
            Dispatcher.UIThread.Post(() =>
            {
                if (ver != gitVersion || !S.ShowGitStatus || current == null || !Same(current.Path, folderPath)) return;
                if (state == null) { ClearGitBadges(); return; }
                gitCache[repoRoot] = state;
                ApplyGitState(folderPath, state, snapshotItems);
            });
        });
    }

    void ApplyGitState(string folderPath, GitRepoState state, List<FileItem> targetItems = null)
    {
        if (GitBranchBadge != null)
        {
            var parts = new List<string> { state.Branch };
            if (state.Ahead > 0) parts.Add($"↑{state.Ahead}");
            if (state.Behind > 0) parts.Add($"↓{state.Behind}");
            GitBranchText.Text = string.Join(" ", parts);
            bool dirty = state.Modified + state.Untracked + state.Staged + state.Conflict > 0;
            GitBranchDirtyDot.IsVisible = dirty;
            var tipParts = new List<string> { string.Format(Loc.T("Branch: {0}"), state.Branch) };
            if (state.Ahead > 0) tipParts.Add(string.Format(Loc.T("{0} ahead"), state.Ahead));
            if (state.Behind > 0) tipParts.Add(string.Format(Loc.T("{0} behind"), state.Behind));
            if (state.Conflict > 0) tipParts.Add(string.Format(Loc.T("{0} conflicts"), state.Conflict));
            if (state.Modified > 0) tipParts.Add(string.Format(Loc.T("{0} modified"), state.Modified));
            if (state.Staged > 0) tipParts.Add(string.Format(Loc.T("{0} staged"), state.Staged));
            if (state.Untracked > 0) tipParts.Add(string.Format(Loc.T("{0} untracked"), state.Untracked));
            if (!dirty && state.Ahead == 0 && state.Behind == 0) tipParts.Add(Loc.T("Working tree clean"));
            Avalonia.Controls.ToolTip.SetTip(GitBranchBadge, string.Join(" · ", tipParts));
            GitBranchBadge.IsVisible = true;
        }

        // Aggregate status upward to immediate entries in the currently displayed folder
        var entryStatuses = new Dictionary<string, string>(StringComparer.Ordinal);
        var inside = new Dictionary<string, List<(string Path, string Status, bool Deleted)>>(StringComparer.Ordinal);
        string relFolder;
        try { relFolder = Path.GetRelativePath(state.Root, folderPath); }
        catch { relFolder = "."; }
        if (relFolder == ".") relFolder = "";
        else relFolder = relFolder.Replace('\\', '/').Trim('/') + "/";

        bool insideNew = false; // git names only the topmost new folder, not what is in it
        foreach (var (relPath, st) in state.StatusByRelPath)
        {
            if (st == "untracked" && relFolder.StartsWith(relPath + "/", StringComparison.Ordinal)) insideNew = true;
            if (relFolder.Length > 0 && !relPath.StartsWith(relFolder, StringComparison.Ordinal)) continue;
            var rest = relPath[relFolder.Length..];
            if (rest.Length == 0) continue;
            int slash = rest.IndexOf('/');
            var childName = slash >= 0 ? rest[..slash] : rest;
            if (!entryStatuses.TryGetValue(childName, out var prev) || StatusPriority(st) > StatusPriority(prev))
                entryStatuses[childName] = st;
            if (slash < 0) continue;
            if (!inside.TryGetValue(childName, out var list)) inside[childName] = list = new();
            list.Add((rest[(slash + 1)..], st, state.Deleted.Contains(relPath)));
        }

        foreach (var f in targetItems ?? items)
        {
            if (f.IsGroupHeader) continue;
            if (entryStatuses.TryGetValue(f.Name, out var st)) f.SetGitStatus(st, GitTip(st, inside.GetValueOrDefault(f.Name)));
            else if (insideNew) f.SetGitStatus("untracked", Loc.T("Git: untracked") + "\n" + Loc.T("Is in a new folder that Git doesn't track yet."));
            else f.SetGitStatus(null);
        }
    }

    /// <summary>Why an item has its dot. For a folder: how many files inside have which status, and the first few of them.</summary>
    static string GitTip(string st, List<(string Path, string Status, bool Deleted)> files)
    {
        var (title, why) = st switch
        {
            "conflict" => ("Git: conflict", "Two versions contradict each other and have to be merged by hand."),
            "modified" => ("Git: modified", "Changed since the last commit and not staged yet."),
            "staged" => ("Git: staged", "Will be part of the next commit (git add)."),
            _ => ("Git: untracked", "Git doesn't track this file or folder yet."),
        };
        if (files == null) return Loc.T(title) + "\n" + Loc.T(why);

        var counts = new List<string>();
        void Count(string text, Func<(string Path, string Status, bool Deleted), bool> which)
        {
            int n = files.Count(which);
            if (n > 0) counts.Add(string.Format(Loc.T(text), n));
        }
        Count("{0} conflicts", x => x.Status == "conflict");
        Count("{0} modified", x => x.Status == "modified" && !x.Deleted);
        Count("{0} deleted", x => x.Status == "modified" && x.Deleted);
        Count("{0} staged", x => x.Status == "staged");
        Count("{0} untracked", x => x.Status == "untracked");

        const int max = 8;
        var lines = new List<string> { Loc.T(title), Loc.T("In this folder:") + " " + string.Join(" · ", counts), "" };
        foreach (var x in files.OrderByDescending(x => StatusPriority(x.Status)).ThenBy(x => x.Path, StringComparer.CurrentCultureIgnoreCase).Take(max))
            lines.Add($"{x.Path}  ({Loc.T(x.Deleted ? "deleted" : x.Status)})");
        if (files.Count > max) lines.Add(string.Format(Loc.T("… and {0} more"), files.Count - max));
        return string.Join("\n", lines);
    }

    static int StatusPriority(string st) => st switch
    {
        "conflict" => 4,
        "modified" => 3,
        "staged" => 2,
        "untracked" => 1,
        _ => 0,
    };

    static string FindGitRoot(string path)
    {
        try
        {
            var dir = Path.GetFullPath(path);
            for (int depth = 0; depth < 32 && !string.IsNullOrEmpty(dir); depth++)
            {
                var dotGit = Path.Combine(dir, ".git");
                if (Directory.Exists(dotGit) || File.Exists(dotGit)) return dir;
                var parent = Path.GetDirectoryName(dir);
                if (parent == null || parent == dir) break;
                dir = parent;
            }
        }
        catch { }
        return null;
    }

    static GitRepoState ReadGitState(string gitExe, string repoRoot)
    {
        try
        {
            var psi = new ProcessStartInfo(gitExe)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-C");
            psi.ArgumentList.Add(repoRoot);
            psi.ArgumentList.Add("--no-optional-locks");
            // a repository's own config may name a program here, which must not run just because its folder is opened
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("core.fsmonitor=false");
            psi.ArgumentList.Add("status");
            psi.ArgumentList.Add("--porcelain=v2");
            psi.ArgumentList.Add("--branch");
            psi.ArgumentList.Add("--untracked-files=normal");
            psi.ArgumentList.Add("-z"); // names as they are; otherwise git escapes umlauts and other special characters
            psi.StandardOutputEncoding = System.Text.Encoding.UTF8;
            using var p = Process.Start(psi);
            if (p == null) return null;
            var output = p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(4000) || p.ExitCode != 0)
            {
                try { if (!p.HasExited) p.Kill(true); } catch { }
                return null;
            }

            string branch = "HEAD";
            int ahead = 0, behind = 0, modified = 0, untracked = 0, staged = 0, conflict = 0;
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var deleted = new HashSet<string>(StringComparer.Ordinal);
            void SetPath(string rel, string st)
            {
                rel = rel.Replace('\\', '/').TrimStart('/');
                if (rel.Length == 0) return;
                if (!map.TryGetValue(rel, out var prev) || StatusPriority(st) > StatusPriority(prev))
                    map[rel] = st;
            }

            var records = output.Split('\0');
            for (int i = 0; i < records.Length; i++)
            {
                var line = records[i];
                if (line.Length == 0) continue;
                if (line.StartsWith("# branch.head ", StringComparison.Ordinal))
                {
                    var h = line[14..].Trim();
                    branch = h == "(detached)" ? "detached" : h;
                }
                else if (line.StartsWith("# branch.ab ", StringComparison.Ordinal))
                {
                    foreach (var tok in line[12..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (tok.StartsWith('+') && int.TryParse(tok[1..], out var a)) ahead = a;
                        else if (tok.StartsWith('-') && int.TryParse(tok[1..], out var b)) behind = b;
                    }
                }
                else if (line.StartsWith("? ", StringComparison.Ordinal))
                {
                    untracked++;
                    SetPath(line[2..].TrimEnd('/'), "untracked");
                }
                else if (line.StartsWith("u ", StringComparison.Ordinal))
                {
                    conflict++;
                    var parts = line.Split(' ', 11);
                    if (parts.Length >= 11) SetPath(parts[10], "conflict");
                }
                else if (line.StartsWith("1 ", StringComparison.Ordinal))
                {
                    var parts = line.Split(' ', 9);
                    if (parts.Length < 9) continue;
                    var xy = parts[1];
                    bool idxChanged = xy.Length > 0 && xy[0] != '.';
                    bool wtChanged = xy.Length > 1 && xy[1] != '.';
                    if (xy.Contains('D')) deleted.Add(parts[8]);
                    if (wtChanged) { modified++; SetPath(parts[8], "modified"); }
                    else if (idxChanged) { staged++; SetPath(parts[8], "staged"); }
                }
                else if (line.StartsWith("2 ", StringComparison.Ordinal))
                {
                    i++; // the next record is the old name
                    var parts = line.Split(' ', 10);
                    if (parts.Length < 10) continue;
                    var rel = parts[9];
                    var xy = parts[1];
                    bool wtChanged = xy.Length > 1 && xy[1] != '.';
                    if (wtChanged) { modified++; SetPath(rel, "modified"); }
                    else { staged++; SetPath(rel, "staged"); }
                }
            }

            return new GitRepoState(repoRoot, branch, ahead, behind, modified, untracked, staged, conflict, map, deleted, DateTime.UtcNow);
        }
        catch { return null; }
    }
}
