// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>Phase 15b: Edit Style, Edit Template and Convert to New Resource (resource/create), against a real surface host.</summary>
public sealed class ResourceTests : IAsyncLifetime
{
    private const string View = """
        <Grid x:Name="root" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Width="400" Height="300" Background="White">
            <Button x:Name="ok" Content="OK" Width="80" Height="24" Background="Red" Margin="4" HorizontalAlignment="Left" VerticalAlignment="Top"/>
            <TextBlock x:Name="label" Text="{Binding Name}" Margin="10,40,0,0"/>
        </Grid>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-resources-").FullName;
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

    private async Task<string?> Create(string name, string kind, string extra = "")
    {
        string componentId = name == "root" ? "e0" : await Id(name);
        JsonElement result = await designer.Request("resource/create", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{componentId}}}","kind":"{{{kind}}}"{{{extra}}}}""");
        return result.TryGetProperty("key", out JsonElement key) ? key.GetString() : null;
    }

    private async Task<string> Id(string name)
    {
        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];
        return nodes.Single(n => n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == name).GetProperty("componentId").GetString()!;
    }

    private async Task<string> Text() =>
        (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!.ReplaceLineEndings("\n");

    // Saves the document and opens the file in a new session: what the loader reports about the written XAML.
    private async Task<string[]> Reopened()
    {
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        using Peer other = await Peer.ConnectAsync(server);
        JsonElement opened = await other.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""");
        return [.. opened.GetProperty("diagnostics").EnumerateArray().Select(d => d.GetProperty("message").GetString()!)];
    }

    [Fact]
    public async Task CreateEmptyStyleAddsTheResourcesAndRefersToIt()
    {
        Assert.Equal("ButtonStyle1", await Create("ok", "styleEmpty"));
        string text = await Text();
        Assert.Contains("""
                  Width="400" Height="300" Background="White">
                <Grid.Resources>
                    <Style x:Key="ButtonStyle1" TargetType="{x:Type Button}"/>
                </Grid.Resources>
                <Button x:Name="ok" Content="OK" Width="80" Height="24" Background="Red" Margin="4" HorizontalAlignment="Left" VerticalAlignment="Top" Style="{DynamicResource ButtonStyle1}"/>
            """.ReplaceLineEndings("\n"), text, StringComparison.Ordinal);

        // A second one gets the next key, into the same resources.
        Assert.Equal("ButtonStyle2", await Create("ok", "styleEmpty"));
        Assert.Contains("    <Style x:Key=\"ButtonStyle1\" TargetType=\"{x:Type Button}\"/>\n        <Style x:Key=\"ButtonStyle2\" TargetType=\"{x:Type Button}\"/>", await Text(), StringComparison.Ordinal);
        Assert.Empty(await Reopened());
    }

    // NT-16: "Define in: This document" lists the element and its ancestors, root first, as Visual Studio does, and the
    // resource goes into the chosen element's resources.
    [Fact]
    public async Task AResourceCanGoIntoTheElementsOwnResources()
    {
        string ok = await Id("ok");
        JsonElement document = (await designer.Request("resource/targets", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{ok}}}"}""")).GetProperty("targets")[0];
        Assert.Equal(["Grid root", "Button ok"], document.GetProperty("owners").EnumerateArray().Select(o => o.GetProperty("name").GetString()));
        Assert.Equal(["e0", ok], document.GetProperty("owners").EnumerateArray().Select(o => o.GetProperty("componentId").GetString()));

        Assert.Equal("ButtonStyle1", await Create("ok", "styleEmpty", $$$""","ownerId":"{{{ok}}}" """));
        string text = await Text();
        Assert.DoesNotContain("<Grid.Resources>", text, StringComparison.Ordinal);
        Assert.True(text.Contains("""
                <Button x:Name="ok" Content="OK" Width="80" Height="24" Background="Red" Margin="4" HorizontalAlignment="Left" VerticalAlignment="Top" Style="{DynamicResource ButtonStyle1}">
                    <Button.Resources>
                        <Style x:Key="ButtonStyle1" TargetType="{x:Type Button}"/>
                    </Button.Resources>
                </Button>
            """.ReplaceLineEndings("\n"), StringComparison.Ordinal), text);

        // Its own resources are read after its attributes, so a converted value refers to them dynamically.
        Assert.Equal("SolidColorBrush1", await Create("ok", "convert", $$$""","propertyName":"Background","ownerId":"{{{await Id("ok")}}}" """));
        Assert.Contains("Background=\"{DynamicResource SolidColorBrush1}\"", await Text(), StringComparison.Ordinal);
        Assert.Empty(await Reopened());
    }

    [Fact]
    public async Task EditACopyOfTheStyleWritesTheThemeStyleFlattened()
    {
        Assert.Equal("Primary", await Create("ok", "styleCopy", ",\"key\":\"Primary\""));
        string text = await Text();
        Assert.True(text.Contains("<Style x:Key=\"Primary\" TargetType=\"{x:Type Button}\">", StringComparison.Ordinal), text);
        Assert.Contains("Style=\"{DynamicResource Primary}\"", text, StringComparison.Ordinal);

        // As Visual Studio writes it: one style, values as attributes, no namespaces of its own.
        Assert.DoesNotContain("Style.BasedOn", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<ResourceDictionary", text, StringComparison.Ordinal);
        Assert.DoesNotContain("xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" ", text[200..], StringComparison.Ordinal);
        // Colours as named brushes before the style, the focus visual as a style of its own (Phase 15e), as Visual Studio writes them.
        Assert.True(text.Contains("<SolidColorBrush x:Key=\"Button.Static.Background\" Color=\"#FFDDDDDD\"/>", StringComparison.Ordinal), text);
        Assert.Contains("<SolidColorBrush x:Key=\"Button.MouseOver.Border\" Color=\"#FF3C7FB1\"/>", text, StringComparison.Ordinal);
        Assert.Contains("<SolidColorBrush x:Key=\"Button.Disabled.Foreground\" Color=\"#FF838383\"/>", text, StringComparison.Ordinal);
        Assert.Contains("<Style x:Key=\"FocusVisual\">", text, StringComparison.Ordinal);
        Assert.Contains("<Setter Property=\"FrameworkElement.FocusVisualStyle\" Value=\"{StaticResource FocusVisual}\"/>", text, StringComparison.Ordinal);
        Assert.Contains("<Setter Property=\"Panel.Background\" Value=\"{StaticResource Button.Static.Background}\"/>", text, StringComparison.Ordinal);
        Assert.Contains("<Setter Property=\"Panel.Background\" TargetName=\"border\" Value=\"{StaticResource Button.MouseOver.Background}\"/>", text, StringComparison.Ordinal);
        Assert.True(text.IndexOf("x:Key=\"Button.Static.Background\"", StringComparison.Ordinal) < text.IndexOf("<Style x:Key=\"Primary\"", StringComparison.Ordinal));
        Assert.Contains("<Setter Property=\"Control.HorizontalContentAlignment\" Value=\"Center\"/>", text, StringComparison.Ordinal);
        Assert.Contains("<Setter Property=\"Control.Template\">", text, StringComparison.Ordinal);
        Assert.Contains("<ControlTemplate TargetType=\"ButtonBase\">", text, StringComparison.Ordinal);
        Assert.Matches("<Trigger Property=\"UIElement.IsMouseOver\" Value=\"True\">", text);
        Assert.Empty(await Reopened());
    }

    [Fact]
    public async Task EditACopyOfTheTemplate()
    {
        // NT-4: as in Visual Studio, Edit Template > Edit a Copy copies the whole style, its template included, and the
        // element uses the style; the template is written as Visual Studio writes it (x:Name, TemplateBinding without
        // the owner, a uniform thickness once, "/>").
        Assert.Equal("ButtonStyle1", await Create("ok", "templateCopy"));
        string text = await Text();
        Assert.True(text.Contains("<Style x:Key=\"ButtonStyle1\" TargetType=\"{x:Type Button}\">", StringComparison.Ordinal), text);
        Assert.Contains("Style=\"{DynamicResource ButtonStyle1}\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Template=\"{DynamicResource", text, StringComparison.Ordinal);
        Assert.Contains("<Setter Property=\"FrameworkElement.FocusVisualStyle\" Value=\"{StaticResource FocusVisual}\"/>", text, StringComparison.Ordinal);
        Assert.Contains("<Setter Property=\"Control.Template\">", text, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"border\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain(" Name=\"border\"", text, StringComparison.Ordinal);
        Assert.Contains("{TemplateBinding BorderThickness}", text, StringComparison.Ordinal);
        Assert.DoesNotContain("{TemplateBinding Border.", text, StringComparison.Ordinal);
        Assert.DoesNotContain(" />", text, StringComparison.Ordinal);
        Assert.Contains("<ContentPresenter ", text, StringComparison.Ordinal);
        Assert.Empty(await Reopened());

        // Create Empty: a Grid to start from.
        Assert.Equal("ButtonTemplate1", await Create("ok", "templateEmpty"));
        Assert.Contains("<ControlTemplate x:Key=\"ButtonTemplate1\" TargetType=\"{x:Type Button}\">\n            <Grid/>\n        </ControlTemplate>", await Text(), StringComparison.Ordinal);
        Assert.Contains("Template=\"{DynamicResource ButtonTemplate1}\"", await Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStyleForAllHasNoKeyAndIsNotSetOnTheElement()
    {
        Assert.Null(await Create("ok", "styleEmpty", ",\"applyToAll\":true"));
        string text = await Text();
        Assert.Contains("<Style TargetType=\"{x:Type Button}\"/>", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Style=\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConvertToNewResourceWritesTheValueAsATypedResource()
    {
        Assert.Equal("SolidColorBrush1", await Create("ok", "convert", ",\"propertyName\":\"Background\""));
        Assert.Equal("Thickness1", await Create("ok", "convert", ",\"propertyName\":\"Margin\""));
        Assert.Equal("ButtonWidth", await Create("ok", "convert", ",\"propertyName\":\"Width\",\"key\":\"ButtonWidth\""));
        string text = await Text();
        Assert.Contains("""
                <Grid.Resources>
                    <SolidColorBrush x:Key="SolidColorBrush1" Color="Red"/>
                    <Thickness x:Key="Thickness1">4</Thickness>
                    <sys:Double x:Key="ButtonWidth">80</sys:Double>
                </Grid.Resources>
                <Button x:Name="ok" Content="OK" Width="{StaticResource ButtonWidth}" Height="24" Background="{StaticResource SolidColorBrush1}" Margin="{StaticResource Thickness1}" HorizontalAlignment="Left" VerticalAlignment="Top"/>
            """.ReplaceLineEndings("\n"), text, StringComparison.Ordinal);
        Assert.Contains("xmlns:sys=\"clr-namespace:System;assembly=mscorlib\"", text, StringComparison.Ordinal);

        // The root refers to its own resources dynamically (its attributes are read first).
        Assert.Equal("SolidColorBrush2", await Create("root", "convert", ",\"propertyName\":\"Background\""));
        Assert.Contains("Background=\"{DynamicResource SolidColorBrush2}\"", await Text(), StringComparison.Ordinal);
        Assert.Empty(await Reopened());

        // Only resources that fit the property are listed for it.
        JsonElement listed = await designer.Request("binding/resources", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await Id("ok")}}}","propertyName":"Foreground"}""");
        Assert.Equal(["SolidColorBrush1", "SolidColorBrush2"], listed.GetProperty("resources").EnumerateArray().Select(r => r.GetProperty("key").GetString()!).Order());
    }

    [Fact]
    public async Task EachIsOneUndoStepAndWhatCannotWorkIsRefused()
    {
        string before = await Text();
        await Create("ok", "styleCopy");
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(before, await Text());

        Assert.Contains("not a Control", await Error(Create("label", "templateCopy")), StringComparison.Ordinal);
        Assert.Contains("markup extension", await Error(Create("label", "convert", ",\"propertyName\":\"Text\"")), StringComparison.Ordinal);
        Assert.Contains("no local value", await Error(Create("ok", "convert", ",\"propertyName\":\"Foreground\"")), StringComparison.Ordinal);
        Assert.Equal(-32602, await designer.ErrorOf("resource/create", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await Id("ok")}}}","kind":"convert"}"""));
    }

    private const string Lists = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Width="400" Height="300">
            <ListBox x:Name="list" Width="120" Height="80" HorizontalAlignment="Left" VerticalAlignment="Top">
                <ListBoxItem>One</ListBoxItem>
            </ListBox>
            <ListBox x:Name="templated" Width="120" Height="80" HorizontalAlignment="Right" VerticalAlignment="Top">
                <ListBox.ItemTemplate>
                    <DataTemplate>
                        <TextBlock Text="{Binding}"/>
                    </DataTemplate>
                </ListBox.ItemTemplate>
            </ListBox>
            <TabControl x:Name="tabs" Width="120" Height="80" VerticalAlignment="Bottom" HorizontalAlignment="Left"/>
            <GroupBox x:Name="group" Header="Group" Width="120" Height="80" VerticalAlignment="Bottom" HorizontalAlignment="Right"/>
        </Grid>
        """;

    // Opens the lists view in place of the default one; the helpers then act on it.
    private async Task OpenLists()
    {
        file = Path.Combine(dir, "Lists.xaml");
        await File.WriteAllTextAsync(file, Lists.ReplaceLineEndings("\n"));
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
    }

    private Task<string?> Additional(string name, string kind, string property) => Create(name, kind, $",\"templateProperty\":\"{property}\"");

    [Fact]
    public async Task EditAdditionalTemplatesCreateEmptyWritesEachResource()
    {
        await OpenLists();
        Assert.Equal("DataTemplate1", await Additional("list", "templateEmpty", "ItemTemplate"));
        Assert.Equal("ListBoxItemStyle1", await Additional("list", "templateEmpty", "ItemContainerStyle"));
        Assert.Equal("ItemsPanelTemplate1", await Additional("list", "templateEmpty", "ItemsPanel"));
        Assert.Equal("DataTemplate2", await Additional("tabs", "templateEmpty", "ContentTemplate"));
        Assert.Equal("DataTemplate3", await Additional("group", "templateEmpty", "HeaderTemplate"));
        Assert.Equal("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  Width="400" Height="300">
                <Grid.Resources>
                    <DataTemplate x:Key="DataTemplate1">
                        <Grid/>
                    </DataTemplate>
                    <Style x:Key="ListBoxItemStyle1" TargetType="{x:Type ListBoxItem}"/>
                    <ItemsPanelTemplate x:Key="ItemsPanelTemplate1">
                        <StackPanel IsItemsHost="True"/>
                    </ItemsPanelTemplate>
                    <DataTemplate x:Key="DataTemplate2">
                        <Grid/>
                    </DataTemplate>
                    <DataTemplate x:Key="DataTemplate3">
                        <Grid/>
                    </DataTemplate>
                </Grid.Resources>
                <ListBox x:Name="list" Width="120" Height="80" HorizontalAlignment="Left" VerticalAlignment="Top" ItemTemplate="{DynamicResource DataTemplate1}" ItemContainerStyle="{DynamicResource ListBoxItemStyle1}" ItemsPanel="{DynamicResource ItemsPanelTemplate1}">
                    <ListBoxItem>One</ListBoxItem>
                </ListBox>
                <ListBox x:Name="templated" Width="120" Height="80" HorizontalAlignment="Right" VerticalAlignment="Top">
                    <ListBox.ItemTemplate>
                        <DataTemplate>
                            <TextBlock Text="{Binding}"/>
                        </DataTemplate>
                    </ListBox.ItemTemplate>
                </ListBox>
                <TabControl x:Name="tabs" Width="120" Height="80" VerticalAlignment="Bottom" HorizontalAlignment="Left" ContentTemplate="{DynamicResource DataTemplate2}"/>
                <GroupBox x:Name="group" Header="Group" Width="120" Height="80" VerticalAlignment="Bottom" HorizontalAlignment="Right" HeaderTemplate="{DynamicResource DataTemplate3}"/>
            </Grid>
            """.ReplaceLineEndings("\n"), await Text());
        Assert.Empty(await Reopened());
    }

    [Fact]
    public async Task EditAdditionalTemplatesEditACopyWritesTheCurrentValue()
    {
        await OpenLists();

        // An inline item template moves into the resources, as it is; the property element is replaced by the reference.
        Assert.Equal("DataTemplate1", await Additional("templated", "templateCopy", "ItemTemplate"));
        string text = await Text();
        Assert.True(text.Contains("""
                <Grid.Resources>
                    <DataTemplate x:Key="DataTemplate1">
                        <TextBlock Text="{Binding}"/>
                    </DataTemplate>
                </Grid.Resources>
            """.ReplaceLineEndings("\n"), StringComparison.Ordinal), text);
        Assert.Contains("<ListBox x:Name=\"templated\" Width=\"120\" Height=\"80\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\" ItemTemplate=\"{DynamicResource DataTemplate1}\">\n    </ListBox>", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ListBox.ItemTemplate", text, StringComparison.Ordinal);

        // A copy of a keyed template of the document (what the first copy left) is copied as written too, under its new key.
        Assert.Equal("DataTemplate2", await Additional("templated", "templateCopy", "ItemTemplate"));
        text = await Text();
        Assert.True(text.Contains("""
                    <DataTemplate x:Key="DataTemplate2">
                        <TextBlock Text="{Binding}"/>
                    </DataTemplate>
            """.ReplaceLineEndings("\n"), StringComparison.Ordinal), text);
        Assert.Contains("ItemTemplate=\"{DynamicResource DataTemplate2}\"", text, StringComparison.Ordinal);

        // The theme's items panel, and the theme's item container style flattened like Edit Style's copy.
        Assert.Equal("ItemsPanelTemplate1", await Additional("list", "templateCopy", "ItemsPanel"));
        Assert.Contains("""
                    <ItemsPanelTemplate x:Key="ItemsPanelTemplate1">
                        <VirtualizingStackPanel IsItemsHost="True"/>
                    </ItemsPanelTemplate>
            """.ReplaceLineEndings("\n"), await Text(), StringComparison.Ordinal);
        Assert.Equal("ListBoxItemStyle1", await Additional("list", "templateCopy", "ItemContainerStyle"));
        text = await Text();
        Assert.Contains("<Style x:Key=\"ListBoxItemStyle1\" TargetType=\"{x:Type ListBoxItem}\">", text, StringComparison.Ordinal);
        Assert.Contains("ItemContainerStyle=\"{DynamicResource ListBoxItemStyle1}\"", text, StringComparison.Ordinal);
        Assert.Contains("<ControlTemplate TargetType=\"ListBoxItem\">", text, StringComparison.Ordinal);
        Assert.Empty(await Reopened());

        // Nothing to copy: an unset item template.
        Assert.Contains("no ItemTemplate to copy", await Error(Additional("list", "templateCopy", "ItemTemplate")), StringComparison.Ordinal);
        Assert.Contains("no ContentTemplate", await Error(Additional("list", "templateEmpty", "ContentTemplate")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EditACopyKeepsTheKeysOfResourcesInsideTheTemplate()
    {
        // Only the template's own key is replaced; a resource inside it keeps its key (a copy without it would not load).
        file = Path.Combine(dir, "Nested.xaml");
        await File.WriteAllTextAsync(file, """
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  Width="400" Height="300">
                <ListBox x:Name="list" Width="150" Height="100">
                    <ListBox.ItemTemplate>
                        <DataTemplate>
                            <Border>
                                <Border.Resources>
                                    <SolidColorBrush x:Key="Ink" Color="Navy"/>
                                </Border.Resources>
                                <TextBlock Text="{Binding}" Foreground="{StaticResource Ink}"/>
                            </Border>
                        </DataTemplate>
                    </ListBox.ItemTemplate>
                </ListBox>
            </Grid>
            """.ReplaceLineEndings("\n"));
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
        Assert.Equal("DataTemplate1", await Additional("list", "templateCopy", "ItemTemplate"));
        Assert.Equal("DataTemplate2", await Additional("list", "templateCopy", "ItemTemplate"));
        string text = await Text();
        Assert.True(text.Contains("""
                    <DataTemplate x:Key="DataTemplate2">
                        <Border>
                            <Border.Resources>
                                <SolidColorBrush x:Key="Ink" Color="Navy"/>
                            </Border.Resources>
                            <TextBlock Text="{Binding}" Foreground="{StaticResource Ink}"/>
                        </Border>
                    </DataTemplate>
            """.ReplaceLineEndings("\n"), StringComparison.Ordinal), text);
        Assert.Empty(await Reopened());
    }

    [Fact]
    public async Task TheOutlineNamesTheAdditionalTemplatesOfEachElement()
    {
        await OpenLists();
        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];
        string[] Of(string name) => nodes.Single(n => n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == name).TryGetProperty("additionalTemplates", out JsonElement a)
            ? [.. a.EnumerateArray().Select(x => x.GetString()!)]
            : [];
        Assert.Equal(["ItemTemplate", "ItemContainerStyle", "ItemsPanel"], Of("list"));
        Assert.Equal(["ItemTemplate", "ItemContainerStyle", "ItemsPanel", "ContentTemplate"], Of("tabs"));
        Assert.Equal(["HeaderTemplate"], Of("group"));
        Assert.False(nodes.Single(n => n.GetProperty("componentId").GetString() == "e0").TryGetProperty("additionalTemplates", out _));
    }

    private static async Task<string> Error(Task call)
    {
        InvalidOperationException e = await Assert.ThrowsAsync<InvalidOperationException>(() => call);
        return e.Message;
    }
}
