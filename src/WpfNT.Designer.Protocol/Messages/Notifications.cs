// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json.Serialization;

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>Kind of glyph drawn by the client.</summary>
public enum GlyphKind
{
    /// <summary>Selection border.</summary>
    [JsonStringEnumMemberName("selectionBorder")]
    SelectionBorder,

    /// <summary>Resize grab handle.</summary>
    [JsonStringEnumMemberName("grabHandle")]
    GrabHandle,

    /// <summary>Smart-tag button.</summary>
    [JsonStringEnumMemberName("smartTag")]
    SmartTag,

    /// <summary>A margin/alignment pin: a line from the element's side to its cell edge; click toggles it.</summary>
    [JsonStringEnumMemberName("alignmentPin")]
    AlignmentPin,

    /// <summary>Container move handle.</summary>
    [JsonStringEnumMemberName("containerMove")]
    ContainerMove,

    /// <summary>Lock indicator.</summary>
    [JsonStringEnumMemberName("lock")]
    Lock,

    /// <summary>
    /// The dotted design-time outline of a container that draws no border of its own (a Panel, a Border without one), so
    /// it can be seen on the surface whether it is selected or not.
    /// </summary>
    [JsonStringEnumMemberName("designBorder")]
    DesignBorder,

    /// <summary>Marks a selected element that comes from the XAML of the root's base class (visual inheritance).</summary>
    [JsonStringEnumMemberName("inherited")]
    Inherited,
}

/// <summary>A glyph the client draws and hit-tests locally.</summary>
public sealed record Glyph
{
    /// <summary>Gets the glyph identifier.</summary>
    public required string Id { get; init; }

    /// <summary>Gets the kind.</summary>
    public required GlyphKind Kind { get; init; }

    /// <summary>Gets the rectangle in design units.</summary>
    public required Rect Rect { get; init; }

    /// <summary>Gets the CSS cursor shown over the glyph.</summary>
    public required string Cursor { get; init; }

    /// <summary>Gets the component the glyph belongs to.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets a value indicating whether the component is the primary selection.</summary>
    public required bool IsPrimary { get; init; }

    /// <summary>Gets the resize handle name for grab handles (for example <c>bottomRight</c>), or the side of an alignment pin.</summary>
    public string? Handle { get; init; }

    /// <summary>Gets a value indicating whether an alignment pin is on (the element is aligned to that side).</summary>
    public bool? Active { get; init; }
}

/// <summary>Replaces the client's glyphs for a document.</summary>
[RpcMethod("glyphs/update", RpcMessageKind.ServerNotification)]
public sealed record GlyphsUpdateParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the glyphs.</summary>
    public required Glyph[] Glyphs { get; init; }
}

/// <summary>The document's dirty state changed.</summary>
[RpcMethod("document/dirtyChanged", RpcMessageKind.ServerNotification)]
public sealed record DirtyChangedParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets a value indicating whether the document has unsaved changes.</summary>
    public required bool IsDirty { get; init; }
}

/// <summary>A minimal text edit: replace <see cref="Length"/> UTF-16 code units at <see cref="Start"/>.</summary>
public sealed record TextEdit
{
    /// <summary>Gets the start offset in UTF-16 code units.</summary>
    public required int Start { get; init; }

    /// <summary>Gets the number of code units replaced.</summary>
    public required int Length { get; init; }

    /// <summary>Gets the replacement text.</summary>
    public required string NewText { get; init; }
}

/// <summary>The designer changed source text; hosts apply the edits through the IDE's buffer.</summary>
[RpcMethod("document/sourceChanged", RpcMessageKind.ServerNotification)]
public sealed record SourceChangedParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the changed file.</summary>
    public required string Path { get; init; }

    /// <summary>
    /// Gets the edits, in order, each against the text produced by the previous ones. None means "read the text again"
    ///: the text did not change, but a client's typing that did not parse (the split view's pane) was replaced
    /// by it; sent only then, and never to the sender or to IDE hosts (<c>hostEditsFiles</c>).
    /// </summary>
    public required TextEdit[] Edits { get; init; }

    /// <summary>
    /// Gets the SHA-256 (lower-case hex, of the UTF-8 text) of the text the edits apply to (Phase 16g). A host whose
    /// last agreed text has another hash does not apply them and sends its buffer instead.
    /// </summary>
    public string? BaseHash { get; init; }
}

/// <summary>Replaces the diagnostics of a document.</summary>
[RpcMethod("diagnostics/update", RpcMessageKind.ServerNotification)]
public sealed record DiagnosticsUpdateParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the diagnostics.</summary>
    public required Diagnostic[] Diagnostics { get; init; }

    /// <summary>
    /// Gets whether the surface still shows the last text that loaded, because the current text cannot be loaded (a
    /// syntax error typed in the IDE); the diagnostics say why.
    /// </summary>
    public bool? Stale { get; init; }
}

/// <summary>The design surface changed size.</summary>
[RpcMethod("surface/sizeChanged", RpcMessageKind.ServerNotification)]
public sealed record SurfaceSizeChangedParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the new root bounds in design units.</summary>
    public required Rect RootBounds { get; init; }
}

/// <summary>
/// An editor surface (a property, category or extended editor) was opened again after the surface host restarted (a
/// rebuild of the project, Reload designer, Disable project code; Phase 16h). Its document id stays the same and input
/// still goes to it; the client redraws it at <see cref="Size"/> (frames follow, the next one full).
/// </summary>
[RpcMethod("editor/surfaceReset", RpcMessageKind.ServerNotification)]
public sealed record EditorSurfaceResetParams
{
    /// <summary>Gets the editor surface's document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the editor's size in design units.</summary>
    public required Size Size { get; init; }
}

/// <summary>
/// An editor surface could not be opened again after the surface host restarted (Phase 16h): the element it edits was
/// removed, or no longer has the editor. The server closed it; its id is no longer valid and the client closes its dialog.
/// </summary>
[RpcMethod("editor/surfaceClosed", RpcMessageKind.ServerNotification)]
public sealed record EditorSurfaceClosedParams
{
    /// <summary>Gets the editor surface's document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets why, for people.</summary>
    public required string Message { get; init; }
}

/// <summary>
/// The live view of a document changed without a source change (a design-time view such as the shown tab): bounds in
/// the outline may differ, so clients read it again.
/// </summary>
[RpcMethod("document/viewChanged", RpcMessageKind.ServerNotification)]
public sealed record DocumentViewChangedParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }
}

/// <summary>
/// A document this session attached to was closed by the session that opened it (or that session ended); its
/// identifier is no longer valid here.
/// </summary>
[RpcMethod("document/closed", RpcMessageKind.ServerNotification)]
public sealed record DocumentClosedParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }
}
