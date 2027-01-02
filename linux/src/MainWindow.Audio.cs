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
    FileItem playingItem;
    static MainWindow audioOwner; // the window playback was started from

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
        AudioPrev.Click += (_, _) => AudioPlayer.Previous();
        AudioSeek.ValueChanged += v => AudioPlayer.SeekFraction(v);
        audioTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        audioTimer.Tick += (_, _) => UpdateAudioBar();
        BottomBar.SizeChanged += (_, _) => FitAudioBar();
    }

    /// <summary>Marks the track that is playing: its tile shows the moving wave badge instead of the play button.</summary>
    void SetPlayingItem(FileItem item)
    {
        if (ReferenceEquals(playingItem, item)) return;
        if (playingItem != null) playingItem.IsPlaying = false;
        playingItem = item;
        if (playingItem != null) playingItem.IsPlaying = true;
    }

    /// <summary>Keeps the player next to the left pill; only the seek slider gets shorter on narrow windows.</summary>
    void FitAudioBar()
    {
        if (AudioBar == null || BottomBar == null) return;
        double avail = BottomBar.Bounds.Width - LeftPill.Bounds.Width - RightPill.Bounds.Width - 16;
        if (avail <= 0) return;
        double fixedPart = AudioCoverBox.Bounds.Width + AudioPrev.Bounds.Width + AudioPlayPause.Bounds.Width + AudioNext.Bounds.Width
                           + AudioTime.Bounds.Width + 16;
        if (fixedPart < 40) fixedPart = 190; // not laid out yet
        double want = Math.Clamp(avail - fixedPart, 30, 170);
        if (Math.Abs(AudioSeek.Width - want) > 0.5) AudioSeek.Width = want;
        AudioBar.MaxWidth = Math.Max(60, avail);
    }

    /// <summary>The little play button that appears over an MP3/FLAC tile: plays it, with the folder's audio files as the playlist.</summary>
    void TilePlay_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as Control)?.Tag is not FileItem fi) return;
        var files = view.Where(i => !i.IsDir && IconService.CoverExts.Contains(i.Ext)).Select(i => i.FullPath).ToList(); // in the order shown
        int idx = files.IndexOf(fi.FullPath);
        if (idx < 0) return;
        if (!AudioPlayer.Play(files, idx))
        {
            Toast(AudioPlayer.Available ? Loc.T("Couldn't start playback") : Loc.T("Install mpv to play audio here"));
            return;
        }
        audioOwner = this;
        AudioBar.IsVisible = true;
        audioTimer.Start();
        UpdateAudioBar();
        Dispatcher.UIThread.Post(FitAudioBar, DispatcherPriority.Loaded);
    }

    /// <summary>Music ends with the window it was started from, also when other windows stay open.</summary>
    void StopAudio()
    {
        audioTimer.Stop();
        if (ReferenceEquals(audioOwner, this)) { audioOwner = null; AudioPlayer.Stop(); }
    }

    void UpdateAudioBar()
    {
        var s = AudioPlayer.Snapshot();
        if (!s.Active)
        {
            AudioBar.IsVisible = false;
            audioCoverPath = null;
            AudioCover.Source = null;
            SetPlayingItem(null);
            audioTimer.Stop();
            return;
        }
        SetPlayingItem(items.FirstOrDefault(i => i.FullPath == s.Path));
        if (!AudioBar.IsVisible) { AudioBar.IsVisible = true; Dispatcher.UIThread.Post(FitAudioBar, DispatcherPriority.Loaded); }
        if (!ReferenceEquals(audioCoverPath, s.Path) && audioCoverPath != s.Path)
        {
            audioCoverPath = s.Path;
            // title on hover (the bar itself stays text-free)
            var tip = Path.GetFileName(s.Path);
            ToolTip.SetTip(AudioCoverBox, tip);
            ToolTip.SetTip(AudioTime, tip);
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
