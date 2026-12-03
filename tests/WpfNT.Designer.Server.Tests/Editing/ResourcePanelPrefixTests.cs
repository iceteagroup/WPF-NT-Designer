// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// The Resources panel (Phase 16s) in a document whose WPF namespace has a prefix (Phase 16r): the resources it
/// adds and the references it writes use that prefix, so the document still loads.
/// </summary>
public sealed class ResourcePanelPrefixTests : IAsyncLifetime
{
    private const string View = """
        <wpf:Grid x:Name="root" xmlns:wpf="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  Width="400" Height="300">
            <wpf:Grid.Resources>
                <wpf:SolidColorBrush x:Key="Accent" Color="#FF2E8B57"/>
            </wpf:Grid.Resources>
            <wpf:Button x:Name="ok" Content="OK" Width="80" Height="24" HorizontalAlignment="Left" VerticalAlignment="Top"/>
        </wpf:Grid>
        """;

    private static readonly string Original = View.ReplaceLineEndings("\n");

    private readonly string dir = Directory.CreateTempSubdirectory("designer-resource-prefix-").FullName;
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    public async Task InitializeAsync()
    {
        string file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, Original);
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

    private async Task<string> Id(string name)
    {
        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];
        return nodes.Single(n => n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == name).GetProperty("componentId").GetString()!;
    }

    private async Task<string> Text() =>
        (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!.ReplaceLineEndings("\n");

    [Fact]
    public async Task AddedResourcesAndAppliedReferencesUseTheDocumentsWpfPrefix()
    {
        string ok = await Id("ok");
        Assert.Equal("Background", (await designer.Request("resource/apply", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{ok}}}","key":"Accent"}""")).GetProperty("propertyName").GetString());
        Assert.Contains("VerticalAlignment=\"Top\" Background=\"{wpf:StaticResource Accent}\"/>", await Text(), StringComparison.Ordinal);

        Assert.Equal("Brush1", (await designer.Request("resource/add", $$$"""{"documentId":{{{documentId}}},"scope":"e0","kind":"solidColorBrush"}""")).GetProperty("key").GetString());
        Assert.Equal("GradientBrush1", (await designer.Request("resource/add", $$$"""{"documentId":{{{documentId}}},"scope":"e0","kind":"linearGradientBrush"}""")).GetProperty("key").GetString());
        Assert.Equal("ButtonStyle1", (await designer.Request("resource/add", $$$"""{"documentId":{{{documentId}}},"scope":"e0","kind":"style","componentId":"{{{await Id("ok")}}}"}""")).GetProperty("key").GetString());
        string text = await Text();
        Assert.Contains("<wpf:SolidColorBrush x:Key=\"Brush1\" Color=\"#FF808080\"/>", text, StringComparison.Ordinal);
        Assert.Contains("<wpf:LinearGradientBrush x:Key=\"GradientBrush1\"", text, StringComparison.Ordinal);
        Assert.Contains("<wpf:GradientStop Color=\"#FFFFFFFF\" Offset=\"0\"/>", text, StringComparison.Ordinal);
        Assert.Contains("</wpf:LinearGradientBrush>", text, StringComparison.Ordinal);
        Assert.Contains("<wpf:Style x:Key=\"ButtonStyle1\" TargetType=\"{x:Type wpf:Button}\"/>", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<SolidColorBrush", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<Style", text, StringComparison.Ordinal);

        // The new keys are in the tree (element ids move as elements are added: asked again).
        JsonElement tree = await designer.Request("resource/tree", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(["Accent", "Brush1", "GradientBrush1", "ButtonStyle1"], tree.GetProperty("scopes")[0].GetProperty("resources").EnumerateArray().Select(r => r.GetProperty("key").GetString()));

        // The live view loaded them: the new brush and style are found from the Button.
        Assert.Equal("Background", (await designer.Request("resource/apply", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await Id("ok")}}}","key":"Brush1"}""")).GetProperty("propertyName").GetString());
        Assert.Equal("Style", (await designer.Request("resource/apply", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await Id("ok")}}}","key":"ButtonStyle1"}""")).GetProperty("propertyName").GetString());
        text = await Text();
        Assert.Contains("Background=\"{wpf:StaticResource Brush1}\" Style=\"{wpf:StaticResource ButtonStyle1}\"/>", text, StringComparison.Ordinal);
    }
}
