using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Orbit;

public partial class MainWindow
{
    DispatcherTimer audioTimer;
    string audioCoverPath;

    static string AudioTimeText(double sec)
    {
        if (double.IsNaN(sec) || double.IsInfinity(sec) || sec < 0) sec = 0;
        var t = TimeSpan.FromSeconds((int)sec);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    void WireAudioPlayer()
    {
        AudioPlayPause.Click += (_, _) => AudioPlayer.TogglePause();
        AudioNext.Click += (_, _) => AudioPlayer.Next();
        AudioSeek.ValueChanged += v => AudioPlayer.SeekFraction(v);
        audioTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        audioTimer.Tick += (_, _) => UpdateAudioBar();
    }

    /// <summary>The little play button that appears over an MP3/FLAC tile: plays it, with the folder's audio files as the playlist.</summary>
    void TilePlay_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as Control)?.Tag is not FileItem fi) return;
        var files = items.Where(i => !i.IsDir && IconService.CoverExts.Contains(i.Ext)).Select(i => i.FullPath).ToList();
        int idx = files.IndexOf(fi.FullPath);
        if (idx < 0) return;
        if (!AudioPlayer.Play(files, idx))
        {
            Toast(AudioPlayer.Available ? Loc.T("Couldn't start playback") : Loc.T("Install mpv to play audio here"));
            return;
        }
        AudioBar.IsVisible = true;
        audioTimer.Start();
        UpdateAudioBar();
    }

    void UpdateAudioBar()
    {
        var s = AudioPlayer.Snapshot();
        if (!s.Active)
        {
            AudioBar.IsVisible = false;
            audioCoverPath = null;
            AudioCover.Source = null;
            audioTimer.Stop();
            return;
        }
        AudioBar.IsVisible = true;
        if (!ReferenceEquals(audioCoverPath, s.Path) && audioCoverPath != s.Path)
        {
            audioCoverPath = s.Path;
            AudioTitle.Text = Path.GetFileNameWithoutExtension(s.Path);
            AudioCover.Source = null;
            var wanted = s.Path;
            Task.Run(() =>
            {
                var img = IconService.ThumbFor(wanted, 96);
                if (img == null) return;
                Dispatcher.UIThread.Post(() => { if (audioCoverPath == wanted) AudioCover.Source = img; }, DispatcherPriority.Background);
            });
        }
        AudioPlayPause.Content = s.Paused ? "\ue768" : "\ue769";
        AudioTime.Text = AudioTimeText(s.Position) + " / " + AudioTimeText(s.Duration);
        if (s.Duration > 0) AudioSeek.Value = Math.Clamp(s.Position / s.Duration, 0, 1);
    }
}
