using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Orbit;

/// <summary>
/// Small animated equalizer badge shown over the icon of the track that is currently playing.
/// Four bars bounce with a phase offset; the timer only invalidates while the control is actually visible.
/// </summary>
public sealed class AudioWave : Control
{
    public static readonly StyledProperty<IBrush> PadBrushProperty =
        AvaloniaProperty.Register<AudioWave, IBrush>(nameof(PadBrush));

    public static readonly StyledProperty<IBrush> BarBrushProperty =
        AvaloniaProperty.Register<AudioWave, IBrush>(nameof(BarBrush), Brushes.White);

    public IBrush PadBrush { get => GetValue(PadBrushProperty); set => SetValue(PadBrushProperty, value); }
    public IBrush BarBrush { get => GetValue(BarBrushProperty); set => SetValue(BarBrushProperty, value); }

    readonly DispatcherTimer timer;
    double phase;

    public AudioWave()
    {
        IsHitTestVisible = false;
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
        timer.Tick += (_, _) =>
        {
            if (!IsEffectivelyVisible) return;
            phase += 0.55;
            InvalidateVisual();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0) return;
        var size = Math.Min(w, h);
        var rect = new Rect((w - size) / 2, (h - size) / 2, size, size);
        if (PadBrush != null)
            context.DrawRectangle(PadBrush, null, new RoundedRect(rect, size / 2));

        // four bars, heights follow a sine with a phase offset per bar
        const int bars = 4;
        double inner = size * 0.46;          // usable height for bars
        double barW = Math.Max(2.0, size * 0.085);
        double gap = barW * 0.9;
        double total = bars * barW + (bars - 1) * gap;
        double x0 = rect.X + (size - total) / 2;
        double midY = rect.Y + size / 2;
        for (int i = 0; i < bars; i++)
        {
            double amp = 0.35 + 0.65 * Math.Abs(Math.Sin(phase + i * 1.15));
            double bh = Math.Max(barW, inner * amp);
            var r = new Rect(x0 + i * (barW + gap), midY - bh / 2, barW, bh);
            context.DrawRectangle(BarBrush, null, new RoundedRect(r, barW / 2));
        }
    }
}
