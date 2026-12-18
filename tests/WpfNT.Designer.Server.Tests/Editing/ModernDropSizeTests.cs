// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// P9: a WPF NT control dropped without a size keeps its natural size when it has one that fits; one with hardly any
/// (an empty SplitView: 0 by 0) gets 100 px for the length it lacks, and one larger than the room its parent has from
/// the drop point (a GanttView in a small canvas) gets that room.
/// </summary>
public sealed class ModernDropSizeTests : IAsyncLifetime
{
    private readonly string dir = Directory.CreateTempSubdirectory("designer-modern-drop-").FullName;
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    public async Task InitializeAsync()
    {
        string file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, "<Canvas xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"400\" Height=\"300\">\n</Canvas>\n");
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
    [InlineData("SplitView", """<SplitView Canvas.Left="20" Canvas.Top="20" Width="100" Height="100"/>""")]
    [InlineData("GanttView", """<GanttView Canvas.Left="20" Canvas.Top="20" Width="380" Height="280"/>""")]
    [InlineData("ToggleSwitch", """<ToggleSwitch Canvas.Left="20" Canvas.Top="20"/>""")]
    public async Task ADropGetsASizeOnlyWhenItsNaturalOneIsEmptyOrTooLarge(string control, string written)
    {
        string id = (await designer.Request("toolbox/list", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("displayName").GetString() == control && i.GetProperty("category").GetString() == "Modern").GetProperty("id").GetString()!;
        await designer.Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":{{{JsonSerializer.Serialize(id)}}},"parentId":"e0","bounds":{"x":20,"y":20,"width":0,"height":0}}""");
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        Assert.Contains(written, text, StringComparison.Ordinal);
    }
}
