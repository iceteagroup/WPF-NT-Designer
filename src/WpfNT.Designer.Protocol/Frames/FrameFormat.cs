// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Protocol.Frames;

/// <summary>Flags in the frame header.</summary>
[Flags]
public enum FrameFlags : ushort
{
    /// <summary>No flags: the rectangles update part of the last frame.</summary>
    None = 0,

    /// <summary>The rectangles cover the whole viewport.</summary>
    FullFrame = 1 << 0,

    /// <summary>The frame is a drag preview bitmap (see <c>drag/begin</c>).</summary>
    Preview = 1 << 1,

    /// <summary>
    /// The frame is the server-rendered glyph layer (custom adorners), drawn above the surface and below the client's
    /// glyphs. It is always a full frame with sequence 0 and is not acknowledged; a frame without rectangles clears it.
    /// </summary>
    GlyphLayer = 1 << 2,
}

/// <summary>Pixel payload compression.</summary>
public enum FrameCompression : byte
{
    /// <summary>Raw BGRA8 premultiplied, <c>w * h * 4</c> bytes.</summary>
    None = 0,

    /// <summary>LZ4 block-compressed BGRA8 premultiplied.</summary>
    Lz4 = 1,
}

/// <summary>The frame header. All integers little-endian.</summary>
public readonly record struct FrameHeader
{
    /// <summary>Gets the header flags.</summary>
    public FrameFlags Flags { get; init; }

    /// <summary>Gets the document the frame belongs to.</summary>
    public uint DocumentId { get; init; }

    /// <summary>Gets the frame sequence number, acknowledged with <c>frame/ack</c>.</summary>
    public uint FrameSeq { get; init; }

    /// <summary>Gets the render scale, <c>zoom * dpr</c>.</summary>
    public float Scale { get; init; }

    /// <summary>Gets the viewport left edge in device pixels.</summary>
    public int ViewportX { get; init; }

    /// <summary>Gets the viewport top edge in device pixels.</summary>
    public int ViewportY { get; init; }

    /// <summary>Gets the viewport width in device pixels.</summary>
    public int ViewportWidth { get; init; }

    /// <summary>Gets the viewport height in device pixels.</summary>
    public int ViewportHeight { get; init; }

    /// <summary>Gets the payload compression.</summary>
    public FrameCompression Compression { get; init; }
}

/// <summary>One dirty rectangle of a frame, in device pixels.</summary>
/// <param name="X">Left edge.</param>
/// <param name="Y">Top edge.</param>
/// <param name="Width">Width.</param>
/// <param name="Height">Height.</param>
/// <param name="Payload">The pixel payload (BGRA8 premultiplied, possibly compressed).</param>
public sealed record FrameRect(int X, int Y, int Width, int Height, ReadOnlyMemory<byte> Payload);

/// <summary>A decoded frame.</summary>
/// <param name="Header">The header.</param>
/// <param name="Rects">The rectangles.</param>
public sealed record Frame(FrameHeader Header, IReadOnlyList<FrameRect> Rects);

/// <summary>A frame that does not follow the format.</summary>
public sealed class FrameFormatException(string message) : Exception(message);
