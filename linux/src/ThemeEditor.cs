using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Orbit;

/// <summary>Changes the colours of a theme and saves the result as one of the user's own themes. While the theme in use is
/// edited, the whole app shows each change at once; closing without saving brings the old colours back.</summary>
public sealed class ThemeEditor : OrbitWindow
{
    /// <summary>One colour with its swatch, lighter/darker slider, number and "undo" button.</summary>
    sealed class Row
    {
        public string Key, Title;
        public Color Color;
        public double Hue, Saturation; // kept apart, because black and white have neither and the way back needs them
        public Border Swatch;
        public Slider Light;
        public TextBox Number;
        public Button Undo, Pick;
    }

    readonly MainWindow main;
    readonly ThemeDef original;
    readonly Dictionary<string, Row> rows = new(StringComparer.Ordinal);
    readonly Border preview = new() { Width = 190, CornerRadius = new CornerRadius(7), ClipToBounds = true };
    readonly TextBlock hint = Ui.Sub("");
    readonly TextBlock problem = new() { Foreground = new SolidColorBrush(Color.Parse("#F38BA8")), TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 0, 0, 8) };
    readonly TextBox nameBox = new() { Classes = { "field", "input" }, MaxLength = Themes.MaxName };
    readonly DispatcherTimer settle;
    ThemeDef draft;
    bool showing, queued, closed, leave;

    static AppSettings S => AppSettings.Current;
    /// <summary>Is the edited theme the one in use?</summary>
    bool Live => string.Equals(S.Theme, original.Name, StringComparison.OrdinalIgnoreCase);
    internal bool Dirty => !ReferenceEquals(draft, original);
    internal string EditedName => original.Name;

    public ThemeEditor(MainWindow owner, ThemeDef theme)
    {
        main = owner;
        original = draft = theme;
        Title = Loc.T("Theme editor");
        var screen = owner.Screens.ScreenFromWindow(owner);
        var room = screen == null ? new Size(double.PositiveInfinity, double.PositiveInfinity) : screen.WorkingArea.Size.ToSize(screen.Scaling);
        Float(Math.Min(720, room.Width - 64), Math.Min(720, room.Height - 64), 600, 440);
        // tinted icons and a few drawn parts are made again only when the slider rests
        settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        settle.Tick += (_, _) => { settle.Stop(); if (Live) main.SetTheme(S.Theme); };

        var root = new Grid { RowDefinitions = new RowDefinitions("48,Auto,*,Auto") };
        var head = new DockPanel { Margin = new Thickness(20, 0, 8, 0) };
        var close = Ui.Icon("\ue711", 11);
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(Ui.Glyph("\ue70f", 15, "AccentBrush", new Thickness(0, 0, 10, 0)));
        head.Children.Add(new TextBlock { Text = string.Format(Loc.T("Edit theme: {0}"), theme.Name), FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        DragArea(head);
        root.Children.Add(head);

        var top = new DockPanel { Margin = new Thickness(20, 2, 20, 14) };
        var previewFrame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = preview, VerticalAlignment = VerticalAlignment.Center }.Brush(Border.BorderBrushProperty, "LineBrush");
        DockPanel.SetDock(previewFrame, Dock.Left);
        top.Children.Add(previewFrame);
        hint.Margin = new Thickness(16, 0, 0, 0);
        hint.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(hint);
        Grid.SetRow(top, 1);
        root.Children.Add(top);

        var list = new StackPanel { Margin = new Thickness(20, 0, 20, 12) };
        void Section(string title, string sub, IEnumerable<(string Key, string Title)> items, double space)
        {
            list.Children.Add(Ui.H2(Loc.T(title), space));
            if (sub != null) list.Children.Add(Ui.Sub(Loc.T(sub), new Thickness(0, -4, 0, 10)));
            var box = new StackPanel { Spacing = 2 };
            foreach (var (key, text) in items) box.Children.Add(BuildRow(key, Loc.T(text)));
            list.Children.Add(Ui.Row(box, new Thickness(10, 8)));
        }
        Section("Basic colours", "Each of them colours several areas at once.", Themes.BaseColors.Where(c => Themes.Get(theme, c.Key) != null), 0);
        bool first = true;
        foreach (var (title, items) in Themes.AreaColors)
        {
            Section(title, first ? "Single areas follow the basic colours until you give them a colour of their own." : null, items, 14);
            first = false;
        }
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        nameBox.Text = Themes.FindCustom(theme.Name) != null ? theme.Name : Themes.FreeName(string.Format(Loc.T("{0} (own)"), theme.Name));
        nameBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = Save(); } };
        nameBox.TextChanged += (_, _) => problem.IsVisible = false;
        var cancel = Ui.Dlg(Loc.T("Cancel"));
        cancel.Click += (_, _) => Close();
        var save = Ui.Dlg(Loc.T("Save"), true);
        save.Click += (_, _) => _ = Save();
        var foot = new StackPanel { Margin = new Thickness(20, 12, 20, 16) };
        foot.Children.Add(problem);
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 10 };
        var label = Ui.Text(Loc.T("Save as own theme:"), brush: "MutedBrush");
        label.VerticalAlignment = VerticalAlignment.Center;
        int col = 0;
        foreach (var c in new Control[] { label, nameBox, cancel, save }) { Grid.SetColumn(c, col++); line.Children.Add(c); }
        foot.Children.Add(line);
        var footBorder = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = foot }.Brush(Border.BorderBrushProperty, "LineBrush");
        Grid.SetRow(footBorder, 3);
        root.Children.Add(footBorder);
        SetBody(root);

        ShowColors();
        Themes.Changed += ShowHint;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Closing += async (_, e) =>
        {
            if (!Dirty || leave || e.CloseReason != WindowCloseReason.WindowClosing) return;
            e.Cancel = true;
            if (!await Dialog.Ask(this, Loc.T("Theme editor"), Loc.T("Discard your colour changes?"), Loc.T("Discard"), Loc.T("Keep editing"), yesIsDefault: false)) return;
            leave = true;
            Close();
        };
        Closed += (_, _) =>
        {
            closed = true;
            settle.Stop();
            Themes.Changed -= ShowHint;
            if (Themes.Draft == null) return; // nothing changed, or saved
            Themes.Draft = null;
            if (Live) main.SetTheme(S.Theme);
        };
    }

    Control BuildRow(string key, string title)
    {
        var row = new Row { Key = key, Title = title };
        rows[key] = row;
        row.Swatch = new Border { Width = 26, Height = 20, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1) }.Brush(Border.BorderBrushProperty, "FaintBrush");
        var pick = new Button { Classes = { "icon" }, Content = row.Swatch, Width = 36, Height = 30, Padding = new Thickness(0) };
        ToolTip.SetTip(pick, Loc.T("Choose another colour"));
        Avalonia.Automation.AutomationProperties.SetName(pick, title);
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        flyout.Opening += (_, _) => flyout.Content = Picker(row);
        pick.Flyout = flyout;
        row.Pick = pick;

        row.Light = new Slider { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -8) };
        ToolTip.SetTip(row.Light, Loc.T("Darker – lighter"));
        row.Light.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !showing)
                Change(row, new HslColor(1, row.Hue, row.Saturation, row.Light.Value / 100).ToRgb(), keepHue: true);
        };
        row.Number = new TextBox { Classes = { "field", "input" }, Width = 92, Height = 28, MaxLength = 7, FontSize = 12.5 };
        row.Number.TextChanged += (_, _) =>
        {
            var text = "#" + (row.Number.Text ?? "").Trim().TrimStart('#');
            if (!showing && Themes.IsHex(text)) Change(row, Themes.C(text), typed: true);
        };
        row.Number.LostFocus += (_, _) => row.Number.Text = WallpaperTheme.Hex(row.Color);
        row.Undo = Ui.Icon("\ue7a7", 12, Loc.T("Back to the original colour"));
        row.Undo.Click += (_, _) => Undo(row.Key);

        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,170,*,Auto,34"), ColumnSpacing = 8 };
        var name = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        int col = 0;
        foreach (var c in new Control[] { pick, name, row.Light, row.Number, row.Undo }) { Grid.SetColumn(c, col++); g.Children.Add(c); }
        return g;
    }

    /// <summary>A field for strength and brightness, and a strip with every hue.</summary>
    Control Picker(Row row)
    {
        var hsv = row.Color.ToHsv();
        double hue = hsv.S > 0 && hsv.V > 0 ? hsv.H : row.Hue, sat = hsv.S, val = hsv.V;
        var hueFill = new Border();
        Action<double, double> moveField = null, moveStrip = null;
        (var field, moveField) = Pad(236, 150, (x, y) => { sat = x; val = 1 - y; Pick(); },
            hueFill,
            new Border { Background = Fade(Colors.White, Color.FromArgb(0, 255, 255, 255), false) },
            new Border { Background = Fade(Color.FromArgb(0, 0, 0, 0), Colors.Black, true) });
        var rainbow = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative) };
        for (int i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(new HsvColor(1, i * 60 % 360, 1, 1).ToRgb(), i / 6.0));
        (var strip, moveStrip) = Pad(236, 18, (x, _) => { hue = Math.Min(359.9, x * 360); Pick(); }, new Border { Background = rainbow });
        void Mark()
        {
            hueFill.Background = new SolidColorBrush(new HsvColor(1, hue, 1, 1).ToRgb());
            moveField(sat, 1 - val);
            moveStrip(hue / 360, 0.5);
        }
        void Pick()
        {
            Mark();
            row.Hue = hue;
            Change(row, new HsvColor(1, hue, sat, val).ToRgb());
        }
        Mark();
        return new StackPanel { Spacing = 10, Children = { Ui.Text(row.Title, weight: FontWeight.SemiBold), field, strip } };
    }

    static LinearGradientBrush Fade(Color from, Color to, bool down) => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(down ? 0 : 1, down ? 1 : 0, RelativeUnit.Relative),
        GradientStops = { new GradientStop(from, 0), new GradientStop(to, 1) },
    };

    /// <summary>A surface to drag a small ring on; positions go from 0 to 1.</summary>
    static (Control, Action<double, double>) Pad(double width, double height, Action<double, double> dragged, params Control[] layers)
    {
        var ring = new Ellipse { Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 2, IsHitTestVisible = false };
        var shade = new Ellipse { Width = 16, Height = 16, Stroke = Brushes.Black, StrokeThickness = 1, IsHitTestVisible = false };
        var colours = new Panel();
        colours.Children.AddRange(layers);
        var pad = new Panel
        {
            Width = width, Height = height, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Cross),
            Children = { new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = colours }, new Canvas { Children = { shade, ring } } },
        };
        void Drag(PointerEventArgs e)
        {
            var at = e.GetPosition(pad);
            dragged(Math.Clamp(at.X / width, 0, 1), Math.Clamp(at.Y / height, 0, 1));
            e.Handled = true;
        }
        pad.PointerPressed += (_, e) => { if (e.GetCurrentPoint(pad).Properties.IsLeftButtonPressed) { e.Pointer.Capture(pad); Drag(e); } };
        pad.PointerMoved += (_, e) => { if (ReferenceEquals(e.Pointer.Captured, pad)) Drag(e); };
        pad.PointerReleased += (_, e) => e.Pointer.Capture(null);
        return (pad, (x, y) =>
        {
            Canvas.SetLeft(ring, x * width - 7); Canvas.SetTop(ring, y * height - 7);
            Canvas.SetLeft(shade, x * width - 8); Canvas.SetTop(shade, y * height - 8);
        });
    }

    // ---------- changing ----------
    void Change(Row row, Color color, bool keepHue = false, bool typed = false)
    {
        if (closed || color == row.Color) return;
        Show(row, color, keepHue, typed);
        Set(row.Key, WallpaperTheme.Hex(color));
    }

    internal void Set(string key, string hex)
    {
        draft = Themes.With(draft, key, hex);
        Push();
    }

    internal void Undo(string key)
    {
        draft = Themes.With(draft, key, Themes.Get(original, key));
        if (rows.Keys.All(k => Themes.Get(draft, k) == Themes.Get(original, k))) draft = original;
        Push();
    }

    /// <summary>Shows the draft, once per frame at most: a fast mouse moves the slider more often than that.</summary>
    void Push()
    {
        Themes.Draft = draft;
        if (queued) return;
        queued = true;
        Dispatcher.UIThread.Post(() =>
        {
            queued = false;
            if (closed) return;
            if (Live)
            {
                Themes.Apply(S.Theme, S.Translucent ? S.Transparency : 0);
                settle.Stop();
                settle.Start();
            }
            ShowColors();
        }, DispatcherPriority.Input);
    }

    void ShowColors()
    {
        var tokens = Themes.Tokens(draft);
        foreach (var row in rows.Values)
        {
            var hex = Themes.Get(draft, row.Key);
            var c = hex != null ? Themes.C(hex) : tokens[row.Key];
            c = Themes.WithA(c, 255);
            if (row.Swatch.Background == null || c != row.Color) Show(row, c, false, false);
            row.Undo.IsVisible = Themes.Get(original, row.Key) != hex;
        }
        preview.Child = new Viewbox { Stretch = Stretch.Uniform, Child = Preview(draft) };
        ShowHint();
    }

    void ShowHint() => hint.Text = Loc.T(Live
        ? "You are using this theme: every change shows in all of Orbit at once. The theme itself stays as it is, your version is saved as an own theme."
        : "You aren't using this theme at the moment, so changes only show in this preview. The theme itself stays as it is, your version is saved as an own theme.");

    void Show(Row row, Color color, bool keepHue, bool typed)
    {
        showing = true;
        row.Color = color;
        row.Swatch.Background = new SolidColorBrush(color);
        var hsl = color.ToHsl();
        if (!keepHue)
        {
            if (hsl.S > 0.001 && hsl.L is > 0.001 and < 0.999) row.Hue = hsl.H;
            row.Saturation = hsl.S;
            row.Light.Value = hsl.L * 100;
        }
        if (!typed) row.Number.Text = WallpaperTheme.Hex(color);
        showing = false;
    }

    // ---------- saving ----------
    /// <summary>What speaks against this name, or null.</summary>
    internal static string NameProblem(string name) =>
        name.Length == 0 ? Loc.T("Please enter a name.") :
        Themes.IsBuiltIn(name) ? Loc.T("This is the name of a built-in theme. Please choose another one.") : null;

    async Task Save()
    {
        var name = (nameBox.Text ?? "").Trim();
        if (NameProblem(name) is { } text) { problem.Text = text; problem.IsVisible = true; nameBox.Focus(); return; }
        if (Themes.FindCustom(name) is { } other && !string.Equals(other.Name, original.Name, StringComparison.OrdinalIgnoreCase)
            && !await Dialog.Ask(this, Loc.T("Theme editor"), string.Format(Loc.T("You already have a theme called “{0}”. Replace it?"), other.Name), Loc.T("Replace"), Loc.T("Cancel"), warning: true, yesIsDefault: false)) return;
        SaveAs(name);
    }

    internal void SaveAs(string name)
    {
        if (closed) return;
        bool live = Live;
        bool own = Themes.FindCustom(original.Name) != null;
        Themes.SaveCustom(draft with { Name = name, Description = own ? original.Description : original.Name });
        Themes.Draft = null;
        leave = true;
        main.SetTheme(live ? name : S.Theme); // also shows the new card in the settings
        Close();
    }

    internal void OpenPicker(string key) => rows[key].Pick.Flyout.ShowAt(rows[key].Pick); // (tests)
    internal void Discard() { leave = true; Close(); }

    /// <summary>A miniature of the app in this theme.</summary>
    public static Control Preview(ThemeDef t)
    {
        IBrush B(string hex) => new SolidColorBrush(Color.Parse(hex));
        string Area(string key, string basic) => Themes.Get(t, key) ?? basic;
        var mini = new Grid { Width = 150, Height = 84, ClipToBounds = true, ColumnDefinitions = new ColumnDefinitions("38,*") };
        var side = new StackPanel { Background = B(Area("SidebarBg", t.Mantle)) };
        side.Children.Add(new Border { Height = 6, Width = 22, CornerRadius = new CornerRadius(3), Background = B(Area("AccentBrush", t.Accent)), Margin = new Thickness(0, 10, 0, 6) });
        for (int i = 0; i < 4; i++)
            side.Children.Add(new Border { Height = 4, Width = 22, CornerRadius = new CornerRadius(2), Background = B(Area("LineBrush", t.Surface1)), Margin = new Thickness(0, 0, 0, 6) });
        mini.Children.Add(side);
        var body = new Canvas { Background = B(Area("ContentBg", t.Base)) };
        Grid.SetColumn(body, 1);
        var tab = new Border { Width = 34, Height = 2, Background = B(Area("AccentGradientBrush", t.Accent)) };
        Canvas.SetLeft(tab, 8); Canvas.SetTop(tab, 12);
        body.Children.Add(tab);
        for (int i = 0; i < 3; i++)
        {
            var tile = new Border
            {
                Width = 30, Height = 28, CornerRadius = new CornerRadius(5),
                Background = B(i == 1 ? Area("SelectedBg", t.Surface0) : Area("ContentBg", t.Base)),
                BorderBrush = i == 1 ? B(Area("SelBorderBrush", t.Lavender)) : B(t.Surface0),
                BorderThickness = new Thickness(1),
                Child = new Border { Width = 14, Height = 10, CornerRadius = new CornerRadius(2), Background = B("#F9E2AF"), Margin = new Thickness(0, 4, 0, 0), VerticalAlignment = VerticalAlignment.Top }
            };
            Canvas.SetLeft(tile, 8 + i * 36); Canvas.SetTop(tile, 26);
            body.Children.Add(tile);
        }
        var line = new Border { Width = 70, Height = 4, CornerRadius = new CornerRadius(2), Background = B(Area("MutedBrush", t.Subtext)), Opacity = 0.5 };
        Canvas.SetLeft(line, 8); Canvas.SetTop(line, 66);
        body.Children.Add(line);
        mini.Children.Add(body);
        return mini;
    }
}
