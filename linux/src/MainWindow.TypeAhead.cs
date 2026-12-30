using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;

namespace Orbit;

/// <summary>
/// Dolphin-style type-ahead: while the file list has focus, typing letters selects the first item whose name
/// starts with what was typed. A pause of one and a half seconds starts a new search; typing the same letter
/// again steps to the next match.
/// </summary>
public partial class MainWindow
{
    string typeAhead = "";
    DateTime typeAheadAt;
    const int TypeAheadTimeoutMs = 1500;

    void Window_TextInput(object sender, TextInputEventArgs e)
    {
        if (e.Handled || string.IsNullOrEmpty(e.Text) || e.Text.Length != 1) return;
        if (TypeAhead(e.Text[0])) e.Handled = true;
    }

    /// <summary>Handles one typed character; returns true when it moved the selection.</summary>
    bool TypeAhead(char ch)
    {
        if (char.IsControl(ch)) return false;
        if (FocusManager?.GetFocusedElement() is TextBox) return false;
        if (findOpen || previewOpen) return false;

        var list = ActiveList;
        var items = (list.ItemsSource as IEnumerable)?.Cast<object>()
            .OfType<FileItem>().Where(f => !f.IsGroupHeader).ToList();
        if (items == null || items.Count == 0) return false;

        var now = DateTime.UtcNow;
        if ((now - typeAheadAt).TotalMilliseconds > TypeAheadTimeoutMs) typeAhead = "";
        typeAhead += ch;
        typeAheadAt = now;

        bool repeat = typeAhead.Length > 1 && typeAhead.All(c => c == typeAhead[0]);
        FileItem match = null;
        if (repeat)
        {
            // same letter again: step on to the next item starting with it, wrapping round
            var current = list.SelectedItem as FileItem;
            int start = current == null ? 0 : items.IndexOf(current) + 1;
            for (int i = 0; i < items.Count && start + i < items.Count * 2; i++)
            {
                var cand = items[(start + i) % items.Count];
                if (cand.Name.StartsWith(typeAhead[..1], StringComparison.CurrentCultureIgnoreCase)) { match = cand; break; }
            }
        }
        else
        {
            match = items.FirstOrDefault(f => f.Name.StartsWith(typeAhead, StringComparison.CurrentCultureIgnoreCase));
            if (match == null && typeAhead.Length > 1)
            {
                // the longer prefix matched nothing: start over with just this letter
                typeAhead = ch.ToString();
                match = items.FirstOrDefault(f => f.Name.StartsWith(typeAhead, StringComparison.CurrentCultureIgnoreCase));
            }
        }
        if (match == null) return false;

        list.SelectedItems?.Clear();
        list.SelectedItems?.Add(match);
        list.ScrollIntoView(match);
        if (!list.IsKeyboardFocusWithin) list.Focus();
        return true;
    }
}
