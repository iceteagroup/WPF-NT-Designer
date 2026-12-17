// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Net.WebSockets;
using System.Reflection;
using System.Text.Json;
using K4os.Compression.LZ4;
using WpfNT.Designer.Protocol.Frames;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// Phase 6 done-when: samples/ThirdPartyControl loads from a package-shaped folder (<c>lib/net10.0</c> and
/// <c>design/</c>) and its smart tag, property editor and custom adorner work through the protocol; its throwing
/// designer falls back without ending the session. GaugeView.xaml: e0 Canvas, e1 Gauge "gauge" at 20,20 200x16,
/// e2 BrokenPanel at 20,100, e3 Button "inside" in it.
/// </summary>
public sealed class ThirdPartyTests : IAsyncLifetime
{
    private static readonly string Configuration = typeof(ThirdPartyTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Release";
    private readonly string root = Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", Guid.NewGuid().ToString("N"));
    private readonly List<(string Method, JsonElement Params)> notifications = [];
    private readonly List<Frame> frames = [];
    private TestServer server = null!;
    private TestClient client = null!;
    private string view = null!;
    private int documentId;
    private int nextId = 10;

    public async Task InitializeAsync()
    {
        // The package as NuGet lays it out: the runtime assembly in lib/<tfm>, the design assembly in design/.
        string samples = Path.Combine(Golden.RepoRoot, "samples", "ThirdPartyControl");
        string package = Path.Combine(root, "package");
        string lib = Directory.CreateDirectory(Path.Combine(package, "lib", "net10.0")).FullName;
        string design = Directory.CreateDirectory(Path.Combine(package, "design")).FullName;
        File.Copy(Path.Combine(samples, "Vendor.Gauge", "bin", Configuration, "net10.0", "Vendor.Gauge.dll"), Path.Combine(lib, "Vendor.Gauge.dll"));
        File.Copy(Path.Combine(samples, "Vendor.Gauge.Design", "bin", Configuration, "net10.0", "Vendor.Gauge.Design.dll"), Path.Combine(design, "Vendor.Gauge.Design.dll"));

        string consumer = Directory.CreateDirectory(Path.Combine(root, "consumer")).FullName;
        foreach (string file in Directory.GetFiles(Path.Combine(samples, "Consumer")).Where(f => f.EndsWith(".csproj", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal)))
        {
            File.Copy(file, Path.Combine(consumer, Path.GetFileName(file)));
        }

        string project = Path.Combine(consumer, "Consumer.csproj");
        await BuildAsync(project);
        view = Path.Combine(consumer, "GaugeView.xaml");

        server = await TestServer.StartAsync(project);
        client = await server.ConnectAsync();
        await client.InitializeAsync();
        JsonElement opened = await Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""");
        documentId = opened.GetProperty("documentId").GetInt32();
        Assert.True(opened.GetProperty("diagnostics").GetArrayLength() == 0, opened.GetProperty("diagnostics").ToString());
        await Request("viewport/set", $$$"""{"documentId":{{{documentId}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":400,"height":300}""");
    }

    public async Task DisposeAsync()
    {
        client?.Dispose();
        if (server is not null)
        {
            await server.DisposeAsync();
        }

        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task TheSmartTagListsAndRunsTheVendorsActions()
    {
        JsonElement result = await Request("action/list", $$$"""{"documentId":{{{documentId}}},"componentId":"e1"}""");
        string[] items = [.. result.GetProperty("items").EnumerateArray().Select(i => $"{i.GetProperty("kind").GetString()} {i.GetProperty("displayName").GetString()}")];
        // The vendor's actions first (most specific), then the built-in layout actions every element has.
        Assert.Equal(["header Gauge", "method Fill", "method Empty", "property Value", "text Vendor sample designer", "header Layout", "method Reset size", "method Fill parent"], items);
        string fill = result.GetProperty("items")[1].GetProperty("id").GetString()!;

        await Request("action/invoke", $$$"""{"documentId":{{{documentId}}},"componentId":"e1","actionId":"{{{fill}}}"}""");
        await Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("<v:Gauge x:Name=\"gauge\" Canvas.Left=\"20\" Canvas.Top=\"20\" Width=\"200\" Height=\"16\" Value=\"100\"/>", await File.ReadAllTextAsync(view), StringComparison.Ordinal);
        (string _, JsonElement changed) = notifications.Last(n => n.Method == "document/sourceChanged");
        // One minimal edit: "30" -> "100" keeps the shared trailing "0".
        JsonElement edit = Assert.Single(changed.GetProperty("edits").EnumerateArray());
        Assert.Equal("10", edit.GetProperty("newText").GetString());
        Assert.Equal(1, edit.GetProperty("length").GetInt32());

        // One undo step.
        await Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        await Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("Value=\"30\"/>", await File.ReadAllTextAsync(view), StringComparison.Ordinal);
    }

    // Phase 16r: a vendor's ContextMenuProvider adds "Reset needle"; contextMenu/run runs it as one undo step.
    [Fact]
    public async Task TheContextMenuListsAndRunsTheVendorsResetNeedleAsOneUndoStep()
    {
        JsonElement result = await Request("contextMenu/items", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""");
        string[] items = [.. result.GetProperty("items").EnumerateArray().Select(i =>
            $"{i.GetProperty("id").GetString()} {i.GetProperty("title").GetString()} enabled={i.GetProperty("enabled").GetBoolean()} builtIn={i.TryGetProperty("builtIn", out JsonElement b) && b.GetBoolean()}")];
        // The vendor's entry (most specific type first), then the built-in Edit Additional Templates, disabled for a gauge.
        Assert.Equal(["0:0 Reset needle enabled=True builtIn=False", "1:0 Edit Additional Templates enabled=False builtIn=True"], items);

        // The vendor reads the Tool context item the designer sets from tool/set: no reset while placing a control.
        await Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""");
        await Request("tool/set", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"wpf:Button"}""");
        JsonElement placing = await Request("contextMenu/items", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""");
        Assert.False(placing.GetProperty("items")[0].GetProperty("enabled").GetBoolean());
        await Request("tool/set", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.True((await Request("contextMenu/items", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""")).GetProperty("items")[0].GetProperty("enabled").GetBoolean());

        await Request("contextMenu/run", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"itemId":"0:0"}""");
        await Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("<v:Gauge x:Name=\"gauge\" Canvas.Left=\"20\" Canvas.Top=\"20\" Width=\"200\" Height=\"16\"/>", await File.ReadAllTextAsync(view), StringComparison.Ordinal);

        // Nothing left to reset: the entry is disabled and refused.
        JsonElement after = await Request("contextMenu/items", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""");
        Assert.False(after.GetProperty("items")[0].GetProperty("enabled").GetBoolean());
        Assert.NotNull(await RequestError("contextMenu/run", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"itemId":"0:0"}"""));

        // One undo step brings the value back.
        await Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        await Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("Height=\"16\" Value=\"30\"/>", await File.ReadAllTextAsync(view), StringComparison.Ordinal);

        // A built-in entry that is a designer command is not run by the server.
        Assert.NotNull(await RequestError("contextMenu/run", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"itemId":"1:0"}"""));
    }

    [Fact]
    public async Task TheVendorsAdornerIsDrawnInTheGlyphLayer()
    {
        frames.Clear();
        await Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""");
        Frame layer = await NextGlyphFrameAsync();
        Assert.True((layer.Header.Flags & FrameFlags.FullFrame) != 0);
        Assert.Equal(0u, layer.Header.FrameSeq);
        Assert.Single(layer.Rects);

        // The gold badge below the gauge (20,20 200x16 + 4): x 20..68, y 40..56; transparent elsewhere.
        byte[] pixels = Pixels(layer, 0);
        int width = layer.Rects[0].Width;
        Assert.Equal((0x00, 0xD7, 0xFF, 0xFF), Pixel(pixels, width, 22, 42));
        Assert.Equal(0, Pixel(pixels, width, 100, 150).Item4);
        Assert.Equal(0, Pixel(pixels, width, 22, 30).Item4);

        // Selecting something without adorners clears the layer.
        frames.Clear();
        await Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e3"]}""");
        Frame cleared = await NextGlyphFrameAsync();
        Assert.Empty(cleared.Rects);
    }

    [Fact]
    public async Task TheVendorsPropertyEditorIsAStreamedSurface()
    {
        JsonElement opened = await Request("property/openEditor", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Value"}""");
        int editor = opened.GetProperty("editorDocumentId").GetInt32();
        Assert.NotEqual(documentId, editor);
        Assert.Equal(160, opened.GetProperty("size").GetProperty("width").GetDouble());
        Assert.Equal(24, opened.GetProperty("size").GetProperty("height").GetDouble());

        frames.Clear();
        await Request("viewport/set", $$$"""{"documentId":{{{editor}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":160,"height":24}""");
        Frame frame = await NextFrameAsync(f => f.Header.DocumentId == (uint)editor);
        byte[] pixels = Pixels(frame, 0);
        Assert.Contains(Enumerable.Range(0, pixels.Length / 4), i => pixels[(i * 4) + 3] != 0);

        JsonElement? missing = await RequestError("property/openEditor", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Maximum"}""");
        Assert.Contains("has no editor", missing!.Value.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AThrowingDesignerFallsBackWithoutEndingTheSession()
    {
        // Move the button inside BrokenPanel: the vendor's placement adapter throws; the Canvas one places it.
        JsonElement drag = await Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"move","componentIds":["e3"],"pointer":{"x":50,"y":120}}""");
        string session = drag.GetProperty("sessionId").GetString()!;
        await Request("drag/commit", $$$"""{"sessionId":"{{{session}}}","bounds":[{"componentId":"e3","bounds":{"x":60,"y":130,"width":80,"height":24}}]}""");
        await Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("<Button x:Name=\"inside\" Canvas.Left=\"40\" Canvas.Top=\"30\" Width=\"80\" Height=\"24\" Content=\"Inside\"/>", await File.ReadAllTextAsync(view), StringComparison.Ordinal);

        (string _, JsonElement diagnostics) = notifications.Single(n => n.Method == "diagnostics/update");
        JsonElement diagnostic = diagnostics.GetProperty("diagnostics")[0];
        Assert.Equal("warning", diagnostic.GetProperty("severity").GetString());
        Assert.Equal("designer-extension", diagnostic.GetProperty("code").GetString());
        string message = diagnostic.GetProperty("message").GetString()!;
        Assert.Contains("Vendor.Design.BrokenPanelPlacement", message, StringComparison.Ordinal);
        Assert.Contains("fails on purpose", message, StringComparison.Ordinal);
        // The stack is the exception's frames (a call stack the banner opens on request), not text in the message; the
        // designer's own frames carry no source paths.
        Assert.DoesNotContain(" at ", message, StringComparison.Ordinal);
        JsonElement frames = diagnostic.GetProperty("exception").GetProperty("frames");
        Assert.Contains(frames.EnumerateArray(), f => f.GetProperty("method").GetString() == "Vendor.Design.BrokenPanelPlacement.SetPosition" && f.GetProperty("user").GetBoolean());
        Assert.All(frames.EnumerateArray().Where(f => !f.GetProperty("user").GetBoolean()), f => Assert.False(f.TryGetProperty("path", out _)));

        // The session is alive and the rest of the vendor's designers still work.
        JsonElement outline = await Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(4, outline.GetProperty("nodes").GetArrayLength());
        JsonElement actions = await Request("action/list", $$$"""{"documentId":{{{documentId}}},"componentId":"e1"}""");
        Assert.Equal(8, actions.GetProperty("items").GetArrayLength());
    }

    private async Task<JsonElement> Request(string method, string parameters)
    {
        JsonElement message = await Send(method, parameters);
        return message.TryGetProperty("error", out JsonElement error)
            ? throw new InvalidOperationException($"{method} failed: {error}")
            : message.GetProperty("result");
    }

    private async Task<JsonElement?> RequestError(string method, string parameters)
    {
        JsonElement message = await Send(method, parameters);
        return message.TryGetProperty("error", out JsonElement error) ? error : null;
    }

    // Sends a request and pumps messages until its response; notifications and frames are kept.
    private async Task<JsonElement> Send(string method, string parameters)
    {
        int id = nextId++;
        await client.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"{{{method}}}","params":{{{parameters}}}}""");
        while (true)
        {
            JsonElement? message = await PumpAsync(TimeSpan.FromSeconds(60));
            if (message is { } m && m.TryGetProperty("id", out JsonElement got) && got.ValueKind == JsonValueKind.Number && got.GetInt32() == id)
            {
                return m;
            }
        }
    }

    // Reads one message: a frame (kept, surface frames acknowledged) or a text message (notifications kept).
    private async Task<JsonElement?> PumpAsync(TimeSpan timeout)
    {
        (WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync(timeout);
        if (type == WebSocketMessageType.Binary)
        {
            Frame frame = FrameCodec.Decode(data);
            frames.Add(frame);
            if ((frame.Header.Flags & FrameFlags.GlyphLayer) == 0)
            {
                await client.SendAsync($$$"""{"jsonrpc":"2.0","method":"frame/ack","params":{"documentId":{{{frame.Header.DocumentId}}},"seq":{{{frame.Header.FrameSeq}}}}}""");
            }

            return null;
        }

        JsonElement message = JsonDocument.Parse(data).RootElement.Clone();
        if (message.TryGetProperty("method", out JsonElement method))
        {
            notifications.Add((method.GetString()!, message.GetProperty("params")));
        }

        return message;
    }

    private Task<Frame> NextGlyphFrameAsync() => NextFrameAsync(f => (f.Header.Flags & FrameFlags.GlyphLayer) != 0);

    private async Task<Frame> NextFrameAsync(Func<Frame, bool> match)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            if (frames.FirstOrDefault(match) is { } found)
            {
                return found;
            }

            Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(30), "The expected frame did not arrive.");
            await PumpAsync(TimeSpan.FromSeconds(30));
        }
    }

    private static byte[] Pixels(Frame frame, int index)
    {
        FrameRect rect = frame.Rects[index];
        if (frame.Header.Compression == FrameCompression.None)
        {
            return rect.Payload.ToArray();
        }

        byte[] raw = new byte[rect.Width * rect.Height * 4];
        LZ4Codec.Decode(rect.Payload.Span, raw);
        return raw;
    }

    private static (byte, byte, byte, byte) Pixel(byte[] bgra, int width, int x, int y)
    {
        int i = ((y * width) + x) * 4;
        return (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]);
    }

    private static async Task BuildAsync(string project)
    {
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in new[] { "build", project, "-nologo" }) // the configuration the designer builds with
        {
            info.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(info)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"dotnet build failed:\n{await output}\n{await errors}");
    }
}
