// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Buffers;
using K4os.Compression.LZ4;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Protocol.Frames;

namespace WpfNT.Designer.Server.Streaming;

/// <summary>
/// Turns dirty rectangles of a render into a binary frame. Payloads are LZ4 block-compressed when that saves at
/// least 10% overall (designer surfaces are mostly flat colour, so it usually does); otherwise they are sent raw.
/// </summary>
internal static class FrameEncoder
{
    /// <summary>Encodes a frame.</summary>
    /// <param name="header">The header; <see cref="FrameHeader.Compression"/> is chosen here.</param>
    /// <param name="buffer">The render.</param>
    /// <param name="rects">The rectangles to send, inside <paramref name="buffer"/>.</param>
    /// <param name="allowCompression">Whether LZ4 may be used.</param>
    /// <returns>The frame bytes.</returns>
    public static byte[] Encode(FrameHeader header, PixelBuffer buffer, IReadOnlyList<PixelRect> rects, bool allowCompression)
    {
        // A rectangle covering the whole buffer is the buffer itself: no copy.
        var raw = new ReadOnlyMemory<byte>[rects.Count];
        long rawTotal = 0;
        for (int i = 0; i < rects.Count; i++)
        {
            PixelRect r = rects[i];
            raw[i] = r == new PixelRect(0, 0, buffer.Width, buffer.Height) ? buffer.Pixels : buffer.Crop(r);
            rawTotal += raw[i].Length;
        }

        var rented = new List<byte[]>();
        try
        {
            ReadOnlyMemory<byte>[] payloads = raw;
            FrameCompression compression = FrameCompression.None;
            if (allowCompression && rawTotal > 0)
            {
                var compressed = new ReadOnlyMemory<byte>[raw.Length];
                long compressedTotal = 0;
                for (int i = 0; i < raw.Length; i++)
                {
                    byte[] target = ArrayPool<byte>.Shared.Rent(LZ4Codec.MaximumOutputSize(raw[i].Length));
                    rented.Add(target);
                    int length = LZ4Codec.Encode(raw[i].Span, target, LZ4Level.L00_FAST);
                    compressed[i] = target.AsMemory(0, length);
                    compressedTotal += length;
                }

                if (compressedTotal < rawTotal * 0.9)
                {
                    payloads = compressed;
                    compression = FrameCompression.Lz4;
                }
            }

            var frameRects = new FrameRect[rects.Count];
            for (int i = 0; i < rects.Count; i++)
            {
                PixelRect r = rects[i];
                frameRects[i] = new FrameRect(r.X, r.Y, r.Width, r.Height, payloads[i]);
            }

            return FrameCodec.Encode(header with { Compression = compression }, frameRects);
        }
        finally
        {
            foreach (byte[] array in rented)
            {
                ArrayPool<byte>.Shared.Return(array);
            }
        }
    }
}
