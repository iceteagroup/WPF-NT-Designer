// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net.WebSockets;
using System.Text.Json;
using K4os.Compression.LZ4;
using WpfNT.Designer.Protocol.Frames;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Editor surfaces follow the designer's theme (seen in VS Code's dark theme: the Text and Layout blocks were white
/// boxes with black text in the dark Properties panel). The frames the client receives are composed here and read
/// pixel by pixel. Layout block (design units): labels at x 8 (Width at 8,12), Width box 64,8 64x24, Margin box 64,40
/// 184x24; the block is 256x168. Text block: Bold 8,40 32x24; the block is 268x72.
/// </summary>
public sealed class EditorThemeTests : IAsyncLifetime
{
    private const string TextEditor = "WpfNT.Designer.Design.TextCategoryEditor";
    private const string LayoutEditor = "WpfNT.Designer.Design.LayoutCategoryEditor";

    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300">
            <TextBox x:Name="box" Canvas.Left="20" Canvas.Top="20" Width="150" Text="Hello"/>
            <ListBox x:Name="list" Canvas.Left="20" Canvas.Top="60" Width="150" Height="120">
                <ListBoxItem Content="First"/>
                <ListBoxItem Content="Second"/>
            </ListBox>
        </Canvas>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-editor-theme-").FullName;
    private readonly Dictionary<int, (int Width, int Height, byte[] Pixels)> shown = [];
    private readonly Dictionary<int, int> frames = [];
    private readonly List<(string Method, JsonElement Params)> notifications = [];
    private string file = null!;
    private TestServer server = null!;
    private TestClient client = null!;
    private int documentId;
    private int nextId = 10;

    public async Task InitializeAsync()
    {
        file = Path.Combine(dir, "View.xaml");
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
    public async Task ACategoryEditorInTheDarkThemeIsDarkWithLightText()
    {
        int layout = await OpenAsync(LayoutEditor, """{"kind":"dark"}""", 256, 168);

        // Empty space right of the Margin box, the inside of the Width box (right of its text) and the Width label.
        await UntilAsync(layout, () => Luminance(layout, 252, 52) < 60);
        Assert.True(Luminance(layout, 252, 52) < 60, $"background {Describe(layout, 252, 52)}");
        Assert.True(Luminance(layout, 122, 20) < 80, $"Width box {Describe(layout, 122, 20)}");
        Assert.True(Brightest(layout, 8, 10, 40, 18) > 180, "the Width label is not light");
        // The default dark colours: the panel's background and the boxes' background.
        Assert.Equal((0x2b, 0x2b, 0x2b), Rgb(layout, 252, 52));
        Assert.Equal((0x33, 0x33, 0x37), Rgb(layout, 122, 20));
    }

    [Fact]
    public async Task AnEditorKeepsItsThemeWhenRebuiltAndChangesItWithTheDesignerTheme()
    {
        int text = await OpenAsync(TextEditor, """{"kind":"dark","background":"#102030","selectionBackground":"#0a5090","selectionForeground":"#ffffff"}""", 268, 72);
        await UntilAsync(text, () => Rgb(text, 262, 60) == (0x10, 0x20, 0x30));

        // Bold: the edit rebuilds the editor (a new window); it stays in the theme's colours and marks Bold in the
        // selection colour.
        await ClickAsync(text, 24, 52);
        await UntilAsync(text, () => Rgb(text, 12, 44) == (0x0a, 0x50, 0x90));
        Assert.Equal((0x10, 0x20, 0x30), Rgb(text, 262, 60));
        Assert.Contains("FontWeight=\"Bold\"", (await Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString(), StringComparison.Ordinal);

        // The designer switches to light while a value is being typed in the size box (196,8 64x24): the open editor
        // is drawn again in light colours and keeps what was typed; Enter writes it.
        await ClickAsync(text, 228, 20);
        await KeyAsync(text, "End");
        for (int i = 0; i < 6; i++)
        {
            await KeyAsync(text, "Backspace");
        }

        await KeyAsync(text, "2");
        await KeyAsync(text, "0");
        await Request("editor/setTheme", $$$"""{"documentId":{{{text}}},"theme":{"kind":"light"}}""");
        await UntilAsync(text, () => Luminance(text, 262, 60) > 200);
        Assert.Equal((0xf5, 0xf5, 0xf5), Rgb(text, 262, 60));
        Assert.Equal((0xff, 0xff, 0xff), Rgb(text, 170, 20));
        Assert.True(Darkest(text, 8, 40, 40, 64) < 80, "no dark text on the light Bold button");
        await KeyAsync(text, "Enter");
        Assert.Contains("FontSize=\"20\"", (await Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString(), StringComparison.Ordinal);

        // A restarted surface host (Reload designer) opens the editor again in the same colours.
        await Request("editor/setTheme", $$$"""{"documentId":{{{text}}},"theme":{"kind":"dark","background":"#203040"}}""");
        await UntilAsync(text, () => Rgb(text, 262, 60) == (0x20, 0x30, 0x40));
        Array.Clear(shown[text].Pixels);
        await Request("document/reload", $$$"""{"documentId":{{{documentId}}}}""");
        while (!notifications.Exists(n => n.Method == "editor/surfaceReset" && n.Params.GetProperty("documentId").GetInt32() == text))
        {
            await ReadAsync(TimeSpan.FromSeconds(60));
        }

        await Request("viewport/set", $$$"""{"documentId":{{{text}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":268,"height":72}""");
        await UntilAsync(text, () => Rgb(text, 262, 60) == (0x20, 0x30, 0x40));
        Assert.Equal((0x33, 0x33, 0x37), Rgb(text, 170, 20));

        // And to high contrast.
        await Request("editor/setTheme", $$$"""{"documentId":{{{text}}},"theme":{"kind":"highContrast"}}""");
        await UntilAsync(text, () => Rgb(text, 262, 60) == (0, 0, 0));

        // Only editor surfaces take a theme.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Request("editor/setTheme", $$$"""{"documentId":{{{documentId}}},"theme":{"kind":"dark"}}"""));
    }

    [Fact]
    public async Task TheItemsCollectionEditorInTheDarkThemeIsDark()
    {
        // The dialog editor (ItemsCollectionEditor): text box 8,8 200x24; the item list 8,40 200x152; the type list
        // 320,8 192x184 with its first type selected; buttons at x 216.
        JsonElement opened = await Request("property/openEditor", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Items","theme":{"kind":"dark"}}""");
        int items = opened.GetProperty("editorDocumentId").GetInt32();
        int width = (int)opened.GetProperty("size").GetProperty("width").GetDouble();
        int height = (int)opened.GetProperty("size").GetProperty("height").GetDouble();
        shown[items] = (width, height, new byte[width * height * 4]);
        await Request("viewport/set", $$$"""{"documentId":{{{items}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":{{{width}}},"height":{{{height}}}}""");
        await UntilAsync(items, () => Rgb(items, 2, 2) == (0x2b, 0x2b, 0x2b));
        DumpForReview(items);

        // The lists and the box are dark inside, with light text.
        Assert.True(Luminance(items, 100, 180) < 80, $"item list {Describe(items, 100, 180)}");
        Assert.True(Luminance(items, 450, 180) < 80, $"type list {Describe(items, 450, 180)}");
        Assert.True(Luminance(items, 500, 150) < 80, $"type list's scroll bar {Describe(items, 500, 150)}");
        // The selected type, in a list without the keyboard focus: the inactive selection (the border colour), light text.
        Assert.Equal((0x3f, 0x3f, 0x46), Rgb(items, 450, 18));
        Assert.True(Brightest(items, 324, 10, 420, 26) > 180, "the selected type's text is not light");
        Assert.True(Brightest(items, 10, 42, 200, 70) > 180, "the item list's text is not light");
        // Its scroll bar has no light part (the theme's own has light arrows at both ends and a light thumb).
        Assert.True(Brightest(items, 500, 10, 510, 190) < 180, "the scroll bar has a light part");
        // Add is the main button, in the accent; the others are dark.
        Assert.Equal((0x00, 0x78, 0xd4), Rgb(items, 230, 20));
        Assert.True(Luminance(items, 230, 52) < 80, $"Remove button {Describe(items, 230, 52)}");
        Assert.True(Luminance(items, 230, 84) < 80, $"Up button {Describe(items, 230, 84)}");
        Assert.True(Brightest(items, 256, 74, 272, 94) > 180, "the Up button's arrow is not light");
    }

    [Fact]
    public async Task TheKeyboardFocusAndTheMarkedChoiceShowInTheDarkTheme()
    {
        // Text block: family box 8,8; size box 196,8; Bold 8,40 32x24 (its 2 px focus border in the accent).
        int text = await OpenAsync(TextEditor, """{"kind":"dark"}""", 268, 72);
        await UntilAsync(text, () => Rgb(text, 262, 60) == (0x2b, 0x2b, 0x2b));
        Assert.NotEqual((0x4d, 0xaa, 0xfc), Rgb(text, 9, 52));
        await ClickAsync(text, 228, 20);
        await KeyAsync(text, "Tab");
        await UntilAsync(text, () => Rgb(text, 9, 52) == (0x4d, 0xaa, 0xfc));
        Assert.Equal((0x4d, 0xaa, 0xfc), Rgb(text, 24, 41));

        // Layout block: the current horizontal alignment (Stretch, 202,104 44x24) keeps its selection colour while the
        // pointer is over it (outlined in the accent).
        int layout = await OpenAsync(LayoutEditor, """{"kind":"dark"}""", 256, 168);
        await UntilAsync(layout, () => Rgb(layout, 206, 108) == (0x09, 0x47, 0x71));
        await Request("input/pointer", $$$"""{"documentId":{{{layout}}},"kind":"move","position":{"x":224,"y":116},"buttons":0,"modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false},"clickCount":0}""");
        await UntilAsync(layout, () => Rgb(layout, 203, 105) == (0x4d, 0xaa, 0xfc));
        Assert.Equal((0x09, 0x47, 0x71), Rgb(layout, 206, 108));
    }

    [Fact]
    public async Task AThirdPartyEditorStaysOnALightSurfaceInTheDarkTheme()
    {
        // The vendor sample's Badge.Shape extended editor (samples/CustomControls Design): one button per shape at 8,8,
        // 80,8 and 152,8, each 64x56, a red picture and the shape's name below it. Written for a light surface, it stays
        // light with dark text in a dark designer, never light text on its own light parts.
        using var project = new PropertyEditorTests.Project();
        await project.Built;
        client.Dispose();
        await server.DisposeAsync();
        string view = Path.Combine(project.Directory, "Vendor.xaml");
        await File.WriteAllTextAsync(view, """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:local="clr-namespace:CustomControls;assembly=CustomControls" Width="300" Height="300">
                <local:Badge Level="2"/>
            </StackPanel>
            """.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync(project.Path);
        client = await server.ConnectAsync();
        await client.InitializeAsync();
        documentId = (await Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();
        JsonElement opened = await Request("property/openEditor", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Shape","extended":true,"theme":{"kind":"dark"}}""");
        int shape = opened.GetProperty("editorDocumentId").GetInt32();
        shown[shape] = (224, 72, new byte[224 * 72 * 4]);
        await Request("viewport/set", $$$"""{"documentId":{{{shape}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":224,"height":72}""");
        await UntilAsync(shape, () => Luminance(shape, 220, 68) > 0);
        DumpForReview(shape);

        // The surface around the buttons is light, and the shapes' names are dark on the buttons' light face.
        Assert.True(Luminance(shape, 4, 4) > 200, $"surface {Describe(shape, 4, 4)}");
        Assert.True(Luminance(shape, 220, 68) > 200, $"surface {Describe(shape, 220, 68)}");
        Assert.True(Luminance(shape, 12, 60) > 180, $"button face {Describe(shape, 12, 60)}");
        Assert.True(Darkest(shape, 12, 44, 68, 62) < 90, "the shape's name is not dark");
    }

    private void DumpForReview(int editor)
    {
        if (Environment.GetEnvironmentVariable("EDITOR_THEME_DUMP") is not { } path)
        {
            return;
        }

        (int width, int height, byte[] pixels) = shown[editor];
        using FileStream f = File.Create(path);
        f.Write(System.Text.Encoding.ASCII.GetBytes($"P6 {width} {height} 255\n"));
        for (int i = 0; i < width * height; i++)
        {
            f.Write([pixels[(i * 4) + 2], pixels[(i * 4) + 1], pixels[i * 4]]);
        }
    }

    private async Task<int> OpenAsync(string editorId, string theme, int width, int height)
    {
        JsonElement opened = await Request("property/openCategoryEditor", $$$"""{"documentId":{{{documentId}}},"componentId":"e1","editorId":"{{{editorId}}}","theme":{{{theme}}}}""");
        int id = opened.GetProperty("editorDocumentId").GetInt32();
        Assert.Equal(width, opened.GetProperty("size").GetProperty("width").GetDouble());
        Assert.Equal(height, opened.GetProperty("size").GetProperty("height").GetDouble());
        shown[id] = (width, height, new byte[width * height * 4]);
        await Request("viewport/set", $$$"""{"documentId":{{{id}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":{{{width}}},"height":{{{height}}}}""");
        return id;
    }

    private async Task ClickAsync(int editor, double x, double y)
    {
        foreach (string kind in new[] { "down", "up" })
        {
            await Request("input/pointer", $$$"""{"documentId":{{{editor}}},"kind":"{{{kind}}}","position":{"x":{{{x}}},"y":{{{y}}}},"buttons":1,"modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false},"clickCount":1}""");
        }
    }

    private Task KeyAsync(int editor, string key) =>
        Request("input/key", $$$"""{"documentId":{{{editor}}},"kind":"down","key":{{{JsonSerializer.Serialize(key)}}},"code":"","modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false}}""");

    // Reads messages (frames are composed) until the condition holds on the editor's pixels.
    private async Task UntilAsync(int editor, Func<bool> condition)
    {
        DateTime end = DateTime.UtcNow.AddSeconds(20);
        while (frames.GetValueOrDefault(editor) == 0 || !condition())
        {
            TimeSpan left = end - DateTime.UtcNow;
            try
            {
                Assert.True(left > TimeSpan.Zero, "timed out");
                await ReadAsync(left);
            }
            catch (Exception e) when (e is OperationCanceledException or Xunit.Sdk.XunitException)
            {
                Assert.Fail($"The editor {editor} did not show the expected colours ({frames.GetValueOrDefault(editor)} frames; at 2,2 {Describe(editor, 2, 2)}).");
            }
        }
    }

    private async Task<JsonElement> Request(string method, string parameters)
    {
        int id = nextId++;
        await client.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"{{{method}}}","params":{{{parameters}}}}""");
        while (true)
        {
            if (await ReadAsync(TimeSpan.FromSeconds(60)) is { } message && message.TryGetProperty("id", out JsonElement got) && got.GetInt32() == id)
            {
                return message.TryGetProperty("error", out JsonElement error)
                    ? throw new InvalidOperationException($"{method}: {error}")
                    : message.GetProperty("result");
            }
        }
    }

    // One message: a frame is drawn onto its editor's pixels and acknowledged (null); text is returned.
    private async Task<JsonElement?> ReadAsync(TimeSpan timeout)
    {
        (WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync(timeout);
        if (type == WebSocketMessageType.Text)
        {
            JsonElement message = JsonDocument.Parse(data).RootElement.Clone();
            if (message.TryGetProperty("method", out JsonElement method))
            {
                notifications.Add((method.GetString()!, message.GetProperty("params")));
            }

            return message;
        }

        Frame frame = FrameCodec.Decode(data);
        int id = (int)frame.Header.DocumentId;
        if (shown.TryGetValue(id, out (int Width, int Height, byte[] Pixels) target))
        {
            frames[id] = frames.GetValueOrDefault(id) + 1;
            foreach (FrameRect rect in frame.Rects)
            {
                byte[] raw = rect.Payload.ToArray();
                if (frame.Header.Compression != FrameCompression.None)
                {
                    raw = new byte[rect.Width * rect.Height * 4];
                    LZ4Codec.Decode(rect.Payload.Span, raw);
                }

                for (int row = 0; row < rect.Height && rect.Y + row < target.Height; row++)
                {
                    int width = Math.Min(rect.Width, target.Width - rect.X);
                    Array.Copy(raw, row * rect.Width * 4, target.Pixels, (((rect.Y + row) * target.Width) + rect.X) * 4, width * 4);
                }
            }
        }

        await client.SendAsync($$$"""{"jsonrpc":"2.0","method":"frame/ack","params":{"documentId":{{{id}}},"seq":{{{frame.Header.FrameSeq}}}}}""");
        return null;
    }

    // Frames are BGRA.
    private (int R, int G, int B) Rgb(int editor, int x, int y)
    {
        (int width, _, byte[] pixels) = shown[editor];
        int at = ((y * width) + x) * 4;
        return (pixels[at + 2], pixels[at + 1], pixels[at]);
    }

    private double Luminance(int editor, int x, int y)
    {
        (int r, int g, int b) = Rgb(editor, x, y);
        return (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
    }

    private double Brightest(int editor, int left, int top, int right, int bottom) =>
        Enumerable.Range(left, right - left).SelectMany(x => Enumerable.Range(top, bottom - top).Select(y => Luminance(editor, x, y))).Max();

    private double Darkest(int editor, int left, int top, int right, int bottom) =>
        Enumerable.Range(left, right - left).SelectMany(x => Enumerable.Range(top, bottom - top).Select(y => Luminance(editor, x, y))).Min();

    private string Describe(int editor, int x, int y) => Rgb(editor, x, y).ToString();
}
