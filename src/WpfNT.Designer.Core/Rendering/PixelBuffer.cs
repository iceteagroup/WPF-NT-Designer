// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Core.Rendering;

/// <summary>A rectangle in device pixels.</summary>
/// <param name="X">Left edge.</param>
/// <param name="Y">Top edge.</param>
/// <param name="Width">Width.</param>
/// <param name="Height">Height.</param>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    /// <summary>Gets the number of pixels.</summary>
    public long Area => (long)Width * Height;
}

/// <summary>Pixels in BGRA8 premultiplied order, rows top to bottom, stride <c>Width * 4</c>.</summary>
public sealed class PixelBuffer
{
    /// <summary>Initializes a new instance of the <see cref="PixelBuffer"/> class.</summary>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    /// <param name="pixels">The pixels (<c>width * height * 4</c> bytes).</param>
    public PixelBuffer(int width, int height, byte[] pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        if (pixels.Length != (long)width * height * 4)
        {
            throw new ArgumentException($"A {width}x{height} buffer needs {(long)width * height * 4} bytes; got {pixels.Length}.", nameof(pixels));
        }

        Width = width;
        Height = height;
        Pixels = pixels;
    }

    /// <summary>Gets the width.</summary>
    public int Width { get; }

    /// <summary>Gets the height.</summary>
    public int Height { get; }

    /// <summary>Gets the pixels.</summary>
    public byte[] Pixels { get; }

    /// <summary>Gets the bytes per row.</summary>
    public int Stride => Width * 4;

    /// <summary>Copies a rectangle out of the buffer.</summary>
    /// <param name="rect">The rectangle, inside the buffer.</param>
    /// <returns>The rectangle's pixels, stride <c>rect.Width * 4</c>.</returns>
    public byte[] Crop(PixelRect rect)
    {
        if (rect.X < 0 || rect.Y < 0 || rect.Width < 0 || rect.Height < 0 || rect.X + rect.Width > Width || rect.Y + rect.Height > Height)
        {
            throw new ArgumentOutOfRangeException(nameof(rect), $"{rect} is outside the {Width}x{Height} buffer.");
        }

        byte[] result = new byte[rect.Area * 4];
        int rowBytes = rect.Width * 4;
        for (int row = 0; row < rect.Height; row++)
        {
            Buffer.BlockCopy(Pixels, ((rect.Y + row) * Stride) + (rect.X * 4), result, row * rowBytes, rowBytes);
        }

        return result;
    }
}
