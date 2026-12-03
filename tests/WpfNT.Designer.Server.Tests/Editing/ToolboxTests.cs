// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>Phase 9c: every built-in toolbox item can be dropped, and each has a category and an icon.</summary>
public sealed class ToolboxTests : IAsyncLifetime
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="800" Height="600">
        </Canvas>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-toolbox-").FullName;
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

    [Fact]
    public async Task EveryBuiltInItemCanBeDropped()
    {
        JsonElement[] items = [.. (await designer.Request("toolbox/list", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("items").EnumerateArray()];
        Assert.True(items.Length >= 30, $"{items.Length} items");
        Assert.All(items, i =>
        {
            Assert.False(string.IsNullOrEmpty(i.GetProperty("category").GetString()));
            Assert.False(string.IsNullOrEmpty(i.GetProperty("iconId").GetString()));
        });
        Assert.Contains(items, i => i.GetProperty("id").GetString() == "wpf:DockPanel" && i.GetProperty("category").GetString() == "Containers");

        // An inline (Hyperlink; Phase 16r) goes into a TextBlock and is not in the outline (it is not a FrameworkElement).
        string[] inlines = ["wpf:Hyperlink"];
        int x = 10;
        foreach (JsonElement item in items.Where(i => !inlines.Contains(i.GetProperty("id").GetString())))
        {
            string id = item.GetProperty("id").GetString()!;
            await designer.Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"{{{id}}}","parentId":"e0","bounds":{"x":{{{x}}},"y":10,"width":0,"height":0}}""");
            x += 2;
        }

        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];
        string textBlock = nodes.First(n => n.GetProperty("typeName").GetString() == "TextBlock").GetProperty("componentId").GetString()!;
        foreach (string id in inlines)
        {
            await designer.Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"{{{id}}}","parentId":"{{{textBlock}}}","bounds":{"x":0,"y":0,"width":0,"height":0}}""");
        }

        string[] types = [.. nodes.Select(n => n.GetProperty("typeName").GetString()!)];
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        foreach (JsonElement item in items)
        {
            string name = item.GetProperty("displayName").GetString()!;
            if (inlines.Contains(item.GetProperty("id").GetString()))
            {
                Assert.Contains($"<{name}>", text, StringComparison.Ordinal);
            }
            else
            {
                Assert.Contains(name, types);
            }
        }
    }

    [Fact]
    public async Task EveryBuiltInItemSaysWhatItIsAndWhereItComesFrom()
    {
        JsonElement[] items = [.. (await designer.Request("toolbox/list", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("items").EnumerateArray()];
        Assert.All(items, i =>
        {
            string name = i.GetProperty("displayName").GetString()!;
            Assert.False(string.IsNullOrEmpty(i.GetProperty("description").GetString()), name);
            Assert.Equal("WPF NT", i.GetProperty("source").GetString());
            Assert.EndsWith("." + name, i.GetProperty("typeName").GetString(), StringComparison.Ordinal);
            Assert.False(string.IsNullOrEmpty(i.GetProperty("assemblyName").GetString()), name);
            Assert.Matches(@"^\d+\.\d+", i.GetProperty("assemblyVersion").GetString());
        });
        JsonElement button = items.Single(i => i.GetProperty("id").GetString() == "wpf:Button");
        Assert.Equal("System.Windows.Controls.Button", button.GetProperty("typeName").GetString());
        Assert.Equal(typeof(System.Windows.Controls.Button).Assembly.GetName().Name, button.GetProperty("assemblyName").GetString());
    }

    // Phase 16o: Choose Items without a project offers WPF NT's controls; a chosen one is listed and drops, a removed
    // built-in is not listed any more.
    [Fact]
    public async Task ChooseItemsAddsAWpfControlAndRemovesABuiltIn()
    {
        JsonElement[] offered = [.. (await designer.Request("toolbox/choose", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("controls").EnumerateArray()];
        JsonElement accessText = Assert.Single(offered, c => c.GetProperty("id").GetString() == "wpf:AccessText");
        Assert.False(accessText.GetProperty("chosen").GetBoolean());
        Assert.Equal("System.Windows.Controls.AccessText", accessText.GetProperty("typeName").GetString());
        Assert.DoesNotContain(offered, c => c.GetProperty("id").GetString()!.StartsWith("project:", StringComparison.Ordinal));

        await designer.Request("toolbox/choose", $$$"""{"documentId":{{{documentId}}},"add":["wpf:AccessText"],"remove":["wpf:Button"]}""");
        JsonElement[] items = [.. (await designer.Request("toolbox/list", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("items").EnumerateArray()];
        JsonElement added = Assert.Single(items, i => i.GetProperty("id").GetString() == "wpf:AccessText");
        Assert.Equal("Chosen items", added.GetProperty("category").GetString());
        Assert.Equal("WPF NT", added.GetProperty("source").GetString());
        Assert.DoesNotContain(items, i => i.GetProperty("id").GetString() == "wpf:Button");

        await designer.Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"wpf:AccessText","parentId":"e0","bounds":{"x":10,"y":10,"width":0,"height":0}}""");
        string[] types = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("typeName").GetString()!)];
        Assert.Contains("AccessText", types);
    }
}
