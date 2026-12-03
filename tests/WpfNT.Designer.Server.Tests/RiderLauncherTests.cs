// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using WpfNT.Designer.Hosts;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// Phase 11: the Rider backend's launcher (hosts/rider/src/dotnet, compiled in here) starts the real server with
/// <c>--host rider</c> and a token, and a client connects with that token.
/// </summary>
public sealed class RiderLauncherTests
{
    private static readonly string ServerDll = typeof(RiderLauncherTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "ServerDll").Value!;

    [Fact]
    public void BuildsTheCommandLine()
    {
        (string file, List<string> args) = ServerLauncher.CommandLine("/s/WpfNT.Designer.Server.dll", "dotnet", "/p/App.csproj", 42);
        Assert.Equal("dotnet", file);
        Assert.Equal(["/s/WpfNT.Designer.Server.dll", "--host", "rider", "--port", "0", "--parent-pid", "42", "--project", "/p/App.csproj"], args);

        (file, args) = ServerLauncher.CommandLine("/s/WpfNT.Designer.Server", "", null, 7, host: "vs");
        Assert.Equal("/s/WpfNT.Designer.Server", file);
        Assert.Equal(["--host", "vs", "--port", "0", "--parent-pid", "7"], args);

        (_, args) = ServerLauncher.CommandLine("/s/WpfNT.Designer.Server", "", null, 7, host: "vs", mcp: true);
        Assert.Equal(["--host", "vs", "--port", "0", "--parent-pid", "7", "--mcp"], args);
    }

    /// <summary>Phase 16b: the IDE's snapping settings reach the server's command line (none for the defaults).</summary>
    [Fact]
    public void PassesTheSnappingSettings()
    {
        (_, List<string> args) = ServerLauncher.CommandLine("/s/WpfNT.Designer.Server", "", null, 7, host: "vs", snapping: new SnapSettings());
        Assert.Equal(["--host", "vs", "--port", "0", "--parent-pid", "7"], args);
        (_, args) = ServerLauncher.CommandLine("/s/WpfNT.Designer.Server", "", null, 7, host: "rider", snapping: new SnapSettings(SnapToGrid: true, SnapToSnapLines: false, ShowGrid: true, GridSize: 12.5));
        Assert.Equal(["--host", "rider", "--port", "0", "--parent-pid", "7", "--snap-to-grid", "--no-snaplines", "--show-grid", "--grid-size", "12.5"], args);
        Assert.Equal("""{"snapToGrid":true,"snapToSnapLines":false,"showGrid":true,"gridSize":12.5}""", new SnapSettings(true, false, true, 12.5).ToJson());
        Assert.True(ServerOptions.Parse(args.Skip(6).ToList()).Options!.Designer.ShowGrid); // the server takes the switches
    }

    [Fact]
    public async Task ALaunchedServerStartsWithTheSnappingSettings()
    {
        RunningServer server = await ServerLauncher.StartAsync(ServerDll, "dotnet", null, _ => { }, host: "vs", snapping: new SnapSettings(SnapToGrid: true, GridSize: 16));
        try
        {
            using var socket = new ClientWebSocket();
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/ws?token={Uri.EscapeDataString(server.Token)}"), TestServer.Timeout());
            var client = new TestClient(socket);
            await client.InitializeAsync(host: "vs");
            JsonElement options = (await client.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"designer/options","params":{}}""")).GetProperty("result");
            Assert.True(options.GetProperty("snapToGrid").GetBoolean());
            Assert.Equal(16, options.GetProperty("gridSize").GetDouble());
            Assert.True(options.GetProperty("snapToSnapLines").GetBoolean());
        }
        finally
        {
            server.Process.Kill();
            await server.Process.WaitForExitAsync();
        }
    }

    /// <summary>
    /// Phase 14: Rider and Visual Studio copy this snippet into an MCP client's configuration; a client configured
    /// from it reaches the tools of a server the launcher started with MCP on.
    /// </summary>
    [Fact]
    public void TheMcpConfigurationMatchesTheRiderSnippet() =>
        // McpConfigurationTest.kt (hosts/rider) expects the same text from the Kotlin side.
        Assert.Equal(
            "{\n  \"mcpServers\": {\n    \"wpf-nt-designer\": {\n      \"type\": \"http\",\n      \"url\": \"http://127.0.0.1:5123/mcp\",\n" +
            "      \"headers\": { \"Authorization\": \"Bearer abc_-1\" }\n    }\n  }\n}\n",
            ServerLauncher.McpConfiguration(5123, "abc_-1"));

    [Fact]
    public async Task TheMcpConfigurationReachesALaunchedServer()
    {
        RunningServer server = await ServerLauncher.StartAsync(ServerDll, "dotnet", null, _ => { }, host: "vs", mcp: true);
        try
        {
            JsonElement entry = JsonDocument.Parse(ServerLauncher.McpConfiguration(server.Port, server.Token)).RootElement
                .GetProperty("mcpServers").GetProperty("wpf-nt-designer");
            Assert.Equal("http", entry.GetProperty("type").GetString());
            var options = new ModelContextProtocol.Client.HttpClientTransportOptions
            {
                Endpoint = new Uri(entry.GetProperty("url").GetString()!),
                TransportMode = ModelContextProtocol.Client.HttpTransportMode.StreamableHttp,
                AdditionalHeaders = entry.GetProperty("headers").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!),
            };
            await using ModelContextProtocol.Client.McpClient client = await ModelContextProtocol.Client.McpClient.CreateAsync(
                new ModelContextProtocol.Client.HttpClientTransport(options), cancellationToken: TestServer.Timeout());
            var tools = await client.ListToolsAsync(cancellationToken: TestServer.Timeout());
            Assert.Contains(tools, t => t.Name == "wpf_set_properties");
        }
        finally
        {
            server.Process.Kill();
            await server.Process.WaitForExitAsync();
        }
    }

    [Theory]
    [InlineData("{\"port\":5123,\"url\":\"http://127.0.0.1:5123/?token=x\"}", 5123)]
    [InlineData("{ \"port\" : 80 }", 80)]
    [InlineData("{\"port\":0}", null)]
    [InlineData("{\"port\":70000}", null)]
    [InlineData("error: nope", null)]
    [InlineData(null, null)]
    public void ParsesThePortFromTheStartupLine(string? line, int? port) => Assert.Equal(port, ServerLauncher.ParsePort(line));

    [Fact]
    public void TokensAreRandomAndUrlSafe()
    {
        string a = ServerLauncher.NewToken();
        Assert.Matches("^[A-Za-z0-9_-]{43}$", a);
        Assert.NotEqual(a, ServerLauncher.NewToken());
    }

    [Fact]
    public async Task StartsTheServerAndAClientConnectsWithTheToken()
    {
        var log = new List<string>();
        RunningServer server = await ServerLauncher.StartAsync(ServerDll, "dotnet", null, line => { lock (log) { log.Add(line); } });
        try
        {
            using var socket = new ClientWebSocket();
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/ws?token={Uri.EscapeDataString(server.Token)}"), TestServer.Timeout());
            byte[] request = Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"method":"session/initialize","params":{"protocolVersion":1,"dpr":1,"theme":"dark","host":"rider"}}""");
            await socket.SendAsync(request, WebSocketMessageType.Text, true, TestServer.Timeout());
            byte[] buffer = new byte[4096];
            WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, TestServer.Timeout());
            JsonElement response = JsonDocument.Parse(buffer.AsMemory(0, result.Count)).RootElement;
            Assert.Equal(1, response.GetProperty("result").GetProperty("protocolVersion").GetInt32());

            // The page the frontend loads in JCEF is served by the server itself.
            using var http = new HttpClient();
            HttpResponseMessage page = await http.GetAsync(new Uri($"http://127.0.0.1:{server.Port}/"), TestServer.Timeout());
            Assert.True(page.IsSuccessStatusCode, $"GET / answered {page.StatusCode}");
            Assert.Contains("main.js", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            // The frame decoding worker next to it (Phase 16i), from the page's own origin, which the page's policy allows.
            HttpResponseMessage worker = await http.GetAsync(new Uri($"http://127.0.0.1:{server.Port}/framedecoder.worker.js"), TestServer.Timeout());
            Assert.True(worker.IsSuccessStatusCode, $"GET /framedecoder.worker.js answered {worker.StatusCode}");
            Assert.Equal("text/javascript", worker.Content.Headers.ContentType?.MediaType);
            Assert.Contains("script-src 'self'", worker.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        }
        finally
        {
            server.Process.Kill();
            await server.Process.WaitForExitAsync();
        }

        lock (log)
        {
            Assert.Contains(log, l => l.Contains("host Rider", StringComparison.Ordinal));
        }
    }
}
