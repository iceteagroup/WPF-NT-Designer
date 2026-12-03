// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Buffers.Binary;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using WpfNT.Designer.Core.Rendering;

namespace WpfNT.Designer.Server.Streaming;

/// <summary>
/// Flow control for the frames of one document. At most <see cref="MaxInFlight"/>
/// frames are unacknowledged; while the client is behind, changes accumulate and the next frame is produced from
/// the latest state against the last frame sent (<see cref="FrameProducer"/>), so a slow client gets fewer,
/// larger updates and never a queue. A viewport change always produces a full frame.
/// </summary>
internal sealed partial class FrameStreamer
{
    /// <summary>The largest number of frames sent but not acknowledged.</summary>
    public const int MaxInFlight = 2;

    private readonly uint documentId;
    private readonly Func<RenderViewport, bool, Task<byte[]?>> produce;
    private readonly Func<byte[], Task> send;
    private readonly ILogger logger;
    private readonly Lock gate = new();
    private readonly HashSet<uint> inFlight = [];

    private RenderViewport? viewport;
    private RenderViewport? lastSentViewport;
    private bool forceFull;
    private bool dirty;
    private bool pumping;
    private bool closed;
    private uint nextSeq = 1;
    private Task pump = Task.CompletedTask;

    /// <param name="documentId">The document id written into frames.</param>
    /// <param name="produce">Renders and encodes a frame for a viewport (full when the flag is set); null when nothing changed.</param>
    /// <param name="send">Sends a frame to the client.</param>
    /// <param name="logger">The logger.</param>
    public FrameStreamer(uint documentId, Func<RenderViewport, bool, Task<byte[]?>> produce, Func<byte[], Task> send, ILogger logger)
    {
        this.documentId = documentId;
        this.produce = produce;
        this.send = send;
        this.logger = logger;
    }

    /// <summary>Gets the number of frames sent and not yet acknowledged.</summary>
    public int InFlight
    {
        get
        {
            lock (gate)
            {
                return inFlight.Count;
            }
        }
    }

    /// <summary>Gets a task that completes when the streamer has nothing more it may send right now.</summary>
    public Task Idle
    {
        get
        {
            lock (gate)
            {
                return pump;
            }
        }
    }

    /// <summary>Gets the last viewport the client set, or null.</summary>
    public RenderViewport? Viewport
    {
        get
        {
            lock (gate)
            {
                return viewport;
            }
        }
    }

    /// <summary>Sets the viewport; the next frame is a full frame.</summary>
    public void SetViewport(RenderViewport value)
    {
        lock (gate)
        {
            viewport = value;
            dirty = true;
        }

        Kick();
    }

    /// <summary>Marks the surface as changed.</summary>
    /// <param name="full">Send a full frame (for example after the surface host was restarted).</param>
    public void Invalidate(bool full = false)
    {
        lock (gate)
        {
            dirty = true;
            forceFull |= full;
        }

        Kick();
    }

    /// <summary>Handles <c>frame/ack</c>. Unknown sequence numbers are ignored.</summary>
    public void Ack(long seq)
    {
        lock (gate)
        {
            if (seq is < 0 or > uint.MaxValue || !inFlight.Remove((uint)seq))
            {
                return;
            }
        }

        Kick();
    }

    /// <summary>Stops streaming.</summary>
    public void Close()
    {
        lock (gate)
        {
            closed = true;
        }
    }

    private void Kick()
    {
        lock (gate)
        {
            if (pumping || closed)
            {
                return;
            }

            pumping = true;
            pump = Task.Run(PumpAsync);
        }
    }

    private async Task PumpAsync()
    {
        while (true)
        {
            RenderViewport current;
            bool full;
            lock (gate)
            {
                if (closed || !dirty || viewport is null || inFlight.Count >= MaxInFlight)
                {
                    pumping = false;
                    return;
                }

                current = viewport;
                full = forceFull || !Equals(current, lastSentViewport);
                forceFull = false;
                dirty = false;
            }

            try
            {
                long start = Stopwatch.GetTimestamp();
                byte[]? frame = await produce(current, full);
                double produceMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (frame is null)
                {
                    continue;
                }

                uint seq;
                lock (gate)
                {
                    seq = nextSeq++;
                    inFlight.Add(seq);
                }

                // FrameProducer leaves the sequence number (offset 12) for the streamer.
                BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(12), seq);
                lastSentViewport = current;
                await send(frame);
                LogFrame(logger, documentId, seq, full, frame.Length, produceMs);
            }
            catch (Exception e)
            {
                LogFailed(logger, e, documentId);
                lock (gate)
                {
                    pumping = false;
                }

                return;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Document {DocumentId}: frame {Seq} (full {Full}, {Bytes} bytes), render and encode {Milliseconds:F1} ms.")]
    private static partial void LogFrame(ILogger logger, uint documentId, uint seq, bool full, int bytes, double milliseconds);

    [LoggerMessage(Level = LogLevel.Error, Message = "Document {DocumentId}: producing or sending a frame failed.")]
    private static partial void LogFailed(ILogger logger, Exception exception, uint documentId);
}
