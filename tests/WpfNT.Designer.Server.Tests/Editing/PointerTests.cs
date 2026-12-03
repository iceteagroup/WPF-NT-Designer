// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16l on the server: the hit stack under a point (Alt+click and the Select submenu), resize limits from
/// MinWidth/MaxWidth, a Ctrl drag that copies in one undo step, the default event of the outline's nodes, F2's text
/// editing answers, and the move handle of a selected panel.
/// </summary>
public sealed class PointerTests : IAsyncLifetime
{
    // e0 Canvas; e1 Grid "grid" at 20,20 200x100 with e2 Button "ok" (60x24, top-left in the Grid); e3 Button "limited"
    // at 250,20 80x30 with MinWidth 40 and MaxWidth 120; e4 TextBlock "label" at 250,80; e5 Button "rich" at 250,120
    // with a StackPanel e6 as content; e7 CheckBox "check" at 20,150; e8 GroupBox "group" at 120,150 with Header.
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300" Background="White">
            <Grid x:Name="grid" Canvas.Left="20" Canvas.Top="20" Width="200" Height="100" Background="AliceBlue">
                <Button x:Name="ok" Width="60" Height="24" HorizontalAlignment="Left" VerticalAlignment="Top" Content="OK"/>
            </Grid>
            <Button x:Name="limited" Canvas.Left="250" Canvas.Top="20" Width="80" Height="30" MinWidth="40" MaxWidth="120" Content="Limited"/>
            <TextBlock x:Name="label" Canvas.Left="250" Canvas.Top="80" FontSize="20" FontWeight="Bold" Text="Hello"/>
            <Button x:Name="rich" Canvas.Left="250" Canvas.Top="120" Width="80" Height="30">
                <StackPanel/>
            </Button>
            <CheckBox x:Name="check" Canvas.Left="20" Canvas.Top="150">Agree</CheckBox>
            <GroupBox x:Name="group" Canvas.Left="120" Canvas.Top="150" Width="100" Height="80" Header="Options"/>
        </Canvas>

        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-pointer-").FullName;
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    public async Task InitializeAsync()
    {
        string file = Path.Combine(dir, "View.xaml");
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

    private async Task<string> Text() =>
        (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;

    private async Task<JsonElement> Outline() =>
        (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes");

    private async Task<JsonElement> Begin(string kind, string id, string? handle = null) =>
        await designer.Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"{{{kind}}}",{{{(handle is null ? "" : $"\"handle\":\"{handle}\",")}}}"componentIds":["{{{id}}}"],"pointer":{"x":0,"y":0}}""");

    [Fact]
    public async Task TheHitStackUnderAButtonInAGridIsTheButtonTheGridAndTheRoot()
    {
        JsonElement hit = await designer.Request("selection/hitTest", $$$"""{"documentId":{{{documentId}}},"position":{"x":30,"y":30},"stack":true}""");
        Assert.Equal("e2", hit.GetProperty("componentId").GetString());
        Assert.Equal(["e2", "e1", "e0"], hit.GetProperty("stack").EnumerateArray().Select(e => e.GetString()!));

        // Beside the Button, inside the Grid: the Grid and the root. Without "stack" the answer has none.
        JsonElement beside = await designer.Request("selection/hitTest", $$$"""{"documentId":{{{documentId}}},"position":{"x":150,"y":80},"stack":true}""");
        Assert.Equal(["e1", "e0"], beside.GetProperty("stack").EnumerateArray().Select(e => e.GetString()!));
        JsonElement plain = await designer.Request("selection/hitTest", $$$"""{"documentId":{{{documentId}}},"position":{"x":30,"y":30}}""");
        Assert.False(plain.TryGetProperty("stack", out _));
    }

    [Fact]
    public async Task TheResizeConstraintsComeFromMinWidthAndMaxWidth()
    {
        JsonElement constraints = (await Begin("resize", "e3", "right")).GetProperty("constraints");
        Assert.Equal(40, constraints.GetProperty("minSize").GetProperty("width").GetDouble());
        Assert.Equal(1, constraints.GetProperty("minSize").GetProperty("height").GetDouble());
        Assert.Equal(120, constraints.GetProperty("maxSize").GetProperty("width").GetDouble());
        Assert.Equal(double.MaxValue, constraints.GetProperty("maxSize").GetProperty("height").GetDouble()); // no MaxHeight

        // Without limits: 1 x 1 at least, no maximum.
        JsonElement free = (await Begin("resize", "e1", "right")).GetProperty("constraints");
        Assert.Equal(1, free.GetProperty("minSize").GetProperty("width").GetDouble());
        Assert.False(free.TryGetProperty("maxSize", out _));

        // The server refuses what the client would have clamped.
        string session = (await Begin("resize", "e3", "right")).GetProperty("sessionId").GetString()!;
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("drag/commit", $$$"""{"sessionId":"{{{session}}}","bounds":[{"componentId":"e3","bounds":{"x":250,"y":20,"width":200,"height":30}}]}"""));
        Assert.Contains("MaxWidth", Peer.MessageOf(refused), StringComparison.Ordinal);
        Assert.Equal(View.ReplaceLineEndings("\n"), await Text());

        session = (await Begin("resize", "e3", "right")).GetProperty("sessionId").GetString()!;
        await designer.Request("drag/commit", $$$"""{"sessionId":"{{{session}}}","bounds":[{"componentId":"e3","bounds":{"x":250,"y":20,"width":120,"height":30}}]}""");
        Assert.Contains("""<Button x:Name="limited" Canvas.Left="250" Canvas.Top="20" Width="120" Height="30" MinWidth="40" MaxWidth="120" Content="Limited"/>""", await Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACtrlDragCopiesTheElementWhereItIsDroppedAsOneUndoStep()
    {
        string original = View.ReplaceLineEndings("\n");
        string session = (await Begin("move", "e3")).GetProperty("sessionId").GetString()!;
        await designer.Request("drag/commit", $$$"""{"sessionId":"{{{session}}}","bounds":[{"componentId":"e3","bounds":{"x":300,"y":200,"width":80,"height":30}}],"copy":true}""");
        string after = await Text();
        Assert.Contains("Canvas.Left=\"300\"", after, StringComparison.Ordinal);
        // The original stays; the copy follows the last child with the new position and a name of its own (limited1),
        // everything else as written.
        Assert.Equal(
            original.Replace(
                """    <GroupBox x:Name="group" Canvas.Left="120" Canvas.Top="150" Width="100" Height="80" Header="Options"/>""" + "\n",
                """    <GroupBox x:Name="group" Canvas.Left="120" Canvas.Top="150" Width="100" Height="80" Header="Options"/>""" + "\n" +
                """    <Button x:Name="limited1" Canvas.Left="300" Canvas.Top="200" Width="80" Height="30" MinWidth="40" MaxWidth="120" Content="Limited"/>""" + "\n",
                StringComparison.Ordinal),
            after);

        // The copy is selected; one undo takes it away.
        JsonElement selection = await designer.WaitFor("selection/changed", p => p.GetProperty("componentIds").GetArrayLength() == 1 && p.GetProperty("componentIds")[0].GetString() != "e3");
        Assert.Equal("e9", selection.GetProperty("componentIds")[0].GetString());
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(original, await Text());
    }

    [Fact]
    public async Task ACtrlDragIntoTheGridCopiesWithTheGridsPlacement()
    {
        string session = (await Begin("move", "e3")).GetProperty("sessionId").GetString()!;
        await designer.Request("drag/commit", $$$"""{"sessionId":"{{{session}}}","bounds":[{"componentId":"e3","bounds":{"x":100,"y":60,"width":80,"height":30}}],"targetParentId":"e1","copy":true}""");
        string after = await Text();
        string copy = after[after.IndexOf("<Button x:Name=\"ok\"", StringComparison.Ordinal)..after.IndexOf("</Grid>", StringComparison.Ordinal)];
        Assert.Contains("<Button x:Name=\"limited1\"", copy, StringComparison.Ordinal);
        Assert.DoesNotContain("Canvas.", copy, StringComparison.Ordinal);
        Assert.Contains("Margin=\"80,40,0,0\"", copy, StringComparison.Ordinal);
        // The original is still on the Canvas.
        Assert.Contains("""<Button x:Name="limited" Canvas.Left="250" Canvas.Top="20" """, after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACtrlDragOfAPanelAndItsChildCopiesThePanelOnce()
    {
        string session = (await designer.Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"move","componentIds":["e1","e2"],"pointer":{"x":0,"y":0}}""")).GetProperty("sessionId").GetString()!;
        await designer.Request("drag/commit", $$$"""{"sessionId":"{{{session}}}","bounds":[{"componentId":"e1","bounds":{"x":20,"y":250,"width":200,"height":100}},{"componentId":"e2","bounds":{"x":20,"y":250,"width":60,"height":24}}],"copy":true}""");
        string after = await Text();
        Assert.Equal(1, after.Split("<Grid x:Name=\"grid\"").Length - 1);
        Assert.Equal(1, after.Split("<Button x:Name=\"ok\"").Length - 1);
        // The copy and the element inside it get names of their own.
        Assert.Equal(1, after.Split("<Grid x:Name=\"grid1\"").Length - 1);
        Assert.Equal(1, after.Split("<Button x:Name=\"ok1\"").Length - 1);
    }

    [Fact]
    public async Task CopiesAndPastesGetFreeNumberedNamesAndKeepNamesTheDocumentDoesNotUse()
    {
        await designer.Request("clipboard/copy", $$$"""{"documentId":{{{documentId}}},"componentIds":["e3"]}""");
        await designer.Request("clipboard/paste", $$$"""{"documentId":{{{documentId}}},"targetParentId":"e0"}""");
        await designer.Request("clipboard/paste", $$$"""{"documentId":{{{documentId}}},"targetParentId":"e0"}""");
        string after = await Text();
        Assert.Contains("<Button x:Name=\"limited1\" Canvas.Left=\"260\" Canvas.Top=\"30\"", after, StringComparison.Ordinal);
        Assert.Contains("<Button x:Name=\"limited2\" Canvas.Left=\"260\" Canvas.Top=\"30\"", after, StringComparison.Ordinal);
        Assert.Equal(1, after.Split("x:Name=\"limited\"").Length - 1);

        // Pasted into another document that has no "limited": the name is kept.
        string other = Path.Combine(dir, "Other.xaml");
        await File.WriteAllTextAsync(other, """
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="200" Height="100"/>
            """);
        int second = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(other)}}}}""")).GetProperty("documentId").GetInt32();
        await designer.Request("clipboard/paste", $$$"""{"documentId":{{{second}}},"targetParentId":"e0"}""");
        string pasted = (await designer.Request("document/text", $$$"""{"documentId":{{{second}}}}""")).GetProperty("text").GetString()!;
        Assert.Contains("<Button x:Name=\"limited\"", pasted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACopyPastedIntoAGridDropsTheCanvasPosition()
    {
        // only the new parent's attached properties stay.
        await designer.Request("clipboard/copy", $$$"""{"documentId":{{{documentId}}},"componentIds":["e3"]}""");
        await designer.Request("clipboard/paste", $$$"""{"documentId":{{{documentId}}},"targetParentId":"e1"}""");
        string after = await Text();
        string copy = after[after.IndexOf("x:Name=\"limited1\"", StringComparison.Ordinal)..];
        copy = copy[..copy.IndexOf("/>", StringComparison.Ordinal)];
        Assert.DoesNotContain("Canvas.", copy, StringComparison.Ordinal);
        Assert.Contains("MinWidth=\"40\"", copy, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACtrlDragCopyIntoAParentThatCannotTakeAnotherChildIsRefused()
    {
        // A Button in a Border, copied without a target: the Border has its one child, so nothing is written.
        string file = Path.Combine(dir, "Border.xaml");
        string text = """
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="300" Height="200">
                <Border x:Name="frame" Canvas.Left="20" Canvas.Top="20" Width="100" Height="60">
                    <Button x:Name="inner" Content="Inner"/>
                </Border>
            </Canvas>
            """.ReplaceLineEndings("\n");
        await File.WriteAllTextAsync(file, text);
        int id = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
        string session = (await designer.Request("drag/begin", $$$"""{"documentId":{{{id}}},"kind":"move","componentIds":["e2"],"pointer":{"x":0,"y":0}}""")).GetProperty("sessionId").GetString()!;
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("drag/commit", $$$"""{"sessionId":"{{{session}}}","bounds":[{"componentId":"e2","bounds":{"x":150,"y":120,"width":100,"height":60}}],"copy":true}"""));
        Assert.Contains("Border cannot take another child", Peer.MessageOf(refused), StringComparison.Ordinal);
        Assert.Equal(text, (await designer.Request("document/text", $$$"""{"documentId":{{{id}}}}""")).GetProperty("text").GetString());

        // Dropped on the Canvas (the target), it is copied there.
        session = (await designer.Request("drag/begin", $$$"""{"documentId":{{{id}}},"kind":"move","componentIds":["e2"],"pointer":{"x":0,"y":0}}""")).GetProperty("sessionId").GetString()!;
        await designer.Request("drag/commit", $$$"""{"sessionId":"{{{session}}}","bounds":[{"componentId":"e2","bounds":{"x":150,"y":120,"width":100,"height":60}}],"targetParentId":"e0","copy":true}""");
        string after = (await designer.Request("document/text", $$$"""{"documentId":{{{id}}}}""")).GetProperty("text").GetString()!;
        Assert.Contains("<Button x:Name=\"inner1\" Content=\"Inner\" Canvas.Left=\"150\" Canvas.Top=\"120\"", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OutlineNodesNameTheirDefaultEvent()
    {
        Dictionary<string, string?> events = (await Outline()).EnumerateArray().ToDictionary(
            n => n.GetProperty("componentId").GetString()!,
            n => n.TryGetProperty("defaultEvent", out JsonElement e) ? e.GetString() : null);
        Assert.Equal("Loaded", events["e0"]);
        Assert.Null(events["e1"]); // a Grid below the root: no handler on a double-click
        Assert.Equal("Click", events["e2"]);
        Assert.Equal("Checked", events["e7"]);
    }

    [Fact]
    public async Task F2AnswersWithThePropertyTextBoundsAndFontOrRefusesContentThatIsNotText()
    {
        JsonElement button = await designer.Request("component/textEdit", $$$"""{"documentId":{{{documentId}}},"componentId":"e3"}""");
        Assert.Equal("Content", button.GetProperty("property").GetString());
        Assert.Equal("Limited", button.GetProperty("text").GetString());
        JsonElement bounds = button.GetProperty("bounds");
        // The TextBlock the ContentPresenter shows, inside the Button (250,20 80x30).
        Assert.InRange(bounds.GetProperty("x").GetDouble(), 251, 300);
        Assert.InRange(bounds.GetProperty("y").GetDouble(), 21, 40);
        Assert.InRange(bounds.GetProperty("width").GetDouble(), 10, 78);

        JsonElement text = await designer.Request("component/textEdit", $$$"""{"documentId":{{{documentId}}},"componentId":"e4"}""");
        Assert.Equal("Text", text.GetProperty("property").GetString());
        Assert.Equal("Hello", text.GetProperty("text").GetString());
        Assert.Equal(20, text.GetProperty("fontSize").GetDouble());
        Assert.Equal(700, text.GetProperty("fontWeight").GetInt32());
        Assert.Equal(250, text.GetProperty("bounds").GetProperty("x").GetDouble());

        // Content written as the element's text, and a header.
        Assert.Equal("Agree", (await designer.Request("component/textEdit", $$$"""{"documentId":{{{documentId}}},"componentId":"e7"}""")).GetProperty("text").GetString());
        JsonElement header = await designer.Request("component/textEdit", $$$"""{"documentId":{{{documentId}}},"componentId":"e8"}""");
        Assert.Equal(("Header", "Options"), (header.GetProperty("property").GetString(), header.GetProperty("text").GetString()));

        // A Button whose content is a StackPanel, and a Grid, are refused with a message.
        var rich = await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("component/textEdit", $$$"""{"documentId":{{{documentId}}},"componentId":"e5"}"""));
        Assert.Equal("Button's Content is a StackPanel, not plain text: edit it in the Properties window or the XAML.", Peer.MessageOf(rich));
        var grid = await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("component/textEdit", $$$"""{"documentId":{{{documentId}}},"componentId":"e1"}"""));
        Assert.Equal("Grid has no text to edit on the surface.", Peer.MessageOf(grid));

        // The commit is property/set: one step, the text written in place of the content.
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e7"],"name":"Content","text":"I agree"}""");
        string written = await Text();
        Assert.Equal(View.ReplaceLineEndings("\n").Replace(">Agree</CheckBox>", ">I agree</CheckBox>", StringComparison.Ordinal), written);
        Assert.Equal("I agree", (await designer.Request("component/textEdit", $$$"""{"documentId":{{{documentId}}},"componentId":"e7"}""")).GetProperty("text").GetString());
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(View.ReplaceLineEndings("\n"), await Text());
    }

    [Fact]
    public async Task ATextStartingWithABraceIsWrittenAsTextNotAMarkupExtension()
    {
        string original = View.ReplaceLineEndings("\n");
        // What F2 sends for "{x}": the attribute escape. In an attribute it stays escaped...
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e3"],"name":"Content","text":"{}{x}"}""");
        Assert.Equal(original.Replace("""Content="Limited"/>""", """Content="{}{x}"/>""", StringComparison.Ordinal), await Text());
        Assert.Equal("{x}", (await designer.Request("component/textEdit", $$$"""{"documentId":{{{documentId}}},"componentId":"e3"}""")).GetProperty("text").GetString());

        // ...as the element's text it needs no escape (element text is never a markup extension).
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e7"],"name":"Content","text":"{}{x}"}""");
        Assert.Contains(""">{x}</CheckBox>""", await Text(), StringComparison.Ordinal);
        Assert.Equal("{x}", (await designer.Request("component/textEdit", $$$"""{"documentId":{{{documentId}}},"componentId":"e7"}""")).GetProperty("text").GetString());

        // Spaces at the ends would be lost in element text: refused, nothing written.
        string before = await Text();
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e7"],"name":"Content","text":" padded "}"""));
        Assert.Contains("cannot keep spaces at its ends or line breaks", Peer.MessageOf(refused), StringComparison.Ordinal);
        Assert.Equal(before, await Text());
    }

    [Fact]
    public async Task ASelectedPanelHasAMoveHandleAndAControlHasNone()
    {
        await designer.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"primaryId":"e1"}""");
        JsonElement glyphs = await designer.WaitFor("glyphs/update", p => p.GetProperty("glyphs").EnumerateArray().Any(g => g.GetProperty("componentId").GetString() == "e1"));
        JsonElement move = glyphs.GetProperty("glyphs").EnumerateArray().Single(g => g.GetProperty("kind").GetString() == "containerMove");
        Assert.Equal(("e1", 20d, 20d), (move.GetProperty("componentId").GetString(), move.GetProperty("rect").GetProperty("x").GetDouble(), move.GetProperty("rect").GetProperty("y").GetDouble()));

        await designer.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"primaryId":"e2"}""");
        glyphs = await designer.WaitFor("glyphs/update", p => p.GetProperty("glyphs").EnumerateArray().Any(g => g.GetProperty("componentId").GetString() == "e2"));
        Assert.DoesNotContain(glyphs.GetProperty("glyphs").EnumerateArray(), g => g.GetProperty("kind").GetString() == "containerMove");
    }
}
