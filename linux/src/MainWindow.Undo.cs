using System;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Orbit;

public partial class MainWindow
{
    /// <summary>Ctrl+Z: puts the files of the most recent move / rename / trash action back (on a worker, the file work can touch slow mounts).</summary>
    internal async void UndoLastAction()
    {
        if (UndoStack.Count == 0)
        {
            Toast(Loc.T("Nothing to undo"));
            return;
        }
        var (label, error, moved) = await Task.Run(UndoStack.Undo);
        if (label == null)
        {
            Toast(Loc.T("Nothing to undo"));
            return;
        }
        MovePathReferences(moved);
        LoadCurrent(keepSelection: true);
        if (error != null) Toast(string.Format(Loc.T("Couldn't undo “{0}”: {1}"), label, error));
        else Toast(string.Format(Loc.T("Undone: {0}"), label));
    }
}
