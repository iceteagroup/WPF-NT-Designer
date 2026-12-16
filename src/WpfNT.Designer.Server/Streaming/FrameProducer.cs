// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Protocol.Frames;

namespace WpfNT.Designer.Server.Streaming;

/// <summary>
/// Turns successive renders of one document into frames: a full frame when asked, on the first render or when the
/// viewport changed, otherwise only the dirty tiles against the previous render. Runs in the surface host,
/// next to the renderer, so only encoded frames cross the process boundary. The frame's sequence number
/// is left 0 for the server's <see cref="FrameStreamer"/> to assign. Compression is chosen per frame: the designer's
/// stream and an agent's render (MCP, which reads raw pixels) take turns on the same producer.
/// </summary>
internal sealed class FrameProducer(uint documentId)
{
    private PixelBuffer? last;
    private PixelBuffer? spare;
    private RenderViewport? lastViewport;

    /// <summary>
    /// Gets a buffer to render the next frame into: the one before the last render, reused when the size still
    /// matches (two buffers alternate, so the last render stays intact for the diff).
    /// </summary>
    public PixelBuffer? Spare => spare;

    /// <summary>Produces the frame for a new render, or null when nothing changed; LZ4 only when allowed (and smaller).</summary>
    public byte[]? Produce(PixelBuffer buffer, RenderViewport viewport, bool forceFull, bool allowCompression)
    {
        bool full = forceFull || last is null || !Equals(viewport, lastViewport);
        IReadOnlyList<PixelRect> rects = full
            ? [new PixelRect(0, 0, buffer.Width, buffer.Height)]
            : DirtyRegion.Diff(last, buffer);
        spare = ReferenceEquals(last, buffer) ? null : last;
        last = buffer;
        lastViewport = viewport;
        if (rects.Count == 0)
        {
            return null;
        }

        var header = new FrameHeader
        {
            Flags = full ? FrameFlags.FullFrame : FrameFlags.None,
            DocumentId = documentId,
            FrameSeq = 0,
            Scale = (float)viewport.Scale,
            ViewportX = viewport.DeviceX,
            ViewportY = viewport.DeviceY,
            ViewportWidth = buffer.Width,
            ViewportHeight = buffer.Height,
        };
        return FrameEncoder.Encode(header, buffer, rects, allowCompression);
    }
}
