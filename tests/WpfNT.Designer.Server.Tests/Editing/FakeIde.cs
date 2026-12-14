// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net.WebSockets;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// An IDE host's own connection (Phase 16g): declares <c>hostEditsFiles</c>, attaches to a document and answers the
/// server's <c>host/readFile</c> (from its buffers; null for a file it does not have open) and <c>host/editFile</c>
/// (recorded, answered as applied unless told otherwise) on a background loop.
/// </summary>
internal sealed class FakeIde : IDisposable
{
    private readonly TestClient client;
    private readonly Dictionary<string, string> buffers;
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;
    private readonly object gate = new();
    private readonly List<string> reads = [];
    private readonly List<JsonElement> edits = [];
    private readonly List<(string Method, JsonElement Params)> notifications = [];
    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> answers = [];
    private readonly SemaphoreSlim sendLock = new(1, 1);

    private FakeIde(TestClient client, Dictionary<string, string> buffers)
    {
        this.client = client;
        this.buffers = buffers;
        loop = Task.Run(RunAsync);
    }

    /// <summary>Gets or sets work done before each answer (once): another request of the IDE's own, for example.</summary>
    public Func<Task>? BeforeAnswer { get; set; }

    /// <summary>Gets or sets the server request method answered with a JSON-RPC error, or null.</summary>
    public string? ErrorFor { get; set; }

    /// <summary>Waits for a notification of a method (received before or after the call).</summary>
    public async Task<JsonElement> WaitForNotification(string method)
    {
        for (int i = 0; i < 200; i++)
        {
            lock (gate)
            {
                int index = notifications.FindIndex(n => n.Method == method);
                if (index >= 0)
                {
                    return notifications[index].Params;
                }
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"No {method}.");
    }

    /// <summary>Gets or sets a value indicating whether server requests are never answered.</summary>
    public bool Silent { get; set; }

    /// <summary>Sends a request of the IDE's own on its connection; the task completes with the server's answer.</summary>
    public Task<JsonElement> RequestAsync(int id, string method, string parameters)
    {
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            answers[id] = answer;
        }

        _ = SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"{{{method}}}","params":{{{parameters}}}}""");
        return answer.Task;
    }

    /// <summary>
    /// Gets or sets what the IDE does on <c>host/openDocument</c> (the path in, the result's JSON out); null answers
    /// that it does not open documents.
    /// </summary>
    public Func<string, Task<string>>? OpenDocument { get; set; }

    /// <summary>Gets the paths <c>host/openDocument</c> asked for.</summary>
    public List<string> Opened { get; } = [];

    /// <summary>Gets or sets the answer to <c>host/editFile</c>: null to apply, else the refusal's message.</summary>
    public string? Refuse { get; set; }

    /// <summary>
    /// Gets or sets the answer to a <c>host/editFile</c> (its parameters in): a result's JSON, or null for the answer
    /// <see cref="Refuse"/> gives (Phase 16h: a refusal that carries the moved buffer).
    /// </summary>
    public Func<JsonElement, string?>? EditFileAnswer { get; set; }

    public IReadOnlyList<string> Reads
    {
        get
        {
            lock (gate)
            {
                return [.. reads];
            }
        }
    }

    public IReadOnlyList<JsonElement> Edits
    {
        get
        {
            lock (gate)
            {
                return [.. edits];
            }
        }
    }

    public IReadOnlyList<(string Method, JsonElement Params)> Notifications
    {
        get
        {
            lock (gate)
            {
                return [.. notifications];
            }
        }
    }

    public static async Task<FakeIde> ConnectAsync(TestServer server, int documentId, Dictionary<string, string> buffers)
    {
        TestClient client = await server.ConnectAsync();
        await client.RequestAsync("""{"jsonrpc":"2.0","id":1,"method":"session/initialize","params":{"protocolVersion":1,"dpr":1,"theme":"light","host":"vscode","hostEditsFiles":true}}""");
        JsonElement attached = await client.RequestAsync($$$"""{"jsonrpc":"2.0","id":2,"method":"document/attach","params":{"documentId":{{{documentId}}}}}""");
        // The document's current problems can come before the answer: they are kept as notifications.
        var early = new List<(string Method, JsonElement Params)>();
        while (!attached.TryGetProperty("id", out _))
        {
            early.Add((attached.GetProperty("method").GetString()!, attached.GetProperty("params").Clone()));
            attached = await client.ReceiveAsync();
        }

        Assert.True(attached.TryGetProperty("result", out _), attached.ToString());
        var ide = new FakeIde(client, buffers);
        lock (ide.gate)
        {
            ide.notifications.AddRange(early);
        }

        return ide;
    }

    public void Dispose()
    {
        stop.Cancel();
        client.Dispose();
        try
        {
            loop.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
        }
    }

    private async Task RunAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            (WebSocketMessageType type, byte[] data) message;
            try
            {
                message = await client.ReceiveRawAsync(TimeSpan.FromMinutes(5));
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
                return;
            }

            if (message.type != WebSocketMessageType.Text)
            {
                continue;
            }

            JsonElement json = JsonDocument.Parse(message.data).RootElement.Clone();
            if (!json.TryGetProperty("method", out JsonElement method))
            {
                TaskCompletionSource<JsonElement>? waiting = null;
                lock (gate)
                {
                    if (json.TryGetProperty("id", out JsonElement answerId) && answerId.TryGetInt32(out int key) && answers.Remove(key, out waiting))
                    {
                    }
                }

                waiting?.TrySetResult(json);
                continue;
            }

            JsonElement parameters = json.GetProperty("params");
            if (!json.TryGetProperty("id", out JsonElement id))
            {
                lock (gate)
                {
                    notifications.Add((method.GetString()!, parameters));
                }

                continue;
            }

            if (BeforeAnswer is { } before)
            {
                // Not awaited by the loop, so answers to the IDE's own requests are still read meanwhile.
                BeforeAnswer = null;
                JsonElement pendingId = id.Clone();
                _ = Task.Run(async () =>
                {
                    await before();
                    await AnswerAsync(pendingId, method.GetString()!, parameters);
                });
                continue;
            }

            await AnswerAsync(id, method.GetString()!, parameters);
        }
    }

    private async Task SendAsync(string text)
    {
        await sendLock.WaitAsync();
        try
        {
            await client.SendAsync(text);
        }
        finally
        {
            sendLock.Release();
        }
    }

    private async Task AnswerAsync(JsonElement id, string method, JsonElement parameters)
    {
        {
            string result;
            string path = parameters.GetProperty("path").GetString()!;
            if (method == "host/openDocument")
            {
                lock (gate)
                {
                    Opened.Add(path);
                }

                result = OpenDocument is { } open ? await open(path) : """{"opened":false,"message":"This IDE does not open documents."}""";
                await SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id.GetRawText()}}},"result":{{{result}}}}""");
                return;
            }

            lock (gate)
            {
                if (method == "host/readFile")
                {
                    reads.Add(path);
                    result = buffers.TryGetValue(path, out string? text) ? JsonSerializer.Serialize(new { text }) : "{}";
                }
                else
                {
                    edits.Add(parameters);
                    result = EditFileAnswer?.Invoke(parameters)
                        ?? (Refuse is null ? """{"applied":true}""" : JsonSerializer.Serialize(new { applied = false, message = Refuse }));
                }
            }

            if (Silent)
            {
                return;
            }

            await SendAsync(ErrorFor == method
                ? $$$"""{"jsonrpc":"2.0","id":{{{id.GetRawText()}}},"error":{"code":-32603,"message":"The file could not be opened."}}"""
                : $$$"""{"jsonrpc":"2.0","id":{{{id.GetRawText()}}},"result":{{{result}}}}""");
        }
    }
}
