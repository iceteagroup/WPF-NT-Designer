// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>Phase 9c: the outline's moves (component/reparent): reorder, promote, demote, and what is refused.</summary>
public sealed class ReparentTests : IAsyncLifetime
{
    private const string View = """
        <StackPanel x:Name="root" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="400" Height="300">
            <Button x:Name="a" Content="A"/>
            <Button x:Name="b" Content="B"/>
            <Button x:Name="c" Content="C"/>
            <Border x:Name="box" Height="40"/>
            <Canvas x:Name="canvas" Height="80">
                <Button x:Name="d" Canvas.Left="10" Canvas.Top="20" Content="D"/>
            </Canvas>
        </StackPanel>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-reparent-").FullName;
    private string file = null!;
    private TestServer server = null!;
    private Peer designer = null!;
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

    private Task<JsonElement> Reparent(string ids, string parent, int index) =>
        designer.Request("component/reparent", $$$"""{"documentId":{{{documentId}}},"componentIds":[{{{ids}}}],"parentId":"{{{parent}}}","index":{{{index}}}}""");

    private async Task<string> Saved()
    {
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        return (await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n");
    }

    // The ids of the root's children, in order, by name.
    private async Task<string> Order(string parentName)
    {
        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];
        string parentId = nodes.Single(n => n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == parentName).GetProperty("componentId").GetString()!;
        return string.Join(" ", nodes.Where(n => n.TryGetProperty("parentId", out JsonElement p) && p.GetString() == parentId).Select(n => n.TryGetProperty("name", out JsonElement nm) ? nm.GetString() : "?"));
    }

    private async Task<string> Id(string name)
    {
        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];
        return nodes.Single(n => n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == name).GetProperty("componentId").GetString()!;
    }

    [Fact]
    public async Task MovesDownAndUpWithinAParent()
    {
        await Reparent($"\"{await Id("a")}\"", "e0", 1);
        Assert.Equal("b a c box canvas", await Order("root"));
        await Reparent($"\"{await Id("c")}\"", "e0", 0);
        Assert.Equal("c b a box canvas", await Order("root"));
        await Reparent($"\"{await Id("canvas")}\"", "e0", 4);
        Assert.Equal("c b a box canvas", await Order("root"));
        string text = await Saved();
        Assert.Contains("    <Button x:Name=\"c\" Content=\"C\"/>\n    <Button x:Name=\"b\" Content=\"B\"/>\n    <Button x:Name=\"a\" Content=\"A\"/>\n    <Border", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PromotesOutOfACanvasAndDemotesIntoABorder()
    {
        // Promote d: out of the canvas, after it; the canvas's layout properties go.
        await Reparent($"\"{await Id("d")}\"", "e0", 5);
        Assert.Equal("a b c box canvas d", await Order("root"));

        // Demote b into the (empty) Border before it... into box.
        await Reparent($"\"{await Id("b")}\"", await Id("box"), 0);
        Assert.Equal("a c box canvas d", await Order("root"));
        Assert.Equal("b", await Order("box"));

        string text = await Saved();
        Assert.Contains("<Button x:Name=\"d\" Content=\"D\"/>", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Canvas.Left", text, StringComparison.Ordinal);
        Assert.Matches("<Border x:Name=\"box\" Height=\"40\">\\s*<Button x:Name=\"b\" Content=\"B\"/>\\s*</Border>", text);

        // One undo step each.
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal("a b c box canvas d", await Order("root"));
    }

    [Fact]
    public async Task RefusesTheRootAMoveIntoItselfAndAFullContainer()
    {
        Assert.Contains("root", (await Error(Reparent("\"e0\"", await Id("canvas"), 0))).ToLowerInvariant(), StringComparison.Ordinal);
        Assert.Contains("itself", await Error(Reparent($"\"{await Id("canvas")}\"", await Id("canvas"), 0)), StringComparison.Ordinal);
        await Reparent($"\"{await Id("a")}\"", await Id("box"), 0);
        Assert.Contains("cannot take another child", await Error(Reparent($"\"{await Id("b")}\"", await Id("box"), 0)), StringComparison.Ordinal);
    }

    private static async Task<string> Error(Task<JsonElement> call)
    {
        InvalidOperationException e = await Assert.ThrowsAsync<InvalidOperationException>(() => call);
        return e.Message;
    }
}
