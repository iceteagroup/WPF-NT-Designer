// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net.WebSockets;
using System.Text.Json;
using K4os.Compression.LZ4;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Protocol.Frames;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Server.Tests;

/// <summary>XAML files opened through the server: rendered by the surface host, diagnostics reported.</summary>
public sealed class XamlDocumentTests : IAsyncLifetime
{
    private readonly string dir = Directory.CreateTempSubdirectory("designer-xaml-").FullName;
    private TestServer server = null!;
    private TestClient client = null!;

    public async Task InitializeAsync()
    {
        server = await TestServer.StartAsync();
        client = await server.ConnectAsync();
        await client.InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    private static string Corpus(string file) => Path.Combine(Golden.RepoRoot, "tests", "WpfNT.Designer.Serialization.Tests", "Corpus", file);

    private async Task<JsonElement> OpenAsync(string path) =>
        (await client.RequestAsync($$$"""{"jsonrpc":"2.0","id":2,"method":"document/open","params":{"path":{{{JsonSerializer.Serialize(path)}}}}}""")).GetProperty("result");

    [Fact]
    public async Task XamlFilesRenderExactlyAsLoaded()
    {
        string file = Corpus("handwritten/property-elements.xaml");
        JsonElement opened = await OpenAsync(file);
        int documentId = opened.GetProperty("documentId").GetInt32();
        Assert.Equal(420, opened.GetProperty("rootBounds").GetProperty("width").GetDouble());
        Assert.Equal(0, opened.GetProperty("diagnostics").GetArrayLength());

        await client.SendAsync($$$"""{"jsonrpc":"2.0","id":3,"method":"viewport/set","params":{"documentId":{{{documentId}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":420,"height":260}}""");
        Frame frame;
        while (true)
        {
            (WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync();
            if (type == WebSocketMessageType.Binary)
            {
                frame = FrameCodec.Decode(data);
                break;
            }
        }

        byte[] pixels = new byte[420 * 260 * 4];
        LZ4Codec.Decode(frame.Rects[0].Payload.Span, pixels);

        using UiThread ui = UiThread.Start();
        PixelBuffer expected = await ui.InvokeAsync(() => new SurfaceRenderer(XamlLoader.LoadFile(File.ReadAllBytes(file)).Result.Root)
            .Render(new RenderViewport { Zoom = 1, Dpr = 1, ScrollX = 0, ScrollY = 0, Width = 420, Height = 260 }));
        Assert.Equal(expected.Pixels, pixels);
    }

    [Fact]
    public async Task LoadProblemsAreDiagnostics()
    {
        string file = Path.Combine(dir, "broken.xaml");
        await File.WriteAllTextAsync(file, """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="100" Height="100">
                <Button Background="{StaticResource Missing}"/>
            </StackPanel>
            """);
        JsonElement diagnostic = (await OpenAsync(file)).GetProperty("diagnostics")[0];
        Assert.Equal("warning", diagnostic.GetProperty("severity").GetString());
        Assert.Contains("Button could not be loaded", diagnostic.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(2, diagnostic.GetProperty("line").GetInt32());
        Assert.Equal(file, diagnostic.GetProperty("path").GetString());
    }

    [Fact]
    public async Task MalformedFilesStillOpenWithAnError()
    {
        string file = Path.Combine(dir, "malformed.xaml");
        await File.WriteAllTextAsync(file, "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">\n  <Button>\n</Grid>\n");
        JsonElement opened = await OpenAsync(file);
        JsonElement diagnostic = opened.GetProperty("diagnostics")[0];
        Assert.Equal("error", diagnostic.GetProperty("severity").GetString());
        Assert.Contains("does not match", diagnostic.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(3, diagnostic.GetProperty("line").GetInt32());
    }
}
