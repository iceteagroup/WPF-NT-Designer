// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WpfNT.Designer.Core.Tests;

/// <summary>
/// Proves the WPF NT dependency is restored and usable the way the designer will use it (Phase 0): the
/// assemblies are WPF NT's, not the stock ones, XAML loads at run time, and an element renders headless to
/// premultiplied BGRA pixels with <see cref="RenderTargetBitmap"/>.
/// </summary>
public sealed class WpfNtDependencyTests
{
    private const string Scene = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                Width="64" Height="48" Background="White">
          <Rectangle Canvas.Left="10" Canvas.Top="8" Width="20" Height="16" Fill="#FF0000" />
          <Rectangle Canvas.Left="40" Canvas.Top="30" Width="12" Height="10" Fill="#0000FF" />
        </Canvas>
        """;

    [Fact]
    public void PresentationFrameworkIsWpfNt()
    {
        // WPF NT keeps the stock assembly names; its own platform assembly must be what is loaded next to them.
        Type platform = Type.GetType("WpfNt.Platform.PlatformServices, WpfNt.Platform", throwOnError: true)!;
        Assert.NotNull(platform);
        Assert.Equal("PresentationFramework", typeof(FrameworkElement).Assembly.GetName().Name);
    }

    [Fact]
    public void XamlRendersHeadlessToPremultipliedBgra()
    {
        (byte[] pixels, int width, int height) = UIThread.Run(() =>
        {
            var element = (FrameworkElement)XamlReader.Parse(Scene);
            var size = new Size(element.Width, element.Height);
            element.Measure(size);
            element.Arrange(new Rect(size));
            element.UpdateLayout();

            var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(element);
            byte[] buffer = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(buffer, bitmap.PixelWidth * 4, 0);
            return (buffer, bitmap.PixelWidth, bitmap.PixelHeight);
        });

        Assert.Equal(64, width);
        Assert.Equal(48, height);

        // B, G, R, A at (x, y); points chosen away from edges so anti-aliasing cannot affect them.
        Assert.Equal(Bgra(255, 255, 255, 255), PixelAt(pixels, width, 2, 2));
        Assert.Equal(Bgra(0, 0, 255, 255), PixelAt(pixels, width, 20, 16));
        Assert.Equal(Bgra(255, 0, 0, 255), PixelAt(pixels, width, 46, 35));
        Assert.Equal(Bgra(255, 255, 255, 255), PixelAt(pixels, width, 60, 45));
    }

    private static (byte B, byte G, byte R, byte A) Bgra(byte b, byte g, byte r, byte a) => (b, g, r, a);

    private static (byte B, byte G, byte R, byte A) PixelAt(byte[] pixels, int width, int x, int y)
    {
        int i = ((y * width) + x) * 4;
        return (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
    }
}
