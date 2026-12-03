// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Model;

namespace WpfNT.Designer.Design;

/// <summary>
/// Panels take any number of UI elements. In a flow panel a dropped child goes before the first child whose centre is
/// past the drop point; in a free-form panel it goes last (later children are drawn on top).
/// </summary>
public sealed class PanelParentAdapter : ParentAdapter
{
    /// <inheritdoc/>
    public override bool CanParent(ModelItem parent, Type childType) => typeof(UIElement).IsAssignableFrom(childType);

    /// <inheritdoc/>
    public override int GetInsertionIndex(ModelItem parent, ModelItem? child, Point position)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ModelItem[] others = [.. parent.Content.Where(c => c != child)];
        if (parent.ItemType.IsAssignableTo(typeof(Canvas)) || parent.ItemType.IsAssignableTo(typeof(Grid)))
        {
            return others.Length;
        }

        bool horizontal = parent.Properties["Orientation"].SourceText == "Horizontal";
        for (int i = 0; i < others.Length; i++)
        {
            if (others[i].View is { } view
                && (horizontal ? position.X < view.Bounds.X + (view.Bounds.Width / 2) : position.Y < view.Bounds.Y + (view.Bounds.Height / 2)))
            {
                return i;
            }
        }

        return others.Length;
    }
}

/// <summary>
/// Inline hosts (TextBlock, Paragraph, the Spans such as Bold and Hyperlink; Phase 16r) take inlines. Text already in
/// one becomes a Run, and the new inline follows it.
/// </summary>
public sealed class InlineParentAdapter : ParentAdapter
{
    /// <inheritdoc/>
    public override bool CanParent(ModelItem parent, Type childType) => typeof(System.Windows.Documents.Inline).IsAssignableFrom(childType);
}

/// <summary>Single-child containers take one child, when they have no content yet.</summary>
public sealed class SingleChildParentAdapter : ParentAdapter
{
    /// <inheritdoc/>
    public override bool CanParent(ModelItem parent, Type childType)
    {
        ArgumentNullException.ThrowIfNull(parent);
        return typeof(UIElement).IsAssignableFrom(childType)
            && parent.Content.Count == 0
            && !parent.Properties["Content"].IsSet
            && !parent.Properties["Child"].IsSet;
    }
}

/// <summary>
/// Items controls (ListBox, ComboBox, Menu, ToolBar, StatusBar, TreeView) take a dropped element as an item,
/// as Visual Studio does, unless their items come from ItemsSource. A TabControl takes only TabItems (a drop goes into the
/// selected tab's content), and a DataGrid's rows are data.
/// </summary>
public sealed class ItemsParentAdapter : ParentAdapter
{
    /// <inheritdoc/>
    public override bool CanParent(ModelItem parent, Type childType)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(childType);
        if (parent.Properties["ItemsSource"].IsSet || parent.ItemType.IsAssignableTo(typeof(DataGrid)))
        {
            return false;
        }

        return parent.ItemType.IsAssignableTo(typeof(TabControl))
            ? childType.IsAssignableTo(typeof(TabItem))
            : typeof(UIElement).IsAssignableFrom(childType);
    }
}
