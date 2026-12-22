// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Metadata;
using WpfNT.Designer.Extensibility.Model;

namespace WpfNT.Designer.Model.Tests;

/// <summary>
/// The built-in designers (WpfNT.Designer.Design) through the public API, on a live laid-out tree: placement on a
/// Canvas, in a Grid, in flow panels, defaults on drop, and the fault isolation of extension code.
/// </summary>
public sealed class BuiltInTests : IDisposable
{
    // Canvas 400x300: Button "b" at 20,30 80x24; TextBox "t" at 150,30 100x24; Grid "g" at 20,100 300x150 with
    // columns 100/200 and rows 50/100 (edges at x 20,120,320 and y 100,150,250); StackPanel "s" with two children.
    private const string Form = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300">
            <Button x:Name="b" Canvas.Left="20" Canvas.Top="30" Width="80" Height="24"/>
            <TextBox x:Name="t" Canvas.Left="150" Canvas.Top="30" Width="100" Height="24"/>
            <Grid x:Name="g" Canvas.Left="20" Canvas.Top="100" Width="300" Height="150">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="100"/>
                    <ColumnDefinition/>
                </Grid.ColumnDefinitions>
                <Grid.RowDefinitions>
                    <RowDefinition Height="50"/>
                    <RowDefinition/>
                </Grid.RowDefinitions>
                <TextBox x:Name="cell" Grid.Column="1" Grid.Row="1" HorizontalAlignment="Left" VerticalAlignment="Top" Width="100" Height="24"/>
            </Grid>
            <StackPanel x:Name="s" Canvas.Left="340" Canvas.Top="30" Width="50">
                <Button x:Name="one" Height="20"/>
                <Button x:Name="two" Height="20"/>
            </StackPanel>
        </Canvas>
        """;

    private readonly UiThread ui = UiThread.Start("Built-in designer tests");

    public void Dispose() => ui.Dispose();

    private Task<T> On<T>(Func<T> work) => ui.InvokeAsync(work);

    [Fact]
    public Task CanvasPlacementWritesLeftAndTop() => On(() =>
    {
        var doc = new LiveDocument(Form);
        CommandResult r = doc.Commands.Move([new Placement(doc.IndexOf("t"), new Rect(170.4, 61.6, 100, 24))], null);
        Assert.Contains("<TextBox x:Name=\"t\" Canvas.Left=\"170\" Canvas.Top=\"62\" Width=\"100\" Height=\"24\"/>", doc.Text, StringComparison.Ordinal);
        Assert.Equal("Move TextBox", r.Commit!.Description);
        Assert.Equal([doc.IndexOf("t")], r.Selection);
        return true;
    });

    [Fact]
    public Task GridPlacementPicksTheCellAndAMargin() => On(() =>
    {
        var doc = new LiveDocument(Form);
        CommandResult r = doc.Commands.Add(typeof(Button), doc.IndexOf("g"), new Rect(130, 160, 60, 20), new Size(75, 24));
        Assert.Contains(
            "<Button Content=\"Button\" Grid.Column=\"1\" Grid.Row=\"1\" Margin=\"10,10,0,0\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" Width=\"60\" Height=\"20\"/>",
            doc.Text,
            StringComparison.Ordinal);
        Assert.Single(r.Selection);
        return true;
    });

    [Fact]
    public Task GridPlacementBackToTheFirstCellRemovesRowAndColumn() => On(() =>
    {
        var doc = new LiveDocument(Form);
        doc.Commands.Move([new Placement(doc.IndexOf("cell"), new Rect(25, 105, 100, 24))], null);
        // Its 100 units now reach into the second column, so it spans it.
        Assert.Contains("<TextBox x:Name=\"cell\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" Width=\"100\" Height=\"24\" Grid.ColumnSpan=\"2\" Margin=\"5,5,0,0\"/>", doc.Text, StringComparison.Ordinal);
        return true;
    });

    [Fact]
    public Task FlowPanelsReorderOnMoveAndSizeOnResize() => On(() =>
    {
        var doc = new LiveDocument(Form);
        Assert.False(doc.Commands.IsFreeForm(doc.Model.FromName("s")!));
        // Dropping "one" below "two" reorders; nothing else changes.
        doc.Commands.Move([new Placement(doc.IndexOf("one"), new Rect(340, 55, 50, 20))], null); // centre 65 is past "two" (50..70)
        Assert.Contains("<Button x:Name=\"two\" Height=\"20\"/>\n        <Button x:Name=\"one\" Height=\"20\"/>", doc.Text, StringComparison.Ordinal);

        var resized = new LiveDocument(Form);
        resized.Commands.Resize([new Placement(resized.IndexOf("two"), new Rect(340, 50, 40, 30))]);
        Assert.Contains("<Button x:Name=\"two\" Height=\"30\" Width=\"40\"/>", resized.Text, StringComparison.Ordinal);
        return true;
    });

    [Fact]
    public Task ReparentingDropsTheOldPanelsAttachedProperties() => On(() =>
    {
        var doc = new LiveDocument(Form);
        doc.Commands.Move([new Placement(doc.IndexOf("b"), new Rect(345, 100, 80, 24))], doc.IndexOf("s"));
        Assert.Contains("<Button x:Name=\"two\" Height=\"20\"/>\n        <Button x:Name=\"b\" Width=\"80\" Height=\"24\"/>\n    </StackPanel>", doc.Text, StringComparison.Ordinal);
        return true;
    });

    [Fact]
    public Task SingleChildContainersTakeOneChild() => On(() =>
    {
        var doc = new LiveDocument("""
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Border x:Name="empty" Width="50" Height="50"/>
                <Border x:Name="full" Width="50" Height="50"><Button/></Border>
            </Canvas>
            """);
        Assert.True(doc.Commands.CanParent(doc.Model.FromName("empty")!, typeof(Button)));
        Assert.False(doc.Commands.CanParent(doc.Model.FromName("full")!, typeof(Button)));
        Assert.False(doc.Commands.CanParent(doc.Model.FromName("empty")!, typeof(string)));
        return true;
    });

    [Fact]
    public Task AThrowingExtensionFallsBackRevertsItsChangesAndIsDisabled() => On(() =>
    {
        var builder = new AttributeTableBuilder();
        builder.AddCustomAttributes(typeof(Canvas), new FeatureAttribute(typeof(ThrowingCanvasAdapter)));
        var doc = new LiveDocument(Form, features => features.AddTable(builder.CreateTable()));
        Assert.IsType<ThrowingCanvasAdapter>(doc.Features.Get<PlacementAdapter>(typeof(Canvas))[0]);

        for (int i = 1; i <= FeatureHost.FailureLimit; i++)
        {
            doc.Commands.Move([new Placement(doc.IndexOf("t"), new Rect(160 + i, 40, 100, 24))], null);
            // The built-in Canvas adapter placed it; the extension's half-done change was reverted.
            Assert.Contains($"<TextBox x:Name=\"t\" Canvas.Left=\"{160 + i}\" Canvas.Top=\"40\" Width=\"100\" Height=\"24\"/>", doc.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Tag=", doc.Text, StringComparison.Ordinal);
        }

        Assert.Equal(FeatureHost.FailureLimit, doc.Features.Failures.Count);
        FeatureFailure last = doc.Features.Failures[^1];
        Assert.True(last.Disabled);
        Assert.Contains(nameof(ThrowingCanvasAdapter), last.Provider, StringComparison.Ordinal);
        Assert.Contains(nameof(ThrowingCanvasAdapter.SetPosition), last.StackTrace, StringComparison.Ordinal);
        // Disabled for the session: the built-in is used directly from now on.
        Assert.IsType<WpfNT.Designer.Design.CanvasPlacementAdapter>(doc.Features.Get<PlacementAdapter>(typeof(Canvas))[0]);
        return true;
    });

    [Fact]
    public Task AFailingDefaultInitializerIsSkipped() => On(() =>
    {
        var builder = new AttributeTableBuilder();
        builder.AddCustomAttributes(typeof(Button), new FeatureAttribute(typeof(ThrowingInitializer)));
        var doc = new LiveDocument(Form, features => features.AddTable(builder.CreateTable()));
        doc.Commands.Add(typeof(Button), 0, new Rect(10, 280, 0, 0), new Size(75, 24));
        Assert.Contains("<Button Content=\"Button\" Canvas.Left=\"10\" Canvas.Top=\"280\" Width=\"75\" Height=\"24\"/>", doc.Text, StringComparison.Ordinal);
        Assert.Single(doc.Features.Failures);
        return true;
    });

    [Fact]
    public Task GridTracksMoveAndDeleteKeepTheRestOfTheSource() => On(() =>
    {
        // Phase 16m: rows 50 and * swap; "cell" (row 1) goes to row 0, then deleting row 0 keeps it in row 0.
        var doc = new LiveDocument(Form);
        ModelItem grid = doc.Model.FromName("g")!;
        using (ModelEditingScope scope = grid.BeginEdit("Move row"))
        {
            WpfNT.Designer.Design.GridTracks.Move(grid, rows: true, 1, -1);
            scope.Complete();
        }

        Assert.Equal(Form.ReplaceLineEndings("\n")
            .Replace("<RowDefinition Height=\"50\"/>\n            <RowDefinition/>", "<RowDefinition/>\n            <RowDefinition Height=\"50\"/>", StringComparison.Ordinal)
            .Replace(" Grid.Row=\"1\"", string.Empty, StringComparison.Ordinal), doc.Text);

        using (ModelEditingScope scope = grid.BeginEdit("Delete column"))
        {
            WpfNT.Designer.Design.GridTracks.Remove(grid, rows: false, 1);
            scope.Complete();
        }

        Assert.Contains("<TextBox x:Name=\"cell\" HorizontalAlignment=", doc.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("ColumnDefinition", doc.Text, StringComparison.Ordinal);
        return true;
    });

    [Fact]
    public Task GridTracksInsertRemoveAndResize() => On(() =>
    {
        var doc = new LiveDocument(Form);
        ModelItem grid = doc.Model.FromName("g")!;
        // Column 1 (star, x 120..320) split at x 220: both halves 100*. "cell" starts at 120, so it stays in column 1.
        using (ModelEditingScope scope = grid.BeginEdit("Add column"))
        {
            Assert.Equal(2, WpfNT.Designer.Design.GridTracks.Insert(grid, rows: false, 220));
            scope.Complete();
        }

        Assert.Contains("""
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="100"/>
                        <ColumnDefinition Width="100*"/>
                        <ColumnDefinition Width="100*"/>
                    </Grid.ColumnDefinitions>
            """.ReplaceLineEndings("\n"), doc.Text, StringComparison.Ordinal);
        Assert.True(doc.Text.Contains("<TextBox x:Name=\"cell\" Grid.Column=\"1\"", StringComparison.Ordinal), doc.Text);

        using (ModelEditingScope scope = grid.BeginEdit("Remove column"))
        {
            WpfNT.Designer.Design.GridTracks.Remove(grid, rows: false, 0);
            WpfNT.Designer.Design.GridTracks.Resize(grid, rows: true, 1, 80);
            scope.Complete();
        }

        // The removed column's children move to the previous one; "cell" was in column 1, now column 0.
        Assert.Contains("<TextBox x:Name=\"cell\" Grid.Row=\"1\" HorizontalAlignment=", doc.Text, StringComparison.Ordinal);
        Assert.Contains("<RowDefinition Height=\"80\"/>", doc.Text, StringComparison.Ordinal);

        // A Grid without definitions gets two tracks; a Grid left with one track loses its definitions.
        var plain = new LiveDocument(Form.Replace("<TextBox x:Name=\"t\"", "<Grid x:Name=\"p\" Width=\"100\" Height=\"40\"/>\n    <TextBox x:Name=\"t\"", StringComparison.Ordinal));
        ModelItem p = plain.Model.FromName("p")!;
        using (ModelEditingScope scope = p.BeginEdit("Add row"))
        {
            WpfNT.Designer.Design.GridTracks.Insert(p, rows: true, p.View!.Bounds.Top + 10);
            scope.Complete();
        }

        Assert.Contains("<RowDefinition Height=\"10*\"/>\n            <RowDefinition Height=\"30*\"/>", plain.Text, StringComparison.Ordinal);
        using (ModelEditingScope scope = p.BeginEdit("Remove row"))
        {
            WpfNT.Designer.Design.GridTracks.Remove(p, rows: true, 1);
            scope.Complete();
        }

        Assert.Empty(p.Properties["RowDefinitions"].Collection);
        return true;
    });

    // a move or nudge inside the same Grid keeps a stretched element stretched and its explicit Grid.Column="0";
    // only the margin changes. A resize across a gridline spans the next column.
    private const string Stretched = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Width="400" Height="200">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="2*"/>
                <ColumnDefinition Width="100"/>
            </Grid.ColumnDefinitions>
            <TextBlock x:Name="footer" Grid.Column="0" Margin="5" Text="Footer"/>
        </Grid>
        """;

    [Fact]
    public Task AMoveInsideTheGridKeepsAStretchedElementStretched() => On(() =>
    {
        var doc = new LiveDocument(Stretched);
        // Column 0 is 300 wide; the TextBlock fills it less its margin: 5,5 .. 295,195. Nudged 1 right and 1 down.
        doc.Commands.Move([new Placement(doc.IndexOf("footer"), new Rect(6, 6, 290, 190))], null);
        Assert.Contains("<TextBlock x:Name=\"footer\" Grid.Column=\"0\" Margin=\"6,6,4,4\" Text=\"Footer\"/>", doc.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Width=\"290\"", doc.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("HorizontalAlignment", doc.Text, StringComparison.Ordinal);

        var resized = new LiveDocument(Stretched);
        resized.Commands.Resize([new Placement(resized.IndexOf("footer"), new Rect(5, 5, 340, 190))]);
        Assert.Contains("<TextBlock x:Name=\"footer\" Grid.Column=\"0\" Margin=\"5,5,55,5\" Text=\"Footer\" Grid.ColumnSpan=\"2\"/>", resized.Text, StringComparison.Ordinal);
        return true;
    });

    // dragging the gridline between a star column and a pixel column keeps the star column a star; the pixel
    // column gives or takes the space.
    [Fact]
    public Task ResizingAStarTrackBeforeAPixelTrackKeepsTheStar() => On(() =>
    {
        var doc = new LiveDocument(Stretched);
        ModelItem grid = doc.Model.FromName("footer")!.Parent!;
        using (ModelEditingScope scope = grid.BeginEdit("Resize column"))
        {
            WpfNT.Designer.Design.GridTracks.Resize(grid, rows: false, 0, 200);
            scope.Complete();
        }

        Assert.Contains("<ColumnDefinition Width=\"2*\"/>\n        <ColumnDefinition Width=\"200\"/>", doc.Text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        return true;
    });

    // a column added by clicking the rail inside an element that crosses the click spans the new column too.
    [Fact]
    public Task AddingATrackThroughAnElementSpansIt() => On(() =>
    {
        var doc = new LiveDocument(Stretched);
        ModelItem grid = doc.Model.FromName("footer")!.Parent!;
        using (ModelEditingScope scope = grid.BeginEdit("Add column"))
        {
            Assert.Equal(1, WpfNT.Designer.Design.GridTracks.Insert(grid, rows: false, 150));
            scope.Complete();
        }

        Assert.Contains("<ColumnDefinition Width=\"150*\"/>\n        <ColumnDefinition Width=\"150*\"/>\n        <ColumnDefinition Width=\"100\"/>", doc.Text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("Grid.ColumnSpan=\"2\"", doc.Text, StringComparison.Ordinal);
        return true;
    });

    // TabControl, GroupBox and Expander are dropped as Visual Studio drops them.
    [Fact]
    public Task HeaderedControlsAreDroppedWithHeadersAndAGrid() => On(() =>
    {
        var doc = new LiveDocument(Form);
        doc.Commands.Add(typeof(TabControl), 0, new Rect(10, 260, 200, 30), new Size(200, 140));
        string text = doc.Text.ReplaceLineEndings("\n");
        Assert.Equal(2, text.Split("<TabItem Header=\"TabItem\">").Length - 1);
        Assert.Contains("<Grid Background=\"#FFE5E5E5\"/>", text, StringComparison.Ordinal);

        var boxes = new LiveDocument(Form);
        boxes.Commands.Add(typeof(GroupBox), 0, new Rect(10, 260, 100, 30), new Size(140, 100));
        boxes.Commands.Add(typeof(Expander), 0, new Rect(200, 260, 100, 30), new Size(140, 100));
        Assert.Contains("<GroupBox Header=\"GroupBox\"", boxes.Text, StringComparison.Ordinal);
        Assert.Contains("<Expander Header=\"Expander\" IsExpanded=\"True\"", boxes.Text, StringComparison.Ordinal);
        Assert.Equal(2, boxes.Text.Split("<Grid/>").Length - 1);
        return true;
    });

    [Fact]
    public Task AVendorsDefaultInitializerRunsOnDrop() => On(() =>
    {
        var doc = new LiveDocument(
            Form.Replace("xmlns:x=", "xmlns:v=\"clr-namespace:Vendor;assembly=Vendor.Gauge\"\n        xmlns:x=", StringComparison.Ordinal),
            features => features.AddAssembly(typeof(Vendor.Design.GaugeMetadata).Assembly));
        doc.Commands.Add(typeof(Vendor.Gauge), 0, new Rect(10, 270, 0, 0), new Size(120, 16));
        Assert.Contains("<v:Gauge Value=\"50\" Maximum=\"100\" Canvas.Left=\"10\" Canvas.Top=\"270\" Width=\"120\" Height=\"16\"/>", doc.Text, StringComparison.Ordinal);
        Assert.Empty(doc.Features.Failures);
        return true;
    });

    // items controls take dropped elements as items, as in Visual Studio; a TabControl only TabItems.
    [Fact]
    public Task ItemsControlsTakeDroppedElementsAsItems() => On(() =>
    {
        var doc = new LiveDocument("""
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <ListBox x:Name="list" Height="80"/>
                <ListBox x:Name="bound" ItemsSource="{Binding Items}"/>
                <Menu x:Name="menu"/>
                <ToolBar x:Name="tools"/>
                <TabControl x:Name="tabs"/>
            </StackPanel>
            """);
        ModelItem Named(string name) => doc.Model.FromName(name)!;
        Assert.True(doc.Commands.CanParent(Named("list"), typeof(Button)));
        Assert.True(doc.Commands.CanParent(Named("menu"), typeof(MenuItem)));
        Assert.True(doc.Commands.CanParent(Named("tools"), typeof(Button)));
        Assert.False(doc.Commands.CanParent(Named("bound"), typeof(Button)));
        Assert.False(doc.Commands.CanParent(Named("tabs"), typeof(Button)));
        Assert.True(doc.Commands.CanParent(Named("tabs"), typeof(TabItem)));

        doc.Commands.Add(typeof(Button), doc.IndexOf("list"), new Rect(10, 10, 0, 0), new Size(75, 24));
        Assert.Matches("<ListBox x:Name=\"list\" Height=\"80\">\\s*<Button [^>]*/>\\s*</ListBox>", doc.Text);
        return true;
    });

    // a project control keeps its constructor's defaults; WPF NT's initializer of its base class does not run.
    [Fact]
    public Task AProjectControlDoesNotGetItsBuiltInBaseClassesDefaults() => On(() =>
    {
        var doc = new LiveDocument(Form);
        doc.Commands.Add(typeof(ProjectBadge), 0, new Rect(10, 270, 0, 0), new Size(120, 40), null, place: true, AddSizing.Auto);
        string line = doc.Text.Split('\n').Single(l => l.Contains(":ProjectBadge", StringComparison.Ordinal)).Trim();
        Assert.DoesNotContain("BorderBrush", line, StringComparison.Ordinal);
        Assert.DoesNotContain("BorderThickness", line, StringComparison.Ordinal);
        Assert.DoesNotContain("Width", line, StringComparison.Ordinal);
        Assert.Contains("Canvas.Left=\"10\" Canvas.Top=\"270\"", line, StringComparison.Ordinal);

        // A WPF NT Border still gets them.
        doc.Commands.Add(typeof(Border), 0, new Rect(10, 330, 0, 0), new Size(100, 100));
        Assert.Contains("<Border BorderBrush=\"Black\" BorderThickness=\"1\"", doc.Text, StringComparison.Ordinal);
        return true;
    });

    // Phase 16r: Edit Additional Templates is a built-in context menu provider whose entries are the designer's own
    // commands; it names the same properties as the server's DesignCommands.AdditionalTemplates.
    [Theory]
    [InlineData(typeof(ListBox))]
    [InlineData(typeof(TabControl))]
    [InlineData(typeof(Expander))]
    [InlineData(typeof(MenuItem))]
    [InlineData(typeof(Button))]
    [InlineData(typeof(Grid))]
    public void TheAdditionalTemplatesMenuNamesTheServersTemplateProperties(Type type) =>
        Assert.Equal(DesignCommands.AdditionalTemplates(type), WpfNT.Designer.Design.AdditionalTemplatesMenu.PropertiesOf(type));

    [Fact]
    public Task TheAdditionalTemplatesMenuIsBuiltInAndDisabledWithoutTemplates() => On(() =>
    {
        var doc = new LiveDocument(Form.Replace("<Button x:Name=\"one\" Height=\"20\"/>", "<ListBox x:Name=\"one\" Height=\"20\"/>", StringComparison.Ordinal));
        string Describe(MenuAction a, string indent = "") =>
            $"{indent}{a.Title}{(a.Enabled ? string.Empty : " (disabled)")}{(a.DesignerCommand is null ? string.Empty : " -> " + a.DesignerCommand)}"
            + string.Concat(a.Children.Select(c => "\n" + Describe(c, indent + "  ")));
        string MenuOf(params string[] names)
        {
            ModelItem[] items = [.. names.Select(n => doc.Model.FromName(n)!)];
            return string.Join("\n", doc.Features.Get<ContextMenuProvider>(items[0].ItemType).SelectMany(p => p.GetItems(items)).Select(a => Describe(a)));
        }

        Assert.Equal("Edit Additional Templates (disabled)", MenuOf("b"));
        Assert.Equal("Edit Additional Templates (disabled)", MenuOf("one", "b"));
        Assert.Equal(
            """
            Edit Additional Templates
              Edit Generated Items (ItemTemplate)
                Edit Current -> additional:ItemTemplate:current
                Edit a Copy… -> additional:ItemTemplate:copy
                Create Empty… -> additional:ItemTemplate:empty
              Edit Generated Item Container (ItemContainerStyle)
                Edit Current -> additional:ItemContainerStyle:current
                Edit a Copy… -> additional:ItemContainerStyle:copy
                Create Empty… -> additional:ItemContainerStyle:empty
              Edit Layout of Items (ItemsPanel)
                Edit Current -> additional:ItemsPanel:current
                Edit a Copy… -> additional:ItemsPanel:copy
                Create Empty… -> additional:ItemsPanel:empty
            """.ReplaceLineEndings("\n"),
            MenuOf("one"));
        return true;
    });

    [Fact]
    public void DesignAssembliesAreFoundNextToTheRuntimeAssemblyOrInThePackage()
    {
        string root = Directory.CreateTempSubdirectory("designer-locate-").FullName;
        try
        {
            string bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
            File.WriteAllText(Path.Combine(bin, "Local.dll"), string.Empty);
            File.WriteAllText(Path.Combine(bin, "Local.Design.dll"), string.Empty);
            string lib = Directory.CreateDirectory(Path.Combine(root, "pkg", "lib", "net10.0")).FullName;
            File.WriteAllText(Path.Combine(lib, "Vendor.dll"), string.Empty);
            string design = Directory.CreateDirectory(Path.Combine(root, "pkg", "design")).FullName;
            File.WriteAllText(Path.Combine(design, "Vendor.Design.dll"), string.Empty);
            File.WriteAllText(Path.Combine(bin, "Plain.dll"), string.Empty);

            IReadOnlyList<string> found = DesignAssemblyLocator.Find(
                [Path.Combine(bin, "Local.dll"), Path.Combine(lib, "Vendor.dll"), Path.Combine(bin, "Plain.dll"), Path.Combine(bin, "Local.Design.dll")]);
            Assert.Equal([Path.Combine(bin, "Local.Design.dll"), Path.Combine(design, "Vendor.Design.dll")], found);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Starts a change, then throws: the change must be reverted and the built-in used.</summary>
    public sealed class ThrowingCanvasAdapter : PlacementAdapter
    {
        public override bool IsFreeForm => true;

        public override void SetPosition(ModelItem panel, PlacementRequest request)
        {
            request.Item.Properties["Tag"].SetValue("half done");
            throw new InvalidOperationException("Vendor bug");
        }
    }

    /// <summary>A default initializer that fails.</summary>
    public sealed class ThrowingInitializer : DefaultInitializer
    {
        public override void InitializeDefaults(ModelItem item) => throw new InvalidOperationException("Vendor bug");
    }

    // Visual Studio parity (NT-1, NT-3, NT-11): a move or nudge changes only the margin, so a resource or binding
    // size stays; a handle writes only the dimension it drags; unrelated property elements stay.
    private const string Sized = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              xmlns:sys="clr-namespace:System;assembly=System.Runtime"
              Width="400" Height="200">
            <Grid.Resources>
                <sys:Double x:Key="W">80</sys:Double>
                <sys:Double x:Key="H">30</sys:Double>
            </Grid.Resources>
            <Button x:Name="r" Content="B" Width="{StaticResource W}" Height="{StaticResource H}" HorizontalAlignment="Left" VerticalAlignment="Top" Margin="20,80,0,0"/>
            <Button x:Name="a" Content="A" Width="75" HorizontalAlignment="Left" VerticalAlignment="Top" Margin="20,20,0,0"/>
            <Button x:Name="p" Content="P" Width="75" HorizontalAlignment="Left" VerticalAlignment="Top">
                <Button.Margin>200,20,0,0</Button.Margin>
                <Grid.Row>0</Grid.Row>
            </Button>
        </Grid>
        """;

    [Fact]
    public Task AMoveKeepsAResourceSize() => On(() =>
    {
        var doc = new LiveDocument(Sized);
        doc.Commands.NudgeMargin([doc.IndexOf("r")], 1, 0);
        Assert.Contains("Width=\"{StaticResource W}\" Height=\"{StaticResource H}\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" Margin=\"21,80,0,0\"/>", doc.Text, StringComparison.Ordinal);

        var moved = new LiveDocument(Sized);
        moved.Commands.Move([new Placement(moved.IndexOf("r"), new Rect(40, 90, 80, 30))], null);
        Assert.Contains("Width=\"{StaticResource W}\" Height=\"{StaticResource H}\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" Margin=\"40,90,0,0\"/>", moved.Text, StringComparison.Ordinal);
        return true;
    });

    [Fact]
    public Task TheRightHandleWritesOnlyTheWidth() => On(() =>
    {
        var doc = new LiveDocument(Sized);
        Rect bounds = doc.Model.FromName("a")!.View!.Bounds;
        doc.Commands.Resize([new Placement(doc.IndexOf("a"), new Rect(bounds.X, bounds.Y, 115, bounds.Height))]);
        Assert.Contains("<Button x:Name=\"a\" Content=\"A\" Width=\"115\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" Margin=\"20,20,0,0\"/>", doc.Text, StringComparison.Ordinal);
        return true;
    });

    [Fact]
    public Task AMoveKeepsAnUnrelatedPropertyElement() => On(() =>
    {
        var doc = new LiveDocument(Sized);
        Rect bounds = doc.Model.FromName("p")!.View!.Bounds;
        doc.Commands.Move([new Placement(doc.IndexOf("p"), new Rect(bounds.X + 10, bounds.Y, bounds.Width, bounds.Height))], null);
        Assert.Contains("<Grid.Row>0</Grid.Row>", doc.Text, StringComparison.Ordinal);
        Assert.Contains("210,20,0,0", doc.Text, StringComparison.Ordinal);
        return true;
    });

    // NT-9: Group Into and Ungroup move the elements' text as is: attributes stay in place, only the margin changes,
    // and an element that sized to its content gets no measured size. NT-8: a pasted copy of a stretched element stays
    // stretched, offset by its margin.
    private const string Loose = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Width="400" Height="300">
            <Button x:Name="b" Content="Button" Width="75" Margin="40,60,0,0" HorizontalAlignment="Left" VerticalAlignment="Top"/>
            <CheckBox x:Name="c" Content="CheckBox" Margin="60,110,0,0" HorizontalAlignment="Left" VerticalAlignment="Top"/>
            <TextBox x:Name="t" Text="x" Margin="20,20,20,0" VerticalAlignment="Top"/>
        </Grid>
        """;

    [Fact]
    public Task GroupAndUngroupKeepTheElementsText() => On(() =>
    {
        var doc = new LiveDocument(Loose);
        // The group's size is the elements' union, which depends on the system's fonts (the CheckBox sizes to its text).
        Rect union = Rect.Union(doc.Model.FromName("b")!.View!.Bounds, doc.Model.FromName("c")!.View!.Bounds);
        string size = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Width=\"{Math.Round(union.Width)}\" Height=\"{Math.Round(union.Height)}\"");
        doc.Commands.Group([doc.IndexOf("b"), doc.IndexOf("c")], typeof(Grid));
        string text = doc.Text.ReplaceLineEndings("\n");
        Assert.Contains($"""
                <Grid Margin="40,60,0,0" HorizontalAlignment="Left" VerticalAlignment="Top" {size}>
                    <Button x:Name="b" Content="Button" Width="75" HorizontalAlignment="Left" VerticalAlignment="Top"/>
                    <CheckBox x:Name="c" Content="CheckBox" Margin="20,50,0,0" HorizontalAlignment="Left" VerticalAlignment="Top"/>
                </Grid>
            """.ReplaceLineEndings("\n"), text, StringComparison.Ordinal);

        var grouped = new LiveDocument("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  Width="400" Height="300">
                <Grid x:Name="g" Margin="40,60,0,0" HorizontalAlignment="Left" VerticalAlignment="Top" Width="100" Height="80">
                    <Button x:Name="b" Content="Button" Width="75" HorizontalAlignment="Left" VerticalAlignment="Top"/>
                    <CheckBox x:Name="c" Content="CheckBox" Margin="20,50,0,0" HorizontalAlignment="Left" VerticalAlignment="Top"/>
                </Grid>
            </Grid>
            """);
        grouped.Commands.Ungroup(grouped.IndexOf("g"));
        Assert.Contains("<Button x:Name=\"b\" Content=\"Button\" Width=\"75\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" Margin=\"40,60,0,0\"/>", grouped.Text, StringComparison.Ordinal);
        Assert.Contains("<CheckBox x:Name=\"c\" Content=\"CheckBox\" Margin=\"60,110,0,0\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\"/>", grouped.Text, StringComparison.Ordinal);
        return true;
    });

    [Fact]
    public Task APastedStretchedElementStaysStretched() => On(() =>
    {
        var doc = new LiveDocument(Loose);
        Rect bounds = doc.Model.FromName("t")!.View!.Bounds;
        doc.Commands.Paste([("<TextBox x:Name=\"t\" Text=\"x\" Margin=\"20,20,20,0\" VerticalAlignment=\"Top\"/>", bounds)], 0);
        Assert.Contains("<TextBox x:Name=\"t1\" Text=\"x\" Margin=\"30,30,10,0\" VerticalAlignment=\"Top\"/>", doc.Text, StringComparison.Ordinal);
        return true;
    });

    // NT-2: adding a column keeps every child where it is: a child that moves into the new column has its margin
    // rebased to that column, a right-aligned child that stays has its right margin rebased to the new gridline.
    [Fact]
    public Task AddingAColumnKeepsChildrenInPlace() => On(() =>
    {
        var doc = new LiveDocument("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  Width="800" Height="200">
                <Button x:Name="moved" Content="M" Width="75" HorizontalAlignment="Left" VerticalAlignment="Top" Margin="300,20,0,0"/>
                <Button x:Name="right" Content="R" Width="75" HorizontalAlignment="Right" VerticalAlignment="Top" Margin="0,60,600,0"/>
                <Button x:Name="across" Content="X" Width="100" HorizontalAlignment="Left" VerticalAlignment="Top" Margin="200,100,0,0"/>
            </Grid>
            """);
        ModelItem grid = doc.Model.Root!;
        using (ModelEditingScope scope = grid.BeginEdit("Add column"))
        {
            Assert.Equal(1, WpfNT.Designer.Design.GridTracks.Insert(grid, rows: false, grid.View!.Bounds.Left + 250));
            scope.Complete();
        }

        string text = doc.Text;
        Assert.Contains("<Button x:Name=\"moved\" Content=\"M\" Width=\"75\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" Margin=\"50,20,0,0\" Grid.Column=\"1\"/>", text, StringComparison.Ordinal);
        Assert.Contains("<Button x:Name=\"right\" Content=\"R\" Width=\"75\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\" Margin=\"0,60,50,0\"/>", text, StringComparison.Ordinal);
        Assert.Contains("Margin=\"200,100,0,0\" Grid.ColumnSpan=\"2\"/>", text, StringComparison.Ordinal);
        return true;
    });
}

/// <summary>The Items editor's new items: the container a WPF control of each kind takes, with its text property.</summary>
public sealed class ItemsEditorTypeTests
{
    [Theory]
    [InlineData(typeof(ListBox), typeof(ListBoxItem), "Content")]
    [InlineData(typeof(ComboBox), typeof(ComboBoxItem), "Content")]
    [InlineData(typeof(TabControl), typeof(TabItem), "Header")]
    [InlineData(typeof(Menu), typeof(MenuItem), "Header")]
    [InlineData(typeof(MenuItem), typeof(MenuItem), "Header")]
    [InlineData(typeof(ContextMenu), typeof(MenuItem), "Header")]
    [InlineData(typeof(TreeView), typeof(TreeViewItem), "Header")]
    [InlineData(typeof(TreeViewItem), typeof(TreeViewItem), "Header")]
    [InlineData(typeof(System.Windows.Controls.Primitives.StatusBar), typeof(System.Windows.Controls.Primitives.StatusBarItem), "Content")]
    [InlineData(typeof(ToolBar), typeof(Button), "Content")]
    [InlineData(typeof(ItemsControl), typeof(ContentControl), "Content")]
    public void NewItemsGetTheOwnersContainer(Type owner, Type item, string text)
    {
        Assert.Equal(item, WpfNT.Designer.Design.ItemsCollectionEditor.ItemType(owner));
        Assert.Equal(text, WpfNT.Designer.Design.ItemsCollectionEditor.HeaderProperty(owner));
    }
}

/// <summary>A project control derived from a WPF NT control, with its own defaults.</summary>
public sealed class ProjectBadge : Border
{
    /// <summary>Initializes a new instance of the <see cref="ProjectBadge"/> class.</summary>
    public ProjectBadge()
    {
        Width = 160;
        Height = 80;
        BorderThickness = new Thickness(2);
    }
}
