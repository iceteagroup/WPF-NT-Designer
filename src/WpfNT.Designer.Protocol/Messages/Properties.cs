// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>Where a property's current value comes from.</summary>
public enum PropertyValueSource
{
    /// <summary>The default value.</summary>
    [JsonStringEnumMemberName("default")]
    Default,

    /// <summary>Set locally, written in source.</summary>
    [JsonStringEnumMemberName("local")]
    Local,

    /// <summary>Set by a style (WPF).</summary>
    [JsonStringEnumMemberName("style")]
    Style,

    /// <summary>Inherited from a parent (ambient or inherited dependency property).</summary>
    [JsonStringEnumMemberName("inherited")]
    Inherited,

    /// <summary>Produced by a binding or other expression (WPF).</summary>
    [JsonStringEnumMemberName("expression")]
    Expression,
}

/// <summary>Lists the properties of components (merged for a multi-selection).</summary>
[RpcMethod("property/list", RpcMessageKind.Request, Result = typeof(PropertyListResult))]
public sealed record PropertyListParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the components.</summary>
    public required string[] ComponentIds { get; init; }
}

/// <summary>One property as shown in the property grid.</summary>
public sealed record PropertyInfo
{
    /// <summary>Gets the property name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the category.</summary>
    public required string Category { get; init; }

    /// <summary>Gets the display name of the property type.</summary>
    public required string Type { get; init; }

    /// <summary>Gets the value as JSON, when it has a JSON form.</summary>
    public JsonElement? Value { get; init; }

    /// <summary>Gets the value as displayed (type converter text); null when values differ in a multi-selection.</summary>
    public string? DisplayValue { get; init; }

    /// <summary>Gets a value indicating whether the property is read-only.</summary>
    public required bool IsReadOnly { get; init; }

    /// <summary>Gets where the value comes from.</summary>
    public required PropertyValueSource ValueSource { get; init; }

    /// <summary>Gets a value indicating whether a streamed editor exists (<c>property/openEditor</c>).</summary>
    public required bool HasEditor { get; init; }

    /// <summary>Gets the allowed values for enumerations and standard values, if any.</summary>
    public string[]? StandardValues { get; init; }

    /// <summary>Gets a value indicating whether a data binding can be set (a writable dependency property); omitted when not.</summary>
    public bool? IsBindable { get; init; }

    /// <summary>Gets the object markup when the value is written as a property element (a gradient brush), dedented.</summary>
    public string? Markup { get; init; }

    /// <summary>
    /// Gets the component id of the object the value is written as (a property element holding one object element),
    /// whose own properties the grid shows as sub-rows (Phase 16n); omitted otherwise.
    /// </summary>
    public string? ObjectId { get; init; }

    /// <summary>Gets the type name of that object (<c>DropShadowEffect</c>); omitted when the value is not an object element.</summary>
    public string? ObjectType { get; init; }

    /// <summary>Gets a value indicating whether "New" can create an object for the value (<c>property/newTypes</c>); omitted when not.</summary>
    public bool? CanCreate { get; init; }

    /// <summary>
    /// Gets a value indicating whether the source sets the property, on at least one of the components (a
    /// multi-selection whose value sources differ still offers Reset, which resets those; Phase 16n); omitted when not.
    /// </summary>
    public bool? IsSet { get; init; }

    /// <summary>
    /// Gets the design-time value (<c>d:Name</c>, Phase 16p) that overrides the property on the surface, as written; the
    /// value shown is the design-time one. Omitted when there is none or several components are listed.
    /// </summary>
    public string? DesignTimeValue { get; init; }

    /// <summary>
    /// Gets a value indicating whether the editor is an extended one (Phase 16d): the row's "…" opens its extended part
    /// inline below the row (<c>property/openEditor</c> with <see cref="PropertyOpenEditorParams.Extended"/>); omitted when not.
    /// </summary>
    public bool? ExtendedEditor { get; init; }

    /// <summary>
    /// Gets the id of the category editor that takes the property over (<see cref="CategoryEditorInfo.Id"/>, Phase 16d); the
    /// grid lists the row only when it shows all properties. Omitted when none does.
    /// </summary>
    public string? CategoryEditor { get; init; }
}

/// <summary>A category of the property grid that has a category editor (Phase 16d).</summary>
public sealed record PropertyCategory
{
    /// <summary>Gets the category name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the category's editor, shown above its properties (<c>property/openCategoryEditor</c>); omitted when it has none.</summary>
    public CategoryEditorInfo? Editor { get; init; }
}

/// <summary>A category editor (Phase 16d): a streamed surface for a whole category, such as the Text category's font block.</summary>
public sealed record CategoryEditorInfo
{
    /// <summary>Gets the editor's id, for <c>property/openCategoryEditor</c>.</summary>
    public required string Id { get; init; }

    /// <summary>Gets the editor's title.</summary>
    public required string Title { get; init; }
}

/// <summary>An event of the selected components, for the property grid's events tab.</summary>
public sealed record EventInfo
{
    /// <summary>Gets the event name (for example <c>Click</c>).</summary>
    public required string Name { get; init; }

    /// <summary>Gets the category.</summary>
    public required string Category { get; init; }

    /// <summary>Gets the handler wired in the source, or null.</summary>
    public string? Handler { get; init; }
}

/// <summary>Result of <c>property/list</c>.</summary>
public sealed record PropertyListResult
{
    /// <summary>Gets the properties.</summary>
    public required PropertyInfo[] Properties { get; init; }

    /// <summary>Gets the events (only for documents with an <c>x:Class</c> code-behind; empty otherwise).</summary>
    public required EventInfo[] Events { get; init; }

    /// <summary>
    /// Gets what the grid shows: for one component its name and type (<c>ok (Button)</c>, or the type alone), for
    /// several <c>3 controls</c>.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>Gets the type name of the one component (the header's type; Phase 16n); omitted for several.</summary>
    public string? TypeName { get; init; }

    /// <summary>Gets the <c>x:Name</c> or <c>Name</c> of the one component (the header's Name box); omitted when it has none.</summary>
    public string? ComponentName { get; init; }

    /// <summary>Gets the categories that have a category editor, for one component (Phase 16d); omitted when none has.</summary>
    public PropertyCategory[]? Categories { get; init; }
}

/// <summary>
/// Creates an event handler: a stub method in the <c>x:Class</c> code-behind and the attribute that wires it. An
/// existing handler of that name is reused (only the attribute is written).
/// </summary>
[RpcMethod("event/create", RpcMessageKind.Request, Result = typeof(EventCreateResult))]
public sealed record EventCreateParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the component.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets the event name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the handler name, or null for the default <c>&lt;name&gt;_&lt;Event&gt;</c>.</summary>
    public string? Handler { get; init; }
}

/// <summary>Result of <c>event/create</c>.</summary>
public sealed record EventCreateResult
{
    /// <summary>Gets the handler name.</summary>
    public required string Handler { get; init; }

    /// <summary>Gets the code-behind file that holds the handler.</summary>
    public required string CodePath { get; init; }

    /// <summary>Gets the 1-based line of the handler in the code-behind (for "view code").</summary>
    public required int Line { get; init; }

    /// <summary>Gets the 1-based column of the handler's name on <see cref="Line"/> (Phase 16q: the host opens the code there).</summary>
    public int? Column { get; init; }
}

/// <summary>
/// Finds a XAML document's code-behind (<c>.xaml.cs</c> or <c>.xaml.vb</c>, next to the document) for View Code (F7)
/// and for opening a handler (Phase 16q): the file, and the line and column of a handler or of the x:Class.
/// </summary>
[RpcMethod("code/locate", RpcMessageKind.Request, Result = typeof(CodeLocateResult))]
public sealed record CodeLocateParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets a handler (method) to find; the class when omitted or not found.</summary>
    public string? Handler { get; init; }

    /// <summary>Gets a value indicating whether to return the file's text (standalone shows it read-only).</summary>
    public bool? IncludeText { get; init; }
}

/// <summary>Result of <c>code/locate</c>.</summary>
public sealed record CodeLocateResult
{
    /// <summary>Gets the code-behind file.</summary>
    public required string Path { get; init; }

    /// <summary>Gets the 1-based line of the handler, or of the class.</summary>
    public required int Line { get; init; }

    /// <summary>Gets the 1-based column of the handler's or the class's name.</summary>
    public required int Column { get; init; }

    /// <summary>Gets the file's text when asked for.</summary>
    public string? Text { get; init; }
}

/// <summary>Sets a property on components.</summary>
[RpcMethod("property/set", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record PropertySetParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the components.</summary>
    public required string[] ComponentIds { get; init; }

    /// <summary>Gets the property name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the new value as JSON (null resets the property).</summary>
    public JsonElement? Value { get; init; }

    /// <summary>Gets the new value as text, converted with the property's type converter.</summary>
    public string? Text { get; init; }

    /// <summary>
    /// Gets the new value as object markup (a gradient brush), written as a property element in place of an
    /// attribute; nested lines are indented with four spaces per level (the server uses the document's indentation).
    /// </summary>
    public string? Markup { get; init; }

    /// <summary>
    /// Gets a value indicating whether to set the design-time value (<c>d:Name</c>, Phase 16p) instead of the property:
    /// Text writes it (declaring the <c>d</c> and <c>mc</c> namespaces when missing), no Text removes it.
    /// </summary>
    public bool? DesignTime { get; init; }
}

/// <summary>
/// Sets several properties of components in one undo step (Phase 14): each checked like <c>property/set</c>; when one is
/// refused nothing is written.
/// </summary>
[RpcMethod("property/setMany", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record PropertySetManyParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the components.</summary>
    public required string[] ComponentIds { get; init; }

    /// <summary>Gets the values, written in order.</summary>
    public required PropertyValue[] Values { get; init; }
}

/// <summary>Opens a property editor as a streamed surface.</summary>
[RpcMethod("property/openEditor", RpcMessageKind.Request, Result = typeof(PropertyOpenEditorResult))]
public sealed record PropertyOpenEditorParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the components.</summary>
    public required string[] ComponentIds { get; init; }

    /// <summary>Gets the property name.</summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets a value indicating whether to open the extended part of an extended editor (<see cref="PropertyInfo.ExtendedEditor"/>,
    /// Phase 16d) rather than its inline part or a dialog editor's content.
    /// </summary>
    public bool? Extended { get; init; }

    /// <summary>Gets the colours the editor is drawn with (the designer's theme); omitted, a light theme.</summary>
    public EditorTheme? Theme { get; init; }
}

/// <summary>
/// Opens a category editor of one component as a streamed surface (Phase 16d), like <c>property/openEditor</c>: input
/// goes to it with <c>input/pointer</c> and <c>input/key</c>, each change it makes is one undo step in the document, and
/// it is closed with <c>document/close</c>.
/// </summary>
[RpcMethod("property/openCategoryEditor", RpcMessageKind.Request, Result = typeof(PropertyOpenEditorResult))]
public sealed record PropertyOpenCategoryEditorParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the component.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets the editor's id (<see cref="CategoryEditorInfo.Id"/>).</summary>
    public required string EditorId { get; init; }

    /// <summary>Gets the colours the editor is drawn with (the designer's theme); omitted, a light theme.</summary>
    public EditorTheme? Theme { get; init; }
}

/// <summary>
/// The colours an editor surface (a property, category, extended or dialog editor) is drawn with, so it matches the
/// designer's theme around it: the editor's background and text, its boxes, lists and buttons, their border, the
/// selection (and a pressed or checked button), disabled text, the pointer's hover and the accent of the keyboard focus. Colours are <c>#rrggbb</c>; one
/// that is missing or does not parse takes <see cref="Kind"/>'s default.
/// </summary>
public sealed record EditorTheme
{
    /// <summary>Gets the theme the colours belong to; it gives the defaults.</summary>
    public required ThemeKind Kind { get; init; }

    /// <summary>Gets the background behind the editor.</summary>
    public string? Background { get; init; }

    /// <summary>Gets the text colour.</summary>
    public string? Foreground { get; init; }

    /// <summary>Gets the background of boxes, lists and buttons.</summary>
    public string? ControlBackground { get; init; }

    /// <summary>Gets the border of boxes, lists and buttons.</summary>
    public string? Border { get; init; }

    /// <summary>Gets the selection's background (also a pressed or checked button).</summary>
    public string? SelectionBackground { get; init; }

    /// <summary>Gets the selection's text colour.</summary>
    public string? SelectionForeground { get; init; }

    /// <summary>Gets the colour of disabled text.</summary>
    public string? Muted { get; init; }

    /// <summary>Gets the background of what the pointer is over.</summary>
    public string? Hover { get; init; }

    /// <summary>Gets the accent: the keyboard focus, the default button and what the pointer is over are outlined in it.</summary>
    public string? Accent { get; init; }
}

/// <summary>
/// Draws an open editor surface with new colours (the designer's theme changed): it keeps its state and redraws; later
/// frames, also after the editor is rebuilt or the surface host restarts, use them.
/// </summary>
[RpcMethod("editor/setTheme", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record EditorSetThemeParams
{
    /// <summary>Gets the editor surface's document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the colours.</summary>
    public required EditorTheme Theme { get; init; }
}

/// <summary>Result of <c>property/openEditor</c>.</summary>
public sealed record PropertyOpenEditorResult
{
    /// <summary>Gets the document identifier of the editor surface.</summary>
    public required int EditorDocumentId { get; init; }

    /// <summary>Gets the editor's size in design units.</summary>
    public required Size Size { get; init; }
}

/// <summary>
/// Turns a property's binding or resource reference into its current value, written as text (the property grid's
/// Convert to Local Value; Phase 16n). Refused when the current value has no text form. One undo step for all components.
/// </summary>
[RpcMethod("property/convertToLocal", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record PropertyConvertToLocalParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the components.</summary>
    public required string[] ComponentIds { get; init; }

    /// <summary>Gets the property name.</summary>
    public required string Name { get; init; }
}

/// <summary>
/// Finds where a property is written in the source (Go To Source), or where the resource its value refers to is
/// defined (Edit Resource; Phase 16n).
/// </summary>
[RpcMethod("property/locate", RpcMessageKind.Request, Result = typeof(PropertyLocateResult))]
public sealed record PropertyLocateParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the component.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets the property name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets a value indicating whether to find the definition of the resource the value refers to, rather than the property.</summary>
    public bool? Resource { get; init; }
}

/// <summary>Result of <c>property/locate</c>.</summary>
public sealed record PropertyLocateResult
{
    /// <summary>Gets the file.</summary>
    public required string Path { get; init; }

    /// <summary>Gets the 1-based line.</summary>
    public required int Line { get; init; }

    /// <summary>Gets the 1-based column.</summary>
    public required int Column { get; init; }

    /// <summary>Gets the offset of the span in the document's text.</summary>
    public required int Start { get; init; }

    /// <summary>Gets the length of the span.</summary>
    public required int Length { get; init; }
}

/// <summary>Lists the types "New" can create for a property (Phase 16n): built-in, toolbox and project types assignable to it.</summary>
[RpcMethod("property/newTypes", RpcMessageKind.Request, Result = typeof(PropertyNewTypesResult))]
public sealed record PropertyNewTypesParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the component.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets the property name.</summary>
    public required string Name { get; init; }
}

/// <summary>A type "New" offers.</summary>
public sealed record NewTypeInfo
{
    /// <summary>Gets the type's id for <c>property/new</c> (<c>assembly:Namespace.Type</c>).</summary>
    public required string TypeId { get; init; }

    /// <summary>Gets the type name.</summary>
    public required string Name { get; init; }
}

/// <summary>Result of <c>property/newTypes</c>.</summary>
public sealed record PropertyNewTypesResult
{
    /// <summary>Gets the types, the property's own first, then by name.</summary>
    public required NewTypeInfo[] Types { get; init; }
}

/// <summary>
/// Sets a property to a new object of a type (Phase 16n), written as a property element holding the empty object element
/// (<c>&lt;Button.ToolTip&gt;&lt;ToolTip/&gt;&lt;/Button.ToolTip&gt;</c>), with the type's namespace declared when needed. One undo step.
/// </summary>
[RpcMethod("property/new", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record PropertyNewParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the components.</summary>
    public required string[] ComponentIds { get; init; }

    /// <summary>Gets the property name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the type (a <see cref="NewTypeInfo.TypeId"/>).</summary>
    public required string TypeId { get; init; }
}

/// <summary>
/// Edits a Transform property (RenderTransform, LayoutTransform) with Visual Studio's Transform editor (Phase 16n). Each
/// value names a transform's property (<c>RotateTransform.Angle</c>, <c>ScaleTransform.ScaleX</c>, …) with its text, or
/// null for the default. An existing transform (single or a group in any order) is edited in place; a missing one is
/// added; with no transform yet, Visual Studio's <c>TransformGroup</c> is written. One undo step.
/// </summary>
[RpcMethod("property/setTransform", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record PropertySetTransformParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the components.</summary>
    public required string[] ComponentIds { get; init; }

    /// <summary>Gets the property name (<c>RenderTransform</c> or <c>LayoutTransform</c>).</summary>
    public required string Name { get; init; }

    /// <summary>Gets the values.</summary>
    public required PropertyValue[] Values { get; init; }
}
