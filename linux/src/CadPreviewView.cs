using System;
using System.Collections.Generic;
using System.Numerics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Orbit;

public sealed class CadPreviewView : Control
{
    CadPreviewMesh.Triangle[] mesh;
    WriteableBitmap bitmap;
    int[] pixels;
    float[] depth;
    float yaw, pitch, zoom;
    bool drag, dirty;
    Point lastPointer;

    internal static CadPreviewMesh.Triangle[] Normalize(IReadOnlyList<CadPreviewMesh.Triangle> source, CancellationToken ct)
    {
        var valid = new List<CadPreviewMesh.Triangle>(source?.Count ?? 0);
        var low = new Vector3(float.PositiveInfinity);
        var high = new Vector3(float.NegativeInfinity);
        if (source == null) return Array.Empty<CadPreviewMesh.Triangle>();
        foreach (var t in source)
        {
            ct.ThrowIfCancellationRequested();
            if (!Finite(t.A) || !Finite(t.B) || !Finite(t.C)) continue;
            valid.Add(t);
            low = Vector3.Min(low, Vector3.Min(t.A, Vector3.Min(t.B, t.C)));
            high = Vector3.Max(high, Vector3.Max(t.A, Vector3.Max(t.B, t.C)));
        }
        var center = low * 0.5f + high * 0.5f;
        var extent = high * 0.5f - low * 0.5f;
        var radius = extent.Length();
        if (!float.IsFinite(radius) || radius <= 0) return Array.Empty<CadPreviewMesh.Triangle>();
        var result = new CadPreviewMesh.Triangle[valid.Count];
        for (int i = 0; i < result.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var t = valid[i];
            result[i] = new((t.A - center) / radius, (t.B - center) / radius, (t.C - center) / radius);
        }
        return result;
    }

    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    internal void SetMesh(CadPreviewMesh.Triangle[] value)
    {
        mesh = value;
        if (value == null) ReleaseBitmap();
        ResetCamera();
    }

    void ResetCamera()
    {
        yaw = -0.65f;
        pitch = 0.88f;
        zoom = 1;
        RefreshFrame();
    }

    void RefreshFrame()
    {
        dirty = true;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (mesh == null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        if (e.ClickCount == 2) { ResetCamera(); return; }
        drag = true;
        lastPointer = e.GetPosition(this);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (!drag) return;
        var position = e.GetPosition(this);
        var delta = position - lastPointer;
        lastPointer = position;
        yaw += (float)delta.X * 0.013f;
        pitch += (float)delta.Y * 0.013f;
        RefreshFrame();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (!drag) return;
        drag = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        drag = false;
        base.OnPointerCaptureLost(e);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (mesh == null || e.Delta.Y == 0) return;
        zoom = Math.Clamp(zoom * MathF.Pow(1.18f, (float)e.Delta.Y), 0.35f, 6);
        RefreshFrame();
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        context.DrawRectangle(Brushes.Transparent, null, rect);
        if (mesh == null || rect.Width < 2 || rect.Height < 2) return;
        int width = Math.Min(960, (int)Math.Ceiling(rect.Width));
        int height = Math.Min(640, (int)Math.Ceiling(rect.Height));
        if (bitmap == null || bitmap.PixelSize.Width != width || bitmap.PixelSize.Height != height)
        {
            ReleaseBitmap();
            bitmap = NewBitmap(width, height);
            pixels = new int[width * height];
            depth = new float[pixels.Length];
            dirty = true;
        }
        if (dirty) DrawFrame(width, height);
        context.DrawImage(bitmap, rect);
    }

    internal static Bitmap Thumbnail(string path, int size)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var triangles = Normalize(CadPreviewMesh.Load(path, timeout.Token), timeout.Token);
        if (triangles.Length == 0) return null;
        size = Math.Clamp(size, 32, 256);
        var pixels = new int[size * size];
        RasterizeMesh(triangles, pixels, new float[pixels.Length], size, size, -0.65f, 0.88f, 1);
        var image = NewBitmap(size, size);
        CopyPixels(image, pixels, size, size);
        return image;
    }

    static WriteableBitmap NewBitmap(int width, int height) =>
        new(new PixelSize(width, height), new Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

    void DrawFrame(int width, int height)
    {
        RasterizeMesh(mesh, pixels, depth, width, height, yaw, pitch, zoom);
        CopyPixels(bitmap, pixels, width, height);
        dirty = false;
    }

    static void RasterizeMesh(CadPreviewMesh.Triangle[] mesh, int[] pixels, float[] depth, int width, int height,
        float yaw, float pitch, float zoom)
    {
        Array.Clear(pixels);
        Array.Fill(depth, float.NegativeInfinity);
        var rotation = Matrix4x4.CreateRotationZ(yaw) * Matrix4x4.CreateRotationX(pitch);
        float scale = 0.46f * Math.Min(width, height) * zoom;
        var light = Vector3.Normalize(new Vector3(-0.4f, 0.6f, 1));
        var origin = new Vector3(width * 0.5f, height * 0.5f, 0);
        var projection = new Vector3(scale, -scale, 1);
        foreach (var t in mesh)
        {
            var a = Vector3.Transform(t.A, rotation);
            var b = Vector3.Transform(t.B, rotation);
            var c = Vector3.Transform(t.C, rotation);
            var normal = Vector3.Cross(b - a, c - a);
            var length = normal.Length();
            if (length <= 0) continue;
            if (normal.Z < 0) normal = -normal;
            float intensity = 0.42f + 0.58f * MathF.Max(0, Vector3.Dot(normal, light) / length);
            int color = unchecked((int)0xff000000) | ((int)(164 * intensity) << 16) |
                ((int)(202 * intensity) << 8) | (int)(226 * intensity);

            Rasterize(a * projection + origin, b * projection + origin, c * projection + origin,
                pixels, depth, width, height, color);
        }
    }

    static void CopyPixels(WriteableBitmap bitmap, int[] pixels, int width, int height)
    {
        using var frame = bitmap.Lock();
        for (int y = 0; y < height; y++)
            Marshal.Copy(pixels, y * width, IntPtr.Add(frame.Address, y * frame.RowBytes), width);
    }

    static float Edge(Vector3 a, Vector3 b, float x, float y) =>
        (b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X);

    static void Rasterize(Vector3 a, Vector3 b, Vector3 c, int[] pixels, float[] depth, int width, int height, int color)
    {
        float area = Edge(a, b, c.X, c.Y);
        if (MathF.Abs(area) < 0.0001f) return;
        int left = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))));
        int right = Math.Min(width - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))));
        int top = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))));
        int bottom = Math.Min(height - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))));
        float inverse = 1 / area;
        for (int y = top; y <= bottom; y++)
        {
            for (int x = left; x <= right; x++)
            {
                float u = Edge(b, c, x + 0.5f, y + 0.5f) * inverse;
                float v = Edge(c, a, x + 0.5f, y + 0.5f) * inverse;
                float w = 1 - u - v;
                if (u < 0 || v < 0 || w < 0) continue;
                float z = u * a.Z + v * b.Z + w * c.Z;
                int index = y * width + x;
                if (z <= depth[index]) continue;
                depth[index] = z;
                pixels[index] = color;
            }
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ReleaseBitmap();
        base.OnDetachedFromVisualTree(e);
    }

    void ReleaseBitmap()
    {
        bitmap?.Dispose();
        bitmap = null;
        pixels = null;
        depth = null;
    }
}
