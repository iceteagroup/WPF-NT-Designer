// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net.WebSockets;
using System.Text.Json;
using WpfNT.Designer.Protocol.JsonRpc;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 9a: panel clients (a property grid, toolbox or outline in an IDE tool window) attach to a document another
/// session opened; selection and changes made in any client reach all of them.
/// </summary>
public sealed class PanelClientTests : IAsyncLifetime
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300">
            <Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Height="24" Content="OK"/>
        </Canvas>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-panel-").FullName;
    private string file = null!;
    private TestServer server = null!;
    private Peer designer = null!;
    private Peer panel = null!;
    private int documentId;

    public async Task InitializeAsync()
    {
        file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync();
        designer = await Peer.ConnectAsync(server);
        panel = await Peer.ConnectAsync(server);
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
    }

    public async Task DisposeAsync()
    {
        designer.Dispose();
        panel.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task AttachingToAnUnknownDocumentFails()
    {
        Assert.Equal(RpcErrorCodes.DocumentNotFound, await panel.ErrorOf("document/attach", """{"documentId":999}"""));
        Assert.Equal(RpcErrorCodes.DocumentNotFound, await panel.ErrorOf("document/outline", $$$"""{"documentId":{{{documentId}}}}"""));
    }

    [Fact]
    public async Task AttachingTwiceFails()
    {
        await panel.Request("document/attach", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(RpcErrorCodes.InvalidRequest, await panel.ErrorOf("document/attach", $$$"""{"documentId":{{{documentId}}}}"""));
        Assert.Equal(RpcErrorCodes.InvalidRequest, await designer.ErrorOf("document/attach", $$$"""{"documentId":{{{documentId}}}}"""));
    }

    [Fact]
    public async Task SelectionMadeInAnyClientReachesAll()
    {
        await designer.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"primaryId":"e1"}""");
        JsonElement attached = await panel.Request("document/attach", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(documentId, attached.GetProperty("documentId").GetInt32());
        Assert.True(attached.GetProperty("editable").GetBoolean());
        Assert.Equal(["e1"], attached.GetProperty("selection").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(400, attached.GetProperty("rootBounds").GetProperty("width").GetDouble());

        // The panel selects; the designer page hears it.
        await panel.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e0"],"primaryId":"e0"}""");
        JsonElement changed = await designer.WaitFor("selection/changed", p => p.GetProperty("componentIds")[0].GetString() == "e0");
        Assert.Equal(documentId, changed.GetProperty("documentId").GetInt32());
        await designer.WaitFor("glyphs/update", _ => true);

        // The designer selects; the panel hears it.
        await designer.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"primaryId":"e1"}""");
        await panel.WaitFor("selection/changed", p => p.GetProperty("componentIds")[0].GetString() == "e1");
        Assert.Equal(0, panel.Frames);
    }

    [Fact]
    public async Task APropertySetInThePanelChangesTheSourceForEveryone()
    {
        await panel.Request("document/attach", $$$"""{"documentId":{{{documentId}}}}""");
        await panel.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Content","text":"Apply"}""");
        JsonElement source = await designer.WaitFor("document/sourceChanged", _ => true);
        Assert.Equal("Apply", source.GetProperty("edits")[0].GetProperty("newText").GetString());
        await panel.WaitFor("document/sourceChanged", _ => true);
        await designer.WaitFor("document/dirtyChanged", p => p.GetProperty("isDirty").GetBoolean());

        // One shared undo history: the designer page undoes what the panel did.
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        await panel.Request("redo", $$$"""{"documentId":{{{documentId}}}}""");
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("Content=\"Apply\"", await File.ReadAllTextAsync(file), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClosingByTheOpenerDetachesPanelsAndPanelsLeavingKeepTheDocument()
    {
        await panel.Request("document/attach", $$$"""{"documentId":{{{documentId}}}}""");

        // A panel closing its view only detaches.
        await panel.Request("document/close", $$$"""{"documentId":{{{documentId}}}}""");
        await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""");
        await panel.Request("document/attach", $$$"""{"documentId":{{{documentId}}}}""");

        // A panel going away does not close the document either.
        Peer other = await Peer.ConnectAsync(server);
        await other.Request("document/attach", $$$"""{"documentId":{{{documentId}}}}""");
        other.Dispose();
        await designer.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"primaryId":"e1"}""");

        // The opener closing tells the panel, and the identifier is gone for it.
        await designer.Request("document/close", $$$"""{"documentId":{{{documentId}}}}""");
        await panel.WaitFor("document/closed", p => p.GetProperty("documentId").GetInt32() == documentId);
        Assert.Equal(RpcErrorCodes.DocumentNotFound, await panel.ErrorOf("document/outline", $$$"""{"documentId":{{{documentId}}}}"""));
        Assert.Equal(RpcErrorCodes.DocumentNotFound, await panel.ErrorOf("document/attach", $$$"""{"documentId":{{{documentId}}}}"""));
    }

    [Fact]
    public async Task ABufferUpdateReachesTheOtherClientsButIsNotEchoed()
    {
        // The IDE extension is a client of its own, attached to the document the designer page opened (Phase 10).
        await panel.Request("document/attach", $$$"""{"documentId":{{{documentId}}}}""");
        await designer.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"primaryId":"e1"}""");
        string text = View.ReplaceLineEndings("\n").Replace("Content=\"OK\"", "Content=\"Typed\"", StringComparison.Ordinal);
        await panel.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(text)}}}}""");

        JsonElement source = await designer.WaitFor("document/sourceChanged", _ => true);
        Assert.Equal("Typed", source.GetProperty("edits")[0].GetProperty("newText").GetString());

        // The selection survives an edit that keeps the element; the sender got no sourceChanged.
        await designer.WaitFor("selection/changed", p => p.GetProperty("componentIds").EnumerateArray().Select(e => e.GetString()).SequenceEqual(["e1"]));
        await panel.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.False(panel.Received("document/sourceChanged"));

        // The same text again changes nothing; saving writes the buffer's text.
        await panel.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(text)}}}}""");
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(text, (await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task ABufferThatDoesNotParseIsReportedAndTheLastGoodTextStays()
    {
        string good = View.ReplaceLineEndings("\n");
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(good.Replace("<Button", "<Button <", StringComparison.Ordinal))}}}}""");
        JsonElement error = await designer.WaitFor("diagnostics/update", p => p.GetProperty("diagnostics").GetArrayLength() == 1);
        Assert.Equal("xaml-syntax", error.GetProperty("diagnostics")[0].GetProperty("code").GetString());
        Assert.Equal(2, (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").GetArrayLength());

        string fixedText = good.Replace("Width=\"80\"", "Width=\"90\"", StringComparison.Ordinal);
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(fixedText)}}}}""");
        await designer.WaitFor("diagnostics/update", p => p.GetProperty("diagnostics").GetArrayLength() == 0);
        JsonElement width = (await designer.Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""")).GetProperty("properties").EnumerateArray().First(p => p.GetProperty("name").GetString() == "Width");
        Assert.Equal("90", width.GetProperty("displayValue").GetString());
    }

    [Fact]
    public async Task TheVisibilityShadowShowsHiddenElementsUntilTurnedOff()
    {
        string hiddenFile = Path.Combine(dir, "Hidden.xaml");
        await File.WriteAllTextAsync(hiddenFile, View.ReplaceLineEndings("\n").Replace("Content=\"OK\"", "Content=\"OK\" Visibility=\"Collapsed\"", StringComparison.Ordinal));
        int id = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(hiddenFile)}}}}""")).GetProperty("documentId").GetInt32();
        async Task<double> ButtonWidth()
        {
            JsonElement node = (await designer.Request("document/outline", $$$"""{"documentId":{{{id}}}}""")).GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("componentId").GetString() == "e1");
            return node.TryGetProperty("bounds", out JsonElement b) && b.ValueKind == JsonValueKind.Object ? b.GetProperty("width").GetDouble() : 0;
        }

        // Shown by default (the designer shadows Visibility); the property grid keeps the written value.
        Assert.Equal(80, await ButtonWidth());
        JsonElement visibility = (await designer.Request("property/list", $$$"""{"documentId":{{{id}}},"componentIds":["e1"]}""")).GetProperty("properties").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Visibility");
        Assert.Equal("Collapsed", visibility.GetProperty("displayValue").GetString());
        Assert.Equal("local", visibility.GetProperty("valueSource").GetString());

        // Turned off: hidden as at run time, and still hidden after an edit reloads the surface.
        await designer.Request("view/options", $$$"""{"documentId":{{{id}}},"showHiddenElements":false}""");
        await designer.WaitFor("document/viewChanged", p => p.GetProperty("documentId").GetInt32() == id);
        Assert.Equal(0, await ButtonWidth());
        await designer.Request("property/set", $$$"""{"documentId":{{{id}}},"componentIds":["e1"],"name":"Content","text":"Go"}""");
        Assert.Equal(0, await ButtonWidth());

        // Turned on again; the source never carried any of it.
        await designer.Request("view/options", $$$"""{"documentId":{{{id}}},"showHiddenElements":true}""");
        Assert.Equal(80, await ButtonWidth());
        await designer.Request("document/save", $$$"""{"documentId":{{{id}}}}""");
        Assert.Contains("Content=\"Go\" Visibility=\"Collapsed\"", await File.ReadAllTextAsync(hiddenFile), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DocumentIdsAreUniqueAcrossSessions()
    {
        int other = (await panel.Request("document/open", """{"path":"sample:basic"}""")).GetProperty("documentId").GetInt32();
        Assert.NotEqual(documentId, other);
    }
}
