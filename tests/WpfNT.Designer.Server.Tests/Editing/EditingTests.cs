// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net.WebSockets;
using System.Text.Json;
using WpfNT.Designer.Protocol.JsonRpc;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Editing over the protocol with a real surface host: every change produces the expected source, as a minimal
/// edit, one undo step, and notifications. The form (Editing/Form.xaml) has, in document order:
/// e0 Canvas, e1 Rectangle "box", e2 Button "ok", e3 Grid (e4..e9 definitions; columns 200/300/500, rows 20/70/220),
/// e10 Border "frame", e11 StackPanel "stack" with e12..e14 TextBlocks.
/// </summary>
public sealed class EditingTests : IAsyncLifetime
{
    private readonly string dir = Directory.CreateTempSubdirectory("designer-edit-").FullName;
    private string file = null!;
    private string original = null!;
    private TestServer server = null!;
    private TestClient client = null!;
    private int documentId;
    private int nextId = 10;

    public async Task InitializeAsync()
    {
        file = Path.Combine(dir, "Form.xaml");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Editing", "Form.xaml"), file);
        original = await File.ReadAllTextAsync(file);
        server = await TestServer.StartAsync();
        client = await server.ConnectAsync();
        await client.InitializeAsync();
        documentId = (await Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).Result.GetProperty("documentId").GetInt32();
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    // Sends a request; returns its result (or error) and the notifications that arrived before it. Frames are skipped.
    private async Task<(JsonElement Result, JsonElement? Error, List<(string Method, JsonElement Params)> Notifications)> Request(string method, string parameters)
    {
        int id = nextId++;
        await client.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"{{{method}}}","params":{{{parameters}}}}""");
        var notifications = new List<(string, JsonElement)>();
        while (true)
        {
            (WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync();
            if (type != WebSocketMessageType.Text)
            {
                continue;
            }

            JsonElement message = JsonDocument.Parse(data).RootElement.Clone();
            if (message.TryGetProperty("method", out JsonElement m))
            {
                notifications.Add((m.GetString()!, message.GetProperty("params")));
                continue;
            }

            if (message.GetProperty("id").GetInt32() != id)
            {
                continue;
            }

            return message.TryGetProperty("error", out JsonElement error)
                ? (default, error, notifications)
                : (message.GetProperty("result"), null, notifications);
        }
    }

    private async Task<string> SourceAfter(string method, string parameters)
    {
        var (_, error, notifications) = await Request(method, parameters);
        Assert.True(error is null, error?.ToString());
        Assert.Contains(notifications, n => n.Method == "document/sourceChanged");
        await Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        return await File.ReadAllTextAsync(file);
    }

    private async Task<string> Drag(string kind, string component, string bounds, string? target = null, string? handle = null)
    {
        var (package, error, _) = await Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"{{{kind}}}",{{{(handle is null ? string.Empty : $"\"handle\":\"{handle}\",")}}}"componentIds":["{{{component}}}"],"pointer":{"x":0,"y":0}}""");
        Assert.True(error is null, error?.ToString());
        string session = package.GetProperty("sessionId").GetString()!;
        string targetJson = target is null ? string.Empty : $",\"targetParentId\":\"{target}\"";
        return await SourceAfter("drag/commit", $$$"""{"sessionId":"{{{session}}}","bounds":[{"componentId":"{{{component}}}","bounds":{{{bounds}}}}]{{{targetJson}}}}""");
    }

    private void AssertChangedOnly(string after, string expectedBefore, string expectedAfter)
    {
        Assert.Contains(expectedBefore, original, StringComparison.Ordinal);
        Assert.Equal(original.Replace(expectedBefore, expectedAfter, StringComparison.Ordinal), after);
    }

    [Fact]
    public async Task HitTestAndSelectionGlyphs()
    {
        var (hit, _, _) = await Request("selection/hitTest", $$$"""{"documentId":{{{documentId}}},"position":{"x":70,"y":50}}""");
        Assert.Equal("e1", hit.GetProperty("componentId").GetString());
        var (_, _, notifications) = await Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"primaryId":"e1"}""");
        JsonElement all = notifications.Single(n => n.Method == "glyphs/update").Params.GetProperty("glyphs");
        // The design borders of the borderless panels come first, selected or not; then the selection's glyphs.
        JsonElement[] designBorders = [.. all.EnumerateArray().Where(g => g.GetProperty("kind").GetString() == "designBorder")];
        Assert.NotEmpty(designBorders);
        JsonElement[] glyphs = [.. all.EnumerateArray().Skip(designBorders.Length)];
        Assert.Equal(10, glyphs.Length); // border + 8 handles + the smart tag (built-in layout actions)
        JsonElement smartTag = glyphs.Single(g => g.GetProperty("kind").GetString() == "smartTag");
        Assert.Equal((120.0, 20.0), (smartTag.GetProperty("rect").GetProperty("x").GetDouble(), smartTag.GetProperty("rect").GetProperty("y").GetDouble()));
        JsonElement border = glyphs[0];
        Assert.Equal("selectionBorder", border.GetProperty("kind").GetString());
        Assert.Equal((20.0, 20.0, 100.0, 60.0), (border.GetProperty("rect").GetProperty("x").GetDouble(), border.GetProperty("rect").GetProperty("y").GetDouble(), border.GetProperty("rect").GetProperty("width").GetDouble(), border.GetProperty("rect").GetProperty("height").GetDouble()));
        Assert.Equal("e1", notifications.Single(n => n.Method == "selection/changed").Params.GetProperty("primaryId").GetString());
    }

    [Fact]
    public async Task DragPackageHasSnapLinesDropTargetsAndConstraints()
    {
        var (package, _, _) = await Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"move","componentIds":["e1"],"pointer":{"x":70,"y":50}}""");
        JsonElement lines = package.GetProperty("snapLines");
        Assert.Contains(lines.EnumerateArray(), l => l.GetProperty("componentId").GetString() == "e2" && l.GetProperty("type").GetString() == "left" && l.GetProperty("offset").GetDouble() == 20);
        Assert.Contains(lines.EnumerateArray(), l => l.GetProperty("componentId").GetString() == "e2" && l.GetProperty("type").GetString() == "baseline");
        Assert.DoesNotContain(lines.EnumerateArray(), l => l.GetProperty("componentId").GetString() == "e1");
        string[] targets = [.. package.GetProperty("dropTargets").EnumerateArray().Where(t => t.GetProperty("acceptsChildren").GetBoolean()).Select(t => t.GetProperty("componentId").GetString()!)];
        Assert.Equal(["e0", "e3", "e10", "e11"], targets);
        Assert.False(package.GetProperty("dropTargets").EnumerateArray().Single(t => t.GetProperty("componentId").GetString() == "e2").GetProperty("acceptsChildren").GetBoolean()); // Button has content
        Assert.Equal(8, package.GetProperty("constraints").GetProperty("resizeHandles").GetArrayLength());
    }

    [Fact]
    public async Task DragPackageCarriesTheBaselineOfALabelAndNoneForABorder()
    {
        // Editing/Baseline.xaml: e1 Label "caption", e2 TextBox "input", e3 Border "frame" (Phase 16b).
        string other = Path.Combine(dir, "Baseline.xaml");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Editing", "Baseline.xaml"), other);
        int id = (await Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(other)}}}}""")).Result.GetProperty("documentId").GetInt32();

        var (label, labelError, _) = await Request("drag/begin", $$$"""{"documentId":{{{id}}},"kind":"move","componentIds":["e1"],"pointer":{"x":30,"y":160}}""");
        Assert.True(labelError is null, labelError?.ToString());
        double baseline = label.GetProperty("baseline").GetDouble();
        // The Label's text sits below its padding: the baseline is inside the Label, below its top.
        Assert.InRange(baseline, 5, label.GetProperty("preview").GetProperty("bounds").GetProperty("height").GetDouble());
        // The TextBox it is dragged towards has a baseline snap line of the same kind.
        Assert.Contains(label.GetProperty("snapLines").EnumerateArray(), l => l.GetProperty("componentId").GetString() == "e2" && l.GetProperty("type").GetString() == "baseline");

        // Dragged with the TextBox (40 above it), the Label's baseline is measured from the top of the union.
        var (both, bothError, _) = await Request("drag/begin", $$$"""{"documentId":{{{id}}},"kind":"move","componentIds":["e1","e2"],"pointer":{"x":30,"y":160}}""");
        Assert.True(bothError is null, bothError?.ToString());
        Assert.Equal(40, both.GetProperty("preview").GetProperty("bounds").GetProperty("y").GetDouble());
        Assert.Equal(150 - 40 + baseline, both.GetProperty("baseline").GetDouble(), 2);

        var (border, borderError, _) = await Request("drag/begin", $$$"""{"documentId":{{{id}}},"kind":"move","componentIds":["e3"],"pointer":{"x":310,"y":160}}""");
        Assert.True(borderError is null, borderError?.ToString());
        Assert.False(border.TryGetProperty("baseline", out JsonElement none) && none.ValueKind != JsonValueKind.Null);

        // A toolbox drop has no baseline: the new control is measured only once it exists.
        var (create, _, _) = await Request("drag/begin", $$$"""{"documentId":{{{id}}},"kind":"create","componentIds":[],"toolboxItemId":"wpf:Label","pointer":{"x":10,"y":10}}""");
        Assert.False(create.TryGetProperty("baseline", out JsonElement created) && created.ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task MoveInCanvasWritesLeftAndTop()
    {
        string after = await Drag("move", "e1", """{"x":70,"y":50,"width":100,"height":60}""");
        AssertChangedOnly(after, """Canvas.Left="20" Canvas.Top="20" Width="100" Height="60" Fill""", """Canvas.Left="70" Canvas.Top="50" Width="100" Height="60" Fill""");
    }

    [Fact]
    public async Task ResizeWritesWidthAndHeight()
    {
        string after = await Drag("resize", "e2", """{"x":20,"y":100,"width":120,"height":30}""", handle: "bottomRight");
        AssertChangedOnly(after, "Width=\"80\" Height=\"24\" Content=\"OK\"", "Width=\"120\" Height=\"30\" Content=\"OK\"");
    }

    [Fact]
    public async Task MoveIntoAGridCellReparentsAndPlaces()
    {
        string after = await Drag("move", "e1", """{"x":310,"y":80,"width":100,"height":60}""", target: "e3");
        string expected = original
            .Replace("""    <Rectangle x:Name="box" Canvas.Left="20" Canvas.Top="20" Width="100" Height="60" Fill="SteelBlue"/>""" + "\n", string.Empty, StringComparison.Ordinal)
            .Replace("""
                            <RowDefinition/>
                        </Grid.RowDefinitions>
                """, """
                            <RowDefinition/>
                        </Grid.RowDefinitions>
                        <Rectangle x:Name="box" Width="100" Height="60" Fill="SteelBlue" Grid.Column="1" Grid.Row="1" Margin="10,10,0,0" HorizontalAlignment="Left" VerticalAlignment="Top"/>
                """, StringComparison.Ordinal);
        Assert.Equal(expected, after);
    }

    [Fact]
    public async Task MoveIntoAnEmptyBorderOpensIt()
    {
        string after = await Drag("move", "e2", """{"x":30,"y":260,"width":80,"height":24}""", target: "e10");
        Assert.Contains("""
                <Border x:Name="frame" Canvas.Left="20" Canvas.Top="250" Width="150" Height="100" BorderBrush="Black" BorderThickness="1">
                    <Button x:Name="ok" Width="80" Height="24" Content="OK" Margin="9,9,0,0" HorizontalAlignment="Left" VerticalAlignment="Top"/>
                </Border>
            """.Replace("\r\n", "\n", StringComparison.Ordinal), after, StringComparison.Ordinal);
        Assert.DoesNotContain("""<Button x:Name="ok" Canvas.Left""", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MovingInAStackPanelReorders()
    {
        // TextBlock "Three" (e14) dropped above "One".
        string after = await Drag("move", "e14", """{"x":200,"y":245,"width":150,"height":16}""");
        Assert.Contains("""
                    <TextBlock Text="Three"/>
                    <TextBlock Text="One"/>
                    <TextBlock Text="Two"/>
                </StackPanel>
            """.Replace("\r\n", "\n", StringComparison.Ordinal), after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OutlineListsSurfaceComponentsAsATree()
    {
        var (result, _, _) = await Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""");
        string[] rows = [.. result.GetProperty("nodes").EnumerateArray().Select(n =>
            $"{n.GetProperty("componentId").GetString()} {(n.TryGetProperty("parentId", out JsonElement p) ? p.GetString() : "-")} {n.GetProperty("typeName").GetString()} {(n.TryGetProperty("name", out JsonElement name) ? name.GetString() : "-")}")];

        // Property elements and the column/row definitions (not on the surface) are left out.
        Assert.Equal(
            [
                "e0 - Canvas -", "e1 e0 Rectangle box", "e2 e0 Button ok", "e3 e0 Grid grid", "e10 e0 Border frame",
                "e11 e0 StackPanel stack", "e12 e11 TextBlock -", "e13 e11 TextBlock -", "e14 e11 TextBlock -",
            ],
            rows);

        // After an edit, the outline follows the source.
        await SourceAfter("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""");
        (result, _, _) = await Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal("ok", result.GetProperty("nodes")[1].GetProperty("name").GetString());
    }

    [Fact]
    public async Task AddFromTheToolbox()
    {
        var (toolbox, _, _) = await Request("toolbox/list", "{}");
        Assert.Contains(toolbox.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetString() == "wpf:Button");

        string after = await SourceAfter("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"wpf:Button","parentId":"e0","bounds":{"x":300,"y":300,"width":0,"height":0}}""");
        AssertChangedOnly(after, "    </StackPanel>\n</Canvas>", """
                </StackPanel>
                <Button Content="Button" Canvas.Left="300" Canvas.Top="300"/>
            </Canvas>
            """.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteUndoRedo()
    {
        string deleted = await SourceAfter("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"]}""");
        AssertChangedOnly(deleted, """    <Button x:Name="ok" Canvas.Left="20" Canvas.Top="100" Width="80" Height="24" Content="OK"/>""" + "\n", string.Empty);

        Assert.Equal(original, await SourceAfter("undo", $$$"""{"documentId":{{{documentId}}}}"""));
        Assert.Equal(deleted, await SourceAfter("redo", $$$"""{"documentId":{{{documentId}}}}"""));
    }

    [Fact]
    public async Task UndoingADeleteSelectsTheRestoredElements()
    {
        // the elements an undo brings back are selected again.
        await Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1","e2"],"primaryId":"e1"}""");
        await Request("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1","e2"]}""");
        var (_, _, notifications) = await Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        JsonElement changed = notifications.Last(n => n.Method == "selection/changed").Params;
        Assert.Equal(["e1", "e2"], changed.GetProperty("componentIds").EnumerateArray().Select(e => e.GetString()!).Order());
    }

    [Fact]
    public async Task CopyAndPasteOffsetsTheCopy()
    {
        // Phase 16l: the copy gets a name of its own (ok1), no longer a second "ok".
        await Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e0"],"primaryId":"e0"}""");
        await Request("clipboard/copy", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"]}""");
        string after = await SourceAfter("clipboard/paste", $$$"""{"documentId":{{{documentId}}},"targetParentId":"e0"}""");
        Assert.EndsWith("""
                </StackPanel>
                <Button x:Name="ok1" Canvas.Left="30" Canvas.Top="110" Width="80" Height="24" Content="OK"/>
            </Canvas>

            """.Replace("\r\n", "\n", StringComparison.Ordinal), after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ArrowKeysNudgeTheSelection()
    {
        await Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"primaryId":"e1"}""");
        await Request("input/key", $$$"""{"documentId":{{{documentId}}},"kind":"down","key":"ArrowRight","code":"ArrowRight","modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false}}""");
        string after = await SourceAfter("input/key", $$$"""{"documentId":{{{documentId}}},"kind":"down","key":"ArrowDown","code":"ArrowDown","modifiers":{"shift":true,"ctrl":false,"alt":false,"meta":false}}""");
        AssertChangedOnly(after, """Canvas.Left="20" Canvas.Top="20" Width="100" Height="60" Fill""", """Canvas.Left="21" Canvas.Top="28" Width="100" Height="60" Fill""");
    }

    // in a StackPanel the arrows change the Margin, as in Visual Studio.
    [Fact]
    public async Task ArrowKeysMoveAnElementOfAStackPanelThroughItsMargin()
    {
        await Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e13"],"primaryId":"e13"}""");
        await Request("input/key", $$$"""{"documentId":{{{documentId}}},"kind":"down","key":"ArrowRight","code":"ArrowRight","modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false}}""");
        string after = await SourceAfter("input/key", $$$"""{"documentId":{{{documentId}}},"kind":"down","key":"ArrowDown","code":"ArrowDown","modifiers":{"shift":true,"ctrl":false,"alt":false,"meta":false}}""");
        AssertChangedOnly(after, """<TextBlock Text="Two"/>""", """<TextBlock Text="Two" Margin="1,8,0,0"/>""");
    }

    [Fact]
    public async Task SourceChangedCarriesAMinimalEditAndDirtyStateFollows()
    {
        var (_, package, _) = (default(JsonElement), (await Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"move","componentIds":["e1"],"pointer":{"x":0,"y":0}}""")).Result, 0);
        var (_, error, notifications) = await Request("drag/commit", $$$"""{"sessionId":"{{{package.GetProperty("sessionId").GetString()}}}","bounds":[{"componentId":"e1","bounds":{"x":70,"y":20,"width":100,"height":60}}]}""");
        Assert.Null(error);
        JsonElement edit = notifications.Single(n => n.Method == "document/sourceChanged").Params.GetProperty("edits")[0];
        Assert.Equal("7", edit.GetProperty("newText").GetString()); // "20" -> "70": only the changed character
        Assert.True(notifications.Single(n => n.Method == "document/dirtyChanged").Params.GetProperty("isDirty").GetBoolean());

        var (_, _, saved) = await Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.False(saved.Single(n => n.Method == "document/dirtyChanged").Params.GetProperty("isDirty").GetBoolean());
    }

    [Fact]
    public async Task InvalidChangesAreRefused()
    {
        var (_, rootMove, _) = await Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"move","componentIds":["e0"],"pointer":{"x":0,"y":0}}""");
        Assert.Contains("root element cannot be moved", rootMove!.Value.GetProperty("message").GetString(), StringComparison.Ordinal);

        var (package, _, _) = await Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"move","componentIds":["e1"],"pointer":{"x":0,"y":0}}""");
        var (_, foreign, _) = await Request("drag/commit", $$$"""{"sessionId":"{{{package.GetProperty("sessionId").GetString()}}}","bounds":[{"componentId":"e2","bounds":{"x":0,"y":0,"width":10,"height":10}}]}""");
        Assert.Equal(RpcErrorCodes.InvalidParams, foreign!.Value.GetProperty("code").GetInt32());

        var (_, sample, _) = await Request("document/open", """{"path":"sample:basic"}""");
        Assert.Null(sample);
        var (_, readOnly, _) = await Request("selection/hitTest", """{"documentId":2,"position":{"x":1,"y":1}}""");
        Assert.Contains("cannot be edited", readOnly!.Value.GetProperty("message").GetString(), StringComparison.Ordinal);

        Assert.Equal(original, await File.ReadAllTextAsync(file)); // nothing was written
    }
}
