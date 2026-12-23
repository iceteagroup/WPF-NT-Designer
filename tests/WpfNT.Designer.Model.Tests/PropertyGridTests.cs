// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Core.Rendering;

namespace WpfNT.Designer.Model.Tests;

/// <summary>The property grid's data and edits on a live tree.</summary>
public sealed class PropertyGridTests : IDisposable
{
    private const string Form = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300" TextBlock.FontSize="15">
            <Button x:Name="b" Canvas.Left="20" Canvas.Top="30" Width="80" Height="24" Content="OK"/>
            <TextBox x:Name="t" Canvas.Left="150" Canvas.Top="30" Width="100"/>
            <Grid x:Name="g" Canvas.Left="20" Canvas.Top="100" Width="300" Height="150">
                <TextBlock x:Name="cell" Grid.Column="1" Text="Hi"/>
            </Grid>
        </Canvas>
        """;

    private readonly UiThread ui = UiThread.Start("Property grid tests");

    public void Dispose() => ui.Dispose();

    private Task<T> On<T>(Func<T> work) => ui.InvokeAsync(work);

    private static XamlModelItem Item(LiveDocument doc, string name) => (XamlModelItem)doc.Model.FromName(name)!;

    [Fact]
    public Task ListsValuesWithTheirSource() => On(() =>
    {
        var doc = new LiveDocument(Form);
        (PropertyRow[] rows, EventRow[] events) = PropertyGrid.List([Item(doc, "b")], doc.Features, withEvents: true);
        PropertyRow Row(string name) => rows.Single(r => r.Name == name);

        Assert.Equal(("80", "local", "Layout"), (Row("Width").DisplayValue, Row("Width").ValueSource, Row("Width").Category));
        Assert.Equal(("OK", "local", "Common"), (Row("Content").DisplayValue, Row("Content").ValueSource, Row("Content").Category));
        Assert.Equal("b", Row("Name").DisplayValue);
        Assert.Equal("default", Row("Opacity").ValueSource);
        Assert.Equal("1", Row("Opacity").DisplayValue);
        // Attached layout properties come from the parent's placement adapter (a Canvas here).
        Assert.Equal(("20", "local"), (Row("Canvas.Left").DisplayValue, Row("Canvas.Left").ValueSource));
        Assert.DoesNotContain(rows, r => r.Name.StartsWith("Grid.", StringComparison.Ordinal));
        Assert.Equal(["Left", "Center", "Right", "Stretch"], Row("HorizontalAlignment").StandardValues!);
        Assert.Equal(["True", "False"], Row("IsEnabled").StandardValues!);
        // Not editable as text: templates, styles, collections. Templates, Resources and CommandTarget are listed as
        // Visual Studio lists them (W4): the template a style gives, nothing for empty resources; a style is an object
        // value with "New" (Phase 16n), not a text row.
        Assert.Equal(("(ControlTemplate)", "style"), (Row("Template").DisplayValue, Row("Template").ValueSource));
        Assert.Null(Row("Resources").DisplayValue);
        Assert.Null(Row("CommandTarget").DisplayValue);
        Assert.True(Row("ContentTemplate").IsBindable);
        Assert.True(Row("Style").CanCreate);
        Assert.Null(Row("Style").DisplayValue);
        Assert.Contains(events, e => e.Name == "Click" && e.Handler is null);
        Assert.Equal("Common", rows[0].Category);
        return true;
    });

    // The loader turns off implicit styles for a root with an x:Class; its Style row still reads as not set.
    [Fact]
    public Task TheStyleOfARootWithAClass_IsNotShownAsSet() => On(() =>
    {
        var doc = new LiveDocument("""
            <UserControl x:Name="root" x:Class="App.Main" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"/>
            """);
        PropertyRow style = PropertyGrid.List([Item(doc, "root")], doc.Features, withEvents: false).Item1.Single(r => r.Name == "Style");
        Assert.Equal(("default", false), (style.ValueSource, style.IsSet));
        return true;
    });

    // A collection shows its number of items, not "(Collection)", so one with items does not look empty.
    [Fact]
    public Task ACollection_ShowsItsNumberOfItems() => On(() =>
    {
        var doc = new LiveDocument("""
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <ListBox x:Name="empty"/>
                <ListBox x:Name="one"><ListBoxItem Content="A"/></ListBox>
                <ListBox x:Name="three"><ListBoxItem Content="A"/><ListBoxItem Content="B"/><ListBoxItem Content="C"/></ListBox>
            </StackPanel>
            """);
        string Items(string name) => PropertyGrid.List([Item(doc, name)], doc.Features, withEvents: false).Item1.Single(r => r.Name == "Items").DisplayValue!;
        Assert.Equal(("(0 Items)", "(1 Item)", "(3 Items)"), (Items("empty"), Items("one"), Items("three")));
        return true;
    });

    // A template set from a resource shows the expression, and a resource keeps its text when set from the grid (W4).
    [Fact]
    public Task ListsTemplatesAndItemsPanel() => On(() =>
    {
        var doc = new LiveDocument("""
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <StackPanel.Resources>
                    <DataTemplate x:Key="Row"><TextBlock Text="{Binding}"/></DataTemplate>
                </StackPanel.Resources>
                <ListBox x:Name="list" ItemTemplate="{StaticResource Row}"/>
            </StackPanel>
            """);
        (PropertyRow[] rows, _) = PropertyGrid.List([Item(doc, "list")], doc.Features, withEvents: false);
        PropertyRow Row(string name) => rows.Single(r => r.Name == name);
        Assert.Equal(("{StaticResource Row}", "expression"), (Row("ItemTemplate").DisplayValue, Row("ItemTemplate").ValueSource));
        Assert.Contains(rows, r => r.Name == "ItemsPanel");
        PropertyGrid.Set([Item(doc, "list")], doc.Features, "ItemTemplate", null);
        Assert.DoesNotContain("ItemTemplate=", doc.Text, StringComparison.Ordinal);
        return true;
    });

    // Command under Common and Panel.ZIndex under Layout, as in Visual Studio; the read-only RenderSize is not listed.
    [Fact]
    public Task ListsCommandAndZIndexButNotRenderSize() => On(() =>
    {
        var doc = new LiveDocument(Form);
        (PropertyRow[] rows, _) = PropertyGrid.List([Item(doc, "b")], doc.Features, withEvents: false);
        Assert.Equal("Common", rows.Single(r => r.Name == "Command").Category);
        Assert.True(rows.Single(r => r.Name == "Command").IsBindable);
        Assert.Equal("Layout", rows.Single(r => r.Name == "Panel.ZIndex").Category);
        Assert.DoesNotContain(rows, r => r.Name == "RenderSize");

        PropertyGrid.Set([Item(doc, "b")], doc.Features, "Panel.ZIndex", "2");
        PropertyGrid.Set([Item(doc, "b")], doc.Features, "Command", "ApplicationCommands.Copy");
        Assert.Contains("Panel.ZIndex=\"2\"", doc.Text, StringComparison.Ordinal);
        Assert.Contains("Command=\"ApplicationCommands.Copy\"", doc.Text, StringComparison.Ordinal);
        return true;
    });

    [Fact]
    public Task InheritedAndGridValues() => On(() =>
    {
        var doc = new LiveDocument(Form);
        (PropertyRow[] rows, _) = PropertyGrid.List([Item(doc, "cell")], doc.Features, withEvents: false);
        Assert.Equal(("1", "local"), (rows.Single(r => r.Name == "Grid.Column").DisplayValue, rows.Single(r => r.Name == "Grid.Column").ValueSource));
        Assert.Equal(("0", "default"), (rows.Single(r => r.Name == "Grid.Row").DisplayValue, rows.Single(r => r.Name == "Grid.Row").ValueSource));
        Assert.Equal(("15", "inherited"), (rows.Single(r => r.Name == "FontSize").DisplayValue, rows.Single(r => r.Name == "FontSize").ValueSource));
        return true;
    });

    [Fact]
    public Task MultiSelectionSharesNamesAndEqualValues() => On(() =>
    {
        var doc = new LiveDocument(Form);
        (PropertyRow[] rows, _) = PropertyGrid.List([Item(doc, "b"), Item(doc, "t")], doc.Features, withEvents: false);
        Assert.DoesNotContain(rows, r => r.Name == "Content");
        Assert.Null(rows.Single(r => r.Name == "Width").DisplayValue);
        Assert.Equal("30", rows.Single(r => r.Name == "Canvas.Top").DisplayValue);
        return true;
    });

    [Fact]
    public Task SetResetAndValidation() => On(() =>
    {
        var doc = new LiveDocument(Form);
        XamlModelItem b = Item(doc, "b");
        PropertyGrid.Set([b], doc.Features, "Margin", "1,2,3,4");
        PropertyGrid.Set([b], doc.Features, "HorizontalAlignment", "Left");
        PropertyGrid.Set([b], doc.Features, "Width", null);
        PropertyGrid.Set([b], doc.Features, "Canvas.Left", "25");
        Assert.Contains("<Button x:Name=\"b\" Canvas.Left=\"25\" Canvas.Top=\"30\" Height=\"24\" Content=\"OK\" Margin=\"1,2,3,4\" HorizontalAlignment=\"Left\"/>", doc.Text, StringComparison.Ordinal);

        ArgumentException bad = Assert.Throws<ArgumentException>(() => PropertyGrid.Set([b], doc.Features, "Width", "wide"));
        Assert.Contains("'wide' is not a valid Double for Width", bad.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => PropertyGrid.Set([b], doc.Features, "Grid.Row", "1"));
        Assert.Throws<ArgumentException>(() => PropertyGrid.Set([b], doc.Features, "NoSuchProperty", "1"));

        // Markup extensions are written as they are; x:Name stays x:Name.
        PropertyGrid.Set([b], doc.Features, "Background", "{StaticResource Accent}");
        PropertyGrid.Set([b], doc.Features, "Name", "okButton");
        Assert.Contains("x:Name=\"okButton\"", doc.Text, StringComparison.Ordinal);
        Assert.Contains("Background=\"{StaticResource Accent}\"", doc.Text, StringComparison.Ordinal);

        XamlModelItem cell = Item(doc, "cell");
        PropertyGrid.Set([cell], doc.Features, "Grid.Row", "1");
        PropertyGrid.Set([cell], doc.Features, "Grid.Column", null);
        Assert.Contains("<TextBlock x:Name=\"cell\" Text=\"Hi\" Grid.Row=\"1\"/>", doc.Text, StringComparison.Ordinal);
        return true;
    });
}
