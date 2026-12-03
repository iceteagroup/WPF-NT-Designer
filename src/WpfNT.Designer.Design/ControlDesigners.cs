// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Model;

namespace WpfNT.Designer.Design;

/// <summary>TabControl: selecting a tab (or anything on it) shows that tab on the surface; the source is unchanged.</summary>
public sealed class TabItemSelection : SelectionBehavior
{
    /// <inheritdoc/>
    public override bool OnSelectionWithin(ModelItem item, ModelItem selected)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.GetCurrentValue() is not TabItem tab || tab.Parent is not TabControl control || control.SelectedItem == tab)
        {
            return false;
        }

        control.SelectedItem = tab;
        return true;
    }
}

/// <summary>Expander: selecting something inside opens it on the surface; the source is unchanged.</summary>
public sealed class ExpanderSelection : SelectionBehavior
{
    /// <inheritdoc/>
    public override bool OnSelectionWithin(ModelItem item, ModelItem selected)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item == selected || item.GetCurrentValue() is not Expander { IsExpanded: false } expander)
        {
            return false;
        }

        expander.IsExpanded = true;
        return true;
    }
}

/// <summary>
/// ScrollViewer (Phase 16e): selecting an element inside that is scrolled out of view brings it into view
/// (<see cref="FrameworkElement.BringIntoView()"/> on the live element), as a TabItem is shown; the source is unchanged.
/// </summary>
public sealed class ScrollViewerSelection : SelectionBehavior
{
    /// <inheritdoc/>
    public override bool OnSelectionWithin(ModelItem item, ModelItem selected)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(selected);
        if (item == selected || item.GetCurrentValue() is not ScrollViewer viewer || selected.GetCurrentValue() is not FrameworkElement element
            || !viewer.IsAncestorOf(element))
        {
            return false;
        }

        viewer.UpdateLayout();
        (double horizontal, double vertical) = (viewer.HorizontalOffset, viewer.VerticalOffset);
        element.BringIntoView();
        viewer.UpdateLayout();
        return viewer.HorizontalOffset != horizontal || viewer.VerticalOffset != vertical;
    }
}

/// <summary>
/// Expander smart tag: "Expanded in designer" opens or closes it on the surface (design time only; <c>IsExpanded</c> in
/// the source is not touched).
/// </summary>
public sealed class ExpanderActions : ActionProvider
{
    /// <inheritdoc/>
    public override IEnumerable<DesignerAction> GetActions(ModelItem item)
    {
        yield return new DesignerActionHeader("Expander");
        bool expanded = item?.GetCurrentValue() is Expander { IsExpanded: true };
        yield return new DesignerActionMethod("Expanded in designer", e => Set(e, e.GetCurrentValue() is not Expander { IsExpanded: true }))
        {
            Description = expanded
                ? "On: the content is shown while designing. Click to close it on the surface; the source keeps its IsExpanded."
                : "Off: click to show the content while designing; the source keeps its IsExpanded.",
        };
        yield return new DesignerActionProperty("IsExpanded", PropertyIdentifier.Of("IsExpanded"));
    }

    private static void Set(ModelItem item, bool open)
    {
        if (item.GetCurrentValue() is Expander expander)
        {
            expander.IsExpanded = open;
        }
    }
}

/// <summary>
/// DockPanel: a dropped child docks to the panel edge its own nearest edge is closest to (<c>DockPanel.Dock</c>); it
/// goes before the last child when that child fills the rest. A toolbox drop's box starts at the pointer, so a drop
/// near the left edge docks Left whatever the control's default size (the web client draws the same side).
/// </summary>
public sealed class DockPanelPlacementAdapter : PlacementAdapter
{
    private static readonly PropertyIdentifier Dock = PropertyIdentifier.Attached(typeof(DockPanel), "Dock");

    /// <inheritdoc/>
    public override bool IsFreeForm => false;

    /// <inheritdoc/>
    public override IEnumerable<PropertyIdentifier> GetAttachedProperties(ModelItem panel) => [Dock];

    /// <inheritdoc/>
    public override void SetPosition(ModelItem panel, PlacementRequest request)
    {
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(request);
        Rect area = panel.View?.ContentBounds ?? panel.View?.Bounds ?? default;
        Rect box = request.Bounds;
        (double distance, string side)[] sides =
        [
            (box.Left - area.Left, "Left"), (area.Right - box.Right, "Right"), (box.Top - area.Top, "Top"), (area.Bottom - box.Bottom, "Bottom"),
        ];
        string nearest = sides.MinBy(s => s.distance).side;
        ModelProperty dock = request.Item.Properties.Find(Dock);
        if (nearest == "Left")
        {
            if (dock.IsSet)
            {
                dock.ClearValue(); // Left is the default
            }
        }
        else if (dock.SourceText != nearest)
        {
            dock.SetValue(nearest);
        }

        if (request.IsResize)
        {
            request.Item.Properties["Width"].SetValue(Place.Format(request.Bounds.Width));
            request.Item.Properties["Height"].SetValue(Place.Format(request.Bounds.Height));
        }
    }
}

/// <summary>DockPanel children: new ones go before the last child when it fills the remaining space.</summary>
public sealed class DockPanelParentAdapter : ParentAdapter
{
    /// <inheritdoc/>
    public override bool CanParent(ModelItem parent, Type childType) => typeof(UIElement).IsAssignableFrom(childType);

    /// <inheritdoc/>
    public override int GetInsertionIndex(ModelItem parent, ModelItem? child, Point position)
    {
        ArgumentNullException.ThrowIfNull(parent);
        int count = parent.Content.Count(c => c != child);
        bool fills = parent.Properties["LastChildFill"].SourceText != "False";
        return fills && count > 0 ? count - 1 : count;
    }
}
