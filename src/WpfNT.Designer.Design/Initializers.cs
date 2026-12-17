// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Model;

namespace WpfNT.Designer.Design;

/// <summary>Sets one property of a new element to a fixed value (the built-in defaults are of this kind).</summary>
public abstract class PropertyInitializer : DefaultInitializer
{
    private readonly (string Name, string Value)[] values;

    /// <summary>Initializes a new instance of the <see cref="PropertyInitializer"/> class.</summary>
    /// <param name="values">Property names and values.</param>
    protected PropertyInitializer(params (string Name, string Value)[] values) => this.values = values;

    /// <inheritdoc/>
    public override void InitializeDefaults(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        foreach ((string name, string value) in values)
        {
            item.Properties[name].SetValue(value);
        }
    }
}

/// <summary>Content controls get their type name as content (Button, CheckBox, RadioButton, Label, ToggleButton, RepeatButton).</summary>
public sealed class ContentInitializer : DefaultInitializer
{
    /// <inheritdoc/>
    public override void InitializeDefaults(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.Properties["Content"].SetValue(item.ItemType.Name);
    }
}

/// <summary>Text elements wrap and get their type name as text (TextBlock, TextBox), as Visual Studio drops them.</summary>
public sealed class TextInitializer : DefaultInitializer
{
    /// <inheritdoc/>
    public override void InitializeDefaults(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.Properties["TextWrapping"].SetValue("Wrap");
        item.Properties["Text"].SetValue(item.ItemType.Name);
    }
}

/// <summary>A progress bar starts half full.</summary>
public sealed class ProgressBarInitializer() : PropertyInitializer(("Value", "50"));

/// <summary>A border starts with a thin black line.</summary>
public sealed class BorderInitializer() : PropertyInitializer(("BorderBrush", "Black"), ("BorderThickness", "1"));

/// <summary>A rectangle starts filled light grey with a black stroke, as Visual Studio drops it.</summary>
public sealed class RectangleInitializer() : PropertyInitializer(("Fill", "#FFF4F4F5"), ("Stroke", "Black"));

/// <summary>An ellipse starts filled light grey with a black stroke, as Visual Studio drops it.</summary>
public sealed class EllipseInitializer() : PropertyInitializer(("Fill", "#FFF4F4F5"), ("Stroke", "Black"));

/// <summary>A line starts as a diagonal with a stroke, so it shows.</summary>
public sealed class LineInitializer() : PropertyInitializer(("X2", "100"), ("Y2", "100"), ("Stroke", "Black"));

/// <summary>A grid splitter starts 5 wide and centred, as Visual Studio drops it (Phase 16o); in a Grid it only gets the cell.</summary>
public sealed class GridSplitterInitializer() : PropertyInitializer(("Width", "5"), ("HorizontalAlignment", "Center"));

/// <summary>A polygon starts as a triangle with a stroke (Phase 16o).</summary>
public sealed class PolygonInitializer() : PropertyInitializer(("Points", "0,50 50,0 100,50"), ("Stroke", "Black"));

/// <summary>A polyline starts as a two-segment line with a stroke (Phase 16o).</summary>
public sealed class PolylineInitializer() : PropertyInitializer(("Points", "0,0 50,50 100,0"), ("Stroke", "Black"));

/// <summary>A path starts as a diagonal line with a stroke (Phase 16o).</summary>
public sealed class PathInitializer() : PropertyInitializer(("Data", "M0,0 L50,50"), ("Stroke", "Black"));

/// <summary>A rich text box starts with a document of one paragraph, as Visual Studio drops it (Phase 16o).</summary>
public sealed class RichTextBoxInitializer : DefaultInitializer
{
    /// <inheritdoc/>
    public override void InitializeDefaults(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ModelItem document = ModelFactory.CreateItem(item.Context, typeof(System.Windows.Documents.FlowDocument));
        item.Content.Add(document);
        ModelItem paragraph = ModelFactory.CreateItem(item.Context, typeof(System.Windows.Documents.Paragraph));
        document.Content.Add(paragraph);
        ModelItem run = ModelFactory.CreateItem(item.Context, typeof(System.Windows.Documents.Run));
        paragraph.Content.Add(run);
        run.Properties["Text"].SetValue(item.ItemType.Name);
    }
}

/// <summary>A toolbar tray starts with one toolbar (Phase 16o).</summary>
public sealed class ToolBarTrayInitializer : DefaultInitializer
{
    /// <inheritdoc/>
    public override void InitializeDefaults(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.Content.Add(ModelFactory.CreateItem(item.Context, typeof(System.Windows.Controls.ToolBar)));
    }
}

/// <summary>A dropped Hyperlink shows its name, as a Run inside it (Phase 16r).</summary>
public sealed class HyperlinkInitializer : DefaultInitializer
{
    /// <inheritdoc/>
    public override void InitializeDefaults(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ModelItem run = ModelFactory.CreateItem(item.Context, typeof(System.Windows.Documents.Run));
        item.Content.Add(run);
        run.Properties["Text"].SetValue(item.ItemType.Name);
    }
}

/// <summary>
/// A tab page as Visual Studio drops it: <c>Header="TabItem"</c> and a Grid with the light grey background, so
/// controls dropped on the page land inside it.
/// </summary>
public sealed class TabItemInitializer : DefaultInitializer
{
    /// <inheritdoc/>
    public override void InitializeDefaults(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.Properties["Header"].SetValue("TabItem");
        item.Content.Add(HeaderedInitializer.PageGrid(item));
    }
}

/// <summary>A tab control as Visual Studio drops it: two pages, each a TabItem with a Grid.</summary>
public sealed class TabControlInitializer : DefaultInitializer
{
    /// <inheritdoc/>
    public override void InitializeDefaults(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        for (int i = 0; i < 2; i++)
        {
            ModelItem page = ModelFactory.CreateItem(item.Context, typeof(System.Windows.Controls.TabItem));
            item.Content.Add(page);
            new TabItemInitializer().InitializeDefaults(page);
        }
    }
}

/// <summary>
/// GroupBox and Expander as Visual Studio drops them: the type name as header and a Grid as content, so a
/// control dropped inside lands in the Grid. A new Expander starts expanded, so what is dropped in it shows.
/// </summary>
public sealed class HeaderedInitializer : DefaultInitializer
{
    /// <inheritdoc/>
    public override void InitializeDefaults(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.Properties["Header"].SetValue(item.ItemType.Name);
        if (item.ItemType.IsAssignableTo(typeof(System.Windows.Controls.Expander)))
        {
            item.Properties["IsExpanded"].SetValue("True");
        }

        item.Content.Add(PageGrid(item));
    }

    internal static ModelItem PageGrid(ModelItem item)
    {
        ModelItem grid = ModelFactory.CreateItem(item.Context, typeof(System.Windows.Controls.Grid));
        if (item.ItemType.IsAssignableTo(typeof(System.Windows.Controls.TabItem)))
        {
            grid.Properties["Background"].SetValue("#FFE5E5E5");
        }

        return grid;
    }
}
