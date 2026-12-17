// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// Phase 9d: the design-time data context (set from the project's types, read back), its members, controls bound to
/// a dropped member (paths rebased onto the drop target's context), and which properties can be bound.
/// </summary>
public sealed class DataBindingTests : IAsyncLifetime
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="600" Height="400">
            <TextBox x:Name="box" Canvas.Left="10" Canvas.Top="10" Width="100"/>
        </Canvas>
        """;

    private readonly string projectDir = Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", Guid.NewGuid().ToString("N"));
    private TestServer server = null!;
    private Editing.Peer designer = null!;
    private int documentId;

    public async Task InitializeAsync()
    {
        string source = Path.Combine(Golden.RepoRoot, "samples", "CustomControls");
        Directory.CreateDirectory(projectDir);
        foreach (string file in Directory.GetFiles(source, "*.cs").Concat(Directory.GetFiles(source, "*.csproj")).Concat(Directory.GetFiles(source, "*.xaml")).Concat(Directory.GetFiles(source, "*.png")))
        {
            File.Copy(file, Path.Combine(projectDir, Path.GetFileName(file)));
        }

        string project = Path.Combine(projectDir, "CustomControls.csproj");
        await BuildAsync(project);
        string view = Path.Combine(projectDir, "Orders.xaml");
        await File.WriteAllTextAsync(view, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync(project);
        designer = await Editing.Peer.ConnectAsync(server);
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();
    }

    public async Task DisposeAsync()
    {
        designer.Dispose();
        await server.DisposeAsync();
        try
        {
            Directory.Delete(projectDir, recursive: true);
        }
        catch (IOException)
        {
            // A build server may still hold a file; the directory is under artifacts/.
        }
    }

    [Fact]
    public async Task TheProjectsDataTypesAreListedWithoutItsControls()
    {
        JsonElement[] types = [.. (await designer.Request("binding/types", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("types").EnumerateArray()];
        string[] ids = [.. types.Select(t => t.GetProperty("id").GetString()!)];
        Assert.Contains("CustomControls:CustomControls.OrderViewModel", ids);
        Assert.Contains("CustomControls:CustomControls.Customer", ids);
        Assert.DoesNotContain("CustomControls:CustomControls.Badge", ids);
        JsonElement vm = types.Single(t => t.GetProperty("name").GetString() == "OrderViewModel");
        Assert.Equal("An order with its customer and lines.", vm.GetProperty("description").GetString());
    }

    [Fact]
    public async Task SettingTheContextDeclaresWhatItNeedsInOneUndoStep()
    {
        string before = await Text();
        await designer.Request("binding/setContext", $$$"""{"documentId":{{{documentId}}},"typeId":"CustomControls:CustomControls.OrderViewModel"}""");
        string after = await Text();
        Assert.StartsWith(
            "<Canvas xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n        xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n"
            + "        xmlns:d=\"http://schemas.microsoft.com/expression/blend/2008\"\n        xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"\n"
            + "        xmlns:local=\"clr-namespace:CustomControls\"\n        mc:Ignorable=\"d\"\n        Width=\"600\" Height=\"400\"",
            after,
            StringComparison.Ordinal);
        Assert.Contains("xmlns:d=\"http://schemas.microsoft.com/expression/blend/2008\"", after, StringComparison.Ordinal);
        Assert.Contains("xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"", after, StringComparison.Ordinal);
        Assert.Contains("mc:Ignorable=\"d\"", after, StringComparison.Ordinal);
        Assert.DoesNotContain(";assembly=CustomControls", after, StringComparison.Ordinal);
        Assert.Contains("d:DataContext=\"{d:DesignInstance Type=local:OrderViewModel, IsDesignTimeCreatable=True}\"", after, StringComparison.Ordinal);
        Assert.Contains("    <TextBox x:Name=\"box\" Canvas.Left=\"10\" Canvas.Top=\"10\" Width=\"100\"/>\n</Canvas>", after, StringComparison.Ordinal);

        // Replacing it changes only the value; removing it keeps the namespaces; one undo goes back each step.
        await designer.Request("binding/setContext", $$$"""{"documentId":{{{documentId}}},"typeId":"CustomControls:CustomControls.Customer"}""");
        Assert.Contains("d:DataContext=\"{d:DesignInstance Type=local:Customer, IsDesignTimeCreatable=True}\"", await Text(), StringComparison.Ordinal);
        await designer.Request("binding/setContext", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.DoesNotContain("d:DataContext", await Text(), StringComparison.Ordinal);
        for (int i = 0; i < 3; i++)
        {
            await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        }

        Assert.Equal(before, await Text());
    }

    [Fact]
    public async Task TheMembersOfTheContextAndOfAPathAreListed()
    {
        JsonElement none = await designer.Request("binding/members", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal("none", none.GetProperty("contextSource").GetString());
        Assert.Empty(none.GetProperty("members").EnumerateArray());

        await designer.Request("binding/setContext", $$$"""{"documentId":{{{documentId}}},"typeId":"CustomControls:CustomControls.OrderViewModel"}""");
        JsonElement root = await designer.Request("binding/members", $$$"""{"documentId":{{{documentId}}},"componentId":"e1"}""");
        Assert.Equal("CustomControls.OrderViewModel", root.GetProperty("contextTypeName").GetString());
        Assert.Equal("designInstance", root.GetProperty("contextSource").GetString());
        Assert.Equal("e0", root.GetProperty("declaredOnId").GetString());
        string[] members = [.. root.GetProperty("members").EnumerateArray().Select(m => $"{m.GetProperty("name").GetString()}:{m.GetProperty("typeName").GetString()}:{m.GetProperty("kind").GetString()}:{(m.TryGetProperty("itemTypeName", out JsonElement item) ? item.GetString() : "-")}:{m.GetProperty("isReadOnly").GetBoolean()}")];
        Assert.Equal(
            [
                "Number:string:scalar:-:False", "IsExpress:bool:scalar:-:False", "Customer:Customer:object:-:False",
                "Lines:ObservableCollection<OrderLine>:collection:OrderLine:True", "Tags:List<string>:collection:string:True", "Total:decimal:scalar:-:True",
            ],
            members);

        JsonElement customer = await designer.Request("binding/members", $$$"""{"documentId":{{{documentId}}},"path":"Customer"}""");
        Assert.Equal("Customer", customer.GetProperty("pathTypeName").GetString());
        Assert.Equal(["FullName", "Email", "IsVip"], customer.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("name").GetString()));

        // An element's own members (ElementName and Self bindings), by name.
        JsonElement element = await designer.Request("binding/members", $$$"""{"documentId":{{{documentId}}},"sourceComponentId":"e1"}""");
        Assert.Equal("element", element.GetProperty("contextSource").GetString());
        Assert.Contains(element.GetProperty("members").EnumerateArray(), m => m.GetProperty("name").GetString() == "Text");
    }

    [Fact]
    public async Task DroppedMembersBecomeBoundControls()
    {
        await designer.Request("binding/setContext", $$$"""{"documentId":{{{documentId}}},"typeId":"CustomControls:CustomControls.OrderViewModel"}""");
        async Task<string> Drop(string path, string parent, int x, int y) =>
            (await designer.Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"data:e0:{{{path}}}","parentId":"{{{parent}}}","bounds":{"x":{{{x}}},"y":{{{y}}},"width":0,"height":0}}""")).GetProperty("componentId").GetString()!;

        await Drop("Number", "e0", 20, 60);
        await Drop("IsExpress", "e0", 20, 90);
        await Drop("Total", "e0", 20, 120);
        await Drop("Tags", "e0", 160, 60);
        await Drop("Lines", "e0", 20, 200);
        string details = await Drop("Customer", "e0", 340, 60);
        string text = await Text();
        Assert.Contains("<TextBox Text=\"{Binding Number}\" Canvas.Left=\"20\" Canvas.Top=\"60\" Width=\"120\" Height=\"24\"/>", text, StringComparison.Ordinal);
        Assert.Contains("<CheckBox Content=\"Is Express\" IsChecked=\"{Binding IsExpress}\"", text, StringComparison.Ordinal);
        Assert.Contains("<TextBlock Text=\"{Binding Total}\"", text, StringComparison.Ordinal);
        Assert.Contains("<ListBox ItemsSource=\"{Binding Tags}\"", text, StringComparison.Ordinal);
        Assert.Contains(
            """
                <DataGrid ItemsSource="{Binding Lines}" AutoGenerateColumns="False" Canvas.Left="20" Canvas.Top="200" Width="300" Height="160">
                    <DataGrid.Columns>
                        <DataGridTextColumn Header="Product" Binding="{Binding Product}"/>
                        <DataGridTextColumn Header="Quantity" Binding="{Binding Quantity}"/>
                        <DataGridTextColumn Header="Price" Binding="{Binding Price}"/>
                        <DataGridCheckBoxColumn Header="Is Free" Binding="{Binding IsFree, Mode=OneWay}" IsReadOnly="True"/>
                    </DataGrid.Columns>
                </DataGrid>
            """.ReplaceLineEndings("\n"),
            text,
            StringComparison.Ordinal);
        Assert.Contains("<Grid DataContext=\"{Binding Customer}\"", text, StringComparison.Ordinal);
        Assert.Contains("<Label Grid.Row=\"0\" Grid.Column=\"0\" Content=\"Full Name:\"/>", text, StringComparison.Ordinal);
        Assert.Contains("<TextBox Grid.Row=\"1\" Grid.Column=\"1\" Margin=\"3\" Text=\"{Binding Email}\"/>", text, StringComparison.Ordinal);
        Assert.Contains("<CheckBox Grid.Row=\"2\" Grid.Column=\"1\" Margin=\"3\" VerticalAlignment=\"Center\" IsChecked=\"{Binding IsVip}\"/>", text, StringComparison.Ordinal);

        // Into the customer grid, whose DataContext binds to Customer: the path is rebased.
        await Drop("Customer.Email", details, 0, 0);
        Assert.Matches("<Grid DataContext=\"\\{Binding Customer\\}\"[\\s\\S]*<TextBox Text=\"\\{Binding Email\\}\"[^>]*/>\\s*</Grid>", await Text());

        // One undo step per drop.
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.DoesNotMatch("<TextBox Text=\"\\{Binding Email\\}\"", await Text());
    }

    [Fact]
    public async Task ABindingThatCannotWorkAgainstTheDesignDataDoesNotStopTheDesigner()
    {
        await designer.Request("binding/setContext", $$$"""{"documentId":{{{documentId}}},"typeId":"CustomControls:CustomControls.OrderViewModel"}""");

        // A text box binds two-way by default; Total is read-only, so WPF refuses the binding when it attaches.
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Text","text":"{Binding Total}"}""");
        Assert.Contains("Text=\"{Binding Total}\"", await Text(), StringComparison.Ordinal);
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Width","text":"150"}""");
        Assert.Contains("Width=\"150\"", await Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SampleFilesCollectionViewsAndItemTemplatesAreContexts()
    {
        const string Sample = "<local:OrderViewModel xmlns:local=\"clr-namespace:CustomControls;assembly=CustomControls\" Number=\"SO-2002\"/>\n";
        await File.WriteAllTextAsync(Path.Combine(projectDir, "SampleOrder.xaml"), Sample);
        const string Xaml = """
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                    xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                    xmlns:local="clr-namespace:CustomControls;assembly=CustomControls"
                    mc:Ignorable="d" Width="600" Height="400">
                <Canvas.Resources>
                    <CollectionViewSource x:Key="lines" d:DesignSource="{d:DesignInstance local:OrderLine, CreateList=True, IsDesignTimeCreatable=True}"/>
                    <local:UpperCaseConverter x:Key="upper"/>
                </Canvas.Resources>
                <StackPanel x:Name="lineView" DataContext="{StaticResource lines}"/>
                <StackPanel x:Name="sample" d:DataContext="{d:DesignData Source=SampleOrder.xaml}"/>
                <ListBox x:Name="list" d:DataContext="{d:DesignInstance local:OrderViewModel}" ItemsSource="{Binding Lines}">
                    <ListBox.ItemTemplate>
                        <DataTemplate>
                            <TextBlock x:Name="cell" Text="{Binding Product}"/>
                        </DataTemplate>
                    </ListBox.ItemTemplate>
                </ListBox>
                <ContentControl>
                    <ContentControl.ContentTemplate>
                        <DataTemplate DataType="{x:Type local:Customer}">
                            <TextBlock x:Name="typed"/>
                        </DataTemplate>
                    </ContentControl.ContentTemplate>
                </ContentControl>
            </Canvas>
            """;
        string view = Path.Combine(projectDir, "Contexts.xaml");
        await File.WriteAllTextAsync(view, Xaml.ReplaceLineEndings("\n"));
        int doc = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();
        var parsed = WpfNT.Designer.Serialization.Xaml.XamlDocument.Parse(Xaml.ReplaceLineEndings("\n"));
        string Id(string name) => "e" + parsed.Elements.First(e => e.Attribute("x:Name")?.Value == name).Index;
        async Task<(string? Type, string Source)> Context(string name)
        {
            JsonElement r = await designer.Request("binding/members", $$$"""{"documentId":{{{doc}}},"componentId":"{{{Id(name)}}}"}""");
            return (r.TryGetProperty("contextTypeName", out JsonElement t) ? t.GetString() : null, r.GetProperty("contextSource").GetString()!);
        }

        Assert.Equal(("CustomControls.OrderLine", "collectionView"), await Context("lineView"));
        Assert.Equal(("CustomControls.OrderViewModel", "designData"), await Context("sample"));
        Assert.Equal(("CustomControls.OrderLine", "template"), await Context("cell"));
        Assert.Equal(("CustomControls.Customer", "template"), await Context("typed"));

        // The resources in scope, for the binding editor's converter list: the document's, then (Phase 16g) the
        // application's, App.xaml's Accent brush, with its file.
        JsonElement[] resources = [.. (await designer.Request("binding/resources", $$$"""{"documentId":{{{doc}}},"componentId":"{{{Id("sample")}}}"}""")).GetProperty("resources").EnumerateArray()];
        Assert.Equal(["lines:CollectionViewSource:False:", "upper:UpperCaseConverter:True:", "Accent:SolidColorBrush:False:App.xaml"], resources.Select(r => $"{r.GetProperty("key").GetString()}:{r.GetProperty("typeName").GetString()}:{r.GetProperty("isConverter").GetBoolean()}:{(r.TryGetProperty("source", out JsonElement s) ? s.GetString() : string.Empty)}"));
    }

    // Phase 16q: the binding editor's Ancestor and StaticResource sources, and drops outside the top context.
    private const string Sources = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
              xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
              xmlns:local="clr-namespace:CustomControls;assembly=CustomControls"
              mc:Ignorable="d" Width="600" Height="400" d:DataContext="{d:DesignInstance local:OrderViewModel}">
            <Grid.Resources>
                <local:Customer x:Key="vip" FullName="Ada"/>
            </Grid.Resources>
            <StackPanel x:Name="outer" Orientation="Horizontal">
                <Border x:Name="frame" Padding="2">
                    <StackPanel x:Name="inner">
                        <TextBlock x:Name="label" Text="x"/>
                    </StackPanel>
                </Border>
                <ListBox x:Name="list" ItemsSource="{Binding Lines}" Width="200" Height="120">
                    <ListBox.ItemTemplate>
                        <DataTemplate>
                            <StackPanel x:Name="row" Orientation="Horizontal"/>
                        </DataTemplate>
                    </ListBox.ItemTemplate>
                </ListBox>
                <StackPanel x:Name="customer" DataContext="{StaticResource vip}"/>
            </StackPanel>
        </Grid>
        """;

    private async Task<(int Document, Func<string, string> Id)> OpenSources()
    {
        string view = Path.Combine(projectDir, "Sources.xaml");
        await File.WriteAllTextAsync(view, Sources.ReplaceLineEndings("\n"));
        int doc = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();
        var parsed = WpfNT.Designer.Serialization.Xaml.XamlDocument.Parse(Sources.ReplaceLineEndings("\n"));
        return (doc, name => "e" + parsed.Elements.First(e => e.Attribute("x:Name")?.Value == name).Index);
    }

    private static string[] Names(JsonElement members) => [.. members.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("name").GetString()!)];

    [Fact]
    public async Task TheMembersOfAnAncestorTypeAndOfAResourceObjectAreListed()
    {
        (int doc, Func<string, string> id) = await OpenSources();

        // The nearest StackPanel above the text block in the live tree, then the second one.
        JsonElement ancestor = await designer.Request("binding/members", $$$"""{"documentId":{{{doc}}},"componentId":"{{{id("label")}}}","ancestorType":"StackPanel"}""");
        Assert.Equal("System.Windows.Controls.StackPanel", ancestor.GetProperty("contextTypeName").GetString());
        Assert.Equal("ancestor", ancestor.GetProperty("contextSource").GetString());
        Assert.Contains("Orientation", Names(ancestor));
        JsonElement border = await designer.Request("binding/members", $$$"""{"documentId":{{{doc}}},"componentId":"{{{id("label")}}}","ancestorType":"Border","path":"Padding"}""");
        Assert.Equal("System.Windows.Controls.Border", border.GetProperty("contextTypeName").GetString());
        Assert.Equal("Thickness", border.GetProperty("pathTypeName").GetString());
        Assert.Contains("Left", Names(border));
        JsonElement grid = await designer.Request("binding/members", $$$"""{"documentId":{{{doc}}},"componentId":"{{{id("label")}}}","ancestorType":"FrameworkElement","ancestorLevel":4}""");
        Assert.Equal("System.Windows.Controls.Grid", grid.GetProperty("contextTypeName").GetString());
        await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("binding/members", $$$"""{"documentId":{{{doc}}},"componentId":"{{{id("label")}}}","ancestorType":"Window"}"""));

        // A resource's object, as the element finds it on the surface.
        JsonElement resource = await designer.Request("binding/members", $$$"""{"documentId":{{{doc}}},"componentId":"{{{id("label")}}}","resourceKey":"vip"}""");
        Assert.Equal("CustomControls.Customer", resource.GetProperty("contextTypeName").GetString());
        Assert.Equal("resource", resource.GetProperty("contextSource").GetString());
        Assert.Equal(["FullName", "Email", "IsVip"], Names(resource));
        await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("binding/members", $$$"""{"documentId":{{{doc}}},"componentId":"{{{id("label")}}}","resourceKey":"missing"}"""));

        // The dialog's default, Window, in a Window document: the window (the surface may draw its root as a stand-in).
        string window = Path.Combine(projectDir, "Main.xaml");
        await File.WriteAllTextAsync(window, """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Title="Main" Width="300" Height="200">
                <Grid>
                    <TextBox x:Name="field" Width="100"/>
                </Grid>
            </Window>
            """.ReplaceLineEndings("\n"));
        int windowDocument = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(window)}}}}""")).GetProperty("documentId").GetInt32();
        JsonElement owner = await designer.Request("binding/members", $$$"""{"documentId":{{{windowDocument}}},"componentId":"e2","ancestorType":"Window"}""");
        Assert.Equal("System.Windows.Window", owner.GetProperty("contextTypeName").GetString());
        Assert.Contains("Title", Names(owner));
    }

    [Fact]
    public async Task ADropIntoAnItemTemplateWritesTheItemRelativePath()
    {
        (int doc, Func<string, string> id) = await OpenSources();
        async Task<string> Text() =>
            (await designer.Request("document/text", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("text").GetString()!.ReplaceLineEndings("\n");

        // The item template shown on a sample item (the design instance is not created, so the list has no items).
        await designer.Request("view/templateScope", $$$"""{"documentId":{{{doc}}},"componentId":"{{{id("list")}}}","templateProperty":"ItemTemplate"}""");
        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("nodes").EnumerateArray()];
        Assert.Contains(nodes, n => n.GetProperty("componentId").GetString() == id("row") && n.TryGetProperty("templateOf", out _));

        // Lines/Product, listed for the root (the order), dropped into the template: the item's Product.
        await designer.Request("component/add", $$$"""{"documentId":{{{doc}}},"toolboxItemId":"data:e0:Lines/Product","parentId":"{{{id("row")}}}","bounds":{"x":0,"y":0,"width":0,"height":0}}""");
        Assert.Matches("<StackPanel x:Name=\"row\" Orientation=\"Horizontal\">\\s*<TextBox Text=\"\\{Binding Product\\}\"", await Text());

        // A member of the order itself is not reachable from the item: refused, nothing written.
        string before = await Text();
        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("component/add", $$$"""{"documentId":{{{doc}}},"toolboxItemId":"data:e0:Number","parentId":"{{{id("row")}}}","bounds":{"x":0,"y":0,"width":0,"height":0}}"""));
        // The refusal says why: the item's context does not start from the order's, and the order is no resource to name.
        string why = Editing.Peer.MessageOf(refused);
        Assert.Contains("'Number' of OrderViewModel cannot be bound here", why, StringComparison.Ordinal);
        Assert.Contains("data context (OrderLine) does not start from that context", why, StringComparison.Ordinal);
        Assert.Contains("not a resource the binding could name as its Source", why, StringComparison.Ordinal);
        Assert.Equal(before, await Text());
    }

    [Fact]
    public async Task ADropOutsideTheContextOfAResourceBindsWithTheResourceAsSource()
    {
        (int doc, Func<string, string> id) = await OpenSources();

        // Listed for the panel whose context is the vip resource, dropped into the list's item template (an order line):
        // FullName is not a member there, so the binding names the resource, as Visual Studio's Data Sources panel does.
        await designer.Request("view/templateScope", $$$"""{"documentId":{{{doc}}},"componentId":"{{{id("list")}}}","templateProperty":"ItemTemplate"}""");
        await designer.Request("component/add", $$$"""{"documentId":{{{doc}}},"toolboxItemId":"data:{{{id("customer")}}}:FullName","parentId":"{{{id("row")}}}","bounds":{"x":0,"y":0,"width":0,"height":0}}""");
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("text").GetString()!;
        Assert.Contains("<TextBox Text=\"{Binding FullName, Source={StaticResource vip}}\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyWritableDependencyPropertiesCanBeBound()
    {
        JsonElement[] rows = [.. (await designer.Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""")).GetProperty("properties").EnumerateArray()];
        bool Bindable(string name) => rows.Single(r => r.GetProperty("name").GetString() == name).TryGetProperty("isBindable", out JsonElement b) && b.GetBoolean();
        Assert.True(Bindable("Text"));
        Assert.True(Bindable("Width"));
        Assert.False(Bindable("Name"));
    }

    private async Task<string> Text() =>
        (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!.ReplaceLineEndings("\n");

    private static async Task BuildAsync(string project)
    {
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in new[] { "build", project, "-c", "Debug", "-nologo", "-v:q" })
        {
            info.ArgumentList.Add(arg);
        }

        using var process = Process.Start(info)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"dotnet build failed:\n{await output}\n{await errors}");
    }
}
