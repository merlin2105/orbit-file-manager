using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Orbit;

/// <summary>
/// Picker mode: the window was started by the portal backend (orbit --pick …) to choose a file for another app
/// (e.g. "Upload a photo…" in the browser). The bar at the bottom names the task and the folder and has Open/Save and Cancel;
/// Enter or a double-click on a file confirms it straight away.
/// </summary>
public partial class MainWindow
{
    void InitPickMode()
    {
        if (!PickSession.Active) return;
        PickBar.IsVisible = true;
        bool isSave = PickSession.Save;
        // apps send titles like "All files", so the bar says itself what is being asked for
        PickTitle.Text = Loc.T(isSave ? "Save file" : PickSession.Directory ? "Choose folder" : PickSession.Multiple ? "Open files" : "Open file");
        PickOkBtn.Content = string.IsNullOrEmpty(PickSession.AcceptLabel) ? Loc.T(isSave ? "Save" : "Open") : PickSession.AcceptLabel;
        PickCancelBtn.Content = Loc.T("Cancel");
        if (isSave)
        {
            PickNameBox.IsVisible = true;
            PickSelText.IsVisible = false;
            PickNameBox.Text = PickSession.ProposedName ?? "";
            pickFocusName = true;
        }
        if (!string.IsNullOrEmpty(PickSession.TestPath))
        {
            // headless test hook: confirm the given path shortly after the window opened
            var target = PickSession.TestPath;
            DispatcherTimer.RunOnce(() =>
            {
                if (isSave)
                {
                    var dir = current?.Path ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    PickSession.Send(new[] { IconService.FileUri(Path.Combine(dir, Path.GetFileName(target))) });
                }
                else
                {
                    PickSession.Send(new[] { IconService.FileUri(target) });
                }
            }, TimeSpan.FromMilliseconds(1200));
        }
    }

    bool pickFocusName, pickConfirming;

    /// <summary>Puts the cursor into the name with everything but the extension selected, ready to type over.</summary>
    void FocusPickName() => Dispatcher.UIThread.Post(() =>
    {
        PickNameBox.Focus();
        var name = PickNameBox.Text ?? "";
        int dot = name.LastIndexOf('.');
        PickNameBox.SelectionStart = 0;
        PickNameBox.SelectionEnd = dot > 0 ? dot : name.Length;
    }, DispatcherPriority.Background);

    /// <summary>A real folder on disk (or mount): not the Trash, a tag, a smart folder, an archive or an SFTP address.</summary>
    static bool IsPickFolder(string path) => path != null && path.StartsWith('/') && !Archives.IsArc(path);

    void UpdatePickBar()
    {
        if (!PickSession.Active) return;
        var dir = current?.Path;
        bool canPickHere = IsPickFolder(dir);
        PickFolderText.Text = string.Format(Loc.T("in {0}"), Display(dir));
        if (PickSession.Save)
        {
            var name = (PickNameBox.Text ?? "").Trim();
            PickOkBtn.IsEnabled = canPickHere && name.Length > 0 && name is not ("." or "..") && !name.Contains('/');
            return;
        }
        var sel = Selected();
        if (PickSession.Directory)
        {
            var d = sel.FirstOrDefault(f => f.IsDir);
            PickSelText.Text = d?.Name ?? Display(dir);
            PickOkBtn.IsEnabled = d != null || canPickHere;
            return;
        }
        var files = sel.Where(f => !f.IsDir).ToList();
        PickSelText.Text = files.Count == 0 ? Loc.T("No file selected")
            : files.Count == 1 || !PickSession.Multiple ? files[0].Name
            : string.Format(Loc.T("{0} files selected"), files.Count);
        PickOkBtn.IsEnabled = files.Count > 0;
    }

    void PickNameBox_TextChanged(object sender, TextChangedEventArgs e) => UpdatePickBar();

    void PickNameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        ConfirmPick();
    }

    /// <summary>Saves under the typed name; asks first when that file is already there, because the calling app won't.</summary>
    async void ConfirmSave(string dir)
    {
        if (pickConfirming) return;
        pickConfirming = true;
        try
        {
            var name = PickNameBox.Text.Trim();
            var target = Path.Combine(dir, name);
            var (isDir, isFile) = await Task.Run(() => (Directory.Exists(target), File.Exists(target)));
            if (isDir) { Toast(string.Format(Loc.T("“{0}” already exists"), name)); return; }
            if (isFile && !await Dialog.Ask(this, Loc.T("Replace file?"),
                    string.Format(Loc.T("“{0}” already exists in “{1}”. Replace it?"), name, Display(dir)),
                    Loc.T("Replace"), Loc.T("Cancel"), warning: true, yesIsDefault: false))
            {
                FocusPickName();
                return;
            }
            PickSession.Send(new[] { IconService.FileUri(target) });
        }
        finally { pickConfirming = false; }
    }

    /// <summary>Enter or double-click on a file while picking: hand the selection to the portal instead of opening it.</summary>
    bool TryPickSelection(List<FileItem> sel)
    {
        if (!PickSession.Active || PickSession.Save) return false;
        var files = sel.Where(f => !f.IsDir).ToList();
        if (files.Count == 0) return false;
        PickSession.Send(files.Take(PickSession.Multiple ? files.Count : 1).Select(f => IconService.FileUri(f.FullPath)));
        return true;
    }

    void PickOk_Click(object sender, RoutedEventArgs e) => ConfirmPick();
    void PickCancel_Click(object sender, RoutedEventArgs e) => PickSession.Cancel();

    void ConfirmPick()
    {
        if (!PickSession.Active || !PickOkBtn.IsEnabled) return;
        var dir = current?.Path;
        if (PickSession.Save)
        {
            ConfirmSave(dir);
            return;
        }
        var sel = Selected();
        if (PickSession.Directory)
        {
            var d = sel.FirstOrDefault(f => f.IsDir);
            var path = d?.FullPath ?? dir;
            if (!string.IsNullOrEmpty(path)) PickSession.Send(new[] { IconService.FileUri(path) });
            return;
        }
        var files = sel.Where(f => !f.IsDir).ToList();
        if (files.Count == 0) return;
        PickSession.Send(files.Take(PickSession.Multiple ? files.Count : 1).Select(f => IconService.FileUri(f.FullPath)));
    }
}
