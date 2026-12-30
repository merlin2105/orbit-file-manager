using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Orbit;

public partial class MainWindow
{
    internal FileActivity BeginFileActivity(string localizedLabel) => new(this, localizedLabel);

    internal sealed class FileActivity : IDisposable
    {
        readonly MainWindow owner;
        readonly StackPanel row;
        readonly TextBlock percent;
        readonly ProgressBar bar;
        bool closed;

        internal FileActivity(MainWindow owner, string label)
        {
            this.owner = owner;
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

        internal void Report(double? value) => OnUi(() =>
        {
            if (closed) return;
            bar.IsIndeterminate = !value.HasValue;
            percent.IsVisible = value.HasValue;
            if (value is double progress)
            {
                bar.Value = Math.Clamp(progress, 0, 100);
                percent.Text = $"{bar.Value:N0} %";
            }
        });

        public void Dispose() => OnUi(() =>
        {
            if (closed) return;
            closed = true;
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
