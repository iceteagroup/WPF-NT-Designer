// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>Phase 15a: the context menu's layout commands (layout/arrange) against a real surface host.</summary>
public sealed class ArrangeTests : IAsyncLifetime
{
    private const string View = """
        <Grid x:Name="root" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Width="400" Height="300">
            <Canvas x:Name="canvas">
                <Button x:Name="a" Canvas.Left="10" Canvas.Top="20" Width="60" Height="30" Content="A"/>
                <Button x:Name="b" Canvas.Left="100" Canvas.Top="50" Width="80" Height="40" Content="B"/>
                <Button x:Name="c" Canvas.Left="30" Canvas.Top="120" Width="40" Height="20" Margin="2" HorizontalAlignment="Left" Content="C"/>
            </Canvas>
        </Grid>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-arrange-").FullName;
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
    }

    public async Task DisposeAsync()
    {
        designer.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    private async Task Arrange(string command, string container, params string[] names)
    {
        string[] ids = [.. await Task.WhenAll(names.Select(Id))];
        string type = container.Length == 0 ? string.Empty : $",\"containerType\":\"{container}\"";
        await designer.Request("layout/arrange", $$$"""{"documentId":{{{documentId}}},"componentIds":{{{JsonSerializer.Serialize(ids)}}},"command":"{{{command}}}"{{{type}}}}""");
    }

    private async Task<string> Text() =>
        (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!.ReplaceLineEndings("\n");

    private async Task<string> Line(string name) =>
        (await Text()).Split('\n').Single(l => l.Contains($"x:Name=\"{name}\"", StringComparison.Ordinal)).Trim();

    private async Task<string> Children(string parentName)
    {
        JsonElement[] nodes = await Nodes();
        string parentId = nodes.Single(n => Name(n) == parentName).GetProperty("componentId").GetString()!;
        return string.Join(" ", nodes.Where(n => n.TryGetProperty("parentId", out JsonElement p) && p.GetString() == parentId).Select(n => Name(n) ?? n.GetProperty("typeName").GetString()));
    }

    private async Task<string> Id(string name) => (await Nodes()).Single(n => Name(n) == name).GetProperty("componentId").GetString()!;

    private async Task<JsonElement[]> Nodes() =>
        [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];

    private static string? Name(JsonElement node) => node.TryGetProperty("name", out JsonElement n) ? n.GetString() : null;

    private async Task<string[]> Selection()
    {
        // A panel client attaching gets the document's current selection.
        using Peer panel = await Peer.ConnectAsync(server);
        JsonElement result = await panel.Request("document/attach", $$$"""{"documentId":{{{documentId}}}}""");
        return [.. result.GetProperty("selection").EnumerateArray().Select(e => e.GetString()!)];
    }

    [Fact]
    public async Task AlignsToThePrimaryElement()
    {
        await Arrange("align:left", string.Empty, "a", "b", "c");
        Assert.Equal("<Button x:Name=\"b\" Canvas.Left=\"10\" Canvas.Top=\"50\" Width=\"80\" Height=\"40\" Content=\"B\"/>", await Line("b"));
        Assert.Equal("<Button x:Name=\"c\" Canvas.Left=\"8\" Canvas.Top=\"120\" Width=\"40\" Height=\"20\" Margin=\"2\" HorizontalAlignment=\"Left\" Content=\"C\"/>", await Line("c"));

        await Arrange("align:bottom", string.Empty, "b", "a");
        Assert.Equal("<Button x:Name=\"a\" Canvas.Left=\"10\" Canvas.Top=\"60\" Width=\"60\" Height=\"30\" Content=\"A\"/>", await Line("a"));

        await Arrange("align:center", string.Empty, "b", "a");
        Assert.Equal("<Button x:Name=\"a\" Canvas.Left=\"20\" Canvas.Top=\"60\" Width=\"60\" Height=\"30\" Content=\"A\"/>", await Line("a"));

        // One undo step per command.
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("x:Name=\"a\" Canvas.Left=\"10\" Canvas.Top=\"60\"", await Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakesTheSameSize()
    {
        await Arrange("size:width", string.Empty, "a", "b");
        Assert.Equal("<Button x:Name=\"b\" Canvas.Left=\"100\" Canvas.Top=\"50\" Width=\"60\" Height=\"40\" Content=\"B\"/>", await Line("b"));
        await Arrange("size:both", string.Empty, "c", "a", "b");
        Assert.Equal("<Button x:Name=\"a\" Canvas.Left=\"10\" Canvas.Top=\"20\" Width=\"40\" Height=\"20\" Content=\"A\"/>", await Line("a"));
        Assert.Equal("<Button x:Name=\"b\" Canvas.Left=\"100\" Canvas.Top=\"50\" Width=\"40\" Height=\"20\" Content=\"B\"/>", await Line("b"));
    }

    [Fact]
    public async Task ChangesTheDrawingOrder()
    {
        await Arrange("order:front", string.Empty, "a");
        Assert.Equal("b c a", await Children("canvas"));
        await Arrange("order:back", string.Empty, "c");
        Assert.Equal("c b a", await Children("canvas"));
        await Arrange("order:forward", string.Empty, "c");
        Assert.Equal("b c a", await Children("canvas"));
        await Arrange("order:backward", string.Empty, "a");
        Assert.Equal("b a c", await Children("canvas"));

        // Moving to where it already is changes nothing.
        await Arrange("order:back", string.Empty, "b");
        Assert.Equal("b a c", await Children("canvas"));
        Assert.Equal("<Button x:Name=\"a\" Canvas.Left=\"10\" Canvas.Top=\"20\" Width=\"60\" Height=\"30\" Content=\"A\"/>", await Line("a"));
    }

    [Fact]
    public async Task ResetsLayoutProperties()
    {
        await Arrange("reset:size", string.Empty, "a");
        Assert.Equal("<Button x:Name=\"a\" Canvas.Left=\"10\" Canvas.Top=\"20\" Content=\"A\"/>", await Line("a"));
        await Arrange("reset:margin", string.Empty, "c");
        await Arrange("reset:alignment", string.Empty, "c");
        Assert.Equal("<Button x:Name=\"c\" Canvas.Left=\"30\" Canvas.Top=\"120\" Width=\"40\" Height=\"20\" Content=\"C\"/>", await Line("c"));
        await Arrange("reset:all", string.Empty, "b");
        Assert.Equal("<Button x:Name=\"b\" Content=\"B\"/>", await Line("b"));
    }

    [Fact]
    public async Task GroupsIntoAContainerAndUngroupsWhereTheElementsAre()
    {
        string before = await Text();
        await Arrange("group", "Grid", "b", "a");
        Assert.Equal("Grid c", await Children("canvas"));
        string text = await Text();
        // The element at the corner gets no Margin="0,0,0,0", as in Visual Studio.
        Assert.Contains("""
                    <Grid Canvas.Left="10" Canvas.Top="20" Width="170" Height="70">
                        <Button x:Name="a" Width="60" Height="30" Content="A" HorizontalAlignment="Left" VerticalAlignment="Top"/>
                        <Button x:Name="b" Width="80" Height="40" Content="B" Margin="90,30,0,0" HorizontalAlignment="Left" VerticalAlignment="Top"/>
                    </Grid>
            """.ReplaceLineEndings("\n"), text, StringComparison.Ordinal);

        // The new container is selected.
        string grid = (await Nodes()).Single(n => n.GetProperty("typeName").GetString() == "Grid" && n.TryGetProperty("parentId", out JsonElement p) && p.GetString() != null && Name(n) is null).GetProperty("componentId").GetString()!;
        Assert.Equal([grid], await Selection());

        await designer.Request("layout/arrange", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{grid}}}"],"command":"ungroup"}""");
        Assert.Equal("a b c", await Children("canvas"));
        Assert.Equal("<Button x:Name=\"a\" Width=\"60\" Height=\"30\" Content=\"A\" Canvas.Left=\"10\" Canvas.Top=\"20\"/>", await Line("a"));

        // As in Visual Studio, the Grid's margin and alignments go; b is back at 100,50 with Canvas.Left/Top alone.
        Assert.Equal("<Button x:Name=\"b\" Width=\"80\" Height=\"40\" Content=\"B\" Canvas.Left=\"100\" Canvas.Top=\"50\"/>", await Line("b"));

        // Group and ungroup are one undo step each.
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(before, await Text());
    }

    [Fact]
    public async Task DraggingOutOfAGridIntoACanvasDropsTheGridsMargin()
    {
        await Arrange("group", "Grid", "b", "a");
        string b = await Id("b");
        string canvas = await Id("canvas");
        JsonElement package = await designer.Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"move","componentIds":["{{{b}}}"],"pointer":{"x":0,"y":0}}""");
        await designer.Request("drag/commit", $$$"""{"sessionId":"{{{package.GetProperty("sessionId").GetString()}}}","bounds":[{"componentId":"{{{b}}}","bounds":{"x":300,"y":200,"width":80,"height":40}}],"targetParentId":"{{{canvas}}}"}""");

        // As in Visual Studio: the Grid's Margin and alignments go with it, Canvas.Left/Top place it where it was dropped.
        Assert.Equal("<Button x:Name=\"b\" Width=\"80\" Height=\"40\" Content=\"B\" Canvas.Left=\"300\" Canvas.Top=\"200\"/>", await Line("b"));
    }

    [Fact]
    public async Task GroupsIntoAStackPanelInDocumentOrder()
    {
        await Arrange("group", "StackPanel", "c", "a");
        string text = await Text();
        Assert.True(text.Contains("""
                    <StackPanel Canvas.Left="10" Canvas.Top="20" Width="62" Height="122">
                        <Button x:Name="a" Width="60" Height="30" Content="A"/>
            """.ReplaceLineEndings("\n"), StringComparison.Ordinal), text);
        Assert.Equal("<Button x:Name=\"c\" Width=\"40\" Height=\"20\" HorizontalAlignment=\"Left\" Content=\"C\"/>", await Line("c"));
    }

    [Fact]
    public async Task RefusesWhatCannotWork()
    {
        Assert.Contains("holds one element", await Error(Arrange("group", "Border", "a", "b")), StringComparison.Ordinal);
        Assert.Contains("same parent", await Error(Arrange("group", "Grid", "a", "canvas")), StringComparison.Ordinal);
        Assert.Contains("root", await Error(Arrange("order:front", string.Empty, "root")), StringComparison.Ordinal);
        Assert.Contains("two or more", await Error(Arrange("align:left", string.Empty, "a")), StringComparison.Ordinal);
        Assert.Contains("no elements", await Error(Arrange("ungroup", string.Empty, "a")), StringComparison.Ordinal);
        Assert.Contains("not a layout command", await Error(Arrange("spin", string.Empty, "a")), StringComparison.Ordinal);
    }

    private static async Task<string> Error(Task call)
    {
        InvalidOperationException e = await Assert.ThrowsAsync<InvalidOperationException>(() => call);
        return e.Message;
    }
}
