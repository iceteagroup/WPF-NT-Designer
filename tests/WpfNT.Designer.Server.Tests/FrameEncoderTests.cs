// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using K4os.Compression.LZ4;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Protocol.Frames;
using WpfNT.Designer.Server.Streaming;

namespace WpfNT.Designer.Server.Tests;

public sealed class FrameEncoderTests
{
    private static readonly FrameHeader Header = new() { DocumentId = 1, FrameSeq = 1, Scale = 1, ViewportWidth = 96, ViewportHeight = 64 };

    // Flat areas with a gradient band: compresses well, like a real surface.
    internal static PixelBuffer Synthetic()
    {
        byte[] pixels = new byte[96 * 64 * 4];
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 96; x++)
            {
                int i = ((y * 96) + x) * 4;
                bool band = y is >= 20 and < 30;
                pixels[i] = band ? (byte)(x * 2) : (byte)255;
                pixels[i + 1] = band ? (byte)(y * 4) : (byte)255;
                pixels[i + 2] = x < 48 ? (byte)255 : (byte)40;
                pixels[i + 3] = 255;
            }
        }

        return new PixelBuffer(96, 64, pixels);
    }

    private static readonly PixelRect[] Rects = [new(0, 0, 64, 64), new(64, 16, 32, 32)];

    [Fact]
    public void CompressibleFramesUseLz4AndDecodeExactly()
    {
        PixelBuffer buffer = Synthetic();
        byte[] encoded = FrameEncoder.Encode(Header, buffer, Rects, allowCompression: true);
        Frame frame = FrameCodec.Decode(encoded);
        Assert.Equal(FrameCompression.Lz4, frame.Header.Compression);
        for (int i = 0; i < Rects.Length; i++)
        {
            byte[] raw = new byte[Rects[i].Area * 4];
            Assert.Equal(raw.Length, LZ4Codec.Decode(frame.Rects[i].Payload.Span, raw));
            Assert.Equal(buffer.Crop(Rects[i]), raw);
        }

        // The TypeScript decoder must produce the same pixels (shared/protocol-ts/test/lz4.test.ts).
        Golden.Check("frames/lz4-two-rects.bin", encoded);
        Golden.Check("frames/lz4-two-rects.raw", Rects.SelectMany(buffer.Crop).ToArray());
    }

    [Fact]
    public void IncompressibleFramesAreSentRaw()
    {
        byte[] noise = new byte[96 * 64 * 4];
        new Random(42).NextBytes(noise);
        Frame frame = FrameCodec.Decode(FrameEncoder.Encode(Header, new PixelBuffer(96, 64, noise), Rects, allowCompression: true));
        Assert.Equal(FrameCompression.None, frame.Header.Compression);
    }

    [Fact]
    public void CompressionCanBeTurnedOff()
    {
        Frame frame = FrameCodec.Decode(FrameEncoder.Encode(Header, Synthetic(), Rects, allowCompression: false));
        Assert.Equal(FrameCompression.None, frame.Header.Compression);
        Assert.Equal(Synthetic().Crop(Rects[1]), frame.Rects[1].Payload.ToArray());
    }
}
