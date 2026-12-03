// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json.Serialization;

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>What a drag session does.</summary>
public enum DragKind
{
    /// <summary>Moves components.</summary>
    [JsonStringEnumMemberName("move")]
    Move,

    /// <summary>Resizes components.</summary>
    [JsonStringEnumMemberName("resize")]
    Resize,

    /// <summary>Creates a component from the toolbox.</summary>
    [JsonStringEnumMemberName("create")]
    Create,
}

/// <summary>Orientation of a snap line.</summary>
public enum SnapLineOrientation
{
    /// <summary>A horizontal line (snaps Y).</summary>
    [JsonStringEnumMemberName("horizontal")]
    Horizontal,

    /// <summary>A vertical line (snaps X).</summary>
    [JsonStringEnumMemberName("vertical")]
    Vertical,
}

/// <summary>Starts a drag; the client then runs the whole drag locally with the returned package.</summary>
[RpcMethod("drag/begin", RpcMessageKind.Request, Result = typeof(DragPackage))]
public sealed record DragBeginParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the kind of drag.</summary>
    public required DragKind Kind { get; init; }

    /// <summary>Gets the grab handle for a resize (for example <c>bottomRight</c>).</summary>
    public string? Handle { get; init; }

    /// <summary>Gets the dragged components (empty for <see cref="DragKind.Create"/>).</summary>
    public required string[] ComponentIds { get; init; }

    /// <summary>Gets the toolbox item for <see cref="DragKind.Create"/>.</summary>
    public string? ToolboxItemId { get; init; }

    /// <summary>Gets the pointer position in design units.</summary>
    public required Point Pointer { get; init; }
}

/// <summary>A snap line, with WinForms <c>SnapLine</c> semantics.</summary>
public sealed record SnapLine
{
    /// <summary>Gets the component the line belongs to.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets the orientation.</summary>
    public required SnapLineOrientation Orientation { get; init; }

    /// <summary>Gets the offset in design units (Y for horizontal, X for vertical lines).</summary>
    public required double Offset { get; init; }

    /// <summary>Gets the line type (edges, margins, padding, baseline).</summary>
    public required string Type { get; init; }

    /// <summary>Gets an optional filter; only lines with matching filters snap together.</summary>
    public string? Filter { get; init; }
}

/// <summary>The drag preview: a bitmap sent as a frame with the preview flag.</summary>
public sealed record DragPreview
{
    /// <summary>Gets the sequence number of the preview frame.</summary>
    public required long FrameSeq { get; init; }

    /// <summary>Gets the bounds of the preview in design units.</summary>
    public required Rect Bounds { get; init; }
}

/// <summary>Grid settings.</summary>
public sealed record GridSettings
{
    /// <summary>Gets the grid size in design units.</summary>
    public required double Size { get; init; }

    /// <summary>Gets a value indicating whether positions snap to the grid.</summary>
    public required bool SnapToGrid { get; init; }
}

/// <summary>A container the dragged components can be dropped into.</summary>
public sealed record DropTarget
{
    /// <summary>Gets the container.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets its bounds in design units.</summary>
    public required Rect Bounds { get; init; }

    /// <summary>Gets a value indicating whether it accepts the dragged components as children.</summary>
    public required bool AcceptsChildren { get; init; }
}

/// <summary>Limits for a drag.</summary>
public sealed record DragConstraints
{
    /// <summary>Gets the minimum size, if any: the element's <c>MinWidth</c> and <c>MinHeight</c>, at least 1 (Phase 16l).</summary>
    public Size? MinSize { get; init; }

    /// <summary>
    /// Gets the maximum size, if any: the element's <c>MaxWidth</c> and <c>MaxHeight</c> (Phase 16l). Omitted when neither
    /// is set; a side without a limit is <see cref="double.MaxValue"/> (JSON has no infinity).
    /// </summary>
    public Size? MaxSize { get; init; }

    /// <summary>Gets a value indicating whether the components are locked.</summary>
    public required bool Locked { get; init; }

    /// <summary>Gets the handles that may resize (for example <c>left</c>, <c>bottomRight</c>).</summary>
    public required string[] ResizeHandles { get; init; }
}

/// <summary>Everything the client needs to run a drag locally.</summary>
public sealed record DragPackage
{
    /// <summary>Gets the drag session.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets the preview bitmap description.</summary>
    public required DragPreview Preview { get; init; }

    /// <summary>Gets the snap lines of nearby components.</summary>
    public required SnapLine[] SnapLines { get; init; }

    /// <summary>Gets the grid settings.</summary>
    public required GridSettings Grid { get; init; }

    /// <summary>Gets the possible drop targets.</summary>
    public required DropTarget[] DropTargets { get; init; }

    /// <summary>Gets the constraints.</summary>
    public required DragConstraints Constraints { get; init; }

    /// <summary>
    /// Gets the text baseline of the primary dragged component as an offset from the top of
    /// <see cref="DragPreview.Bounds"/> (the component's own top when one component is dragged), in design units, so
    /// the client can snap it to the <c>baseline</c> snap lines of its siblings. Null when the component shows no
    /// text, and for a toolbox drop (the new component is measured only once it exists).
    /// </summary>
    public double? Baseline { get; init; }
}

/// <summary>New bounds of one component.</summary>
public sealed record ComponentBounds
{
    /// <summary>Gets the component.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets the bounds in design units.</summary>
    public required Rect Bounds { get; init; }
}

/// <summary>Ends a drag; the server applies it as one undoable transaction.</summary>
[RpcMethod("drag/commit", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record DragCommitParams
{
    /// <summary>Gets the drag session.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets the final bounds.</summary>
    public required ComponentBounds[] Bounds { get; init; }

    /// <summary>Gets the new parent, if the components are re-parented.</summary>
    public string? TargetParentId { get; init; }

    /// <summary>
    /// Gets a value indicating whether the drag copies the components instead of moving them (Ctrl held when the drag
    /// ends; Phase 16l): the copies go where the bounds say, in the target parent (else the original's), and the originals
    /// stay; one undo step.
    /// </summary>
    public bool? Copy { get; init; }
}

/// <summary>Cancels a drag.</summary>
[RpcMethod("drag/cancel", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record DragCancelParams
{
    /// <summary>Gets the drag session.</summary>
    public required string SessionId { get; init; }
}

/// <summary>
/// The designer's snapping and grid options (Visual Studio's artboard toolbar: Snap to gridlines, Snap to snaplines,
/// Show snapping grid). They are kept per server (one user, one machine): every designer and panel of the server
/// shares them, and every session gets <c>designer/optionsChanged</c> when they change.
/// </summary>
public sealed record DesignerOptions
{
    /// <summary>Gets a value indicating whether moves and resizes snap to the grid (off by default, as in Visual Studio).</summary>
    public required bool SnapToGrid { get; init; }

    /// <summary>Gets a value indicating whether drags snap to the snap lines of nearby components (on by default).</summary>
    public required bool SnapToSnapLines { get; init; }

    /// <summary>Gets a value indicating whether the artboard draws the snapping grid (off by default).</summary>
    public required bool ShowGrid { get; init; }

    /// <summary>Gets the grid size in design units (default 8, from 2 to 100).</summary>
    public required double GridSize { get; init; }

    /// <summary>
    /// Gets the options' version: the server adds one with every change. The result of <c>designer/options</c> and
    /// the notifications can reach a client in either order, so a client ignores options older than the ones it has.
    /// </summary>
    public required long Version { get; init; }
}

/// <summary>
/// Reads the designer's options, or changes the ones given (null members keep their value), and returns them. A
/// change reaches every session of the server as <c>designer/optionsChanged</c>; the next drag package carries it.
/// </summary>
[RpcMethod("designer/options", RpcMessageKind.Request, Result = typeof(DesignerOptions))]
public sealed record DesignerOptionsParams
{
    /// <summary>Gets the new value of <see cref="DesignerOptions.SnapToGrid"/>, if it changes.</summary>
    public bool? SnapToGrid { get; init; }

    /// <summary>Gets the new value of <see cref="DesignerOptions.SnapToSnapLines"/>, if it changes.</summary>
    public bool? SnapToSnapLines { get; init; }

    /// <summary>Gets the new value of <see cref="DesignerOptions.ShowGrid"/>, if it changes.</summary>
    public bool? ShowGrid { get; init; }

    /// <summary>Gets the new value of <see cref="DesignerOptions.GridSize"/>, if it changes.</summary>
    public double? GridSize { get; init; }
}

/// <summary>The designer's options changed (from a toolbar, a host's settings, or another session).</summary>
[RpcMethod("designer/optionsChanged", RpcMessageKind.ServerNotification)]
public sealed record DesignerOptionsChangedParams
{
    /// <summary>Gets the options now.</summary>
    public required DesignerOptions Options { get; init; }
}
