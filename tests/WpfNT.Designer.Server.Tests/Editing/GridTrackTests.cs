// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>Phase 15a: Grid track sizes on the rails (grid/track setKind, star-pair resize, sizes in the outline).</summary>
public sealed class GridTrackTests : IAsyncLifetime
{
    // Columns: 100 pixels, then 300 left for * and 2* (100 and 200). Rows: Auto (the 30-high button), then *.
    private const string View = """
        <Grid x:Name="grid" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Width="400" Height="300">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="100"/>
                <ColumnDefinition/>
                <ColumnDefinition Width="2*"/>
            </Grid.ColumnDefinitions>
            <Grid.RowDefinitions>
                <RowDefinition Height="Auto"/>
                <RowDefinition Height="*"/>
            </Grid.RowDefinitions>
            <Button x:Name="b" Height="30" Content="B"/>
        </Grid>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-tracks-").FullName;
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

    private Task Track(string kind, string action, string extra) =>
        designer.Request("grid/track", $$$"""{"documentId":{{{documentId}}},"componentId":"e0","kind":"{{{kind}}}","action":"{{{action}}}",{{{extra}}}}""");

    private async Task<string> Definitions(string collection)
    {
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        return string.Join(" ", lines.Where(l => l.Contains($"<{collection}", StringComparison.Ordinal)).Select(l => l.Trim()));
    }

    private async Task<(string[] Columns, string[] Rows)> OutlineSizes()
    {
        JsonElement grid = (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes")[0];
        return ([.. grid.GetProperty("columnSizes").EnumerateArray().Select(s => s.GetString()!)],
                [.. grid.GetProperty("rowSizes").EnumerateArray().Select(s => s.GetString()!)]);
    }

    [Fact]
    public async Task TheOutlineHasTheSizesAsWritten()
    {
        (string[] columns, string[] rows) = await OutlineSizes();
        Assert.Equal(["100", "*", "2*"], columns);
        Assert.Equal(["Auto", "*"], rows);
    }

    [Fact]
    public async Task OutlineNodesCarryTheirSourceSpans()
    {
        // Phase 15c: the split view maps the caret to elements and back by these spans.
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];
        Assert.Equal(0, nodes[0].GetProperty("sourceStart").GetInt32());
        Assert.Equal(text.TrimEnd().Length, nodes[0].GetProperty("sourceLength").GetInt32());
        JsonElement button = nodes.Single(n => n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == "b");
        int start = button.GetProperty("sourceStart").GetInt32();
        Assert.Equal("<Button x:Name=\"b\" Height=\"30\" Content=\"B\"/>", text.Substring(start, button.GetProperty("sourceLength").GetInt32()));
    }

    [Fact]
    public async Task SetKindKeepsTheTracksSize()
    {
        // Pixel 100 to star: 100 wide next to * (100) and 2* (200), so the weight is 1.
        await Track("column", "setKind", "\"index\":0,\"sizeKind\":\"star\"");
        Assert.Equal("<ColumnDefinition Width=\"*\"/> <ColumnDefinition/> <ColumnDefinition Width=\"2*\"/>", await Definitions("ColumnDefinition"));

        // Star 2* (now 400 * 2/4 = 200 wide) to pixels: 200.
        await Track("column", "setKind", "\"index\":2,\"sizeKind\":\"pixel\"");
        Assert.Equal("<ColumnDefinition Width=\"*\"/> <ColumnDefinition/> <ColumnDefinition Width=\"200\"/>", await Definitions("ColumnDefinition"));

        // Auto rows: the second row becomes Auto, the first pixels (the button's 30).
        await Track("row", "setKind", "\"index\":1,\"sizeKind\":\"auto\"");
        await Track("row", "setKind", "\"index\":0,\"sizeKind\":\"pixel\"");
        Assert.Equal("<RowDefinition Height=\"30\"/> <RowDefinition Height=\"Auto\"/>", await Definitions("RowDefinition"));
        Assert.Equal(["*", "*", "200"], (await OutlineSizes()).Columns);
    }

    [Fact]
    public async Task ResizingBetweenTwoStarTracksKeepsThemStars()
    {
        // Columns 1 (*, 100 wide) and 2 (2*, 200 wide): total weight 3 over 300. Column 1 to 150: 1.5* and 1.5*.
        await Track("column", "resize", "\"index\":1,\"size\":150");
        Assert.Equal("<ColumnDefinition Width=\"100\"/> <ColumnDefinition Width=\"1.5*\"/> <ColumnDefinition Width=\"1.5*\"/>", await Definitions("ColumnDefinition"));

        // A pixel track next to a star one resizes in pixels.
        await Track("column", "resize", "\"index\":0,\"size\":120");
        Assert.StartsWith("<ColumnDefinition Width=\"120\"/>", await Definitions("ColumnDefinition"), StringComparison.Ordinal);

        // One undo step each.
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal("<ColumnDefinition Width=\"100\"/> <ColumnDefinition/> <ColumnDefinition Width=\"2*\"/>", await Definitions("ColumnDefinition"));
    }

    [Fact]
    public async Task SetKindNeedsAKind()
    {
        Assert.Equal(-32602, await designer.ErrorOf("grid/track", $$$"""{"documentId":{{{documentId}}},"componentId":"e0","kind":"column","action":"setKind","index":0}"""));
    }

    // Phase 16m: the rest of Visual Studio's rail menu, on a Grid with children (rows 50, 2* and *; b in row 1, c in
    // row 2, a Border spanning rows 0 and 1).
    private const string Rows = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Width="300" Height="300">
            <Grid.RowDefinitions>
                <RowDefinition Height="50"/>
                <RowDefinition Height="2*" MinHeight="10"/>
                <RowDefinition/>
            </Grid.RowDefinitions>
            <Button x:Name="a" Content="A"/>
            <Button x:Name="b" Grid.Row="1" Content="B" Margin="4"/>
            <Button x:Name="c" Grid.Row="2" Grid.Column="1" Content="C"/>
            <Border x:Name="span" Grid.RowSpan="2" Background="Red"/>
        </Grid>
        """;

    private async Task<int> OpenRows()
    {
        string file = Path.Combine(dir, "Rows.xaml");
        await File.WriteAllTextAsync(file, Rows.ReplaceLineEndings("\n") + "\n");
        return (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
    }

    private async Task<string> RowsAfter(int document, string action, int index)
    {
        await designer.Request("grid/track", $$$"""{"documentId":{{{document}}},"componentId":"e0","kind":"row","action":"{{{action}}}","index":{{{index}}}}""");
        return (await designer.Request("document/text", $$$"""{"documentId":{{{document}}}}""")).GetProperty("text").GetString()!;
    }

    private static string Expected(params (string From, string To)[] changes)
    {
        string text = Rows.ReplaceLineEndings("\n") + "\n";
        foreach ((string from, string to) in changes)
        {
            Assert.Contains(from, text, StringComparison.Ordinal);
            text = text.Replace(from, to, StringComparison.Ordinal);
        }

        return text;
    }

    [Fact]
    public async Task InsertRowBeforeCopiesTheSizeAndMovesTheChildrenOn()
    {
        int document = await OpenRows();
        Assert.Equal(
            Expected(
                ("<RowDefinition Height=\"50\"/>", "<RowDefinition Height=\"50\"/>\n        <RowDefinition Height=\"2*\"/>"),
                ("Grid.Row=\"1\" Content=\"B\"", "Grid.Row=\"2\" Content=\"B\""),
                ("Grid.Row=\"2\" Grid.Column=\"1\"", "Grid.Row=\"3\" Grid.Column=\"1\""),
                ("Grid.RowSpan=\"2\"", "Grid.RowSpan=\"3\"")),
            await RowsAfter(document, "insertBefore", 1));
    }

    [Fact]
    public async Task InsertRowAfterAddsATrackWithoutASizeWhenItHasNone()
    {
        int document = await OpenRows();
        Assert.Equal(
            Expected(("<RowDefinition/>", "<RowDefinition/>\n        <RowDefinition/>")),
            await RowsAfter(document, "insertAfter", 2));

        // After the first row: the Border spanning rows 0 and 1 now spans the new row too.
        int other = await OpenRows();
        Assert.Equal(
            Expected(
                ("<RowDefinition Height=\"50\"/>", "<RowDefinition Height=\"50\"/>\n        <RowDefinition Height=\"50\"/>"),
                ("Grid.Row=\"1\" Content=\"B\"", "Grid.Row=\"2\" Content=\"B\""),
                ("Grid.Row=\"2\" Grid.Column=\"1\"", "Grid.Row=\"3\" Grid.Column=\"1\""),
                ("Grid.RowSpan=\"2\"", "Grid.RowSpan=\"3\"")),
            await RowsAfter(other, "insertAfter", 0));
    }

    [Fact]
    public async Task MovingARowRenumbersTheChildrenOfBothRowsInOneEdit()
    {
        int document = await OpenRows();
        string moved = await RowsAfter(document, "moveAfter", 0);
        Assert.Equal(
            Expected(
                ("<RowDefinition Height=\"50\"/>\n        <RowDefinition Height=\"2*\" MinHeight=\"10\"/>", "<RowDefinition Height=\"2*\" MinHeight=\"10\"/>\n        <RowDefinition Height=\"50\"/>"),
                ("<Button x:Name=\"a\" Content=\"A\"/>", "<Button x:Name=\"a\" Content=\"A\" Grid.Row=\"1\"/>"),
                ("<Button x:Name=\"b\" Grid.Row=\"1\" Content=\"B\" Margin=\"4\"/>", "<Button x:Name=\"b\" Content=\"B\" Margin=\"4\"/>")),
            moved);

        // Moving it back before puts the rows back (b's row is written again, after its other attributes); each move is
        // one undo step.
        Assert.Equal(
            Expected(("<Button x:Name=\"b\" Grid.Row=\"1\" Content=\"B\" Margin=\"4\"/>", "<Button x:Name=\"b\" Content=\"B\" Margin=\"4\" Grid.Row=\"1\"/>")),
            await RowsAfter(document, "moveBefore", 1));
        await designer.Request("undo", $$$"""{"documentId":{{{document}}}}""");
        Assert.Equal(moved, (await designer.Request("document/text", $$$"""{"documentId":{{{document}}}}""")).GetProperty("text").GetString());
    }

    [Fact]
    public async Task DeletingARowMovesItsChildrenIntoThePreviousRow()
    {
        int document = await OpenRows();
        Assert.Equal(
            Expected(
                ("\n        <RowDefinition Height=\"2*\" MinHeight=\"10\"/>", ""),
                ("<Button x:Name=\"b\" Grid.Row=\"1\" Content=\"B\" Margin=\"4\"/>", "<Button x:Name=\"b\" Content=\"B\" Margin=\"4\"/>"),
                ("Grid.Row=\"2\" Grid.Column=\"1\"", "Grid.Row=\"1\" Grid.Column=\"1\""),
                ("<Border x:Name=\"span\" Grid.RowSpan=\"2\" Background=\"Red\"/>", "<Border x:Name=\"span\" Background=\"Red\"/>")),
            await RowsAfter(document, "delete", 1));
    }

    [Fact]
    public async Task OutlineNodesOfAGridsChildrenCarryTheirCells()
    {
        // For Select Row and the Grid Layout menu: the cell as written, 0 and span 1 when unset.
        int document = await OpenRows();
        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{document}}}}""")).GetProperty("nodes").EnumerateArray()];
        string Cell(string name)
        {
            JsonElement cell = nodes.Single(n => n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == name).GetProperty("gridCell");
            return $"{cell.GetProperty("row").GetInt32()},{cell.GetProperty("column").GetInt32()},{cell.GetProperty("rowSpan").GetInt32()},{cell.GetProperty("columnSpan").GetInt32()}";
        }

        Assert.Equal(["0,0,1,1", "1,0,1,1", "2,1,1,1", "0,0,2,1"], new[] { "a", "b", "c", "span" }.Select(Cell));
        Assert.False(nodes[0].TryGetProperty("gridCell", out _));
    }

    [Fact]
    public async Task TrackActionsOtherThanInsertNeedAnIndex()
    {
        Assert.Equal(-32602, await designer.ErrorOf("grid/track", $$$"""{"documentId":{{{documentId}}},"componentId":"e0","kind":"row","action":"moveAfter"}"""));
        Assert.Equal(-32602, await designer.ErrorOf("grid/track", $$$"""{"documentId":{{{documentId}}},"componentId":"e0","kind":"row","action":"moveAfter","index":1}"""));
    }
}
