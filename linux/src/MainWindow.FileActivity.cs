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

    internal FileActivity BeginFileActivity(string localizedLabel, string details = null, bool changesFiles = true) => new(this, localizedLabel, details, changesFiles);

    void ShowFileOperations(object sender, RoutedEventArgs e)
    {
        if (fileOperationsWindow != null)
        {
            fileOperationsWindow.Activate();
            return;
        }
        var window = new OrbitWindow
        {
            Title = Loc.T("Activity"), Width = 560, Height = 520,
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
        TextBlock cardStatus;
        ProgressBar cardBar;
        bool closed;
        readonly string label;
        readonly string details;
        double? progress;
        string speed;
        string resultText;
        string errorDetails;
        string targetPath;
        bool isError;
        bool isCancelled;
        bool paused;
        bool cancelling;
        Action onCancel;
        Action<bool> onPause;
        DateTime finishedAt;

        static readonly IBrush ErrorBrush = new SolidColorBrush(Color.Parse("#F38BA8"));
        static readonly IBrush ErrorBorderBrush = new SolidColorBrush(Color.Parse("#77F38BA8"));
        static readonly IBrush WarnBrush = new SolidColorBrush(Color.Parse("#E5A000"));

        /// <summary>Running operations of all windows that quitting would stop midway.</summary>
        internal static readonly List<FileActivity> Working = new();
        internal string Label => label;

        internal FileActivity(MainWindow owner, string label, string details, bool changesFiles)
        {
            if (changesFiles) Working.Add(this);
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

        internal FileActivity SetTarget(string path)
        {
            if (!string.IsNullOrWhiteSpace(path)) OnUi(() => { targetPath = path; owner.RefreshFileOperations(); });
            return this;
        }

        internal FileActivity SetCancel(Action cancelAction)
        {
            onCancel = cancelAction;
            OnUi(owner.RefreshFileOperations);
            return this;
        }

        internal FileActivity SetPause(Action<bool> pauseAction)
        {
            onPause = pauseAction;
            OnUi(owner.RefreshFileOperations);
            return this;
        }

        internal void SetPausedState(bool value) => OnUi(() =>
        {
            if (closed || paused == value) return;
            paused = value;
            UpdateSidebarStatus();
            owner.RefreshFileOperations();
        });

        internal void RequestCancel()
        {
            if (closed || cancelling || onCancel == null) return;
            cancelling = true;
            paused = false;
            try { onPause?.Invoke(false); } catch { }
            try { onCancel(); } catch { }
            UpdateSidebarStatus();
            owner.RefreshFileOperations();
        }

        void TogglePause()
        {
            if (closed || cancelling || onPause == null) return;
            paused = !paused;
            try { onPause(paused); } catch { }
            UpdateSidebarStatus();
            owner.RefreshFileOperations();
        }

        void UpdateSidebarStatus()
        {
            if (closed) return;
            if (cancelling)
            {
                percent.IsVisible = true;
                percent.Text = Loc.T("Stopping…");
                bar.IsIndeterminate = true;
            }
            else if (paused)
            {
                percent.IsVisible = true;
                percent.Text = Loc.T("Paused");
                bar.IsIndeterminate = false;
            }
            else
            {
                bar.IsIndeterminate = !progress.HasValue;
                percent.IsVisible = progress.HasValue;
                if (progress is double p)
                    percent.Text = speed != null ? $"{p:N0} %  ·  {speed}" : $"{p:N0} %";
            }
        }

        internal Control BuildCard(bool running)
        {
            var body = new StackPanel { Spacing = 7 };
            var top = new DockPanel();

            var statusText = running ? RunningText() : $"{resultText}  ·  {finishedAt.ToString("t", CultureInfo.CurrentCulture)}";

            var status = new TextBlock
            {
                Text = statusText,
                FontSize = 12,
                FontWeight = running || isError ? FontWeight.SemiBold : FontWeight.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            cardStatus = running ? status : null;
            if (isError) status.Foreground = ErrorBrush;
            else if (isCancelled || (running && paused)) status.Foreground = WarnBrush;
            else status.Brush(TextBlock.ForegroundProperty, running ? "AccentBrush" : "MutedBrush");
            DockPanel.SetDock(status, Dock.Right);
            top.Children.Add(status);

            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            if (isError)
                titleRow.Children.Add(new TextBlock { Text = "\ue7ba", FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 13.5, Foreground = ErrorBrush, VerticalAlignment = VerticalAlignment.Center });
            else if (isCancelled)
                titleRow.Children.Add(new TextBlock { Text = "\ue711", FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 12, Foreground = WarnBrush, VerticalAlignment = VerticalAlignment.Center });
            else
                titleRow.Children.Add(Ui.Glyph(running ? (paused ? "\ue769" : "\ue72c") : "\ue73e", 13.5, running ? (paused ? "MutedBrush" : "AccentBrush") : "MutedBrush"));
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
                cardBar = new ProgressBar
                {
                    Height = 4,
                    CornerRadius = new CornerRadius(2),
                    IsIndeterminate = !progress.HasValue && !paused,
                    Value = Math.Clamp(progress ?? 0, 0, 100),
                }.Brush(ProgressBar.BackgroundProperty, "TrackBrush");
                if (paused || cancelling) cardBar.Foreground = WarnBrush;
                else cardBar.Brush(ProgressBar.ForegroundProperty, "AccentGradientBrush");
                body.Children.Add(cardBar);
            }

            if (!string.IsNullOrWhiteSpace(details))
                body.Children.Add(Ui.Sub(details));

            if (isError && !string.IsNullOrWhiteSpace(errorDetails))
            {
                var firstLine = errorDetails.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0];
                body.Children.Add(new TextBlock
                {
                    Text = firstLine,
                    FontSize = 12,
                    Foreground = ErrorBrush,
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) };
            if (running && onPause != null)
            {
                var pauseBtn = Ui.Dlg(paused ? Loc.T("Resume") : Loc.T("Pause"));
                pauseBtn.MinWidth = 0;
                pauseBtn.Padding = new Thickness(12, 4);
                pauseBtn.IsEnabled = !cancelling;
                pauseBtn.Click += (_, _) => TogglePause();
                actions.Children.Add(pauseBtn);
            }
            if (running && onCancel != null)
            {
                var cancelBtn = Ui.Dlg(cancelling ? Loc.T("Stopping…") : Loc.T("Cancel"));
                cancelBtn.MinWidth = 0;
                cancelBtn.Padding = new Thickness(12, 4);
                cancelBtn.IsEnabled = !cancelling;
                cancelBtn.Click += (_, _) => RequestCancel();
                actions.Children.Add(cancelBtn);
            }
            if (!running && isError && !string.IsNullOrWhiteSpace(errorDetails) && errorDetails.Contains('\n'))
            {
                var detBtn = Ui.Dlg(Loc.T("Details"));
                detBtn.MinWidth = 0;
                detBtn.Padding = new Thickness(12, 4);
                detBtn.Click += (_, _) => Dialog.Info((Window)owner.fileOperationsWindow ?? owner, label, errorDetails, warning: true);
                actions.Children.Add(detBtn);
            }
            if (!running && !string.IsNullOrWhiteSpace(targetPath))
            {
                var openBtn = Ui.Dlg(Loc.T("Open target folder"));
                openBtn.MinWidth = 0;
                openBtn.Padding = new Thickness(12, 4);
                openBtn.Click += (_, _) =>
                {
                    if (MainWindow.LocationExists(targetPath)) owner.Navigate(targetPath);
                    else if (System.IO.File.Exists(targetPath)) owner.ShowInOrbit(targetPath);
                    else owner.Toast(Loc.T("Folder not found"));
                };
                actions.Children.Add(openBtn);
            }
            if (actions.Children.Count > 0) body.Children.Add(actions);

            var card = Ui.Row(body, new Thickness(14, 10), new Thickness(0));
            if (isError && card is Border b) b.BorderBrush = ErrorBorderBrush;
            return card;
        }

        internal void Report(double? value, string speed = null) => OnUi(() =>
        {
            if (closed) return;
            progress = value;
            this.speed = paused ? null : speed;
            bar.IsIndeterminate = !value.HasValue && !paused;
            if (value is double p) bar.Value = Math.Clamp(p, 0, 100);
            UpdateSidebarStatus();
            // only the numbers: rebuilding the cards several times a second would swap their buttons under the mouse
            if (cardStatus != null) cardStatus.Text = RunningText();
            if (cardBar != null) { cardBar.IsIndeterminate = !value.HasValue && !paused; cardBar.Value = Math.Clamp(value ?? 0, 0, 100); }
        });

        string RunningText() => cancelling ? Loc.T("Stopping…")
            : paused ? (progress.HasValue ? $"{Loc.T("Paused")}  ·  {progress.Value:N0} %" : Loc.T("Paused"))
            : progress.HasValue ? $"{progress.Value:N0} %{(speed != null ? "  ·  " + speed : "")}" : Loc.T("In progress");

        public void Dispose() => Finish(null);

        internal void Finish(string result, string errorDetails = null, bool isError = false, bool cancelled = false) => OnUi(() =>
        {
            if (closed) return;
            closed = true;
            owner.runningFileActivities.Remove(this);
            Working.Remove(this);
            if (result != null)
            {
                resultText = result;
                this.errorDetails = errorDetails;
                this.isError = isError;
                isCancelled = cancelled;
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
