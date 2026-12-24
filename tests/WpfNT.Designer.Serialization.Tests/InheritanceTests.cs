// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Serialization.Tests;

/// <summary>
/// What the markup compiler makes of a class with XAML: InitializeComponent loads named content.
/// <code>
/// &lt;Grid&gt;
///   &lt;StackPanel x:Name="panel"&gt;&lt;TextBlock x:Name="title" Text="Base"/&gt;&lt;Button x:Name="ok" Content="OK" Width="80"/&gt;&lt;/StackPanel&gt;
///   &lt;TextBox x:Name="secret" x:FieldModifier="private" Text="hidden"/&gt;
/// &lt;/Grid&gt;
/// </code>
/// </summary>
public class InheritedBaseView : UserControl, IComponentConnector
{
#pragma warning disable CS0414, IDE0044, IDE0051, IDE0052
    internal StackPanel panel = null!;
    internal TextBlock title = null!;
    internal Button ok = null!;
    private TextBox secret = null!;
    private bool _contentLoaded;
#pragma warning restore CS0414, IDE0044, IDE0051, IDE0052

    public InheritedBaseView() => InitializeComponent();

    public void InitializeComponent()
    {
        if (_contentLoaded)
        {
            return;
        }

        _contentLoaded = true;
        title = new TextBlock { Text = "Base" };
        ok = new Button { Content = "OK", Width = 80 };
        panel = new StackPanel { Children = { title, ok } };
        secret = new TextBox { Text = "hidden" };
        Content = new Grid { Children = { panel, secret } };
        var names = new NameScope();
        NameScope.SetNameScope(this, names);
        names.RegisterName("ok", ok);
        names.RegisterName("panel", panel);
        names.RegisterName("secret", secret);
        names.RegisterName("title", title);
    }

    void IComponentConnector.Connect(int connectionId, object target)
    {
    }
}

/// <summary>A document whose root is a class with XAML shows the inherited elements and changes them by name.</summary>
[Collection(MarkupPolicyTests.WpfLoads)]
public sealed class InheritanceTests : IDisposable
{
    private readonly UiThread ui = UiThread.Start("Inheritance test UI");

    public void Dispose() => ui.Dispose();

    private static string View(string content) => $$"""
        <t:InheritedBaseView x:Class="App.DerivedView"
            xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
            xmlns:t="clr-namespace:WpfNT.Designer.Serialization.Tests;assembly=WpfNT.Designer.Serialization.Tests"{{(content.Length == 0 ? " />" : $">\n{content}\n</t:InheritedBaseView>")}}
        """.ReplaceLineEndings("\n");

    private Task<T> Load<T>(string content, Func<XamlDocument, LoadResult, T> inspect) => ui.InvokeAsync(() =>
    {
        (XamlDocument? document, LoadResult result) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(View(content)));
        return inspect(document!, result);
    });

    [Fact]
    public async Task InheritedElementsAreInTheDocumentAndOnTheSurface()
    {
        (string[] names, string[] written, string text, int problems) = await Load(string.Empty, (d, r) => (
            d.Elements.Skip(1).Select(e => $"{e.Name} {InheritedElements.NameOf(e)} {r.Nodes.First(n => n.Value == e).Key.GetType().Name}").ToArray(),
            d.Inherited.Select(i => $"{i.Name} {i.IsReadOnly} {i.DeclaringClass}").ToArray(), d.Text, r.Diagnostics.Count));
        Assert.Equal(["StackPanel panel StackPanel", "TextBlock title TextBlock", "Button ok Button", "TextBox secret TextBox"], names);
        Assert.Equal(["panel False InheritedBaseView", "title False InheritedBaseView", "ok False InheritedBaseView", "secret True InheritedBaseView"], written);
        Assert.EndsWith("Tests\">\n    <StackPanel x:Name=\"panel\" />\n    <TextBlock x:Name=\"title\" />\n    <Button x:Name=\"ok\" />\n    <TextBox x:Name=\"secret\" />\n</t:InheritedBaseView>", text, StringComparison.Ordinal);
        Assert.Equal(0, problems);
    }

    [Fact]
    public async Task AnElementWithAnInheritedNameChangesTheInheritedOne()
    {
        string seen = await Load("""
              <TextBlock x:Name="title" Text="Derived" x:ChildIndex="1"/>
              <StackPanel x:Name="panel" Margin="3"><CheckBox x:Name="extra"/></StackPanel>
            """, (_, r) =>
        {
            var view = (InheritedBaseView)r.RootInstance;
            return $"{string.Join(",", r.Diagnostics)}{view.title.Text} {view.ok.Content} {view.panel.Margin.Left} {string.Join(",", view.panel.Children.Cast<object>().Select(c => c.GetType().Name))} {view.FindName("extra") is CheckBox} {ReferenceEquals(view.FindName("ok"), view.ok)}";
        });
        Assert.Equal("Derived OK 3 Button,TextBlock,CheckBox True True", seen);
    }

    [Fact]
    public async Task AnInheritedElementInANewContainerMovesThere()
    {
        string seen = await Load("""<StackPanel x:Name="panel"><Border><Button x:Name="ok" Height="30"/></Border></StackPanel>""", (_, r) =>
        {
            var view = (InheritedBaseView)r.RootInstance;
            return $"{view.ok.Parent.GetType().Name} {view.ok.Height} {view.ok.Width} {view.panel.Children.Count}";
        });
        Assert.Equal("Border 30 80 2", seen);
    }

    // As for a root without inherited elements (LoaderTests): the root is its x:Class at run time.
    [Fact]
    public async Task AnImplicitStyleOfTheBaseClassIsNotAppliedToTheRoot()
    {
        object? tag = await Load("""
              <t:InheritedBaseView.Resources>
                <Style TargetType="t:InheritedBaseView"><Setter Property="Tag" Value="styled"/></Style>
              </t:InheritedBaseView.Resources>
            """, (_, r) =>
        {
            Assert.Empty(r.Diagnostics);
            r.Root.Measure(new Size(400, 300));
            return ((InheritedBaseView)r.RootInstance).Tag;
        });
        Assert.Null(tag);
    }

    [Theory]
    [InlineData("""<TextBox x:Name="secret" Text="changed"/>""", "'secret' is private in InheritedBaseView")]
    [InlineData("""<CheckBox x:Name="ok" Content="changed"/>""", "'ok' is a Button; its type cannot be changed to CheckBox")]
    [InlineData("""<Button x:Name="ok" Width="wide"/>""", "Button could not be loaded")]
    public async Task ProblemsLeaveTheInheritedElementAsItIs(string content, string message)
    {
        (string problems, string shown) = await Load(content, (_, r) =>
        {
            var view = (InheritedBaseView)r.RootInstance;
            return (string.Join("\n", r.Diagnostics.Select(d => d.Message)), $"{view.ok.Content} {view.ok.Width} {((TextBox)view.FindName("secret")).Text}");
        });
        Assert.Contains(message, problems, StringComparison.Ordinal);
        Assert.Equal("OK 80 hidden", shown);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  <Button x:Name=\"ok\"/>")]
    [InlineData("  <Button x:Name=\"ok\" Width=\"90\"/>")]
    [InlineData("  <!-- nothing yet -->")]
    public async Task ReducingAnUneditedDocumentGivesItsText(string content)
    {
        string text = View(content);
        string reduced = await Load(content, (d, _) => InheritedElements.Reduce(XamlDocument.Parse(text).WithInherited(d.Inherited), d.Text).Document.Text);
        Assert.Equal(text, reduced);
    }

    [Fact]
    public async Task ReducingKeepsWhatAnEditSetAndFollowsTheElements()
    {
        (string text, int[] indexes, string[] elements) = await Load("  <Button x:Name=\"ok\" Width=\"90\"/>", (d, _) =>
        {
            XamlDocument saved = XamlDocument.Parse(View("  <Button x:Name=\"ok\" Width=\"90\"/>")).WithInherited(d.Inherited);
            string edited = d.Text.Replace("<TextBlock x:Name=\"title\"", "<TextBlock x:Name=\"title\" Text=\"New\"", StringComparison.Ordinal)
                .Replace(" Width=\"90\"", string.Empty, StringComparison.Ordinal);
            (XamlDocument result, int[] at) = InheritedElements.Reduce(saved, edited);
            return (result.Text, at, result.Elements.Select(e => InheritedElements.NameOf(e) ?? "root").ToArray());
        });
        Assert.EndsWith("Tests\">\n  <TextBlock x:Name=\"title\" Text=\"New\" />\n</t:InheritedBaseView>", text, StringComparison.Ordinal);
        Assert.Equal(["root", "title", "panel", "ok", "secret"], elements);
        Assert.Equal([0, 3, 2, 1, 4], indexes); // was: root, ok, panel, title, secret
    }
}
