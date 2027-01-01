// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json.Serialization;
using WpfNT.Designer.Core.Rendering;

namespace WpfNT.Designer.Core.Hosting;

/// <summary>
/// Operations between the designer server and its surface host process (a private, versionless protocol: both
/// sides are the same build). The server sends one request at a time and reads one response.
/// </summary>
public enum HostOperation
{
    /// <summary>Opens a document (<see cref="HostRequest.Path"/>).</summary>
    Open,

    /// <summary>
    /// Renders a document and encodes the frame against the previous one (dirty tiles, LZ4); the response carries
    /// the frame, or nothing when the surface did not change.
    /// </summary>
    RenderFrame,

    /// <summary>Returns the layout of the document's elements (<see cref="HostResponse.Elements"/>).</summary>
    Layout,

    /// <summary>Rebuilds a document's live tree from new XAML text (<see cref="HostRequest.Text"/>), keeping its id.</summary>
    Reload,

    /// <summary>Runs an edit command through the extensibility API (Phase 6) and returns the new text.</summary>
    Edit,

    /// <summary>Lists the smart-tag actions of an element.</summary>
    Actions,

    /// <summary>Activates the adorners of the primary selection and renders the glyph layer.</summary>
    Adorners,

    /// <summary>Lists the properties and events shared by elements (the property grid).</summary>
    Properties,

    /// <summary>Gets an event's handler parameters (full type names and names) for a stub.</summary>
    EventSignature,

    /// <summary>Injects pointer or keyboard input into an interactive editor surface.</summary>
    Input,

    /// <summary>Closes a document.</summary>
    Close,

    /// <summary>Checks the host is alive.</summary>
    Ping,

    /// <summary>
    /// Sets a document's view options: <see cref="HostRequest.ShowHidden"/> shows (the default) or hides elements whose
    /// source sets <c>Visibility</c> to Hidden or Collapsed (the designer shadows the property);
    /// <see cref="HostRequest.TemplateScope"/> enters a Control's template (its index) or leaves it (-1; Phase 15g).
    /// </summary>
    ViewOptions,

    /// <summary>
    /// Lists the project's own controls for the toolbox (<see cref="HostResponse.ToolboxTypes"/>); with the text
    /// <c>references</c>, the controls of its referenced assemblies (Choose Items, Phase 16o).
    /// </summary>
    ToolboxTypes,

    /// <summary>
    /// Which toolbox items an element takes (<see cref="HostResponse.Supported"/>, one per type of
    /// <see cref="HostRequest.Types"/>): their <c>[ToolboxItemFilter]</c>s against the element's (the first of
    /// <see cref="HostRequest.Indexes"/>), a <c>Custom</c> filter answered by its parent adapter.
    /// </summary>
    ToolboxSupport,

    /// <summary>
    /// Data binding queries (Phase 9d, <see cref="HostResponse.Binding"/>): Text <c>members</c> lists the members at a
    /// path (Name) of the data context of an element (Index), or of the element's own type when Indexes names a
    /// source element; Text <c>types</c> lists the project's data types; Text <c>resources</c> lists the keyed resources in
    /// scope of an element (Index), and Text <c>resources+system</c> adds the system resources that fit the property
    /// (Phase 16n).
    /// </summary>
    Binding,

    /// <summary>
    /// XAML completion (Phase 16f, <see cref="HostRequest.Completion"/>): the attributes of an element type, with the
    /// attached properties of its parent's type, or the standard values of a property (<see cref="HostResponse.Completions"/>).
    /// </summary>
    Completion,

    /// <summary>Lists the types "New" offers for a property (Index, Name) of an element (Phase 16n; <see cref="HostResponse.NewTypes"/>).</summary>
    NewTypes,

    /// <summary>
    /// Scrolls the content of a ScrollViewer (Index) by <see cref="HostRequest.Scroll"/> (Phase 16e): design-time view
    /// state; the response's <see cref="HostResponse.ViewChanged"/> tells whether it moved.
    /// </summary>
    Scroll,

    /// <summary>
    /// Gives the host the controls of the toolbox (<see cref="HostRequest.Types"/>), which the next editor opened offers
    /// for new items besides the project's types (Phase 16e, Visual Studio's "Add another item").
    /// </summary>
    EditorTypes,

    /// <summary>
    /// Loads the application's resources from App.xaml's text (<see cref="HostRequest.Text"/>) instead of the file
    /// (Phase 16g): the IDE's unsaved buffer of App.xaml after the designer defined a resource there. Sent before the
    /// documents are opened.
    /// </summary>
    ApplicationResources,

    /// <summary>Lists the context menu entries extensions add for a selection (Indexes, the primary first; Phase 16r).</summary>
    ContextMenu,

    /// <summary>
    /// Where and how an element's text is edited in place (F2; Phase 16l, <see cref="HostResponse.TextEdit"/>) for the
    /// element at Index; refused with <see cref="HostResponse.Error"/> when its content is not plain text.
    /// </summary>
    TextEdit,

    /// <summary>
    /// Draws an editor surface in new colours (<see cref="HostRequest.Theme"/>; the designer's theme changed). With
    /// <see cref="Open"/>, the theme an editor surface opens with.
    /// </summary>
    EditorTheme,
}

/// <summary>A completion question about types (Phase 16f): types are given by XAML namespace and name.</summary>
/// <param name="Values">False for the attributes of the element (and the parent's attached properties), true for the standard values of a property.</param>
/// <param name="ElementNamespace">The element's XAML namespace.</param>
/// <param name="ElementName">The element's type name.</param>
/// <param name="ParentNamespace">The parent element's XAML namespace, if it has a parent.</param>
/// <param name="ParentName">The parent element's type name, if it has a parent.</param>
/// <param name="OwnerNamespace">For the values of an attached property, its owner's XAML namespace.</param>
/// <param name="OwnerName">For the values of an attached property, its owner's type name.</param>
/// <param name="Property">For values, the property's name.</param>
public sealed record HostCompletionQuery(bool Values, string ElementNamespace, string ElementName, string? ParentNamespace = null, string? ParentName = null, string? OwnerNamespace = null, string? OwnerName = null, string? Property = null);

/// <summary>A completion answer about types (Phase 16f).</summary>
/// <param name="Kind">property, event, attached or value.</param>
/// <param name="Name">The member's or value's name.</param>
/// <param name="OwnerNamespace">An attached property's owner's XAML namespace.</param>
/// <param name="OwnerName">An attached property's owner's type name.</param>
/// <param name="Type">The member's type name, if any.</param>
public sealed record HostCompletion(string Kind, string Name, string? OwnerNamespace = null, string? OwnerName = null, string? Type = null);

/// <summary>A type given by XAML namespace and name (Phase 16e).</summary>
/// <param name="Namespace">The XAML namespace (the WPF namespace, or <c>clr-namespace:…;assembly=…</c>).</param>
/// <param name="Name">The type name.</param>
public sealed record HostTypeRef(string Namespace, string Name);

/// <summary>How far to scroll a ScrollViewer's content (Phase 16e), design units.</summary>
/// <param name="DeltaX">To the right (negative: left).</param>
/// <param name="DeltaY">Down (negative: up).</param>
public sealed record HostScroll(double DeltaX, double DeltaY);

/// <summary>A type "New" offers (Phase 16n).</summary>
/// <param name="TypeId">The id (<c>assembly:Namespace.Type</c>).</param>
/// <param name="Name">The type name.</param>
public sealed record HostNewType(string TypeId, string Name);

/// <summary>A control of the project, offered in the toolbox.</summary>
/// <param name="Assembly">The assembly's simple name.</param>
/// <param name="FullName">The type's full name.</param>
/// <param name="Version">The assembly's version, if any.</param>
/// <param name="FileName">The assembly's file name, if any.</param>
/// <param name="Description">The type's <c>[Description]</c>, if any.</param>
/// <param name="Icon">The control's toolbox icon as a <c>data:</c> URI (<c>[ToolboxBitmap]</c> or an embedded <c>Type.Icon.png</c>), if any.</param>
public sealed record HostToolboxType(string Assembly, string FullName, string? Version = null, string? FileName = null, string? Description = null, string? Icon = null);

/// <summary>A member of a data type (Phase 9d).</summary>
/// <param name="Name">The property name.</param>
/// <param name="TypeName">The type as C# writes it.</param>
/// <param name="Kind">scalar, object or collection.</param>
/// <param name="ItemTypeName">A collection's item type, if known.</param>
/// <param name="IsReadOnly">Whether it has no public setter.</param>
public sealed record HostBindingMember(string Name, string TypeName, string Kind, string? ItemTypeName, bool IsReadOnly);

/// <summary>A keyed resource in scope of an element (Phase 9d).</summary>
/// <param name="Key">The key.</param>
/// <param name="TypeName">The type name as written.</param>
/// <param name="IsConverter">Whether it is a value converter.</param>
public sealed record HostResource(string Key, string TypeName, bool IsConverter, string? Markup = null, string? Source = null);

/// <summary>The answer to a <see cref="HostOperation.Binding"/> query.</summary>
public sealed record HostBindingResult
{
    /// <summary>Gets the full name of the data context's type, if known.</summary>
    public string? ContextType { get; init; }

    /// <summary>Gets where the context comes from: designInstance, object, binding, unknown, none or element.</summary>
    public string Source { get; init; } = "none";

    /// <summary>Gets the element that sets the context, or -1.</summary>
    public int DeclaredOn { get; init; } = -1;

    /// <summary>Gets the type at the path, as C# writes it, if known.</summary>
    public string? PathType { get; init; }

    /// <summary>Gets the members at the path.</summary>
    public HostBindingMember[] Members { get; init; } = [];

    /// <summary>Gets the project's data types (<c>types</c>).</summary>
    public HostToolboxType[] Types { get; init; } = [];

    /// <summary>Gets the keyed resources in scope (<c>resources</c>).</summary>
    public HostResource[] Resources { get; init; } = [];
}

/// <summary>A request to the surface host.</summary>
public sealed record HostRequest
{
    public required long Id { get; init; }

    public required HostOperation Operation { get; init; }

    public string? Path { get; init; }

    public int? DocumentId { get; init; }

    public RenderViewport? Viewport { get; init; }

    public bool Full { get; init; }

    public bool Compression { get; init; }

    /// <summary>Gets whether hidden elements are shown on the surface (<see cref="HostOperation.ViewOptions"/>).</summary>
    public bool? ShowHidden { get; init; }

    /// <summary>
    /// Gets the elements a move drags (<see cref="HostOperation.ViewOptions"/>): they are not drawn in their places while the
    /// drag lasts, as the client draws their pictures where they go. Empty: those hidden before are drawn again.
    /// </summary>
    public int[]? DragHidden { get; init; }

    /// <summary>
    /// Gets whether effects are drawn on every surface of the host (<see cref="HostOperation.ViewOptions"/>, Phase 16p);
    /// set, it needs no document and changes nothing else.
    /// </summary>
    public bool? Effects { get; init; }

    /// <summary>
    /// Gets the Control whose template the designer edits (<see cref="HostOperation.ViewOptions"/>, Phase 15g): its
    /// element index, or -1 to return to the document; null leaves the scope as it is.
    /// </summary>
    public int? TemplateScope { get; init; }

    /// <summary>Gets the template property of <see cref="TemplateScope"/> (Phase 16q: ItemTemplate, ItemsPanel, ...); null for the Template.</summary>
    public string? TemplateProperty { get; init; }

    /// <summary>
    /// Gets, for a binding members query (Phase 16q), the source whose members are listed: <c>ancestor</c> with
    /// <see cref="SourceName"/> the ancestor type and <see cref="SourceLevel"/> its level, or <c>resource</c> with the key.
    /// </summary>
    public string? SourceKind { get; init; }

    /// <summary>Gets the ancestor type or resource key of <see cref="SourceKind"/>.</summary>
    public string? SourceName { get; init; }

    /// <summary>Gets the ancestor level of <see cref="SourceKind"/> <c>ancestor</c> (1 when missing).</summary>
    public int? SourceLevel { get; init; }

    /// <summary>
    /// Gets the designer's view state to show (<see cref="HostOperation.ViewOptions"/>, Phase 16c): the server sends its
    /// copy to a restarted host, with <see cref="Text"/> the text its paths belong to (null: the text the host shows).
    /// Null leaves the view state as it is.
    /// </summary>
    public HostViewState[]? ViewState { get; init; }

    /// <summary>
    /// Gets the selection, primary first (<see cref="HostOperation.Adorners"/>, <see cref="HostOperation.ViewOptions"/>;
    /// Phase 16r): published to extensions as the Selection context item. Null leaves it as it is.
    /// </summary>
    public int[]? Selection { get; init; }

    /// <summary>Gets a value indicating whether <see cref="Tool"/> is set (<see cref="HostOperation.ViewOptions"/>; Phase 16r).</summary>
    public bool SetsTool { get; init; }

    /// <summary>Gets the toolbox item being created, or null for the pointer (with <see cref="SetsTool"/>; Phase 16r).</summary>
    public string? Tool { get; init; }

    public uint FrameDocumentId { get; init; }

    public string? Text { get; init; }

    /// <summary>
    /// Gets, for a <see cref="HostOperation.Reload"/> after the designer deleted one element, that element's span in the
    /// text before (Phase 16h): among identical siblings, the live object taken out is the one whose source went.
    /// </summary>
    public int[]? RemovedSpan { get; init; }

    /// <summary>Gets the element (<see cref="HostOperation.Actions"/>, <see cref="HostOperation.Adorners"/>; -1 for none).</summary>
    public int? Index { get; init; }

    /// <summary>Gets the edit command (<see cref="HostOperation.Edit"/>).</summary>
    public HostEdit? Edit { get; init; }

    /// <summary>Gets the elements (<see cref="HostOperation.Properties"/>).</summary>
    public int[]? Indexes { get; init; }

    /// <summary>Gets a member name (<see cref="HostOperation.EventSignature"/>).</summary>
    public string? Name { get; init; }

    /// <summary>Gets a value indicating whether to list events too (<see cref="HostOperation.Properties"/>).</summary>
    public bool WithEvents { get; init; }

    /// <summary>Gets the input (<see cref="HostOperation.Input"/>).</summary>
    public HostInput? Input { get; init; }

    /// <summary>Gets the completion question (<see cref="HostOperation.Completion"/>).</summary>
    public HostCompletionQuery? Completion { get; init; }

    /// <summary>
    /// Gets whether the primary selection changed (<see cref="HostOperation.Adorners"/>, Phase 16e): only then do the
    /// selection behaviors run; a refresh after an edit or a layout keeps the design-time view as it is.
    /// </summary>
    public bool SelectionChanged { get; init; } = true;

    /// <summary>Gets how far to scroll (<see cref="HostOperation.Scroll"/>).</summary>
    public HostScroll? Scroll { get; init; }

    /// <summary>Gets the toolbox's controls (<see cref="HostOperation.EditorTypes"/>, <see cref="HostOperation.ToolboxSupport"/>).</summary>
    public HostTypeRef[]? Types { get; init; }

    /// <summary>
    /// Gets an editor surface's colours (<see cref="HostOperation.EditorTheme"/>, and <see cref="HostOperation.Open"/> of
    /// an <c>editor:</c> path); null is the light theme.
    /// </summary>
    public WpfNT.Designer.Protocol.Messages.EditorTheme? Theme { get; init; }
}

/// <summary>Input for an editor surface: kind is move, down, up, wheel or key.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="X">The pointer position, design units.</param>
/// <param name="Y">The pointer position, design units.</param>
/// <param name="ClickCount">The click count.</param>
/// <param name="DeltaY">The wheel delta.</param>
/// <param name="Key">The key (DOM key name) for kind key.</param>
/// <param name="Shift">Shift held.</param>
/// <param name="Ctrl">Control held.</param>
/// <param name="Alt">Alt held.</param>
public sealed record HostInput(string Kind, double X, double Y, int ClickCount, double DeltaY, string? Key, bool Shift, bool Ctrl, bool Alt);

/// <summary>A response from the surface host. A frame response carries the encoded frame as the binary part.</summary>
public sealed record HostResponse
{
    public required long Id { get; init; }

    public required bool Ok { get; init; }

    public string? Error { get; init; }

    public int? DocumentId { get; init; }

    public double? RootWidth { get; init; }

    public double? RootHeight { get; init; }

    public HostDiagnostic[]? Diagnostics { get; init; }

    public HostElementLayout[]? Elements { get; init; }

    /// <summary>Gets the elements the document's root inherits (<see cref="HostOperation.Layout"/>; visual inheritance), or null for none.</summary>
    public HostInheritedElement[]? Inherited { get; init; }

    /// <summary>Gets the project's controls (<see cref="HostOperation.ToolboxTypes"/>).</summary>
    public HostToolboxType[]? ToolboxTypes { get; init; }

    /// <summary>Gets whether the element takes each toolbox item (<see cref="HostOperation.ToolboxSupport"/>).</summary>
    public bool[]? Supported { get; init; }

    /// <summary>Gets the answer to a data binding query (<see cref="HostOperation.Binding"/>).</summary>
    public HostBindingResult? Binding { get; init; }

    /// <summary>Gets the answer to a completion question (<see cref="HostOperation.Completion"/>).</summary>
    public HostCompletion[]? Completions { get; init; }

    /// <summary>Gets the document text after an edit, or null when the edit changed nothing.</summary>
    public string? Text { get; init; }

    /// <summary>Gets the undo description of an edit.</summary>
    public string? Description { get; init; }

    /// <summary>Gets the element indexes to select after an edit (in the new text).</summary>
    public int[]? Selection { get; init; }

    /// <summary>
    /// Gets the key of the resource a Resource edit created (null for an implicit style; Phase 15b), or the property an
    /// ApplyResource edit set (Phase 16s).
    /// </summary>
    public string? ResourceKey { get; init; }

    /// <summary>Gets the markup of a resource for another file, which the server writes there (Phase 15e).</summary>
    public string? ResourceMarkup { get; init; }

    /// <summary>Gets the property grid rows (<see cref="HostOperation.Properties"/>).</summary>
    public HostProperty[]? Properties { get; init; }

    /// <summary>Gets the events (<see cref="HostOperation.Properties"/>).</summary>
    public HostEvent[]? Events { get; init; }

    /// <summary>Gets the category editors of one component (<see cref="HostOperation.Properties"/>, Phase 16d).</summary>
    public HostCategoryEditor[]? CategoryEditors { get; init; }

    /// <summary>Gets an event handler's parameters as "FullTypeName name" (<see cref="HostOperation.EventSignature"/>).</summary>
    public string[]? Parameters { get; init; }

    /// <summary>Gets the in-place text editing answer (<see cref="HostOperation.TextEdit"/>; Phase 16l).</summary>
    public HostTextEdit? TextEdit { get; init; }

    /// <summary>
    /// Gets a value indicating whether the live view changed without a source change (a design-time view such as the
    /// shown tab): the server measures and renders again.
    /// </summary>
    public bool ViewChanged { get; init; }

    /// <summary>
    /// Gets a value indicating whether a <see cref="HostOperation.Reload"/> changed the live tree in place instead of
    /// loading the document again (structural edits since Phase 16h).
    /// </summary>
    public bool InPlace { get; init; }

    /// <summary>Gets the host id of the document an editor edits, when input to the editor changed it (<see cref="HostOperation.Input"/>).</summary>
    public int? OwnerDocumentId { get; init; }

    /// <summary>Gets the smart-tag actions (<see cref="HostOperation.Actions"/>).</summary>
    public HostAction[]? Actions { get; init; }

    /// <summary>
    /// Gets the document's design-time view state (<see cref="HostOperation.Layout"/>, <see cref="HostOperation.ViewOptions"/>;
    /// Phase 16c), which the server keeps for a host restart.
    /// </summary>
    public HostViewState[]? ViewState { get; init; }

    /// <summary>Gets failures of extension code during the operation (each already handled by a fallback).</summary>
    public HostDiagnostic[]? Failures { get; init; }

    /// <summary>Gets the types "New" offers (<see cref="HostOperation.NewTypes"/>).</summary>
    public HostNewType[]? NewTypes { get; init; }

    /// <summary>Gets the context menu entries of extensions (<see cref="HostOperation.ContextMenu"/>; Phase 16r).</summary>
    public HostMenuItem[]? MenuItems { get; init; }
}

/// <summary>A context menu entry of a <c>ContextMenuProvider</c> (Phase 16r), flattened: a submenu's entries name it as parent.</summary>
/// <param name="Id">The entry's id: provider index, then child positions (<c>0:1/2</c>).</param>
/// <param name="ParentId">The submenu's id, or null.</param>
/// <param name="Title">The text shown.</param>
/// <param name="Enabled">Whether it can be chosen.</param>
/// <param name="Checked">The check mark, or null.</param>
/// <param name="Command">A designer command the client runs instead, or null.</param>
/// <param name="BuiltIn">Whether it comes from the built-in design assembly.</param>
public sealed record HostMenuItem(string Id, string? ParentId, string Title, bool Enabled, bool? Checked, string? Command, bool BuiltIn);

/// <summary>
/// An element the document's root inherits from the XAML of its base class. Those that the document does not mention have
/// the indexes after its last element, in this order.
/// </summary>
/// <param name="Name">The element's name.</param>
/// <param name="TypeName">Its type as the document writes it.</param>
/// <param name="NamespaceUri">The XAML namespace of the type.</param>
/// <param name="IsReadOnly">Whether its class keeps it private.</param>
/// <param name="DeclaringClass">The class whose XAML has it.</param>
/// <param name="Declaration">The namespace declaration it needs in the document, or null.</param>
public sealed record HostInheritedElement(string Name, string TypeName, string NamespaceUri, bool IsReadOnly, string DeclaringClass, string? Declaration);

/// <summary>The kinds of edit command the host runs.</summary>
public enum HostEditKind
{
    /// <summary>Move components (and re-parent them into the target).</summary>
    Move,

    /// <summary>Resize components.</summary>
    Resize,

    /// <summary>Add a new element from the toolbox.</summary>
    Add,

    /// <summary>Paste copied markup.</summary>
    Paste,

    /// <summary>Invoke a smart-tag action (Target is the element, ActionId the action).</summary>
    Invoke,

    /// <summary>Set or reset a property of elements (Indexes, Name, Text; null text resets).</summary>
    SetProperty,

    /// <summary>Wire an event handler (Target, Name = event, Text = handler; null removes it).</summary>
    SetEvent,

    /// <summary>Edit a Grid's rows or columns (Target = the Grid, Track).</summary>
    GridTrack,

    /// <summary>Toggle an alignment pin (Target = the element, Name = side).</summary>
    Pin,

    /// <summary>Move elements (Indexes) into a parent (Target) at a child position (Position), keeping their size.</summary>
    Reparent,

    /// <summary>Set several properties of elements (Indexes, Values) in one undo step (Phase 14).</summary>
    SetProperties,

    /// <summary>Set (Text "width,height") or remove (no Text) the document's design size, d:DesignWidth/Height (Phase 9e).</summary>
    SetDesignSize,

    /// <summary>
    /// Write (Text) or remove (no Text) the user's snap lines, d:SnapLines, and place the elements that follow a moved
    /// line (Items); the selection (Indexes) stays.
    /// </summary>
    SetSnapLines,

    /// <summary>
    /// Set the design-time data context of an element (Target) to a type (TypeNamespace and TypeName), or remove it
    /// (no TypeName). Phase 9d.
    /// </summary>
    SetDataContext,

    /// <summary>
    /// Add a control bound to a data member (Phase 9d): parent Target, drop box Items[0], Name = the member's path
    /// from the data context of the element in Indexes[0] (where it was listed; the parent when empty).
    /// </summary>
    AddBound,

    /// <summary>
    /// A context menu command on elements (Indexes, the primary first; Phase 15a): Name is order:front|forward|backward|back,
    /// align:left|center|right|top|middle|bottom, size:width|height|both, reset:margin|alignment|size|all, group (TypeName
    /// is the container's type name) or ungroup.
    /// </summary>
    Arrange,

    /// <summary>Create a style, template or value resource for an element (Target, Resource; Phase 15b).</summary>
    Resource,

    /// <summary>
    /// Set or clear design-time flags of elements (Indexes; Phase 16m): each of Values is IsHidden or IsLocked, with
    /// Text "True" to set it and no Text to clear it.
    /// </summary>
    DesignFlag,

    /// <summary>
    /// A property grid command on elements (Indexes, Name = the property; Phase 16n): Text <c>local</c> converts the value
    /// to a local value, <c>new</c> writes a new object of a type (TypeName = its type id), <c>transform</c> sets
    /// transform values (Values).
    /// </summary>
    PropertyCommand,

    /// <summary>
    /// Set or clear the design-time value of a property of elements (Indexes, Name, Text; Phase 16p): writes
    /// <c>d:Name="Text"</c>, or removes it when there is no Text.
    /// </summary>
    DesignTimeValue,

    /// <summary>Run a context menu entry of an extension (ActionId) on elements (Indexes, the primary first; Phase 16r).</summary>
    MenuCommand,

    /// <summary>
    /// Copy elements to bounds (a Ctrl drag; Phase 16l): Paste holds each copy's markup and bounds, Indexes the originals
    /// (same order), Target the new parent or null for each original's own.
    /// </summary>
    CopyTo,

    /// <summary>
    /// Apply a resource to an element the way a drop from the Resources panel does (Target, Name = the key; Phase 16s):
    /// a brush sets Background (Fill for a Shape), a style whose TargetType fits sets Style, as <c>{StaticResource key}</c>.
    /// The property set comes back in <see cref="HostResponse.ResourceKey"/>.
    /// </summary>
    ApplyResource,
}

/// <summary>A Grid track edit: rows or columns, the action, and its argument.</summary>
/// <param name="Rows">Rows (true) or columns.</param>
/// <param name="Action">insert, remove, resize, setKind, insertBefore, insertAfter, moveBefore, moveAfter or delete.</param>
/// <param name="Position">The split position for insert.</param>
/// <param name="Index">The track for every action but insert.</param>
/// <param name="Size">The new size for resize.</param>
/// <param name="SizeKind">pixel, star or auto for setKind.</param>
public sealed record HostTrack(bool Rows, string Action, double Position, int Index, double Size, string? SizeKind = null);

/// <summary>A property value to write: name as the grid lists it (Grid.Row too) and XAML attribute text, or null to reset.</summary>
/// <param name="Name">The property name.</param>
/// <param name="Text">The value, or null to reset.</param>
public sealed record HostPropertyValue(string Name, string? Text);

/// <summary>A property grid row; ExtendedEditor and CategoryEditor (the id of the category editor that takes it over) are Phase 16d's.</summary>
public sealed record HostProperty(string Name, string Category, string Type, string? DisplayValue, bool IsReadOnly, string ValueSource, bool HasEditor, string[]? StandardValues, bool IsBindable = false, string? Markup = null, int ObjectIndex = -1, string? ObjectType = null, bool CanCreate = false, bool IsSet = false, bool ExtendedEditor = false, string? CategoryEditor = null);

/// <summary>A category editor of a component (Phase 16d).</summary>
/// <param name="Id">The editor's id.</param>
/// <param name="Category">The category.</param>
/// <param name="Title">The title.</param>
public sealed record HostCategoryEditor(string Id, string Category, string Title);

/// <summary>An event row.</summary>
public sealed record HostEvent(string Name, string Category, string? Handler);

/// <summary>A smart-tag entry.</summary>
/// <param name="Id">The action id.</param>
/// <param name="Kind">method, property, header or text.</param>
/// <param name="DisplayName">The text shown.</param>
/// <param name="Category">The category, if any.</param>
/// <param name="Description">The description, if any.</param>
public sealed record HostAction(string Id, string Kind, string DisplayName, string? Category, string? Description);

/// <summary>
/// One entry of a document's design-time view state (Phase 16c): a state of one kind that the designer shows for
/// one element and never writes to the source, such as the shown tab of a TabControl.
/// </summary>
/// <param name="Path">The element's path: child positions from the root (<c>TemplateScope.PathOf</c>).</param>
/// <param name="Element">The element's local name when the state was taken; another element at the path drops it.</param>
/// <param name="Kind">The kind of state (<c>SelectedIndex</c>, <c>IsExpanded</c>, ...).</param>
/// <param name="Value">The state, as invariant text.</param>
/// <param name="Source">The source text of the property the state stands for when it was taken (null when not written);
/// once the source says something else, the source wins and the entry is dropped.</param>
public sealed record HostViewState(int[] Path, string Element, string Kind, string Value, string? Source);

/// <summary>An edit command for the host.</summary>
public sealed record HostEdit
{
    /// <summary>Gets the kind.</summary>
    public required HostEditKind Kind { get; init; }

    /// <summary>Gets the components and their new bounds (Move, Resize), or the drop box (Add, one item, index unused).</summary>
    public HostPlacement[] Items { get; init; } = [];

    /// <summary>Gets the target parent (Move), the parent (Add) or the container (Paste).</summary>
    public int? Target { get; init; }

    /// <summary>Gets the element type of a new element: XAML namespace and local name (Add).</summary>
    public string? TypeNamespace { get; init; }

    /// <summary>Gets the local name of a new element's type (Add).</summary>
    public string? TypeName { get; init; }

    /// <summary>Gets the size of a new element dropped without one (Add).</summary>
    public double DefaultWidth { get; init; }

    /// <summary>Gets the default height (Add).</summary>
    public double DefaultHeight { get; init; }

    /// <summary>Gets the action to invoke (Invoke).</summary>
    public string? ActionId { get; init; }

    /// <summary>Gets the elements (SetProperty).</summary>
    public int[] Indexes { get; init; } = [];

    /// <summary>Gets the property or event name (SetProperty, SetEvent).</summary>
    public string? Name { get; init; }

    /// <summary>Gets the new value or handler, or null to reset (SetProperty, SetEvent).</summary>
    public string? Text { get; init; }

    /// <summary>
    /// Gets property values (name, XAML attribute text or null to reset) written in the same undo step: all of them
    /// for SetProperties; on the new element after Add, on the moved elements after Reparent (Phase 14).
    /// </summary>
    public HostPropertyValue[] Values { get; init; } = [];

    /// <summary>Gets a value indicating whether Add leaves the new element unplaced (no box; Values place it).</summary>
    public bool NoPlacement { get; init; }

    /// <summary>Gets how Add sizes an element dropped without a size: null (the default size), "auto", "cell", or "width" or "height" (only that dimension of the default size).</summary>
    public string? Sizing { get; init; }

    /// <summary>Gets a value indicating whether Text is object markup for a property element (SetProperty; nested lines indented with a tab or four spaces per level).</summary>
    public bool IsMarkup { get; init; }

    /// <summary>Gets the track edit (GridTrack).</summary>
    public HostTrack? Track { get; init; }

    /// <summary>Gets the copied markup (Paste).</summary>
    public HostPasteItem[] Paste { get; init; } = [];

    /// <summary>Gets a child position (<see cref="HostEditKind.Reparent"/>).</summary>
    public int? Position { get; init; }

    /// <summary>Gets a value indicating whether Add may replace the parent's text content (Phase 16r; the user confirmed it).</summary>
    public bool ReplaceContent { get; init; }

    /// <summary>Gets the resource to create (<see cref="HostEditKind.Resource"/>; Phase 15b).</summary>
    public HostResourceEdit? Resource { get; init; }
}

/// <summary>
/// A resource the designer creates for an element (Phase 15b): kind is styleCopy, styleEmpty, templateCopy,
/// templateEmpty or convert (Property's value becomes a resource); Key is the x:Key (null: apply to all, styles only).
/// </summary>
/// <param name="Kind">The kind.</param>
/// <param name="Key">The key, or null for an implicit style.</param>
/// <param name="Property">The property to convert (convert), or the template property of templateCopy and templateEmpty (Phase 16q; null: Template).</param>
/// <param name="ApplyToAll">Whether a style is implicit (no key).</param>
/// <param name="ExternalKeys">
/// For a resource defined in another file (App.xaml or a resource dictionary; Phase 15e), the keys used there: the host
/// returns the markup (<see cref="HostResponse.ResourceMarkup"/>) and writes only the reference. Null for this document.
/// </param>
/// <param name="SourceMarkup">
/// For Edit a Copy of an additional template defined in App.xaml or a dictionary (Phase 16q), its text there.
/// </param>
public sealed record HostResourceEdit(string Kind, string? Key, string? Property, bool ApplyToAll = false, string[]? ExternalKeys = null, string? SourceMarkup = null, int? Owner = null);

/// <summary>A component and its new bounds without margin, root coordinates.</summary>
public sealed record HostPlacement(int Index, double X, double Y, double Width, double Height);

/// <summary>Copied markup and where its original was, if it was on the surface.</summary>
public sealed record HostPasteItem(string Markup, double[]? Bounds);

/// <summary>How a container places its children (draft placement adapters, Phase 5).</summary>
public enum HostContainerKind
{
    /// <summary>Not a container.</summary>
    None,

    /// <summary>A Canvas: absolute positions (Canvas.Left/Top).</summary>
    Canvas,

    /// <summary>A Grid: rows, columns and margins.</summary>
    Grid,

    /// <summary>Another panel (StackPanel, WrapPanel, DockPanel, ...).</summary>
    Panel,

    /// <summary>A single-child container (Border, ContentControl, ...).</summary>
    Content,
}

/// <summary>A snap line an element declares (a snap line provider's): the edge it attracts and its offset.</summary>
public sealed class HostSnapLine
{
    /// <summary>Gets the edge the line attracts: left, right, top, bottom or baseline.</summary>
    public required string Type { get; init; }

    /// <summary>Gets the offset from the element's top (horizontal lines) or left (vertical lines) edge.</summary>
    public required double Offset { get; init; }
}

/// <summary>The layout of one element of a XAML document, as laid out at 100% (design units, root coordinates).</summary>
public sealed record HostElementLayout
{
    /// <summary>Gets the element's index in document order (XamlElement.Index).</summary>
    public required int Index { get; init; }

    /// <summary>Gets the nearest ancestor element that is on the surface, or -1 for the root.</summary>
    public required int ParentIndex { get; init; }

    /// <summary>
    /// Gets the element's position in drawing order, for a document that inherits elements (their indexes do not say it);
    /// null when it is the index.
    /// </summary>
    public int? Order { get; init; }

    public required string TypeName { get; init; }

    public required double X { get; init; }

    public required double Y { get; init; }

    public required double Width { get; init; }

    public required double Height { get; init; }

    /// <summary>Gets the margin (left, top, right, bottom).</summary>
    public required double[] Margin { get; init; }

    /// <summary>Gets the text baseline from the element's top, for elements that show text.</summary>
    public double? Baseline { get; init; }

    /// <summary>
    /// Gets the element's own snap lines (its snap line providers'), offsets from its top-left corner; null when it
    /// declares none. A baseline line among them is already in <see cref="Baseline"/>.
    /// </summary>
    public HostSnapLine[]? SnapLines { get; init; }

    public required HostContainerKind Container { get; init; }

    /// <summary>Gets the left edges of a Grid's columns followed by its right edge (root coordinates).</summary>
    public double[]? Columns { get; init; }

    /// <summary>Gets the top edges of a Grid's rows followed by its bottom edge (root coordinates).</summary>
    public double[]? Rows { get; init; }

    /// <summary>Gets the content box of a container (root coordinates): its bounds minus border and padding.</summary>
    public double[]? ContentBox { get; init; }

    /// <summary>Gets a value indicating whether the element can take a new child (its parent adapter says so).</summary>
    public bool AcceptsChildren { get; init; }

    /// <summary>Gets a value indicating whether the element takes inlines such as a Hyperlink (a TextBlock; Phase 16r).</summary>
    public bool AcceptsInlines { get; init; }

    /// <summary>Gets a value indicating whether the element places its children freely (its placement adapter says so).</summary>
    public bool FreeForm { get; init; }

    /// <summary>Gets a value indicating whether the element is a focusable control that Tab reaches.</summary>
    public bool IsTabStop { get; init; }

    /// <summary>Gets a value indicating whether the element has smart-tag actions (an action provider).</summary>
    public bool HasActions { get; init; }

    /// <summary>Gets a value indicating whether the element is a Control, so it has a template to edit (Phase 15b).</summary>
    public bool IsControl { get; init; }

    /// <summary>Gets a value indicating whether the element is a ScrollViewer, whose content the wheel scrolls (Phase 16e).</summary>
    public bool IsScrollViewer { get; init; }

    /// <summary>Gets the cell the element is aligned in (x, y, width, height), for alignment pins; null outside cells.</summary>
    public double[]? Cell { get; init; }

    /// <summary>Gets the element's horizontal alignment (Left, Center, Right, Stretch).</summary>
    public string? HorizontalAlignment { get; init; }

    /// <summary>Gets the element's vertical alignment (Top, Center, Bottom, Stretch).</summary>
    public string? VerticalAlignment { get; init; }

    /// <summary>
    /// Gets, for a part of the template being edited (Phase 15g), the index of the Control whose template it is; its
    /// <see cref="ParentIndex"/> is the enclosing part, or that Control for the template's root.
    /// </summary>
    public int? TemplateOf { get; init; }

    /// <summary>Gets the template properties of Edit Additional Templates for the element (Phase 16q), or null.</summary>
    public string[]? AdditionalTemplates { get; init; }

    /// <summary>Gets the element's <c>MinWidth</c> when it is above 0, else null (Phase 16l: resize limits).</summary>
    public double? MinWidth { get; init; }

    /// <summary>Gets the element's <c>MinHeight</c> when it is above 0, else null.</summary>
    public double? MinHeight { get; init; }

    /// <summary>Gets the element's <c>MaxWidth</c> when it is finite, else null.</summary>
    public double? MaxWidth { get; init; }

    /// <summary>Gets the element's <c>MaxHeight</c> when it is finite, else null.</summary>
    public double? MaxHeight { get; init; }

    /// <summary>Gets a value indicating whether the element is a Panel (Grid, Canvas, StackPanel ...), which shows a move handle when selected (Phase 16l).</summary>
    public bool IsPanel { get; init; }

    /// <summary>
    /// Gets a value indicating whether the element is a container that draws no border of its own (a Panel, a Border
    /// without a visible one), which the designer outlines with a dotted design border so it is seen on the surface.
    /// </summary>
    public bool ShowsDesignBorder { get; init; }

    /// <summary>Gets the event a double-click creates a handler for (Phase 16l, <c>DesignCommands.DefaultEvent</c>), or null.</summary>
    public string? DefaultEvent { get; init; }

    /// <summary>
    /// Gets a value indicating whether the element is shown in a menu opened on the surface (a ContextMenu or a submenu;
    /// Phase 16q): drawn above the document, so hit tests find it first.
    /// </summary>
    public bool InMenu { get; init; }
}

/// <summary>A load problem reported by the surface host.</summary>
public sealed record HostDiagnostic
{
    public required string Message { get; init; }

    public int? Line { get; init; }

    public int? Column { get; init; }

    public bool IsError { get; init; }

    /// <summary>Gets the file it concerns when that is not the document (App.xaml).</summary>
    public string? Path { get; init; }

    /// <summary>Gets the kind of problem (the protocol's diagnostic code).</summary>
    public string? Code { get; init; }

    /// <summary>Gets the element it concerns, as a component id, if known.</summary>
    public string? ComponentId { get; init; }

    /// <summary>Gets the exception behind it, when code threw.</summary>
    public WpfNT.Designer.Protocol.Messages.DiagnosticException? Exception { get; init; }
}

/// <summary>The project code the surface host loads (written by the server, read by the host).</summary>
public sealed record HostProjectManifest
{
    /// <summary>Gets the project's output assembly.</summary>
    public required string TargetPath { get; init; }

    /// <summary>Gets the runtime files of the project's references.</summary>
    public required string[] CopyLocalPaths { get; init; }

    /// <summary>Gets the application definition (App.xaml) whose resources documents use, if any.</summary>
    public string? ApplicationDefinition { get; init; }

    /// <summary>Gets the project's folder: its XAML files map a clr-namespace without an assembly to the project (Phase 16g).</summary>
    public string? ProjectDirectory { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = true)]
[JsonSerializable(typeof(HostRequest))]
[JsonSerializable(typeof(HostResponse))]
[JsonSerializable(typeof(HostProjectManifest))]
[JsonSerializable(typeof(WpfNT.Designer.Protocol.Messages.EditorTheme))]
internal sealed partial class HostJsonContext : JsonSerializerContext
{
}

/// <summary>Where and how an element's text is edited in place (Phase 16l): root coordinates, design units.</summary>
/// <param name="Property">Text, Content or Header.</param>
/// <param name="Text">The text now.</param>
/// <param name="X">The shown text's left.</param>
/// <param name="Y">The shown text's top.</param>
/// <param name="Width">The shown text's width.</param>
/// <param name="Height">The shown text's height.</param>
/// <param name="FontFamily">The font family.</param>
/// <param name="FontSize">The font size.</param>
/// <param name="FontWeight">The OpenType weight (400 normal, 700 bold).</param>
/// <param name="Italic">Whether the text is italic.</param>
public sealed record HostTextEdit(string Property, string Text, double X, double Y, double Width, double Height, string FontFamily, double FontSize, int FontWeight, bool Italic);
