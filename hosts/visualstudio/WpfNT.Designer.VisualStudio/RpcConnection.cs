// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace WpfNT.Designer.VisualStudio;

/// <summary>
/// The extension's own JSON-RPC connection to the designer server (text only; it opens no surface, so it gets no
/// frames), used to keep the Visual Studio text buffer in sync with a document the designer page opened.
/// </summary>
internal sealed class RpcConnection : IDisposable
{
    private readonly ClientWebSocket socket = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JToken?>> pending = new();
    private readonly ConcurrentDictionary<string, List<Action<JObject>>> handlers = new();
    private readonly ConcurrentDictionary<string, Func<JObject, Task<JToken>>> requestHandlers = new();
    private readonly SemaphoreSlim sendLock = new(1, 1);
    private readonly CancellationTokenSource closing = new();
    private int nextId;

    /// <summary>
    /// Connects and initializes the session. With <paramref name="hostEditsFiles"/> (the buffer sync's connection only,
    /// Phase 16g) the server sends it <c>host/readFile</c> and <c>host/editFile</c>.
    /// </summary>
    public static async Task<RpcConnection> ConnectAsync(int port, string token, bool dark, bool hostEditsFiles = false)
    {
        var connection = new RpcConnection();
        await connection.socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws?token={Uri.EscapeDataString(token)}"), CancellationToken.None).ConfigureAwait(false);
        _ = connection.ReceiveLoopAsync();
        await connection.RequestAsync("session/initialize", new JObject
        {
            ["protocolVersion"] = 1,
            ["dpr"] = 1,
            ["theme"] = dark ? "dark" : "light",
            ["host"] = "vs",
            ["hostEditsFiles"] = hostEditsFiles,
        }).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Sends a notification (no answer; Phase 16r's <c>log/subscribe</c>).</summary>
    public Task NotifyAsync(string method, JObject parameters) =>
        SendAsync(new JObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

    public void On(string method, Action<JObject> handler) =>
        handlers.GetOrAdd(method, _ => []).Add(handler);

    /// <summary>Answers a server request (Phase 16g) with the handler's result, or its exception as an error.</summary>
    public void OnRequest(string method, Func<JObject, Task<JToken>> handler) => requestHandlers[method] = handler;

    public async Task<JToken?> RequestAsync(string method, JObject parameters)
    {
        int id = Interlocked.Increment(ref nextId);
        var completion = new TaskCompletionSource<JToken?>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = completion;
        await SendAsync(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }).ConfigureAwait(false);
        return await completion.Task.ConfigureAwait(false);
    }

    private async Task SendAsync(JObject message)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(message.ToString(Newtonsoft.Json.Formatting.None));
        await sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, closing.Token).ConfigureAwait(false);
        }
        finally
        {
            sendLock.Release();
        }
    }

    // A server request (Phase 16g): answered off the receive loop, so the loop keeps reading meanwhile.
    private async Task AnswerAsync(JToken id, string method, JObject parameters)
    {
        JObject reply;
        if (!requestHandlers.TryGetValue(method, out Func<JObject, Task<JToken>>? handler))
        {
            reply = new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JObject { ["code"] = -32601, ["message"] = $"The extension does not answer '{method}'." } };
        }
        else
        {
            try
            {
                reply = new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = await handler(parameters).ConfigureAwait(false) };
            }
            catch (Exception e)
            {
                reply = new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JObject { ["code"] = -32603, ["message"] = e.Message } };
            }
        }

        try
        {
            await SendAsync(reply).ConfigureAwait(false);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        closing.Cancel();
        socket.Dispose();
    }

    private async Task ReceiveLoopAsync()
    {
        byte[] buffer = new byte[64 * 1024];
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), closing.Token).ConfigureAwait(false);
                    await message.WriteAsync(buffer, 0, result.Count).ConfigureAwait(false);
                }
                while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    Dispatch(Encoding.UTF8.GetString(message.ToArray()));
                }
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            foreach (TaskCompletionSource<JToken?> p in pending.Values)
            {
                p.TrySetException(new InvalidOperationException("The designer server closed the connection."));
            }
        }
    }

    private void Dispatch(string text)
    {
        JObject message;
        try
        {
            message = JObject.Parse(text);
        }
        catch (Newtonsoft.Json.JsonException)
        {
            return;
        }

        if (message["method"]?.Value<string>() is { } requested && message["id"] is { Type: not JTokenType.Null } requestId)
        {
            _ = AnswerAsync(requestId, requested, message["params"] as JObject ?? []);
            return;
        }

        if (message["method"]?.Value<string>() is { } method)
        {
            if (handlers.TryGetValue(method, out List<Action<JObject>>? list))
            {
                foreach (Action<JObject> handler in list)
                {
                    handler(message["params"] as JObject ?? []);
                }
            }

            return;
        }

        if (message["id"]?.Value<int?>() is { } id && pending.TryRemove(id, out TaskCompletionSource<JToken?>? completion))
        {
            if (message["error"] is JObject error)
            {
                completion.TrySetException(new InvalidOperationException(error["message"]?.Value<string>() ?? "Designer server error."));
            }
            else
            {
                completion.TrySetResult(message["result"]);
            }
        }
    }
}
