// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Extensibility.Metadata;
using WpfNT.Designer.Extensibility.Model;
using WpfNT.Designer.Extensibility.PropertyEditing;

namespace WpfNT.Designer.Model.Tests;

/// <summary>
/// Phase 16d: which category editors a component gets. A design assembly's editor for a category replaces the built-in
/// one; an editor that throws (constructor, TargetCategory, ConsumesProperty) is reported and left out entirely.
/// </summary>
public sealed class CategoryEditorTests : IDisposable
{
    private const string Form = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300">
            <Button x:Name="b" Content="OK"/>
        </Canvas>
        """;

    private readonly UiThread ui = UiThread.Start("Category editor tests");

    public void Dispose() => ui.Dispose();

    private Task<T> On<T>(Func<T> work) => ui.InvokeAsync(work);

    private static (CategoryEditorRow[] Editors, List<FeatureFailure> Failures) EditorsOf(params Type[] vendorEditors)
    {
        var failures = new List<FeatureFailure>();
        var doc = new LiveDocument(Form, features =>
        {
            var b = new AttributeTableBuilder();
            b.AddCustomAttributes(typeof(Control), [.. vendorEditors.Select(t => (Attribute)new CategoryEditorAttribute(t))]);
            features.AddTable(b.CreateTable());
            features.Failed += failures.Add;
        });
        var item = (XamlModelItem)doc.Model.FromName("b")!;
        (PropertyRow[] rows, EventRow[] _) = PropertyGrid.List([item], doc.Features, withEvents: false);
        return (PropertyGrid.CategoryEditors(item, doc.Features, rows.Select(r => (r.Name, r.Category))), failures);
    }

    [Fact]
    public Task TheBuiltInBlocksAreListed() => On(() =>
    {
        (CategoryEditorRow[] editors, List<FeatureFailure> failures) = EditorsOf();
        Assert.Empty(failures);
        CategoryEditorRow text = editors.Single(e => e.Category == "Text");
        Assert.Equal("WpfNT.Designer.Design.TextCategoryEditor", text.Id);
        Assert.Equal(["FontFamily", "FontSize", "FontStyle", "FontWeight"], text.Properties.Order(StringComparer.Ordinal));
        Assert.Equal("WpfNT.Designer.Design.LayoutCategoryEditor", editors.Single(e => e.Category == "Layout").Id);
        return true;
    });

    [Fact]
    public Task AVendorTextEditorReplacesTheBuiltInBlock() => On(() =>
    {
        (CategoryEditorRow[] editors, List<FeatureFailure> failures) = EditorsOf(typeof(VendorTextEditor));
        Assert.Empty(failures);
        CategoryEditorRow text = editors.Single(e => e.Category == "Text");
        Assert.Equal(typeof(VendorTextEditor).FullName, text.Id);
        Assert.Equal(["FontSize"], text.Properties);
        // The other built-in block stays.
        Assert.Contains(editors, e => e.Id == "WpfNT.Designer.Design.LayoutCategoryEditor");
        return true;
    });

    [Theory]
    [InlineData(typeof(ThrowingConstructor))]
    [InlineData(typeof(ThrowingCategory))]
    [InlineData(typeof(ThrowingConsumes))]
    public Task AThrowingEditorIsReportedAndLeftOut(Type editor) => On(() =>
    {
        (CategoryEditorRow[] editors, List<FeatureFailure> failures) = EditorsOf(editor);
        Assert.DoesNotContain(editors, e => e.Id == editor.FullName);
        Assert.Contains(failures, f => f.Provider.Contains(editor.Name, StringComparison.Ordinal));
        // Left out entirely: no editor takes over a row in its name, and the rest of the grid's editors stay.
        Assert.Contains(editors, e => e.Id == "WpfNT.Designer.Design.LayoutCategoryEditor");
        return true;
    });

    /// <summary>A vendor's Text block that takes over FontSize only.</summary>
    public sealed class VendorTextEditor : CategoryEditor
    {
        public override string TargetCategory => "Text";

        public override bool ConsumesProperty(PropertyIdentifier property) => property.Name == "FontSize";

        public override FrameworkElement CreateEditor(ModelItem item) => new TextBlock { Text = "vendor" };
    }

    public sealed class ThrowingConstructor : CategoryEditor
    {
        public ThrowingConstructor() => throw new InvalidOperationException("constructor");

        public override string TargetCategory => "Layout";

        public override bool ConsumesProperty(PropertyIdentifier property) => false;

        public override FrameworkElement CreateEditor(ModelItem item) => new TextBlock();
    }

    public sealed class ThrowingCategory : CategoryEditor
    {
        public override string TargetCategory => throw new InvalidOperationException("category");

        public override bool ConsumesProperty(PropertyIdentifier property) => false;

        public override FrameworkElement CreateEditor(ModelItem item) => new TextBlock();
    }

    /// <summary>Throws on the third property it is asked about (the old code kept it with a partial list).</summary>
    public sealed class ThrowingConsumes : CategoryEditor
    {
        private int asked;

        public override string TargetCategory => "Text";

        public override bool ConsumesProperty(PropertyIdentifier property) => ++asked < 3 ? true : throw new InvalidOperationException("consumes");

        public override FrameworkElement CreateEditor(ModelItem item) => new TextBlock();
    }
}
