using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Orbit;

/// <summary>
/// Dockable Mini-Terminal (Ctrl+`) inside Orbit: automatically follows the active folder,
/// syncs `cd` back to Orbit, streams stdout/stderr live with ANSI stripping, history, Ctrl+C, and Tab completion.
/// </summary>
public partial class MainWindow
{
    static readonly Regex AnsiEscape = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B\][^\x07]*\x07", RegexOptions.Compiled);
    const string PwdMarker = "__ORBIT_PWD__:";

    string termCwd = Home;
    bool termFollow = true;
    Process termProc;
    readonly List<string> termHistory = new();
    int termHistoryIdx = -1;
    readonly StringBuilder termBuf = new();
    const int MaxTermChars = 60_000;

    void WireMiniTerminal()
    {
        TermInput.AddHandler(KeyDownEvent, TermInput_KeyDown, RoutingStrategies.Tunnel);
    }

    internal void ToggleMiniTerminal()
    {
        bool open = !MiniTerminalPanel.IsVisible;
        MiniTerminalPanel.IsVisible = open;
        if (open)
        {
            if (termFollow && current != null && SafeDirExists(current.Path))
                termCwd = current.Path;
            UpdateTermPrompt();
            if (termBuf.Length == 0)
                AppendTermLine(string.Format(Loc.T("Orbit Mini-Terminal — cwd: {0}  (Ctrl+C stop · Ctrl+L clear · Esc close)"), termCwd));
            Dispatcher.UIThread.Post(() => TermInput.Focus(), DispatcherPriority.Input);
        }
        else
        {
            FocusList();
        }
    }

    void SyncTerminalFolder(string folderPath)
    {
        if (!termFollow || termProc != null || string.IsNullOrEmpty(folderPath) || global::Orbit.Drives.IsOrbitRcloneMount(folderPath) || !SafeDirExists(folderPath)) return;
        if (string.Equals(termCwd, folderPath, StringComparison.Ordinal)) return;
        termCwd = folderPath;
        if (MiniTerminalPanel?.IsVisible == true) UpdateTermPrompt();
    }

    void UpdateTermPrompt()
    {
        if (TermCwdText != null) TermCwdText.Text = termCwd;
        if (TermPrompt != null)
        {
            var leaf = Path.GetFileName(termCwd.TrimEnd('/'));
            if (string.IsNullOrEmpty(leaf)) leaf = "/";
            if (Same(termCwd, Home)) leaf = "~";
            TermPrompt.Text = $"{leaf} $";
        }
    }

    void TermFollow_Click(object sender, RoutedEventArgs e)
    {
        termFollow = TermFollowBtn.IsChecked == true;
        if (termFollow && current != null && SafeDirExists(current.Path))
        {
            termCwd = current.Path;
            UpdateTermPrompt();
        }
    }

    void TermClear_Click(object sender, RoutedEventArgs e)
    {
        termBuf.Clear();
        TermOutput.Text = "";
        TermInput.Focus();
    }

    void TermStop_Click(object sender, RoutedEventArgs e) => KillTermCommand();

    void TermExternal_Click(object sender, RoutedEventArgs e) =>
        Try(() => Shell.OpenTerminal(SafeDirExists(termCwd) ? termCwd : Home));

    void TermClose_Click(object sender, RoutedEventArgs e)
    {
        MiniTerminalPanel.IsVisible = false;
        FocusList();
    }

    void KillTermCommand()
    {
        var p = termProc;
        if (p == null) return;
        try { if (!p.HasExited) p.Kill(true); } catch { }
        AppendTermLine("^C");
    }

    void TermInput_KeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        if (ctrl && e.Key == Key.C && termProc != null)
        {
            KillTermCommand();
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.L)
        {
            TermClear_Click(null, null);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (termProc != null) KillTermCommand();
            else TermClose_Click(null, null);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Up && termHistory.Count > 0)
        {
            termHistoryIdx = termHistoryIdx < 0 ? termHistory.Count - 1 : Math.Max(0, termHistoryIdx - 1);
            TermInput.Text = termHistory[termHistoryIdx];
            TermInput.CaretIndex = TermInput.Text.Length;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Down && termHistoryIdx >= 0)
        {
            termHistoryIdx++;
            if (termHistoryIdx >= termHistory.Count) { termHistoryIdx = -1; TermInput.Text = ""; }
            else TermInput.Text = termHistory[termHistoryIdx];
            TermInput.CaretIndex = (TermInput.Text ?? "").Length;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Tab)
        {
            CompleteTermToken();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter)
        {
            var cmd = (TermInput.Text ?? "").Trim();
            TermInput.Text = "";
            termHistoryIdx = -1;
            if (cmd.Length > 0)
            {
                if (termHistory.Count == 0 || termHistory[^1] != cmd) termHistory.Add(cmd);
                RunTermCommand(cmd);
            }
            e.Handled = true;
        }
    }

    void CompleteTermToken()
    {
        var text = TermInput.Text ?? "";
        int split = text.LastIndexOf(' ');
        var prefix = split >= 0 ? text[(split + 1)..] : text;
        if (prefix.Length == 0 || !SafeDirExists(termCwd)) return;
        try
        {
            var dir = Path.GetDirectoryName(prefix);
            var leaf = Path.GetFileName(prefix);
            var searchDir = string.IsNullOrEmpty(dir) ? termCwd : Path.IsPathRooted(dir) ? dir : Path.GetFullPath(Path.Combine(termCwd, dir));
            if (!Directory.Exists(searchDir)) return;
            var match = Directory.EnumerateFileSystemEntries(searchDir)
                .Select(Path.GetFileName)
                .FirstOrDefault(n => n.StartsWith(leaf, StringComparison.OrdinalIgnoreCase));
            if (match == null) return;
            var head = split >= 0 ? text[..(split + 1)] : "";
            var replacement = string.IsNullOrEmpty(dir) ? match : Path.Combine(dir, match);
            if (Directory.Exists(Path.Combine(searchDir, match))) replacement += "/";
            TermInput.Text = head + replacement;
            TermInput.CaretIndex = TermInput.Text.Length;
        }
        catch { }
    }

    void AppendTermLine(string line)
    {
        if (line == null) return;
        var clean = AnsiEscape.Replace(line, "");
        if (termBuf.Length > 0) termBuf.Append('\n');
        termBuf.Append(clean);
        if (termBuf.Length > MaxTermChars)
            termBuf.Remove(0, termBuf.Length - MaxTermChars + 4096);
        TermOutput.Text = termBuf.ToString();
        TermOutput.CaretIndex = TermOutput.Text.Length;
    }

    void RunTermCommand(string cmd)
    {
        if (termProc != null) { AppendTermLine(Loc.T("A command is already running — press Ctrl+C to stop it.")); return; }
        if (cmd is "clear" or "cls") { TermClear_Click(null, null); return; }

        AppendTermLine($"{TermPrompt.Text} {cmd}");
        var bash = File.Exists("/bin/bash") ? "/bin/bash" : (IconService.Which("bash") ?? "/bin/sh");
        var cwd = SafeDirExists(termCwd) ? termCwd : Home;
        var wrapped = $"{cmd}\n__ec=$?\nprintf '\\n{PwdMarker}%s\\n' \"$PWD\"\nexit $__ec";

        var psi = new ProcessStartInfo(bash)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.Environment["TERM"] = "dumb";
        psi.Environment["NO_COLOR"] = "1";
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(wrapped);

        Process p;
        try { p = Process.Start(psi); }
        catch (Exception ex) { AppendTermLine(ex.Message); return; }
        if (p == null) return;

        termProc = p;
        TermStopBtn.IsVisible = true;
        TermInput.IsEnabled = false;

        _ = Task.Run(async () =>
        {
            string newPwd = null;
            async Task Pump(StreamReader reader)
            {
                while (await reader.ReadLineAsync() is { } line)
                {
                    if (line.StartsWith(PwdMarker, StringComparison.Ordinal))
                    {
                        newPwd = line[PwdMarker.Length..].Trim();
                        continue;
                    }
                    Dispatcher.UIThread.Post(() => AppendTermLine(line));
                }
            }
            try
            {
                await Task.WhenAll(Pump(p.StandardOutput), Pump(p.StandardError));
                await p.WaitForExitAsync();
            }
            catch { }
            int exitCode = 0;
            try { exitCode = p.ExitCode; } catch { }
            try { p.Dispose(); } catch { }

            Dispatcher.UIThread.Post(() =>
            {
                termProc = null;
                TermStopBtn.IsVisible = false;
                TermInput.IsEnabled = true;
                if (!string.IsNullOrEmpty(newPwd) && SafeDirExists(newPwd) && !Same(newPwd, termCwd))
                {
                    termCwd = newPwd;
                    UpdateTermPrompt();
                    if (termFollow && current != null && !Same(current.Path, newPwd))
                        Navigate(newPwd);
                }
                if (exitCode != 0 && exitCode != 137 && exitCode != 143)
                    AppendTermLine($"[exit {exitCode}]");
                if (MiniTerminalPanel.IsVisible) TermInput.Focus();
            });
        });
    }
}
