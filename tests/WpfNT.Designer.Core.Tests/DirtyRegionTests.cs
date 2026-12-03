// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Core.Rendering;

namespace WpfNT.Designer.Core.Tests;

public sealed class DirtyRegionTests
{
    private static PixelBuffer Blank(int width, int height) => new(width, height, new byte[width * height * 4]);

    private static PixelBuffer With(PixelBuffer source, params (int X, int Y)[] changed)
    {
        byte[] pixels = (byte[])source.Pixels.Clone();
        foreach ((int x, int y) in changed)
        {
            pixels[((y * source.Width) + x) * 4] = 255;
        }

        return new PixelBuffer(source.Width, source.Height, pixels);
    }

    [Fact]
    public void NoPreviousOrDifferentSizeMeansFullFrame()
    {
        PixelBuffer next = Blank(100, 50);
        Assert.Equal([new PixelRect(0, 0, 100, 50)], DirtyRegion.Diff(null, next));
        Assert.Equal([new PixelRect(0, 0, 100, 50)], DirtyRegion.Diff(Blank(100, 51), next));
    }

    [Fact]
    public void IdenticalFramesHaveNoDirtyRegion()
    {
        PixelBuffer a = With(Blank(300, 200), (5, 5));
        Assert.Empty(DirtyRegion.Diff(a, With(Blank(300, 200), (5, 5))));
    }

    [Fact]
    public void OneChangedPixelDirtiesOneTile()
    {
        PixelBuffer a = Blank(300, 200);
        Assert.Equal([new PixelRect(64, 128, 64, 64)], DirtyRegion.Diff(a, With(a, (100, 130))));
    }

    [Fact]
    public void TilesAtTheEdgeAreClipped()
    {
        PixelBuffer a = Blank(300, 200);
        Assert.Equal([new PixelRect(256, 192, 44, 8)], DirtyRegion.Diff(a, With(a, (299, 199))));
    }

    [Fact]
    public void AdjacentTilesMergeIntoRuns()
    {
        PixelBuffer a = Blank(300, 200);
        Assert.Equal([new PixelRect(0, 0, 192, 64)], DirtyRegion.Diff(a, With(a, (1, 1), (70, 1), (130, 63))));
    }

    [Fact]
    public void RunsWithTheSameColumnsMergeVertically()
    {
        PixelBuffer a = Blank(300, 200);
        // Tile rows 0 and 1 merge; row 2 (y 128..191) is clean, so row 3 starts a new rectangle.
        IReadOnlyList<PixelRect> rects = DirtyRegion.Diff(a, With(a, (70, 1), (130, 70), (70, 70), (130, 1), (70, 199), (130, 199)));
        Assert.Equal([new PixelRect(64, 0, 128, 128), new PixelRect(64, 192, 128, 8)], rects);
        rects = DirtyRegion.Diff(a, With(a, (70, 1), (130, 1), (70, 100), (130, 100), (70, 150), (130, 150), (70, 199), (130, 199)));
        Assert.Equal([new PixelRect(64, 0, 128, 200)], rects);
    }

    [Fact]
    public void SeparateChangesStaySeparate()
    {
        PixelBuffer a = Blank(300, 200);
        IReadOnlyList<PixelRect> rects = DirtyRegion.Diff(a, With(a, (1, 1), (290, 190)));
        Assert.Equal([new PixelRect(0, 0, 64, 64), new PixelRect(256, 128, 44, 64)], rects);
    }

    [Fact]
    public void CropCopiesRows()
    {
        var buffer = new PixelBuffer(3, 2, Enumerable.Range(0, 24).Select(i => (byte)i).ToArray());
        Assert.Equal(new byte[] { 4, 5, 6, 7, 8, 9, 10, 11, 16, 17, 18, 19, 20, 21, 22, 23 }, buffer.Crop(new PixelRect(1, 0, 2, 2)));
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Crop(new PixelRect(2, 0, 2, 1)));
    }
}
