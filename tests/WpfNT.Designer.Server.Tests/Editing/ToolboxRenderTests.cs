// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net.WebSockets;
using System.Text.Json;
using K4os.Compression.LZ4;
using WpfNT.Designer.Protocol.Frames;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16o step 1: the render check of the controls of Visual Studio's "All WPF Controls" list that the toolbox did
/// not have. Each one is loaded on its own by the surface host, at a size, on a grey background, and rendered. A
/// control that draws something in WPF must change pixels inside its box; the ones WPF itself draws nothing for
/// (MediaElement and Frame without a source, a closed Popup) must load without a problem. A control WPF NT cannot
/// load is a gap (reported to the owner, left out of the toolbox): its test asserts the failure, so a WPF NT fix
/// turns it red and the control can then be added.
/// </summary>
public sealed class ToolboxRenderTests : IAsyncLifetime
{
    private const string Xmlns = """xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" """;
    private const int Width = 200;
    private const int Height = 150;
    private static readonly byte[] Grey = [0x80, 0x80, 0x80, 0xFF];

    private readonly string dir = Directory.CreateTempSubdirectory("designer-toolbox-render-").FullName;
    private TestServer server = null!;
    private TestClient client = null!;
    private int nextId = 10;

    // Each control that draws: its markup, the box it must stay in (from the top left corner; the size it was given,
    // or a little more than its natural size), how many distinct colours and changed pixels it must at least draw
    // there (about half of what WPF NT draws, so other fonts pass), and at most (lines, not areas). A control that only
    // filled its background would have one or two colours (background, border), so it fails.
    public static TheoryData<string, string, int, int, int, int, int> Drawing => new()
    {
        { "RichTextBox", """<RichTextBox Width="120" Height="80"><FlowDocument><Paragraph><Run Text="RichTextBox"/></Paragraph></FlowDocument></RichTextBox>""", 120, 80, 20, 5000, int.MaxValue },
        { "Calendar", "<Calendar/>", Width, Height, 50, 10000, int.MaxValue },
        { "DatePicker", "<DatePicker/>", 140, 30, 30, 800, int.MaxValue },
        { "DocumentViewer", """<DocumentViewer Width="180" Height="140"/>""", 180, 140, 50, 10000, int.MaxValue },
        { "FlowDocumentReader", """<FlowDocumentReader Width="180" Height="140"/>""", 180, 140, 20, 300, int.MaxValue },
        { "FlowDocumentScrollViewer", """<FlowDocumentScrollViewer Width="180" Height="140"/>""", 180, 140, 5, 1000, int.MaxValue },
        { "FlowDocumentPageViewer", """<FlowDocumentPageViewer Width="180" Height="140"/>""", 180, 140, 20, 300, int.MaxValue },
        { "ToolBarTray", """<ToolBarTray Width="180" Height="30"><ToolBar/></ToolBarTray>""", 180, 30, 6, 2000, int.MaxValue },
        { "ScrollBar", """<ScrollBar Width="18" Height="100"/>""", 18, 100, 5, 800, int.MaxValue },
        { "ContentControl", """<ContentControl Width="120" Height="40" Content="ContentControl"/>""", 120, 40, 15, 150, int.MaxValue },
        { "Polygon", """<Polygon Points="0,50 50,0 100,50" Stroke="Black" Fill="LightBlue"/>""", 110, 60, 4, 1500, int.MaxValue },
        { "Polyline", """<Polyline Points="0,0 50,50 100,0" Stroke="Black"/>""", 110, 60, 2, 150, 600 },
        { "Path", """<Path Data="M0,0 L50,50" Stroke="Black"/>""", 60, 60, 2, 80, 400 },
        { "FrameWithContent", """<Frame Width="120" Height="80"><Frame.Content><TextBlock Text="Frame" Background="Red"/></Frame.Content></Frame>""", 120, 80, 10, 5000, int.MaxValue },
        // ContextMenu is a property value, not a toolbox item (16q/16n): it loads as one.
        { "ContextMenuAsAProperty", """<Button Content="Button" Width="80" Height="24"><Button.ContextMenu><ContextMenu><MenuItem Header="Item"/></ContextMenu></Button.ContextMenu></Button>""", 80, 24, 10, 1000, int.MaxValue },
        { "Hyperlink", """<TextBlock><Hyperlink>Hyperlink</Hyperlink></TextBlock>""", 80, 20, 10, 120, int.MaxValue },
    };

    // Controls WPF draws as one flat area (a GridSplitter, an InkCanvas without strokes): their whole box in exactly
    // WPF's colour, nothing outside it.
    public static TheoryData<string, string, int, int, uint> Filling => new()
    {
        { "GridSplitter", """<GridSplitter Width="5" HorizontalAlignment="Center" Height="100"/>""", 5, 100, 0xFFF0F0F0 }, // SystemColors.ControlBrush
        { "InkCanvas", """<InkCanvas Width="120" Height="80"/>""", 120, 80, 0xFFFFFFFF },
    };

    // WPF draws nothing for these either (no source to show; a popup opens in its own window, not in place).
    public static TheoryData<string, string> Blank => new()
    {
        { "Frame", """<Frame Width="120" Height="80"/>""" },
        { "MediaElement", """<MediaElement Width="120" Height="80"/>""" },
        { "Popup", """<Popup Width="120" Height="80"/>""" },
        { "Viewport3D", """<Viewport3D Width="120" Height="80"/>""" },
    };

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

    [Theory]
    [MemberData(nameof(Drawing))]
    public async Task TheControlLoadsAndDraws(string name, string markup, int boxWidth, int boxHeight, int minColours, int minChanged, int maxChanged)
    {
        var expect = new Expect(boxWidth, boxHeight, minColours, minChanged, maxChanged);
        (JsonElement opened, byte[] pixels) = await RenderAsync(name, markup);
        Assert.Equal(0, opened.GetProperty("diagnostics").GetArrayLength());
        Drawn drawn = Measure(pixels, expect.BoxWidth, expect.BoxHeight);
        Assert.True(drawn.Outside == 0, $"{name} drew {drawn.Outside} pixels outside its {expect.BoxWidth} x {expect.BoxHeight} box");
        Assert.True(drawn.Inside >= expect.MinChanged, $"{name} changed {drawn.Inside} pixels, at least {expect.MinChanged} expected");
        Assert.True(drawn.Inside <= expect.MaxChanged, $"{name} changed {drawn.Inside} pixels, at most {expect.MaxChanged} expected");
        Assert.True(drawn.Colours >= expect.MinColours, $"{name} drew {drawn.Colours} colours, at least {expect.MinColours} expected");
    }

    // The check itself: a control that only fills its box with its background (a plain Border with a border) fails it.
    [Fact]
    public async Task OnlyFillingTheBackgroundIsNotDrawing()
    {
        (_, byte[] pixels) = await RenderAsync("FilledBorder", """<Border Width="120" Height="80" Background="White" BorderBrush="#FFABADB3" BorderThickness="1"/>""");
        Drawn drawn = Measure(pixels, 120, 80);
        Assert.Equal(120 * 80, drawn.Inside);
        Assert.True(drawn.Colours < 3, $"a filled Border drew {drawn.Colours} colours");
        Assert.All(Drawing, row =>
        {
            var expect = new Expect((int)row[2], (int)row[3], (int)row[4], (int)row[5], (int)row[6]);
            Assert.True(expect.MinColours >= 2 && (drawn.Colours < expect.MinColours || expect.MaxChanged < drawn.Inside), $"{row[0]} would pass a filled Border");
        });
    }

    [Theory]
    [MemberData(nameof(Filling))]
    public async Task TheControlFillsItsBoxAsInWpf(string name, string markup, int width, int height, uint colour)
    {
        (JsonElement opened, byte[] pixels) = await RenderAsync(name, markup);
        Assert.Equal(0, opened.GetProperty("diagnostics").GetArrayLength());
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                uint expected = x < width && y < height ? colour : 0xFF808080;
                uint actual = BitConverter.ToUInt32(pixels, ((y * Width) + x) * 4); // BGRA bytes: 0xAARRGGBB
                Assert.True(expected == actual, $"{name}: ({x}, {y}) is {actual:X8}, {expected:X8} expected");
            }
        }
    }

    // A red triangle on a perspective camera: red pixels in about half of their bounding box (a triangle, not the
    // viewport's background), inside the viewport.
    [Fact]
    public async Task Viewport3DDrawsItsModel()
    {
        (JsonElement opened, byte[] pixels) = await RenderAsync("Viewport3DModel", """
            <Viewport3D Width="180" Height="140">
              <Viewport3D.Camera><PerspectiveCamera Position="0,0,4" LookDirection="0,0,-1" FieldOfView="60"/></Viewport3D.Camera>
              <ModelVisual3D><ModelVisual3D.Content><Model3DGroup><AmbientLight Color="White"/><GeometryModel3D>
                <GeometryModel3D.Geometry><MeshGeometry3D Positions="-1,-1,0 1,-1,0 0,1,0" TriangleIndices="0 1 2"/></GeometryModel3D.Geometry>
                <GeometryModel3D.Material><DiffuseMaterial Brush="Red"/></GeometryModel3D.Material>
              </GeometryModel3D></Model3DGroup></ModelVisual3D.Content></ModelVisual3D>
            </Viewport3D>
            """);
        Assert.Equal(0, opened.GetProperty("diagnostics").GetArrayLength());
        Drawn drawn = Measure(pixels, 180, 140);
        Assert.Equal(0, drawn.Outside);
        int red = 0, left = Width, top = Height, right = -1, bottom = -1;
        for (int i = 0; i < Width * Height; i++)
        {
            if (pixels[i * 4] < 0x40 && pixels[(i * 4) + 1] < 0x40 && pixels[(i * 4) + 2] > 0xC0)
            {
                red++;
                (left, top, right, bottom) = (Math.Min(left, i % Width), Math.Min(top, i / Width), Math.Max(right, i % Width), Math.Max(bottom, i / Width));
            }
        }

        int area = (right - left + 1) * (bottom - top + 1);
        Assert.True(red >= 1500, $"{red} red pixels");
        Assert.True(red >= area * 0.35 && red <= area * 0.65, $"{red} red pixels in a {right - left + 1} x {bottom - top + 1} box: not a triangle");
    }

    [Theory]
    [MemberData(nameof(Blank))]
    public async Task TheControlLoadsAndDrawsNothingAsInWpf(string name, string markup)
    {
        (JsonElement opened, byte[] pixels) = await RenderAsync(name, markup);
        Assert.Equal(0, opened.GetProperty("diagnostics").GetArrayLength());
        Assert.All(Enumerable.Range(0, Width * Height), i => Assert.True(pixels.AsSpan(i * 4, 4).SequenceEqual(Grey)));
    }

    /// <summary>
    /// WPF NT gap (reported, left out of the toolbox): WPF's Internet Explorer WebBrowser is an ActiveX control, which WPF
    /// NT does not host; creating one throws PlatformNotSupportedException.
    /// </summary>
    [Fact]
    public async Task WebBrowserIsAWpfNtGap()
    {
        // WPF NT hosts no ActiveX controls on any platform: WPF's Internet Explorer WebBrowser throws when created.
        // On a thread of its own, STA on Windows: there WPF NT asks for an STA thread before it gets to the control
        // (the test's own thread is MTA), and a control is made on a UI thread anyway.
        Exception? thrown = null;
        Thread thread = new(() =>
        {
            try
            {
                _ = new System.Windows.Controls.WebBrowser();
            }
            catch (Exception e)
            {
                thrown = e;
            }
        });
        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }

        thread.Start();
        thread.Join();
        Assert.IsType<PlatformNotSupportedException>(thrown);

        // The document still opens: the element is reported as not loaded, and says why.
        (JsonElement document, _) = await RenderAsync("WebBrowser", """<WebBrowser Width="120" Height="80"/>""");
        JsonElement diagnostic = Assert.Single(document.GetProperty("diagnostics").EnumerateArray());
        Assert.Equal("element-load", diagnostic.GetProperty("code").GetString());
        Assert.Equal("System.PlatformNotSupportedException", diagnostic.GetProperty("exception").GetProperty("type").GetString());
        (JsonElement opened, _) = await RenderAsync("AfterWebBrowser", "<Button Content=\"OK\"/>");
        Assert.Equal(0, opened.GetProperty("diagnostics").GetArrayLength());

        // WebBrowser is a toolbox item exactly when WPF NT does not mark it [ToolboxItem(false)].
        Assert.Equal(WpfNT.Designer.Server.Editing.ToolboxRules.IsToolboxItem(typeof(System.Windows.Controls.WebBrowser)), WpfNT.Designer.Server.Editing.Toolbox.Items.Any(i => i.TypeName == "WebBrowser"));
    }

    // The changed (not background) pixels inside the box at the top left corner and outside it, and the distinct
    // colours inside it.
    private static Drawn Measure(byte[] pixels, int boxWidth, int boxHeight)
    {
        int inside = 0, outside = 0;
        var colours = new HashSet<uint>();
        for (int i = 0; i < Width * Height; i++)
        {
            if (pixels.AsSpan(i * 4, 4).SequenceEqual(Grey))
            {
                continue;
            }

            if (i % Width < boxWidth && i / Width < boxHeight)
            {
                inside++;
                colours.Add(BitConverter.ToUInt32(pixels, i * 4));
            }
            else
            {
                outside++;
            }
        }

        return new Drawn(inside, outside, colours.Count);
    }

    private async Task<(JsonElement Opened, byte[] Pixels)> RenderAsync(string name, string markup)
    {
        string file = Path.Combine(dir, name + ".xaml");
        await File.WriteAllTextAsync(file, $"""
            <Grid {Xmlns} Width="{Width}" Height="{Height}" Background="Gray">
              <Grid HorizontalAlignment="Left" VerticalAlignment="Top">
            {markup}
              </Grid>
            </Grid>
            """);
        JsonElement opened = await Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""");
        int documentId = opened.GetProperty("documentId").GetInt32();

        // Frame navigation and other dispatcher work finish before the frame is rendered on demand.
        await client.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{nextId++}}},"method":"viewport/set","params":{"documentId":{{{documentId}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":{{{Width}}},"height":{{{Height}}}}}""");
        byte[] pixels = new byte[Width * Height * 4];
        while (true)
        {
            (WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync(TimeSpan.FromSeconds(60));
            if (type != WebSocketMessageType.Binary)
            {
                continue;
            }

            Frame frame = FrameCodec.Decode(data);
            if (frame.Header.DocumentId != (uint)documentId || frame.Rects.Count == 0)
            {
                continue;
            }

            Assert.Equal((Width, Height), (frame.Rects[0].Width, frame.Rects[0].Height));
            LZ4Codec.Decode(frame.Rects[0].Payload.Span, pixels);
            return (opened, pixels);
        }
    }

    private async Task<JsonElement> Request(string method, string parameters)
    {
        int id = nextId++;
        await client.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"{{{method}}}","params":{{{parameters}}}}""");
        while (true)
        {
            (WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync(TimeSpan.FromSeconds(60));
            if (type == WebSocketMessageType.Text && JsonDocument.Parse(data).RootElement is { } message
                && message.TryGetProperty("id", out JsonElement responseId) && responseId.GetInt32() == id)
            {
                return message.TryGetProperty("error", out JsonElement error) ? throw new InvalidOperationException(error.ToString()) : message.GetProperty("result").Clone();
            }
        }
    }
}

/// <summary>What a drawing control must draw (see <see cref="ToolboxRenderTests.Drawing"/>).</summary>
internal sealed record Expect(int BoxWidth, int BoxHeight, int MinColours, int MinChanged, int MaxChanged = int.MaxValue);

internal readonly record struct Drawn(int Inside, int Outside, int Colours);
