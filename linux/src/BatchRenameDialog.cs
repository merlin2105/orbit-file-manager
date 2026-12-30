using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Orbit;

/// <summary>
/// Dolphin's "Rename…" for several items: a name template with a counter (# / ##, * = old name) or a
/// search-and-replace pass, with a live preview before anything touches the disk.
/// </summary>
public sealed class BatchRenameDialog : OrbitWindow
{
    readonly MainWindow main;
    readonly List<FileItem> items;
    readonly TextBox template, search, replace, startBox, stepBox;
    readonly CheckBox keepExt, regexBox, caseBox;
    readonly RadioButton modeNumber, modeReplace;
    readonly StackPanel numPanel, repPanel, preview;
    readonly TextBlock countBlock;

    public BatchRenameDialog(MainWindow main, List<FileItem> items)
    {
        this.main = main;
        this.items = items;
        Title = Loc.T("Rename multiple items");
        Width = 580;
        Height = 560;
        CanResize = false;

        var root = new DockPanel();
        var head = Ui.TitleBar(this, "", Loc.T("Rename multiple items"), out _, out _, Close);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        // ---- bottom buttons
        var bottom = new StackPanel { Margin = new Thickness(22, 10, 22, 18) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 10 };
        var cancel = Ui.Dlg(Loc.T("Cancel"));
        cancel.Click += (_, _) => Close();
        var okBtn = Ui.Dlg(Loc.T("Rename"), true);
        okBtn.Click += (_, _) => Apply();
        buttons.Children.Add(cancel);
        buttons.Children.Add(okBtn);
        bottom.Children.Add(buttons);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        // ---- body
        var body = new StackPanel { Margin = new Thickness(22, 0, 22, 6) };
        body.Children.Add(Ui.Sub(string.Format(Loc.T("{0} items selected"), items.Count.ToString("N0")), new Thickness(0, 0, 0, 8)));

        modeNumber = Ui.Seg(Loc.T("Name and number"), "brMode", true);
        modeReplace = Ui.Seg(Loc.T("Search and replace"), "brMode");
        body.Children.Add(Ui.SegBar(modeNumber, modeReplace));

        TextBox LabeledBox(StackPanel host, string label, string initial, double width)
        {
            var sp = new StackPanel { Spacing = 4 };
            sp.Children.Add(Ui.Sub(label, new Thickness(0)));
            var tb = Ui.Field(initial);
            tb.Width = width;
            sp.Children.Add(tb);
            host.Children.Add(sp);
            return tb;
        }

        // mode 1: name and number
        numPanel = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Spacing = 4 };
        numPanel.Children.Add(Ui.Sub(Loc.T("Template: # = number (## = padded), * = original name"), new Thickness(0)));
        template = Ui.Field("### *");
        numPanel.Children.Add(template);
        var numRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(0, 8, 0, 0) };
        startBox = LabeledBox(numRow, Loc.T("Start at"), "1", 90);
        stepBox = LabeledBox(numRow, Loc.T("Step"), "1", 90);
        numPanel.Children.Add(numRow);
        body.Children.Add(numPanel);

        // mode 2: search and replace
        repPanel = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Spacing = 4 };
        search = LabeledBox(repPanel, Loc.T("Search for"), "", 520);
        replace = LabeledBox(repPanel, Loc.T("Replace with"), "", 520);
        var opts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Margin = new Thickness(0, 6, 0, 0) };
        regexBox = Ui.Check(Loc.T("Regular expression"));
        caseBox = Ui.Check(Loc.T("Case sensitive"));
        opts.Children.Add(regexBox);
        opts.Children.Add(caseBox);
        repPanel.Children.Add(opts);
        body.Children.Add(repPanel);

        keepExt = Ui.Check(Loc.T("Keep file extension"), true);
        keepExt.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(keepExt);

        body.Children.Add(Ui.Sub(Loc.T("Preview"), new Thickness(0, 14, 0, 4)));
        preview = new StackPanel { Spacing = 3 };
        var scroll = new ScrollViewer
        {
            Height = 190,
            Content = preview,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        body.Children.Add(scroll);
        countBlock = Ui.Sub("", new Thickness(0, 6, 0, 0));
        body.Children.Add(countBlock);
        root.Children.Add(body);

        SetBody(root);

        template.TextChanged += (_, _) => UpdatePreview();
        search.TextChanged += (_, _) => UpdatePreview();
        replace.TextChanged += (_, _) => UpdatePreview();
        startBox.TextChanged += (_, _) => UpdatePreview();
        stepBox.TextChanged += (_, _) => UpdatePreview();
        keepExt.Click += (_, _) => UpdatePreview();
        regexBox.Click += (_, _) => UpdatePreview();
        caseBox.Click += (_, _) => UpdatePreview();
        modeNumber.IsCheckedChanged += (_, _) => UpdateMode();
        modeReplace.IsCheckedChanged += (_, _) => UpdateMode();

        Opened += (_, _) => { template.Focus(); template.SelectAll(); };
        UpdateMode();
    }

    void UpdateMode()
    {
        bool num = modeNumber.IsChecked == true;
        numPanel.IsVisible = num;
        repPanel.IsVisible = !num;
        UpdatePreview();
    }

    static int ParseInt(string s, int fallback)
    {
        int.TryParse((s ?? "").Trim(), out var v);
        return v;
    }

    static bool ValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name != "." && name != ".." && name.IndexOf('/') < 0 && name.IndexOf('\0') < 0;

    /// <summary>Old name → new name for every item, in selection order.</summary>
    IEnumerable<(FileItem f, string oldName, string newName)> Plan()
    {
        bool num = modeNumber.IsChecked == true;
        bool keepExtOn = keepExt.IsChecked == true;
        int number = ParseInt(startBox.Text, 1);
        int step = ParseInt(stepBox.Text, 2);
        if (step == 0) step = 1;
        string tpl = template.Text ?? "";
        string find = search.Text ?? "";
        string repl = replace.Text ?? "";
        bool useRegex = regexBox.IsChecked == true;
        bool caseSensitive = caseBox.IsChecked == true;

        foreach (var f in items)
        {
            string name = f.Name;
            string stem = name, ext = "";
            if (keepExtOn && !f.IsDir)
            {
                ext = f.Ext ?? "";
                if (ext.Length > 0 && name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) stem = name[..^ext.Length];
                else ext = "";
            }
            string newStem;
            if (num)
            {
                newStem = Regex.Replace(tpl, "#+", m => number.ToString().PadLeft(m.Length, '0'));
                newStem = newStem.Replace("*", stem);
            }
            else if (find.Length == 0)
            {
                newStem = stem;
            }
            else if (useRegex)
            {
                try { newStem = Regex.Replace(stem, find, repl, caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase); }
                catch { newStem = stem; }
            }
            else if (caseSensitive)
            {
                newStem = stem.Replace(find, repl);
            }
            else
            {
                newStem = Regex.Replace(stem, Regex.Escape(find), _ => repl, RegexOptions.IgnoreCase);
            }
            yield return (f, name, newStem + ext);
            number += step;
        }
    }

    void UpdatePreview()
    {
        preview.Children.Clear();
        var plan = Plan().ToList();
        int changed = 0;
        var taken = new HashSet<string>(StringComparer.Ordinal);
        int shown = 0;
        foreach (var (f, oldName, newName) in plan)
        {
            bool same = newName == oldName;
            bool valid = ValidName(newName);
            string note = "";
            if (!valid) note = "  " + Loc.T("invalid name");
            else if (!same)
            {
                try
                {
                    var dir = Path.GetDirectoryName(f.FullPath) ?? "";
                    var dest = Path.Combine(dir, newName);
                    if (taken.Contains(dest)) note = "  " + Loc.T("name in use");
                    taken.Add(dest);
                }
                catch { }
            }
            if (!same) changed++;
            if (shown++ >= 200) continue;
            var row = new TextBlock
            {
                FontSize = 12.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Text = same ? oldName : $"{oldName}  →  {newName}{note}"
            };
            if (note.Length > 0) row.Foreground = Application.Current!.TryFindResource("AccentBrush", out var ab) ? ab as IBrush : null;
            else if (same || !valid) row.Opacity = 0.55;
            preview.Children.Add(row);
        }
        int hidden = items.Count - Math.Min(items.Count, 200);
        countBlock.Text = string.Format(Loc.T("{0} renamed"), changed.ToString("N0"))
            + (hidden > 0 ? "  ·  " + string.Format(Loc.T("… and {0} more"), hidden.ToString("N0")) : "");
    }

    void Apply()
    {
        var plan = Plan().ToList();
        int ok = 0, failed = 0;
        string firstError = null;
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var donePairs = new List<(string from, string to)>();
        foreach (var (f, oldName, newName) in plan)
        {
            if (newName == oldName) continue;
            if (!ValidName(newName)) { failed++; continue; }
            string dir;
            try { dir = Path.GetDirectoryName(f.FullPath); } catch { dir = null; }
            if (string.IsNullOrEmpty(dir)) { failed++; continue; }
            var dest = Path.Combine(dir, newName);
            if (taken.Contains(dest)) { failed++; continue; }
            try
            {
                if (File.Exists(dest) || Directory.Exists(dest))
                {
                    // case-only rename on a case-insensitive file system: allow when it's the same file
                    var a = Path.GetFullPath(f.FullPath);
                    var b = Path.GetFullPath(dest);
                    if (!string.Equals(a, b, StringComparison.Ordinal)) { failed++; continue; }
                }
                File.Move(f.FullPath, dest);
                donePairs.Add((f.FullPath, dest));
                taken.Add(dest);
                ok++;
            }
            catch (Exception ex)
            {
                failed++;
                firstError ??= ex.Message;
            }
        }
        Close();
        if (donePairs.Count > 0)
            UndoStack.Push(Loc.T("Rename multiple items"), () => UndoStack.MoveBackAll(donePairs));
        if (ok > 0) main.RefreshAfterBatchRename();
        string msg = string.Format(Loc.T("{0} renamed"), ok.ToString("N0"));
        if (failed > 0) msg += "  ·  " + Loc.T("Couldn't rename some items:") + " " + (firstError ?? failed.ToString());
        main.Toast(msg);
    }
}
