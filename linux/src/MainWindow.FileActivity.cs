using System;
using System.Collections.Generic;
using Avalonia.Interactivity;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Orbit;

public partial class MainWindow
{
    readonly List<FileActivity> runningFileActivities = new();
    readonly List<FileActivity> recentFileActivities = new();
    Window fileOperationsWindow;
    StackPanel fileOperationsRows;

    internal FileActivity BeginFileActivity(string localizedLabel, string details = null) => new(this, localizedLabel, details);

    void ShowFileOperations(object sender, RoutedEventArgs e)
    {
        if (fileOperationsWindow != null)
        {
            fileOperationsWindow.Activate();
            return;
        }
        fileOperationsRows = new StackPanel { Spacing = 12, Margin = new Thickness(16) };
        var window = new Window
        {
            Title = Loc.T("File operations"), Width = 520, Height = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = fileOperationsRows }
        };
        fileOperationsWindow = window;
        window.Closed += (_, _) =>
        {
            fileOperationsRows.Children.Clear();
            fileOperationsWindow = null;
            fileOperationsRows = null;
        };
        RefreshFileOperations();
        window.Show(this);
    }

    void RefreshFileOperations()
    {
        if (fileOperationsRows == null) return;
        fileOperationsRows.Children.Clear();
        if (runningFileActivities.Count + recentFileActivities.Count == 0)
            fileOperationsRows.Children.Add(new TextBlock { Text = Loc.T("No file operations yet") });
        foreach (var activity in runningFileActivities)
            fileOperationsRows.Children.Add(activity.Summary);
        foreach (var activity in recentFileActivities)
            fileOperationsRows.Children.Add(activity.Summary);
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
        internal TextBlock Summary { get; } = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };

        internal FileActivity(MainWindow owner, string label, string details)
        {
            this.owner = owner;
            this.label = label;
            this.details = details;
            UpdateSummary(Loc.T("In progress"));
            owner.runningFileActivities.Add(this);
            owner.RefreshFileOperations();
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            header.Children.Add(new TextBlock { Text = label, FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            percent = new TextBlock { FontSize = 12, Margin = new Thickness(6, 0, 0, 0), IsVisible = false };
            Grid.SetColumn(percent, 1);
            header.Children.Add(percent);
            bar = new ProgressBar { Height = 4, IsIndeterminate = true };
            row = new StackPanel { Spacing = 5, Children = { header, bar } };
            owner.FileActivityRows.Children.Add(row);
            owner.FileActivityPanel.IsVisible = true;
        }

        internal void Report(double? value, string speed = null) => OnUi(() =>
        {
            if (closed) return;
            bar.IsIndeterminate = !value.HasValue;
            percent.IsVisible = value.HasValue;
            var progressText = value.HasValue ? $"{value.Value:N0} %" : "";
            if (speed != null) progressText = $"{progressText}  ·  {speed}";
            UpdateSummary(value.HasValue ? $"{Loc.T("In progress")} · {progressText}" : Loc.T("In progress"));
            if (value is double progress)
            {
                bar.Value = Math.Clamp(progress, 0, 100);
                percent.Text = progressText;
            }
        });

        void UpdateSummary(string status)
        {
            Summary.Text = $"{label}  ·  {status}" + (details == null ? "" : $"\n{details}");
        }

        public void Dispose() => Finish(null);

        internal void Finish(string result) => OnUi(() =>
        {
            if (closed) return;
            closed = true;
            owner.runningFileActivities.Remove(this);
            if (result != null)
            {
                UpdateSummary(result);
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
