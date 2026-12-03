// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Core.Samples;

namespace WpfNT.Designer.Core.Tests;

/// <summary>Renders the code-built "basic" sample (800 × 600) at different zooms, DPIs and scroll offsets.</summary>
public sealed class SurfaceRendererTests : IDisposable
{
    // The SteelBlue rectangle fills design (450..606, 50..146) inside its 2-unit stroke; (520, 100) is well inside.
    private static readonly (byte B, byte G, byte R, byte A) SteelBlue = (180, 130, 70, 255);
    private static readonly (byte B, byte G, byte R, byte A) White = (255, 255, 255, 255);

    private readonly UiThread ui = UiThread.Start("Renderer test UI");

    public void Dispose() => ui.Dispose();

    private static RenderViewport Viewport(double zoom = 1, double dpr = 1, double scrollX = 0, double scrollY = 0, double width = 800, double height = 600) =>
        new() { Zoom = zoom, Dpr = dpr, ScrollX = scrollX, ScrollY = scrollY, Width = width, Height = height };

    private static (byte, byte, byte, byte) Pixel(PixelBuffer buffer, int x, int y)
    {
        int i = (y * buffer.Stride) + (x * 4);
        return (buffer.Pixels[i], buffer.Pixels[i + 1], buffer.Pixels[i + 2], buffer.Pixels[i + 3]);
    }

    private Task<T> OnUi<T>(Func<SurfaceRenderer, T> work) =>
        ui.InvokeAsync(() => work(new SurfaceRenderer(SampleSurfaces.Create("basic")!)));

    [Fact]
    public async Task RootIsLaidOutAtItsDesignSize()
    {
        Rect bounds = await OnUi(r => r.RootBounds);
        Assert.Equal(new Rect(0, 0, 800, 600), bounds);
    }

    [Fact]
    public async Task RendersAtOneHundredPercent()
    {
        PixelBuffer buffer = await OnUi(r => r.Render(Viewport()));
        Assert.Equal((800, 600), (buffer.Width, buffer.Height));
        Assert.Equal(SteelBlue, Pixel(buffer, 520, 100));
        Assert.Equal(White, Pixel(buffer, 2, 2));

        // Opaque everywhere: the client's straight-alpha conversion is then exact.
        for (int i = 3; i < buffer.Pixels.Length; i += 4)
        {
            Assert.Equal(255, buffer.Pixels[i]);
        }
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(1, 2)]
    [InlineData(0.5, 1)]
    [InlineData(1.5, 2)]
    public async Task ZoomAndDprScaleTheRenderNotTheLayout(double zoom, double dpr)
    {
        (PixelBuffer buffer, Rect bounds) = await OnUi(r => (r.Render(Viewport(zoom, dpr, width: 400, height: 300)), r.RootBounds));
        Assert.Equal(new Rect(0, 0, 800, 600), bounds);
        Assert.Equal(((int)(400 * dpr), (int)(300 * dpr)), (buffer.Width, buffer.Height));
        double scale = zoom * dpr;
        int x = (int)(520 * scale);
        int y = (int)(100 * scale);
        if (x < buffer.Width && y < buffer.Height)
        {
            Assert.Equal(SteelBlue, Pixel(buffer, x, y));
        }
    }

    [Fact]
    public async Task ScrollMovesTheViewportInDesignUnits()
    {
        PixelBuffer buffer = await OnUi(r => r.Render(Viewport(scrollX: 400, scrollY: 50, width: 300, height: 200)));
        Assert.Equal(SteelBlue, Pixel(buffer, 120, 50));
    }

    [Fact]
    public async Task RepeatedRendersAreIdentical()
    {
        (PixelBuffer a, PixelBuffer b) = await OnUi(r => (r.Render(Viewport()), r.Render(Viewport())));
        Assert.Empty(DirtyRegion.Diff(a, b));
    }

    [Fact]
    public async Task InvalidViewportsAreRejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => OnUi(r => r.Render(Viewport(zoom: 9))));
        await Assert.ThrowsAsync<ArgumentException>(() => OnUi(r => r.Render(Viewport(width: 0))));
        await Assert.ThrowsAsync<ArgumentException>(() => OnUi(r => r.Render(Viewport(width: 9000))));
    }

    [Fact]
    public async Task EverySampleRenders()
    {
        foreach (string name in SampleSurfaces.Names)
        {
            PixelBuffer buffer = await ui.InvokeAsync(() =>
            {
                var renderer = new SurfaceRenderer(SampleSurfaces.Create(name)!);
                return renderer.Render(Viewport(width: renderer.RootBounds.Width, height: renderer.RootBounds.Height));
            });
            Assert.True(buffer.Width > 0);
        }

        Assert.Null(SampleSurfaces.Create("nope"));
    }

    [Fact]
    public async Task OverlaysAreDrawnAboveTheRootAtTheirOriginScrolledAndZoomed()
    {
        // A menu shown open (Phase 16q) is an overlay: laid out by itself, drawn at its origin in root coordinates.
        PixelBuffer buffer = await ui.InvokeAsync(() =>
        {
            var renderer = new SurfaceRenderer(SampleSurfaces.Create("basic")!);
            var overlay = new System.Windows.Controls.Border { Width = 40, Height = 20, Background = System.Windows.Media.Brushes.Red };
            overlay.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            overlay.Arrange(new Rect(overlay.DesiredSize));
            renderer.Overlays = () => [(overlay, new Point(500, 80))];
            return renderer.Render(Viewport(zoom: 2, scrollX: 400, scrollY: 50));
        });

        // (500, 80) scrolled by (400, 50) is (100, 30), at zoom 2 the device pixels (200..280, 60..100).
        Assert.Equal(((byte)0, (byte)0, (byte)255, (byte)255), Pixel(buffer, 240, 80));
        Assert.Equal(((byte)0, (byte)0, (byte)255, (byte)255), Pixel(buffer, 201, 61));
        Assert.NotEqual(((byte)0, (byte)0, (byte)255, (byte)255), Pixel(buffer, 285, 80));
    }

    [Fact]
    public async Task OverlayPixelsAreRenderedOncePerScaleUntilInvalidated()
    {
        (byte, byte, byte, byte)[] seen = await ui.InvokeAsync(() =>
        {
            var renderer = new SurfaceRenderer(SampleSurfaces.Create("basic")!);
            var overlay = new System.Windows.Controls.Border { Width = 40, Height = 20, Background = System.Windows.Media.Brushes.Red };
            overlay.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            overlay.Arrange(new Rect(overlay.DesiredSize));
            renderer.Overlays = () => [(overlay, new Point(10, 10))];
            var result = new List<(byte, byte, byte, byte)> { Pixel(renderer.Render(Viewport()), 20, 20) };

            // A change the renderer is not told about: the next frames reuse the pixels; a new scale renders them again.
            overlay.Background = System.Windows.Media.Brushes.Blue;
            result.Add(Pixel(renderer.Render(Viewport()), 20, 20));
            result.Add(Pixel(renderer.Render(Viewport(zoom: 2)), 40, 40));
            overlay.Background = System.Windows.Media.Brushes.Lime;
            renderer.InvalidateOverlays();
            result.Add(Pixel(renderer.Render(Viewport(zoom: 2)), 40, 40));
            return result.ToArray();
        });

        Assert.Equal([(0, 0, 255, 255), (0, 0, 255, 255), (255, 0, 0, 255), (0, 255, 0, 255)], seen);
    }
}
