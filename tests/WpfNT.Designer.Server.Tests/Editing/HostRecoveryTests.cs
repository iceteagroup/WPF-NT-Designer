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
        // A project control that never returns when its Endless is set, in any host: the edit must be dropped, or the next
        // host gets stuck on it too and no edit works any more.
        // Freezing the host with SIGSTOP instead hangs this whole process on macOS: .NET's SIGCHLD handler does not finish
        // for the stopped child and keeps the lock that every other use of Process waits for.
        string projectDir = Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", $"stuck-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(projectDir);
            string sample = Path.Combine(Golden.RepoRoot, "samples", "CustomControls");
            foreach (string file in new[] { "*.cs", "*.csproj", "*.xaml", "*.png" }.SelectMany(pattern => Directory.GetFiles(sample, pattern)))
            {
                File.Copy(file, Path.Combine(projectDir, Path.GetFileName(file)));
            }

            await File.WriteAllTextAsync(Path.Combine(projectDir, "Stuck.cs"), """
                namespace CustomControls;

                /// <summary>Never returns when <see cref="Endless"/> is set.</summary>
                public class Stuck : System.Windows.Controls.Control
                {
                    /// <summary>The <see cref="Endless"/> property.</summary>
                    public static readonly System.Windows.DependencyProperty EndlessProperty = System.Windows.DependencyProperty.Register(
                        nameof(Endless), typeof(bool), typeof(Stuck), new System.Windows.PropertyMetadata(false, (_, e) =>
                        {
                            if ((bool)e.NewValue)
                            {
                                System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
                            }
                        }));

                    /// <summary>Gets or sets whether the control gets stuck.</summary>
                    public bool Endless
                    {
                        get => (bool)GetValue(EndlessProperty);
                        set => SetValue(EndlessProperty, value);
                    }
                }
                """);
            string project = Path.Combine(projectDir, "CustomControls.csproj");
            await BuildAsync(project);
            string view = Path.Combine(projectDir, "StuckView.xaml");
            await File.WriteAllTextAsync(view, "<Canvas xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:c=\"clr-namespace:CustomControls;assembly=CustomControls\" Width=\"400\" Height=\"300\">\n    <c:Stuck Width=\"80\" Height=\"20\"/>\n</Canvas>\n");

            await using TestServer projectServer = await TestServer.StartAsync(project);
            projectServer.Server.Hosts.HostRequestTimeout = TimeSpan.FromSeconds(8);
            projectServer.Server.Hosts.RecoveryInterval = TimeSpan.Zero;
            await projectServer.Server.Hosts.ReloadAsync(); // a host with the short timeout
            using TestClient designer = await projectServer.ConnectAsync();
            await designer.InitializeAsync();
            int stuckId = (await Request(designer, "document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();
            await Request(designer, "property/set", $$$"""{"documentId":{{{stuckId}}},"componentIds":["e1"],"name":"Height","text":"40"}""");
            int stuck = projectServer.Server.Hosts.HostProcessId!.Value;

            var watch = Stopwatch.StartNew();
            InvalidOperationException failed = await Assert.ThrowsAsync<InvalidOperationException>(() => Request(designer, "property/set", $$$"""{"documentId":{{{stuckId}}},"componentIds":["e1"],"name":"Endless","text":"True"}"""));
            Assert.True(failed.Message.Contains("did not answer", StringComparison.Ordinal), failed.Message);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());

            await Request(designer, "property/set", $$$"""{"documentId":{{{stuckId}}},"componentIds":["e1"],"name":"Width","text":"70"}""");
            Assert.NotEqual(stuck, projectServer.Server.Hosts.HostProcessId!.Value);
            string document = $$$"""{"documentId":{{{stuckId}}}}""";
            string text = (await Request(designer, "document/text", document)).GetProperty("text").GetString()!;
            Assert.DoesNotContain("Endless", text, StringComparison.Ordinal);
            Assert.Contains("Width=\"70\"", text, StringComparison.Ordinal);
            Assert.Contains("Height=\"40\"", text, StringComparison.Ordinal);

            // Undo skips the dropped edit: it takes back the width only.
            await Request(designer, "undo", document);
            text = (await Request(designer, "document/text", document)).GetProperty("text").GetString()!;
            Assert.Contains("<c:Stuck Width=\"80\" Height=\"40\"/>", text, StringComparison.Ordinal);
        }
        finally
        {
            try
            {
                Directory.Delete(projectDir, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task BuildAsync(string project)
    {
        var info = new ProcessStartInfo("dotnet", ["build", project, "-c", "Debug", "-nologo", "-v:q"]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        using Process process = Process.Start(info)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"dotnet build failed:\n{await output}\n{await errors}");
    }

    private Task<JsonElement> Request(string method, string parameters) => Request(client, method, parameters);

    private async Task<JsonElement> Request(TestClient client, string method, string parameters)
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
