using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Orbit;

/// <summary>Themed message boxes (Avalonia has none): a title, a message and a row of buttons.</summary>
public static class Dialog
{
    /// <summary>Shows the dialog and returns the index of the pressed button (-1 when closed), and the check box state.</summary>
    public static async Task<(int Choice, bool Checked)> Show(Window owner, string title, string message, string[] buttons,
        int primary = 0, bool warning = false, string checkText = null, int cancel = -1, int danger = -1)
    {
        int result = -1;
        var w = new OrbitWindow { Width = 470, SizeToContent = SizeToContent.Height, CanResize = false, Title = title, ShowInTaskbar = owner == null };
        var stack = new StackPanel { Margin = new Thickness(22, 0, 22, 20) };
        var head = new DockPanel { Height = 44 };
        var glyph = new TextBlock { Text = warning ? "" : "", Classes = { "icon" }, FontSize = 15, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        glyph.Bind(TextBlock.ForegroundProperty, glyph.GetResourceObservable("AccentBrush"));
        DockPanel.SetDock(glyph, Dock.Left);
        head.Children.Add(glyph);
        head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        w.DragArea(head);
        stack.Children.Add(head);
        var msg = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), LineHeight = 20 };
        stack.Children.Add(msg);
        CheckBox check = null;
        if (checkText != null)
        {
            check = new CheckBox { Content = checkText, Classes = { "check" }, Margin = new Thickness(0, 14, 0, 0) };
            stack.Children.Add(check);
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0), Spacing = 10 };
        for (int i = 0; i < buttons.Length; i++)
        {
            int idx = i;
            var b = new Button { Content = buttons[i], Classes = { "dlg" } };
            if (i == primary) b.Classes.Add("primary");
            if (i == danger) b.Foreground = new SolidColorBrush(Color.Parse("#E5484D"));
            b.Click += (_, _) => { result = idx; w.Close(); };
            row.Children.Add(b);
            if (i == primary) w.Opened += (_, _) => b.Focus();
        }
        stack.Children.Add(row);
        w.SetBody(stack);
        w.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { result = cancel; w.Close(); e.Handled = true; }
            else if (e.Key == Key.Enter) { result = primary; w.Close(); e.Handled = true; }
        };
        if (owner != null && owner.IsVisible) await w.ShowDialog(owner);
        else
        {
            var tcs = new TaskCompletionSource();
            w.Closed += (_, _) => tcs.TrySetResult();
            w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            w.Show();
            await tcs.Task;
        }
        return (result, check?.IsChecked == true);
    }

    public static async Task<bool> Ask(Window owner, string title, string message, string yes = "Yes", string no = "No", bool warning = false, bool yesIsDefault = true)
    {
        var (c, _) = await Show(owner, title, message, new[] { no, yes }, primary: yesIsDefault ? 1 : 0, warning: warning, cancel: 0);
        return c == 1;
    }

    public static Task Info(Window owner, string title, string message, bool warning = false) =>
        Show(owner, title, message, new[] { Loc.T("OK") }, 0, warning, cancel: 0);

    /// <summary>From a worker thread: shows the dialog on the UI thread and waits for the answer.</summary>
    public static T OnUi<T>(Func<Task<T>> f) => Dispatcher.UIThread.InvokeAsync(f).GetAwaiter().GetResult();

    /// <summary>A one-line text prompt (e.g. a password). Returns null when cancelled.</summary>
    public static async Task<string> Prompt(Window owner, string title, string message, string label, bool password, string initial = "")
    {
        string result = null;
        var w = new OrbitWindow { Width = 440, SizeToContent = SizeToContent.Height, CanResize = false, Title = title };
        var stack = new StackPanel { Margin = new Thickness(22, 0, 22, 20) };
        var head = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 15, Height = 44, Padding = new Thickness(0, 13, 0, 0) };
        w.DragArea(head);
        stack.Children.Add(head);
        if (!string.IsNullOrEmpty(message)) stack.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) });
        var lab = new TextBlock { Text = label, FontSize = 12, Margin = new Thickness(0, 10, 0, 4) };
        lab.Bind(TextBlock.ForegroundProperty, lab.GetResourceObservable("MutedBrush"));
        stack.Children.Add(lab);
        var box = new TextBox { Classes = { "field", "input" }, Text = initial };
        if (password) box.PasswordChar = '•';
        stack.Children.Add(box);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0), Spacing = 10 };
        var cancel = new Button { Content = Loc.T("Cancel"), Classes = { "dlg" } };
        cancel.Click += (_, _) => w.Close();
        var ok = new Button { Content = Loc.T("OK"), Classes = { "dlg", "primary" } };
        ok.Click += (_, _) => { result = box.Text ?? ""; w.Close(); };
        row.Children.Add(cancel);
        row.Children.Add(ok);
        stack.Children.Add(row);
        w.SetBody(stack);
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { result = box.Text ?? ""; w.Close(); e.Handled = true; }
            else if (e.Key == Key.Escape) { w.Close(); e.Handled = true; }
        };
        w.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await w.ShowDialog(owner);
        return result;
    }
}

/// <summary>
/// Base for Orbit's own windows: no system title bar (Orbit draws its own, like on Windows), a 1 px theme border,
/// the theme's background (translucent when glass is on) and dragging by the title area.
/// </summary>
public class OrbitWindow : Window
{
    readonly Border frame;

    public OrbitWindow()
    {
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Icon = MainWindow.AppIcon;
        frame = new Border { BorderThickness = new Thickness(1) };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("LineBrush"));
        Content = frame;
        background = this.Bind(BackgroundProperty, this.GetResourceObservable("ContentBg"));
        ApplyGlass();
        Themes.Changed += ApplyGlass;
        Closed += (_, _) => Themes.Changed -= ApplyGlass;
    }

    Border floatBack;
    readonly IDisposable background;

    /// <summary>Shows this window as a floating card: rounded corners, a soft shadow drawn in a transparent margin,
    /// and grips on every edge and corner to resize it. The sizes are those of the card itself.</summary>
    protected void Float(double width, double height, double minWidth, double minHeight)
    {
        var margin = new Thickness(32, 20, 32, 44); // as far as the shadow reaches
        double padX = margin.Left + margin.Right, padY = margin.Top + margin.Bottom;
        CanResize = true;
        MinWidth = minWidth + padX;
        MinHeight = minHeight + padY;
        Width = Math.Max(width + padX, MinWidth);
        Height = Math.Max(height + padY, MinHeight);
        KeepHeight(this);

        floatBack = new Border { BoxShadow = BoxShadows.Parse("0 12 32 0 #80000000, 0 3 8 0 #59000000") };
        frame.ClipToBounds = true;
        var shine = new Border // light falling on the upper edge
        {
            IsHitTestVisible = false, BorderThickness = new Thickness(1),
            BorderBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#40FFFFFF"), 0), new GradientStop(Color.Parse("#00FFFFFF"), 0.35) },
            },
        };
        var grips = new Panel();
        void Grip(WindowEdge edge, StandardCursorType cursor, HorizontalAlignment h, VerticalAlignment v, double w, double ht)
        {
            var g = new Border { Background = Brushes.Transparent, Cursor = new Cursor(cursor), HorizontalAlignment = h, VerticalAlignment = v, Width = w, Height = ht };
            g.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                BeginResizeDrag(edge, e);
                e.Handled = true;
            };
            grips.Children.Add(g);
        }
        const double thin = 8, corner = 18, all = double.NaN;
        Grip(WindowEdge.North, StandardCursorType.TopSide, HorizontalAlignment.Stretch, VerticalAlignment.Top, all, thin);
        Grip(WindowEdge.South, StandardCursorType.BottomSide, HorizontalAlignment.Stretch, VerticalAlignment.Bottom, all, thin);
        Grip(WindowEdge.West, StandardCursorType.LeftSide, HorizontalAlignment.Left, VerticalAlignment.Stretch, thin, all);
        Grip(WindowEdge.East, StandardCursorType.RightSide, HorizontalAlignment.Right, VerticalAlignment.Stretch, thin, all);
        Grip(WindowEdge.NorthWest, StandardCursorType.TopLeftCorner, HorizontalAlignment.Left, VerticalAlignment.Top, corner, corner);
        Grip(WindowEdge.NorthEast, StandardCursorType.TopRightCorner, HorizontalAlignment.Right, VerticalAlignment.Top, corner, corner);
        Grip(WindowEdge.SouthWest, StandardCursorType.BottomLeftCorner, HorizontalAlignment.Left, VerticalAlignment.Bottom, corner, corner);
        Grip(WindowEdge.SouthEast, StandardCursorType.BottomRightCorner, HorizontalAlignment.Right, VerticalAlignment.Bottom, corner, corner);

        void Shape()
        {
            bool max = WindowState is WindowState.Maximized or WindowState.FullScreen;
            var m = max ? default : margin;
            floatBack.Margin = frame.Margin = shine.Margin = m;
            floatBack.CornerRadius = frame.CornerRadius = shine.CornerRadius = new CornerRadius(max ? 0 : 14);
            grips.Margin = max ? default : new Thickness(m.Left - 5, m.Top - 5, m.Right - 5, m.Bottom - 5);
            grips.IsVisible = shine.IsVisible = !max;
        }
        Shape();
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) Shape(); };
        Content = null;
        Content = new Panel { Children = { floatBack, frame, shine, grips } };
        background.Dispose(); // otherwise a theme change would paint the margin again
        Background = Brushes.Transparent;
        ApplyGlass();
    }

    /// <summary>KWin first plans a title bar and, when it takes it away again, adds its height to the window. Undoes that once
    /// right after opening; otherwise a window that remembers its size would be taller each time. Call it with Height set.</summary>
    public static void KeepHeight(Window w)
    {
        double wanted = w.Height;
        var opened = DateTime.MaxValue;
        bool settled = false;
        w.Opened += (_, _) => opened = DateTime.UtcNow;
        w.Resized += (_, e) =>
        {
            if (settled || !w.IsVisible || Math.Abs(e.ClientSize.Height - wanted) < 2) return; // (fractional scaling rounds)
            settled = true;
            if (w.WindowState == WindowState.Normal && Math.Abs(e.ClientSize.Width - w.Width) < 2 && e.ClientSize.Height - wanted is > 0 and < 60
                && (opened == DateTime.MaxValue || DateTime.UtcNow - opened < TimeSpan.FromSeconds(2)))
                Dispatcher.UIThread.Post(() => w.Height = wanted);
        };
    }

    /// <summary>The size of the card without its shadow margin (see <see cref="Float"/>).</summary>
    protected Size CardSize => frame.Bounds.Size;

    void ApplyGlass()
    {
        if (floatBack != null)
        {
            // no blur here: the compositor would blur the whole rectangle, shadow included. The card itself stays opaque.
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
            if (this.FindResource("ContentBg") is ISolidColorBrush b) floatBack.Background = new SolidColorBrush(Color.FromRgb(b.Color.R, b.Color.G, b.Color.B));
            return;
        }
        TransparencyLevelHint = AppSettings.Current.Translucent
            ? new[] { WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent, WindowTransparencyLevel.None }
            : new[] { WindowTransparencyLevel.None };
    }

    public void SetBody(Control body) => frame.Child = body;

    /// <summary>Lets the user move the window by dragging this element (and double-click it to maximize, when resizable).</summary>
    public void DragArea(Control c)
    {
        switch (c)
        {
            case Panel p when p.Background == null: p.Background = Brushes.Transparent; break;
            case Border b when b.Background == null: b.Background = Brushes.Transparent; break;
            case TextBlock t when t.Background == null: t.Background = Brushes.Transparent; break;
        }
        c.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if (e.Source is Visual v && v.FindAncestorOfType<Button>(true) != null) return;
            if (e.ClickCount == 2 && CanResize) { WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; return; }
            BeginMoveDrag(e);
        };
    }
}
