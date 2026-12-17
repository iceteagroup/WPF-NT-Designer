// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Collections.ObjectModel;
using System.Windows;
using WpfNT.Designer.Extensibility.Model;

namespace WpfNT.Designer.Extensibility.Interaction;

/// <summary>
/// Base class of everything a design assembly attaches to a control type with <see cref="Metadata.FeatureAttribute"/>.
/// The designer creates feature providers with their public parameterless constructor. Every call into a feature
/// provider is isolated: an exception falls back to the base behaviour and is reported as a diagnostic.
/// </summary>
public abstract class FeatureProvider
{
}

/// <summary>Sets the values a new element gets when it is dropped from the toolbox.</summary>
public abstract class DefaultInitializer : FeatureProvider
{
    /// <summary>Sets the defaults on a new item (inside the editing scope of the drop).</summary>
    /// <param name="item">The new item.</param>
    public abstract void InitializeDefaults(ModelItem item);
}

/// <summary>Describes a placement: where a child of the adapter's panel should go after a move, resize or drop.</summary>
public sealed class PlacementRequest
{
    /// <summary>Initializes a new instance of the <see cref="PlacementRequest"/> class.</summary>
    /// <param name="item">The child.</param>
    /// <param name="bounds">The new bounds of the child without its margin, in root coordinates.</param>
    /// <param name="isResize">Whether the size was set by the user (a resize, or a drop with a size).</param>
    public PlacementRequest(ModelItem item, Rect bounds, bool isResize)
    {
        ArgumentNullException.ThrowIfNull(item);
        Item = item;
        Bounds = bounds;
        IsResize = isResize;
    }

    /// <summary>Gets the child.</summary>
    public ModelItem Item { get; }

    /// <summary>Gets the new bounds without margin, in root coordinates.</summary>
    public Rect Bounds { get; }

    /// <summary>Gets a value indicating whether the size was set by the user.</summary>
    public bool IsResize { get; }
}

/// <summary>
/// How a panel positions its children: the properties a move, resize or drop sets (for example <c>Canvas.Left</c>, or
/// <c>Grid.Row</c> and <c>Margin</c>). Attach it to the panel type.
/// </summary>
public abstract class PlacementAdapter : FeatureProvider
{
    /// <summary>
    /// Gets a value indicating whether children are positioned freely (Canvas, Grid). When false, a move changes the
    /// child's order instead (StackPanel), through <see cref="ParentAdapter.GetInsertionIndex(ModelItem, ModelItem?, Point)"/>.
    /// </summary>
    public abstract bool IsFreeForm { get; }

    /// <summary>Gets the attached properties a child loses when it leaves the panel.</summary>
    /// <param name="panel">The panel.</param>
    /// <returns>The properties.</returns>
    public virtual IEnumerable<PropertyIdentifier> GetAttachedProperties(ModelItem panel) => [];

    /// <summary>Writes the properties that put a child at the requested bounds.</summary>
    /// <param name="panel">The panel.</param>
    /// <param name="request">The placement.</param>
    public abstract void SetPosition(ModelItem panel, PlacementRequest request);
}

/// <summary>Which elements can be parents, and how children are added, ordered and taken away.</summary>
public abstract class ParentAdapter : FeatureProvider
{
    /// <summary>Gets a value indicating whether the parent can take a child of a type (as it is now).</summary>
    /// <param name="parent">The parent.</param>
    /// <param name="childType">The type of the child.</param>
    /// <returns>True when it can.</returns>
    public abstract bool CanParent(ModelItem parent, Type childType);

    /// <summary>Gets where a child dropped at a position goes among the content children.</summary>
    /// <param name="parent">The parent.</param>
    /// <param name="child">
    /// The child being moved when it is already in <paramref name="parent"/> (a reorder), or null. It does not count:
    /// the index is among the other children.
    /// </param>
    /// <param name="position">The drop position (centre of the child), root coordinates.</param>
    /// <returns>The index; by default the end.</returns>
    public virtual int GetInsertionIndex(ModelItem parent, ModelItem? child, Point position)
    {
        ArgumentNullException.ThrowIfNull(parent);
        return parent.Content.Count(c => c != child);
    }

    /// <summary>Adds a child (new, or moved from another parent) at an index.</summary>
    /// <param name="parent">The new parent.</param>
    /// <param name="child">The child.</param>
    /// <param name="index">The index among the content children.</param>
    public virtual void Parent(ModelItem parent, ModelItem child, int index)
    {
        ArgumentNullException.ThrowIfNull(parent);
        parent.Content.Insert(index, child);
    }

    /// <summary>Called on the old parent before a child moves to another parent; clears what only made sense here.</summary>
    /// <param name="currentParent">The old parent.</param>
    /// <param name="newParent">The new parent.</param>
    /// <param name="child">The child.</param>
    public virtual void RemoveParent(ModelItem currentParent, ModelItem newParent, ModelItem child)
    {
    }
}

/// <summary>
/// Adorners for an element: WPF NT elements drawn above the surface while the element is the primary selection, in
/// the server-rendered glyph layer. Place each adorner with <see cref="AdornerPanel.SetPlacement"/>.
/// </summary>
public abstract class AdornerProvider : FeatureProvider
{
    /// <summary>Gets the adorners.</summary>
    public Collection<UIElement> Adorners { get; } = [];

    /// <summary>Gets the adorned item while active.</summary>
    public ModelItem? AdornedElement { get; private set; }

    /// <summary>Activates the provider for an item (called by the designer).</summary>
    /// <param name="item">The adorned item.</param>
    public void Activate(ModelItem item)
    {
        AdornedElement = item;
        OnActivated(item);
    }

    /// <summary>Deactivates the provider (called by the designer).</summary>
    public void Deactivate()
    {
        OnDeactivated();
        AdornedElement = null;
    }

    /// <summary>Called when the provider is activated; create or update adorners here.</summary>
    /// <param name="item">The adorned item.</param>
    protected virtual void OnActivated(ModelItem item)
    {
    }

    /// <summary>Called when the provider is deactivated.</summary>
    protected virtual void OnDeactivated()
    {
    }
}

/// <summary>Where an adorner sits relative to the adorned element.</summary>
/// <param name="Horizontal">Horizontal anchor.</param>
/// <param name="Vertical">Vertical anchor.</param>
/// <param name="Offset">Offset from the anchor, design units.</param>
/// <param name="Size">The adorner size, or null for its desired size (stretched sides use the element's size).</param>
public sealed record AdornerPlacement(AdornerAnchor Horizontal, AdornerAnchor Vertical, Vector Offset, Size? Size = null)
{
    /// <summary>Gets a placement that covers the adorned element.</summary>
    public static AdornerPlacement Fill { get; } = new(AdornerAnchor.Stretch, AdornerAnchor.Stretch, default);
}

/// <summary>An anchor side for <see cref="AdornerPlacement"/>.</summary>
public enum AdornerAnchor
{
    /// <summary>Aligned to the element's left (or top) edge, inside.</summary>
    Start,

    /// <summary>Aligned to the element's right (or bottom) edge, inside.</summary>
    End,

    /// <summary>Outside, before the element's left (or top) edge.</summary>
    Before,

    /// <summary>Outside, after the element's right (or bottom) edge.</summary>
    After,

    /// <summary>Centred.</summary>
    Center,

    /// <summary>Stretched over the element.</summary>
    Stretch,
}

/// <summary>Placement of adorners.</summary>
public static class AdornerPanel
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UIElement, AdornerPlacement> Placements = [];

    /// <summary>Sets an adorner's placement.</summary>
    /// <param name="adorner">The adorner.</param>
    /// <param name="placement">The placement.</param>
    public static void SetPlacement(UIElement adorner, AdornerPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(adorner);
        ArgumentNullException.ThrowIfNull(placement);
        Placements.AddOrUpdate(adorner, placement);
    }

    /// <summary>Gets an adorner's placement; <see cref="AdornerPlacement.Fill"/> when none was set.</summary>
    /// <param name="adorner">The adorner.</param>
    /// <returns>The placement.</returns>
    public static AdornerPlacement GetPlacement(UIElement adorner)
    {
        ArgumentNullException.ThrowIfNull(adorner);
        return Placements.TryGetValue(adorner, out AdornerPlacement? p) ? p : AdornerPlacement.Fill;
    }
}

/// <summary>
/// Design-time view changes that follow the selection, such as a TabControl showing the tab that holds the selected
/// element, or an Expander opening. They change only the live view on the surface, never the source, and are applied
/// again after every reload.
/// </summary>
public abstract class SelectionBehavior : FeatureProvider
{
    /// <summary>Called when the element or one of its descendants becomes the primary selection.</summary>
    /// <param name="item">The element the behavior is attached to.</param>
    /// <param name="selected">The selected element (<paramref name="item"/> itself or a descendant).</param>
    /// <returns>True when the live view changed (the surface is rendered and measured again).</returns>
    public abstract bool OnSelectionWithin(ModelItem item, ModelItem selected);
}

/// <summary>Supplies smart-tag actions for an element.</summary>
public abstract class ActionProvider : FeatureProvider
{
    /// <summary>Gets the actions for an item, in display order.</summary>
    /// <param name="item">The item.</param>
    /// <returns>The actions.</returns>
    public abstract IEnumerable<DesignerAction> GetActions(ModelItem item);
}

/// <summary>One entry of a smart-tag panel.</summary>
public abstract class DesignerAction
{
    /// <summary>Initializes a new instance of the <see cref="DesignerAction"/> class.</summary>
    /// <param name="displayName">The text shown.</param>
    protected DesignerAction(string displayName)
    {
        ArgumentException.ThrowIfNullOrEmpty(displayName);
        DisplayName = displayName;
    }

    /// <summary>Gets the text shown.</summary>
    public string DisplayName { get; }

    /// <summary>Gets or sets the category (group) of the entry.</summary>
    public string? Category { get; init; }

    /// <summary>Gets or sets a longer description.</summary>
    public string? Description { get; init; }
}

/// <summary>A command; invoked inside an editing scope (one undo step).</summary>
public sealed class DesignerActionMethod : DesignerAction
{
    /// <summary>Initializes a new instance of the <see cref="DesignerActionMethod"/> class.</summary>
    /// <param name="displayName">The text shown.</param>
    /// <param name="invoke">What the command does.</param>
    public DesignerActionMethod(string displayName, Action<ModelItem> invoke)
        : base(displayName)
    {
        ArgumentNullException.ThrowIfNull(invoke);
        Invoke = invoke;
    }

    /// <summary>Gets what the command does.</summary>
    public Action<ModelItem> Invoke { get; }
}

/// <summary>A property edited directly in the smart-tag panel.</summary>
public sealed class DesignerActionProperty : DesignerAction
{
    /// <summary>Initializes a new instance of the <see cref="DesignerActionProperty"/> class.</summary>
    /// <param name="displayName">The text shown.</param>
    /// <param name="property">The property.</param>
    public DesignerActionProperty(string displayName, PropertyIdentifier property)
        : base(displayName) => Property = property;

    /// <summary>Gets the property.</summary>
    public PropertyIdentifier Property { get; }
}

/// <summary>A heading.</summary>
/// <param name="displayName">The text shown.</param>
public sealed class DesignerActionHeader(string displayName) : DesignerAction(displayName);

/// <summary>A line of text.</summary>
/// <param name="displayName">The text shown.</param>
public sealed class DesignerActionText(string displayName) : DesignerAction(displayName);

/// <summary>
/// Adds entries to the designer's context menu for a selection (Phase 16r). Attach it to a control type: the providers of
/// the primary selection's type (most specific first) are asked, and their entries follow the designer's own under a
/// separator.
/// </summary>
public abstract class ContextMenuProvider : FeatureProvider
{
    /// <summary>Gets the entries for a selection, in display order.</summary>
    /// <param name="selection">The selected items, the primary first (an item of the type the provider is attached to).</param>
    /// <returns>The entries.</returns>
    public abstract IEnumerable<MenuAction> GetItems(IReadOnlyList<ModelItem> selection);
}

/// <summary>
/// A context menu entry (Phase 16r): a command, an option with a check mark, or a submenu (with <see cref="Children"/>).
/// Choosing a command runs <see cref="Execute(ModelItem[])"/> on the selection inside one editing scope (one undo step),
/// reverted when it throws.
/// </summary>
public class MenuAction
{
    private readonly Action<ModelItem[]>? execute;

    /// <summary>Initializes a new instance of the <see cref="MenuAction"/> class.</summary>
    /// <param name="title">The text shown.</param>
    /// <param name="execute">What the command does with the selection (primary first); null for a submenu or a subclass that overrides <see cref="Execute(ModelItem[])"/>.</param>
    public MenuAction(string title, Action<ModelItem[]>? execute = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(title);
        Title = title;
        this.execute = execute;
    }

    /// <summary>Gets the text shown.</summary>
    public string Title { get; }

    /// <summary>Gets a value indicating whether the entry can be chosen (true by default).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Gets the check mark: true or false for an option, null (the default) for none.</summary>
    public bool? Checked { get; init; }

    /// <summary>Gets the entries of a submenu; empty for a command.</summary>
    public IList<MenuAction> Children { get; } = [];

    /// <summary>
    /// Gets a command of the designer's own that the client runs for the entry instead of <see cref="Execute(ModelItem[])"/>
    /// (for example <c>properties</c>, <c>viewCode</c> or <c>additional:ItemTemplate:copy</c>, which open the designer's
    /// panels and dialogs), or null.
    /// </summary>
    public string? DesignerCommand { get; init; }

    /// <summary>Runs the command on the selection (inside the designer's editing scope).</summary>
    /// <param name="items">The selected items, the primary first.</param>
    public virtual void Execute(ModelItem[] items) => execute?.Invoke(items);
}

/// <summary>Which edge of a dragged or resized element a <see cref="SnapLine"/> attracts.</summary>
public enum SnapLineType
{
    /// <summary>A vertical line that attracts left edges.</summary>
    Left,

    /// <summary>A vertical line that attracts right edges.</summary>
    Right,

    /// <summary>A horizontal line that attracts top edges.</summary>
    Top,

    /// <summary>A horizontal line that attracts bottom edges.</summary>
    Bottom,

    /// <summary>The baseline of the element's first line of text, which other text baselines line up with.</summary>
    Baseline,
}

/// <summary>
/// A line of an element that other elements snap to while they are dragged or resized, as a WinForms
/// <c>ControlDesigner.SnapLines</c> entry. The offset is from the element's top edge (horizontal lines) or left edge
/// (vertical lines), without its margin, in design units.
/// </summary>
public sealed class SnapLine
{
    /// <summary>Initializes a new instance of the <see cref="SnapLine"/> class.</summary>
    /// <param name="type">Which edge the line attracts.</param>
    /// <param name="offset">The position from the element's top or left edge, in design units.</param>
    public SnapLine(SnapLineType type, double offset)
    {
        if (!double.IsFinite(offset))
        {
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "The offset must be a finite number.");
        }

        Type = type;
        Offset = offset;
    }

    /// <summary>Gets which edge the line attracts.</summary>
    public SnapLineType Type { get; }

    /// <summary>Gets the position from the element's top (horizontal lines) or left (vertical lines) edge, in design units.</summary>
    public double Offset { get; }

    /// <summary>Gets a value indicating whether the line is horizontal (top, bottom, baseline) rather than vertical.</summary>
    public bool IsHorizontal => Type is SnapLineType.Top or SnapLineType.Bottom or SnapLineType.Baseline;
}

/// <summary>
/// The snap lines an element declares besides the ones the designer adds for every element (its edges, the standard
/// spacing around it, its container's padding and its measured text baseline). Use it for lines inside the element,
/// such as the left edge of its text past an icon or its padding, or for a text baseline the designer cannot measure.
/// <para>
/// A <see cref="SnapLineType.Baseline"/> line replaces the measured baseline of the element, both when other elements
/// line up with it and when it is dragged itself; the first provider (most specific first) that declares one wins. The
/// other lines are lines that other elements snap to. The designer asks again whenever the layout changes.
/// </para>
/// </summary>
public abstract class SnapLineProvider : FeatureProvider
{
    /// <summary>Gets the element's own snap lines (none by default).</summary>
    /// <param name="item">The element; its <see cref="ModelItem.View"/> gives its laid-out size.</param>
    /// <returns>The lines, offsets from the element's top-left corner.</returns>
    public virtual IEnumerable<SnapLine> GetSnapLines(ModelItem item) => [];
}
