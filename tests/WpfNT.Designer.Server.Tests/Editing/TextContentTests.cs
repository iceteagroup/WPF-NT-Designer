// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16r: adding to a parent that has text. A TextBlock keeps its text as a Run and the new inline (the toolbox's
/// Hyperlink) follows it; a ContentControl's text content is replaced only once the client confirms
/// (<c>replaceContent</c>), as Visual Studio asks first. The saved file is the spec.
/// </summary>
public sealed class TextContentTests : IAsyncLifetime
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300">
            <TextBlock x:Name="caption" Canvas.Left="10" Canvas.Top="10">Read the &lt;terms&gt;</TextBlock>
            <Button x:Name="ok" Canvas.Left="10" Canvas.Top="100" Width="80" Height="40">OK</Button>
        </Canvas>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-text-content-").FullName;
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

    // e0 Canvas, e1 TextBlock "caption", e2 Button "ok".
    [Fact]
    public async Task AHyperlinkDroppedIntoATextBlockFollowsItsTextKeptAsARun()
    {
        // The drag offers the TextBlock (and nothing else) as the Hyperlink's target.
        JsonElement package = await designer.Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"create","componentIds":[],"toolboxItemId":"wpf:Hyperlink","pointer":{"x":20,"y":15}}""");
        Assert.Equal(["e1"], package.GetProperty("dropTargets").EnumerateArray().Where(t => t.GetProperty("acceptsChildren").GetBoolean()).Select(t => t.GetProperty("componentId").GetString()));
        await designer.Request("drag/cancel", $$$"""{"sessionId":"{{{package.GetProperty("sessionId").GetString()}}}"}""");

        // A Hyperlink goes into text only.
        Assert.Equal(-32602, await designer.ErrorOf("component/add", Add("wpf:Hyperlink", "e0")));

        await designer.Request("component/add", Add("wpf:Hyperlink", "e1"));
        Assert.Equal(
            """
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="400" Height="300">
                <TextBlock x:Name="caption" Canvas.Left="10" Canvas.Top="10"><Run>Read the &lt;terms&gt;</Run><Hyperlink>
                    <Run Text="Hyperlink"/>
                </Hyperlink></TextBlock>
                <Button x:Name="ok" Canvas.Left="10" Canvas.Top="100" Width="80" Height="40">OK</Button>
            </Canvas>
            """.ReplaceLineEndings("\n"),
            await SavedAsync());

        // It loads, with nothing to report, and one undo step takes it all back.
        Assert.Equal(0, (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("diagnostics").GetArrayLength());
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(View.ReplaceLineEndings("\n"), await SavedAsync());
    }

    [Fact]
    public async Task ADropReplacesAContentControlsTextOnlyWhenConfirmed()
    {
        Assert.Equal(-32006, await designer.ErrorOf("component/add", Add("wpf:Border", "e2")));
        Assert.Equal(View.ReplaceLineEndings("\n"), await SavedAsync());

        await designer.Request("component/add", Add("wpf:Border", "e2", replaceContent: true));
        // The text goes; the Border is the Button's content, placed by the content placement as any drop into a Button.
        string text = await SavedAsync();
        Assert.Matches(
            "\n    <Button x:Name=\"ok\" Canvas.Left=\"10\" Canvas.Top=\"100\" Width=\"80\" Height=\"40\">\n        <Border BorderBrush=\"Black\" BorderThickness=\"1\" [^\n]*/>\n    </Button>\n</Canvas>$",
            text);
        Assert.Contains("<TextBlock x:Name=\"caption\" Canvas.Left=\"10\" Canvas.Top=\"10\">Read the &lt;terms&gt;</TextBlock>", text, StringComparison.Ordinal);
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(View.ReplaceLineEndings("\n"), await SavedAsync());
    }

    // Only a new element the user confirmed replaces text: moving an element into the Button never deletes its "OK".
    [Fact]
    public async Task AMoveIntoAContentControlWithTextIsRefusedAndTheTextStays()
    {
        int code = await designer.ErrorOf("component/reparent", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"parentId":"e2","index":0}""");
        Assert.NotEqual(0, code);
        Assert.Equal(View.ReplaceLineEndings("\n"), await SavedAsync());
    }

    // A paste into the Button whose content is text is refused too: only a confirmed drop replaces text.
    [Fact]
    public async Task APasteIntoAContentControlWithTextIsRefusedAndTheTextStays()
    {
        await designer.Request("clipboard/copy", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""");
        await designer.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"]}""");
        Assert.NotEqual(0, await designer.ErrorOf("clipboard/paste", $$$"""{"documentId":{{{documentId}}}}"""));
        Assert.Equal(View.ReplaceLineEndings("\n"), await SavedAsync());
    }

    private string Add(string item, string parent, bool replaceContent = false) =>
        $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"{{{item}}}","parentId":"{{{parent}}}","bounds":{"x":20,"y":110,"width":0,"height":0}{{{(replaceContent ? ",\"replaceContent\":true" : string.Empty)}}}}""";

    private async Task<string> SavedAsync()
    {
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        return await File.ReadAllTextAsync(file);
    }
}
