// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using K4os.Compression.LZ4;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Protocol.Frames;
using WpfNT.Designer.Protocol.JsonRpc;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// Phase 3 done-when: a project's custom control renders; editing and rebuilding it reloads it without restarting
/// the server; the old code is freed (the old surface host process exits).
/// </summary>
public sealed class ProjectReloadTests : IAsyncLifetime
{
    // Crimson before the edit, DodgerBlue after (BGRA).
    private static readonly (byte, byte, byte, byte) Crimson = (0x3C, 0x14, 0xDC, 0xFF);
    private static readonly (byte, byte, byte, byte) DodgerBlue = (0xFF, 0x90, 0x1E, 0xFF);

    private readonly string projectDir = Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", Guid.NewGuid().ToString("N"));
    private string project = null!;

    public async Task InitializeAsync()
    {
        // A copy of samples/CustomControls inside the repository, so it builds with the repository's settings.
        string source = Path.Combine(Golden.RepoRoot, "samples", "CustomControls");
        Directory.CreateDirectory(projectDir);
        foreach (string file in Directory.GetFiles(source, "*.cs").Concat(Directory.GetFiles(source, "*.csproj")).Concat(Directory.GetFiles(source, "*.xaml")).Concat(Directory.GetFiles(source, "*.png")))
        {
            File.Copy(file, Path.Combine(projectDir, Path.GetFileName(file)));
        }

        // A control whose constructor leaves a mark and throws (Phase 16p, Disable project code).
        await File.WriteAllTextAsync(Path.Combine(projectDir, "Boom.cs"), $$"""
            namespace CustomControls;

            /// <summary>Leaves a mark when its code runs, then fails.</summary>
            public class Boom : System.Windows.Controls.Control
            {
                /// <summary>Throws.</summary>
                public Boom()
                {
                    System.IO.File.WriteAllText({{JsonSerializer.Serialize(BoomMark)}}, "ran");
                    throw new System.InvalidOperationException("Boom.");
                }
            }
            """);
        project = Path.Combine(projectDir, "CustomControls.csproj");
        await BuildAsync();
    }

    private string BoomMark => Path.Combine(projectDir, "boom.ran");

    public Task DisposeAsync()
    {
        try
        {
            Directory.Delete(projectDir, recursive: true);
        }
        catch (IOException)
        {
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task RenderOutWithTheProjectRendersItsControlsAndAppResources()
    {
        // F-21: --render-out with --project loads the project's assemblies and App.xaml, as the live surface does.
        string output = Path.Combine(projectDir, "badge.bgra");
        string serverDll = System.Reflection.CustomAttributeExtensions.GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>(typeof(ProjectReloadTests).Assembly).Single(a => a.Key == "ServerDll").Value!;
        using var server = new ServerProcess(serverDll, ["--file", Path.Combine(projectDir, "BadgeView.xaml"), "--project", project, "--render-out", output], token: null);
        Assert.True(await server.ExitAsync(TimeSpan.FromSeconds(120)) == 0, server.Stderr);
        Assert.DoesNotContain("not loaded", server.Stderr, StringComparison.Ordinal);
        byte[] data = await File.ReadAllBytesAsync(output);
        int width = BitConverter.ToInt32(data, 4);
        int height = BitConverter.ToInt32(data, 8);
        Assert.Equal((200, 140), (width, height));

        // The 40px Border under the 80px Badge has App.xaml's Accent (SeaGreen, BGRA).
        int at = 12 + (((100 * width) + 100) * 4);
        Assert.Equal((0x57, 0x8B, 0x2E), (data[at], data[at + 1], data[at + 2]));
    }

    [Fact]
    public async Task UndoingASizeOfAControlWhoseConstructorSizesItRestoresThatSize()
    {
        // WPF-3: Badge's constructor sets Width="160" Height="80"; removing the written Width (undo) cleared the local
        // value instead, and the badge stretched to 200 x 4.
        await using TestServer server = await TestServer.StartAsync(project);
        using Editing.Peer designer = await Editing.Peer.ConnectAsync(server);
        int documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(Path.Combine(projectDir, "BadgeView.xaml"))}}}}""")).GetProperty("documentId").GetInt32();
        async Task<string?> At(int x, int y) =>
            (await designer.Request("selection/hitTest", $$$"""{"documentId":{{{documentId}}},"position":{"x":{{{x}}},"y":{{{y}}}}}""")).GetProperty("componentId").GetString();
        Assert.Equal("e1", await At(100, 60));
        Assert.Equal("e0", await At(10, 60));

        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Height","text":"30"}""");
        Assert.Equal("e2", await At(100, 60));
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal("e1", await At(100, 60));
        Assert.Equal("e0", await At(10, 60)); // 160 wide still, not stretched
    }

    [Fact]
    public async Task TheToolboxOffersTheProjectsControlsAndDeclaresTheirNamespace()
    {
        // A view that does not declare the project's namespace yet.
        string view = Path.Combine(projectDir, "Plain.xaml");
        await File.WriteAllTextAsync(view, "<Canvas xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"300\" Height=\"200\">\n</Canvas>\n");
        await using TestServer server = await TestServer.StartAsync(project);
        using Editing.Peer designer = await Editing.Peer.ConnectAsync(server);
        int documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();

        JsonElement[] items = [.. (await designer.Request("toolbox/list", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("items").EnumerateArray()];
        JsonElement badge = items.Single(i => i.GetProperty("id").GetString() == "project:CustomControls:CustomControls.Badge");
        Assert.Equal("Badge", badge.GetProperty("displayName").GetString());
        Assert.Equal("Project", badge.GetProperty("category").GetString());
        Assert.Equal("CustomControls.Badge", badge.GetProperty("typeName").GetString());
        Assert.Equal("CustomControls", badge.GetProperty("assemblyName").GetString());
        Assert.Equal("Project (CustomControls.dll)", badge.GetProperty("source").GetString());
        Assert.Equal("A coloured badge with a level number.", badge.GetProperty("description").GetString());
        Assert.False(string.IsNullOrEmpty(badge.GetProperty("assemblyVersion").GetString()));

        // Toolbox icons (Phase 9e): Badge's [ToolboxBitmap(typeof(Badge), "Badge.png")], Ribbon's embedded Ribbon.Icon.png.
        byte[] Icon(string id) => Convert.FromBase64String(items.Single(i => i.GetProperty("id").GetString() == id).GetProperty("iconUri").GetString()!["data:image/png;base64,".Length..]);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(projectDir, "Badge.png")), Icon("project:CustomControls:CustomControls.Badge"));
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(projectDir, "Ribbon.Icon.png")), Icon("project:CustomControls:CustomControls.Ribbon"));
        Assert.All(items.Where(i => i.GetProperty("id").GetString()!.StartsWith("wpf:", StringComparison.Ordinal)), i => Assert.False(i.TryGetProperty("iconUri", out _)));

        await designer.Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"project:CustomControls:CustomControls.Badge","parentId":"e0","bounds":{"x":20,"y":30,"width":0,"height":0}}""");
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        string saved = (await File.ReadAllTextAsync(view)).ReplaceLineEndings("\n");
        Assert.StartsWith("<Canvas xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:local=\"clr-namespace:CustomControls\" Width=\"300\" Height=\"200\">\n", saved, StringComparison.Ordinal);
        Assert.Contains("<local:Badge ", saved, StringComparison.Ordinal);
        Assert.Contains("Canvas.Left=\"20\"", saved, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RebuildReloadsTheControlWithoutRestartingTheServer()
    {
        await using TestServer server = await TestServer.StartAsync(project);
        using TestClient client = await server.ConnectAsync();
        await client.InitializeAsync();

        JsonElement opened = await client.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"document/open","params":{"path":"type:CustomControls.Badge"}}""");
        JsonElement result = opened.GetProperty("result");
        int documentId = result.GetProperty("documentId").GetInt32();
        Assert.Equal(160, result.GetProperty("rootBounds").GetProperty("width").GetDouble());
        Assert.Equal(80, result.GetProperty("rootBounds").GetProperty("height").GetDouble());

        await client.SendAsync($$$"""{"jsonrpc":"2.0","id":3,"method":"viewport/set","params":{"documentId":{{{documentId}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":160,"height":80}}""");
        var surface = new PixelBuffer(160, 80, new byte[160 * 80 * 4]);
        await ApplyNextFrameAsync(client, surface, documentId);
        Assert.Equal(Crimson, Pixel(surface, 80, 40));

        int oldHost = server.Server.Hosts.HostProcessId!.Value;

        // Edit the control's colour and rebuild, as the IDE would.
        string badge = Path.Combine(projectDir, "Badge.cs");
        string code = await File.ReadAllTextAsync(badge);
        await File.WriteAllTextAsync(badge, code.Replace("Color.FromRgb(0xDC, 0x14, 0x3C)", "Color.FromRgb(0x1E, 0x90, 0xFF)", StringComparison.Ordinal));
        await BuildAsync();

        // The server notices the new assembly, restarts the surface host and streams the changed pixels.
        var deadline = Stopwatch.StartNew();
        while (Pixel(surface, 80, 40) != DodgerBlue)
        {
            Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(60), "The rebuilt control was not shown within 60 s.");
            await ApplyNextFrameAsync(client, surface, documentId, TimeSpan.FromSeconds(60));
        }

        // Same server, same WebSocket session; the old host process (and the old code) is gone.
        int newHost = server.Server.Hosts.HostProcessId!.Value;
        Assert.NotEqual(oldHost, newHost);
        Assert.True(HasExited(oldHost), $"The old surface host {oldHost} is still running.");
        JsonElement stillThere = await client.RequestAsync("""{"jsonrpc":"2.0","id":9,"method":"toolbox/list","params":{}}""");
        Assert.True(stillThere.GetProperty("result").GetProperty("items").GetArrayLength() > 0);
    }

    [Fact]
    public async Task XamlUsesProjectTypesAndApplicationResources()
    {
        await using TestServer server = await TestServer.StartAsync(project);
        using TestClient client = await server.ConnectAsync();
        await client.InitializeAsync();

        string view = Path.Combine(projectDir, "BadgeView.xaml");
        JsonElement opened = await client.RequestAsync($$$"""{"jsonrpc":"2.0","id":2,"method":"document/open","params":{"path":{{{JsonSerializer.Serialize(view)}}}}}""");
        JsonElement result = opened.GetProperty("result");
        Assert.True(result.GetProperty("diagnostics").GetArrayLength() == 0, result.GetProperty("diagnostics").ToString());
        int documentId = result.GetProperty("documentId").GetInt32();

        await client.SendAsync($$$"""{"jsonrpc":"2.0","id":3,"method":"viewport/set","params":{"documentId":{{{documentId}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":200,"height":140}}""");
        var surface = new PixelBuffer(200, 140, new byte[200 * 140 * 4]);
        await ApplyNextFrameAsync(client, surface, documentId);
        Assert.Equal(Crimson, Pixel(surface, 100, 40));                 // local:Badge from the project
        Assert.Equal((0x57, 0x8B, 0x2E, 0xFF), Pixel(surface, 100, 100)); // {StaticResource Accent} from App.xaml (y 80..120)
    }

    // Phase 16p: Visual Studio's "Disable project code". The document loads without running the project's code: its
    // controls are placeholders with their name. The choice is kept per project in the settings folder.
    [Fact]
    public async Task WithProjectCodeDisabledAThrowingProjectControlShowsAPlaceholderAndItsCodeDoesNotRun()
    {
        string view = Path.Combine(projectDir, "BoomView.xaml");
        await File.WriteAllTextAsync(view, "<StackPanel xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:c=\"clr-namespace:CustomControls;assembly=CustomControls\" Width=\"300\" Height=\"200\">\n    <c:Boom/>\n</StackPanel>\n");
        string settings = Directory.CreateTempSubdirectory("designer-settings-").FullName;
        try
        {
            await using (TestServer server = await TestServer.StartAsync(project, settingsDir: settings))
            {
                using Editing.Peer designer = await Editing.Peer.ConnectAsync(server);
                JsonElement opened = await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""");
                int documentId = opened.GetProperty("documentId").GetInt32();
                // Code enabled: the constructor ran and threw; the element is a placeholder that says so.
                Assert.True(File.Exists(BoomMark));
                Assert.Contains(opened.GetProperty("diagnostics").EnumerateArray(), d => d.GetProperty("message").GetString()!.Contains("Boom.", StringComparison.Ordinal));
                File.Delete(BoomMark);
                JsonElement before = await designer.Request("artboard/preferences", "{}");
                Assert.True(before.GetProperty("hasProject").GetBoolean());
                Assert.False(before.GetProperty("projectCodeDisabled").GetBoolean());
                int oldHost = server.Server.Hosts.HostProcessId!.Value;

                await designer.Request("artboard/setPreferences", """{"projectCodeDisabled":true}""");
                Assert.NotEqual(oldHost, server.Server.Hosts.HostProcessId!.Value);
                JsonElement diagnostics = await designer.WaitFor("diagnostics/update", d => d.GetProperty("diagnostics").EnumerateArray().Any(x => x.GetProperty("code").GetString() == "project-load"));
                JsonElement[] list = [.. diagnostics.GetProperty("diagnostics").EnumerateArray()];
                Assert.Contains(list, d => d.GetProperty("message").GetString()!.StartsWith("Project code is disabled", StringComparison.Ordinal));
                Assert.Contains(list, d => d.GetProperty("code").GetString() == "element-load" && d.GetProperty("componentId").GetString() == "e1");
                Assert.DoesNotContain(list, d => d.GetProperty("message").GetString()!.Contains("Boom.", StringComparison.Ordinal));
                Assert.False(File.Exists(BoomMark)); // none of the project's code ran
                Assert.True((await designer.Request("artboard/preferences", "{}")).GetProperty("projectCodeDisabled").GetBoolean());
            }

            // Kept per project: a new server on the same project starts with the code disabled.
            await using (TestServer again = await TestServer.StartAsync(project, settingsDir: settings))
            {
                using Editing.Peer designer = await Editing.Peer.ConnectAsync(again);
                JsonElement opened = await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""");
                Assert.False(File.Exists(BoomMark));
                Assert.Contains(opened.GetProperty("diagnostics").EnumerateArray(), d => d.GetProperty("message").GetString()!.StartsWith("Project code is disabled", StringComparison.Ordinal));
                Assert.True((await designer.Request("artboard/preferences", "{}")).GetProperty("projectCodeDisabled").GetBoolean());

                // Enabled again: the code runs.
                await designer.Request("artboard/setPreferences", """{"projectCodeDisabled":false}""");
                Assert.True(File.Exists(BoomMark));
            }
        }
        finally
        {
            Directory.Delete(settings, recursive: true);
        }
    }

    [Fact]
    public async Task TypeDocumentErrors()
    {
        await using TestServer server = await TestServer.StartAsync(project);
        using TestClient client = await server.ConnectAsync();
        await client.InitializeAsync();

        JsonElement missing = await client.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"document/open","params":{"path":"type:CustomControls.Nope"}}""");
        Assert.Contains("no public type", missing.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);

        JsonElement notAnElement = await client.RequestAsync("""{"jsonrpc":"2.0","id":3,"method":"document/open","params":{"path":"type:System.String"}}""");
        Assert.Equal(RpcErrorCodes.DocumentOpenFailed, notAnElement.GetProperty("error").GetProperty("code").GetInt32());

        await using TestServer noProject = await TestServer.StartAsync();
        using TestClient other = await noProject.ConnectAsync();
        await other.InitializeAsync();
        JsonElement needsProject = await other.RequestAsync("""{"jsonrpc":"2.0","id":2,"method":"document/open","params":{"path":"type:CustomControls.Badge"}}""");
        Assert.Contains("need a project", needsProject.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    private static bool HasExited(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private static (byte, byte, byte, byte) Pixel(PixelBuffer buffer, int x, int y)
    {
        int i = (y * buffer.Stride) + (x * 4);
        return (buffer.Pixels[i], buffer.Pixels[i + 1], buffer.Pixels[i + 2], buffer.Pixels[i + 3]);
    }

    // Reads until the next frame, paints its rectangles into the buffer like the web client, and acknowledges it.
    private static async Task ApplyNextFrameAsync(TestClient client, PixelBuffer surface, int documentId, TimeSpan? timeout = null)
    {
        while (true)
        {
            (WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync(timeout ?? TimeSpan.FromSeconds(30));
            if (type != WebSocketMessageType.Binary)
            {
                continue;
            }

            Frame frame = FrameCodec.Decode(data);
            foreach (FrameRect rect in frame.Rects)
            {
                byte[] pixels = frame.Header.Compression == FrameCompression.None ? rect.Payload.ToArray() : new byte[rect.Width * rect.Height * 4];
                if (frame.Header.Compression == FrameCompression.Lz4)
                {
                    LZ4Codec.Decode(rect.Payload.Span, pixels);
                }

                for (int row = 0; row < rect.Height; row++)
                {
                    Buffer.BlockCopy(pixels, row * rect.Width * 4, surface.Pixels, ((rect.Y + row) * surface.Stride) + (rect.X * 4), rect.Width * 4);
                }
            }

            await client.SendAsync($$$"""{"jsonrpc":"2.0","method":"frame/ack","params":{"documentId":{{{documentId}}},"seq":{{{frame.Header.FrameSeq}}}}}""");
            return;
        }
    }

    private async Task BuildAsync()
    {
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in new[] { "build", project, "-c", "Debug", "-nologo", "-v:q" })
        {
            info.ArgumentList.Add(arg);
        }

        using var process = Process.Start(info)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"dotnet build failed:\n{await output}\n{await errors}");
    }
}
