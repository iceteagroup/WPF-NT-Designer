// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using Microsoft.Extensions.Logging.Abstractions;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Protocol.Frames;
using WpfNT.Designer.Server.Streaming;

namespace WpfNT.Designer.Server.Tests;

/// <summary>Back-pressure and dirty regions, with a fake renderer and a fake socket.</summary>
public sealed class FrameStreamerTests
{
    private readonly List<Frame> sent = [];
    private int renders;
    private byte shade = 10;

    // The producer is the real one (it runs in the surface host); only the renderer and the socket are fakes.
    private FrameStreamer Create()
    {
        var producer = new FrameProducer(7);
        return new FrameStreamer(
            7,
            (v, full) =>
            {
                Interlocked.Increment(ref renders);
                byte[] pixels = new byte[v.DeviceWidth * v.DeviceHeight * 4];
                Array.Fill(pixels, (byte)255);
                pixels[0] = shade; // the top-left pixel changes with "edits"
                return Task.FromResult(producer.Produce(new PixelBuffer(v.DeviceWidth, v.DeviceHeight, pixels), v, full, allowCompression: true));
            },
            bytes =>
            {
                lock (sent)
                {
                    sent.Add(FrameCodec.Decode(bytes));
                }

                return Task.CompletedTask;
            },
            NullLogger.Instance);
    }

    private static RenderViewport Viewport(double width) => new() { Zoom = 1, Dpr = 1, ScrollX = 0, ScrollY = 0, Width = width, Height = 100 };

    [Fact]
    public async Task ViewportChangeSendsAFullFrame()
    {
        FrameStreamer streamer = Create();
        streamer.SetViewport(Viewport(200));
        await streamer.Idle;
        Frame frame = Assert.Single(sent);
        Assert.Equal(FrameFlags.FullFrame, frame.Header.Flags);
        Assert.Equal((7u, 1u, 200, 100), (frame.Header.DocumentId, frame.Header.FrameSeq, frame.Header.ViewportWidth, frame.Header.ViewportHeight));
        Assert.Equal(new FrameRect(0, 0, 200, 100, frame.Rects[0].Payload), frame.Rects[0]);
    }

    [Fact]
    public async Task AtMostTwoFramesAreInFlight()
    {
        FrameStreamer streamer = Create();
        for (int width = 100; width <= 140; width += 10)
        {
            streamer.SetViewport(Viewport(width));
            await streamer.Idle;
        }

        Assert.Equal(2, sent.Count);
        Assert.Equal(FrameStreamer.MaxInFlight, streamer.InFlight);

        // An ack lets one more frame go, rendered from the latest state: no queue of stale frames.
        streamer.Ack(1);
        await streamer.Idle;
        Assert.Equal(3, sent.Count);
        Assert.Equal(140, sent[2].Header.ViewportWidth);
        Assert.Equal(3, renders);
    }

    [Fact]
    public async Task EditsSendOnlyDirtyTiles()
    {
        FrameStreamer streamer = Create();
        streamer.SetViewport(Viewport(300));
        await streamer.Idle;
        streamer.Ack(1);

        shade = 20;
        streamer.Invalidate();
        await streamer.Idle;
        Frame edit = sent[^1];
        Assert.Equal(FrameFlags.None, edit.Header.Flags);
        Assert.Equal((0, 0, 64, 64), (edit.Rects[0].X, edit.Rects[0].Y, edit.Rects[0].Width, edit.Rects[0].Height));
        Assert.Single(edit.Rects);
    }

    [Fact]
    public async Task UnchangedSurfacesSendNothing()
    {
        FrameStreamer streamer = Create();
        streamer.SetViewport(Viewport(300));
        await streamer.Idle;
        streamer.Invalidate();
        await streamer.Idle;
        Assert.Single(sent);
        Assert.Equal(2, renders);
    }

    [Fact]
    public async Task InvalidateCanForceAFullFrame()
    {
        FrameStreamer streamer = Create();
        streamer.SetViewport(Viewport(300));
        await streamer.Idle;
        streamer.Ack(1);
        streamer.Invalidate(full: true);
        await streamer.Idle;
        Assert.Equal(2, sent.Count);
        Assert.Equal(FrameFlags.FullFrame, sent[1].Header.Flags);
    }

    [Fact]
    public async Task SequenceNumbersAreAssignedByTheStreamer()
    {
        FrameStreamer streamer = Create();
        streamer.SetViewport(Viewport(100));
        await streamer.Idle;
        streamer.SetViewport(Viewport(110));
        await streamer.Idle;
        Assert.Equal([1u, 2u], sent.Select(f => f.Header.FrameSeq));
    }

    [Fact]
    public async Task UnknownAcksAndClosedStreamersAreIgnored()
    {
        FrameStreamer streamer = Create();
        streamer.Ack(99);
        streamer.Ack(-1);
        streamer.Close();
        streamer.SetViewport(Viewport(100));
        await streamer.Idle;
        Assert.Empty(sent);
    }
}
