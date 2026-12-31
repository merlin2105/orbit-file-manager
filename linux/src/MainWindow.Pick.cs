using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Orbit;

/// <summary>
/// Picker mode: the window was started by the portal backend (orbit --pick …) to choose a file for another app
/// (e.g. "Upload a photo…" in the browser). The banner shows the dialog title plus Open/Save and Cancel;
/// Enter or a double-click on a file confirms it straight away.
/// </summary>
public partial class MainWindow
{
    void InitPickMode()
    {
        if (!PickSession.Active) return;
        PickBar.IsVisible = true;
        bool isSave = PickSession.Save;
        PickTitle.Text = string.IsNullOrEmpty(PickSession.Title) ? Loc.T(isSave ? "Save" : "Open") : PickSession.Title;
        PickOkBtn.Content = string.IsNullOrEmpty(PickSession.AcceptLabel) ? Loc.T(isSave ? "Save" : "Open") : PickSession.AcceptLabel;
        PickCancelBtn.Content = Loc.T("Cancel");
        if (isSave)
        {
            PickNameBox.IsVisible = true;
            PickNameBox.Text = PickSession.ProposedName ?? "";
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
        if (!PickSession.Active) return;
        var dir = current?.Path;
        if (PickSession.Save)
        {
            var name = (PickNameBox.Text ?? "").Trim();
            if (name.Length == 0 || string.IsNullOrEmpty(dir)) return;
            PickSession.Send(new[] { IconService.FileUri(Path.Combine(dir, name)) });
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
