// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using WpfNT.Designer.Protocol.JsonRpc;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// The server's snapping and grid options (Phase 16b, <c>designer/options</c>): one value per server, read by every
/// drag package and announced to every session. The form is Editing/Form.xaml (e1 Rectangle "box").
/// </summary>
public sealed class DesignerOptionsTests : IAsyncLifetime
{
    private readonly string dir = Directory.CreateTempSubdirectory("designer-options-").FullName;
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    public async Task InitializeAsync()
    {
        string file = Path.Combine(dir, "Form.xaml");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Editing", "Form.xaml"), file);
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

    private async Task<JsonElement> Package()
    {
        JsonElement package = await designer.Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"move","componentIds":["e1"],"pointer":{"x":70,"y":50}}""");
        await designer.Request("drag/cancel", $$$"""{"sessionId":"{{{package.GetProperty("sessionId").GetString()}}}"}""");
        return package;
    }

    [Fact]
    public async Task TheOptionChangesTheDragPackagesGrid()
    {
        JsonElement before = (await Package()).GetProperty("grid");
        Assert.False(before.GetProperty("snapToGrid").GetBoolean()); // off by default, as in Visual Studio
        Assert.Equal(8, before.GetProperty("size").GetDouble());

        JsonElement options = await designer.Request("designer/options", """{"snapToGrid":true,"gridSize":10}""");
        Assert.True(options.GetProperty("snapToGrid").GetBoolean());
        Assert.Equal(10, options.GetProperty("gridSize").GetDouble());
        Assert.True(options.GetProperty("snapToSnapLines").GetBoolean()); // not given: unchanged

        JsonElement after = (await Package()).GetProperty("grid");
        Assert.True(after.GetProperty("snapToGrid").GetBoolean());
        Assert.Equal(10, after.GetProperty("size").GetDouble());
    }

    [Fact]
    public async Task TurningSnapLinesOffPassesNoSnapLines()
    {
        Assert.NotEqual(0, (await Package()).GetProperty("snapLines").GetArrayLength());
        await designer.Request("designer/options", """{"snapToSnapLines":false}""");
        Assert.Equal(0, (await Package()).GetProperty("snapLines").GetArrayLength());
        await designer.Request("designer/options", """{"snapToSnapLines":true}""");
        Assert.NotEqual(0, (await Package()).GetProperty("snapLines").GetArrayLength());
    }

    [Fact]
    public async Task AChangeReachesEverySessionAndAnEmptyRequestReadsThem()
    {
        using Peer other = await Peer.ConnectAsync(server);
        await designer.Request("designer/options", """{"showGrid":true}""");
        Assert.True(designer.Received("designer/optionsChanged")); // the session that changed them hears it too

        JsonElement heard = await other.WaitFor("designer/optionsChanged", _ => true);
        Assert.True(heard.GetProperty("options").GetProperty("showGrid").GetBoolean());

        JsonElement read = await other.Request("designer/options", "{}");
        Assert.True(read.GetProperty("showGrid").GetBoolean());
        Assert.False(other.Received("designer/optionsChanged")); // nothing changed: nothing announced
    }

    [Fact]
    public async Task AGridSizeOutsideTwoToAHundredIsRefused()
    {
        foreach (string size in new[] { "0", "1", "101", "-8" })
        {
            Assert.Equal(RpcErrorCodes.InvalidParams, await designer.ErrorOf("designer/options", $$$"""{"gridSize":{{{size}}},"snapToGrid":true}"""));
        }

        JsonElement options = await designer.Request("designer/options", "{}");
        Assert.Equal(8, options.GetProperty("gridSize").GetDouble());
        Assert.False(options.GetProperty("snapToGrid").GetBoolean()); // a refused request changes nothing
    }

    [Fact]
    public async Task TheServerStartsWithTheHostsSettings()
    {
        await using TestServer configured = await TestServer.StartAsync(designer: new DesignerOptions { SnapToGrid = true, SnapToSnapLines = false, ShowGrid = true, GridSize = 16, Version = 0 });
        using Peer peer = await Peer.ConnectAsync(configured);
        JsonElement options = await peer.Request("designer/options", "{}");
        Assert.Equal((true, false, true, 16.0), (options.GetProperty("snapToGrid").GetBoolean(), options.GetProperty("snapToSnapLines").GetBoolean(), options.GetProperty("showGrid").GetBoolean(), options.GetProperty("gridSize").GetDouble()));
    }

    [Fact]
    public async Task EveryChangeHasAHigherVersionAndAnUnchangedRequestKeepsIt()
    {
        long start = (await designer.Request("designer/options", "{}")).GetProperty("version").GetInt64();
        JsonElement first = await designer.Request("designer/options", """{"snapToGrid":true}""");
        Assert.Equal(start + 1, first.GetProperty("version").GetInt64());
        JsonElement same = await designer.Request("designer/options", """{"snapToGrid":true}""");
        Assert.Equal(start + 1, same.GetProperty("version").GetInt64()); // nothing changed: same version, nothing announced
        JsonElement heard = await designer.WaitFor("designer/optionsChanged", p => p.GetProperty("options").GetProperty("version").GetInt64() == start + 1);
        Assert.True(heard.GetProperty("options").GetProperty("snapToGrid").GetBoolean());
    }

    [Fact]
    public void ConcurrentChangesAreAnnouncedInVersionOrderAndTheLastOneIsTheCurrentOptions()
    {
        // The review's case: Update raised Changed outside its lock, so two changes could be announced in the opposite
        // order and a listener ended with older options than the server's. Now every listener hears increasing
        // versions, and the last one it hears is Current.
        var settings = new WpfNT.Designer.Server.Editing.DesignerSettings();
        var heard = new List<DesignerOptions>();
        settings.Changed += o =>
        {
            lock (heard)
            {
                heard.Add(o);
            }

            Thread.SpinWait(200); // widen the window between the change and its announcement
        };
        Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => settings.Update(new DesignerOptionsParams { GridSize = 2 + (i % 50), SnapToGrid = i % 3 == 0 }));

        Assert.NotEmpty(heard);
        for (int i = 1; i < heard.Count; i++)
        {
            Assert.Equal(heard[i - 1].Version + 1, heard[i].Version);
        }

        Assert.Equal(settings.Current, heard[^1]);
    }
}
