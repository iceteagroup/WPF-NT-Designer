// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Text.Json;
using WpfNT.Designer.Protocol.JsonRpc;

namespace WpfNT.Designer.Server.Tests;

/// <summary>Phase 16p over the protocol: Reload designer and the artboard toolbar's settings.</summary>
public sealed class DesignTimeTests
{
    [Fact]
    public async Task DocumentReloadRestartsTheSurfaceHostAndKeepsTheDocument()
    {
        string dir = Directory.CreateTempSubdirectory("designer-reload-").FullName;
        string file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, "<StackPanel xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"200\" Height=\"100\">\n    <Button Content=\"OK\"/>\n</StackPanel>\n");
        await using TestServer server = await TestServer.StartAsync();
        using Editing.Peer designer = await Editing.Peer.ConnectAsync(server);
        int documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
        // An unsaved edit: the new host shows the edited text, not the file.
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Content","text":"Edited"}""");
        JsonElement outline = await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""");
        int oldHost = server.Server.Hosts.HostProcessId!.Value;

        await designer.Request("document/reload", $$$"""{"documentId":{{{documentId}}}}""");

        int newHost = server.Server.Hosts.HostProcessId!.Value;
        Assert.NotEqual(oldHost, newHost);
        Assert.True(HasExited(oldHost), $"The old surface host {oldHost} is still running.");
        // The same document, in the new host.
        Assert.Equal(outline.ToString(), (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).ToString());
        JsonElement content = (await designer.Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}"""))
            .GetProperty("properties").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Content");
        Assert.Equal("Edited", content.GetProperty("displayValue").GetString());
        Directory.Delete(dir, recursive: true);
        Assert.Equal(RpcErrorCodes.DocumentNotFound, await designer.ErrorOf("document/reload", """{"documentId":999}"""));
    }

    [Fact]
    public async Task StandaloneReloadTakesAFixSavedToTheFile()
    {
        // Reported while building the showcase: Reload designer kept the text the designer opened.
        string dir = Directory.CreateTempSubdirectory("designer-reload-").FullName;
        string file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, "<StackPanel xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"200\" Height=\"100\">\n    <Button Content=\"OK\"/>\n</StackPanel>\n");
        await using TestServer server = await TestServer.StartAsync();
        using Editing.Peer designer = await Editing.Peer.ConnectAsync(server);
        int documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();

        string fixedText = "<StackPanel xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"200\" Height=\"100\">\n    <Button Content=\"Fixed\"/>\n</StackPanel>\n";
        await File.WriteAllTextAsync(file, fixedText);
        await designer.Request("document/reload", $$$"""{"documentId":{{{documentId}}}}""");

        Assert.Equal(fixedText, (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString());
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task TheArtboardBackgroundIsKeptForTheUserInTheSettingsFolder()
    {
        string settings = Directory.CreateTempSubdirectory("designer-settings-").FullName;
        try
        {
            await using (TestServer server = await TestServer.StartAsync(settingsDir: settings))
            {
                using Editing.Peer designer = await Editing.Peer.ConnectAsync(server);
                JsonElement initial = await designer.Request("artboard/preferences", "{}");
                Assert.Equal("plain", initial.GetProperty("artboardBackground").GetString());
                Assert.False(initial.GetProperty("hasProject").GetBoolean());
                Assert.False(initial.GetProperty("projectCodeDisabled").GetBoolean());
                await designer.Request("artboard/setPreferences", """{"artboardBackground":"checkerboard"}""");
                Assert.Equal(RpcErrorCodes.InvalidParams, await designer.ErrorOf("artboard/setPreferences", """{"artboardBackground":"plaid"}"""));
                // No project: no project code to disable.
                Assert.Equal(RpcErrorCodes.InvalidRequest, await designer.ErrorOf("artboard/setPreferences", """{"projectCodeDisabled":true}"""));
            }

            await using (TestServer again = await TestServer.StartAsync(settingsDir: settings))
            {
                using Editing.Peer designer = await Editing.Peer.ConnectAsync(again);
                Assert.Equal("checkerboard", (await designer.Request("artboard/preferences", "{}")).GetProperty("artboardBackground").GetString());
            }

            Assert.True(File.Exists(Path.Combine(settings, "designer.json")));
        }
        finally
        {
            Directory.Delete(settings, recursive: true);
        }
    }

    // A change from one page reaches every session (a second page shows the checkerboard at once).
    [Fact]
    public async Task APreferenceChangeIsSentToEverySession()
    {
        await using TestServer server = await TestServer.StartAsync();
        using Editing.Peer first = await Editing.Peer.ConnectAsync(server);
        using Editing.Peer second = await Editing.Peer.ConnectAsync(server);
        await first.Request("artboard/setPreferences", """{"artboardBackground":"checkerboard","effectsEnabled":false}""");
        JsonElement changed = await second.WaitFor("artboard/preferencesChanged", p => p.GetProperty("artboardBackground").GetString() == "checkerboard" && !p.GetProperty("effectsEnabled").GetBoolean());
        Assert.False(changed.GetProperty("hasProject").GetBoolean());
        JsonElement read = await second.Request("artboard/preferences", "{}");
        Assert.Equal("checkerboard", read.GetProperty("artboardBackground").GetString());
        Assert.False(read.GetProperty("effectsEnabled").GetBoolean());
    }

    // Effects rendering off (kept per user): the surface host draws the document without its drop shadow, and with it
    // again when turned on. A new server on the same settings starts with effects off.
    [Fact]
    public async Task EffectsRenderingOffDrawsTheSurfaceWithoutEffects()
    {
        string dir = Directory.CreateTempSubdirectory("designer-effects-").FullName;
        string settings = Directory.CreateTempSubdirectory("designer-settings-").FullName;
        string file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, """
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="200" Height="120" Background="White">
                <Border Canvas.Left="20" Canvas.Top="20" Width="80" Height="40" Background="SteelBlue">
                    <Border.Effect><DropShadowEffect Color="Black" ShadowDepth="12" BlurRadius="0" Opacity="1"/></Border.Effect>
                </Border>
            </Canvas>
            """);
        try
        {
            await using (TestServer server = await TestServer.StartAsync(settingsDir: settings))
            {
                using TestClient client = await server.ConnectAsync();
                await client.InitializeAsync();
                int documentId = (await client.RequestAsync($$$"""{"jsonrpc":"2.0","id":2,"method":"document/open","params":{"path":{{{JsonSerializer.Serialize(file)}}}}}""")).GetProperty("result").GetProperty("documentId").GetInt32();
                await client.SendAsync($$$"""{"jsonrpc":"2.0","id":3,"method":"viewport/set","params":{"documentId":{{{documentId}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":200,"height":120}}""");
                var surface = new WpfNT.Designer.Core.Rendering.PixelBuffer(200, 120, new byte[200 * 120 * 4]);
                // Inside the shadow, outside the border (the border ends at 100,60; the shadow is offset by about 8,8).
                (int x, int y) = (104, 64);
                await FrameTestHelpers.UntilAsync(client, surface, documentId, () => IsDark(surface, x, y));

                await client.SendAsync("""{"jsonrpc":"2.0","id":4,"method":"artboard/setPreferences","params":{"effectsEnabled":false}}""");
                await FrameTestHelpers.UntilAsync(client, surface, documentId, () => IsWhite(surface, x, y));

                await client.SendAsync("""{"jsonrpc":"2.0","id":5,"method":"artboard/setPreferences","params":{"effectsEnabled":true}}""");
                await FrameTestHelpers.UntilAsync(client, surface, documentId, () => IsDark(surface, x, y));
                await client.SendAsync("""{"jsonrpc":"2.0","id":6,"method":"artboard/setPreferences","params":{"effectsEnabled":false}}""");
                await FrameTestHelpers.UntilAsync(client, surface, documentId, () => IsWhite(surface, x, y));
            }

            await using (TestServer again = await TestServer.StartAsync(settingsDir: settings))
            {
                Assert.False(again.Server.Hosts.EffectsEnabled);
                using TestClient client = await again.ConnectAsync();
                await client.InitializeAsync();
                int documentId = (await client.RequestAsync($$$"""{"jsonrpc":"2.0","id":2,"method":"document/open","params":{"path":{{{JsonSerializer.Serialize(file)}}}}}""")).GetProperty("result").GetProperty("documentId").GetInt32();
                await client.SendAsync($$$"""{"jsonrpc":"2.0","id":3,"method":"viewport/set","params":{"documentId":{{{documentId}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":200,"height":120}}""");
                var surface = new WpfNT.Designer.Core.Rendering.PixelBuffer(200, 120, new byte[200 * 120 * 4]);
                await FrameTestHelpers.UntilAsync(client, surface, documentId, () => surface.Pixels[(30 * surface.Stride) + (30 * 4)] != 0);
                Assert.True(IsWhite(surface, 104, 64));
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
            Directory.Delete(settings, recursive: true);
        }
    }

    private static bool IsDark(WpfNT.Designer.Core.Rendering.PixelBuffer b, int x, int y) => b.Pixels[(y * b.Stride) + (x * 4) + 2] < 100;

    private static bool IsWhite(WpfNT.Designer.Core.Rendering.PixelBuffer b, int x, int y) => b.Pixels[(y * b.Stride) + (x * 4) + 2] > 240;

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
}

/// <summary>Applies streamed frames to a buffer, as the web client paints them.</summary>
internal static class FrameTestHelpers
{
    /// <summary>Applies frames until <paramref name="condition"/> holds (30 s at most).</summary>
    public static async Task UntilAsync(TestClient client, WpfNT.Designer.Core.Rendering.PixelBuffer surface, int documentId, Func<bool> condition)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(30), "The expected pixels were not streamed within 30 s.");
            await ApplyNextFrameAsync(client, surface, documentId);
        }
    }

    private static async Task ApplyNextFrameAsync(TestClient client, WpfNT.Designer.Core.Rendering.PixelBuffer surface, int documentId)
    {
        while (true)
        {
            (System.Net.WebSockets.WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync(TimeSpan.FromSeconds(30));
            if (type != System.Net.WebSockets.WebSocketMessageType.Binary)
            {
                continue;
            }

            WpfNT.Designer.Protocol.Frames.Frame frame = WpfNT.Designer.Protocol.Frames.FrameCodec.Decode(data);
            foreach (WpfNT.Designer.Protocol.Frames.FrameRect rect in frame.Rects)
            {
                byte[] pixels = frame.Header.Compression == WpfNT.Designer.Protocol.Frames.FrameCompression.None ? rect.Payload.ToArray() : new byte[rect.Width * rect.Height * 4];
                if (frame.Header.Compression == WpfNT.Designer.Protocol.Frames.FrameCompression.Lz4)
                {
                    K4os.Compression.LZ4.LZ4Codec.Decode(rect.Payload.Span, pixels);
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
}
