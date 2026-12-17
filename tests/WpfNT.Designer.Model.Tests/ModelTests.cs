// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using WpfNT.Designer.Extensibility;
using WpfNT.Designer.Extensibility.Model;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model.Tests;

/// <summary>The XAML-backed model: items, properties, content, scopes and identity across edits.</summary>
public sealed class ModelTests
{
    private const string Form = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="600" Height="400">
            <Button x:Name="ok" Canvas.Left="20" Canvas.Top="100" Content="OK"/>
            <StackPanel x:Name="stack">
                <TextBlock Text="One"/>
                <TextBlock Text="Two"/>
            </StackPanel>
            <Grid x:Name="grid">
                <Grid.RowDefinitions>
                    <RowDefinition/>
                </Grid.RowDefinitions>
            </Grid>
        </Canvas>
        """;

    private static (XamlModelService Model, List<ModelCommit> Commits) Create(string text = Form, Action<ModelItem>? init = null)
    {
        var model = new XamlModelService(XamlDocument.Parse(text.ReplaceLineEndings("\n")), new EditingContext(), initializeDefaults: init);
        var commits = new List<ModelCommit>();
        model.Committed += commits.Add;
        return (model, commits);
    }

    [Fact]
    public void AControlOfAnotherNamespaceDeclaresItOnTheRoot()
    {
        (XamlModelService model, _) = Create();
        ModelItem stack = model.Root.Content.Single(i => i.Name == "stack");
        stack.Content.Add(ModelFactory.CreateItem(model.Context, typeof(TestBadge)));
        stack.Content.Add(ModelFactory.CreateItem(model.Context, typeof(TestBadge)));
        string text = model.Document.Text;
        string ns = $"xmlns:local=\"clr-namespace:{typeof(TestBadge).Namespace};assembly={typeof(TestBadge).Assembly.GetName().Name}\"";
        Assert.Contains(ns, text, StringComparison.Ordinal);
        Assert.Equal(1, text.Split(ns).Length - 1);
        Assert.Equal(2, text.Split("<local:TestBadge/>").Length - 1);
        string expected = Form.ReplaceLineEndings("\n")
            .Replace("xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n", "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n        " + ns + "\n", StringComparison.Ordinal)
            .Replace("<TextBlock Text=\"Two\"/>\n", "<TextBlock Text=\"Two\"/>\n        <local:TestBadge/>\n        <local:TestBadge/>\n", StringComparison.Ordinal);
        Assert.Equal(expected, text);
    }

    [Fact]
    public void ItemsExposeTypeNameParentAndContent()
    {
        var (model, _) = Create();
        ModelItem root = model.Root;
        Assert.Equal(typeof(Canvas), root.ItemType);
        Assert.Null(root.Parent);
        Assert.Equal(["ok", "stack", "grid"], root.Content.Select(c => c.Name));
        ModelItem ok = model.FromName("ok")!;
        Assert.Equal(typeof(Button), ok.ItemType);
        Assert.Same(root, ok.Parent);
        Assert.Equal(2, model.FromName("stack")!.Content.Count);
        // Property elements are not content.
        Assert.Empty(model.FromName("grid")!.Content);
        Assert.Same(ok, model.FromName("ok"));
    }

    [Fact]
    public void PropertiesReadAndWriteAttributesIncludingAttachedOnes()
    {
        var (model, commits) = Create();
        ModelItem ok = model.FromName("ok")!;
        Assert.Equal("20", ok.Properties[typeof(Canvas), "Left"].SourceText);
        Assert.True(ok.Properties["Content"].IsSet);
        Assert.False(ok.Properties["Width"].IsSet);
        Assert.Contains(ok.Properties, p => p.Identifier == PropertyIdentifier.Attached(typeof(Canvas), "Top"));

        ok.Properties["Width"].SetValue(75.0);
        ok.Properties[typeof(Canvas), "Left"].SetValue(30);
        ok.Properties["Content"].ClearValue();
        Assert.Contains("<Button x:Name=\"ok\" Canvas.Left=\"30\" Canvas.Top=\"100\" Width=\"75\"/>", model.Document.Text, StringComparison.Ordinal);
        // Outside a scope every change is its own undo step.
        Assert.Equal(3, commits.Count);

        // Values without a XAML spelling of their own use their type converter in the invariant culture.
        ok.Properties["Margin"].SetValue(new Thickness(1, 2, 3.5, 4));
        Assert.Equal("1,2,3.5,4", ok.Properties["Margin"].SourceText);
    }

    [Fact]
    public void ValuesAreReadTyped()
    {
        var (model, _) = Create();
        ModelItem ok = model.FromName("ok")!;
        Assert.Equal(typeof(double), ok.Properties[typeof(Canvas), "Left"].PropertyType);
        Assert.Equal(typeof(Thickness), ok.Properties["Margin"].PropertyType);
        Assert.Null(ok.Properties["NoSuchProperty"].PropertyType);
        Assert.Equal(20.0, ok.Properties[typeof(Canvas), "Left"].Value);
        Assert.Equal("OK", ok.Properties["Content"].Value);
        ok.Properties["Margin"].SetValue("1,2");
        Assert.Equal(new Thickness(1, 2, 1, 2), ok.Properties["Margin"].Value);
        ok.Properties["HorizontalAlignment"].SetValue("Center");
        Assert.Equal(HorizontalAlignment.Center, ok.Properties["HorizontalAlignment"].Value);
        ok.Properties["Width"].SetValue("{Binding W}");
        Assert.Equal("{Binding W}", ok.Properties["Width"].Value);
        Assert.Null(ok.Properties["Height"].Value);

        // A collection property's one item is not its value; an object written as a property element is, and so is
        // the content property written as text.
        ModelProperty rows = model.FromName("grid")!.Properties["RowDefinitions"];
        Assert.True(rows.IsSet);
        Assert.Null(rows.Value);
        var (other, _) = Create(Form.Replace(
            "<Button x:Name=\"ok\" Canvas.Left=\"20\" Canvas.Top=\"100\" Content=\"OK\"/>",
            "<Button x:Name=\"hello\"> Hello &amp; welcome <Button.Background><SolidColorBrush Color=\"Red\"/></Button.Background></Button>",
            StringComparison.Ordinal));
        ModelItem hello = other.FromName("hello")!;
        Assert.Equal(typeof(System.Windows.Media.SolidColorBrush), Assert.IsAssignableFrom<ModelItem>(hello.Properties["Background"].Value).ItemType);
        var (text, _) = Create(Form.Replace("Content=\"OK\"/>", "> Hello &amp; welcome </Button>", StringComparison.Ordinal));
        Assert.Equal("Hello & welcome", text.FromName("ok")!.Properties["Content"].Value);
    }

    [Fact]
    public void AScopeIsOneCommitAndRevertRestoresTextAndItems()
    {
        var (model, commits) = Create();
        string original = model.Document.Text;
        ModelItem ok = model.FromName("ok")!;
        using (ModelEditingScope scope = ok.BeginEdit("Move"))
        {
            ok.Properties[typeof(Canvas), "Left"].SetValue(40);
            ok.Properties[typeof(Canvas), "Top"].SetValue(50);
            scope.Complete();
        }

        Assert.Single(commits);
        Assert.Equal("Move", commits[0].Description);
        Assert.Equal(original, commits[0].Before);

        string afterMove = model.Document.Text;
        using (ok.BeginEdit("Discarded"))
        {
            model.Root.Content.Remove(model.FromName("stack")!);
            ok.Properties["Width"].SetValue(10);
        }

        Assert.Equal(afterMove, model.Document.Text);
        Assert.Single(commits);
        Assert.True(ok.IsValid);
        Assert.Equal("40", ok.Properties[typeof(Canvas), "Left"].SourceText);
        Assert.Equal(2, model.FromName("stack")!.Content.Count);
    }

    [Fact]
    public void ItemsKeepTheirIdentityAcrossEditsBeforeThem()
    {
        var (model, _) = Create();
        ModelItem stack = model.FromName("stack")!;
        ModelItem two = stack.Content[1];
        model.FromName("ok")!.Properties["ToolTip"].SetValue("A much longer attribute that shifts every later offset");
        Assert.True(two.IsValid);
        Assert.Equal("Two", two.Properties["Text"].SourceText);
        two.Properties["Text"].SetValue("2");
        Assert.Contains("<TextBlock Text=\"2\"/>", model.Document.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void RemovedItemsBecomeInvalid()
    {
        var (model, _) = Create();
        ModelItem ok = model.FromName("ok")!;
        Assert.True(model.Root.Content.Remove(ok));
        Assert.False(ok.IsValid);
        Assert.DoesNotContain("x:Name=\"ok\"", model.Document.Text, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => ok.Properties["Width"].SetValue(1));
    }

    [Fact]
    public void MovingAnItemKeepsItsIdentityAndText()
    {
        var (model, _) = Create();
        ModelItem ok = model.FromName("ok")!;
        ModelItem stack = model.FromName("stack")!;
        stack.Content.Insert(1, ok);
        Assert.True(ok.IsValid);
        Assert.Same(stack, ok.Parent);
        Assert.Equal(["One", null, "Two"], stack.Content.Select(c => c.Properties["Text"].SourceText));
        Assert.Equal(1, stack.Content.IndexOf(ok));
        Assert.DoesNotContain("__designer_model", model.Document.Text, StringComparison.Ordinal);
        ok.Properties[typeof(Canvas), "Left"].ClearValue();
        Assert.Contains("<Button x:Name=\"ok\" Canvas.Top=\"100\" Content=\"OK\"/>", model.Document.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void NewItemsAreInsertedWithTheirPropertiesAndDefaults()
    {
        var (model, commits) = Create(init: item => item.Properties["Content"].SetValue("Button"));
        ModelItem button = ModelFactory.CreateItem(model.Context, typeof(Button), CreateOptions.InitializeDefaults);
        Assert.True(button.IsValid);
        Assert.Null(button.Parent);
        button.Properties["Width"].SetValue(75);
        ModelItem stack = model.FromName("stack")!;
        using (ModelEditingScope scope = stack.BeginEdit("Add Button"))
        {
            stack.Content.Add(button);
            scope.Complete();
        }

        Assert.Single(commits);
        Assert.Same(stack, button.Parent);
        Assert.Contains("<TextBlock Text=\"Two\"/>\n        <Button Width=\"75\" Content=\"Button\"/>\n    </StackPanel>", model.Document.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("__designer_model", model.Document.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void PropertyElementCollectionsAreCreatedOnFirstInsert()
    {
        var (model, commits) = Create();
        ModelItem stack = model.FromName("stack")!;
        ModelItemCollection resources = stack.Properties["Resources"].Collection;
        Assert.Empty(resources);

        ModelItem grid = model.FromName("grid")!;
        ModelItemCollection rows = grid.Properties["RowDefinitions"].Collection;
        Assert.Single(rows);
        ModelItemCollection columns = grid.Properties["ColumnDefinitions"].Collection;
        Assert.Empty(columns);

        using (ModelEditingScope scope = grid.BeginEdit("Add columns"))
        {
            ModelItem first = ModelFactory.CreateItem(model.Context, typeof(ColumnDefinition));
            first.Properties["Width"].SetValue("100");
            columns.Add(first);
            columns.Add(ModelFactory.CreateItem(model.Context, typeof(ColumnDefinition)));
            rows.Add(ModelFactory.CreateItem(model.Context, typeof(RowDefinition)));
            scope.Complete();
        }

        Assert.Single(commits);
        Assert.Contains("""
                <Grid x:Name="grid">
                    <Grid.RowDefinitions>
                        <RowDefinition/>
                        <RowDefinition/>
                    </Grid.RowDefinitions>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="100"/>
                        <ColumnDefinition/>
                    </Grid.ColumnDefinitions>
                </Grid>
            """.ReplaceLineEndings("\n"), model.Document.Text, StringComparison.Ordinal);
        Assert.Equal(2, columns.Count);
        Assert.Equal("100", columns[0].Properties["Width"].SourceText);
        Assert.Equal(typeof(ColumnDefinition), columns[1].ItemType);

        // Remove and move inside the collection.
        Assert.True(columns.Remove(columns[0]));
        Assert.Single(columns);
        rows.Insert(0, rows[1]);
        Assert.Equal(2, rows.Count);
        Assert.DoesNotContain("__designer_model", model.Document.Text, StringComparison.Ordinal);
        // Content is not affected; the property element goes with its last item.
        Assert.Empty(grid.Content);
        Assert.True(columns.Remove(columns[0]));
        Assert.DoesNotContain("Grid.ColumnDefinitions", model.Document.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ContextPublishesTheModelServiceAndSelection()
    {
        var (model, _) = Create();
        Assert.Same(model, model.Context.Services.GetRequiredService<ModelService>());
        Selection changed = new();
        model.Context.Items.Subscribe<Selection>(s => changed = s);
        model.Context.Items.SetValue(new Selection([model.FromName("ok")!]));
        Assert.Equal("ok", changed.PrimarySelection!.Name);
        Assert.Equal("ok", model.Context.Items.GetValue<Selection>().PrimarySelection!.Name);
    }

    // Phase 16r: the designer publishes the selection (selection/set), the tool (toolbox picks) and the view through
    // these setters; the surface host calls them with the server's state (HostDesign.SetSelection, SetTool, ShowViewport).
    [Fact]
    public void ASubscriberSeesTheSelectionFromSelectionSetAndAToolboxPickSetsTheTool()
    {
        var (model, _) = Create();
        int ok = ((XamlModelItem)model.FromName("ok")!).Element.Index;
        int stack = ((XamlModelItem)model.FromName("stack")!).Element.Index;
        var seen = new List<string>();
        model.Context.Items.Subscribe<Selection>(s => seen.Add("selection " + string.Join(",", s.SelectedObjects.Select(i => i.Name))));
        model.Context.Items.Subscribe<Tool>(t => seen.Add("tool " + (t.CreationToolboxItemId ?? "pointer")));
        model.Context.Items.Subscribe<DesignView>(v => seen.Add($"view {v.Zoom} {v.VisibleArea} {v.TemplateScope?.Name ?? "-"}"));

        Assert.True(model.SetSelection([stack, ok]));
        Assert.False(model.SetSelection([stack, ok])); // the same selection again: no call
        Assert.True(model.SetSelection([]));
        Assert.True(model.SetTool("wpf:Button"));
        Assert.False(model.SetTool("wpf:Button"));
        Assert.True(model.SetTool(null));
        Assert.True(model.SetView(2, new Rect(10, 20, 300, 200), ok, null));
        Assert.False(model.SetView(2, new Rect(10, 20, 300, 200), ok, null));

        Assert.Equal(
            ["selection stack,ok", "selection ", "tool wpf:Button", "tool pointer", "view 2 10,20,300,200 ok"],
            seen);
        Assert.Equal("ok", model.Context.Items.GetValue<DesignView>().TemplateScope!.Name);
        Assert.Null(model.Context.Items.GetValue<Tool>().CreationToolboxItemId);
    }

    [Fact]
    public void AThrowingSubscriberIsReportedAndTheOthersStillGetTheChange()
    {
        var (model, _) = Create();
        var failures = new List<(Type, string)>();
        model.Context.Items.CallbackFailed = (type, e) =>
        {
            failures.Add((type, e.Message));
            return true;
        };
        string? tool = null;
        Action<Tool> failing = _ => throw new InvalidOperationException("broken subscriber");
        model.Context.Items.Subscribe(failing);
        model.Context.Items.Subscribe<Tool>(t => tool = t.CreationToolboxItemId);

        Assert.True(model.SetTool("wpf:Border"));
        Assert.Equal("wpf:Border", tool);
        (Type type, string message) = Assert.Single(failures);
        Assert.Equal(typeof(ModelTests), type);
        Assert.Equal("broken subscriber", message);

        // Unsubscribed, it is not called again.
        model.Context.Items.Unsubscribe(failing);
        model.SetTool(null);
        Assert.Single(failures);
    }

}

/// <summary>A control outside the WPF namespace (a project control, as far as the model is concerned).</summary>
public sealed class TestBadge : System.Windows.Controls.Control
{
}
