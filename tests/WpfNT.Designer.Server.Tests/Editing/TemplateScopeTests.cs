// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>Phase 15g: editing a control's template in place (view/templateScope), against a real surface host.</summary>
public sealed class TemplateScopeTests : IAsyncLifetime
{
    private const string View = """
        <Grid x:Name="root" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Width="400" Height="300" Background="White">
            <Grid.Resources>
                <ControlTemplate x:Key="Round" TargetType="{x:Type Button}">
                    <Border x:Name="chrome" Background="{TemplateBinding Background}" BorderBrush="Black" BorderThickness="1" CornerRadius="4">
                        <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                    </Border>
                </ControlTemplate>
                <Style x:Key="Flat" TargetType="{x:Type Button}">
                    <Setter Property="Template">
                        <Setter.Value>
                            <ControlTemplate TargetType="{x:Type Button}">
                                <Grid x:Name="flat" Background="LightGray">
                                    <ContentPresenter Margin="2"/>
                                </Grid>
                            </ControlTemplate>
                        </Setter.Value>
                    </Setter>
                </Style>
                <ControlTemplate x:Key="Dotted" TargetType="{x:Type CheckBox}">
                    <Canvas x:Name="board" Background="White">
                        <Rectangle x:Name="dot" Canvas.Left="2" Canvas.Top="2" Width="6" Height="6" Fill="Black"/>
                    </Canvas>
                </ControlTemplate>
            </Grid.Resources>
            <CheckBox x:Name="check" Template="{StaticResource Dotted}" Width="80" Height="24" Margin="4,120,0,0" HorizontalAlignment="Left" VerticalAlignment="Top"/>
            <Button x:Name="ok" Content="OK" Template="{StaticResource Round}" Width="80" Height="24" Margin="4" HorizontalAlignment="Left" VerticalAlignment="Top"/>
            <Button x:Name="styled" Content="Styled" Style="{StaticResource Flat}" Width="80" Height="24" Margin="4,40,0,0" HorizontalAlignment="Left" VerticalAlignment="Top"/>
            <Button x:Name="plain" Content="Plain" Width="80" Height="24" Margin="4,80,0,0" HorizontalAlignment="Left" VerticalAlignment="Top"/>
        </Grid>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-template-").FullName;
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

    private async Task<JsonElement[]> Outline() =>
        [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];

    private async Task<string> Id(string name) =>
        (await Outline()).Single(n => n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == name).GetProperty("componentId").GetString()!;

    private static string? Prop(JsonElement node, string name) =>
        node.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private async Task<string> Text() =>
        (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!.ReplaceLineEndings("\n");

    private async Task<string?> HitTest(double x, double y) =>
        Prop(await designer.Request("selection/hitTest", $$$"""{"documentId":{{{documentId}}},"position":{"x":{{{x}}},"y":{{{y}}}}}"""), "componentId");

    private Task<JsonElement> Scope(string? componentId) =>
        designer.Request("view/templateScope", componentId is null
            ? $$$"""{"documentId":{{{documentId}}}}"""
            : $$$"""{"documentId":{{{documentId}}},"componentId":"{{{componentId}}}"}""");

    [Fact]
    public async Task TheTemplatesPartsBecomeElementsUnderTheControl()
    {
        string ok = await Id("ok");
        await Scope(ok);

        // Entering selects the template's root, as Visual Studio does (the notification came with the request).
        JsonElement selection = await designer.WaitFor("selection/changed", _ => true);

        JsonElement[] nodes = await Outline();
        JsonElement[] parts = [.. nodes.Where(n => Prop(n, "templateOf") == ok)];
        Assert.Equal(["Border", "ContentPresenter"], parts.Select(n => Prop(n, "typeName")));
        JsonElement chrome = parts[0];
        Assert.Equal("chrome", Prop(chrome, "name"));
        Assert.Equal(ok, Prop(chrome, "parentId"));
        Assert.Equal(Prop(chrome, "componentId"), Prop(parts[1], "parentId"));

        // The parts come right after their control in the outline, and have the control's place on the surface.
        int control = Array.FindIndex(nodes, n => Prop(n, "componentId") == ok);
        Assert.Equal(Prop(chrome, "componentId"), Prop(nodes[control + 1], "componentId"));
        JsonElement bounds = chrome.GetProperty("bounds");
        Assert.Equal((4d, 4d, 80d, 24d), (bounds.GetProperty("x").GetDouble(), bounds.GetProperty("y").GetDouble(), bounds.GetProperty("width").GetDouble(), bounds.GetProperty("height").GetDouble()));

        Assert.Equal(Prop(chrome, "componentId"), selection.GetProperty("componentIds")[0].GetString());

        // Hit tests find the parts, and nothing outside the template.
        Assert.Equal(Prop(parts[1], "componentId"), await HitTest(44, 16));
        Assert.Equal(Prop(chrome, "componentId"), await HitTest(5, 5));
        Assert.Null(await HitTest(300, 200));
    }

    private const string ListView = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              xmlns:sys="clr-namespace:System;assembly=System.Runtime"
              Width="400" Height="300" Background="White">
            <ListBox x:Name="list" Width="150" Height="120" Margin="10,20,0,0" HorizontalAlignment="Left" VerticalAlignment="Top">
                <ListBox.ItemTemplate>
                    <DataTemplate>
                        <Border x:Name="cell" Padding="2" Background="LightBlue">
                            <TextBlock x:Name="caption" Text="{Binding}"/>
                        </Border>
                    </DataTemplate>
                </ListBox.ItemTemplate>
                <sys:String>One</sys:String>
                <sys:String>Two</sys:String>
                <sys:String>Three</sys:String>
            </ListBox>
        </Grid>
        """;

    // Edit Additional Templates > Edit Current (Phase 16q).
    private async Task<int> OpenList()
    {
        string path = Path.Combine(dir, "List.xaml");
        await File.WriteAllTextAsync(path, ListView.ReplaceLineEndings("\n"));
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(path)}}}}""")).GetProperty("documentId").GetInt32();
        return documentId;
    }

    private static (double X, double Y, double W, double H) Box(JsonElement node)
    {
        JsonElement b = node.GetProperty("bounds");
        return (b.GetProperty("x").GetDouble(), b.GetProperty("y").GetDouble(), b.GetProperty("width").GetDouble(), b.GetProperty("height").GetDouble());
    }

    [Fact]
    public async Task AnItemTemplateEnteredShowsItsPartsOnTheFirstItem()
    {
        await OpenList();
        string list = await Id("list");
        await designer.Request("view/templateScope", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{list}}}","templateProperty":"ItemTemplate"}""");

        JsonElement[] nodes = await Outline();
        JsonElement[] parts = [.. nodes.Where(n => Prop(n, "templateOf") == list)];
        Assert.Equal(["cell", "caption"], parts.Select(n => Prop(n, "name")));
        Assert.Equal(list, Prop(parts[0], "parentId"));
        Assert.Equal(Prop(parts[0], "componentId"), Prop(parts[1], "parentId"));

        // On the first item: at the top of the list, inside it, one row high.
        (double x, double y, double w, double h) = Box(parts[0]);
        Assert.InRange(x, 10, 20);
        Assert.InRange(y, 20, 26);
        Assert.InRange(h, 10, 30);
        Assert.True(w > 0);
        (double cx, double cy, _, _) = Box(parts[1]);
        Assert.Equal((x + 2, y + 2), (cx, cy));

        // The first part is selected; hit tests find the parts, not the other items.
        Assert.Equal(Prop(parts[1], "componentId"), await HitTest(cx + 3, cy + 3));
        Assert.Null(await HitTest(x + 3, y + h + 20));

        // An edit inside the item template keeps the scope, on the same item property.
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{Prop(parts[0], "componentId")}}}"],"name":"Padding","text":"4"}""");
        Assert.Contains("<Border x:Name=\"cell\" Padding=\"4\" Background=\"LightBlue\">", await Text(), StringComparison.Ordinal);
        JsonElement[] after = [.. (await Outline()).Where(n => Prop(n, "templateOf") == list)];
        Assert.Equal(["cell", "caption"], after.Select(n => Prop(n, "name")));
        Assert.Equal((x + 4, y + 4), (Box(after[1]).X, Box(after[1]).Y));
    }

    [Fact]
    public async Task TheItemTemplateScopeComesBackAfterAHostRestart()
    {
        await OpenList();
        string list = await Id("list");
        await designer.Request("view/templateScope", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{list}}}","templateProperty":"ItemTemplate"}""");
        int oldHost = server.Server.Hosts.HostProcessId!.Value;
        await designer.Request("document/reload", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.NotEqual(oldHost, server.Server.Hosts.HostProcessId!.Value);
        Assert.Equal(["cell", "caption"], (await Outline()).Where(n => Prop(n, "templateOf") == list).Select(n => Prop(n, "name")));
    }

    private const string Headers = """
        <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="400" Height="300" Background="White">
            <GroupBox x:Name="group" Header="Group" Height="80">
                <GroupBox.HeaderTemplate>
                    <DataTemplate>
                        <TextBlock x:Name="head" Text="{Binding}" Foreground="Blue"/>
                    </DataTemplate>
                </GroupBox.HeaderTemplate>
            </GroupBox>
            <TabControl x:Name="tabs" Height="120">
                <TabControl.ContentTemplate>
                    <DataTemplate>
                        <Border x:Name="page" Padding="3">
                            <TextBlock x:Name="body" Text="{Binding}"/>
                        </Border>
                    </DataTemplate>
                </TabControl.ContentTemplate>
                <TabItem Header="One" Content="First page"/>
            </TabControl>
        </StackPanel>
        """;

    [Fact]
    public async Task AHeaderTemplateAndATabControlsContentTemplateAreEnteredOnTheirPresenters()
    {
        string path = Path.Combine(dir, "Headers.xaml");
        await File.WriteAllTextAsync(path, Headers.ReplaceLineEndings("\n"));
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(path)}}}}""")).GetProperty("documentId").GetInt32();

        // The GroupBox's header: the text block the header template built, at the top of the group box.
        string group = await Id("group");
        await designer.Request("view/templateScope", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{group}}}","templateProperty":"HeaderTemplate"}""");
        JsonElement[] parts = [.. (await Outline()).Where(n => Prop(n, "templateOf") == group)];
        Assert.Equal(["head"], parts.Select(n => Prop(n, "name")));
        (double hx, double hy, double hw, double hh) = Box(parts[0]);
        Assert.True(hy < 20 && hw > 10 && hh > 5, $"{hx},{hy} {hw}x{hh}");

        // The TabControl's selected content: the page the content template built for "First page", below the tab strip.
        string tabs = await Id("tabs");
        await designer.Request("view/templateScope", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{tabs}}}","templateProperty":"ContentTemplate"}""");
        parts = [.. (await Outline()).Where(n => Prop(n, "templateOf") == tabs)];
        Assert.Equal(["page", "body"], parts.Select(n => Prop(n, "name")));
        (double px, double py, _, _) = Box(parts[0]);
        (double bx, double by, _, _) = Box(parts[1]);
        Assert.True(py > 80 + 15, $"{py}");
        Assert.Equal((px + 3, py + 3), (bx, by));
    }

    [Fact]
    public async Task AnItemsPanelOrAnItemTemplateNotInTheDocumentIsRefused()
    {
        await OpenList();
        string list = await Id("list");
        InvalidOperationException e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            designer.Request("view/templateScope", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{list}}}","templateProperty":"ItemsPanel"}"""));
        Assert.Contains("ItemsPanel of this ListBox is not in this document", e.Message, StringComparison.Ordinal);

        // Create Empty, then Edit Current shows the new panel as the list's items host.
        await designer.Request("resource/create", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{list}}}","kind":"templateEmpty","templateProperty":"ItemsPanel"}""");
        list = await Id("list");
        await designer.Request("view/templateScope", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{list}}}","templateProperty":"ItemsPanel"}""");
        JsonElement[] parts = [.. (await Outline()).Where(n => Prop(n, "templateOf") == list)];
        Assert.Equal(["StackPanel"], parts.Select(n => Prop(n, "typeName")));
    }

    [Fact]
    public async Task EditsGoIntoTheTemplateAndTheScopeStays()
    {
        await Scope(await Id("ok"));
        string chrome = await Id("chrome");
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{chrome}}}"],"name":"CornerRadius","text":"8"}""");
        string text = await Text();
        Assert.Contains("""<Border x:Name="chrome" Background="{TemplateBinding Background}" BorderBrush="Black" BorderThickness="1" CornerRadius="8">""", text, StringComparison.Ordinal);
        Assert.Contains("""<Button x:Name="ok" Content="OK" Template="{StaticResource Round}" Width="80" Height="24" Margin="4" """, text, StringComparison.Ordinal);

        // Still in the template after the reload, and after undo.
        Assert.Contains(await Outline(), n => Prop(n, "name") == "chrome" && Prop(n, "templateOf") is not null);
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("CornerRadius=\"4\"", await Text(), StringComparison.Ordinal);
        Assert.Contains(await Outline(), n => Prop(n, "name") == "chrome" && Prop(n, "templateOf") is not null);
    }

    [Fact]
    public async Task APartIsDeletedFromTheTemplate()
    {
        string ok = await Id("ok");
        await Scope(ok);
        string presenter = (await Outline()).Single(n => Prop(n, "templateOf") == ok && Prop(n, "typeName") == "ContentPresenter").GetProperty("componentId").GetString()!;
        await designer.Request("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{presenter}}}"]}""");
        string text = await Text();
        Assert.DoesNotContain("<ContentPresenter HorizontalAlignment=\"Center\"", text, StringComparison.Ordinal);
        Assert.Contains("<ContentPresenter Margin=\"2\"/>", text, StringComparison.Ordinal);
        // The template came before the control, so the control's id moved; the scope stayed on it.
        ok = await Id("ok");
        JsonElement[] parts = [.. (await Outline()).Where(n => Prop(n, "templateOf") == ok)];
        Assert.Equal(["Border"], parts.Select(n => Prop(n, "typeName")));
    }

    [Fact]
    public async Task APartIsMovedInsideTheTemplate()
    {
        await Scope(await Id("check"));
        string dot = await Id("dot");
        string board = await Id("board");
        JsonElement package = await designer.Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"move","componentIds":["{{{dot}}}"],"pointer":{"x":0,"y":0}}""");
        // The part's place in root coordinates: the control is at 4,120, the dot moves to 20,10 inside it.
        await designer.Request("drag/commit", $$$"""{"sessionId":"{{{package.GetProperty("sessionId").GetString()}}}","bounds":[{"componentId":"{{{dot}}}","bounds":{"x":24,"y":130,"width":6,"height":6}}],"targetParentId":"{{{board}}}"}""");
        Assert.Contains("""<Rectangle x:Name="dot" Canvas.Left="20" Canvas.Top="10" Width="6" Height="6" Fill="Black"/>""", await Text(), StringComparison.Ordinal);
        Assert.Contains(await Outline(), n => Prop(n, "name") == "dot" && Prop(n, "templateOf") is not null);
    }

    [Fact]
    public async Task ReturningShowsTheDocumentAndSelectsTheControl()
    {
        string ok = await Id("ok");
        await Scope(ok);
        await Scope(null);
        await designer.WaitFor("selection/changed", p => p.GetProperty("componentIds").EnumerateArray().FirstOrDefault().ValueKind == JsonValueKind.String && p.GetProperty("componentIds")[0].GetString() == ok);
        Assert.DoesNotContain(await Outline(), n => Prop(n, "templateOf") is not null);
        Assert.Equal(ok, await HitTest(44, 16));
    }

    [Fact]
    public async Task AStylesTemplateSetterIsEditedToo()
    {
        string styled = await Id("styled");
        await Scope(styled);
        JsonElement[] parts = [.. (await Outline()).Where(n => Prop(n, "templateOf") == styled)];
        Assert.Equal(["Grid", "ContentPresenter"], parts.Select(n => Prop(n, "typeName")));
        Assert.Equal("flat", Prop(parts[0], "name"));
    }

    [Fact]
    public async Task ATemplateOutsideTheDocumentIsRefused()
    {
        string plain = await Id("plain");
        var error = await Assert.ThrowsAnyAsync<Exception>(() => Scope(plain));
        Assert.True(error.Message.Contains("not in this document", StringComparison.Ordinal), error.Message);
        Assert.DoesNotContain(await Outline(), n => Prop(n, "templateOf") is not null);
    }

    [Fact]
    public async Task EditACopyThenEditingItInPlace()
    {
        string plain = await Id("plain");
        await designer.Request("resource/create", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{plain}}}","kind":"templateCopy"}""");
        plain = await Id("plain");
        await Scope(plain);
        JsonElement[] parts = [.. (await Outline()).Where(n => Prop(n, "templateOf") == plain)];
        Assert.NotEmpty(parts);
        Assert.Contains(parts, n => Prop(n, "typeName") == "ContentPresenter");
    }

    [Fact]
    public async Task ATemplatesPartsCannotBeHidden()
    {
        // Phase 16m: the parts are built by the template, where d:IsHidden would do nothing; the outline has no eye there.
        string ok = await Id("ok");
        await Scope(ok);
        string chrome = await Id("chrome");
        string before = await Text();
        Assert.Equal(-32602, await designer.ErrorOf("component/setDesignFlags", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{chrome}}}"],"isHidden":true}"""));
        Assert.Equal(before, await Text());
    }
}
