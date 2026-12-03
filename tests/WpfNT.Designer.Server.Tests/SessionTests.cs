// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using WpfNT.Designer.Protocol;
using WpfNT.Designer.Protocol.JsonRpc;

namespace WpfNT.Designer.Server.Tests;

public sealed class SessionTests : IAsyncLifetime
{
    private TestServer server = null!;

    public async Task InitializeAsync() => server = await TestServer.StartAsync();

    public async Task DisposeAsync() => await server.DisposeAsync();

    private static int ErrorCode(JsonElement response) => response.GetProperty("error").GetProperty("code").GetInt32();

    [Fact]
    public async Task InitializeSucceeds()
    {
        using TestClient client = await server.ConnectAsync();
        JsonElement response = await client.InitializeAsync();
        Assert.Equal(1, response.GetProperty("id").GetInt32());
        JsonElement result = response.GetProperty("result");
        Assert.Equal(ProtocolInfo.Version, result.GetProperty("protocolVersion").GetInt32());
        Assert.Equal("0.1.0", result.GetProperty("serverVersion").GetString());
        Assert.Matches("^[0-9a-f]{12}$", result.GetProperty("sessionId").GetString());
    }

    [Fact]
    public async Task VersionMismatchIsAHardErrorWithAClearMessage()
    {
        using TestClient client = await server.ConnectAsync();
        JsonElement response = await client.InitializeAsync(version: 99);
        Assert.Equal(RpcErrorCodes.ProtocolVersionMismatch, ErrorCode(response));
        string message = response.GetProperty("error").GetProperty("message").GetString()!;
        Assert.Contains("version 99", message, StringComparison.Ordinal);
        Assert.Contains($"version {ProtocolInfo.Version}", message, StringComparison.Ordinal);
        Assert.Equal(ProtocolInfo.Version, response.GetProperty("error").GetProperty("data").GetProperty("protocolVersion").GetInt32());

        // The session stays uninitialized.
        JsonElement next = await client.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"undo","params":{"documentId":1}}""");
        Assert.Equal(RpcErrorCodes.NotInitialized, ErrorCode(next));
    }

    [Fact]
    public async Task RequestsBeforeInitializeAreRejected()
    {
        using TestClient client = await server.ConnectAsync();
        JsonElement response = await client.RequestAsync("""{"jsonrpc":"2.0","id":"x","method":"input/pointer","params":{"documentId":1,"kind":"move","position":{"x":0,"y":0},"buttons":0,"modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false},"clickCount":0}}""");
        Assert.Equal("x", response.GetProperty("id").GetString());
        Assert.Equal(RpcErrorCodes.NotInitialized, ErrorCode(response));
    }

    [Fact]
    public async Task InitializeTwiceIsRejected()
    {
        using TestClient client = await server.ConnectAsync();
        await client.InitializeAsync();
        Assert.Equal(RpcErrorCodes.AlreadyInitialized, ErrorCode(await client.InitializeAsync()));
    }

    [Fact]
    public async Task UnknownAndUnimplementedMethods()
    {
        using TestClient client = await server.ConnectAsync();
        await client.InitializeAsync();

        JsonElement unknown = await client.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"nope/nothing"}""");
        Assert.Equal(RpcErrorCodes.MethodNotFound, ErrorCode(unknown));

        // Every request of protocol version 1 is implemented (Phase 7 completed the set): none answers "method not
        // found"; wrong parameters get invalid-params or a domain error instead, never a fake result.
        int next = 100;
        foreach (WpfNT.Designer.Protocol.RpcMethodInfo method in WpfNT.Designer.Protocol.ProtocolCatalog.Methods.Where(m => m.Kind == WpfNT.Designer.Protocol.RpcMessageKind.Request && m.Name != "session/initialize"))
        {
            JsonElement answer = await client.RequestAsync($$$"""{"jsonrpc":"2.0","id":{{{next++}}},"method":"{{{method.Name}}}","params":{}}""");
            Assert.True(!answer.TryGetProperty("error", out JsonElement e) || e.GetProperty("code").GetInt32() != RpcErrorCodes.MethodNotFound, $"{method.Name} is not implemented.");
        }

        JsonElement notification = await client.RequestAsync("""{"jsonrpc":"2.0","id":4,"method":"frame/ack","params":{"documentId":1,"seq":1}}""");
        Assert.Equal(RpcErrorCodes.InvalidRequest, ErrorCode(notification));
    }

    [Fact]
    public async Task InvalidParamsAndInvalidJson()
    {
        using TestClient client = await server.ConnectAsync();
        JsonElement badParams = await client.RequestAsync("""{"jsonrpc":"2.0","id":1,"method":"session/initialize","params":{"protocolVersion":1,"dpr":2,"theme":"sepia","host":"standalone"}}""");
        Assert.Equal(RpcErrorCodes.InvalidParams, ErrorCode(badParams));

        JsonElement missing = await client.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"session/initialize","params":{"protocolVersion":1}}""");
        Assert.Equal(RpcErrorCodes.InvalidParams, ErrorCode(missing));

        JsonElement parse = await client.RequestAsync("{not json");
        Assert.Equal(RpcErrorCodes.ParseError, ErrorCode(parse));
        Assert.Equal(JsonValueKind.Null, parse.GetProperty("id").ValueKind);
    }

    [Fact]
    public async Task NotificationsAreNeverAnswered()
    {
        using TestClient client = await server.ConnectAsync();
        await client.InitializeAsync();
        await client.SendAsync("""{"jsonrpc":"2.0","method":"frame/ack","params":{"documentId":1,"seq":1}}""");
        await client.SendAsync("""{"jsonrpc":"2.0","method":"nope/nothing"}""");

        // The next response belongs to the next request: nothing was sent for the notifications.
        JsonElement response = await client.RequestAsync("""{"jsonrpc":"2.0","id":7,"method":"nope/nothing"}""");
        Assert.Equal(7, response.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task BinaryMessagesFromTheClientCloseTheConnection()
    {
        using TestClient client = await server.ConnectAsync();
        await client.Socket.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, true, TestServer.Timeout());
        var buffer = new byte[256];
        WebSocketReceiveResult result = await client.Socket.ReceiveAsync(buffer, TestServer.Timeout());
        Assert.Equal(WebSocketMessageType.Close, result.MessageType);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, client.Socket.CloseStatus);
    }

    [Theory]
    [InlineData("")]
    [InlineData("wrong-token-0123456789abcdef")]
    [InlineData("test-token-0123456789abcdeX")]
    public async Task WrongOrMissingTokenIsRefused(string token)
    {
        using var http = new HttpClient();
        string query = token.Length == 0 ? string.Empty : $"?token={token}";
        HttpResponseMessage response = await http.GetAsync(new Uri($"http://127.0.0.1:{server.Port}/ws{query}"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        await Assert.ThrowsAnyAsync<WebSocketException>(() => server.ConnectAsync(token));
    }

    [Fact]
    public async Task ForeignHostNamesAreRefused()
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"http://127.0.0.1:{server.Port}/"));
        request.Headers.Host = "attacker.example";
        HttpResponseMessage response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ServesTheClientWithSecurityHeaders()
    {
        using var http = new HttpClient();
        HttpResponseMessage response = await http.GetAsync(new Uri($"http://localhost:{server.Port}/"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<title>test</title>", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("default-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task ListensOnLoopbackOnly()
    {
        // Every non-loopback address of this machine must refuse connections.
        foreach (IPAddress address in (await Dns.GetHostAddressesAsync(Dns.GetHostName())).Where(a => !IPAddress.IsLoopback(a)))
        {
            using var tcp = new System.Net.Sockets.TcpClient(address.AddressFamily);
            await Assert.ThrowsAnyAsync<System.Net.Sockets.SocketException>(() => tcp.ConnectAsync(address, server.Port));
        }
    }
}
