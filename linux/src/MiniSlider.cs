using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Orbit;

/// <summary>
/// Slim track + round knob used for the tile zoom in the status bar. The stock Slider theme is taller than the
/// pill and clips its thumb there, so this draws the three layers itself and turns pointer drags into values.
/// </summary>
public sealed class MiniSlider : Border
{
    const double TrackH = 3, Knob = 11;

    readonly Border track, fill, knob;
    double min = 0.6, max = 2, val = 1;
    bool drag;

    /// <summary>Raised with the new value while dragging (not for programmatic <see cref="Value"/> changes).</summary>
    public event Action<double> ValueChanged;

    public double Minimum { get => min; set { min = value; val = Math.Clamp(val, min, max); Apply(Bounds.Width); } }
    public double Maximum { get => max; set { max = value; val = Math.Clamp(val, min, max); Apply(Bounds.Width); } }

    public double Value
    {
        get => val;
        set { val = Math.Clamp(value, min, max); Apply(Bounds.Width); }
    }

    public MiniSlider()
    {
        Height = Knob + 2;
        Background = Brushes.Transparent;
        Cursor = new Cursor(StandardCursorType.Hand);
        var root = new Panel { VerticalAlignment = VerticalAlignment.Center };
        track = new Border
        {
            Height = TrackH, CornerRadius = new CornerRadius(TrackH / 2),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        fill = new Border
        {
            Height = TrackH, CornerRadius = new CornerRadius(TrackH / 2),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Width = 0
        };
        knob = new Border
        {
            Width = Knob, Height = Knob, CornerRadius = new CornerRadius(Knob / 2),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left
        };
        track.Bind(Border.BackgroundProperty, track.GetResourceObservable("LineBrush"));
        fill.Bind(Border.BackgroundProperty, fill.GetResourceObservable("AccentGradientBrush"));
        knob.Bind(Border.BackgroundProperty, knob.GetResourceObservable("AccentBrush"));
        root.Children.Add(track);
        root.Children.Add(fill);
        root.Children.Add(knob);
        Child = root;

        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            drag = true;
            e.Pointer.Capture(this);
            SetFromX(e.GetPosition(this).X);
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (!drag || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            SetFromX(e.GetPosition(this).X);
            e.Handled = true;
        };
        PointerReleased += (_, e) =>
        {
            if (!drag) return;
            drag = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        PointerCaptureLost += (_, _) => drag = false;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var s = base.ArrangeOverride(finalSize);
        Apply(finalSize.Width);
        return s;
    }

    void SetFromX(double x)
    {
        double w = Bounds.Width;
        if (w <= Knob) return;
        double frac = Math.Clamp((x - Knob / 2) / (w - Knob), 0, 1);
        double v = Math.Round(min + frac * (max - min), 2);
        if (Math.Abs(v - val) < 0.0005) return;
        val = Math.Clamp(v, min, max);
        Apply(w);
        ValueChanged?.Invoke(val);
    }

    void Apply(double w)
    {
        if (w <= Knob) return;
        double span = Math.Max(0.0001, max - min);
        double frac = Math.Clamp((val - min) / span, 0, 1);
        double x = Math.Round(frac * (w - Knob));
        fill.Width = x + Knob / 2;
        knob.Margin = new Thickness(x, 0, 0, 0);
    }
}
