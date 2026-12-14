// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WpfNT.Designer.Server.Hosting;

namespace WpfNT.Designer.Server.Tests;

/// <summary>An in-process standalone server on a free port with a fixed token and a stub web client folder.</summary>
internal sealed class TestServer : IAsyncDisposable
{
    public const string Token = "test-token-0123456789abcdef";

    private readonly string clientDir;
    private readonly string? ownSettingsDir;

    private TestServer(DesignerServer server, string clientDir, string? ownSettingsDir)
    {
        Server = server;
        this.clientDir = clientDir;
        this.ownSettingsDir = ownSettingsDir;
    }

    public DesignerServer Server { get; }

    public int Port => Server.Port;

    /// <summary>Starts a server; its settings go to <paramref name="settingsDir"/>, or to a folder of its own (never the user's).</summary>
    public static async Task<TestServer> StartAsync(string? project = null, bool mcp = false, string? settingsDir = null, WpfNT.Designer.Protocol.Messages.DesignerOptions? designer = null, TimeSpan? hostRequestTimeout = null, Func<string, Task>? dispatchHook = null, Func<Task>? projectReloadHook = null, string? mcpDiscoveryRoot = null)
    {
        string clientDir = Directory.CreateTempSubdirectory("designer-client-").FullName;
        await File.WriteAllTextAsync(Path.Combine(clientDir, "index.html"), "<!doctype html><title>test</title>");
        string? ownSettingsDir = settingsDir is null ? Directory.CreateTempSubdirectory("designer-settings-").FullName : null;
        var options = new ServerOptions { Port = 0, ClientDir = clientDir, LogLevel = LogLevel.Warning, NoBrowser = true, Project = project, Mcp = mcp, McpDiscoveryRoot = mcpDiscoveryRoot, SettingsDir = settingsDir ?? ownSettingsDir, Designer = designer ?? WpfNT.Designer.Server.Editing.DesignerSettings.Defaults, HostRequestTimeout = hostRequestTimeout ?? TimeSpan.FromSeconds(15), DispatchHook = dispatchHook, ProjectReloadHook = projectReloadHook };
        (DesignerServer? server, string? error) = DesignerServer.Create(options, new StandaloneHostAdapter(), Token);
        Assert.True(server is not null, error);
        await server.StartAsync();
        return new TestServer(server, clientDir, ownSettingsDir);
    }

    public async Task<TestClient> ConnectAsync(string token = Token)
    {
        var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{Port}/ws?token={Uri.EscapeDataString(token)}"), Timeout());
        return new TestClient(socket);
    }

    public static CancellationToken Timeout() => new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token;

    public async ValueTask DisposeAsync()
    {
        await Server.StopAsync();
        await Server.DisposeAsync();
        Directory.Delete(clientDir, recursive: true);
        if (ownSettingsDir is not null)
        {
            Directory.Delete(ownSettingsDir, recursive: true);
        }
    }
}

/// <summary>A raw WebSocket client speaking JSON-RPC text messages.</summary>
internal sealed class TestClient(ClientWebSocket socket) : IDisposable
{
    public ClientWebSocket Socket => socket;

    public Task SendAsync(string text) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, TestServer.Timeout());

    public async Task<JsonElement> ReceiveAsync()
    {
        (WebSocketMessageType type, byte[] data) = await ReceiveRawAsync();
        Assert.Equal(WebSocketMessageType.Text, type);
        return JsonDocument.Parse(data).RootElement.Clone();
    }

    public async Task<(WebSocketMessageType Type, byte[] Data)> ReceiveRawAsync(TimeSpan? timeout = null)
    {
        byte[] buffer = new byte[256 * 1024];
        using var message = new MemoryStream();
        using var cancel = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        ValueWebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer.AsMemory(), cancel.Token);
            message.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        return (result.MessageType, message.ToArray());
    }

    public async Task<JsonElement> RequestAsync(string text)
    {
        await SendAsync(text);
        return await ReceiveAsync();
    }

    public Task<JsonElement> InitializeAsync(int version = 1, string host = "standalone") =>
        RequestAsync($$$"""{"jsonrpc":"2.0","id":1,"method":"session/initialize","params":{"protocolVersion":{{{version}}},"dpr":2,"theme":"dark","host":"{{{host}}}"}}""");

    public void Dispose() => socket.Dispose();
}
