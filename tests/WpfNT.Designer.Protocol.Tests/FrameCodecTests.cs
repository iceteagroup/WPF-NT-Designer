// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Protocol.Frames;

namespace WpfNT.Designer.Protocol.Tests;

public sealed class FrameCodecTests
{
    // Shared with shared/protocol-ts/test/frames.test.ts through the golden file frames/two-rects.bin.
    internal static readonly FrameHeader SampleHeader = new()
    {
        Flags = FrameFlags.FullFrame | FrameFlags.Preview,
        DocumentId = 3,
        FrameSeq = 0x01020304,
        Scale = 1.5f,
        ViewportX = -10,
        ViewportY = 20,
        ViewportWidth = 1920,
        ViewportHeight = 1080,
        Compression = FrameCompression.None,
    };

    internal static FrameRect[] SampleRects() =>
    [
        new FrameRect(5, 6, 2, 1, new byte[] { 1, 2, 3, 255, 4, 5, 6, 128 }),
        new FrameRect(-1, 0, 1, 2, new byte[] { 9, 8, 7, 255, 0, 0, 0, 0 }),
    ];

    [Fact]
    public void GoldenFrame()
    {
        byte[] encoded = FrameCodec.Encode(SampleHeader, SampleRects());
        Assert.Equal(FrameCodec.HeaderSize + (2 * (FrameCodec.RectHeaderSize + 8)), encoded.Length);
        Golden.Check("frames/two-rects.bin", encoded);
    }

    [Fact]
    public void RoundTrips()
    {
        byte[] encoded = FrameCodec.Encode(SampleHeader, SampleRects());
        Frame frame = FrameCodec.Decode(encoded);
        Assert.Equal(SampleHeader, frame.Header);
        Assert.Equal(2, frame.Rects.Count);
        Assert.Equal((5, 6, 2, 1), (frame.Rects[0].X, frame.Rects[0].Y, frame.Rects[0].Width, frame.Rects[0].Height));
        Assert.Equal(SampleRects()[1].Payload.ToArray(), frame.Rects[1].Payload.ToArray());
        Assert.Equal(encoded, FrameCodec.Encode(frame.Header, frame.Rects));
    }

    [Fact]
    public void HeaderStartsWithMagicAndIsLittleEndian()
    {
        byte[] encoded = FrameCodec.Encode(SampleHeader, []);
        Assert.Equal("NTFR"u8.ToArray(), encoded[..4]);
        Assert.Equal(new byte[] { 1, 0 }, encoded[4..6]);           // version
        Assert.Equal(new byte[] { 4, 3, 2, 1 }, encoded[12..16]);   // frameSeq 0x01020304
    }

    [Fact]
    public void RejectsBadFrames()
    {
        byte[] good = FrameCodec.Encode(SampleHeader, SampleRects());

        Assert.Throws<FrameFormatException>(() => FrameCodec.Decode(good.AsMemory(0, 10)));
        byte[] badMagic = (byte[])good.Clone();
        badMagic[0] = (byte)'X';
        Assert.Throws<FrameFormatException>(() => FrameCodec.Decode(badMagic));
        byte[] badVersion = (byte[])good.Clone();
        badVersion[4] = 9;
        Assert.Throws<FrameFormatException>(() => FrameCodec.Decode(badVersion));
        Assert.Throws<FrameFormatException>(() => FrameCodec.Decode(good.AsMemory(0, good.Length - 1)));
        Assert.Throws<FrameFormatException>(() => FrameCodec.Decode(good.Concat(new byte[] { 0 }).ToArray()));
        Assert.Throws<FrameFormatException>(() => FrameCodec.Encode(SampleHeader, [new FrameRect(0, 0, 2, 2, new byte[3])]));
    }
}
