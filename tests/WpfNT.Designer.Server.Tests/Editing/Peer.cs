// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net.WebSockets;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>One client connection that keeps the notifications it receives.</summary>
internal sealed class Peer(TestClient client) : IDisposable
{
    private readonly List<(string Method, JsonElement Params)> notifications = [];
    private int nextId = 10;

    public int Frames { get; private set; }

    /// <summary>Whether a notification of this method was received and not yet consumed.</summary>
    public bool Received(string method) => notifications.Exists(n => n.Method == method);

    public static async Task<Peer> ConnectAsync(TestServer server, string host = "standalone")
    {
        TestClient client = await server.ConnectAsync();
        await client.InitializeAsync(host: host);
        return new Peer(client);
    }

    public async Task<JsonElement> Request(string method, string parameters)
    {
        JsonElement response = await Send(method, parameters);
        return response.TryGetProperty("error", out JsonElement error)
            ? throw new InvalidOperationException($"{method}: {error}")
            : response.GetProperty("result");
    }

    /// <summary>The error message of a refused <see cref="Request"/> (the "method: {error}" exception), decoded.</summary>
    public static string MessageOf(InvalidOperationException refused)
    {
        string text = refused.Message;
        return JsonDocument.Parse(text[(text.IndexOf(": ", StringComparison.Ordinal) + 2)..]).RootElement.GetProperty("message").GetString()!;
    }

    public async Task<int> ErrorOf(string method, string parameters) =>
        (await Send(method, parameters)).GetProperty("error").GetProperty("code").GetInt32();

    // The first notification of a method matching the condition, from those received so far or still to come.
    public async Task<JsonElement> WaitFor(string method, Func<JsonElement, bool> condition)
    {
        while (true)
        {
            int index = notifications.FindIndex(n => n.Method == method && condition(n.Params));
            if (index >= 0)
            {
                JsonElement found = notifications[index].Params;
                notifications.RemoveRange(0, index + 1);
                return found;
            }

            if (await Next() is { } message)
            {
                throw new InvalidOperationException($"Unexpected response while waiting for {method}: {message}");
            }
        }
    }

    /// <summary>Waits for the next binary frame (notifications received meanwhile are kept).</summary>
    public async Task WaitForFrame()
    {
        int seen = Frames;
        while (Frames == seen)
        {
            if (await Next() is { } message)
            {
                throw new InvalidOperationException($"Unexpected response while waiting for a frame: {message}");
            }
        }
    }

    /// <summary>Sends a client notification (no answer).</summary>
    public Task Notify(string method, string parameters) =>
        client.SendAsync($$$"""{"jsonrpc":"2.0","method":"{{{method}}}","params":{{{parameters}}}}""");

    public void Dispose() => client.Dispose();

    private async Task<JsonElement> Send(string method, string parameters)
    {
        int id = nextId++;
        await client.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"{{{method}}}","params":{{{parameters}}}}""");
        while (true)
        {
            if (await Next() is { } response && response.GetProperty("id").GetInt32() == id)
            {
                return response;
            }
        }
    }

    // Reads one message: notifications are kept and null is returned; a response is returned.
    private async Task<JsonElement?> Next()
    {
        (WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync(TimeSpan.FromSeconds(60));
        if (type != WebSocketMessageType.Text)
        {
            Frames++;
            return null;
        }

        JsonElement message = JsonDocument.Parse(data).RootElement.Clone();
        if (message.TryGetProperty("method", out JsonElement m))
        {
            notifications.Add((m.GetString()!, message.GetProperty("params")));
            return null;
        }

        return message;
    }
}
