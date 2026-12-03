// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Buffers.Binary;

namespace WpfNT.Designer.Protocol.Frames;

/// <summary>
/// Encodes and decodes binary frames:
/// <code>
/// u32 magic 'NTFR'  u16 version  u16 flags  u32 documentId  u32 frameSeq  f32 scale
/// i32 viewportX, viewportY, viewportW, viewportH  u16 rectCount  u8 compression  u8 reserved
/// repeat rectCount: i32 x, y, w, h  u32 payloadLength  payload
/// </code>
/// </summary>
public static class FrameCodec
{
    /// <summary>The frame format version.</summary>
    public const ushort Version = 1;

    /// <summary>The size of the frame header in bytes.</summary>
    public const int HeaderSize = 40;

    /// <summary>The size of a rectangle header in bytes.</summary>
    public const int RectHeaderSize = 20;

    /// <summary>The magic bytes, ASCII <c>NTFR</c>.</summary>
    public static ReadOnlySpan<byte> Magic => "NTFR"u8;

    /// <summary>Encodes a frame.</summary>
    /// <param name="header">The header.</param>
    /// <param name="rects">The rectangles (at most 65535).</param>
    /// <returns>The encoded frame.</returns>
    public static byte[] Encode(FrameHeader header, IReadOnlyList<FrameRect> rects)
    {
        if (rects.Count > ushort.MaxValue)
        {
            throw new ArgumentException($"A frame holds at most {ushort.MaxValue} rectangles.", nameof(rects));
        }

        int size = HeaderSize;
        foreach (FrameRect rect in rects)
        {
            Validate(rect.Width, rect.Height, rect.Payload.Length, header.Compression);
            size = checked(size + RectHeaderSize + rect.Payload.Length);
        }

        byte[] buffer = new byte[size];
        Span<byte> s = buffer;
        Magic.CopyTo(s);
        BinaryPrimitives.WriteUInt16LittleEndian(s[4..], Version);
        BinaryPrimitives.WriteUInt16LittleEndian(s[6..], (ushort)header.Flags);
        BinaryPrimitives.WriteUInt32LittleEndian(s[8..], header.DocumentId);
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..], header.FrameSeq);
        BinaryPrimitives.WriteSingleLittleEndian(s[16..], header.Scale);
        BinaryPrimitives.WriteInt32LittleEndian(s[20..], header.ViewportX);
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], header.ViewportY);
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], header.ViewportWidth);
        BinaryPrimitives.WriteInt32LittleEndian(s[32..], header.ViewportHeight);
        BinaryPrimitives.WriteUInt16LittleEndian(s[36..], (ushort)rects.Count);
        s[38] = (byte)header.Compression;
        s[39] = 0;

        int offset = HeaderSize;
        foreach (FrameRect rect in rects)
        {
            BinaryPrimitives.WriteInt32LittleEndian(s[offset..], rect.X);
            BinaryPrimitives.WriteInt32LittleEndian(s[(offset + 4)..], rect.Y);
            BinaryPrimitives.WriteInt32LittleEndian(s[(offset + 8)..], rect.Width);
            BinaryPrimitives.WriteInt32LittleEndian(s[(offset + 12)..], rect.Height);
            BinaryPrimitives.WriteUInt32LittleEndian(s[(offset + 16)..], (uint)rect.Payload.Length);
            rect.Payload.Span.CopyTo(s[(offset + RectHeaderSize)..]);
            offset += RectHeaderSize + rect.Payload.Length;
        }

        return buffer;
    }

    /// <summary>Decodes a frame. Payloads refer to <paramref name="data"/> without copying.</summary>
    /// <param name="data">The encoded frame.</param>
    /// <returns>The decoded frame.</returns>
    /// <exception cref="FrameFormatException">The data is not a valid frame.</exception>
    public static Frame Decode(ReadOnlyMemory<byte> data)
    {
        ReadOnlySpan<byte> s = data.Span;
        if (s.Length < HeaderSize)
        {
            throw new FrameFormatException($"A frame is at least {HeaderSize} bytes; got {s.Length}.");
        }

        if (!s[..4].SequenceEqual(Magic))
        {
            throw new FrameFormatException("The frame does not start with 'NTFR'.");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(s[4..]);
        if (version != Version)
        {
            throw new FrameFormatException($"Unsupported frame version {version}; expected {Version}.");
        }

        var compression = (FrameCompression)s[38];
        if (compression is not (FrameCompression.None or FrameCompression.Lz4))
        {
            throw new FrameFormatException($"Unknown frame compression {s[38]}.");
        }

        var header = new FrameHeader
        {
            Flags = (FrameFlags)BinaryPrimitives.ReadUInt16LittleEndian(s[6..]),
            DocumentId = BinaryPrimitives.ReadUInt32LittleEndian(s[8..]),
            FrameSeq = BinaryPrimitives.ReadUInt32LittleEndian(s[12..]),
            Scale = BinaryPrimitives.ReadSingleLittleEndian(s[16..]),
            ViewportX = BinaryPrimitives.ReadInt32LittleEndian(s[20..]),
            ViewportY = BinaryPrimitives.ReadInt32LittleEndian(s[24..]),
            ViewportWidth = BinaryPrimitives.ReadInt32LittleEndian(s[28..]),
            ViewportHeight = BinaryPrimitives.ReadInt32LittleEndian(s[32..]),
            Compression = compression,
        };

        int count = BinaryPrimitives.ReadUInt16LittleEndian(s[36..]);
        var rects = new FrameRect[count];
        int offset = HeaderSize;
        for (int i = 0; i < count; i++)
        {
            if (s.Length - offset < RectHeaderSize)
            {
                throw new FrameFormatException($"Rectangle {i} is truncated.");
            }

            int x = BinaryPrimitives.ReadInt32LittleEndian(s[offset..]);
            int y = BinaryPrimitives.ReadInt32LittleEndian(s[(offset + 4)..]);
            int w = BinaryPrimitives.ReadInt32LittleEndian(s[(offset + 8)..]);
            int h = BinaryPrimitives.ReadInt32LittleEndian(s[(offset + 12)..]);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(s[(offset + 16)..]);
            offset += RectHeaderSize;
            if (length > (uint)(s.Length - offset))
            {
                throw new FrameFormatException($"Rectangle {i} payload ({length} bytes) runs past the end of the frame.");
            }

            Validate(w, h, (int)length, compression);
            rects[i] = new FrameRect(x, y, w, h, data.Slice(offset, (int)length));
            offset += (int)length;
        }

        if (offset != s.Length)
        {
            throw new FrameFormatException($"{s.Length - offset} unexpected bytes after the last rectangle.");
        }

        return new Frame(header, rects);
    }

    private static void Validate(int width, int height, int payloadLength, FrameCompression compression)
    {
        if (width < 0 || height < 0)
        {
            throw new FrameFormatException($"Rectangle size {width}x{height} is negative.");
        }

        if (compression == FrameCompression.None && (long)width * height * 4 != payloadLength)
        {
            throw new FrameFormatException($"An uncompressed {width}x{height} rectangle needs {(long)width * height * 4} bytes; got {payloadLength}.");
        }
    }
}
