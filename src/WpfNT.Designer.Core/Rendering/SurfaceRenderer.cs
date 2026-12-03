// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WpfNT.Designer.Core.Rendering;

/// <summary>
/// Renders the visible part of a design surface offscreen with WPF NT (<see cref="RenderTargetBitmap"/>, headless).
/// The document root is laid out once at 100% in design units; the viewport is applied as a render transform
/// (scroll) and the bitmap DPI (zoom × dpr), so zooming can never move a control.
/// Create and use instances on the <see cref="UiThread"/> only.
/// </summary>
public sealed class SurfaceRenderer
{
    // viewportHost (sized to the viewport, rendered) → scroller (RenderTransform = -scroll) → root.
    // RenderTargetBitmap ignores the transform of the visual it renders, hence the extra level.
    private readonly Canvas viewportHost = new();
    private readonly Canvas scroller = new();

    /// <summary>Initializes a new instance of the <see cref="SurfaceRenderer"/> class.</summary>
    /// <param name="root">The document root, owned by the caller's UI thread.</param>
    public SurfaceRenderer(FrameworkElement root)
    {
        Root = root;
        scroller.Children.Add(root);
        viewportHost.Children.Add(scroller);
        UpdateLayout();
    }

    /// <summary>
    /// Initializes a renderer for an element that already sits in a window (an interactive editor surface): it is
    /// rendered where it is, without scrolling; its window lays it out.
    /// </summary>
    /// <param name="root">The element, the content of a shown window.</param>
    /// <param name="hosted">Must be true.</param>
    public SurfaceRenderer(FrameworkElement root, bool hosted)
    {
        if (!hosted)
        {
            throw new ArgumentException("Use the other constructor for elements without a window.", nameof(hosted));
        }

        Root = root;
        IsHosted = true;
        UpdateLayout();
    }

    /// <summary>Gets a value indicating whether the root is rendered inside its own window (an editor surface).</summary>
    public bool IsHosted { get; }

    // The overlays' pixels, rendered once per visual, size and scale (the frames in between reuse them).
    private readonly Dictionary<FrameworkElement, (double Scale, double Width, double Height, byte[] Pixels)> overlayPixels = [];
    private Func<IReadOnlyList<(FrameworkElement Visual, Point Origin)>>? overlays;

    /// <summary>
    /// Gets or sets the visuals drawn above the document (menus shown open; Phase 16q), each laid out by its owner as a
    /// root of its own, with its top left in root coordinates; null for none. Their pixels are rendered once per size
    /// and scale; setting this (a reload) or <see cref="InvalidateOverlays"/> renders them again.
    /// </summary>
    public Func<IReadOnlyList<(FrameworkElement Visual, Point Origin)>>? Overlays
    {
        get => overlays;
        set
        {
            overlays = value;
            overlayPixels.Clear();
        }
    }

    /// <summary>Forgets the overlays' rendered pixels (their content changed without a reload).</summary>
    public void InvalidateOverlays() => overlayPixels.Clear();

    /// <summary>Gets the document root.</summary>
    public FrameworkElement Root { get; }

    /// <summary>Gets the root's bounds in design units, after layout.</summary>
    public Rect RootBounds => new(0, 0, Root.ActualWidth, Root.ActualHeight);

    /// <summary>Lays the root out at 100% (its own Width/Height, or its desired size).</summary>
    public void UpdateLayout()
    {
        if (IsHosted)
        {
            Root.UpdateLayout();
            return;
        }

        scroller.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        scroller.Arrange(new Rect(scroller.DesiredSize));
        scroller.UpdateLayout();
    }

    /// <summary>Renders the viewport.</summary>
    /// <param name="viewport">A valid viewport (<see cref="RenderViewport.Validate"/>).</param>
    /// <param name="reuse">A buffer to render into when it has the right size (avoids an 8 MB allocation per full-HD frame).</param>
    /// <returns>The pixels, <see cref="RenderViewport.DeviceWidth"/> × <see cref="RenderViewport.DeviceHeight"/>.</returns>
    public PixelBuffer Render(RenderViewport viewport, PixelBuffer? reuse = null)
    {
        if (viewport.Validate() is { } problem)
        {
            throw new ArgumentException(problem, nameof(viewport));
        }

        int width = viewport.DeviceWidth;
        int height = viewport.DeviceHeight;
        double scale = viewport.Scale;

        UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        if (IsHosted)
        {
            bitmap.Render(Root);
        }
        else
        {
            scroller.RenderTransform = new TranslateTransform(-viewport.ScrollX, -viewport.ScrollY);
            var size = new Size(width / scale, height / scale);
            viewportHost.Measure(size);
            viewportHost.Arrange(new Rect(size));
            viewportHost.UpdateLayout();
            bitmap.Render(viewportHost);
        }

        PixelBuffer target = reuse is not null && reuse.Width == width && reuse.Height == height
            ? reuse
            : new PixelBuffer(width, height, new byte[width * height * 4]);
        bitmap.CopyPixels(target.Pixels, width * 4, 0);
        IReadOnlyList<(FrameworkElement Visual, Point Origin)> shown = IsHosted ? [] : overlays?.Invoke() ?? [];
        foreach (FrameworkElement gone in overlayPixels.Keys.Where(v => !shown.Any(s => s.Visual == v)).ToArray())
        {
            overlayPixels.Remove(gone);
        }

        foreach ((FrameworkElement visual, Point origin) in shown)
        {
            DrawOver(target, visual, (origin.X - viewport.ScrollX) * scale, (origin.Y - viewport.ScrollY) * scale, scale);
        }

        return target;
    }

    // Renders a visual at its own size and blends it (premultiplied BGRA, source over) onto the frame at a device offset.
    private void DrawOver(PixelBuffer target, FrameworkElement visual, double x, double y, double scale)
    {
        int w = (int)Math.Ceiling(visual.ActualWidth * scale);
        int h = (int)Math.Ceiling(visual.ActualHeight * scale);
        int left = (int)Math.Round(x);
        int top = (int)Math.Round(y);
        if (w <= 0 || h <= 0 || left >= target.Width || top >= target.Height || left + w <= 0 || top + h <= 0)
        {
            return;
        }

        if (!overlayPixels.TryGetValue(visual, out var cached) || cached.Scale != scale || cached.Width != visual.ActualWidth || cached.Height != visual.ActualHeight)
        {
            var layer = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            layer.Render(visual);
            byte[] rendered = new byte[w * h * 4];
            layer.CopyPixels(rendered, w * 4, 0);
            cached = (scale, visual.ActualWidth, visual.ActualHeight, rendered);
            overlayPixels[visual] = cached;
        }

        byte[] pixels = cached.Pixels;
        for (int row = Math.Max(0, -top); row < h && top + row < target.Height; row++)
        {
            for (int col = Math.Max(0, -left); col < w && left + col < target.Width; col++)
            {
                int s = ((row * w) + col) * 4;
                int a = pixels[s + 3];
                if (a == 0)
                {
                    continue;
                }

                int d = ((top + row) * target.Stride) + ((left + col) * 4);
                for (int c = 0; c < 4; c++)
                {
                    target.Pixels[d + c] = (byte)(pixels[s + c] + (target.Pixels[d + c] * (255 - a) / 255));
                }
            }
        }
    }
}
