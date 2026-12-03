// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using System.Xml.Linq;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16e: a ScrollViewer's content scrolls on the surface (<c>view/scroll</c>), selecting an element scrolled out of
/// view brings it into view, and the offset is design-time view state (16c's map): kept across reloads and a surface
/// host restart, never written to the source.
/// </summary>
public sealed class ScrollViewerTests : IAsyncLifetime
{
    // The viewer shows 200 x 100 at (20, 20) of a 300 x 240 panel: both scroll bars are shown.
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="500" Height="400" Background="White">
            <ScrollViewer x:Name="viewer" Canvas.Left="20" Canvas.Top="20" Width="200" Height="100" HorizontalScrollBarVisibility="Auto">
                <StackPanel x:Name="panel" Width="300">
                    <Border x:Name="top" Height="80" Background="Red"/>
                    <Border x:Name="middle" Height="80" Background="Green"/>
                    <Border x:Name="bottom" Height="80" Background="Blue"/>
                </StackPanel>
            </ScrollViewer>
            <Button x:Name="ok" Canvas.Left="300" Canvas.Top="20" Width="80" Height="24" Content="OK"/>
        </Canvas>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-scroll-").FullName;
    private string file = null!;
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    public async Task InitializeAsync()
    {
        file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync();
        designer = await Peer.ConnectAsync(server);
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();

        // Selection behaviors run with the glyph layer, which needs a viewport.
        await designer.Request("viewport/set", $$$"""{"documentId":{{{documentId}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":500,"height":400}""");
    }

    public async Task DisposeAsync()
    {
        designer.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task ScrollingMovesTheContentsChildren()
    {
        JsonElement viewer = await Node("viewer");
        Assert.True(viewer.GetProperty("isScrollViewer").GetBoolean());
        Assert.False((await Node("ok")).TryGetProperty("isScrollViewer", out _));
        Assert.Equal((20, 100), await Position("middle"));

        Assert.True(await Scroll("viewer", 0, 50));
        Assert.Equal((20, 50), await Position("middle"));
        Assert.Equal((20, -30), await Position("top"));
        Assert.True(designer.Received("document/viewChanged"));

        // Horizontally (Shift+wheel on the client): the 300 wide panel moves left.
        Assert.True(await Scroll("viewer", 30, 0));
        Assert.Equal((-10, 50), await Position("middle"));

        // Past the end of the range nothing moves; up again to the top.
        Assert.False(await Scroll("viewer", 1000, 0) && await Scroll("viewer", 1000, 0));
        Assert.True(await Scroll("viewer", -1000, -1000));
        Assert.Equal((20, 100), await Position("middle"));
        await AssertSourceUnchangedBut();
    }

    [Fact]
    public async Task OnlyAScrollViewerScrolls()
    {
        string id = await Id("ok");
        Assert.Equal(-32602, await designer.ErrorOf("view/scroll", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{id}}}","deltaX":0,"deltaY":10}"""));
    }

    [Fact]
    public async Task TheScrollPositionIsKeptAcrossReloads()
    {
        await Scroll("viewer", 0, 50);
        Assert.Equal((20, 50), await Position("middle"));

        // An attribute edit (in place), then a full reload: the content stays scrolled.
        await SetProperty("ok", "Content", "Go");
        Assert.Equal((20, 50), await Position("middle"));
        await AddButton();
        Assert.Equal((20, 50), await Position("middle"));
        Assert.Contains(Host().ViewState, s => s is { Element: "ScrollViewer", Kind: "ScrollOffset" });

        // A surface host restart (a rebuild, Reload designer): the new host's own layout shows it scrolled.
        int oldHost = server.Server.Hosts.HostProcessId!.Value;
        await server.Server.Hosts.ReloadAsync();
        Assert.NotEqual(oldHost, server.Server.Hosts.HostProcessId!.Value);
        Assert.Equal(50, await HostTop("middle"));
        await AssertSourceUnchangedBut("Content=\"Go\"");
    }

    [Fact]
    public async Task SelectingAHiddenChildScrollsItIntoView()
    {
        // The bottom Border (180 to 260) is below the viewer's 100 high view: selecting it brings it into view.
        (double _, double y) = await Position("bottom");
        Assert.Equal(180, y);
        await Select("bottom");
        (double x, double shown) = await Position("bottom");
        Assert.Equal(20, x);
        JsonElement viewer = (await Node("viewer")).GetProperty("bounds");
        Assert.True(shown >= 20 && shown + 80 <= 20 + viewer.GetProperty("height").GetDouble() + 0.5, $"The selected Border is at {shown}.");

        // Kept like a scrolled offset: the selection moves away and the document reloads.
        await Select("ok");
        await AddButton();
        Assert.Equal(shown, (await Position("bottom")).Y);

        // An element already in view does not scroll it back.
        await Select("bottom");
        Assert.Equal(shown, (await Position("bottom")).Y);
        await AssertSourceUnchangedBut();
    }

    [Fact]
    public async Task TheWheelScrollsAwayFromASelectedChildAndStaysThere()
    {
        // The wheel over the viewer with an element inside selected (the client sends view/scroll): the selected Border
        // goes out of view, and nothing brings it back while it stays selected.
        await Select("top");
        Assert.Equal("top", await Primary());
        Assert.True(await Scroll("viewer", 0, 100));
        Assert.Equal("top", await Primary());
        Assert.Equal((20, 0), await Position("middle"));

        // Edits of the selected element itself (the selection stays on it), a new viewport, and an undo (which keeps the
        // selection on it, without bringing it into view again: the selection did not change).
        await SetProperty("top", "Background", "Orange");
        Assert.Equal("top", await Primary());
        Assert.Equal((20, 0), await Position("middle"));
        await SetProperty("top", "Height", "81");
        Assert.Equal("top", await Primary());
        Assert.Equal((20, 1), await Position("middle"));
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal("top", await Primary());
        Assert.Equal((20, 0), await Position("middle"));
        await designer.Request("viewport/set", $$$"""{"documentId":{{{documentId}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":480,"height":400}""");
        Assert.Equal((20, 0), await Position("middle"));

        // Selecting it again (after something else) brings it into view.
        await Select("ok");
        await Select("top");
        Assert.Equal((20, 100), await Position("middle"));
    }

    // The primary selection's x:Name, from the host's view of the session.
    private async Task<string?> Primary()
    {
        WpfNT.Designer.Server.Documents.SurfaceDocument document = server.Server.Documents.TryGet(documentId, out var d) ? d : throw new InvalidOperationException("No document.");
        int index = document.Editor!.Selection[0];
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        return (string?)XDocument.Parse(text).Root!.DescendantsAndSelf().ElementAt(index).Attribute(x + "Name");
    }

    private HostDocument Host() =>
        server.Server.Documents.TryGet(documentId, out WpfNT.Designer.Server.Documents.SurfaceDocument document) ? document.Host : throw new InvalidOperationException("No document.");

    private async Task<bool> Scroll(string name, double x, double y) =>
        (await designer.Request("view/scroll", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await Id(name)}}}","deltaX":{{{x}}},"deltaY":{{{y}}}}""")).GetProperty("scrolled").GetBoolean();

    private async Task<JsonElement> Node(string name)
    {
        string id = await Id(name);
        return (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()
            .Single(n => n.GetProperty("componentId").GetString() == id);
    }

    private async Task<(double X, double Y)> Position(string name)
    {
        JsonElement bounds = (await Node(name)).GetProperty("bounds");
        return (Math.Round(bounds.GetProperty("x").GetDouble(), 3), Math.Round(bounds.GetProperty("y").GetDouble(), 3));
    }

    // The top of an element in the host's own layout (after a restart, not the session's last one).
    private async Task<double> HostTop(string name)
    {
        int index = int.Parse((await Id(name))[1..], System.Globalization.CultureInfo.InvariantCulture);
        HostElementLayout[] layout = await server.Server.Hosts.LayoutAsync(Host());
        return Math.Round(layout.Single(l => l.Index == index).Y, 3);
    }

    private async Task<string> Id(string name)
    {
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        int index = XDocument.Parse(text).Root!.DescendantsAndSelf().ToList().FindIndex(e => (string?)e.Attribute(x + "Name") == name);
        Assert.True(index >= 0, $"No element is named '{name}'.");
        return $"e{index}";
    }

    private async Task Select(string name)
    {
        string id = await Id(name);
        await designer.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{id}}}"],"primaryId":"{{{id}}}"}""");
    }

    private async Task SetProperty(string name, string property, string text) =>
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{await Id(name)}}}"],"name":"{{{property}}}","text":{{{JsonSerializer.Serialize(text)}}}}""");

    private Task AddButton() =>
        designer.Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"wpf:Button","parentId":"e0","bounds":{"x":300,"y":200,"width":0,"height":0}}""");

    // The view state never reaches the source: only the property grid's edit and the added button do.
    private async Task AssertSourceUnchangedBut(string? edit = null)
    {
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        if (edit is not null)
        {
            Assert.Contains(edit, text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("Offset", text, StringComparison.Ordinal);
        Assert.Contains("<ScrollViewer x:Name=\"viewer\" Canvas.Left=\"20\" Canvas.Top=\"20\" Width=\"200\" Height=\"100\" HorizontalScrollBarVisibility=\"Auto\">", text, StringComparison.Ordinal);
    }
}
