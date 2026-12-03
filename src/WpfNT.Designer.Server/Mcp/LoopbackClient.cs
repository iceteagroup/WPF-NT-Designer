// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ModelContextProtocol;
using WpfNT.Designer.Protocol;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Server.Mcp;

/// <summary>
/// The MCP endpoint's own designer session (Phase 14): a client of the designer protocol connected to a
/// <see cref="Rpc.DesignerSession"/> over an in-memory WebSocket, so every MCP write is the same request a designer
/// page or panel sends, with the same validation, undo step and notifications to the other clients. Requests are
/// answered one at a time; notifications and frames are ignored.
/// </summary>
internal sealed class LoopbackClient : IAsyncDisposable
{
    private readonly WebSocket socket;
    private readonly Task session;
    private readonly Task receiver;
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> pending = new();
    private readonly SemaphoreSlim sendLock = new(1, 1);
    private long nextId;

    private LoopbackClient(WebSocket socket, Func<WebSocket, CancellationToken, Task> runSession, WebSocket serverSide)
    {
        this.socket = socket;
        session = runSession(serverSide, stop.Token);
        receiver = ReceiveAsync();
    }

    /// <summary>Connects a new session and initializes it.</summary>
    public static async Task<LoopbackClient> ConnectAsync(Func<WebSocket, CancellationToken, Task> runSession, CancellationToken cancellationToken)
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        WebSocket serverSide = WebSocket.CreateFromStream(new DuplexPipeStream(toServer.Reader, toClient.Writer), new WebSocketCreationOptions { IsServer = true });
        WebSocket clientSide = WebSocket.CreateFromStream(new DuplexPipeStream(toClient.Reader, toServer.Writer), new WebSocketCreationOptions { IsServer = false });
        var client = new LoopbackClient(clientSide, runSession, serverSide);
        await client.RequestAsync(
            "session/initialize",
            new InitializeParams { ProtocolVersion = ProtocolInfo.Version, Dpr = 1, Theme = ThemeKind.Light, Host = HostKind.Standalone },
            ProtocolJsonContext.Default.InitializeParams,
            cancellationToken);
        return client;
    }

    /// <summary>Sends a request and returns its result; a protocol error becomes an <see cref="McpException"/> with its message.</summary>
    public async Task<JsonElement> RequestAsync<T>(string method, T parameters, JsonTypeInfo<T> type, CancellationToken cancellationToken)
    {
        long id = Interlocked.Increment(ref nextId);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = answer;
        byte[] message = JsonSerializer.SerializeToUtf8Bytes(new
        {
            jsonrpc = "2.0",
            id,
            method,
            @params = JsonSerializer.SerializeToElement(parameters, type),
        });
        await sendLock.WaitAsync(cancellationToken);
        try
        {
            await socket.SendAsync(message, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
        }
        finally
        {
            sendLock.Release();
        }

        using CancellationTokenRegistration registration = cancellationToken.Register(() => answer.TrySetCanceled(cancellationToken));
        return await answer.Task;
    }

    /// <summary>Sends a request and reads its result as a protocol type.</summary>
    public async Task<TResult> RequestAsync<T, TResult>(string method, T parameters, JsonTypeInfo<T> type, JsonTypeInfo<TResult> resultType, CancellationToken cancellationToken) =>
        (await RequestAsync(method, parameters, type, cancellationToken)).Deserialize(resultType)!;

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        try
        {
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "MCP endpoint stopped.", CancellationToken.None);
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
        }

        await Task.WhenAny(Task.WhenAll(session, receiver), Task.Delay(TimeSpan.FromSeconds(5)));
        socket.Dispose();

        // The token source is not disposed: the session's last steps may still read its token.
    }

    private async Task ReceiveAsync()
    {
        var buffer = new ArrayBufferWriter<byte>(64 * 1024);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                buffer.ResetWrittenCount();
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer.GetMemory(64 * 1024), stop.Token);
                    buffer.Advance(result.Count);
                }
                while (!result.EndOfMessage && result.MessageType != WebSocketMessageType.Close);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                if (result.MessageType != WebSocketMessageType.Text)
                {
                    continue; // Frames: the MCP endpoint renders on demand instead.
                }

                using JsonDocument json = JsonDocument.Parse(buffer.WrittenMemory);
                JsonElement root = json.RootElement;
                if (!root.TryGetProperty("id", out JsonElement idElement) || idElement.ValueKind != JsonValueKind.Number || !pending.TryRemove(idElement.GetInt64(), out TaskCompletionSource<JsonElement>? answer))
                {
                    continue; // A notification (sourceChanged, selection/changed, …).
                }

                if (root.TryGetProperty("error", out JsonElement error))
                {
                    answer.TrySetException(new McpException(error.TryGetProperty("message", out JsonElement m) ? m.GetString() ?? "The designer refused the request." : "The designer refused the request."));
                }
                else
                {
                    answer.TrySetResult(root.GetProperty("result").Clone());
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
        }
        finally
        {
            foreach (TaskCompletionSource<JsonElement> answer in pending.Values)
            {
                answer.TrySetException(new McpException("The designer session closed."));
            }
        }
    }

    // One direction of an in-memory duplex stream for WebSocket.CreateFromStream.
    private sealed class DuplexPipeStream(PipeReader reader, PipeWriter writer) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            ReadResult result = await reader.ReadAsync(cancellationToken);
            ReadOnlySequence<byte> data = result.Buffer;
            int count = (int)Math.Min(data.Length, destination.Length);
            data.Slice(0, count).CopyTo(destination.Span);
            reader.AdvanceTo(data.GetPosition(count));
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
        {
            await writer.WriteAsync(source, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer, offset, count).GetAwaiter().GetResult();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                reader.Complete();
                writer.Complete();
            }

            base.Dispose(disposing);
        }
    }
}
