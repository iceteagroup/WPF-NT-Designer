// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16m: the Document Outline's eye and padlock. <c>d:IsHidden</c> collapses an element on the surface only;
/// <c>d:IsLocked</c> keeps it from being moved, resized, rearranged or deleted. Both are written as one attribute,
/// with the <c>d</c> and <c>mc</c> namespaces declared when missing.
/// </summary>
public sealed class DesignFlagsTests : IAsyncLifetime
{
    // e0 Canvas; e1 Button "a" at 20,20 80x30; e2 Border "panel" at 150,20 120x80 with e3 Button "inner"; e4 Button
    // "shadow", hidden in the source (Visibility="Collapsed"); e5 Grid "grid" (e6 Grid.ColumnDefinitions, e7 and e8
    // ColumnDefinition) with e9 Button "cell" in column 1.
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300" Background="White">
            <Button x:Name="a" Canvas.Left="20" Canvas.Top="20" Width="80" Height="30" Content="A"/>
            <Border x:Name="panel" Canvas.Left="150" Canvas.Top="20" Width="120" Height="80" Background="Gray">
                <Button x:Name="inner" Content="Inner"/>
            </Border>
            <Button x:Name="shadow" Canvas.Left="20" Canvas.Top="200" Width="80" Height="30" Visibility="Collapsed"/>
            <Grid x:Name="grid" Canvas.Left="200" Canvas.Top="150" Width="160" Height="100">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition/>
                    <ColumnDefinition/>
                </Grid.ColumnDefinitions>
                <Button x:Name="cell" Grid.Column="1" Width="40" Height="20" Content="C"/>
            </Grid>
        </Canvas>

        """;

    // Declared beside the other namespaces, one per line as they are (Visual Studio's place for them).
    private const string Namespaces = "\n        xmlns:d=\"http://schemas.microsoft.com/expression/blend/2008\"\n        xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"\n        mc:Ignorable=\"d\"";

    private readonly string dir = Directory.CreateTempSubdirectory("designer-flags-").FullName;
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

    private Task Flags(string ids, string flags) =>
        designer.Request("component/setDesignFlags", $$$"""{"documentId":{{{documentId}}},"componentIds":[{{{ids}}}],{{{flags}}}}""");

    private async Task<string> Text() =>
        (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;

    private async Task<JsonElement> Node(string id) =>
        (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("componentId").GetString() == id);

    private static string Source(params (string From, string To)[] changes)
    {
        string text = View.ReplaceLineEndings("\n");
        foreach ((string from, string to) in changes)
        {
            Assert.Contains(from, text, StringComparison.Ordinal);
            text = text.Replace(from, to, StringComparison.Ordinal);
        }

        return text;
    }

    private static double Width(JsonElement node) => node.GetProperty("bounds").GetProperty("width").GetDouble();

    [Fact]
    public async Task HidingWritesTheFlagWithTheNamespacesAndCollapsesTheElementOnTheSurfaceOnly()
    {
        Assert.Equal(120, Width(await Node("e2")));
        await Flags("\"e2\"", "\"isHidden\":true");
        Assert.Equal(
            Source(
                ("xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"", "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"" + Namespaces),
                ("Background=\"Gray\">", "Background=\"Gray\" d:IsHidden=\"True\">")),
            await Text());

        // Collapsed on the surface, but still in the outline (its eye shows it again); its child goes with it.
        JsonElement panel = await Node("e2");
        Assert.True(panel.GetProperty("isHidden").GetBoolean());
        Assert.Equal(0, Width(panel));
        JsonElement inner = await Node("e3");
        Assert.False(inner.TryGetProperty("isHidden", out _));
        Assert.Equal(0, Width(inner));
        Assert.Equal(80, Width(await Node("e1")));

        // Showing it removes the attribute; the namespaces stay (one attribute edit each way).
        await Flags("\"e2\"", "\"isHidden\":false");
        Assert.Equal(
            Source(("xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"", "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"" + Namespaces)),
            await Text());
        Assert.Equal(120, Width(await Node("e2")));
    }

    [Fact]
    public async Task AHiddenElementStaysCollapsedWhenTheDesignerShowsElementsHiddenInTheSource()
    {
        // The Visibility shadow shows "shadow" on the surface by default; d:IsHidden wins over it.
        Assert.Equal(80, Width(await Node("e4")));
        await Flags("\"e4\"", "\"isHidden\":true");
        Assert.Equal(0, Width(await Node("e4")));
    }

    [Fact]
    public async Task TheRootCannotBeHidden()
    {
        Assert.Equal(-32602, await designer.ErrorOf("component/setDesignFlags", $$$"""{"documentId":{{{documentId}}},"componentIds":["e0"],"isHidden":true}"""));
    }

    [Fact]
    public async Task ALockedElementRefusesMovesResizesArrangingAndDeletingButCanBeSelected()
    {
        await Flags("\"e1\"", "\"isLocked\":true");
        string locked = Source(
            ("xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"", "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"" + Namespaces),
            ("Content=\"A\"/>", "Content=\"A\" d:IsLocked=\"True\"/>"));
        Assert.Equal(locked, await Text());
        Assert.True((await Node("e1")).GetProperty("isLocked").GetBoolean());

        // Selected: a padlock, no grab handles.
        await designer.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"primaryId":"e1"}""");
        JsonElement glyphs = (await designer.WaitFor("glyphs/update", p => p.GetProperty("glyphs").GetArrayLength() > 0)).GetProperty("glyphs");
        string[] kinds = [.. glyphs.EnumerateArray().Select(g => g.GetProperty("kind").GetString()!)];
        Assert.Contains("lock", kinds);
        Assert.DoesNotContain("grabHandle", kinds);

        // A drag gets a package marked locked, and its commit is refused.
        foreach (string kind in new[] { "move", "resize" })
        {
            JsonElement package = await designer.Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"{{{kind}}}"{{{(kind == "resize" ? ",\"handle\":\"right\"" : string.Empty)}}},"componentIds":["e1"],"pointer":{"x":30,"y":30}}""");
            Assert.True(package.GetProperty("constraints").GetProperty("locked").GetBoolean());
            Assert.Equal(-32602, await designer.ErrorOf("drag/commit", $$$"""{"sessionId":"{{{package.GetProperty("sessionId").GetString()}}}","bounds":[{"componentId":"e1","bounds":{"x":60,"y":60,"width":90,"height":30}}]}"""));
        }

        Assert.Equal(-32602, await designer.ErrorOf("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}"""));
        Assert.Equal(-32602, await designer.ErrorOf("clipboard/cut", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}"""));
        Assert.Equal(-32602, await designer.ErrorOf("layout/arrange", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1","e2"],"command":"align:left"}"""));
        Assert.Equal(-32602, await designer.ErrorOf("component/reparent", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"parentId":"e0","index":2}"""));
        Assert.Equal(locked, await Text());

        // Unlocked, it deletes.
        await Flags("\"e1\"", "\"isLocked\":false");
        await designer.Request("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""");
        Assert.DoesNotContain("x:Name=\"a\"", await Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALockedPanelLocksItsChildren()
    {
        await Flags("\"e2\"", "\"isLocked\":true");
        Assert.False((await Node("e3")).TryGetProperty("isLocked", out _));
        Assert.Equal(-32602, await designer.ErrorOf("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["e3"]}"""));
    }

    [Fact]
    public async Task BothFlagsAreOneUndoStep()
    {
        await Flags("\"e1\",\"e2\"", "\"isHidden\":true,\"isLocked\":true");
        string text = await Text();
        Assert.Contains("Content=\"A\" d:IsHidden=\"True\" d:IsLocked=\"True\"/>", text, StringComparison.Ordinal);
        Assert.Contains("Background=\"Gray\" d:IsHidden=\"True\" d:IsLocked=\"True\">", text, StringComparison.Ordinal);
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(View.ReplaceLineEndings("\n"), await Text());
    }

    // Review of Phase 16m: rails, pins and smart tags change a locked element too, so they are refused.
    [Fact]
    public async Task ALockedGridRefusesTrackEditsPinsAndSmartTagCommands()
    {
        await Flags("\"e5\"", "\"isLocked\":true");
        string locked = await Text();
        foreach (string action in new[] { "\"action\":\"insertBefore\",\"index\":0", "\"action\":\"delete\",\"index\":1", "\"action\":\"moveAfter\",\"index\":0", "\"action\":\"resize\",\"index\":0,\"size\":60", "\"action\":\"insert\",\"position\":250" })
        {
            Assert.Equal(-32602, await designer.ErrorOf("grid/track", $$$"""{"documentId":{{{documentId}}},"componentId":"e5","kind":"column",{{{action}}}}"""));
        }

        // Its child is locked with it: no pins.
        Assert.Equal(-32602, await designer.ErrorOf("layout/pin", $$$"""{"documentId":{{{documentId}}},"componentId":"e9","side":"left"}"""));
        JsonElement items = (await designer.Request("action/list", $$$"""{"documentId":{{{documentId}}},"componentId":"e5"}""")).GetProperty("items");
        string method = items.EnumerateArray().First(i => i.GetProperty("kind").GetString() == "method").GetProperty("id").GetString()!;
        Assert.Equal(-32602, await designer.ErrorOf("action/invoke", $$$"""{"documentId":{{{documentId}}},"componentId":"e5","actionId":"{{{method}}}"}"""));
        Assert.Equal(locked, await Text());
    }

    [Fact]
    public async Task ALockedChildRefusesTrackEditsOfItsGrid()
    {
        // Deleting column 1 would move the locked button into column 0.
        await Flags("\"e9\"", "\"isLocked\":true");
        Assert.Equal(-32602, await designer.ErrorOf("grid/track", $$$"""{"documentId":{{{documentId}}},"componentId":"e5","kind":"column","action":"delete","index":1}"""));
        await Flags("\"e9\"", "\"isLocked\":false");
        await designer.Request("grid/track", $$$"""{"documentId":{{{documentId}}},"componentId":"e5","kind":"column","action":"delete","index":1}""");
        Assert.DoesNotContain("ColumnDefinition", await Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFlagAlreadySetIsLeftAsWritten()
    {
        // d:IsLocked="true" (lower case) already locks: locking it again writes nothing.
        string text = Source(
            ("xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"", "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"" + Namespaces),
            ("Content=\"A\"/>", "Content=\"A\" d:IsLocked=\"true\"/>"));
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(text)}}}}""");
        Assert.True((await Node("e1")).GetProperty("isLocked").GetBoolean());
        await Flags("\"e1\"", "\"isLocked\":true");
        Assert.Equal(text, await Text());
    }
}
