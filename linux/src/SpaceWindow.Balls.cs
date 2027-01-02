using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Orbit;

/// <summary>How a bubble looks: a glass ball with a shadow, a shine and a colour for its size.</summary>
public sealed partial class SpaceWindow
{
    // small to big: from cool to hot
    static readonly Color[] SizeColors = { Color.Parse("#14B8A6"), Color.Parse("#3B82F6"), Color.Parse("#8B5CF6"), Color.Parse("#EC4899"), Color.Parse("#F97316") };

    static Color SizeColor(double shade)
    {
        double at = Math.Clamp(shade, 0, 1) * (SizeColors.Length - 1);
        int i = Math.Min((int)at, SizeColors.Length - 2);
        return Themes.Mix(SizeColors[i], SizeColors[i + 1], at - i);
    }

    static RadialGradientBrush Glow(double x, double y, double radius, params (Color Color, double At)[] stops)
    {
        var b = new RadialGradientBrush
        {
            Center = new RelativePoint(x, y, RelativeUnit.Relative), GradientOrigin = new RelativePoint(x, y, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(radius, RelativeUnit.Relative), RadiusY = new RelativeScalar(radius, RelativeUnit.Relative),
        };
        foreach (var (c, at) in stops) b.GradientStops.Add(new GradientStop(c, at));
        return b;
    }

    /// <summary>The middle keeps close to the theme's own colours, so name and icon stay readable in every theme.</summary>
    static Panel Ball(double shade, double size, bool selected = false, bool plain = false)
    {
        bool light = Themes.Current.IsLight;
        var theme = Themes.ColorOf("PanelBg");
        theme = Color.FromRgb(theme.R, theme.G, theme.B);
        var color = plain ? Themes.ColorOf("MutedBrush") : SizeColor(shade);
        Color Tint(double t) => Themes.Mix(theme, color, t);
        var dark = Themes.Mix(color, Colors.Black, light ? 0.1 : 0.35);

        var ball = new Panel { Width = size, Height = size, IsHitTestVisible = true };
        // shadow on the ground, and a little light of its own colour around it
        ball.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(size / 2),
            BoxShadow = new BoxShadows(
                new BoxShadow { OffsetY = Math.Min(10, size * 0.06), Blur = Math.Min(26, size * 0.16), Color = Color.FromArgb((byte)(light ? 0x40 : 0x80), 0, 0, 0) },
                new[] { new BoxShadow { Blur = selected ? 20 : Math.Min(16, size * 0.08), Spread = selected ? 2 : 0, Color = Themes.WithA(color, (byte)(selected ? 0xC0 : 0x38)) } }),
        });
        // the glass: light comes from the upper left, the colour gathers at the edge
        ball.Children.Add(new Ellipse
        {
            Fill = Glow(0.42, 0.36, 0.68, (Tint(selected ? 0.42 : 0.24), 0), (Tint(selected ? 0.5 : 0.32), 0.55), (Tint(0.72), 0.88), (dark, 1)),
            Stroke = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.2, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0.8, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Themes.WithA(Colors.White, (byte)(selected ? 0xFF : 0x90)), 0), new GradientStop(Themes.WithA(color, 0x90), 0.5), new GradientStop(Themes.WithA(color, 0xFF), 1) },
            },
            StrokeThickness = selected ? 2.5 : 1,
        });
        // light falling through to the lower edge
        ball.Children.Add(new Ellipse { Fill = Glow(0.66, 0.92, 0.42, (Themes.WithA(Themes.Mix(color, Colors.White, 0.45), 0x78), 0), (Themes.WithA(color, 0), 1)) });
        // shine at the top
        ball.Children.Add(new Ellipse
        {
            Width = size * 0.62, Height = size * 0.3, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, size * 0.035, size * 0.1, 0),
            Fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Themes.WithA(Colors.White, (byte)(light ? 0xB0 : 0x66)), 0), new GradientStop(Themes.WithA(Colors.White, 0), 0.9) },
            },
        });
        return ball;
    }
}
