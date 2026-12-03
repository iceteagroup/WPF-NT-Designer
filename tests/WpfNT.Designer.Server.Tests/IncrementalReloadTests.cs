// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Serialization.Xaml;
using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// edits that only change attribute values update the live tree in place; the result is what a reload gives,
/// and anything more is left to a reload without changing anything.
/// </summary>
public sealed class IncrementalReloadTests : IDisposable
{
    private const string Before = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="300" Height="200">
            <Canvas.Resources>
                <SolidColorBrush x:Key="Accent" Color="Red"/>
            </Canvas.Resources>
            <Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Height="24" Content="OK" Background="White"/>
            <Border x:Name="box" Canvas.Left="20" Canvas.Top="60" Width="100" Height="40" Margin="2"/>
        </Canvas>
        """;

    private readonly UiThread ui = UiThread.Start("Incremental reload test UI");

    public void Dispose() => ui.Dispose();

    // Loads Before, applies After in place, and returns what the live objects and a fresh load of After show.
    // Without reload, the fresh load is skipped (After may be XAML that does not load).
    private Task<(bool Applied, string InPlace, string? Reloaded)> Apply(string after, bool reload = true) => ui.InvokeAsync(() =>
    {
        (XamlDocument? document, LoadResult load) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(Before));
        bool applied = IncrementalReload.TryApply(document!, XamlDocument.Parse(after), load);
        string inPlace = Describe(load.Root);
        string? reloaded = reload ? Describe(XamlLoader.LoadFile(Encoding.UTF8.GetBytes(after)).Result.Root) : null;
        return (applied, inPlace, reloaded);
    });

    private static string Describe(FrameworkElement root)
    {
        var canvas = (Canvas)root;
        var ok = (Button)canvas.Children[0];
        var box = (Border)canvas.Children[1];
        return string.Join("; ",
            $"ok {Canvas.GetLeft(ok)},{Canvas.GetTop(ok)} {ok.Width}x{ok.Height} {ok.Content} {(ok.Background as SolidColorBrush)?.Color} {ok.ReadLocalValue(FrameworkElement.HorizontalAlignmentProperty)}",
            $"box {Canvas.GetLeft(box)},{Canvas.GetTop(box)} {box.Width}x{box.Height} {box.Margin}");
    }

    [Fact]
    public async Task AMoveAndAResizeAreAppliedInPlaceAsAReloadWould()
    {
        string after = Before
            .Replace("""Canvas.Left="20" Canvas.Top="20" Width="80" """, """Canvas.Left="35" Canvas.Top="22" Width="96" """, StringComparison.Ordinal)
            .Replace("""Margin="2"/>""", """Margin="4,0,0,0"/>""", StringComparison.Ordinal);
        (bool applied, string inPlace, string? reloaded) = await Apply(after);
        Assert.True(applied);
        Assert.Equal(reloaded, inPlace);
        Assert.Contains("ok 35,22 96x24", inPlace, StringComparison.Ordinal);
    }

    // A value the load could not convert shows its element as a placeholder, with a problem: the edit that fixes the
    // value only changes an attribute, but setting it on the placeholder would keep both, so a load with problems is left
    // to a reload, which shows the element and drops the problem.
    [Fact]
    public async Task ALoadWithProblemsIsLeftToAReload()
    {
        string broken = Before.Replace("""Width="100" Height="40" """, """Width="1x0" Height="40" """, StringComparison.Ordinal);
        (bool applied, int problems, int problemsAfterReload) = await ui.InvokeAsync(() =>
        {
            (XamlDocument? document, LoadResult load) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(broken));
            bool applied = IncrementalReload.TryApply(document!, XamlDocument.Parse(Before), load);
            return (applied, load.Diagnostics.Count, XamlLoader.LoadFile(Encoding.UTF8.GetBytes(Before)).Result.Diagnostics.Count);
        });
        Assert.True(problems > 0);
        Assert.False(applied);
        Assert.Equal(0, problemsAfterReload);
    }

    // Phase 16p: a d: value overrides the real one on the surface, and a Window's values are drawn by the designer's
    // frame. Changing the real value then needs the loader: nothing is applied in place.
    [Fact]
    public async Task ARealValueUnderADesignTimeOverrideAndWindowValuesNeedAReload()
    {
        const string designed = """
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                    xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="d" Width="300" Height="200">
                <Button Content="OK" d:Content="Sample" Width="80"/>
            </Canvas>
            """;
        const string window = """<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Title="One" Width="300" Height="200"/>""";
        (bool content, bool width, string shown, bool title) = await ui.InvokeAsync(() =>
        {
            (XamlDocument? document, LoadResult load) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(designed));
            bool content = IncrementalReload.TryApply(document!, XamlDocument.Parse(designed.Replace("Content=\"OK\"", "Content=\"Go\"", StringComparison.Ordinal)), load);
            bool width = IncrementalReload.TryApply(document!, XamlDocument.Parse(designed.Replace("Width=\"80\"", "Width=\"90\"", StringComparison.Ordinal)), load);
            string shown = (string)((Button)((Canvas)load.Root).Children[0]).Content;
            (XamlDocument? windowDocument, LoadResult windowLoad) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(window));
            bool title = IncrementalReload.TryApply(windowDocument!, XamlDocument.Parse(window.Replace("One", "Two", StringComparison.Ordinal)), windowLoad);
            return (content, width, shown, title);
        });
        Assert.False(content);
        Assert.True(width); // a property without a d: value is still applied in place
        Assert.Equal("Sample", shown);
        Assert.False(title);
    }

    [Fact]
    public async Task AddedChangedAndRemovedAttributesAreApplied()
    {
        string after = Before
            .Replace("""Content="OK" Background="White"/>""", """Content="Cancel" HorizontalAlignment="Right"/>""", StringComparison.Ordinal)
            .Replace("""Width="100" Height="40" """, """Width="Auto" Height="40" """, StringComparison.Ordinal);
        (bool applied, string inPlace, string? reloaded) = await Apply(after);
        Assert.True(applied);
        Assert.Equal(reloaded, inPlace);
        Assert.Contains("Cancel", inPlace, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""<Border x:Name="box" """, """<Border x:Name="frame" """)] // a name
    [InlineData("""Background="White"/>""", """Background="{StaticResource Accent}"/>""")] // a markup extension
    [InlineData("""<SolidColorBrush x:Key="Accent" Color="Red"/>""", """<SolidColorBrush x:Key="Accent" Color="Blue"/>""")] // a resource
    [InlineData("""Margin="2"/>""", """Margin="2"><TextBlock x:Name="t"/></Border>""")] // a named element added (Phase 16h: others are applied in place)
    [InlineData("""Width="80" """, """Width="eighty" """)] // a value XAML would refuse
    [InlineData("""Height="200">""", """Height="200" Opacity="0.5" xmlns:d="http://schemas.microsoft.com/expression/blend/2008" d:Foo="1">""")] // a prefixed attribute
    public async Task AnythingMoreIsLeftToAReload(string from, string to)
    {
        string after = Before.Replace(from, to, StringComparison.Ordinal);
        Assert.NotEqual(Before, after);
        (bool applied, string inPlace, _) = await Apply(after, reload: false);
        Assert.False(applied);
        Assert.Equal("ok 20,20 80x24 OK #FFFFFFFF {DependencyProperty.UnsetValue}; box 20,60 100x40 2,2,2,2", inPlace);
    }

    [Fact]
    public async Task AnImagePathIsLeftToTheLoaderWhichKnowsTheDocumentsFolder()
    {
        const string image = """
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="100" Height="100">
                <Image Width="10" Height="10"/>
            </Canvas>
            """;
        bool applied = await ui.InvokeAsync(() =>
        {
            (XamlDocument? document, LoadResult load) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(image));
            string after = image.Replace("<Image Width=\"10\"", "<Image Source=\"Images/save.png\" Width=\"10\"", StringComparison.Ordinal);
            return IncrementalReload.TryApply(document!, XamlDocument.Parse(after), load);
        });
        Assert.False(applied);
    }

    [Fact]
    public void TheSkeletonIgnoresOnlyAttributes()
    {
        string moved = Before.Replace("""Canvas.Left="20" Canvas.Top="20" """, """Canvas.Top="20" Canvas.Left="21" Tag="t" """, StringComparison.Ordinal);
        Assert.Equal(IncrementalReload.Skeleton(XamlDocument.Parse(Before)), IncrementalReload.Skeleton(XamlDocument.Parse(moved)));
        string retexted = Before.Replace("</Canvas>", "<!-- note --></Canvas>", StringComparison.Ordinal);
        Assert.NotEqual(IncrementalReload.Skeleton(XamlDocument.Parse(Before)), IncrementalReload.Skeleton(XamlDocument.Parse(retexted)));
    }

    // ---------------------------------------------------------------- structural edits in place (Phase 16h)

    private const string Red = """<Border Background="Red" Width="50" Height="40" HorizontalAlignment="Left" VerticalAlignment="Top"/>""";
    private const string Blue = """<Border Background="Blue" Width="40" Height="50" HorizontalAlignment="Left" VerticalAlignment="Top" Margin="20,10,0,0"/>""";
    private const string Green = """<Border Background="Green" Width="30" Height="30" HorizontalAlignment="Left" VerticalAlignment="Top" Margin="5,5,0,0"/>""";
    private const string Square = """<Rectangle Fill="Orange" Width="30" Height="45" HorizontalAlignment="Left" VerticalAlignment="Top" Margin="10,20,0,0"/>""";
    private const string Round = """<Ellipse Fill="Purple" Width="35" Height="35" HorizontalAlignment="Left" VerticalAlignment="Top" Margin="30,5,0,0"/>""";
    private const string Placed = """<Border Background="Blue" Canvas.Left="20" Canvas.Top="10" Width="40" Height="50"/>""";

    // A document of a container of children (each on its own line, as the designer writes them), next to a StackPanel.
    private static string Doc(string container, string[] children, string[]? aside = null)
    {
        string open = container switch
        {
            "Grid" => "<Grid Width=\"150\" Height=\"80\">",
            "StackPanel" => "<StackPanel Width=\"150\" HorizontalAlignment=\"Left\">",
            "Canvas" => "<Canvas Width=\"150\" Height=\"80\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\">",
            "ContentControl" => "<ContentControl Width=\"150\" Height=\"80\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\">",
            _ => "<ItemsControl Width=\"150\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\">",
        };
        string name = open[1..open.IndexOf(' ', StringComparison.Ordinal)];
        string Lines(string[] items) => string.Concat(items.Select(c => "\n        " + c));
        string side = aside is null ? "<StackPanel Width=\"60\" Height=\"60\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Bottom\"/>"
            : "<StackPanel Width=\"60\" Height=\"60\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Bottom\">" + Lines(aside) + "\n    </StackPanel>";
        return "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n      xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" Width=\"240\" Height=\"160\" Background=\"White\">\n    "
            + open + Lines(children) + "\n    </" + name + ">\n    " + side + "\n</Grid>";
    }

    // The document with WPF's namespace declared as wpf: and every element written with that prefix (Phase 16r).
    private static string Prefixed(string document) =>
        System.Text.RegularExpressions.Regex.Replace(document.Replace("xmlns=\"", "xmlns:wpf=\"", StringComparison.Ordinal), "<(/?)([A-Z])", "<$1wpf:$2");

    public static TheoryData<string, string, string> InPlaceCases()
    {
        var data = new TheoryData<string, string, string>();
        foreach (string container in new[] { "Grid", "StackPanel", "ItemsControl" })
        {
            data.Add($"add to {container}", Doc(container, [Red, Blue]), Doc(container, [Red, Blue, Green]));
            data.Add($"remove from {container}", Doc(container, [Red, Blue]), Doc(container, [Blue]));
            data.Add($"move in {container}", Doc(container, [Red, Blue]), Doc(container, [Blue, Red]));
        }

        foreach (string container in new[] { "Grid", "StackPanel", "Canvas", "ItemsControl" })
        {
            // Siblings of different types: a reorder is a real move (siblings of one type differ only in attributes).
            data.Add($"move the first to the end in {container}", Doc(container, [Red, Square, Round]), Doc(container, [Square, Round, Red]));
            data.Add($"move the last to the start in {container}", Doc(container, [Red, Square, Round]), Doc(container, [Round, Red, Square]));
        }

        data.Add("add to Canvas", Doc("Canvas", [Red, Placed]), Doc("Canvas", [Red, Placed, Green]));
        data.Add("remove from Canvas", Doc("Canvas", [Red, Placed]), Doc("Canvas", [Placed]));
        data.Add("move in Canvas", Doc("Canvas", [Red, Placed]), Doc("Canvas", [Placed, Red]));
        data.Add("add to ContentControl", Doc("ContentControl", []), Doc("ContentControl", [Red]));
        data.Add("remove from ContentControl", Doc("ContentControl", [Red]), Doc("ContentControl", []));
        data.Add("move out of ContentControl", Doc("ContentControl", [Red]), Doc("ContentControl", [], [Red]));
        data.Add("move into ContentControl", Doc("ContentControl", [], [Red]), Doc("ContentControl", [Red]));
        data.Add("move from Grid into a StackPanel", Doc("Grid", [Red, Blue]), Doc("Grid", [Blue], [Red]));
        data.Add("into a Button whose content is whitespace", Doc("Grid", ["<Button Width=\"60\" Height=\"40\">  </Button>"]), Doc("Grid", ["<Button Width=\"60\" Height=\"40\">  <Rectangle Fill=\"Red\" Width=\"20\" Height=\"20\"/> </Button>"]));
        // Phase 16r: a document that maps WPF's namespace to a prefix (the elements written with it).
        data.Add("add with WPF's namespace prefixed", Prefixed(Doc("Grid", [Red, Blue])), Prefixed(Doc("Grid", [Red, Blue, Green])));
        data.Add("remove with WPF's namespace prefixed", Prefixed(Doc("StackPanel", [Red, Blue])), Prefixed(Doc("StackPanel", [Blue])));
        data.Add("move with WPF's namespace prefixed", Prefixed(Doc("Grid", [Red, Blue])), Prefixed(Doc("Grid", [Blue], [Red])));
        data.Add("drop an element with children", Doc("Grid", [Red]), Doc("Grid", [Red, "<StackPanel Margin=\"60,0,0,0\">\n            " + Green + "\n            <TextBlock Text=\"Hi\"/>\n        </StackPanel>"]));
        return data;
    }

    // Loads a text, renders it, applies another in place, and renders again; and the other loaded and rendered anew.
    private Task<(bool Applied, byte[] InPlace, byte[] Reloaded, byte[] Before, string[] Unmapped)> Structural(string before, string after) => ui.InvokeAsync(() =>
    {
        var viewport = new RenderViewport { Zoom = 1, Dpr = 1, ScrollX = 0, ScrollY = 0, Width = 240, Height = 160 };
        (XamlDocument? document, LoadResult load) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(before));
        Assert.Empty(load.Diagnostics);
        var renderer = new SurfaceRenderer(load.Root);
        byte[] shown = [.. renderer.Render(viewport).Pixels];
        XamlDocument next = XamlDocument.Parse(after);
        bool applied = IncrementalReload.TryApply(document!, next, load, null, out LoadResult updated);
        byte[] inPlace = [.. renderer.Render(viewport).Pixels];
        (_, LoadResult fresh) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(after));
        Assert.Empty(fresh.Diagnostics);
        byte[] reloaded = [.. new SurfaceRenderer(fresh.Root).Render(viewport).Pixels];
        // Every object element of the new text maps to a live object of its type.
        string[] unmapped = applied
            ? [.. next.Elements.Where(e => !e.IsPropertyElement && !updated.Nodes.Any(n => n.Value.Index == e.Index && n.Key.GetType().Name == e.LocalName)).Select(e => $"{e.Index} {e.Name}")]
            : [];
        return (applied, inPlace, reloaded, shown, unmapped);
    });

    [Theory]
    [MemberData(nameof(InPlaceCases))]
    public async Task AnElementAddedRemovedOrMovedIsAppliedInPlaceAndRendersAsAReload(string what, string before, string after)
    {
        (bool applied, byte[] inPlace, byte[] reloaded, byte[] shown, string[] unmapped) = await Structural(before, after);
        Assert.True(applied, what);
        Assert.NotEqual(shown, reloaded); // the edit is visible
        Assert.True(inPlace.AsSpan().SequenceEqual(reloaded), $"{what}: the frame in place differs from a reload's");
        Assert.Empty(unmapped);
    }

    [Fact]
    public async Task AMovedElementKeepsItsLiveObject()
    {
        string before = Doc("Grid", [Red, Blue]);
        string after = Doc("Grid", [Blue], [Red]);
        bool same = await ui.InvokeAsync(() =>
        {
            (XamlDocument? document, LoadResult load) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(before));
            object red = load.Nodes.Single(n => n.Value.Name == "Border" && n.Value.Attribute("Background")?.Value == "Red").Key;
            Assert.True(IncrementalReload.TryApply(document!, XamlDocument.Parse(after), load, null, out LoadResult updated));
            return updated.Nodes.Single(n => n.Value.Name == "Border" && n.Value.Attribute("Background")?.Value == "Red").Key == red
                && ((Panel)((Grid)load.Root).Children[1]).Children.Contains((UIElement)red);
        });
        Assert.True(same);
    }

    // A reorder among siblings of different types moves the live object itself to its new place.
    [Theory]
    [InlineData("Grid")]
    [InlineData("StackPanel")]
    [InlineData("Canvas")]
    [InlineData("ItemsControl")]
    public async Task AReorderedChildKeepsItsObjectAtItsNewPlace(string container)
    {
        string before = Doc(container, [Red, Square, Round]);
        string after = Doc(container, [Square, Round, Red]);
        (bool applied, int at) = await ui.InvokeAsync(() =>
        {
            (XamlDocument? document, LoadResult load) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(before));
            object red = load.Nodes.Single(n => n.Value.Name == "Border").Key;
            bool applied = IncrementalReload.TryApply(document!, XamlDocument.Parse(after), load, null, out LoadResult updated);
            object owner = ((Grid)load.Root).Children[0];
            System.Collections.IList children = owner is ItemsControl items ? items.Items : ((Panel)owner).Children;
            Assert.Same(red, updated.Nodes.Single(n => n.Value.Name == "Border").Key);
            return (applied, children.IndexOf(red));
        });
        Assert.True(applied);
        Assert.Equal(2, at);
    }

    // Deleting the first of two identical siblings: the live object taken out is the one whose source the designer
    // deleted (its span given), so the other keeps its state (here a TextBox's typed text).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeletingOneOfIdenticalSiblingsTakesOutTheOneWhoseSourceWent(bool first)
    {
        string before = Doc("StackPanel", ["<TextBox Width=\"50\"/>", "<TextBox Width=\"50\"/>"]);
        XamlDocument parsed = XamlDocument.Parse(before);
        XamlElement[] boxes = [.. parsed.Elements.Where(e => e.Name == "TextBox")];
        XamlElement gone = first ? boxes[0] : boxes[1];
        string after = before.Remove(gone.Span.Start - "\n        ".Length, gone.Span.Length + "\n        ".Length);
        string left = await ui.InvokeAsync(() =>
        {
            (XamlDocument? document, LoadResult load) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(before));
            var live = load.Nodes.Where(n => n.Value.Name == "TextBox").OrderBy(n => n.Value.Index).Select(n => (TextBox)n.Key).ToArray();
            live[0].Text = "one";
            live[1].Text = "two";
            Assert.True(IncrementalReload.TryApply(document!, XamlDocument.Parse(after), load, null, out _, removed: (gone.Span.Start, gone.Span.Length)));
            return ((TextBox)((StackPanel)((Grid)load.Root).Children[0]).Children.Cast<UIElement>().Single()).Text;
        });
        Assert.Equal(first ? "two" : "one", left);
    }

    public static TheoryData<string, string, string> FallbackCases()
    {
        const string Style = """<Grid.Resources><Style TargetType="Border"/></Grid.Resources>""";
        return new TheoryData<string, string, string>
        {
            { "a name", Doc("Grid", [Red]), Doc("Grid", [Red, """<Border x:Name="named" Background="Green" Width="30" Height="30"/>"""]) },
            { "resources", Doc("Grid", [Red]), Doc("Grid", [Red, """<Border Width="30" Height="30"><Border.Resources><SolidColorBrush x:Key="b" Color="Green"/></Border.Resources></Border>"""]) },
            { "a markup extension", Doc("Grid", [Red]), Doc("Grid", [Red, """<Border Background="{x:Null}" Width="30" Height="30"/>"""]) },
            { "inside a style", Doc("Grid", [Style]), Doc("Grid", [Style.Replace("/></Grid.Resources>", "><Setter Property=\"Margin\" Value=\"1\"/></Style></Grid.Resources>", StringComparison.Ordinal)]) },
            { "a parent this does not handle", Doc("Grid", ["""<TextBlock><Run Text="a"/></TextBlock>"""]), Doc("Grid", ["""<TextBlock><Run Text="a"/><Run Text="b"/></TextBlock>"""]) },
            { "an ItemsControl with ItemsSource", Doc("Grid", ["""<ListBox ItemsSource="{x:Null}"/>"""]), Doc("Grid", ["""<ListBox ItemsSource="{x:Null}"><ListBoxItem/></ListBox>"""]) },
            { "whitespace between inlines, with a drop elsewhere", Doc("Grid", [Red, """<TextBlock><Run Text="a"/> <Run Text="b"/></TextBlock>"""]), Doc("Grid", [Red, """<TextBlock><Run Text="a"/><Run Text="b"/></TextBlock>""", Green]) },
            { "xml:space preserve", Doc("Grid", ["""<ItemsControl xml:space="preserve"><Border Width="5" Height="5"/></ItemsControl>"""]), Doc("Grid", ["""<ItemsControl xml:space="preserve"><Border Width="5" Height="5"/> <Border Width="6" Height="6"/></ItemsControl>"""]) },
            { "text content", Doc("Grid", ["""<TextBlock>One</TextBlock>"""]), Doc("Grid", ["""<TextBlock>Two</TextBlock>"""]) },
            { "two elements added", Doc("Grid", [Red]), Doc("Grid", [Green, Red, Blue]) },
            // Phase 16r: text wrapped in a Run for an inline drop, and a ContentControl's text replaced by a drop.
            { "text wrapped in a Run", Doc("Grid", ["""<TextBlock>One</TextBlock>"""]), Doc("Grid", ["""<TextBlock><Run>One</Run></TextBlock>"""]) },
            { "text wrapped in a Run with an inline after it", Doc("Grid", ["""<TextBlock>One</TextBlock>"""]), Doc("Grid", ["""<TextBlock><Run>One</Run><Bold>Two</Bold></TextBlock>"""]) },
            { "a ContentControl's text replaced", Doc("Grid", ["""<Button Width="60" Height="40">Hi</Button>"""]), Doc("Grid", ["""<Button Width="60" Height="40"><Rectangle Fill="Red" Width="20" Height="20"/></Button>"""]) },
        };
    }

    [Theory]
    [MemberData(nameof(FallbackCases))]
    public async Task OtherStructuralEditsAreLeftToAReloadWithNothingChanged(string what, string before, string after)
    {
        (bool applied, byte[] inPlace, _, byte[] shown, _) = await Structural(before, after);
        Assert.False(applied, what);
        Assert.True(inPlace.AsSpan().SequenceEqual(shown), $"{what}: the tree changed");
    }
}
