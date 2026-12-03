// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Core.Rendering;

/// <summary>
/// Finds the parts of a frame that changed, by comparing two renders tile by tile. Dirty tiles are merged into
/// horizontal runs per tile row, and runs with the same columns in consecutive rows are merged into one rectangle,
/// so typical edits produce a handful of rectangles.
/// </summary>
public static class DirtyRegion
{
    /// <summary>The default tile size in device pixels.</summary>
    public const int DefaultTileSize = 64;

    /// <summary>Compares two renders of the same viewport.</summary>
    /// <param name="previous">The previously sent render, or null.</param>
    /// <param name="next">The new render.</param>
    /// <param name="tileSize">The tile size.</param>
    /// <returns>The changed rectangles (the whole buffer when the sizes differ or there is no previous render).</returns>
    public static IReadOnlyList<PixelRect> Diff(PixelBuffer? previous, PixelBuffer next, int tileSize = DefaultTileSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(tileSize, 1);
        if (previous is null || previous.Width != next.Width || previous.Height != next.Height)
        {
            return next.Width == 0 || next.Height == 0 ? [] : [new PixelRect(0, 0, next.Width, next.Height)];
        }

        int columns = (next.Width + tileSize - 1) / tileSize;
        int rows = (next.Height + tileSize - 1) / tileSize;
        var result = new List<PixelRect>();
        var open = new Dictionary<(int X, int Width), int>(); // run → index in result, for runs that ended on the previous tile row
        for (int row = 0; row < rows; row++)
        {
            int y = row * tileSize;
            int height = Math.Min(tileSize, next.Height - y);
            var current = new Dictionary<(int X, int Width), int>();
            int column = 0;
            while (column < columns)
            {
                if (!TileDiffers(previous, next, column * tileSize, y, tileSize, height))
                {
                    column++;
                    continue;
                }

                int start = column;
                while (column < columns && TileDiffers(previous, next, column * tileSize, y, tileSize, height))
                {
                    column++;
                }

                int x = start * tileSize;
                int width = Math.Min(column * tileSize, next.Width) - x;
                if (open.TryGetValue((x, width), out int index))
                {
                    PixelRect above = result[index];
                    result[index] = above with { Height = above.Height + height };
                    current[(x, width)] = index;
                }
                else
                {
                    current[(x, width)] = result.Count;
                    result.Add(new PixelRect(x, y, width, height));
                }
            }

            open = current;
        }

        return result;
    }

    private static bool TileDiffers(PixelBuffer a, PixelBuffer b, int x, int y, int tileSize, int height)
    {
        int width = Math.Min(tileSize, b.Width - x);
        int rowBytes = width * 4;
        for (int row = 0; row < height; row++)
        {
            int offset = ((y + row) * b.Stride) + (x * 4);
            if (!a.Pixels.AsSpan(offset, rowBytes).SequenceEqual(b.Pixels.AsSpan(offset, rowBytes)))
            {
                return true;
            }
        }

        return false;
    }
}
