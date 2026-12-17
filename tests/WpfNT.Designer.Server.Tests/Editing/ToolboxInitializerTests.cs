// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16o: the XAML a drop of each new toolbox item writes (its default initializer and how it is sized), on a
/// Canvas and in a Grid of two 100-wide columns.
/// </summary>
public sealed class ToolboxInitializerTests : IAsyncLifetime
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="800" Height="600">
            <Grid Canvas.Left="400" Canvas.Top="0" Width="200" Height="200">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="100"/>
                    <ColumnDefinition Width="100"/>
                </Grid.ColumnDefinitions>
            </Grid>
        </Canvas>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-toolbox-init-").FullName;
    private TestServer server = null!;
    private Peer designer = null!;
    private string file = null!;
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

    [Theory]
    [InlineData("Calendar", """<Calendar Canvas.Left="10" Canvas.Top="20"/>""")]
    [InlineData("DatePicker", """<DatePicker Canvas.Left="10" Canvas.Top="20"/>""")]
    [InlineData("GridSplitter", """<GridSplitter Width="5" HorizontalAlignment="Center" Canvas.Left="10" Canvas.Top="20" Height="40"/>""")]
    [InlineData("Polygon", """<Polygon Points="0,50 50,0 100,50" Stroke="Black" Canvas.Left="10" Canvas.Top="20" Width="100" Height="100"/>""")]
    [InlineData("Polyline", """<Polyline Points="0,0 50,50 100,0" Stroke="Black" Canvas.Left="10" Canvas.Top="20" Width="100" Height="100"/>""")]
    [InlineData("Path", """<Path Data="M0,0 L50,50" Stroke="Black" Canvas.Left="10" Canvas.Top="20" Width="100" Height="100"/>""")]
    [InlineData("ScrollBar", """<ScrollBar Canvas.Left="10" Canvas.Top="20" Height="120"/>""")]
    [InlineData("Label", """<Label Content="Label" Canvas.Left="10" Canvas.Top="20"/>""")]
    [InlineData("ToggleButton", """<ToggleButton Content="ToggleButton" Canvas.Left="10" Canvas.Top="20"/>""")]
    [InlineData("TextBlock", """<TextBlock TextWrapping="Wrap" Text="TextBlock" Canvas.Left="10" Canvas.Top="20"/>""")]
    [InlineData("TextBox", """<TextBox TextWrapping="Wrap" Text="TextBox" Canvas.Left="10" Canvas.Top="20" Width="120"/>""")]
    [InlineData("ComboBox", """<ComboBox Canvas.Left="10" Canvas.Top="20" Width="120"/>""")]
    [InlineData("Rectangle", """<Rectangle Fill="#FFF4F4F5" Stroke="Black" Canvas.Left="10" Canvas.Top="20" Width="100" Height="100"/>""")]
    [InlineData("Ellipse", """<Ellipse Fill="#FFF4F4F5" Stroke="Black" Canvas.Left="10" Canvas.Top="20" Width="100" Height="100"/>""")]
    [InlineData("Line", """<Line X2="100" Y2="100" Stroke="Black" Canvas.Left="10" Canvas.Top="20" Width="100" Height="100"/>""")]
    [InlineData("Grid", """<Grid Canvas.Left="10" Canvas.Top="20" Width="100" Height="100"/>""")]
    [InlineData("Frame", """<Frame Canvas.Left="10" Canvas.Top="20" Width="100" Height="100"/>""")]
    [InlineData("Separator", """<Separator Canvas.Left="10" Canvas.Top="20" Width="120"/>""")]
    [InlineData("RichTextBox", """
        <RichTextBox Canvas.Left="10" Canvas.Top="20" Width="100" Height="100">
                <FlowDocument>
                    <Paragraph>
                        <Run Text="RichTextBox"/>
                    </Paragraph>
                </FlowDocument>
            </RichTextBox>
        """)]
    [InlineData("ToolBarTray", """
        <ToolBarTray Canvas.Left="10" Canvas.Top="20" Width="100" Height="100">
                <ToolBar/>
            </ToolBarTray>
        """)]
    public async Task ADropOnACanvasWritesTheDefaults(string name, string expected)
    {
        string xaml = await DropAsync(name, "e0", 10, 20);
        Assert.Contains("    " + expected.ReplaceLineEndings("\n") + "\n</Canvas>", xaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GridSplitter", 550, """<GridSplitter Width="5" HorizontalAlignment="Center" Grid.Column="1"/>""")]
    [InlineData("GridSplitter", 450, """<GridSplitter Width="5" HorizontalAlignment="Center"/>""")]
    [InlineData("DatePicker", 450, """<DatePicker Margin="50,30,0,0" HorizontalAlignment="Left" VerticalAlignment="Top"/>""")]
    [InlineData("Calendar", 550, """<Calendar Grid.Column="1" Margin="50,30,0,0" HorizontalAlignment="Left" VerticalAlignment="Top"/>""")]
    public async Task ADropInAGridWritesTheDefaults(string name, double x, string expected)
    {
        string xaml = await DropAsync(name, "e1", x, 30);
        Assert.Contains("        </Grid.ColumnDefinitions>\n        " + expected + "\n    </Grid>", xaml, StringComparison.Ordinal);
    }

    // A Popup has no layout size (it opens in a window of its own, as in WPF): it is listed in the outline without
    // bounds on the surface, and is selected and deleted from there.
    [Fact]
    public async Task APopupDropsAndIsSelectedAndDeletedFromTheOutline()
    {
        string xaml = await DropAsync("Popup", "e0", 10, 20);
        Assert.Contains("""<Popup Canvas.Left="10" Canvas.Top="20" Width="100" Height="100"/>""", xaml, StringComparison.Ordinal);
        JsonElement popup = (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("typeName").GetString() == "Popup");
        string id = popup.GetProperty("componentId").GetString()!;
        bool sized = popup.TryGetProperty("bounds", out JsonElement bounds) && bounds.ValueKind == JsonValueKind.Object && bounds.GetProperty("width").GetDouble() > 0;
        Assert.False(sized, popup.ToString());

        await designer.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{id}}}"]}""");
        await designer.Request("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{id}}}"]}""");
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.DoesNotContain("<Popup", await File.ReadAllTextAsync(file), StringComparison.Ordinal);
    }

    // Hyperlink is an inline (Phase 16r): a toolbox item that drops into a TextBlock (TextContentTests); a control still
    // does not drop into a TextBlock.
    [Fact]
    public async Task AControlDoesNotDropIntoATextBlockButHyperlinkIsAToolboxItem()
    {
        await designer.Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"wpf:TextBlock","parentId":"e0","bounds":{"x":10,"y":250,"width":0,"height":0}}""");
        string textBlock = (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()
            .Single(n => n.GetProperty("typeName").GetString() == "TextBlock").GetProperty("componentId").GetString()!;
        Assert.Equal(-32602, await designer.ErrorOf("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"wpf:Button","parentId":"{{{textBlock}}}","bounds":{"x":12,"y":252,"width":0,"height":0}}"""));
        Assert.Contains(WpfNT.Designer.Server.Editing.Toolbox.Items, i => i.TypeName == "Hyperlink" && i.IsInline);
        // ContextMenu and WebBrowser are toolbox items exactly when WPF NT does not mark them [ToolboxItem(false)].
        Assert.Equal(WpfNT.Designer.Server.Editing.ToolboxRules.IsToolboxItem(typeof(System.Windows.Controls.ContextMenu)), WpfNT.Designer.Server.Editing.Toolbox.Items.Any(i => i.TypeName == "ContextMenu"));
        Assert.Equal(WpfNT.Designer.Server.Editing.ToolboxRules.IsToolboxItem(typeof(System.Windows.Controls.WebBrowser)), WpfNT.Designer.Server.Editing.Toolbox.Items.Any(i => i.TypeName == "WebBrowser"));
    }

    private async Task<string> DropAsync(string name, string parent, double x, double y)
    {
        await designer.Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"wpf:{{{name}}}","parentId":"{{{parent}}}","bounds":{"x":{{{x}}},"y":{{{y}}},"width":0,"height":0}}""");
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        return await File.ReadAllTextAsync(file);
    }
}
