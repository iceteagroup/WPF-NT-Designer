// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 9c: every WPF NT toolbox item (discovered from WPF NT, nothing hard-coded) can be dropped, and each has a
/// category and an icon.
/// </summary>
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

        // The standard WPF controls and WpfNt.Modern's: by kind, or by their [Category] (Modern), else their library.
        Assert.Contains(items, i => i.GetProperty("id").GetString() == "wpf:Button" && i.GetProperty("category").GetString() == "Controls");
        foreach (string modern in (string[])["ChartView", "RadialGauge", "KpiPanel", "KanbanBoard", "GanttView"])
        {
            Type type = WpfNT.Designer.Server.Editing.Toolbox.WpfChoices.Single(t => t.Name == modern);
            string expected = WpfNT.Designer.Server.Editing.ToolboxRules.AttributeString(type, "CategoryAttribute") ?? "WpfNt.Modern";
            Assert.Contains(items, i => i.GetProperty("id").GetString() == "wpf:" + modern && i.GetProperty("category").GetString() == expected);
        }

        // What WPF NT marks [ToolboxItem(false)] (its primitives, item containers, presenters, base classes) is not listed.
        Assert.All(items, i => Assert.True(WpfNT.Designer.Server.Editing.ToolboxRules.IsToolboxItem(WpfNT.Designer.Server.Editing.Toolbox.WpfChoices.Single(t => "wpf:" + t.Name == i.GetProperty("id").GetString()))));

        // An inline (Hyperlink, Run; Phase 16r) goes into a TextBlock and is not in the outline (it is not a FrameworkElement).
        string[] inlines = [.. WpfNT.Designer.Server.Editing.Toolbox.Items.Where(i => i.IsInline).Select(i => i.Id)];
        Assert.Contains("wpf:Hyperlink", inlines);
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
                Assert.Matches($"<{name}[ />]", text);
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

    // Phase 16o: Choose Items without a project offers WPF NT's controls, all in the toolbox; a removed one is not
    // listed any more, and comes back when it is chosen again.
    [Fact]
    public async Task ChooseItemsRemovesAWpfControlAndBringsItBack()
    {
        JsonElement[] offered = [.. (await designer.Request("toolbox/choose", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("controls").EnumerateArray()];
        JsonElement button = Assert.Single(offered, c => c.GetProperty("id").GetString() == "wpf:Button");
        Assert.True(button.GetProperty("chosen").GetBoolean());
        Assert.Equal("System.Windows.Controls.Button", button.GetProperty("typeName").GetString());
        Assert.True(Assert.Single(offered, c => c.GetProperty("id").GetString() == "wpf:ChartView").GetProperty("chosen").GetBoolean());
        Assert.DoesNotContain(offered, c => c.GetProperty("id").GetString()!.StartsWith("project:", StringComparison.Ordinal));

        await designer.Request("toolbox/choose", $$$"""{"documentId":{{{documentId}}},"remove":["wpf:Button"]}""");
        JsonElement[] items = [.. (await designer.Request("toolbox/list", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("items").EnumerateArray()];
        Assert.DoesNotContain(items, i => i.GetProperty("id").GetString() == "wpf:Button");

        await designer.Request("toolbox/choose", $$$"""{"documentId":{{{documentId}}},"add":["wpf:Button"]}""");
        items = [.. (await designer.Request("toolbox/list", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("items").EnumerateArray()];
        Assert.Equal("Controls", Assert.Single(items, i => i.GetProperty("id").GetString() == "wpf:Button").GetProperty("category").GetString());
    }

    // [ToolboxItemFilter] matching, as Visual Studio does it: Require on either side needs the same filter string on the
    // other, Prevent on either side refuses it, Allow only matches, Custom leaves it to the designer (null).
    [Theory]
    [InlineData("", "", true)]
    [InlineData("", "x:Require", false)]
    [InlineData("x:Allow", "x:Require", true)]
    [InlineData("x:Require", "", false)]
    [InlineData("x:Require", "x:Allow", true)]
    [InlineData("x:Prevent", "x:Allow", false)]
    [InlineData("x:Allow", "x:Prevent", false)]
    [InlineData("y:Allow", "x:Prevent", true)]
    [InlineData("", "x:Custom", null)]
    [InlineData("x:Custom", "y:Require", false)]
    public void ToolboxItemFiltersMatchAsVisualStudioDoes(string designer, string item, bool? expected) =>
        Assert.Equal(expected, WpfNT.Designer.Server.Editing.ToolboxRules.Supports(Filters(designer), Filters(item)));

    private static System.ComponentModel.ToolboxItemFilterAttribute[] Filters(string text) =>
        [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(f => f.Split(':')).Select(f => new System.ComponentModel.ToolboxItemFilterAttribute(f[0], Enum.Parse<System.ComponentModel.ToolboxItemFilterType>(f[1])))];
}
