// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>Adds a component from the toolbox.</summary>
[RpcMethod("component/add", RpcMessageKind.Request, Result = typeof(ComponentAddResult))]
public sealed record ComponentAddParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the toolbox item.</summary>
    public required string ToolboxItemId { get; init; }

    /// <summary>Gets the parent container.</summary>
    public required string ParentId { get; init; }

    /// <summary>Gets the bounds in design units.</summary>
    public required Rect Bounds { get; init; }

    /// <summary>Gets the position among the parent's children (for example in a StackPanel), or null for where the bounds fall.</summary>
    public int? Index { get; init; }

    /// <summary>
    /// Gets a value indicating whether the parent's placement adapter positions the new element at the bounds (the
    /// default, as a drop does); false leaves it unplaced, for <see cref="Properties"/> to place (Grid.Row, Canvas.Left).
    /// </summary>
    public bool? Placed { get; init; }

    /// <summary>Gets property values written on the new element in the same undo step.</summary>
    public PropertyValue[]? Properties { get; init; }

    /// <summary>
    /// Gets a value indicating whether the new element may replace the parent's text content (Phase 16r): a
    /// ContentControl whose content is text. Without it, such a drop is refused with
    /// <c>RpcErrorCodes.ConfirmationRequired</c> so the client can ask first, as Visual Studio does.
    /// </summary>
    public bool? ReplaceContent { get; init; }
}

/// <summary>A property value to write: the name as the property grid lists it (attached ones as Grid.Row) and XAML attribute text, or null to reset.</summary>
public sealed record PropertyValue
{
    /// <summary>Gets the property name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the value as XAML attribute text (a markup extension too), or null to reset.</summary>
    public string? Text { get; init; }
}

/// <summary>Result of <c>component/add</c>.</summary>
public sealed record ComponentAddResult
{
    /// <summary>Gets the new component.</summary>
    public required string ComponentId { get; init; }
}

/// <summary>
/// Moves components to another place in the element tree (the document outline: drag and drop, move up and down,
/// promote and demote): into <see cref="ParentId"/> at <see cref="Index"/>, counted among the parent's children
/// without the moved ones. Layout properties of the old parent (Canvas.Left, Grid.Row, …) are removed. One undo step.
/// </summary>
[RpcMethod("component/reparent", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record ComponentReparentParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the components to move, in their new order.</summary>
    public required string[] ComponentIds { get; init; }

    /// <summary>Gets the new parent.</summary>
    public required string ParentId { get; init; }

    /// <summary>Gets the position among the new parent's children, without the moved components.</summary>
    public required int Index { get; init; }

    /// <summary>Gets property values written on the moved components in the same undo step (their new Grid.Row, Canvas.Left, …).</summary>
    public PropertyValue[]? Properties { get; init; }
}

/// <summary>Deletes components.</summary>
[RpcMethod("component/delete", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record ComponentDeleteParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the components to delete.</summary>
    public required string[] ComponentIds { get; init; }
}

/// <summary>
/// Hides or shows, and locks or unlocks, components at design time (the outline's eye and padlock; Phase 16m), one undo
/// step: <c>d:IsHidden="True"</c> and <c>d:IsLocked="True"</c> are written, declaring the <c>d</c> and <c>mc</c>
/// namespaces and <c>mc:Ignorable</c> on the root when missing; false removes the attribute. A hidden element is
/// collapsed on the surface only; a locked one can be selected but not moved, resized or deleted.
/// </summary>
[RpcMethod("component/setDesignFlags", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record ComponentSetDesignFlagsParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the components.</summary>
    public required string[] ComponentIds { get; init; }

    /// <summary>Gets whether to hide (true) or show (false) them; null leaves it.</summary>
    public bool? IsHidden { get; init; }

    /// <summary>Gets whether to lock (true) or unlock (false) them; null leaves it.</summary>
    public bool? IsLocked { get; init; }
}

/// <summary>Copies components to the clipboard.</summary>
[RpcMethod("clipboard/copy", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record ClipboardCopyParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the components to copy.</summary>
    public required string[] ComponentIds { get; init; }
}

/// <summary>Cuts components to the clipboard.</summary>
[RpcMethod("clipboard/cut", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record ClipboardCutParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the components to cut.</summary>
    public required string[] ComponentIds { get; init; }
}

/// <summary>Pastes the clipboard into a container.</summary>
[RpcMethod("clipboard/paste", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record ClipboardPasteParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the target container, or null for the selection's container.</summary>
    public string? TargetParentId { get; init; }
}

/// <summary>
/// Asks where and how to edit an element's text in place (F2, "Edit Text"; Phase 16l): the property that holds it
/// (<c>Text</c>, <c>Content</c> or <c>Header</c>), the text, its bounds and font. Refused with a message when the content
/// is not plain text (an element, a binding, a property element). The edit is written with <c>property/set</c>.
/// </summary>
[RpcMethod("component/textEdit", RpcMessageKind.Request, Result = typeof(TextEditInfo))]
public sealed record TextEditParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the component.</summary>
    public required string ComponentId { get; init; }
}

/// <summary>Result of <c>component/textEdit</c>: where the in-place text box goes and what it shows.</summary>
public sealed record TextEditInfo
{
    /// <summary>Gets the property that holds the text: <c>Text</c>, <c>Content</c> or <c>Header</c>.</summary>
    public required string Property { get; init; }

    /// <summary>Gets the text as it is now (empty when unset).</summary>
    public required string Text { get; init; }

    /// <summary>Gets the bounds of the shown text in design units (the element's when it shows none).</summary>
    public required Rect Bounds { get; init; }

    /// <summary>Gets the font family of the shown text.</summary>
    public required string FontFamily { get; init; }

    /// <summary>Gets the font size in design units.</summary>
    public required double FontSize { get; init; }

    /// <summary>Gets the font weight as a CSS number (400 normal, 700 bold).</summary>
    public required int FontWeight { get; init; }

    /// <summary>Gets a value indicating whether the text is italic.</summary>
    public required bool Italic { get; init; }
}
