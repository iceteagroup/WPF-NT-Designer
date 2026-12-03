// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace WpfNT.Designer.Server.Tests.Mcp;

/// <summary>
/// Phase 14 done-when: an agent drives the designer through the official MCP client on a sample window. It lists the
/// documents, adds a Button into a Grid cell, sets its Content, renders the window and reads the XAML back, while the
/// open designer follows every step.
/// </summary>
public sealed class McpEndToEndTests
{
    private const string Window = """
        <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Title="Orders" Width="420" Height="260">
            <Grid x:Name="form" Margin="8">
                <Grid.RowDefinitions>
                    <RowDefinition Height="Auto"/>
                    <RowDefinition Height="Auto"/>
                </Grid.RowDefinitions>
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="120"/>
                    <ColumnDefinition/>
                </Grid.ColumnDefinitions>
                <Label Content="Customer"/>
                <TextBox x:Name="customer" Grid.Column="1"/>
            </Grid>
        </Window>
        """;

    [Fact]
    public async Task AnAgentAddsAButtonToAGridCellAndChecksTheResult()
    {
        await using McpFixture mcp = await McpFixture.StartAsync(Window);

        // List: the window open in the designer.
        JsonElement document = (await mcp.Call("wpf_list_documents", new { })).GetProperty("documents").EnumerateArray().Single();
        int id = document.GetProperty("document").GetInt32();
        Assert.Equal("Window", document.GetProperty("rootType").GetString());

        // Add a Button into row 1, column 1 of the Grid, then set its Content: two undo steps.
        string button = (await mcp.Call("wpf_add_component", new { document = id, type = "Button", parent = "form", placement = new { row = 1, column = 1 } })).GetProperty("element").GetString()!;
        await mcp.Call("wpf_set_properties", new { document = id, element = button, values = new { Content = "Place order", HorizontalAlignment = "Right" } });

        // The open designer saw both changes.
        await mcp.Designer.WaitFor("document/sourceChanged", p => p.GetProperty("documentId").GetInt32() == id);
        await mcp.Designer.WaitFor("document/sourceChanged", p => p.GetProperty("documentId").GetInt32() == id && p.GetProperty("edits").GetRawText().Contains("Place order", StringComparison.Ordinal));

        // The outline places it in the cell.
        JsonElement added = (await mcp.Call("wpf_get_outline", new { document = id })).GetProperty("elements").EnumerateArray().Single(e => e.GetProperty("id").GetString() == button);
        Assert.Equal((1, 1), (added.GetProperty("slot").GetProperty("row").GetInt32(), added.GetProperty("slot").GetProperty("column").GetInt32()));

        // Render: a PNG of the window's size.
        CallToolResult render = await mcp.CallRaw("wpf_render", new { document = id });
        byte[] png = render.Content.OfType<ImageContentBlock>().Single().DecodedData.ToArray();
        Assert.Equal((420, 260), (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20))));

        // Read the XAML: one Button, written by the designer's serializer, nothing else changed.
        string source = McpFixture.Text(await mcp.CallRaw("wpf_get_source", new { document = id }));
        Assert.Equal(
            Window.ReplaceLineEndings("\n").Replace(
                "        <TextBox x:Name=\"customer\" Grid.Column=\"1\"/>\n",
                "        <TextBox x:Name=\"customer\" Grid.Column=\"1\"/>\n        <Button Content=\"Place order\" Grid.Row=\"1\" Grid.Column=\"1\" HorizontalAlignment=\"Right\"/>\n",
                StringComparison.Ordinal),
            source);

        // Not saved until asked.
        Assert.Equal(Window.ReplaceLineEndings("\n"), await File.ReadAllTextAsync(mcp.File));
        await mcp.Call("wpf_save", new { document = id });
        Assert.Equal(source, await File.ReadAllTextAsync(mcp.File));
    }
}
