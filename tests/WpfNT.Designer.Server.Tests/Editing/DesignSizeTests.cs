// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>Phase 9e: the design size presets write d:DesignWidth/d:DesignHeight on a root that sets no size of its own.</summary>
public sealed class DesignSizeTests : IAsyncLifetime
{
    private const string View = """
        <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <Grid x:Name="grid" Background="White"/>
        </UserControl>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-size-").FullName;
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

    private async Task<string> Text() =>
        (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!.ReplaceLineEndings("\n");

    private async Task<(double? Width, double? Height, bool Fixed)> Size()
    {
        JsonElement r = await designer.Request("document/designSize", $$$"""{"documentId":{{{documentId}}}}""");
        return (r.TryGetProperty("width", out JsonElement w) ? w.GetDouble() : null, r.TryGetProperty("height", out JsonElement h) ? h.GetDouble() : null, r.GetProperty("fixed").GetBoolean());
    }

    [Fact]
    public async Task APresetWritesTheDesignSizeAndTheRootTakesIt()
    {
        string before = await Text();
        Assert.Equal((null, null, false), await Size());

        await designer.Request("document/setDesignSize", $$$"""{"documentId":{{{documentId}}},"width":800,"height":600}""");
        // One attribute per line, like the attributes already there.
        Assert.Equal(
            """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                         xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                         mc:Ignorable="d"
                         d:DesignWidth="800"
                         d:DesignHeight="600">
                <Grid x:Name="grid" Background="White"/>
            </UserControl>
            """.ReplaceLineEndings("\n"),
            (await Text()).TrimEnd('\n'));
        Assert.Equal((800d, 600d, false), await Size());

        // The surface sizes the root to it.
        JsonElement layout = await designer.Request("selection/hitTest", $$$"""{"documentId":{{{documentId}}},"position":{"x":790,"y":590}}""");
        Assert.Equal("e1", layout.GetProperty("componentId").GetString());

        // Another preset replaces the values; removing keeps the namespaces; one undo per step.
        await designer.Request("document/setDesignSize", $$$"""{"documentId":{{{documentId}}},"width":1280,"height":720}""");
        Assert.Contains("d:DesignWidth=\"1280\"\n             d:DesignHeight=\"720\">", await Text(), StringComparison.Ordinal);
        await designer.Request("document/setDesignSize", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.DoesNotContain("d:Design", await Text(), StringComparison.Ordinal);
        Assert.Equal((null, null, false), await Size());
        for (int i = 0; i < 3; i++)
        {
            await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        }

        Assert.Equal(before, await Text());
    }

    [Fact]
    public async Task ARootWithItsOwnSizeIsReportedAndHalfASizeIsRefused()
    {
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e0"],"name":"Width","text":"300"}""");
        Assert.True((await Size()).Fixed);
        InvalidOperationException e = await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("document/setDesignSize", $$$"""{"documentId":{{{documentId}}},"width":800}"""));
        Assert.Contains("positive width and height", e.Message, StringComparison.Ordinal);
    }
}
