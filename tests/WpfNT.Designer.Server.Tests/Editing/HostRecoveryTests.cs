// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// WPF-4: a surface host that stopped (a control crashed it) is started again by the next request, with the documents
/// as edited; a host that does not answer (a control stuck in a loop) is killed after a timeout instead of hanging the
/// designer, and the next request starts a new one.
/// </summary>
public sealed class HostRecoveryTests : IAsyncLifetime
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300">
            <Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Content="OK"/>
        </Canvas>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-host-recovery-").FullName;
    private TestServer server = null!;
    private TestClient client = null!;
    private int documentId;
    private int nextId = 10;

    public async Task InitializeAsync()
    {
        string file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync();
        client = await server.ConnectAsync();
        await client.InitializeAsync();
        documentId = (await Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task AHostThatStoppedIsStartedAgainWithTheEditedDocument()
    {
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Width","text":"90"}""");
        int old = server.Server.Hosts.HostProcessId!.Value;
        using (Process crashed = Process.GetProcessById(old))
        {
            crashed.Kill(entireProcessTree: true);
            await crashed.WaitForExitAsync();
        }

        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Height","text":"40"}""");
        Assert.NotEqual(old, server.Server.Hosts.HostProcessId!.Value);
        string text = (await Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        Assert.Contains("Width=\"90\"", text, StringComparison.Ordinal);
        Assert.Contains("Height=\"40\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHostThatDoesNotAnswerIsStoppedAndReplaced()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // a process is frozen with SIGSTOP
        }

        server.Server.Hosts.HostRequestTimeout = TimeSpan.FromSeconds(2);
        server.Server.Hosts.RecoveryInterval = TimeSpan.Zero;
        await server.Server.Hosts.ReloadAsync(); // a host with the short timeout
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Height","text":"40"}""");
        await Task.Delay(1000); // the refresh after the reload and the edit is done
        int stuck = server.Server.Hosts.HostProcessId!.Value;
        using (Process stop = Process.Start("kill", ["-STOP", stuck.ToString(System.Globalization.CultureInfo.InvariantCulture)]))
        {
            await stop.WaitForExitAsync();
        }

        var watch = Stopwatch.StartNew();
        InvalidOperationException failed = await Assert.ThrowsAsync<InvalidOperationException>(() => Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Width","text":"90"}"""));
        Assert.True(failed.Message.Contains("did not answer", StringComparison.Ordinal), failed.Message);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());

        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Width","text":"70"}""");
        Assert.NotEqual(stuck, server.Server.Hosts.HostProcessId!.Value);
    }

    private async Task<JsonElement> Request(string method, string parameters)
    {
        int id = nextId++;
        await client.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"{{{method}}}","params":{{{parameters}}}}""");
        while (true)
        {
            (WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync(TimeSpan.FromSeconds(60));
            if (type != WebSocketMessageType.Text)
            {
                continue;
            }

            JsonElement message = JsonDocument.Parse(data).RootElement.Clone();
            if (message.TryGetProperty("id", out JsonElement got) && got.ValueKind == JsonValueKind.Number && got.GetInt32() == id)
            {
                return message.TryGetProperty("error", out JsonElement error)
                    ? throw new InvalidOperationException($"{method}: {error}")
                    : message.GetProperty("result");
            }
        }
    }
}
