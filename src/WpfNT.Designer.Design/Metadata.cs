// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows.Controls;
using System.Windows.Shapes;
using WpfNT.Designer.Design;
using WpfNT.Designer.Extensibility.Metadata;

[assembly: ProvideMetadata(typeof(BuiltInMetadata))]

namespace WpfNT.Designer.Design;

/// <summary>Attaches the built-in designers to the WPF NT controls, the same way a third-party design assembly does.</summary>
public sealed class BuiltInMetadata : IProvideAttributeTable
{
    /// <inheritdoc/>
    public AttributeTable AttributeTable
    {
        get
        {
            var b = new AttributeTableBuilder();

            // Layout. Lookup takes the most derived type, so Canvas and Grid win over Panel.
            b.AddCustomAttributes(typeof(Panel), new FeatureAttribute(typeof(FlowPlacementAdapter)), new FeatureAttribute(typeof(PanelParentAdapter)));
            b.AddCustomAttributes(typeof(Canvas), new FeatureAttribute(typeof(CanvasPlacementAdapter)));
            b.AddCustomAttributes(typeof(Grid), new FeatureAttribute(typeof(GridPlacementAdapter)));
            b.AddCustomAttributes(typeof(DockPanel), new FeatureAttribute(typeof(DockPanelPlacementAdapter)), new FeatureAttribute(typeof(DockPanelParentAdapter)));
            foreach (Type single in new[] { typeof(Border), typeof(ContentControl), typeof(Viewbox) })
            {
                b.AddCustomAttributes(single, new FeatureAttribute(typeof(ContentPlacementAdapter)), new FeatureAttribute(typeof(SingleChildParentAdapter)));
            }

            // Items controls take dropped elements as items.
            b.AddCustomAttributes(typeof(ItemsControl), new FeatureAttribute(typeof(FlowPlacementAdapter)), new FeatureAttribute(typeof(ItemsParentAdapter)));

            // Inline hosts (Phase 16r): a Hyperlink dropped into a TextBlock.
            foreach (Type inlines in new[] { typeof(TextBlock), typeof(System.Windows.Documents.Paragraph), typeof(System.Windows.Documents.Span) })
            {
                b.AddCustomAttributes(inlines, new FeatureAttribute(typeof(InlineParentAdapter)));
            }

            // Editors.
            b.AddCustomAttributes(typeof(ItemsControl), "Items", new PropertyValueEditorAttribute(typeof(ItemsCollectionEditor)));
            b.AddCustomAttributes(typeof(DataGrid), "Columns", new PropertyValueEditorAttribute(typeof(DataGridColumnsEditor)));
            // Visual Studio's other collection editors (W5).
            b.AddCustomAttributes(typeof(Grid), "RowDefinitions", new PropertyValueEditorAttribute(typeof(RowDefinitionsEditor)));
            b.AddCustomAttributes(typeof(Grid), "ColumnDefinitions", new PropertyValueEditorAttribute(typeof(ColumnDefinitionsEditor)));
            foreach (Type inlines in new[] { typeof(TextBlock), typeof(System.Windows.Documents.Span) })
            {
                b.AddCustomAttributes(inlines, "Inlines", new PropertyValueEditorAttribute(typeof(InlinesEditor)));
            }

            b.AddCustomAttributes(typeof(Panel), "Children", new PropertyValueEditorAttribute(typeof(ChildrenEditor)));
            b.AddCustomAttributes(typeof(System.Windows.FrameworkElement), "Triggers", new PropertyValueEditorAttribute(typeof(TriggersEditor)));

            // Category editors (Phase 16d): the Layout block for every element, the Text block for elements with fonts.
            b.AddCustomAttributes(typeof(System.Windows.FrameworkElement), new CategoryEditorAttribute(typeof(LayoutCategoryEditor)));
            b.AddCustomAttributes(typeof(Control), new CategoryEditorAttribute(typeof(TextCategoryEditor)));
            b.AddCustomAttributes(typeof(TextBlock), new CategoryEditorAttribute(typeof(TextCategoryEditor)));

            // Control designers: design-time views that follow the selection.
            b.AddCustomAttributes(typeof(TabItem), new FeatureAttribute(typeof(TabItemSelection)));
            b.AddCustomAttributes(typeof(Expander), new FeatureAttribute(typeof(ExpanderSelection)), new FeatureAttribute(typeof(ExpanderActions)));
            b.AddCustomAttributes(typeof(ScrollViewer), new FeatureAttribute(typeof(ScrollViewerSelection)));

            // Smart tags.
            b.AddCustomAttributes(typeof(System.Windows.FrameworkElement), new FeatureAttribute(typeof(LayoutActions)));
            b.AddCustomAttributes(typeof(StackPanel), new FeatureAttribute(typeof(StackPanelActions)));
            b.AddCustomAttributes(typeof(Grid), new FeatureAttribute(typeof(GridActions)));

            // Context menu entries (Phase 16r): Edit Additional Templates.
            b.AddCustomAttributes(typeof(System.Windows.FrameworkElement), new FeatureAttribute(typeof(AdditionalTemplatesMenu)));

            // Defaults when dropped from the toolbox.
            foreach (Type content in new[] { typeof(Button), typeof(CheckBox), typeof(RadioButton), typeof(Label), typeof(System.Windows.Controls.Primitives.ToggleButton), typeof(System.Windows.Controls.Primitives.RepeatButton) })
            {
                b.AddCustomAttributes(content, new FeatureAttribute(typeof(ContentInitializer)));
            }

            b.AddCustomAttributes(typeof(TextBlock), new FeatureAttribute(typeof(TextInitializer)));
            b.AddCustomAttributes(typeof(TextBox), new FeatureAttribute(typeof(TextInitializer)));
            b.AddCustomAttributes(typeof(ProgressBar), new FeatureAttribute(typeof(ProgressBarInitializer)));
            b.AddCustomAttributes(typeof(Border), new FeatureAttribute(typeof(BorderInitializer)));
            b.AddCustomAttributes(typeof(Rectangle), new FeatureAttribute(typeof(RectangleInitializer)));
            b.AddCustomAttributes(typeof(Ellipse), new FeatureAttribute(typeof(EllipseInitializer)));
            b.AddCustomAttributes(typeof(Line), new FeatureAttribute(typeof(LineInitializer)));
            b.AddCustomAttributes(typeof(GridSplitter), new FeatureAttribute(typeof(GridSplitterInitializer)));
            b.AddCustomAttributes(typeof(Polygon), new FeatureAttribute(typeof(PolygonInitializer)));
            b.AddCustomAttributes(typeof(Polyline), new FeatureAttribute(typeof(PolylineInitializer)));
            b.AddCustomAttributes(typeof(System.Windows.Shapes.Path), new FeatureAttribute(typeof(PathInitializer)));
            b.AddCustomAttributes(typeof(RichTextBox), new FeatureAttribute(typeof(RichTextBoxInitializer)));
            b.AddCustomAttributes(typeof(System.Windows.Documents.Hyperlink), new FeatureAttribute(typeof(HyperlinkInitializer)));
            b.AddCustomAttributes(typeof(ToolBarTray), new FeatureAttribute(typeof(ToolBarTrayInitializer)));
            b.AddCustomAttributes(typeof(TabControl), new FeatureAttribute(typeof(TabControlInitializer)));
            b.AddCustomAttributes(typeof(TabItem), new FeatureAttribute(typeof(TabItemInitializer)));
            b.AddCustomAttributes(typeof(GroupBox), new FeatureAttribute(typeof(HeaderedInitializer)));
            b.AddCustomAttributes(typeof(Expander), new FeatureAttribute(typeof(HeaderedInitializer)));
            return b.CreateTable();
        }
    }
}
