using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Orbit;

public partial class MainWindow
{
    readonly List<FileActivity> runningFileActivities = new();
    readonly List<FileActivity> recentFileActivities = new();
    OrbitWindow fileOperationsWindow;
    StackPanel fileOperationsRows;
    Button fileOperationsClearBtn;

    internal FileActivity BeginFileActivity(string localizedLabel, string details = null) => new(this, localizedLabel, details);

    void ShowFileOperations(object sender, RoutedEventArgs e)
    {
        if (fileOperationsWindow != null)
        {
            fileOperationsWindow.Activate();
            return;
        }
        var window = new OrbitWindow
        {
            Title = Loc.T("Activity"), Width = 540, Height = 440,
            MinWidth = 420, MinHeight = 300, CanResize = true,
        };
        var root = new DockPanel();
        var titleBar = Ui.TitleBar(window, "\ue8ab", Loc.T("Activity"), out _, out _, window.Close);
        DockPanel.SetDock(titleBar, Dock.Top);
        root.Children.Add(titleBar);
        var topLine = Ui.Line();
        DockPanel.SetDock(topLine, Dock.Top);
        root.Children.Add(topLine);

        var footer = new DockPanel { Margin = new Thickness(16, 10, 16, 12) };
        fileOperationsClearBtn = Ui.Dlg(Loc.T("Clear"));
        fileOperationsClearBtn.Click += (_, _) =>
        {
            recentFileActivities.Clear();
            UpdateFileActivityBadge();
            RefreshFileOperations();
        };
        DockPanel.SetDock(fileOperationsClearBtn, Dock.Left);
        footer.Children.Add(fileOperationsClearBtn);

        var closeBtn = Ui.Dlg(Loc.T("Close"));
        closeBtn.HorizontalAlignment = HorizontalAlignment.Right;
        closeBtn.Click += (_, _) => window.Close();
        DockPanel.SetDock(closeBtn, Dock.Right);
        footer.Children.Add(closeBtn);
        footer.Children.Add(new Panel());
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var bottomLine = Ui.Line();
        DockPanel.SetDock(bottomLine, Dock.Bottom);
        root.Children.Add(bottomLine);

        fileOperationsRows = new StackPanel { Spacing = 8, Margin = new Thickness(16, 14, 16, 16) };
        root.Children.Add(new ScrollViewer { Content = fileOperationsRows });

        window.SetBody(root);
        window.KeyDown += (_, ke) => { if (ke.Key == Key.Escape) { window.Close(); ke.Handled = true; } };
        fileOperationsWindow = window;
        window.Closed += (_, _) =>
        {
            fileOperationsRows?.Children.Clear();
            fileOperationsWindow = null;
            fileOperationsRows = null;
            fileOperationsClearBtn = null;
        };
        RefreshFileOperations();
        window.Show(this);
    }

    void UpdateFileActivityBadge()
    {
        if (FileActivityBadge == null) return;
        int total = runningFileActivities.Count + recentFileActivities.Count;
        FileActivityBadge.Text = total.ToString("N0", CultureInfo.CurrentCulture);
        FileActivityBadge.IsVisible = total > 0;
    }

    void RefreshFileOperations()
    {
        UpdateFileActivityBadge();
        if (fileOperationsRows == null) return;
        fileOperationsRows.Children.Clear();
        if (fileOperationsClearBtn != null)
            fileOperationsClearBtn.IsVisible = recentFileActivities.Count > 0;

        if (runningFileActivities.Count == 0 && recentFileActivities.Count == 0)
        {
            var empty = new StackPanel
            {
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(24, 72, 24, 48),
                Children =
                {
                    Ui.Glyph("\ue8ab", 34, "MutedBrush", new Thickness(0, 0, 0, 4)).Also(g => { g.HorizontalAlignment = HorizontalAlignment.Center; g.Opacity = 0.65; }),
                    Ui.Text(Loc.T("No recent activity"), 15, FontWeight.SemiBold).Also(t => t.HorizontalAlignment = HorizontalAlignment.Center),
                    Ui.Sub(Loc.T("Copies, moves, downloads and other background tasks show up here.")).Also(t => { t.TextAlignment = TextAlignment.Center; t.MaxWidth = 340; }),
                }
            };
            fileOperationsRows.Children.Add(empty);
            return;
        }

        if (runningFileActivities.Count > 0)
        {
            fileOperationsRows.Children.Add(Ui.H2(Loc.T("Running"), 0));
            foreach (var activity in runningFileActivities)
                fileOperationsRows.Children.Add(activity.BuildCard(running: true));
        }

        if (recentFileActivities.Count > 0)
        {
            fileOperationsRows.Children.Add(Ui.H2(Loc.T("Completed"), runningFileActivities.Count > 0 ? 14 : 0));
            foreach (var activity in recentFileActivities)
                fileOperationsRows.Children.Add(activity.BuildCard(running: false));
        }
    }

    internal sealed class FileActivity : IDisposable
    {
        readonly MainWindow owner;
        readonly StackPanel row;
        readonly TextBlock percent;
        readonly ProgressBar bar;
        bool closed;
        readonly string label;
        readonly string details;
        double? progress;
        string speed;
        string resultText;
        DateTime finishedAt;

        internal FileActivity(MainWindow owner, string label, string details)
        {
            this.owner = owner;
            this.label = label;
            this.details = details;
            owner.runningFileActivities.Add(this);
            owner.RefreshFileOperations();
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            header.Children.Add(new TextBlock { Text = label, FontSize = 12, TextWrapping = TextWrapping.Wrap }.Brush(TextBlock.ForegroundProperty, "TextBrush"));
            percent = new TextBlock { FontSize = 11.5, Margin = new Thickness(6, 0, 0, 0), IsVisible = false }.Brush(TextBlock.ForegroundProperty, "AccentBrush");
            Grid.SetColumn(percent, 1);
            header.Children.Add(percent);
            bar = new ProgressBar { Height = 4, CornerRadius = new CornerRadius(2), IsIndeterminate = true }
                .Brush(ProgressBar.ForegroundProperty, "AccentGradientBrush")
                .Brush(ProgressBar.BackgroundProperty, "TrackBrush");
            row = new StackPanel { Spacing = 5, Children = { header, bar } };
            owner.FileActivityRows.Children.Add(row);
            owner.FileActivityPanel.IsVisible = true;
        }

        internal Control BuildCard(bool running)
        {
            var body = new StackPanel { Spacing = 6 };
            var top = new DockPanel();

            var statusText = running
                ? (progress.HasValue ? $"{progress.Value:N0} %{(speed != null ? "  ·  " + speed : "")}" : Loc.T("In progress"))
                : $"{resultText}  ·  {finishedAt.ToString("t", CultureInfo.CurrentCulture)}";
            var status = new TextBlock
            {
                Text = statusText,
                FontSize = 12,
                FontWeight = running ? FontWeight.SemiBold : FontWeight.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            }.Brush(TextBlock.ForegroundProperty, running ? "AccentBrush" : "MutedBrush");
            DockPanel.SetDock(status, Dock.Right);
            top.Children.Add(status);

            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(Ui.Glyph(running ? "\ue72c" : "\ue73e", 13.5, running ? "AccentBrush" : "MutedBrush"));
            titleRow.Children.Add(new TextBlock
            {
                Text = label,
                FontWeight = FontWeight.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            }.Brush(TextBlock.ForegroundProperty, "TextBrush"));
            top.Children.Add(titleRow);
            body.Children.Add(top);

            if (running)
            {
                var cardBar = new ProgressBar
                {
                    Height = 4,
                    CornerRadius = new CornerRadius(2),
                    IsIndeterminate = !progress.HasValue,
                    Value = Math.Clamp(progress ?? 0, 0, 100),
                }
                .Brush(ProgressBar.ForegroundProperty, "AccentGradientBrush")
                .Brush(ProgressBar.BackgroundProperty, "TrackBrush");
                body.Children.Add(cardBar);
            }

            if (!string.IsNullOrWhiteSpace(details))
                body.Children.Add(Ui.Sub(details));

            return Ui.Row(body, new Thickness(14, 10), new Thickness(0));
        }

        internal void Report(double? value, string speed = null) => OnUi(() =>
        {
            if (closed) return;
            progress = value;
            this.speed = speed;
            bar.IsIndeterminate = !value.HasValue;
            percent.IsVisible = value.HasValue;
            if (value is double p)
            {
                bar.Value = Math.Clamp(p, 0, 100);
                percent.Text = speed != null ? $"{p:N0} %  ·  {speed}" : $"{p:N0} %";
            }
            owner.RefreshFileOperations();
        });

        public void Dispose() => Finish(null);

        internal void Finish(string result) => OnUi(() =>
        {
            if (closed) return;
            closed = true;
            owner.runningFileActivities.Remove(this);
            if (result != null)
            {
                resultText = result;
                finishedAt = DateTime.Now;
                owner.recentFileActivities.Insert(0, this);
                if (owner.recentFileActivities.Count > 20)
                    owner.recentFileActivities.RemoveAt(20);
            }
            owner.RefreshFileOperations();
            owner.FileActivityRows.Children.Remove(row);
            owner.FileActivityPanel.IsVisible = owner.FileActivityRows.Children.Count > 0;
        });

        static void OnUi(Action update)
        {
            if (Dispatcher.UIThread.CheckAccess()) update();
            else Dispatcher.UIThread.Post(update);
        }
    }
}

static class FileActivityUiExt
{
    public static T Also<T>(this T value, Action<T> configure) { configure(value); return value; }
}
