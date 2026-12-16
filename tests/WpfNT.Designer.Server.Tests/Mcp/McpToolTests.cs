// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace WpfNT.Designer.Server.Tests.Mcp;

/// <summary>
/// Phase 14: each MCP tool through the official SDK client against a document open in a designer. Writes are checked
/// against golden XAML, as one undo step each, and reach the open designer as source changes.
/// </summary>
public sealed class McpToolTests : IAsyncLifetime
{
    private McpFixture mcp = null!;

    private int Doc => mcp.DocumentId;

    public async Task InitializeAsync() => mcp = await McpFixture.StartAsync();

    public async Task DisposeAsync() => await mcp.DisposeAsync();

    [Fact]
    public async Task TheToolsHaveTheNamesSharedWithTheWinFormsDesigner()
    {
        IList<McpClientTool> tools = await mcp.Client.ListToolsAsync(cancellationToken: TestServer.Timeout());
        Assert.Equal(
            [
                "wpf_add_component", "wpf_apply", "wpf_check", "wpf_delete", "wpf_get_context",
                "wpf_get_data_context", "wpf_get_outline", "wpf_get_properties", "wpf_get_source", "wpf_invoke_command",
                "wpf_list_commands", "wpf_list_documents", "wpf_list_events", "wpf_list_resources", "wpf_list_toolbox",
                "wpf_move", "wpf_open_document", "wpf_render", "wpf_resize", "wpf_save",
                "wpf_set_event", "wpf_set_preview", "wpf_set_properties", "wpf_set_selection", "wpf_write_source",
            ],
            tools.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(tools, t => Assert.False(string.IsNullOrWhiteSpace(t.Description)));
    }

    [Fact]
    public async Task ListDocumentsShowsTheOpenOnes()
    {
        JsonElement d = (await mcp.Call("wpf_list_documents", new { })).GetProperty("documents").EnumerateArray().Single();
        Assert.Equal(Doc, d.GetProperty("document").GetInt32());
        Assert.Equal(mcp.File, d.GetProperty("path").GetString());
        Assert.Equal("UserControl", d.GetProperty("rootType").GetString());
        Assert.True(d.GetProperty("editable").GetBoolean());
        Assert.False(d.GetProperty("unsaved").GetBoolean());

        // Only open documents: anything else is refused.
        Assert.Contains("is not open in a designer", await mcp.Error("wpf_get_source", new { document = 99 }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheOutlineGivesEachElementsPanelSlot()
    {
        JsonElement[] elements = [.. (await mcp.Call("wpf_get_outline", new { document = Doc })).GetProperty("elements").EnumerateArray()];
        JsonElement E(string name) => elements.Single(e => e.TryGetProperty("name", out JsonElement n) && n.GetString() == name);

        Assert.Equal("e0", elements[0].GetProperty("id").GetString());
        Assert.False(elements[0].TryGetProperty("slot", out _));
        JsonElement grid = E("layout").GetProperty("grid");
        Assert.Equal(2, grid.EnumerateObject().Count());
        Assert.Equal(2, grid.GetProperty("rows").GetInt32());
        Assert.Equal(2, grid.GetProperty("columns").GetInt32());

        JsonElement title = E("title").GetProperty("slot");
        Assert.Equal(("Grid", 0, 0, 1, 2), (title.GetProperty("panel").GetString(), title.GetProperty("row").GetInt32(), title.GetProperty("column").GetInt32(), title.GetProperty("rowSpan").GetInt32(), title.GetProperty("columnSpan").GetInt32()));
        JsonElement badge = E("badge");
        Assert.Equal(("Canvas", "10", "10"), (badge.GetProperty("slot").GetProperty("panel").GetString(), badge.GetProperty("slot").GetProperty("left").GetString(), badge.GetProperty("slot").GetProperty("top").GetString()));
        Assert.Equal("40", badge.GetProperty("layout").GetProperty("Width").GetString());
        Assert.Equal(40, badge.GetProperty("bounds").GetProperty("width").GetDouble());
        Assert.Equal("Top", E("stack").GetProperty("slot").GetProperty("dock").GetString());
        Assert.Equal(("StackPanel", 0), (E("ok").GetProperty("slot").GetProperty("panel").GetString(), E("ok").GetProperty("slot").GetProperty("index").GetInt32()));
        Assert.Equal("stack", elements.Single(e => e.GetProperty("id").GetString() == E("ok").GetProperty("parent").GetString()).GetProperty("name").GetString());
    }

    [Fact]
    public async Task PropertiesIncludeAttachedOnesAndFilter()
    {
        JsonElement ok = await mcp.Call("wpf_get_properties", new { document = Doc, element = "ok", filter = "Content" });
        JsonElement content = ok.GetProperty("properties").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Content");
        Assert.Equal(("OK", "local", true), (content.GetProperty("value").GetString(), content.GetProperty("source").GetString(), content.GetProperty("bindable").GetBoolean()));

        JsonElement title = await mcp.Call("wpf_get_properties", new { document = Doc, element = "title", filter = "Grid." });
        Assert.Contains(title.GetProperty("properties").EnumerateArray(), p => p.GetProperty("name").GetString() == "Grid.ColumnSpan" && p.GetProperty("value").GetString() == "2");

        string missing = await mcp.Error("wpf_get_properties", new { document = Doc, element = "nothing" });
        Assert.Contains("No element 'nothing'", missing, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenderReturnsAPngOfTheDocument()
    {
        foreach ((double zoom, int width, int height) in new[] { (1d, 400, 300), (2d, 800, 600) })
        {
            CallToolResult result = await mcp.CallRaw("wpf_render", new { document = Doc, zoom });
            Assert.NotEqual(true, result.IsError);
            ImageContentBlock image = result.Content.OfType<ImageContentBlock>().Single();
            Assert.Equal("image/png", image.MimeType);
            byte[] png = image.DecodedData.ToArray();
            Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, png[..4]);
            Assert.Equal(width, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
            Assert.Equal(height, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
        }
    }

    [Fact]
    public async Task RenderWorksWhileTheDesignerStreamsCompressedFrames()
    {
        // The open designer's view streams LZ4 frames from the same surface host; the agent's render asks for raw
        // pixels and must get them (the host once kept the first request's compression for every later frame).
        await mcp.Designer.Request("viewport/set", $$$"""{"documentId":{{{Doc}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":1200,"height":800}""");
        await mcp.Designer.WaitForFrame();
        foreach ((double zoom, int width) in new[] { (1d, 400), (0.5d, 200) })
        {
            CallToolResult result = await mcp.CallRaw("wpf_render", new { document = Doc, zoom });
            Assert.NotEqual(true, result.IsError);
            byte[] png = result.Content.OfType<ImageContentBlock>().Single().DecodedData.ToArray();
            Assert.Equal(width, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        }
    }

    [Fact]
    public async Task TheSourceAndTheToolboxCanBeRead()
    {
        CallToolResult source = await mcp.CallRaw("wpf_get_source", new { document = Doc });
        Assert.Equal(McpFixture.View.ReplaceLineEndings("\n"), McpFixture.Text(source));
        JsonElement[] items = [.. (await mcp.Call("wpf_list_toolbox", new { document = Doc })).GetProperty("items").EnumerateArray()];
        Assert.Contains(items, i => i.GetProperty("id").GetString() == "wpf:Button" && i.GetProperty("type").GetString() == "System.Windows.Controls.Button");
    }

    [Fact]
    public async Task AddPlacesByPanelSlotOneUndoStepEach()
    {
        string Element(JsonElement r) => r.GetProperty("element").GetString()!;
        Assert.Equal("Button", (await mcp.Call("wpf_add_component", new { document = Doc, type = "Button", parent = "layout", placement = new { row = 0, column = 1 } })).GetProperty("type").GetString());
        await mcp.Call("wpf_add_component", new { document = Doc, type = "wpf:Ellipse", parent = "board", placement = new { left = 60, top = 30, width = 20, height = 20 } });
        await mcp.Call("wpf_add_component", new { document = Doc, type = "TextBox", parent = "dock", placement = new { dock = "Bottom" } });
        string first = Element(await mcp.Call("wpf_add_component", new { document = Doc, type = "CheckBox", parent = "stack", placement = new { index = 0 } }));
        Assert.Matches("^e\\d+$", first);
        await mcp.CheckGolden("add.xaml");

        // Refused: a placement of another panel, WinForms concepts, an unknown type.
        Assert.Contains("places a child of a Canvas, but the parent is a Grid", await mcp.Error("wpf_add_component", new { document = Doc, type = "Button", parent = "layout", placement = new { left = 5 } }), StringComparison.Ordinal);
        Assert.Contains("WinForms concept", await mcp.Error("wpf_add_component", new { document = Doc, type = "Button", parent = "board", placement = new { location = "10,10" } }), StringComparison.Ordinal);
        Assert.Contains("No toolbox item 'Gizmo'", await mcp.Error("wpf_add_component", new { document = Doc, type = "Gizmo", parent = "layout" }), StringComparison.Ordinal);
        Assert.Contains("cannot take a child", await mcp.Error("wpf_add_component", new { document = Doc, type = "Button", parent = "ok" }), StringComparison.Ordinal);

        for (int i = 0; i < 4; i++)
        {
            await mcp.Call("wpf_invoke_command", new { document = Doc, command = "undo" });
        }

        Assert.Equal(McpFixture.View.ReplaceLineEndings("\n"), await mcp.Source());
    }

    [Fact]
    public async Task SetPropertiesWritesSeveralInOneStepAndRefusesBadValues()
    {
        await mcp.Call("wpf_set_properties", new { document = Doc, element = "ok", values = new Dictionary<string, object?> { ["Content"] = "{Binding SaveText}", ["IsDefault"] = true, ["Margin"] = "4", ["Width"] = 80 } });
        await mcp.Call("wpf_set_properties", new { document = Doc, element = "title", values = new Dictionary<string, object?> { ["Grid.ColumnSpan"] = null, ["Grid.Column"] = "1" } });
        await mcp.CheckGolden("set.xaml");

        Assert.Contains("'wide' is not a valid Double for Width", await mcp.Error("wpf_set_properties", new { document = Doc, element = "ok", values = new { Width = "wide" } }), StringComparison.Ordinal);
        Assert.Contains("Colour", await mcp.Error("wpf_set_properties", new { document = Doc, element = "ok", values = new { Colour = "Red" } }), StringComparison.Ordinal);

        // A refused value writes nothing, not even the good ones before it.
        await mcp.Error("wpf_set_properties", new { document = Doc, element = "ok", values = new Dictionary<string, object?> { ["Content"] = "Changed", ["Width"] = "wide" } });
        await mcp.CheckGolden("set.xaml");

        await mcp.Call("wpf_invoke_command", new { document = Doc, command = "undo" });
        await mcp.Call("wpf_invoke_command", new { document = Doc, command = "undo" });
        Assert.Equal(McpFixture.View.ReplaceLineEndings("\n"), await mcp.Source());
    }

    [Fact]
    public async Task MoveMapsToThePanelAndRefusesWinFormsConcepts()
    {
        await mcp.Call("wpf_move", new { document = Doc, element = "title", to = new { row = 1, column = 1 } });
        await mcp.Call("wpf_move", new { document = Doc, element = "badge", to = new { left = 30, top = 5 } });
        await mcp.Call("wpf_move", new { document = Doc, element = "ok", to = new { parent = "dock", index = 0, dock = "Left" } });
        await mcp.Call("wpf_move", new { document = Doc, element = "stack", to = new { dock = "Bottom" } });
        await mcp.CheckGolden("move.xaml");

        Assert.Contains("WinForms concept", await mcp.Error("wpf_move", new { document = Doc, element = "badge", to = new { location = new { x = 1, y = 2 } } }), StringComparison.Ordinal);
        Assert.Contains("LastChildFill", await mcp.Error("wpf_move", new { document = Doc, element = "stack", to = new { dock = "Fill" } }), StringComparison.Ordinal);
        Assert.Contains("HorizontalAlignment", await mcp.Error("wpf_move", new { document = Doc, element = "badge", to = new { anchor = "Top, Left" } }), StringComparison.Ordinal);
        Assert.Contains("root element cannot be moved", await mcp.Error("wpf_move", new { document = Doc, element = "e0", to = new { index = 0 } }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResizeWritesWidthAndHeight()
    {
        await mcp.Call("wpf_resize", new { document = Doc, element = "badge", size = new { width = 80, height = "Auto" } });
        await mcp.CheckGolden("resize.xaml");
        Assert.Contains("WinForms concept", await mcp.Error("wpf_resize", new { document = Doc, element = "badge", size = new { size = "10,10" } }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeleteRemovesElementsInOneStep()
    {
        await mcp.Call("wpf_delete", new { document = Doc, elements = new[] { "badge", "ok" } });
        await mcp.CheckGolden("delete.xaml");
        Assert.Contains("root element cannot be deleted", await mcp.Error("wpf_delete", new { document = Doc, elements = new[] { "e0" } }), StringComparison.Ordinal);
        await mcp.Call("wpf_invoke_command", new { document = Doc, command = "undo" });
        Assert.Equal(McpFixture.View.ReplaceLineEndings("\n"), await mcp.Source());
    }

    [Fact]
    public async Task SetEventWiresTheHandlerAndWritesTheStub()
    {
        JsonElement result = await mcp.Call("wpf_set_event", new { document = Doc, element = "ok", @event = "Click", handler = (string?)null });
        Assert.Equal("ok_Click", result.GetProperty("handler").GetString());
        Assert.Contains("<Button x:Name=\"ok\" Content=\"OK\" Click=\"ok_Click\"/>", await mcp.Source(), StringComparison.Ordinal);
        Assert.Contains("private void ok_Click(object sender, System.Windows.RoutedEventArgs e)", await File.ReadAllTextAsync(mcp.File + ".cs"), StringComparison.Ordinal);
        Assert.Contains("has no event 'Clack'", await mcp.Error("wpf_set_event", new { document = Doc, element = "ok", @event = "Clack", handler = (string?)null }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CommandsAreUndoRedoAndTheElementsDesignerActions()
    {
        await mcp.Call("wpf_invoke_command", new { document = Doc, command = "Add row", elements = new[] { "layout" } });
        // The Grid designer's own "Add row" (it splits the last star row).
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Count(await mcp.Source(), "<RowDefinition"));
        await mcp.Call("wpf_invoke_command", new { document = Doc, command = "undo" });
        Assert.Equal(McpFixture.View.ReplaceLineEndings("\n"), await mcp.Source());
        await mcp.Call("wpf_invoke_command", new { document = Doc, command = "redo" });
        Assert.NotEqual(McpFixture.View.ReplaceLineEndings("\n"), await mcp.Source());

        string error = await mcp.Error("wpf_invoke_command", new { document = Doc, command = "Explode", elements = new[] { "layout" } });
        Assert.Contains("\"Add row\"", error, StringComparison.Ordinal);
        Assert.Contains("Unknown command 'Explode'", await mcp.Error("wpf_invoke_command", new { document = Doc, command = "Explode" }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NothingIsSavedWithoutSave()
    {
        await mcp.Call("wpf_set_properties", new { document = Doc, element = "ok", values = new { Content = "Save" } });
        Assert.Equal(McpFixture.View.ReplaceLineEndings("\n"), await File.ReadAllTextAsync(mcp.File));
        Assert.True((await mcp.Call("wpf_list_documents", new { })).GetProperty("documents")[0].GetProperty("unsaved").GetBoolean());
        await mcp.Call("wpf_save", new { document = Doc });
        Assert.Contains("<Button x:Name=\"ok\" Content=\"Save\"/>", await File.ReadAllTextAsync(mcp.File), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOpenDesignerSeesEachWriteAtOnce()
    {
        await mcp.Call("wpf_set_properties", new { document = Doc, element = "ok", values = new { Content = "Live" } });
        JsonElement changed = await mcp.Designer.WaitFor("document/sourceChanged", p => p.GetProperty("documentId").GetInt32() == Doc);
        Assert.Contains("Live", changed.GetProperty("edits").GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheEndpointNeedsTheTokenAndIsOffByDefault()
    {
        using var http = new HttpClient();
        var body = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync($"http://127.0.0.1:{mcp.Server.Port}/mcp", body)).StatusCode);
        using var wrong = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{mcp.Server.Port}/mcp") { Content = body };
        wrong.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "not-the-token-0123456789");
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(wrong)).StatusCode);

        await using TestServer plain = await TestServer.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{plain.Port}/mcp") { Content = body };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TestServer.Token);
        Assert.Equal(HttpStatusCode.NotFound, (await http.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task TheContextGivesTheActiveDocumentAndItsSelection()
    {
        await mcp.Call("wpf_set_selection", new { elements = new[] { "ok", "title" } });
        JsonElement context = await mcp.Call("wpf_get_context", new { });
        Assert.Equal("wpf", context.GetProperty("designer").GetString());
        Assert.Equal(Doc, context.GetProperty("document").GetProperty("document").GetInt32());
        Assert.True(context.GetProperty("document").TryGetProperty("activeAt", out _));
        JsonElement[] selection = [.. context.GetProperty("selection").EnumerateArray()];
        Assert.Equal(["ok", "title"], selection.Select(e => e.GetProperty("name").GetString()));
        Assert.True(selection[0].GetProperty("primary").GetBoolean());
        Assert.False(string.IsNullOrEmpty(selection[0].GetProperty("type").GetString()));

        // The instructions tell the agent to use the tools and the context.
        Assert.Contains("wpf_get_context", mcp.Client.ServerInstructions, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutADocument_TheToolsFollowTheDocumentTheUserWorksIn()
    {
        string second = Path.Combine(mcp.Dir, "Second.xaml");
        await File.WriteAllTextAsync(second, "<UserControl xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><Grid/></UserControl>");
        int secondId = (await mcp.Designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(second)}}}}""")).GetProperty("documentId").GetInt32();

        // The document opened last is the one the user works in.
        JsonElement context = await mcp.Call("wpf_get_context", new { });
        Assert.Equal(secondId, context.GetProperty("document").GetProperty("document").GetInt32());
        JsonElement set = await mcp.Call("wpf_set_properties", new { element = "e0", values = new { Tag = "second" } });
        Assert.Equal(secondId, set.GetProperty("at").GetProperty("document").GetInt32());

        // The user clicks back into the first document: the next call goes there, and says so.
        await Task.Delay(20);
        await mcp.Designer.Request("selection/set", $$$"""{"documentId":{{{Doc}}},"componentIds":["e0"]}""");
        set = await mcp.Call("wpf_set_properties", new { element = "ok", values = new { Tag = "first" } });
        Assert.Equal(Doc, set.GetProperty("at").GetProperty("document").GetInt32());
        Assert.Equal(mcp.File, set.GetProperty("at").GetProperty("path").GetString());
        Assert.Contains("Tag=\"first\"", await mcp.Source(), StringComparison.Ordinal);

        // The agent's own calls do not move it; a document named still wins.
        await mcp.Call("wpf_get_outline", new { document = secondId });
        Assert.Equal(Doc, (await mcp.Call("wpf_get_context", new { })).GetProperty("document").GetProperty("document").GetInt32());
    }

    [Fact]
    public async Task SetPropertiesIsOneStep_ReturnsTheValuesShown_AndWritesNothingOnAnError()
    {
        string before = await mcp.Source();
        Assert.Contains("NoSuchProperty", await mcp.Error("wpf_set_properties", new { element = "ok", values = new Dictionary<string, object> { ["Content"] = "Changed", ["NoSuchProperty"] = "1" } }), StringComparison.Ordinal);
        Assert.Equal(before, await mcp.Source());

        JsonElement set = await mcp.Call("wpf_set_properties", new { element = "ok", values = new Dictionary<string, object> { ["Content"] = "Changed", ["Tag"] = "t" } });
        Assert.Equal("Changed", set.GetProperty("values").GetProperty("Content").GetString());
        await mcp.Call("wpf_invoke_command", new { command = "undo" });
        Assert.Equal(before, await mcp.Source());
    }

    [Fact]
    public async Task CommandsAndEventsAreListed_AndLayoutCommandsRun()
    {
        JsonElement commands = await mcp.Call("wpf_list_commands", new { element = "e0" });
        Assert.Contains(commands.GetProperty("commands").EnumerateArray(), c => c.GetProperty("id").GetString() == "align:left");
        Assert.Contains(commands.GetProperty("commands").EnumerateArray(), c => c.GetProperty("id").GetString() == "undo");

        JsonElement events = await mcp.Call("wpf_list_events", new { element = "ok" });
        Assert.NotEmpty(events.GetProperty("events").EnumerateArray());

        await mcp.Call("wpf_invoke_command", new { command = "order:front", elements = new[] { "title" } });
        Assert.NotEqual(McpFixture.View.ReplaceLineEndings("\n"), await mcp.Source());
        await mcp.Call("wpf_invoke_command", new { command = "undo" });
    }
}
