// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json.Serialization;

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>Opens a source document on the design surface.</summary>
[RpcMethod("document/open", RpcMessageKind.Request, Result = typeof(DocumentOpenResult))]
public sealed record DocumentOpenParams
{
    /// <summary>Gets the path of the file to open.</summary>
    public required string Path { get; init; }
}

/// <summary>Result of <c>document/open</c>.</summary>
public sealed record DocumentOpenResult
{
    /// <summary>Gets the document identifier used by every later message and frame.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the bounds of the root element in design units.</summary>
    public required Rect RootBounds { get; init; }

    /// <summary>Gets problems found while loading.</summary>
    public required Diagnostic[] Diagnostics { get; init; }
}

/// <summary>
/// Attaches this session to a document another session opened (a panel client such as a property grid, toolbox or
/// outline in an IDE tool window). The session then receives the document's notifications (selection, source, dirty
/// and view changes) and may send the same requests as the session that opened it; it receives no frames.
/// </summary>
[RpcMethod("document/attach", RpcMessageKind.Request, Result = typeof(DocumentAttachResult))]
public sealed record DocumentAttachParams
{
    /// <summary>Gets the document, as returned by <c>document/open</c> to the session that opened it.</summary>
    public required int DocumentId { get; init; }
}

/// <summary>Result of <c>document/attach</c>.</summary>
public sealed record DocumentAttachResult
{
    /// <summary>Gets the document identifier (the same in every session).</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the bounds of the root element in design units.</summary>
    public required Rect RootBounds { get; init; }

    /// <summary>Gets a value indicating whether the document can be edited (a well-formed XAML file).</summary>
    public required bool Editable { get; init; }

    /// <summary>Gets the identifiers of the components selected now.</summary>
    public required string[] Selection { get; init; }
}

/// <summary>
/// The IDE's buffer of a document changed outside the designer (typing in the text editor, the IDE's undo and redo,
/// a checkout): the server takes <see cref="Text"/> as the document's source, reloads the surface and notifies the
/// other clients. The session that sent it gets no <c>document/sourceChanged</c> for it. Text that does not parse is
/// reported with <c>diagnostics/update</c> and the surface keeps the last text that did.
/// </summary>
[RpcMethod("document/update", RpcMessageKind.Request, Result = typeof(DocumentUpdateResult))]
public sealed record DocumentUpdateParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the whole source text of the buffer.</summary>
    public required string Text { get; init; }

    /// <summary>
    /// Gets the SHA-256 (lower-case hex, of the UTF-8 text) of the text the sender believes the designer has, the one it
    /// last agreed on (Phase 16g). When the designer's text has another hash (a designer edit the sender has not taken
    /// into account came in between), the designer re-applies those edits on the update's text when they do not overlap
    /// its change (rebased), takes the update and drops them when they do (Phase 16h), and otherwise (a base it
    /// does not know, or an update that brings nothing new) does not take it: the result carries its text. Without it
    /// (the first sync, the split view's pane) the text is always taken.
    /// </summary>
    public string? BaseHash { get; init; }
}

/// <summary>Result of <c>document/update</c>.</summary>
public sealed record DocumentUpdateResult
{
    /// <summary>
    /// Gets a value indicating whether the update was refused because its <see cref="DocumentUpdateParams.BaseHash"/> is
    /// not the designer's text (null or false: taken).
    /// </summary>
    public bool? Stale { get; init; }

    /// <summary>
    /// Gets the designer's text when the update was refused (the sender agrees on it, then sends its buffer again with
    /// this text's hash as base), or the text the designer took when the update was <see cref="Rebased"/>.
    /// </summary>
    public string? Text { get; init; }

    /// <summary>
    /// Gets a value indicating whether the update's base was a text the designer had before edits the sender had not
    /// applied yet, and those edits were re-applied on the update's text because none of them overlaps the sender's
    /// change (Phase 16h). <see cref="Text"/> is then the designer's new text: the sender applies the difference
    /// between the text it sent and that one to its buffer when the buffer is still the text it sent.
    /// </summary>
    public bool? Rebased { get; init; }

    /// <summary>
    /// Gets a value indicating whether the designer's edits that the sender had not applied yet overlap the sender's
    /// change and were dropped (Phase 16h): the update's text was taken as it is, and the problems strip says
    /// the edit was not applied.
    /// </summary>
    public bool? Dropped { get; init; }
}

/// <summary>
/// Sets how the surface shows a document. <see cref="ShowHiddenElements"/>: the designer shadows <c>Visibility</c>,
/// so elements whose source sets it to Hidden or Collapsed are shown on the surface (true, the default) or hidden as
/// they will be at run time (false). The source never changes; clients get <c>document/viewChanged</c>.
/// </summary>
[RpcMethod("view/options", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record ViewOptionsParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets a value indicating whether elements hidden in the source are shown on the surface.</summary>
    public required bool ShowHiddenElements { get; init; }
}

/// <summary>
/// Scrolls the content of a ScrollViewer on the surface (Phase 16e): the wheel over a selected ScrollViewer, or over one
/// that holds the selection, scrolls it instead of the surface. The offset is design-time view state: it is kept across
/// reloads and never written to the source. Clients get <c>document/viewChanged</c> and a frame of what moved.
/// </summary>
[RpcMethod("view/scroll", RpcMessageKind.Request, Result = typeof(ViewScrollResult))]
public sealed record ViewScrollParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the ScrollViewer (<see cref="OutlineNode.IsScrollViewer"/>).</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets how far to scroll right, design units (negative: left).</summary>
    public required double DeltaX { get; init; }

    /// <summary>Gets how far to scroll down, design units (negative: up).</summary>
    public required double DeltaY { get; init; }
}

/// <summary>The outcome of <c>view/scroll</c>.</summary>
public sealed record ViewScrollResult
{
    /// <summary>Gets a value indicating whether the content moved (false at the end of the scroll range).</summary>
    public required bool Scrolled { get; init; }
}

/// <summary>
/// Enters or leaves a control's template (Visual Studio's Edit Template &gt; Edit Current; Phase 15g). With
/// <see cref="ComponentId"/>, the designer edits the parts of that Control's ControlTemplate, which must be in this
/// document (inline, a keyed resource, or a Style's Template setter): the outline lists them under the control
/// (<see cref="OutlineNode.TemplateOf"/>), and hit tests find only them. Without it, the designer returns to the document.
/// Clients get <c>document/viewChanged</c>; the scope ends by itself when an edit removes the template.
/// When the control's template is a resource of App.xaml or of a merged resource dictionary (Phase 15h), the result
/// names that file and the key instead, and the client opens the file's designer with <see cref="TemplateKey"/>, as
/// Visual Studio opens the dictionary. With <see cref="TemplateKey"/>, a document's own keyed ControlTemplate (or the
/// template of a keyed Style) is entered; one in a resource dictionary or App.xaml is shown on a preview control.
/// </summary>
[RpcMethod("view/templateScope", RpcMessageKind.Request, Result = typeof(TemplateScopeResult))]
public sealed record TemplateScopeParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the Control whose template to edit, or null to return to the document.</summary>
    public string? ComponentId { get; init; }

    /// <summary>Gets the key of a ControlTemplate (or of a Style with a Template setter) of this document to edit.</summary>
    public string? TemplateKey { get; init; }

    /// <summary>
    /// Gets the template property of <see cref="ComponentId"/> to edit (Edit Additional Templates &gt; Edit Current;
    /// Phase 16q): <c>ItemTemplate</c>, <c>ContentTemplate</c> or <c>HeaderTemplate</c> (a DataTemplate, shown on the
    /// first item, or on a sample item of the design-time data) or <c>ItemsPanel</c>; the control's <c>Template</c>
    /// when omitted.
    /// </summary>
    public string? TemplateProperty { get; init; }
}

/// <summary>The outcome of <c>view/templateScope</c>.</summary>
public sealed record TemplateScopeResult
{
    /// <summary>Gets the file that holds the control's template, when it is not this document (the scope is unchanged).</summary>
    public string? Path { get; init; }

    /// <summary>Gets the template's key in <see cref="Path"/>, for <see cref="TemplateScopeParams.TemplateKey"/> there.</summary>
    public string? TemplateKey { get; init; }
}

/// <summary>Gets a document's current source text (with unsaved designer edits), for showing the XAML.</summary>
[RpcMethod("document/text", RpcMessageKind.Request, Result = typeof(DocumentTextResult))]
public sealed record DocumentTextParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }
}

/// <summary>Result of <c>document/text</c>.</summary>
public sealed record DocumentTextResult
{
    /// <summary>Gets the file's path.</summary>
    public required string Path { get; init; }

    /// <summary>Gets the source text.</summary>
    public required string Text { get; init; }
}

/// <summary>Saves a document.</summary>
[RpcMethod("document/save", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record DocumentSaveParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }
}

/// <summary>Lists the document's components as a tree, for the document outline and the selection info.</summary>
[RpcMethod("document/outline", RpcMessageKind.Request, Result = typeof(DocumentOutlineResult))]
public sealed record DocumentOutlineParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }
}

/// <summary>One component in the document outline.</summary>
public sealed record OutlineNode
{
    /// <summary>Gets the component.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets the parent component, or null for the root.</summary>
    public string? ParentId { get; init; }

    /// <summary>Gets the element's type name as written in the source (for example <c>Button</c> or <c>local:Badge</c>).</summary>
    public required string TypeName { get; init; }

    /// <summary>Gets the element's <c>x:Name</c> or <c>Name</c>, if any.</summary>
    public string? Name { get; init; }

    /// <summary>Gets the element's bounds on the surface (design units), if it has any.</summary>
    public Rect? Bounds { get; init; }

    /// <summary>Gets a value indicating whether the element can take (another) child: a drop target in the outline.</summary>
    public required bool AcceptsChildren { get; init; }

    /// <summary>Gets a value indicating whether the element takes keyboard focus with Tab (for the tab order view).</summary>
    public required bool IsTabStop { get; init; }

    /// <summary>Gets the element's <c>TabIndex</c> as set in the source, if any.</summary>
    public int? TabIndex { get; init; }

    /// <summary>Gets a Grid's column edges (x, root coordinates, first to last), for its rails; null for other elements.</summary>
    public double[]? Columns { get; init; }

    /// <summary>Gets a Grid's row edges (y, root coordinates, first to last), for its rails; null for other elements.</summary>
    public double[]? Rows { get; init; }

    /// <summary>
    /// Gets a Grid's column widths as written ("100", "2*", "Auto"; "*" when a definition has none), one per
    /// ColumnDefinition, empty without definitions; null for other elements (Phase 15a).
    /// </summary>
    public string[]? ColumnSizes { get; init; }

    /// <summary>Gets a Grid's row heights as written, like <see cref="ColumnSizes"/>.</summary>
    public string[]? RowSizes { get; init; }

    /// <summary>Gets true for a Control, which has a template to edit (Edit Template; Phase 15b); null otherwise.</summary>
    public bool? IsControl { get; init; }

    /// <summary>
    /// Gets true for a ScrollViewer, whose content the wheel scrolls while it or an element inside it is selected
    /// (<c>view/scroll</c>, Phase 16e); null otherwise.
    /// </summary>
    public bool? IsScrollViewer { get; init; }

    /// <summary>
    /// Gets where the element starts in the document's text (UTF-16 offset, as <c>document/text</c> returns it), for the
    /// split view's XAML pane (Phase 15c).
    /// </summary>
    public int? SourceStart { get; init; }

    /// <summary>Gets the length of the element's text, start tag to end tag.</summary>
    public int? SourceLength { get; init; }

    /// <summary>
    /// Gets, for a part of the template being edited (<c>view/templateScope</c>; Phase 15g), the Control whose template
    /// it is; null for the document's own elements.
    /// </summary>
    public string? TemplateOf { get; init; }

    /// <summary>
    /// Gets true when the element itself is hidden on the surface at design time (<c>d:IsHidden="True"</c>, the
    /// outline's eye; Phase 16m); null otherwise. Its children are hidden with it without carrying the flag.
    /// </summary>
    public bool? IsHidden { get; init; }

    /// <summary>
    /// Gets true when the element itself is locked (<c>d:IsLocked="True"</c>, the outline's padlock; Phase 16m): it can
    /// be selected but not moved, resized or deleted; null otherwise. Its children are locked with it without the flag.
    /// </summary>
    public bool? IsLocked { get; init; }

    /// <summary>
    /// Gets true when the element comes from the XAML of the root's base class (visual inheritance): it can be changed but
    /// not deleted, copied, renamed or taken out of its parent; null otherwise.
    /// </summary>
    public bool? IsInherited { get; init; }

    /// <summary>Gets true when its class keeps the inherited element private: it is shown, but cannot be changed; null otherwise.</summary>
    public bool? IsReadOnly { get; init; }

    /// <summary>
    /// Gets, for a child of a Grid, its cell as written (<c>Grid.Row</c>, <c>Grid.Column</c> and their spans; Phase
    /// 16m), for the rails' Select Row and the Grid Layout menu; null for other elements.
    /// </summary>
    public GridCell? GridCell { get; init; }

    /// <summary>
    /// Gets the template properties Edit Additional Templates offers for the element (Phase 16q), in menu order:
    /// <c>ItemTemplate</c>, <c>ItemContainerStyle</c> and <c>ItemsPanel</c> for an ItemsControl, <c>ContentTemplate</c>
    /// for a TabControl, <c>HeaderTemplate</c> for a headered control; null when there are none.
    /// </summary>
    public string[]? AdditionalTemplates { get; init; }

    /// <summary>
    /// Gets the event a double-click on the element creates a handler for (Phase 16l): the nearest
    /// <c>[DefaultEvent]</c> of its type that names one of its events (Click for a Button, SelectionChanged for a
    /// ComboBox), else <c>Loaded</c> for the root only; null for other elements without one (a double-click on them writes
    /// nothing).
    /// </summary>
    public string? DefaultEvent { get; init; }
}

/// <summary>The cell of a Grid's child as written in the source (unset row and column are 0, unset spans 1).</summary>
public sealed record GridCell
{
    /// <summary>Gets <c>Grid.Row</c>.</summary>
    public required int Row { get; init; }

    /// <summary>Gets <c>Grid.Column</c>.</summary>
    public required int Column { get; init; }

    /// <summary>Gets <c>Grid.RowSpan</c>.</summary>
    public required int RowSpan { get; init; }

    /// <summary>Gets <c>Grid.ColumnSpan</c>.</summary>
    public required int ColumnSpan { get; init; }
}

/// <summary>Which tracks of a Grid a <c>grid/track</c> request changes.</summary>
public enum GridTrackKind
{
    /// <summary>Rows.</summary>
    [JsonStringEnumMemberName("row")]
    Row,

    /// <summary>Columns.</summary>
    [JsonStringEnumMemberName("column")]
    Column,
}

/// <summary>What a <c>grid/track</c> request does.</summary>
public enum GridTrackAction
{
    /// <summary>Insert a track by splitting the one under <c>position</c>.</summary>
    [JsonStringEnumMemberName("insert")]
    Insert,

    /// <summary>Remove track <c>index</c>.</summary>
    [JsonStringEnumMemberName("remove")]
    Remove,

    /// <summary>
    /// Set track <c>index</c> to <c>size</c>: two adjacent star tracks are resized together and stay stars (their sum
    /// kept); otherwise the track gets that many pixels.
    /// </summary>
    [JsonStringEnumMemberName("resize")]
    Resize,

    /// <summary>Make track <c>index</c> a pixel, star or Auto track (<c>sizeKind</c>), keeping its current size (Phase 15a).</summary>
    [JsonStringEnumMemberName("setKind")]
    SetKind,

    /// <summary>
    /// Insert a new track before track <c>index</c> (Visual Studio's Insert Row/Column Before; Phase 16m), with the size
    /// track <c>index</c> has as written; children from that track on move one track on.
    /// </summary>
    [JsonStringEnumMemberName("insertBefore")]
    InsertBefore,

    /// <summary>Insert a new track after track <c>index</c> (Insert Row/Column After), like <see cref="InsertBefore"/>.</summary>
    [JsonStringEnumMemberName("insertAfter")]
    InsertAfter,

    /// <summary>
    /// Swap track <c>index</c> with the one before it (Move Row/Column Before): the definitions trade places and the
    /// children of both tracks are renumbered, in one edit.
    /// </summary>
    [JsonStringEnumMemberName("moveBefore")]
    MoveBefore,

    /// <summary>Swap track <c>index</c> with the one after it (Move Row/Column After).</summary>
    [JsonStringEnumMemberName("moveAfter")]
    MoveAfter,

    /// <summary>
    /// Delete track <c>index</c> (Delete Row/Column): its children move into the previous track (those of the first
    /// track stay first), as Visual Studio does; the same edit as <see cref="Remove"/>, the rails' ×.
    /// </summary>
    [JsonStringEnumMemberName("delete")]
    Delete,
}

/// <summary>How a Grid track is sized.</summary>
public enum GridTrackSizeKind
{
    /// <summary>A fixed size in pixels.</summary>
    [JsonStringEnumMemberName("pixel")]
    Pixel,

    /// <summary>A share of the remaining space (<c>N*</c>).</summary>
    [JsonStringEnumMemberName("star")]
    Star,

    /// <summary>The size of its content.</summary>
    [JsonStringEnumMemberName("auto")]
    Auto,
}

/// <summary>Edits a Grid's rows or columns (its rails); one undo step.</summary>
[RpcMethod("grid/track", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record GridTrackParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the Grid.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets rows or columns.</summary>
    public required GridTrackKind Kind { get; init; }

    /// <summary>Gets the action.</summary>
    public required GridTrackAction Action { get; init; }

    /// <summary>Gets the split position for insert (root coordinates, design units).</summary>
    public double? Position { get; init; }

    /// <summary>Gets the track for remove, resize, setKind, insertBefore/After, moveBefore/After and delete.</summary>
    public int? Index { get; init; }

    /// <summary>Gets the new size for resize (design units).</summary>
    public double? Size { get; init; }

    /// <summary>Gets the new kind for setKind.</summary>
    public GridTrackSizeKind? SizeKind { get; init; }
}

/// <summary>Result of <c>document/outline</c>: components in document order, parents before children.</summary>
public sealed record DocumentOutlineResult
{
    /// <summary>Gets the components.</summary>
    public required OutlineNode[] Nodes { get; init; }
}

/// <summary>Closes a document.</summary>
[RpcMethod("document/close", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record DocumentCloseParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }
}

/// <summary>Sets the visible viewport; the server renders only this area at <c>zoom * dpr</c>.</summary>
[RpcMethod("viewport/set", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record ViewportSetParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the zoom factor (0.25 to 8).</summary>
    public required double Zoom { get; init; }

    /// <summary>Gets the device pixel ratio.</summary>
    public required double Dpr { get; init; }

    /// <summary>Gets the horizontal scroll offset in design units.</summary>
    public required double ScrollX { get; init; }

    /// <summary>Gets the vertical scroll offset in design units.</summary>
    public required double ScrollY { get; init; }

    /// <summary>Gets the viewport width in CSS pixels.</summary>
    public required double Width { get; init; }

    /// <summary>Gets the viewport height in CSS pixels.</summary>
    public required double Height { get; init; }
}

/// <summary>Acknowledges a painted frame (back-pressure: at most two frames in flight).</summary>
[RpcMethod("frame/ack", RpcMessageKind.ClientNotification)]
public sealed record FrameAckParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the sequence number of the painted frame.</summary>
    public required long Seq { get; init; }
}

/// <summary>Undoes the last transaction.</summary>
[RpcMethod("undo", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record UndoParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }
}

/// <summary>Redoes the last undone transaction.</summary>
[RpcMethod("redo", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record RedoParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }
}

/// <summary>
/// Toggles an alignment pin of an element in a cell (a Grid cell or a single-child container): its alignment and margin
/// change so it stays where it is; one undo step.
/// </summary>
[RpcMethod("layout/pin", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record LayoutPinParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the element.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets the side: left, top, right or bottom.</summary>
    public required string Side { get; init; }
}

/// <summary>
/// A layout command of the surface's context menu (Phase 15a), one undo step: <c>order:front|forward|backward|back</c>
/// (drawing order among siblings, by moving the elements in the source), <c>align:left|center|right|top|middle|bottom</c>
/// and <c>size:width|height|both</c> (to the primary element, the first id), <c>reset:margin|alignment|size|all</c>,
/// <c>group</c> (into a new container of <see cref="ContainerType"/>) or <c>ungroup</c> (one container). The server
/// selects the result: the same elements, the new container, or the ungrouped children.
/// </summary>
[RpcMethod("layout/arrange", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record LayoutArrangeParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the elements, the primary one first.</summary>
    public required string[] ComponentIds { get; init; }

    /// <summary>Gets the command.</summary>
    public required string Command { get; init; }

    /// <summary>Gets the container's type name for <c>group</c>: Border, Canvas, DockPanel, Grid, ScrollViewer, StackPanel, UniformGrid, Viewbox or WrapPanel.</summary>
    public string? ContainerType { get; init; }
}

/// <summary>What <c>resource/create</c> makes (Visual Studio's Edit Style, Edit Template and Convert to New Resource).</summary>
public enum ResourceCreateKind
{
    /// <summary>A copy of the element's current style (Edit Style &gt; Edit a Copy).</summary>
    [JsonStringEnumMemberName("styleCopy")]
    StyleCopy,

    /// <summary>An empty style for the element's type (Edit Style &gt; Create Empty).</summary>
    [JsonStringEnumMemberName("styleEmpty")]
    StyleEmpty,

    /// <summary>
    /// Edit Template &gt; Edit a Copy: as in Visual Studio, a copy of the control's whole current style, its template
    /// included, as a Style resource set with Style (or, for an additional template, a copy of that template).
    /// </summary>
    [JsonStringEnumMemberName("templateCopy")]
    TemplateCopy,

    /// <summary>An empty template with a Grid (Edit Template &gt; Create Empty).</summary>
    [JsonStringEnumMemberName("templateEmpty")]
    TemplateEmpty,

    /// <summary>A property's local value becomes a resource it refers to (Convert to New Resource).</summary>
    [JsonStringEnumMemberName("convert")]
    Convert,
}

/// <summary>
/// Creates a resource for an element in the document root's resources and makes the element use it (Phase 15b), one
/// undo step: a style or template (a copy of the current one, or empty) set with <c>{StaticResource key}</c>, or a
/// property's value moved into a resource. A style without a key applies to every element of its type and is not set
/// on the element.
/// </summary>
[RpcMethod("resource/create", RpcMessageKind.Request, Result = typeof(ResourceCreateResult))]
public sealed record ResourceCreateParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the element.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets what to create.</summary>
    public required ResourceCreateKind Kind { get; init; }

    /// <summary>Gets the x:Key; the server picks one (ButtonStyle1) when missing, except for an implicit style.</summary>
    public string? Key { get; init; }

    /// <summary>Gets a value indicating whether a style applies to every element of its type (no key).</summary>
    public bool? ApplyToAll { get; init; }

    /// <summary>Gets the property whose value becomes a resource (convert), as the property grid names it.</summary>
    public string? PropertyName { get; init; }

    /// <summary>
    /// Gets the file the resource goes to, one of <c>resource/targets</c>' paths (the application's App.xaml or a merged
    /// resource dictionary; Phase 15e); this document's root resources when missing.
    /// </summary>
    public string? TargetPath { get; init; }

    /// <summary>
    /// Gets, for <c>templateCopy</c> and <c>templateEmpty</c>, the template property the resource is for (Visual Studio's
    /// Edit Additional Templates; Phase 16q): <c>ItemTemplate</c>, <c>ItemContainerStyle</c>, <c>ItemsPanel</c>,
    /// <c>ContentTemplate</c> or <c>HeaderTemplate</c>, one of the element's <see cref="OutlineNode.AdditionalTemplates"/>;
    /// the control's <c>Template</c> when omitted.
    /// </summary>
    public string? TemplateProperty { get; init; }

    /// <summary>
    /// Gets, for this document, the element whose resources get the resource (Visual Studio's "Define in: This document"
    /// element choice): the element or one of its ancestors, one of <c>resource/targets</c>' owners; the root when missing.
    /// </summary>
    public string? OwnerId { get; init; }
}

/// <summary>Lists where <c>resource/create</c> can define a resource (Visual Studio's "Define in"; Phase 15e).</summary>
[RpcMethod("resource/targets", RpcMessageKind.Request, Result = typeof(ResourceTargetsResult))]
public sealed record ResourceTargetsParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the element the resource is for; with it, this document's target lists the elements it can go in.</summary>
    public string? ComponentId { get; init; }
}

/// <summary>Result of <c>resource/targets</c>: this document first, then the application and its dictionaries.</summary>
public sealed record ResourceTargetsResult
{
    /// <summary>Gets the targets.</summary>
    public required ResourceTarget[] Targets { get; init; }
}

/// <summary>A place a resource can be defined.</summary>
public sealed record ResourceTarget
{
    /// <summary>Gets the kind: document, application or dictionary.</summary>
    public required string Kind { get; init; }

    /// <summary>Gets the file (application and dictionary); null for this document.</summary>
    public string? Path { get; init; }

    /// <summary>Gets the name to show ("This document", "Application", the dictionary's file name).</summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets, for this document when <c>resource/targets</c> names an element, the elements whose resources can get the
    /// resource: the root first, then each ancestor down to the element itself (Visual Studio's second "Define in" list).
    /// </summary>
    public ResourceOwner[]? Owners { get; init; }
}

/// <summary>An element whose resources can get a new resource.</summary>
public sealed record ResourceOwner
{
    /// <summary>Gets the element.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets the name to show: its type, and its name when it has one ("Grid", "Button ok").</summary>
    public required string Name { get; init; }
}

/// <summary>Result of <c>resource/create</c>.</summary>
public sealed record ResourceCreateResult
{
    /// <summary>Gets the resource's key, or null for an implicit style.</summary>
    public string? Key { get; init; }
}
