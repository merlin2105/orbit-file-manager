using System;
using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Platform;

namespace Orbit;

/// <summary>
/// The title-bar icon (the same artwork as the app icon) and the short opening animation: the window fades and settles
/// into place while the moon travels once round the planet's ring — behind the planet on the far side, in front on the
/// near side — and comes to rest where it sits in the app icon. Skipped when the desktop's animations are turned off.
/// </summary>
public partial class MainWindow
{
    static bool? animationsOn;
    static bool AnimationsOn => animationsOn ??= DetectAnimations();

    static bool DetectAnimations()
    {
        try
        {
            var kde = System.IO.Path.Combine(Xdg.Config, "kdeglobals");
            if (File.Exists(kde))
                foreach (var line in File.ReadLines(kde))
                    if (line.StartsWith("AnimationDurationFactor=") && double.TryParse(line[24..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f))
                        return f > 0;
            if ((Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Contains("GNOME", StringComparison.OrdinalIgnoreCase))
            {
                var psi = new ProcessStartInfo("gsettings", "get org.gnome.desktop.interface enable-animations") { RedirectStandardOutput = true, UseShellExecute = false };
                using var p = Process.Start(psi)!;
                var o = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit(1000);
                if (o == "false") return false;
            }
        }
        catch { }
        return true;
    }

    // icon geometry, in the 256-unit space the icon is drawn in
    const double Cx = 128, Cy = 128, RingRx = 100, RingRy = 38, RingTilt = -24;
    const double MoonRest = Math.PI * 0.78; // where the moon sits when still
    const double MoonR = 22;
    Ellipse titleMoon;

    /// <summary>Called before the window first shows, so nothing flashes at full size first.</summary>
    void PrepareIntro()
    {
        BuildTitleIcon();
        if (AnimationsOn) Root.Opacity = 0;
    }

    static Color C(string hex, byte a = 255)
    {
        var c = Color.Parse(hex);
        return Color.FromArgb(a, c.R, c.G, c.B);
    }

    void BuildTitleIcon()
    {
        TitleIcon.Children.Clear();
        try
        {
            using var s = AssetLoader.Open(new Uri("avares://orbit/Assets/orbit.png"));
            TitleIcon.Children.Add(new Image
            {
                Width = TitleIcon.Width, Height = TitleIcon.Height,
                Source = new Avalonia.Media.Imaging.Bitmap(s), Stretch = Stretch.Uniform
            });
        }
        catch { }
        titleMoon = null;
    }

    /// <summary>The title icon is the raster app icon; the travelling moon of the old drawn logo stays a no-op.</summary>
    void PlaceMoon(double t) { }

    void PlayIntro()
    {
        if (!AnimationsOn) { Root.Opacity = 1; return; }
        var clock = Stopwatch.StartNew();
        var scale = new ScaleTransform(0.95, 0.95);
        Root.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        Root.RenderTransform = scale;
        var iconScale = new ScaleTransform(0.6, 0.6);
        TitleIcon.RenderTransform = iconScale;

        static double EaseOut(double p) => 1 - Math.Pow(1 - p, 3);
        static double BackOut(double p) { const double s = 0.5 * 1.70158; p -= 1; return p * p * ((s + 1) * p + s) + 1; }

        void Frame(TimeSpan _)
        {
            double ms = clock.Elapsed.TotalMilliseconds;
            // window: fade in and settle from 95 %
            Root.Opacity = EaseOut(Math.Clamp(ms / 420, 0, 1));
            double g = 0.95 + 0.05 * EaseOut(Math.Clamp(ms / 620, 0, 1));
            scale.ScaleX = scale.ScaleY = g;
            // icon: a small pop-in
            double ip = Math.Clamp((ms - 80) / 520, 0, 1);
            iconScale.ScaleX = iconScale.ScaleY = 0.6 + 0.4 * BackOut(ip);
            // moon: exactly one lap round the ring, easing in and out, ending where it started
            const double delayMs = 200, lapMs = 2000;
            double p = Math.Clamp((ms - delayMs) / lapMs, 0, 1);
            double eased = p < 0.5 ? 4 * p * p * p : 1 - Math.Pow(-2 * p + 2, 3) / 2;
            PlaceMoon(MoonRest + eased * 2 * Math.PI);
            if (p >= 1 && ms > 620)
            {
                Root.Opacity = 1;
                Root.RenderTransform = null;
                TitleIcon.RenderTransform = null;
                PlaceMoon(MoonRest);
                return;
            }
            RequestAnimationFrame(Frame);
        }
        RequestAnimationFrame(Frame);
    }
}
