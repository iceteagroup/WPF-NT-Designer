// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Serialization.Xaml;
using Path = System.IO.Path;

namespace WpfNT.Designer.Serialization.Tests;

/// <summary>Instantiation: live trees from the corpus, the object-to-node map, x:Class, d:, and resilience.</summary>
[Collection(MarkupPolicyTests.WpfLoads)] // one WPF UI thread at a time, as in the surface host
public sealed class LoaderTests : IDisposable
{
    private readonly UiThread ui = UiThread.Start("Loader test UI");

    public void Dispose() => ui.Dispose();

    private Task<T> Load<T>(string xaml, Func<LoadResult, T> inspect) => ui.InvokeAsync(() => inspect(XamlLoader.Load(XamlDocument.Parse(xaml))));

    private Task<T> LoadFile<T>(string file, Func<XamlDocument, LoadResult, T> inspect) =>
        ui.InvokeAsync(() =>
        {
            XamlDocument document = XamlDocument.Load(TestFiles.Read(file));
            return inspect(document, XamlLoader.Load(document));
        });

    // Corpus files that use only WPF types (the wpf-nt samples need their app's own types and converters).
    public static TheoryData<string> WpfOnlyFiles() =>
    [
        "handwritten/comments-cdata.xaml", "handwritten/crlf-bom.xaml", "handwritten/design-namespace.xaml",
        "handwritten/entities.xaml", "handwritten/multiline-attributes.xaml", "handwritten/property-elements.xaml",
        "handwritten/single-quotes.xaml", "handwritten/tabs.xaml", "handwritten/utf16.xaml", "handwritten/markup-extensions.xaml",
        "wpf-nt/Visual-XamlRender-Scenes-01-basics.xaml", "wpf-nt/Visual-XamlRender-Scenes-02-controls.xaml",
    ];

    [Theory]
    [MemberData(nameof(WpfOnlyFiles))]
    public async Task CorpusFilesLoadWithoutDiagnostics(string file)
    {
        (int diagnostics, string first, bool mapped) = await LoadFile(file, (d, r) => (
            r.Diagnostics.Count,
            r.Diagnostics.FirstOrDefault()?.Message ?? string.Empty,
            r.Nodes.TryGetValue(r.RootInstance, out XamlElement? root) && root == d.Root));
        Assert.True(diagnostics == 0, first);
        Assert.True(mapped);
    }

    [Theory]
    [MemberData(nameof(WpfOnlyFiles))]
    public async Task LoadedCorpusFilesRender(string file)
    {
        PixelBuffer buffer = await LoadFile(file, (_, r) =>
        {
            var renderer = new SurfaceRenderer(r.Root);
            double width = Math.Max(1, renderer.RootBounds.Width);
            double height = Math.Max(1, renderer.RootBounds.Height);
            return renderer.Render(new RenderViewport { Zoom = 1, Dpr = 1, ScrollX = 0, ScrollY = 0, Width = Math.Min(width, 2000), Height = Math.Min(height, 2000) });
        });
        Assert.True(buffer.Width > 0 && buffer.Height > 0);
    }

    [Fact]
    public async Task EveryObjectElementMapsToItsNode()
    {
        (string[] names, int count) = await LoadFile("handwritten/property-elements.xaml", (d, r) =>
        {
            var mapped = r.Nodes.Values.Distinct().Select(e => e.Name).Order(StringComparer.Ordinal).ToArray();
            int objectElements = d.Elements.Count(e => !e.IsPropertyElement);
            return (mapped, objectElements);
        });
        Assert.Equal(count, names.Length);
        Assert.Contains("LinearGradientBrush", names);
        Assert.Contains("GradientStop", names);
        Assert.Contains("Ellipse", names);
    }

    [Fact]
    public async Task MapPointsAtTheRightElement()
    {
        string? name = await LoadFile("handwritten/multiline-attributes.xaml", (_, r) =>
        {
            var canvas = (Canvas)r.Root;
            var rectangle = (Rectangle)canvas.Children[0];
            return r.Nodes[rectangle].Attribute("x:Name")?.Value;
        });
        Assert.Equal("box", name);
    }

    [Fact]
    public async Task ClassAndEventsAreSkipped()
    {
        const string xaml = """
            <UserControl x:Class="App.Missing" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="100" Height="50">
                <Button Content="Go" Click="OnClick" Loaded="OnLoaded"/>
            </UserControl>
            """;
        (Type type, int diagnostics) = await Load(xaml, r => (r.RootInstance.GetType(), r.Diagnostics.Count));
        Assert.Equal(typeof(UserControl), type);
        Assert.Equal(0, diagnostics);
    }

    private sealed class CodeBehindRoot : UserControl;

    // Implicit styles match the exact type. At run time the root is its x:Class, derived from the element's type.
    [Theory]
    [InlineData("UserControl")]
    [InlineData("Window")]
    [InlineData("Page")]
    public async Task AnImplicitStyleOfTheBaseTypeIsNotAppliedToARootWithAClass(string root)
    {
        string Xaml(string attributes) => $"""
            <{root} {attributes} xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <{root}.Resources>
                    <Style TargetType="{root}"><Setter Property="FontSize" Value="40"/><Setter Property="Tag" Value="styled"/></Style>
                    <Style TargetType="Button"><Setter Property="Tag" Value="styled"/></Style>
                    <Style x:Key="Explicit" TargetType="{root}"><Setter Property="Tag" Value="explicit"/></Style>
                </{root}.Resources>
                <Button Content="Go"/>
            </{root}>
            """;
        static (object? Root, double FontSize, object? Button, int Diagnostics) Inspect(LoadResult r)
        {
            r.Root.Measure(new Size(400, 300));
            r.Root.Arrange(new Rect(0, 0, 400, 300));
            Button button = r.Nodes.Keys.OfType<Button>().Single();
            return (((FrameworkElement)r.RootInstance).Tag, button.FontSize, button.Tag, r.Diagnostics.Count);
        }

        (object? tag, double fontSize, object? buttonTag, int diagnostics) = await Load(Xaml("x:Class=\"App.MainRoot\""), Inspect);
        Assert.Null(tag);
        Assert.NotEqual(40, fontSize);
        Assert.Equal("styled", buttonTag); // other elements still take theirs
        Assert.Equal(0, diagnostics);

        // Without a class the root is the base type at run time too; a style the root names is always applied.
        Assert.Equal("styled", (await Load(Xaml(string.Empty), Inspect)).Root);
        Assert.Equal("explicit", (await Load(Xaml("x:Class=\"App.MainRoot\" Style=\"{DynamicResource Explicit}\""), Inspect)).Root);
    }

    // What the test above expects of the surface is what WPF NT does with a derived root.
    [Fact]
    public async Task WpfDoesNotApplyAnImplicitStyleOfTheBaseTypeToADerivedRoot()
    {
        object? tag = await ui.InvokeAsync(() =>
        {
            var style = new Style(typeof(UserControl));
            style.Setters.Add(new Setter(FrameworkElement.TagProperty, "styled"));
            var root = new CodeBehindRoot();
            root.BeginInit();
            root.Resources.Add(typeof(UserControl), style);
            root.EndInit();
            root.Measure(new Size(400, 300));
            return root.Tag;
        });
        Assert.Null(tag);
    }

    [Fact]
    public async Task AMissingStaticResourceIsAProblemNotAFailedLoad()
    {
        // Phase 16s: a resource deleted while references remain. WPF NT throws a plain Exception for the lookup.
        const string xaml = """
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="100" Height="50">
                <Grid.Resources>
                    <Style x:Key="S" TargetType="{x:Type Button}">
                        <Setter Property="Foreground" Value="{StaticResource Gone}"/>
                    </Style>
                </Grid.Resources>
                <Button Content="Go" Style="{StaticResource S}"/>
            </Grid>
            """;
        // The load reports a problem (the root shows as a placeholder) instead of throwing out of the loader, which
        // failed the server's request (a Setter's value in a dictionary).
        string[] messages = await Load(xaml, r => r.Diagnostics.Select(d => d.Message).ToArray());
        // The problem names the missing key (what failed first), not only the placeholder that did not fit after it.
        Assert.Contains(messages, m => m.Contains("'Gone'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WindowsAreShownInAFrame()
    {
        const string xaml = """
            <Window x:Class="App.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="320" Height="200" Background="Beige" Title="Main">
                <TextBlock Text="Hello"/>
            </Window>
            """;
        (bool isWindow, Type rootType, double width, bool hasChild, Brush? background) = await Load(xaml, r =>
            (r.RootInstance is Window, r.Root.GetType(), r.Root.Width, XamlLoader.WindowClientArea(r.Root)?.Child is TextBlock, XamlLoader.WindowClientArea(r.Root)?.Background));
        Assert.True(isWindow);
        Assert.Equal(typeof(Border), rootType);
        Assert.Equal(320, width);
        Assert.True(hasChild);
        Assert.Equal(Colors.Beige, ((SolidColorBrush)background!).Color);
    }

    // a Page is shown in a page area of its size, background and resources; its content keeps its node.
    [Fact]
    public async Task PagesAreShownInAPageArea()
    {
        const string xaml = """
            <Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="400" Height="300" Background="LightYellow"
                  FontSize="15">
                <Grid><TextBlock Text="Page root"/></Grid>
            </Page>
            """;
        (bool isPage, Type rootType, double width, Color background, double fontSize, int problems) = await Load(xaml, r =>
        {
            var text = (TextBlock)((Grid)((Border)r.Root).Child).Children[0];
            return (r.RootInstance is Page, r.Root.GetType(), r.Root.Width, ((SolidColorBrush)((Border)r.Root).Background).Color, text.FontSize, r.Diagnostics.Count);
        });
        Assert.True(isPage);
        Assert.Equal(typeof(Border), rootType);
        Assert.Equal(400, width);
        Assert.Equal(Colors.LightYellow, background);
        Assert.Equal(15, fontSize);
        Assert.Equal(0, problems);
    }

    // what the window sets for its content to inherit (FontSize, Foreground) reaches the content, though it is
    // no longer the window's child; the title bar keeps its own look.
    [Fact]
    public async Task TheContentInheritsTheWindowsFontAndForeground()
    {
        const string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="320" Height="200" Title="T"
                    FontSize="16" Foreground="DarkRed">
                <StackPanel><TextBlock Text="Footer"/></StackPanel>
            </Window>
            """;
        (double size, Color color, double titleSize) = await Load(xaml, r =>
        {
            var text = (TextBlock)((StackPanel)XamlLoader.WindowClientArea(r.Root)!.Child).Children[0];
            TextBlock title = Descendants(XamlLoader.WindowTitleBar(r.Root)!).OfType<TextBlock>().Single();
            return (text.FontSize, ((SolidColorBrush)text.Foreground).Color, title.FontSize);
        });
        Assert.Equal(16, size);
        Assert.Equal(Colors.DarkRed, color);
        Assert.Equal(12, titleSize);
    }

    // Phase 16p: the window's frame is drawn from WPF NT elements: a title bar with Title, Icon and caption buttons.
    [Fact]
    public async Task TheWindowFrameShowsTheTitleAndOffsetsTheContentByTheTitleBar()
    {
        const string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="320" Height="200" Title="Orders">
                <Button HorizontalAlignment="Left" VerticalAlignment="Top" Width="80" Height="24" Content="OK"/>
            </Window>
            """;
        (string[] texts, double width, double height, Point button, int captionButtons, bool mapped) = await Load(xaml, r =>
        {
            Layout(r.Root, 320, 200);
            FrameworkElement title = XamlLoader.WindowTitleBar(r.Root)!;
            var content = (Button)XamlLoader.WindowClientArea(r.Root)!.Child;
            return (
                Descendants(title).OfType<TextBlock>().Select(t => t.Text).ToArray(),
                r.Root.ActualWidth,
                r.Root.ActualHeight,
                content.TranslatePoint(new Point(0, 0), r.Root),
                Descendants(title).OfType<System.Windows.Shapes.Path>().Count(),
                r.Nodes.Keys.Contains(title) || Descendants(title).Any(r.Nodes.ContainsKey));
        });
        Assert.Equal(["Orders"], texts);
        Assert.Equal((320d, 200d), (width, height));
        // The client area starts below the title bar, inside the border.
        Assert.Equal(new Point(XamlLoader.WindowBorderThickness, XamlLoader.WindowBorderThickness + XamlLoader.WindowTitleBarHeight), button);
        Assert.Equal(3, captionButtons); // minimize, maximize, close
        Assert.False(mapped); // the frame's parts stand for nothing in the source: not selectable
    }

    [Theory]
    [InlineData("WindowStyle=\"None\"", false, 0)]
    [InlineData("WindowStyle=\"ToolWindow\"", true, 1)]
    [InlineData("ResizeMode=\"NoResize\"", true, 1)]
    [InlineData("ResizeMode=\"CanMinimize\"", true, 3)]
    public async Task WindowStyleAndResizeModeShapeTheFrame(string attribute, bool hasTitleBar, int captionButtons)
    {
        string xaml = $"""
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="320" Height="200" Title="T" {attribute}>
                <Button HorizontalAlignment="Left" VerticalAlignment="Top" Width="80" Height="24"/>
            </Window>
            """;
        (bool titleBar, int buttons, Point offset) = await Load(xaml, r =>
        {
            Layout(r.Root, 320, 200);
            FrameworkElement? title = XamlLoader.WindowTitleBar(r.Root);
            int count = title is null ? 0 : ((StackPanel)((DockPanel)title).Children[0]).Children.Count;
            return (title is not null, count, XamlLoader.WindowClientArea(r.Root)!.Child.TranslatePoint(new Point(0, 0), r.Root));
        });
        Assert.Equal(hasTitleBar, titleBar);
        Assert.Equal(captionButtons, buttons);
        if (!hasTitleBar)
        {
            // No frame: the content starts at the window's corner.
            Assert.Equal(new Point(0, 0), offset);
        }
        else
        {
            Assert.True(offset.Y > 20, $"The content starts at {offset.Y}.");
        }
    }

    // Phase 16p (Visual Studio 2019 16.7 and later): d:Property overrides the property on the surface only.
    [Fact]
    public async Task DesignTimeOverridesWinOverTheRealAttributesOnTheSurface()
    {
        const string xaml = """
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                  xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                  mc:Ignorable="d" d:LayoutOverrides="Width">
                <Grid.RowDefinitions><RowDefinition/><RowDefinition/></Grid.RowDefinitions>
                <TextBlock Text="{Binding Name}" d:Text="Sample"/>
                <Border Background="Red" d:Background="Blue" Visibility="Collapsed" d:Visibility="Visible" d:Grid.Row="1"/>
                <TextBox d:Text="Only at design time"/>
            </Grid>
            """;
        XamlDocument document = XamlDocument.Parse(xaml);
        (string text, Color background, Visibility visibility, int row, string box, string[] diagnostics) = await ui.InvokeAsync(() =>
        {
            LoadResult r = XamlLoader.Load(document);
            var root = (Grid)r.Root;
            var border = (Border)root.Children[1];
            return (((TextBlock)root.Children[0]).Text, ((SolidColorBrush)border.Background).Color, border.Visibility, Grid.GetRow(border),
                ((TextBox)root.Children[2]).Text, r.Diagnostics.Select(d => d.Message).ToArray());
        });
        Assert.Equal("Sample", text);
        Assert.Equal(Colors.Blue, background);
        Assert.Equal(Visibility.Visible, visibility);
        Assert.Equal(1, row);
        Assert.Equal("Only at design time", box);
        Assert.Empty(diagnostics); // d:LayoutOverrides is not a property: ignored, as before
        Assert.Equal(xaml, document.Text); // the source is unchanged
    }

    // Phase 16p with 16g: on a project's own control in a clr-namespace without an assembly, d: overrides apply too.
    [Fact]
    public async Task DesignTimeOverridesApplyToTheProjectsOwnControlsMappedWithoutAnAssembly()
    {
        string dir = Directory.CreateTempSubdirectory("design-local-").FullName;
        const string Xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                        xmlns:t="clr-namespace:WpfNT.Designer.Serialization.Tests"
                        mc:Ignorable="d">
                <t:LocalLabel Text="Real" d:Text="Sample"/>
            </StackPanel>
            """;
        try
        {
            XamlLoader.SetLocalAssembly(typeof(LocalLabel).Assembly, dir);
            (string text, string[] diagnostics) = await ui.InvokeAsync(() =>
            {
                LoadResult r = XamlLoader.Load(XamlDocument.Parse(Xaml), new Uri(Path.Combine(dir, "View.xaml")));
                return (((LocalLabel)((StackPanel)r.Root).Children[0]).Text, r.Diagnostics.Select(d => d.Message).ToArray());
            });
            Assert.Empty(diagnostics);
            Assert.Equal("Sample", text);
        }
        finally
        {
            XamlLoader.SetLocalAssembly(null, null);
            Directory.Delete(dir, recursive: true);
        }
    }

    // d:DesignInstance of the project's own type, mapped without an assembly, is created; a failure says why.
    [Fact]
    public async Task ADesignInstanceOfTheProjectsOwnTypeMappedWithoutAnAssemblyIsCreated()
    {
        string dir = Directory.CreateTempSubdirectory("design-local-").FullName;
        const string Xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                        xmlns:t="clr-namespace:WpfNT.Designer.Serialization.Tests"
                        mc:Ignorable="d" d:DataContext="{d:DesignInstance Type=t:LocalCustomer, IsDesignTimeCreatable=True}">
                <TextBlock Text="{Binding CustomerName}"/>
                <TextBlock d:DataContext="{d:DesignInstance t:Missing, IsDesignTimeCreatable=True}"/>
            </StackPanel>
            """;
        try
        {
            XamlLoader.SetLocalAssembly(typeof(LocalCustomer).Assembly, dir);
            (string text, (string Message, string Code)[] diagnostics) = await ui.InvokeAsync(() =>
            {
                LoadResult r = XamlLoader.Load(XamlDocument.Parse(Xaml), new Uri(Path.Combine(dir, "View.xaml")));
                UiThread.Flush();
                return (((TextBlock)((StackPanel)r.Root).Children[0]).Text, r.Diagnostics.Select(d => (d.Message, d.Code)).ToArray());
            });
            Assert.Equal("Grace Hopper", text);
            Assert.Equal([("The design-time data type 't:Missing' was not found.", "design-data")], diagnostics);
        }
        finally
        {
            XamlLoader.SetLocalAssembly(null, null);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ADesignTimeValueThatDoesNotFitLeavesTheRealValuesAndIsReported()
    {
        const string xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                        mc:Ignorable="d">
                <Button Content="Real" Width="80" d:Width="wide" d:Content="Sample"/>
                <TextBlock Text="Next" d:Text="Next sample"/>
            </StackPanel>
            """;
        (object content, double width, string next, string[] codes) = await Load(xaml, r =>
        {
            var root = (StackPanel)r.Root;
            var button = (Button)root.Children[0];
            return (button.Content, button.Width, ((TextBlock)root.Children[1]).Text, r.Diagnostics.Select(d => d.Code).ToArray());
        });
        Assert.Equal(("Real", 80d), (content, width));
        Assert.Equal("Next sample", next);
        Assert.Equal(["design-data"], codes);

        // An element that fails without its d: values too is a placeholder, reported as such (no design-time warning).
        const string broken = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                        mc:Ignorable="d">
                <Button Background="{StaticResource Missing}" d:Width="wide"/>
            </StackPanel>
            """;
        string[] brokenCodes = await Load(broken, r => r.Diagnostics.Select(d => d.Code).ToArray());
        Assert.Equal(["element-load"], brokenCodes);
    }

    [Fact]
    public async Task DesignStyleAppliesAStyleOnTheSurfaceOnly()
    {
        const string xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                        mc:Ignorable="d" d:DesignStyle="{StaticResource Panel}">
                <StackPanel.Resources>
                    <Style x:Key="Panel" TargetType="StackPanel"><Setter Property="Background" Value="Gold"/></Style>
                    <Style x:Key="Wide" TargetType="Button"><Setter Property="Width" Value="150"/></Style>
                </StackPanel.Resources>
                <Button Width="80" d:DesignStyle="{StaticResource Wide}"/>
                <Button d:DesignStyle="{StaticResource Missing}"/>
            </StackPanel>
            """;
        (Color background, Style? style, string[] diagnostics) = await Load(xaml, r =>
        {
            var root = (StackPanel)r.Root;
            return (((SolidColorBrush)root.Background).Color, ((Button)root.Children[0]).Style, r.Diagnostics.Select(d => d.Message).ToArray());
        });
        Assert.Equal(Colors.Gold, background);
        Assert.NotNull(style);
        Assert.Equal(["The design-time style 'Missing' was not found."], diagnostics);
    }

    // d:ItemsSource="{d:SampleData ItemCount=5}" (Visual Studio 2019 16.10 and later): generated items whose properties
    // are the bindings of the item template.
    [Fact]
    public async Task SampleDataFillsAnItemsControlFromItsTemplatesBindings()
    {
        const string xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                        mc:Ignorable="d">
                <ListBox ItemsSource="{Binding People}" d:ItemsSource="{d:SampleData ItemCount=3}">
                    <ListBox.ItemTemplate>
                        <DataTemplate>
                            <StackPanel>
                                <TextBlock Text="{Binding FirstName}" d:FontSize="20"/>
                                <CheckBox IsChecked="{Binding Path=IsActive, Mode=TwoWay}"/>
                                <TextBlock Text="{Binding Path=Title, ElementName=other}"/>
                            </StackPanel>
                        </DataTemplate>
                    </ListBox.ItemTemplate>
                </ListBox>
                <ListBox d:ItemsSource="{d:SampleData}"/>
                <DataGrid d:ItemsSource="{d:SampleData ItemCount=2}"/>
            </StackPanel>
            """;
        (int count, string[] names, object?[] first, int defaults, string[] shown, string[] texts, int columns, string[] diagnostics, double fontSize) = await Load(xaml, r =>
        {
            var root = (StackPanel)r.Root;
            Layout(root, 600, 800);
            var list = (ListBox)root.Children[0];
            object item = list.Items[0]!;
            System.ComponentModel.PropertyDescriptorCollection properties = System.ComponentModel.TypeDescriptor.GetProperties(item);
            var plain = (ListBox)root.Children[1];
            return (
                list.Items.Count,
                properties.Cast<System.ComponentModel.PropertyDescriptor>().Select(p => p.Name).ToArray(),
                properties.Cast<System.ComponentModel.PropertyDescriptor>().Select(p => p.GetValue(item)).ToArray(),
                plain.Items.Count,
                plain.Items.Cast<object>().Select(i => i.ToString()!).ToArray(),
                Descendants(list).OfType<TextBlock>().Select(t => t.Text).ToArray(),
                ((DataGrid)root.Children[2]).Columns.Count,
                r.Diagnostics.Select(d => d.Message).ToArray(),
                Descendants(list).OfType<TextBlock>().First(t => t.Text == "FirstName 1").FontSize);
        });
        Assert.Empty(diagnostics);
        Assert.Equal(3, count);
        Assert.Equal(["FirstName", "IsActive"], names); // not the ElementName binding
        Assert.Equal(["FirstName 1", true], first);
        Assert.Equal(SampleDataDefaultCount, defaults);
        Assert.Equal(["Name 1", "Name 2", "Name 3", "Name 4", "Name 5"], shown);
        // The template's bindings show the generated values.
        Assert.Contains("FirstName 1", texts);
        Assert.Contains("FirstName 3", texts);
        Assert.Equal(2, columns); // Name and Value, generated by the DataGrid from the items
        Assert.Equal(20, fontSize); // a d: override inside the item template
    }

    private const int SampleDataDefaultCount = 5;

    // Phase 16e: d:ItemsSource fills a DataGrid on the surface with every column type the columns editor writes; each
    // column's binding gets a value of its own (text, a flag for the check box column).
    [Fact]
    public async Task SampleDataFillsEveryDataGridColumnType()
    {
        const string xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                        mc:Ignorable="d">
                <DataGrid d:ItemsSource="{d:SampleData ItemCount=2}" AutoGenerateColumns="False" Height="200">
                    <DataGrid.Columns>
                        <DataGridTextColumn Header="Name" Binding="{Binding Name}"/>
                        <DataGridCheckBoxColumn Header="Active" Binding="{Binding Active}"/>
                        <DataGridComboBoxColumn Header="Status" SelectedItemBinding="{Binding Status}" ItemsSource="{x:Null}"/>
                        <DataGridHyperlinkColumn Header="Site" Binding="{Binding Site}" ContentBinding="{Binding Site}"/>
                        <DataGridTemplateColumn Header="Note">
                            <DataGridTemplateColumn.CellTemplate>
                                <DataTemplate>
                                    <TextBlock Text="{Binding Note}"/>
                                </DataTemplate>
                            </DataGridTemplateColumn.CellTemplate>
                        </DataGridTemplateColumn>
                    </DataGrid.Columns>
                </DataGrid>
            </StackPanel>
            """;
        (int rows, string[] names, object?[] first, string[] texts, bool?[] checks, string[] diagnostics) = await Load(xaml, r =>
        {
            var root = (StackPanel)r.Root;
            Layout(root, 600, 800);
            var grid = (DataGrid)root.Children[0];
            object item = grid.Items[0]!;
            System.ComponentModel.PropertyDescriptorCollection properties = System.ComponentModel.TypeDescriptor.GetProperties(item);
            return (
                grid.Items.Count,
                properties.Cast<System.ComponentModel.PropertyDescriptor>().Select(p => p.Name).ToArray(),
                properties.Cast<System.ComponentModel.PropertyDescriptor>().Select(p => p.GetValue(item)).ToArray(),
                Descendants(grid).OfType<TextBlock>().Select(t => t.Text).ToArray(),
                Descendants(grid).OfType<CheckBox>().Select(c => c.IsChecked).ToArray(),
                r.Diagnostics.Select(d => d.Message).ToArray());
        });
        Assert.Empty(diagnostics);
        Assert.Equal(2, rows);
        Assert.Equal(["Name", "Active", "Status", "Site", "Note"], names);
        Assert.Equal(["Name 1", true, "Status 1", "Site 1", "Note 1"], first);

        // On the surface: the text, hyperlink and template cells show their values, the check boxes their flags.
        Assert.Contains("Name 1", texts);
        Assert.Contains("Name 2", texts);
        Assert.Contains("Site 1", texts);
        Assert.Contains("Note 2", texts);
        Assert.Equal([true, false], checks);
    }

    // A path bound through a converter gets no made-up value: WPF NT does not catch what a converter throws, and this
    // one casts its value to bool. The item has the other path only, and the layout runs.
    [Fact]
    public async Task SampleDataGivesNoValueToAPathBoundThroughAConverter()
    {
        const string xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                        xmlns:t="clr-namespace:WpfNT.Designer.Serialization.Tests;assembly=WpfNT.Designer.Serialization.Tests"
                        mc:Ignorable="d">
                <StackPanel.Resources>
                    <t:BoolCastingConverter x:Key="cast"/>
                </StackPanel.Resources>
                <ListBox d:ItemsSource="{d:SampleData ItemCount=2}">
                    <ListBox.ItemTemplate>
                        <DataTemplate>
                            <TextBlock Text="{Binding Name}" Visibility="{Binding IsActive, Converter={StaticResource cast}}"/>
                        </DataTemplate>
                    </ListBox.ItemTemplate>
                </ListBox>
                <ListBox d:ItemsSource="{d:DesignInstance t:SampleData, CreateList=True}"/>
            </StackPanel>
            """;
        (string[] names, string[] texts, string[] diagnostics) = await Load(xaml, r =>
        {
            var root = (StackPanel)r.Root;
            Layout(root, 400, 400);
            var list = (ListBox)root.Children[0];
            return (
                System.ComponentModel.TypeDescriptor.GetProperties(list.Items[0]!).Cast<System.ComponentModel.PropertyDescriptor>().Select(p => p.Name).ToArray(),
                Descendants(list).OfType<TextBlock>().Select(t => t.Text).ToArray(),
                r.Diagnostics.Select(d => d.Message).ToArray());
        });
        Assert.Equal(["Name"], names);
        Assert.Contains("Name 2", texts);
        // d:DesignInstance without IsDesignTimeCreatable creates nothing, and says so.
        Assert.Equal(["The design-time items were not created: d:DesignInstance needs IsDesignTimeCreatable=True to create them."], diagnostics);
    }

    // With project code disabled (Phase 16p) the project's assembly is not loaded: its controls are placeholders that
    // name the control.
    [Fact]
    public async Task AControlOfAnAssemblyThatIsNotLoadedIsAPlaceholderWithItsName()
    {
        const string xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:c="clr-namespace:CustomControls;assembly=NotLoadedProjectAssembly">
                <c:Boom/>
            </StackPanel>
            """;
        (string? label, string code) = await Load(xaml, r =>
        {
            var root = (StackPanel)r.Root;
            return ((((Border)root.Children[0]).Child as TextBlock)?.Text, r.Diagnostics.Single().Code);
        });
        Assert.Equal("Boom (not loaded)", label);
        Assert.Equal("element-load", code);
    }

    // A placeholder stands where its control would: it takes the control's place in a Canvas and its size, so two of
    // them do not pile up at 0,0.
    [Fact]
    public async Task APlaceholderKeepsItsControlsLayoutAttributes()
    {
        const string xaml = """
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:c="clr-namespace:CustomControls;assembly=NotLoadedProjectAssembly">
                <c:Boom Canvas.Left="20" Canvas.Top="100" Width="200" Height="120" Tag="{Binding Missing}"/>
            </Canvas>
            """;
        (double left, double top, double width, double height) = await Load(xaml, r =>
        {
            var placeholder = (Border)((Canvas)r.Root).Children[0];
            return (Canvas.GetLeft(placeholder), Canvas.GetTop(placeholder), placeholder.Width, placeholder.Height);
        });
        Assert.Equal((20d, 100d, 200d, 120d), (left, top, width, height));
    }

    private static void Layout(FrameworkElement root, double width, double height)
    {
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        UiThread.Flush();
        root.UpdateLayout();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (DependencyObject d in Descendants(child))
            {
                yield return d;
            }
        }
    }

    [Fact]
    public async Task DesignSizeAppliesWhenTheRootHasNone()
    {
        (double width, double height, int diagnostics) = await LoadFile("handwritten/design-namespace.xaml", (_, r) => (r.Root.Width, r.Root.Height, r.Diagnostics.Count));
        Assert.Equal((360d, 240d, 0), (width, height, diagnostics));
    }

    [Fact]
    public async Task FailingElementsBecomePlaceholdersAndLoadingGoesOn()
    {
        const string xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="200" Height="200">
                <TextBlock Text="Before"/>
                <Button Background="{StaticResource DoesNotExist}" Content="Broken"/>
                <TextBlock Text="After"/>
            </StackPanel>
            """;
        (int children, string? firstText, string? lastText, string message, string? element) = await Load(xaml, r =>
        {
            var panel = (StackPanel)r.Root;
            return (panel.Children.Count, (panel.Children[0] as TextBlock)?.Text, (panel.Children[2] as TextBlock)?.Text,
                r.Diagnostics.Single().Message, r.Diagnostics.Single().Element?.Name);
        });
        Assert.Equal(3, children);
        Assert.Equal("Before", firstText);
        Assert.Equal("After", lastText);
        Assert.Equal("Button", element);
        Assert.Contains("Button could not be loaded", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANameUsedTwiceSaysSo()
    {
        // Reported while building the showcase: the second element's message was "Missing CurrentObject before EndObject".
        const string xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="200" Height="200">
                <TextBlock x:Name="ordersCard" Text="First"/>
                <Border x:Name="ordersCard" Height="20"/>
            </StackPanel>
            """;
        string[] messages = await Load(xaml, r => r.Diagnostics.Select(d => d.Message).ToArray());
        string message = Assert.Single(messages);
        Assert.Equal("Border could not be loaded: the name 'ordersCard' is already used by the TextBlock on line 2; names must be unique in a XAML file (outside templates).", message);
    }

    [Fact]
    public async Task ABadValueSaysWhatIsWrong()
    {
        // Found in the Visual Studio 2026 hand checks: every bad value said "XAML Node Stream: Missing
        // CurrentObject before EndObject", thrown by disposing the writer after the node that failed, which hid the
        // exception that said what failed.
        const string xaml = """
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="200" Height="200">
                <Rectangle Width="1x0" Height="60"/>
                <Button Content="OK" HorizontalAlignment="Middle"/>
            </Grid>
            """;
        string[] messages = await Load(xaml, r => r.Diagnostics.Select(d => d.Message).ToArray());
        Assert.Equal(2, messages.Length);
        Assert.All(messages, m => Assert.DoesNotContain("CurrentObject", m, StringComparison.Ordinal));
        Assert.Contains(messages, m => m.StartsWith("Rectangle could not be loaded: ", StringComparison.Ordinal) && m.Contains("'1x0'", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.StartsWith("Button could not be loaded: ", StringComparison.Ordinal) && m.Contains("Middle", StringComparison.Ordinal));
    }

    // NT-12: a merged dictionary that does not load (here an assembly that does not exist) is left out with its own
    // problem reported; the rest of the document loads (it used to fail as a whole, about a placeholder Border).
    [Fact]
    public async Task AMissingMergedDictionaryIsLeftOut()
    {
        const string xaml = """
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="200" Height="100">
                <Grid.Resources>
                    <ResourceDictionary>
                        <ResourceDictionary.MergedDictionaries>
                            <ResourceDictionary Source="/Missing;component/Themes/Missing.xaml"/>
                        </ResourceDictionary.MergedDictionaries>
                        <SolidColorBrush x:Key="Accent" Color="Red" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"/>
                    </ResourceDictionary>
                </Grid.Resources>
                <Button Content="OK" Background="{StaticResource Accent}"/>
            </Grid>
            """;
        (string[] messages, string root, int children) = await Load(xaml, r => (r.Diagnostics.Select(d => d.Message).ToArray(), r.Root.GetType().Name, ((System.Windows.Controls.Panel)r.Root).Children.Count));
        Assert.Equal("Grid", root);
        Assert.Equal(1, children);
        string message = Assert.Single(messages);
        Assert.StartsWith("ResourceDictionary could not be loaded: ", message, StringComparison.Ordinal);
        Assert.DoesNotContain("Border", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnknownTypesBecomePlaceholders()
    {
        const string xaml = """
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="100" Height="100">
                <NoSuchControl/>
                <Rectangle Fill="Red"/>
            </Grid>
            """;
        (int children, int diagnostics) = await Load(xaml, r => (((Grid)r.Root).Children.Count, r.Diagnostics.Count));
        Assert.Equal((2, 1), (children, diagnostics));
    }

    [Fact]
    public async Task ARootThatFailsGivesAPlaceholderRoot()
    {
        const string xaml = """<NoSuchRoot xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"/>""";
        (bool hasRoot, int diagnostics) = await Load(xaml, r => (r.Root is not null, r.Diagnostics.Count));
        Assert.True(hasRoot);
        Assert.Equal(1, diagnostics);
    }

    [Fact]
    public async Task MergedDictionariesResolveRelativeToTheFile()
    {
        string dir = Directory.CreateTempSubdirectory("designer-merged-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "Colors.xaml"), """
                <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                    <SolidColorBrush x:Key="Brand" Color="#FF123456"/>
                </ResourceDictionary>
                """);
            string view = Path.Combine(dir, "View.xaml");
            await File.WriteAllTextAsync(view, """
                <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="10" Height="10">
                    <Border.Resources>
                        <ResourceDictionary>
                            <ResourceDictionary.MergedDictionaries>
                                <ResourceDictionary Source="Colors.xaml"/>
                            </ResourceDictionary.MergedDictionaries>
                        </ResourceDictionary>
                    </Border.Resources>
                    <Rectangle Fill="{StaticResource Brand}"/>
                </Border>
                """);
            (int diagnostics, Color? color) = await ui.InvokeAsync(() =>
            {
                LoadResult r = XamlLoader.LoadFile(File.ReadAllBytes(view), view).Result;
                return (r.Diagnostics.Count, ((((Border)r.Root).Child as Rectangle)?.Fill as SolidColorBrush)?.Color);
            });
            Assert.Equal(0, diagnostics);
            Assert.Equal(Color.FromRgb(0x12, 0x34, 0x56), color);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // Phase 16r: a merged dictionary that does not load is reported in the dictionary, at its line, so standalone links
    // open that file.
    [Fact]
    public async Task AProblemInAMergedDictionaryNamesTheDictionaryAndItsLine()
    {
        string dir = Directory.CreateTempSubdirectory("designer-merged-").FullName;
        try
        {
            string colors = Path.Combine(dir, "Colors.xaml");
            await File.WriteAllTextAsync(colors, "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n  <SolidColorBrush x:Key=\"Brand\" Color=\"NoSuchColor\"/>\n</ResourceDictionary>\n");
            string view = Path.Combine(dir, "View.xaml");
            await File.WriteAllTextAsync(view, """
                <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="10" Height="10">
                    <Border.Resources>
                        <ResourceDictionary>
                            <ResourceDictionary.MergedDictionaries>
                                <ResourceDictionary Source="Colors.xaml"/>
                            </ResourceDictionary.MergedDictionaries>
                        </ResourceDictionary>
                    </Border.Resources>
                </Border>
                """);
            LoadDiagnostic[] diagnostics = await ui.InvokeAsync(() => XamlLoader.LoadFile(File.ReadAllBytes(view), view).Result.Diagnostics.ToArray());
            LoadDiagnostic problem = Assert.Single(diagnostics);
            Assert.Equal(colors, problem.Path);
            Assert.Equal(2, problem.Line);
            Assert.Equal("document-load", problem.Code);
            Assert.StartsWith("Colors.xaml could not be loaded: ", problem.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // a merged dictionary whose file does not exist is reported at its Source, naming the file it looked for. It
    // was loaded as a placeholder, which failed in turn: "Missing key value on 'Border' object" at the document's root,
    // the missing file last. The next dictionary that does not load is reported once that one is there.
    [Fact]
    public async Task AMergedDictionaryWhoseFileIsMissingIsReportedAtItsSource()
    {
        string dir = Directory.CreateTempSubdirectory("designer-merged-").FullName;
        try
        {
            const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";
            string broken = Path.Combine(dir, "Broken.xaml");
            await File.WriteAllTextAsync(broken, $"<ResourceDictionary {Ns}>\n  <SolidColorBrush x:Key=\"Accent\" Color=\"NotAColor\"/>\n</ResourceDictionary>\n");
            string view = Path.Combine(dir, "View.xaml");
            await File.WriteAllTextAsync(view, $"""
                <Border {Ns} Width="10" Height="10">
                    <Border.Resources>
                        <ResourceDictionary>
                            <ResourceDictionary.MergedDictionaries>
                                <ResourceDictionary Source="Themes/Missing.xaml"/>
                                <ResourceDictionary Source="Broken.xaml"/>
                            </ResourceDictionary.MergedDictionaries>
                        </ResourceDictionary>
                    </Border.Resources>
                </Border>
                """);
            string[] lines = File.ReadAllLines(view);
            string missing = Path.Combine(dir, "Themes", "Missing.xaml");

            LoadDiagnostic[] diagnostics = await ui.InvokeAsync(() => XamlLoader.LoadFile(File.ReadAllBytes(view), view).Result.Diagnostics.ToArray());
            LoadDiagnostic problem = Assert.Single(diagnostics);
            Assert.Equal(view, problem.Path);
            Assert.Equal(5, problem.Line);
            Assert.Equal(lines[4].IndexOf("Source", StringComparison.Ordinal) + 1, problem.Column);
            Assert.Equal("document-load", problem.Code);
            Assert.Equal($"Themes/Missing.xaml could not be loaded: the file {missing} does not exist.", problem.Message);

            // There now: the next dictionary that does not load is reported, in its own file.
            Directory.CreateDirectory(Path.GetDirectoryName(missing)!);
            await File.WriteAllTextAsync(missing, $"<ResourceDictionary {Ns}>\n  <Color x:Key=\"Base\">#FF123456</Color>\n</ResourceDictionary>\n");
            diagnostics = await ui.InvokeAsync(() => XamlLoader.LoadFile(File.ReadAllBytes(view), view).Result.Diagnostics.ToArray());
            problem = Assert.Single(diagnostics);
            Assert.Equal(broken, problem.Path);
            Assert.Equal(2, problem.Line);
            Assert.StartsWith("Broken.xaml could not be loaded: ", problem.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // Phase 16r: another element's failure is not blamed on the merged dictionaries, which load.
    [Fact]
    public async Task AnUnknownElementBesideMergedDictionariesStaysAPlaceholder()
    {
        string dir = Directory.CreateTempSubdirectory("designer-merged-").FullName;
        try
        {
            const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";
            await File.WriteAllTextAsync(Path.Combine(dir, "Colors.xaml"), $"<ResourceDictionary {Ns}>\n  <Color x:Key=\"Base\">#FF123456</Color>\n</ResourceDictionary>\n");
            await File.WriteAllTextAsync(Path.Combine(dir, "Brushes.xaml"), $"<ResourceDictionary {Ns}>\n  <SolidColorBrush x:Key=\"Brand\" Color=\"Gold\"/>\n</ResourceDictionary>\n");
            string view = Path.Combine(dir, "View.xaml");
            await File.WriteAllTextAsync(view, $"""
                <StackPanel {Ns} Width="10" Height="10">
                    <StackPanel.Resources>
                        <ResourceDictionary>
                            <ResourceDictionary.MergedDictionaries>
                                <ResourceDictionary Source="Colors.xaml"/>
                                <ResourceDictionary Source="Brushes.xaml"/>
                            </ResourceDictionary.MergedDictionaries>
                        </ResourceDictionary>
                    </StackPanel.Resources>
                    <NoSuchControl/>
                </StackPanel>
                """);
            string alone = view.Replace("View", "Alone", StringComparison.Ordinal);
            await File.WriteAllTextAsync(alone, File.ReadAllText(view).Replace("<NoSuchControl/>", string.Empty, StringComparison.Ordinal));
            Assert.Empty(await ui.InvokeAsync(() => XamlLoader.LoadFile(File.ReadAllBytes(alone), alone).Result.Diagnostics.ToArray()));
            LoadDiagnostic[] diagnostics = await ui.InvokeAsync(() => XamlLoader.LoadFile(File.ReadAllBytes(view), view).Result.Diagnostics.ToArray());
            LoadDiagnostic problem = Assert.Single(diagnostics);
            Assert.Null(problem.Path);
            Assert.Equal("element-load", problem.Code);
            Assert.Equal("NoSuchControl", problem.Element?.Name);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ApplicationResourcesLoadWithoutTheApplicationClass()
    {
        string app = Path.Combine(TestFiles.Root, "..", "..", "samples", "CustomControls", "App.xaml");
        (int count, string? problem) = await ui.InvokeAsync(() =>
        {
            (ResourceDictionary? resources, LoadDiagnostic? p) = XamlLoader.LoadApplicationResources(app);
            return (resources?.Count ?? -1, p?.Message);
        });
        Assert.Null(problem);
        Assert.Equal(1, count);
    }

    // A merged dictionary of the project (and one it merges in turn) maps the project's types without an assembly, as
    // App.xaml does: they load in App.xaml's resources and in a document (the Northwind sample's Themes/Northwind.xaml).
    [Fact]
    public async Task MergedDictionariesOfTheProjectMapItsTypesWithoutAnAssembly()
    {
        string dir = Directory.CreateTempSubdirectory("design-local-").FullName;
        Directory.CreateDirectory(Path.Combine(dir, "Themes"));
        await File.WriteAllTextAsync(Path.Combine(dir, "Themes", "Inner.xaml"), """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <t:LocalLabel x:Key="Inner" Text="Inner" xmlns:t="clr-namespace:WpfNT.Designer.Serialization.Tests"/>
            </ResourceDictionary>
            """);
        await File.WriteAllTextAsync(Path.Combine(dir, "Themes", "Theme.xaml"), """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:t="clr-namespace:WpfNT.Designer.Serialization.Tests">
                <ResourceDictionary.MergedDictionaries>
                    <ResourceDictionary Source="Inner.xaml"/>
                </ResourceDictionary.MergedDictionaries>
                <t:LocalLabel x:Key="Outer" Text="Outer"/>
                <Style x:Key="Page" TargetType="Border"><Setter Property="Tag" Value="{StaticResource Outer}"/></Style>
            </ResourceDictionary>
            """);
        string app = Path.Combine(dir, "App.xaml");
        await File.WriteAllTextAsync(app, """
            <Application xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <Application.Resources>
                    <ResourceDictionary>
                        <ResourceDictionary.MergedDictionaries>
                            <ResourceDictionary Source="Themes/Theme.xaml"/>
                        </ResourceDictionary.MergedDictionaries>
                    </ResourceDictionary>
                </Application.Resources>
            </Application>
            """);
        const string View = """
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <Border.Resources>
                    <ResourceDictionary Source="Themes/Theme.xaml"/>
                </Border.Resources>
                <Border Style="{StaticResource Page}"/>
            </Border>
            """;
        try
        {
            XamlLoader.SetLocalAssembly(typeof(LocalLabel).Assembly, dir);
            (string? problem, string? outer, string? inner, string? tag, string[] diagnostics) = await ui.InvokeAsync(() =>
            {
                (ResourceDictionary? resources, LoadDiagnostic? p) = XamlLoader.LoadApplicationResources(app);
                LoadResult r = XamlLoader.Load(XamlDocument.Parse(View), new Uri(Path.Combine(dir, "View.xaml")));
                return (p?.Message, (resources?["Outer"] as LocalLabel)?.Text, (resources?["Inner"] as LocalLabel)?.Text,
                    (((Border)((Border)r.Root).Child).Tag as LocalLabel)?.Text, r.Diagnostics.Select(d => d.Message).ToArray());
            });
            Assert.Null(problem);
            Assert.Equal("Outer", outer);
            Assert.Equal("Inner", inner);
            Assert.Empty(diagnostics);
            Assert.Equal("Outer", tag);
        }
        finally
        {
            XamlLoader.SetLocalAssembly(null, null);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ResourcesAndBindingsResolve()
    {
        Brush? background = await LoadFile("handwritten/markup-extensions.xaml", (_, r) =>
        {
            var panel = (StackPanel)((Grid)r.Root).Children[0];
            return ((Border)panel.Children[2]).Background;
        });
        Assert.Equal(Color.FromRgb(0x00, 0x78, 0xD4), ((SolidColorBrush)background!).Color);
    }

    [Fact]
    public async Task ACreatableDesignInstanceIsTheDataContextOnTheSurface()
    {
        const string Xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                        xmlns:t="clr-namespace:WpfNT.Designer.Serialization.Tests;assembly=WpfNT.Designer.Serialization.Tests"
                        mc:Ignorable="d" d:DataContext="{d:DesignInstance Type=t:SampleData, IsDesignTimeCreatable=True}">
                <TextBox Text="{Binding Title}"/>
                <StackPanel d:DataContext="{d:DesignInstance t:SampleData}">
                    <TextBox Text="{Binding Title}"/>
                </StackPanel>
                <StackPanel d:DataContext="{d:DesignInstance Type={x:Type t:Failing}, IsDesignTimeCreatable=True}" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"/>
            </StackPanel>
            """;
        (string first, object? nested, string[] diagnostics) = await Load(Xaml, r =>
        {
            var root = (StackPanel)r.Root;
            UiThread.Flush();
            var inner = (StackPanel)root.Children[1];
            return (((TextBox)root.Children[0]).Text, inner.DataContext, r.Diagnostics.Select(d => d.Message).ToArray());
        });
        Assert.Equal("Sample title", first);

        // Not creatable: the inner panel inherits the outer instance (the designer does not invent one).
        Assert.IsType<SampleData>(nested);
        Assert.Equal(["The design-time data 't:Failing' could not be created: No design data here."], diagnostics);
    }

    [Fact]
    public async Task SampleFilesAndCollectionViewSourcesGetDesignData()
    {
        string dir = Directory.CreateTempSubdirectory("design-data-").FullName;
        const string Ns = "clr-namespace:WpfNT.Designer.Serialization.Tests;assembly=WpfNT.Designer.Serialization.Tests";
        File.WriteAllText(Path.Combine(dir, "Sample.xaml"), $"<t:SampleData xmlns:t=\"{Ns}\" Title=\"From the sample file\"/>");
        string view = Path.Combine(dir, "View.xaml");
        File.WriteAllText(view, $$$"""
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                        xmlns:t="{{{Ns}}}" mc:Ignorable="d">
                <StackPanel.Resources>
                    <CollectionViewSource x:Key="items" d:DesignSource="{d:DesignInstance t:SampleData, CreateList=True, IsDesignTimeCreatable=True}"/>
                </StackPanel.Resources>
                <TextBox d:DataContext="{d:DesignData Source=Sample.xaml}" Text="{Binding Title}"/>
                <ListBox ItemsSource="{Binding Source={StaticResource items}}" DisplayMemberPath="Title"/>
            </StackPanel>
            """);
        (string text, int items, string[] diagnostics) = await ui.InvokeAsync(() =>
        {
            (_, LoadResult r) = XamlLoader.LoadFile(File.ReadAllBytes(view), view);
            UiThread.Flush();
            var root = (StackPanel)r.Root;
            return (((TextBox)root.Children[0]).Text, ((ListBox)root.Children[1]).Items.Count, r.Diagnostics.Select(d => d.Message).ToArray());
        });
        Directory.Delete(dir, recursive: true);
        Assert.Empty(diagnostics);
        Assert.Equal("From the sample file", text);
        Assert.Equal(2, items);
    }
}

/// <summary>Design-time data for <see cref="LoaderTests"/>.</summary>
public sealed class SampleData
{
    /// <summary>Gets or sets the title.</summary>
    public string Title { get; set; } = "Sample title";
}

/// <summary>A converter that casts its value to bool, as many do (throws on anything else).</summary>
public sealed class BoolCastingConverter : System.Windows.Data.IValueConverter
{
    /// <inheritdoc/>
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        (bool)value ? Visibility.Visible : Visibility.Collapsed;

    /// <inheritdoc/>
    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>A design-time type whose constructor fails.</summary>
public class LocalLabel : TextBlock
{
}

/// <summary>A project's design-time view model.</summary>
public sealed class LocalCustomer
{
    /// <summary>Gets the sample name.</summary>
    public string CustomerName { get; } = "Grace Hopper";
}

public sealed class Failing
{
    /// <summary>Initializes a new instance of the <see cref="Failing"/> class.</summary>
    public Failing() => throw new InvalidOperationException("No design data here.");
}
