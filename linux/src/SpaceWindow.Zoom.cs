using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Orbit;

/// <summary>Flying through the bubbles: the mouse wheel zooms to where the pointer is, past stars that trail behind.</summary>
public sealed partial class SpaceWindow
{
    /// <summary>A bubble on screen. X, Y and R are its place in the overview; the camera turns them into pixels.</summary>
    sealed class Bubble
    {
        public Node Node;
        public double X, Y, R, DrawnR;
        public Grid View;
    }

    readonly List<Bubble> shown = new();
    readonly Stars stars = new();
    readonly Grid sky = new();
    readonly Button overviewBtn = Ui.Dlg(null, false);
    readonly TextBlock zoomHint = new() { Text = Loc.T("Mouse wheel: fly closer"), FontSize = 12, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 33, 8) };

    double zoom = 1, zoomTarget = 1, maxZoom = 8;
    Point camera, focus; // the overview's upper left corner in pixels; the point that stays put
    bool flying;
    TimeSpan lastFrame;
    Point? panFrom;

    Control BuildSky()
    {
        zoomHint.Brush(TextBlock.ForegroundProperty, "MutedBrush");
        overviewBtn.HorizontalAlignment = HorizontalAlignment.Right;
        overviewBtn.VerticalAlignment = VerticalAlignment.Bottom;
        overviewBtn.Margin = new Thickness(0, 0, 31, 6);
        overviewBtn.Padding = new Thickness(14, 6);
        overviewBtn.FontSize = 12;
        overviewBtn.IsVisible = false;
        overviewBtn.Click += (_, _) => FlyTo(1, focus);
        sky.ClipToBounds = true;
        sky.Children.Add(stars.Far);
        sky.Children.Add(bubbles);
        sky.Children.Add(stars.Near);

        bubbles.PointerWheelChanged += (_, e) =>
        {
            e.Handled = true;
            if (ghost == null && e.Delta.Y != 0) FlyTo(zoomTarget * Math.Exp(0.28 * e.Delta.Y), e.GetPosition(bubbles));
        };
        // the free space around the bubbles moves the view, the middle button does it everywhere
        bubbles.PointerPressed += (_, e) =>
        {
            var p = e.GetCurrentPoint(bubbles);
            if (zoom <= 1 || !p.Properties.IsLeftButtonPressed && !p.Properties.IsMiddleButtonPressed) return;
            panFrom = p.Position;
            bubbles.Cursor = new Cursor(StandardCursorType.SizeAll);
            e.Pointer.Capture(bubbles);
            e.Handled = true;
        };
        bubbles.PointerMoved += (_, e) =>
        {
            if (panFrom is not { } from) return;
            var at = e.GetPosition(bubbles);
            panFrom = at;
            Pan(at - from);
        };
        bubbles.PointerReleased += (_, _) => StopPan();
        bubbles.PointerCaptureLost += (_, _) => StopPan();
        return new Panel { Children = { sky, zoomHint, overviewBtn } };
    }

    void StopPan()
    {
        if (panFrom == null) return;
        panFrom = null;
        bubbles.Cursor = null;
    }

    void Pan(Point by)
    {
        camera += by;
        stars.Shift(by);
        Place();
    }

    void FlyTo(double target, Point at)
    {
        if (shown.Count == 0) return;
        zoomTarget = Math.Clamp(target, 1, maxZoom);
        focus = at;
        StartFrames();
    }

    void StartFrames()
    {
        if (flying) return;
        flying = true;
        lastFrame = TimeSpan.Zero;
        RequestAnimationFrame(Frame);
    }

    void ResetZoom()
    {
        zoom = zoomTarget = 1;
        camera = default;
        StopPan();
        if (stars.Visible > 0) StartFrames(); // they fade away
    }

    void Frame(TimeSpan now)
    {
        if (!IsVisible) { flying = false; return; }
        double dt = lastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - lastFrame).TotalSeconds, 0.001, 0.05);
        lastFrame = now;
        double left = Math.Log(zoomTarget / zoom), step = Math.Abs(left) < 0.002 ? left : left * (1 - Math.Exp(-dt / 0.22));
        double next = step == left ? zoomTarget : zoom * Math.Exp(step);
        camera = focus - (focus - camera) * (next / zoom);
        zoom = next;
        bool arrived = zoom == zoomTarget;
        Place(arrived && step != 0);
        bool starsMove = stars.Advance(step / dt, focus, zoom > 1.02 ? 1 : 0, dt);
        flying = !arrived || starsMove;
        if (flying) RequestAnimationFrame(Frame);
    }

    /// <summary>Puts every bubble where the camera sees it. Its contents are only laid out anew when there's clearly more or less room.</summary>
    void Place(bool sharpen = false)
    {
        double W = bubbles.Bounds.Width, H = bubbles.Bounds.Height;
        camera = new Point(Math.Clamp(camera.X, W - W * zoom, 0), Math.Clamp(camera.Y, H - H * zoom, 0));
        foreach (var b in shown)
        {
            double R = b.R * zoom, x = camera.X + b.X * zoom, y = camera.Y + b.Y * zoom;
            b.View.IsVisible = x + R * 1.2 > 0 && y + R * 1.2 > 0 && x - R * 1.2 < W && y - R * 1.2 < H;
            if (!b.View.IsVisible) continue;
            double scale = R / b.DrawnR;
            if (scale is > 1.25 or < 0.8 || sharpen && scale != 1) { Draw(b, R); scale = 1; }
            b.View.RenderTransform = new MatrixTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x - R, y - R));
        }
        bool closer = zoom > 1.02;
        // bubbles fade out towards the texts above and below instead of being cut off
        sky.OpacityMask = closer ? EdgeFade : null;
        zoomHint.IsVisible = !closer && shown.Count > 0;
        overviewBtn.IsVisible = closer;
        if (closer) overviewBtn.Content = $"×{zoom:0.0} · {Loc.T("Overview")}";
    }

    static readonly IBrush EdgeFade = new ImmutableLinearGradientBrush(new[]
    {
        new ImmutableGradientStop(0, Colors.Transparent), new ImmutableGradientStop(0.05, Colors.Black),
        new ImmutableGradientStop(0.95, Colors.Black), new ImmutableGradientStop(1, Colors.Transparent),
    }, startPoint: new RelativePoint(0, 0, RelativeUnit.Relative), endPoint: new RelativePoint(0, 1, RelativeUnit.Relative));

    /// <summary>A star field in depth, with one layer behind the bubbles and one rushing past in front of them.</summary>
    sealed class Stars
    {
        sealed class Layer : Control
        {
            public Action<DrawingContext> Paint;
            public Layer() => IsHitTestVisible = false;
            public override void Render(DrawingContext context) => Paint(context);
        }

        struct Star { public double X, Y, Z, Size; public int Tone; }

        const double Front = 0.3;
        static readonly Color[] Lights = { Colors.White, Color.Parse("#A5CEFF"), Color.Parse("#FFDDB0"), Color.Parse("#D3B8FF") };
        readonly Star[] all = new Star[380];
        readonly Random random = new();
        readonly Layer far = new(), near = new();
        Point centre;
        double speed, visible;

        public Control Far => far;
        public Control Near => near;
        public double Visible => visible;

        public Stars()
        {
            for (int i = 0; i < all.Length; i++)
                all[i] = new Star { X = random.NextDouble() * 2 - 1, Y = random.NextDouble() * 2 - 1, Z = 0.1 + 0.9 * random.NextDouble(), Size = 0.6 + 1.3 * Math.Pow(random.NextDouble(), 3), Tone = random.Next(Lights.Length) };
            far.Paint = c => { Nebula(c); Paint(c, false); };
            near.Paint = c => Paint(c, true);
        }

        double Half => Math.Max(far.Bounds.Width, far.Bounds.Height) / 2;

        public void Shift(Point by)
        {
            centre += by * 0.15; // far away, so they follow only a little
            far.InvalidateVisual();
        }

        /// <summary>One moment further; false when everything has come to rest.</summary>
        public bool Advance(double wanted, Point towards, double brightness, double dt)
        {
            // quick to get going, slow to fade: that leaves the stars trailing behind for a moment
            speed += (wanted - speed) * (1 - Math.Exp(-dt / (Math.Abs(wanted) > Math.Abs(speed) ? 0.07 : 0.4)));
            visible += (brightness - visible) * (1 - Math.Exp(-dt / 0.3));
            bool moving = Math.Abs(speed) > 0.01;
            if (!moving) speed = 0;
            bool fading = Math.Abs(brightness - visible) > 0.01;
            if (!fading) visible = brightness;
            if (moving) centre += (towards - centre) * (1 - Math.Exp(-dt / 0.35));
            double half = Half;
            for (int i = 0; i < all.Length && half > 0; i++)
            {
                ref var s = ref all[i];
                s.Z -= speed * dt * 0.45;
                if (s.Z < 0.07) { s.Z = 1; s.X = random.NextDouble() * 2 - 1; s.Y = random.NextDouble() * 2 - 1; }
                else if (s.Z > 1) { s.Z = 0.1 + 0.5 * random.NextDouble(); s.X = (random.NextDouble() * 2 - 1) * s.Z * 1.2; s.Y = (random.NextDouble() * 2 - 1) * s.Z * 1.2; }
            }
            far.InvalidateVisual();
            near.InvalidateVisual();
            return moving || fading;
        }

        void Nebula(DrawingContext c)
        {
            if (visible < 0.01) return;
            void Cloud(Color color, double x, double y, double size)
            {
                var at = new Point(far.Bounds.Width * x, far.Bounds.Height * y) + (centre - new Point(far.Bounds.Width / 2, far.Bounds.Height / 2)) * 0.2;
                double r = Half * size * (1 + Math.Abs(speed) * 0.03);
                c.DrawEllipse(Glow(0.5, 0.5, 0.5, (Themes.WithA(color, (byte)(0x30 * visible)), 0), (Themes.WithA(color, 0), 1)), null, at, r, r * 0.6);
            }
            Cloud(SizeColors[2], 0.25, 0.35, 0.9);
            Cloud(SizeColors[1], 0.75, 0.6, 1);
            Cloud(SizeColors[3], 0.6, 0.15, 0.6);
        }

        void Paint(DrawingContext c, bool front)
        {
            double rush = Math.Min(1, Math.Abs(speed)), strength = visible * (front ? rush : 0.55 + 0.45 * rush);
            if (strength < 0.01) return;
            bool light = Themes.Current.IsLight;
            double half = Half, trail = Math.Clamp(speed * 0.03, -0.12, 0.12);
            foreach (var s in all)
            {
                if (s.Z < Front != front) continue;
                Point At(double z) => centre + new Point(s.X, s.Y) * (half / Math.Max(0.05, z));
                var at = At(s.Z);
                if (at.X < -60 || at.Y < -60 || at.X > far.Bounds.Width + 60 || at.Y > far.Bounds.Height + 60) continue;
                double bright = strength * Math.Min(1, (1 - s.Z) * 2.5 + 0.3);
                var color = light ? Themes.Mix(SizeColors[s.Tone], Colors.Black, 0.25) : Lights[s.Tone];
                double size = s.Size * (front ? 1.3 : 0.6 + 0.5 / (s.Z + 0.5));
                var tail = At(s.Z + trail) - at;
                double length = Math.Sqrt(tail.X * tail.X + tail.Y * tail.Y);
                if (length > 160) { tail *= 160 / length; length = 160; }
                if (length > 2)
                    c.DrawLine(new ImmutablePen(new ImmutableLinearGradientBrush(new[]
                    {
                        new ImmutableGradientStop(0, Themes.WithA(color, (byte)(200 * bright))), new ImmutableGradientStop(1, Themes.WithA(color, 0)),
                    }, startPoint: new RelativePoint(at, RelativeUnit.Absolute), endPoint: new RelativePoint(at + tail, RelativeUnit.Absolute)), size * 1.3), at, at + tail);
                c.DrawEllipse(new ImmutableSolidColorBrush(Themes.WithA(color, (byte)(235 * bright))), null, at, size, size);
            }
        }
    }

    // ---------- for the tests ----------
    internal double TestZoom => zoom;
    internal bool TestFlying => flying;
    internal double TestStars => stars.Visible;
    internal Point TestPlace(string name) => shown.Find(b => b.Node.Name == name) is { } b ? camera + new Point(b.X, b.Y) * zoom : default;
    internal double TestRadius(string name) => shown.Find(b => b.Node.Name == name).R * zoom;
    internal bool TestReadable(string name) => shown.Find(b => b.Node.Name == name).View is { IsVisible: true } v && Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(v).OfType<TextBlock>().Any(t => t.Text == name);
    internal void TestFly(string name, double notches) => FlyTo(zoomTarget * Math.Exp(0.28 * notches), TestPlace(name));
    internal void TestPan(double x, double y) => Pan(new Point(x, y));
}
