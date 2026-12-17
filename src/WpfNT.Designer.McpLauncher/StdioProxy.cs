// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WpfNT.Designer.McpLauncher;

/// <summary>
///  The launcher's MCP server on stdio: one JSON-RPC message per line in, one per line out. Each request goes to the
///  designer server the user works in at that moment (<see cref="Discovery.Pick"/>), over its Streamable HTTP endpoint
///  with its token; the endpoint is stateless, so a request may go to another server than the one before. With no
///  server running the launcher still answers: the tools last listed, and a tool call says to open the designer.
/// </summary>
internal sealed class StdioProxy(TextReader input, TextWriter output, string root, string? workingFolder, HttpMessageHandler? handler = null)
{
    /// <summary>The protocol version the launcher offers when no server answers the initialize request.</summary>
    public const string FallbackProtocolVersion = "2025-06-18";

    public const string NotRunning =
        "No WPF NT designer is running. Ask the user to open a XAML file in the WPF NT designer (Visual Studio, VS Code or Rider), then call the tool again. "
        + "Do not change the XAML by editing the .xaml file instead: the designer writes that file.";

    /// <summary>
    ///  The instructions the launcher gives when it answers the initialize request itself (no designer running then).
    ///  Agents keep the instructions of the initialize result for the whole session, so they hold the same rule as the
    ///  designer's own (DesignerTools.Instructions): XAML changes through the tools, never by editing the files.
    /// </summary>
    public const string Instructions =
        "These tools are the WPF NT designer: they see and change the XAML documents the user has open in it. "
        + "Rule: change a document (add, remove, move controls, set properties, wire events, styles and resources) with these wpf_ tools, never with your file editing tools on its .xaml file, not even for a one-line change: "
        + "the designer checks every edit against the live element tree, writes the XAML itself and overwrites a hand edit on its next save. "
        + "Build or change a layout with wpf_apply (many operations, one undo step), or wpf_write_source when markup is simpler; fix what wpf_check reports, look with wpf_render, then wpf_save; event handler bodies go in the code-behind. "
        + "When the user says this, here or the selected element, call wpf_get_context first; open a XAML file that is not open with wpf_open_document. "
        + "When a tool answers that no designer is running, ask the user to open the XAML file in the WPF NT designer (Visual Studio, VS Code or Rider), then call it again; do not edit the .xaml file instead.";

    private readonly HttpClient http = new(handler ?? new SocketsHttpHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private string? protocolVersion;
    private volatile bool initialized;
    private volatile bool listedNone;

    /// <summary>How often the launcher looks for servers that started or stopped (tools/list_changed).</summary>
    public TimeSpan WatchInterval { get; init; } = TimeSpan.FromSeconds(2);

    private string ToolsCache => Path.Combine(Discovery.Folder(root), "tools.json");

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task watch = WatchAsync(stop.Token);
        List<Task> pending = [];
        while (await input.ReadLineAsync(cancellationToken).ConfigureAwait(false) is string line)
        {
            if (line.Length == 0)
            {
                continue;
            }

            pending.RemoveAll(t => t.IsCompleted);
            pending.Add(Task.Run(() => HandleLineAsync(line, stop.Token), stop.Token));
        }

        await Task.WhenAll(pending).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        try
        {
            await watch.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped with the input.
        }
    }

    private async Task HandleLineAsync(string line, CancellationToken cancellationToken)
    {
        JsonNode? message;
        try
        {
            message = JsonNode.Parse(line);
        }
        catch (JsonException)
        {
            await WriteAsync(Error(null, -32700, "Parse error."), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (message is JsonArray batch)
        {
            foreach (JsonNode? item in batch)
            {
                if (item is JsonObject o)
                {
                    await HandleAsync(o, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        else if (message is JsonObject o)
        {
            await HandleAsync(o, cancellationToken).ConfigureAwait(false);
        }
    }

    // One message: whatever goes wrong with it is answered as an error of that request, never the end of the launcher.
    private async Task HandleAsync(JsonObject message, CancellationToken cancellationToken)
    {
        try
        {
            await HandleMessageAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (message["id"]?.DeepClone() is JsonNode id && message["method"] is not null)
            {
                await WriteAsync(Error(id, -32603, $"The designer could not be reached ({e.Message}). Try the call again."), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleMessageAsync(JsonObject message, CancellationToken cancellationToken)
    {
        string? method = message["method"]?.GetValue<string>();
        JsonNode? id = message["id"]?.DeepClone();
        if (method is null)
        {
            // A response to a request of the server's: the endpoint is stateless and sends none.
            return;
        }

        if (method == "notifications/initialized")
        {
            initialized = true;
        }

        if (method == "ping" && id is not null)
        {
            await WriteAsync(Result(id, new JsonObject()), cancellationToken).ConfigureAwait(false);
            return;
        }

        ServerEntry? server = Discovery.Pick(Discovery.Read(root), workingFolder);
        if (server is not null)
        {
            try
            {
                List<JsonNode> replies = await ForwardAsync(server, message, cancellationToken).ConfigureAwait(false);
                foreach (JsonNode reply in replies)
                {
                    Remember(method, reply);
                    await WriteAsync(reply, cancellationToken).ConfigureAwait(false);
                }

                return;
            }
            catch (HttpRequestException)
            {
                // The server stopped between its discovery file and the request: answered as if none ran.
            }
        }

        if (id is null)
        {
            return;
        }

        await WriteAsync(method switch
        {
            "initialize" => Result(id, InitializeResult(message["params"]?["protocolVersion"]?.GetValue<string>())),
            "tools/list" => Result(id, ListWithoutServer()),
            "tools/call" => Result(id, new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = NotRunning }),
                ["isError"] = true,
            }),
            "resources/list" => Result(id, new JsonObject { ["resources"] = new JsonArray() }),
            "prompts/list" => Result(id, new JsonObject { ["prompts"] = new JsonArray() }),
            _ => Error(id, -32601, $"Method '{method}' is not available while no WPF NT designer is running."),
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<JsonNode>> ForwardAsync(ServerEntry server, JsonObject message, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, server.Endpoint)
        {
            Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", server.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (protocolVersion is not null)
        {
            request.Headers.Add("MCP-Protocol-Version", protocolVersion);
        }

        using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        List<JsonNode> replies = [];
        JsonNode? id = message["id"]?.DeepClone();
        if (response.StatusCode == HttpStatusCode.Accepted || id is null)
        {
            return replies;
        }

        if (!response.IsSuccessStatusCode)
        {
            replies.Add(Error(id, -32603, $"The WPF NT designer answered {(int)response.StatusCode} {response.ReasonPhrase}."));
            return replies;
        }

        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            using StreamReader reader = new(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
            StringBuilder data = new();
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is string line)
            {
                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    data.Append(line.AsSpan(line.Length > 5 && line[5] == ' ' ? 6 : 5)).Append('\n');
                }
                else if (line.Length == 0 && data.Length > 0)
                {
                    if (JsonNode.Parse(data.ToString()) is JsonNode event1)
                    {
                        replies.Add(event1);
                        if (event1["id"] is not null && event1["method"] is null)
                        {
                            // The response to the request: the stream has nothing after it.
                            break;
                        }
                    }

                    data.Clear();
                }
            }

            if (data.Length > 0 && JsonNode.Parse(data.ToString()) is JsonNode last)
            {
                replies.Add(last);
            }
        }
        else
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (body.Length > 0 && JsonNode.Parse(body) is JsonNode reply)
            {
                replies.Add(reply);
            }
        }

        return replies;
    }

    // What a server's answer tells the launcher: the protocol version agreed on, the tools to list while none runs.
    private void Remember(string method, JsonNode reply)
    {
        if (reply["result"] is not JsonObject result)
        {
            return;
        }

        if (method == "initialize" && result["protocolVersion"]?.GetValue<string>() is string version)
        {
            protocolVersion = version;
        }
        else if (method == "tools/list" && result["nextCursor"] is null)
        {
            try
            {
                Directory.CreateDirectory(Discovery.Folder(root));
                File.WriteAllText(ToolsCache, result.ToJsonString());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Only a cache.
            }
        }
    }

    private JsonObject InitializeResult(string? requested)
    {
        protocolVersion = requested ?? FallbackProtocolVersion;
        return new JsonObject
        {
            ["protocolVersion"] = protocolVersion,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = true } },
            ["serverInfo"] = new JsonObject { ["name"] = Discovery.ServerName, ["version"] = typeof(StdioProxy).Assembly.GetName().Version?.ToString(3) },
            ["instructions"] = Instructions,
        };
    }

    private JsonObject ListWithoutServer()
    {
        JsonObject tools = CachedTools();
        listedNone = tools["tools"] is JsonArray { Count: 0 };
        return tools;
    }

    private JsonObject CachedTools()
    {
        try
        {
            if (File.Exists(ToolsCache) && JsonNode.Parse(File.ReadAllText(ToolsCache)) is JsonObject cached && cached["tools"] is JsonArray)
            {
                return cached;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // Listed as none.
        }

        return new JsonObject { ["tools"] = new JsonArray() };
    }

    // A server that starts after the agent listed no tools: the agent is told to list them again.
    private async Task WatchAsync(CancellationToken cancellationToken)
    {
        bool running = Discovery.Read(root).Count > 0;
        using PeriodicTimer timer = new(WatchInterval);
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            bool now = Discovery.Read(root).Count > 0;
            if (now && !running && initialized && listedNone)
            {
                listedNone = false;
                await WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/tools/list_changed" }, cancellationToken).ConfigureAwait(false);
            }

            running = now;
        }
    }

    private async Task WriteAsync(JsonNode message, CancellationToken cancellationToken)
    {
        string text = message.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
        await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await output.WriteAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
            await output.WriteAsync("\n".AsMemory(), cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            writeGate.Release();
        }
    }

    private static JsonObject Result(JsonNode id, JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    private static JsonObject Error(JsonNode? id, int code, string text) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = text },
    };
}
