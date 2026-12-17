// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace WpfNT.Designer.Server.Mcp;

/// <summary>
/// The MCP tools (Phase 14). The names and conventions are shared with winforms-nt-designer so one
/// agent instruction works for both designers. Elements are named by x:Name or outline id; values are XAML
/// attribute text; every write is one undo step in the open designer; nothing is saved without wpf_save.
/// </summary>
[McpServerToolType]
internal sealed class DesignerTools(DesignerBridge bridge)
{
    private const string ElementHelp = "The element: its x:Name, or its outline id such as e3 (e0 is the root).";

    private const string DocumentHelp = "The document id (from wpf_list_documents); omit it for the document the user is working in now.";

    /// <summary>What the server tells the model about its tools (the MCP initialize result's instructions).</summary>
    public const string Instructions =
        "These tools are the WPF NT designer: they see and change the XAML documents the user has open in it. "
        + "Rule: change a document (add, remove, move controls, set properties, wire events, styles and resources) with these tools, never with your file editing tools on its .xaml file, not even for a one-line change: "
        + "the designer checks every edit against the live element tree, writes the XAML itself and shows it at once; an edit to the file by hand races the designer's and is overwritten on its next save. "
        + "Leave out document to act on the document the user is working in now: it follows the user when they switch to another document mid-conversation, and every result names the document it acted on. "
        + "When the user says this, these, here or the selected element, call wpf_get_context first: it gives the active document and the selection. "
        + "To work on a XAML file that is not open, open it with wpf_open_document (not a file edit). "
        + "If other NT designers (winforms_, wpf_, maui_) are connected too, the user is in the one whose get_context reports the latest activeAt. "
        + "Elements are named by x:Name or outline id (e3); values are XAML attribute text. Every write is one undo step and is applied whole or not at all; wpf_invoke_command undo takes it back. "
        + "Build or change a layout with wpf_apply (a list of operations in one call and one undo step, with $refs to the elements it adds), "
        + "or write the XAML with wpf_write_source when markup is simpler (styles, templates, resources, a whole new layout): the designer loads it and reports what it refuses. "
        + "For bindings, wpf_get_data_context gives the data context's type and members, and the apply operation set_binding checks the path; wpf_list_resources lists the resources an element can use. "
        + "Both return the problems wpf_check finds (load errors, unknown types or properties, broken bindings and resources, overlaps, elements outside their parent): fix them, then look with wpf_render. Nothing is saved until wpf_save.";

    [McpServerTool(Name = "wpf_list_documents", Title = "List open documents", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the documents open in a designer (only these can be read and edited): id, path, root type, whether they can be edited and have unsaved changes.")]
    public string ListDocuments() => bridge.ListDocuments();

    [McpServerTool(Name = "wpf_get_context", Title = "What the user is working on", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What the user is working on now: the active document (the one the tools act on without a document), when the user last worked in it (activeAt), and the selected elements with their id, x:Name, type and bounds. Call it first when the user says this, these, here or the selected element.")]
    public Task<string> GetContext(CancellationToken cancellationToken) => bridge.GetContextAsync(cancellationToken);

    [McpServerTool(Name = "wpf_open_document", Title = "Open a XAML file in the designer", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Opens a .xaml file in the designer and makes it the active document, so the other tools act on it (use it instead of editing the .xaml file). With an IDE designer open it opens in the IDE (the user sees it); otherwise the designer server opens it on its own (headless: the tools see and change it, render shows it, save writes it). An open document is just made active. Returns its document id.")]
    public Task<string> OpenDocument(
        [Description("The full path of the .xaml file.")] string path,
        CancellationToken cancellationToken = default) =>
        bridge.OpenDocumentAsync(path, cancellationToken);

    [McpServerTool(Name = "wpf_set_selection", Title = "Select elements", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Selects elements in the user's designer (the first is the primary selection), to show the user what you mean or what you changed. Not an edit: nothing is written and nothing is added to undo.")]
    public Task<string> SetSelection(
        [Description("The elements to select (x:Names or outline ids); empty to clear the selection.")] string[] elements,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.SetSelectionAsync(bridge.Resolve(document), elements, cancellationToken);

    [McpServerTool(Name = "wpf_list_events", Title = "List events", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The events of an element and the handler wired to each (documents with an x:Class code-behind).")]
    public Task<string> ListEvents(
        [Description(ElementHelp)] string element,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.ListEventsAsync(bridge.Resolve(document), element, cancellationToken);

    [McpServerTool(Name = "wpf_list_commands", Title = "List designer commands", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The commands wpf_invoke_command runs: undo, redo, the layout commands (z-order, align, same size, reset layout, ungroup) and the designer actions of an element (its smart tag, for example a Grid's \"Add row\").")]
    public Task<string> ListCommands(
        [Description("The element whose designer actions to list (optional; the primary selection's when omitted): " + ElementHelp)] string? element = null,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.ListCommandsAsync(bridge.Resolve(document), element, cancellationToken);

    [McpServerTool(Name = "wpf_get_outline", Title = "Get the element tree", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The element tree of a document: id, x:Name, type, parent, bounds in design units, the slot in the parent's panel (Grid row and column, Canvas left and top, DockPanel dock, child index) and key layout properties.")]
    public Task<string> GetOutline([Description(DocumentHelp)] int? document = null, CancellationToken cancellationToken = default) =>
        bridge.GetOutlineAsync(bridge.Resolve(document), cancellationToken);

    [McpServerTool(Name = "wpf_get_properties", Title = "Get properties", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The properties of an element as the property grid shows them, attached ones included (Grid.Row): name, category, type, value, where the value comes from, whether it can be data bound, and the allowed values of enumerations.")]
    public Task<string> GetProperties(
        [Description(ElementHelp)] string element,
        [Description("Only properties whose name or category contains this text (optional).")] string? filter = null,
        [Description("Only properties set on the element (written in the XAML).")] bool changedOnly = false,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.GetPropertiesAsync(bridge.Resolve(document), element, filter, changedOnly, cancellationToken);

    [McpServerTool(Name = "wpf_render", Title = "Render the document", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Renders the document as the designer shows it and returns a PNG image.")]
    public async Task<CallToolResult> Render(
        [Description("Zoom, 0.25 to 4 (default 1).")] double? zoom = null,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default)
    {
        (byte[] png, int width, int height) = await bridge.RenderAsync(bridge.Resolve(document), zoom ?? 1, cancellationToken);
        return new CallToolResult
        {
            Content =
            [
                ImageContentBlock.FromBytes(png, "image/png"),
                new TextContentBlock { Text = $"{width} × {height} pixels." },
            ],
        };
    }

    [McpServerTool(Name = "wpf_get_source", Title = "Get the XAML", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The document's XAML as the designer holds it, unsaved edits included. Read it to check a result; change it only through the designer tools.")]
    public Task<string> GetSource([Description(DocumentHelp)] int? document = null, CancellationToken cancellationToken = default) =>
        bridge.GetSourceAsync(bridge.Resolve(document), cancellationToken);

    [McpServerTool(Name = "wpf_list_toolbox", Title = "List the toolbox", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The controls that can be added: id, name, category, type and description; with a document, its project's own controls too.")]
    public Task<string> ListToolbox(
        [Description("Only items whose name or type contains this text (optional).")] string? filter = null,
        [Description("A document id, to include its project's controls; omit it for the document the user is working in now.")] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.ListToolboxAsync(document ?? bridge.Active()?.Id, filter, cancellationToken);

    [McpServerTool(Name = "wpf_add_component", Title = "Add a control", Destructive = false, OpenWorld = false)]
    [Description("Adds a control to a container, as one undo step. The placement names the slot in the parent's panel, never pixels: a Grid cell {\"row\":1,\"column\":0,\"rowSpan\":1,\"columnSpan\":2}, Canvas coordinates {\"left\":20,\"top\":40}, a DockPanel side {\"dock\":\"Top\"} or a child position {\"index\":0}; width and height are optional. Returns the new element's id.")]
    public Task<string> AddComponent(
        [Description("The toolbox id (wpf:Button) or the control's name (Button).")] string type,
        [Description("The container (optional; the root when omitted): " + ElementHelp)] string? parent = null,
        [Description("Where it goes in the parent's panel (optional).")] JsonElement? placement = null,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.AddComponentAsync(bridge.Resolve(document), type, parent ?? "e0", placement, cancellationToken);

    [McpServerTool(Name = "wpf_set_properties", Title = "Set properties", Destructive = false, OpenWorld = false)]
    [Description("Sets properties of an element, all in one undo step. Values are XAML attribute text as the type converter reads it (invariant culture): \"OK\", \"12\", \"10,5,10,5\", \"Red\", \"{Binding Name}\", \"{StaticResource Accent}\"; attached properties by owner, \"Grid.Row\"; null resets a property. A wrong name or value is refused and nothing is written.")]
    public Task<string> SetProperties(
        [Description(ElementHelp)] string element,
        [Description("An object of property name to value text, for example {\"Content\": \"OK\", \"Margin\": \"8\"}.")] JsonElement values,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.SetPropertiesAsync(bridge.Resolve(document), element, values, cancellationToken);

    [McpServerTool(Name = "wpf_move", Title = "Move an element", Destructive = false, OpenWorld = false)]
    [Description("Moves an element, as one undo step, the way its panel places it: another Grid cell {\"row\":2,\"column\":1}, Canvas coordinates {\"left\":10,\"top\":10}, a DockPanel side {\"dock\":\"Bottom\"}, another child position {\"index\":0} or another container {\"parent\":\"panel\",\"index\":0, …}. WinForms concepts (location, anchor, Dock=Fill) are refused with the WPF equivalent.")]
    public Task<string> Move(
        [Description(ElementHelp)] string element,
        [Description("The new slot.")] JsonElement to,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.MoveAsync(bridge.Resolve(document), element, to, cancellationToken);

    [McpServerTool(Name = "wpf_resize", Title = "Resize an element", Destructive = false, OpenWorld = false)]
    [Description("Sets an element's Width and/or Height in design units (\"Auto\" lets the layout size it), as one undo step.")]
    public Task<string> Resize(
        [Description(ElementHelp)] string element,
        [Description("{\"width\": 120, \"height\": 30}")] JsonElement size,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.ResizeAsync(bridge.Resolve(document), element, size, cancellationToken);

    [McpServerTool(Name = "wpf_delete", Title = "Delete elements", Destructive = true, OpenWorld = false)]
    [Description("Deletes elements (with their children), as one undo step.")]
    public Task<string> Delete(
        [Description("The elements: x:Names or outline ids.")] string[] elements,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.DeleteAsync(bridge.Resolve(document), elements, cancellationToken);

    [McpServerTool(Name = "wpf_set_event", Title = "Wire an event", Destructive = false, OpenWorld = false)]
    [Description("Wires an event to a handler: writes the attribute and adds the handler stub to the x:Class code-behind: on disk at once, or, when the file is open in an IDE designer, in the IDE's unsaved buffer of the code-behind, which wpf_save saves with the XAML. Needs a document with an x:Class.")]
    public Task<string> SetEvent(
        [Description(ElementHelp)] string element,
        [Description("The event name, for example Click.")] string @event,
        [Description("The handler method name (optional; default name_Event).")] string? handler = null,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.SetEventAsync(bridge.Resolve(document), element, @event, handler, cancellationToken);

    [McpServerTool(Name = "wpf_invoke_command", Title = "Run a designer command", Destructive = false, OpenWorld = false)]
    [Description("Runs a designer command, one undo step: undo, redo, a layout command (z-order, align, same size, reset layout, ungroup) or one of an element's designer actions (the smart tag, for example a Grid's \"Add row\"). wpf_list_commands lists them.")]
    public Task<string> InvokeCommand(
        [Description("undo, redo, a layout command (align:left or Align Lefts, order:front, size:both...) or a designer action's name; wpf_list_commands lists them.")] string command,
        [Description("The elements it acts on, the first one the reference (align, size) or the one whose action runs; empty for the user's selection.")] string[]? elements = null,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.InvokeCommandAsync(bridge.Resolve(document), command, elements, cancellationToken);

    [McpServerTool(Name = "wpf_apply", Title = "Apply edits in one step", Destructive = true, OpenWorld = false)]
    [Description("Applies a list of operations to a document as ONE undo step, in order, all or nothing: the main way to build or change a layout, instead of editing the .xaml file. "
        + "Each operation is an object with \"op\": "
        + "add {type, parent?, placement?, ref?, values?} (placement as in wpf_add_component; values are set on the new element), "
        + "set {element, values} (null resets a property), move {element, to} (as wpf_move), resize {element, size}, delete {elements}, "
        + "set_event {element, event, handler?}, command {command, elements?} (layout commands and designer actions; not undo or redo), "
        + "set_binding {element, property, path, mode?, updateSourceTrigger?, converter?, stringFormat?, fallbackValue?, elementName?} (the path is checked against the design-time data context, or elementName's type; converter is a resource key in scope), "
        + "set_data_context {element?, type} (the design-time data context, a type of the built project; the root when no element), "
        + "create_resource {element, kind, key?, applyToAll?, property?, file?, templateProperty?} (kind styleCopy, styleEmpty, templateCopy, templateEmpty, or convert to move a property's value into a resource; the element uses it), "
        + "apply_resource {element, key} (a keyed resource in scope, set on the property its type fits). "
        + "An add with \"ref\": \"ok\" lets later operations name the new element \"$ok\" (in element, elements, parent and to.parent); the ref becomes its x:Name unless values give one. "
        + "When one operation is refused nothing is changed, and the error names it. Returns each operation's result and the problems wpf_check finds afterwards.")]
    public Task<string> Apply(
        [Description("The operations, in order, e.g. [{\"op\":\"add\",\"type\":\"StackPanel\",\"ref\":\"buttons\"}, {\"op\":\"add\",\"type\":\"Button\",\"parent\":\"$buttons\",\"values\":{\"x:Name\":\"ok\",\"Content\":\"OK\"}}].")] JsonElement[] operations,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.ApplyAsync(bridge.Resolve(document), operations, cancellationToken);

    [McpServerTool(Name = "wpf_write_source", Title = "Write the XAML", Destructive = true, OpenWorld = false)]
    [Description("Changes the document's XAML as text, as one undo step: edits replace text quoted exactly from the XAML now (each oldText found once), or text replaces the whole XAML read last with wpf_get_source. "
        + "A change the user made since is rebased (or the write is refused when it overlaps). The designer loads the result at once and shows it; returns the problems wpf_check finds. "
        + "Prefer it for markup (styles, templates, resources, a new layout); use wpf_apply or the element tools for edits of single elements.")]
    public Task<string> WriteSource(
        [Description("Replacements: [{\"oldText\": \"<Button Content=\\\"OK\\\"/>\", \"newText\": \"<Button Content=\\\"Save\\\"/>\"}], applied in order.")] JsonElement? edits = null,
        [Description("The whole new XAML (instead of edits); read the XAML with wpf_get_source first.")] string? text = null,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.WriteSourceAsync(bridge.Resolve(document), text, edits, cancellationToken);

    [McpServerTool(Name = "wpf_check", Title = "Check the document", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What is wrong with a document, as the designer sees it: load errors, unknown types or properties, broken bindings and resources, designer failures, and a layout lint (elements of zero size, outside or clipped by their parent, siblings drawn over each other, duplicate tab indexes). Each problem has a severity, a code, a message and the element when known. wpf_apply and wpf_write_source return the same list.")]
    public Task<string> Check([Description(DocumentHelp)] int? document = null, CancellationToken cancellationToken = default) =>
        bridge.CheckAsync(bridge.Resolve(document), cancellationToken);

    [McpServerTool(Name = "wpf_get_data_context", Title = "Get the data context", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The design-time data context an element sees (its type and where it comes from) and the members at a path of it, to write bindings whose path exists. With types=true it lists the project's types that can be a data context instead (set one with the apply operation set_data_context).")]
    public Task<string> GetDataContext(
        [Description("The element (optional; the root when omitted): " + ElementHelp)] string? element = null,
        [Description("A path from the context, such as Customer.Address (optional; the context's own members when omitted).")] string? path = null,
        [Description("List the project's data context types instead (optional).")] bool types = false,
        [Description("With types: only types whose name contains this text (optional).")] string? filter = null,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        types
            ? bridge.ListDataTypesAsync(bridge.Resolve(document), filter, cancellationToken)
            : bridge.GetDataContextAsync(bridge.Resolve(document), element, path, cancellationToken);

    [McpServerTool(Name = "wpf_list_resources", Title = "List resources", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The keyed resources an element can use ({StaticResource key}, apply_resource, a binding's converter), nearest scope first: key, type, whether it is a converter and where it is defined. With property, only those that fit the property's type.")]
    public Task<string> ListResources(
        [Description("The element (optional; the root when omitted): " + ElementHelp)] string? element = null,
        [Description("A property of the element: only resources that fit its type (optional).")] string? property = null,
        [Description("Include the system resources (SystemColors and the like; optional).")] bool includeSystem = false,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.ListResourcesAsync(bridge.Resolve(document), element, property, includeSystem, cancellationToken);

    [McpServerTool(Name = "wpf_set_preview", Title = "Set the preview", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("How a document is shown: its design size (d:DesignWidth and d:DesignHeight on the root, read only by the designer; one undo step), the artboard background (plain or checkerboard) and whether effects are drawn. With no arguments it only reads. Returns the settings and the choices.")]
    public Task<string> SetPreview(
        [Description("The design width, in design units (optional).")] double? designWidth = null,
        [Description("The design height, in design units (optional).")] double? designHeight = null,
        [Description("Remove the design size (optional).")] bool clearDesignSize = false,
        [Description("The artboard background: plain or checkerboard (optional).")] string? background = null,
        [Description("Draw effects such as drop shadows and blurs (optional).")] bool? effects = null,
        [Description(DocumentHelp)] int? document = null,
        CancellationToken cancellationToken = default) =>
        bridge.SetPreviewAsync(bridge.Resolve(document), designWidth, designHeight, clearDesignSize, background, effects, cancellationToken);

    [McpServerTool(Name = "wpf_save", Title = "Save the document", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Saves the document to disk. The other tools only change the open document; nothing reaches the file until this.")]
    public Task<string> Save([Description(DocumentHelp)] int? document = null, CancellationToken cancellationToken = default) =>
        bridge.SaveAsync(bridge.Resolve(document), cancellationToken);
}
