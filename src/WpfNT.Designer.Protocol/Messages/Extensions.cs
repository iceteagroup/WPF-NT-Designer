// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>
/// The active tool changed in the client (Phase 16r): a toolbox item was picked (the creation tool), or the pointer is
/// back (no item). The server publishes it to extensions as the <c>Tool</c> context item.
/// </summary>
[RpcMethod("tool/set", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record ToolSetParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the toolbox item being created, or null for the pointer (the selection tool).</summary>
    public string? ToolboxItemId { get; init; }
}

/// <summary>Lists the context menu entries extensions add for a selection (Phase 16r, <c>ContextMenuProvider</c>).</summary>
[RpcMethod("contextMenu/items", RpcMessageKind.Request, Result = typeof(ContextMenuItemsResult))]
public sealed record ContextMenuItemsParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the selected components, the primary first.</summary>
    public required string[] ComponentIds { get; init; }
}

/// <summary>
/// One context menu entry from a <c>ContextMenuProvider</c> (Phase 16r). Entries come as a flat list in menu order; a
/// submenu's entries name it as their <see cref="ParentId"/>.
/// </summary>
public sealed record ContextMenuItem
{
    /// <summary>Gets the entry's id (what <c>contextMenu/run</c> takes).</summary>
    public required string Id { get; init; }

    /// <summary>Gets the submenu the entry is in, or null at the top level.</summary>
    public string? ParentId { get; init; }

    /// <summary>Gets the text shown.</summary>
    public required string Title { get; init; }

    /// <summary>Gets a value indicating whether the entry can be chosen.</summary>
    public required bool Enabled { get; init; }

    /// <summary>Gets the check mark: true or false for an option, null for none.</summary>
    public bool? Checked { get; init; }

    /// <summary>
    /// Gets a command of the designer's own that the client runs for the entry instead of <c>contextMenu/run</c> (the
    /// built-in Edit Additional Templates entries, which open dialogs or the template scope), or null.
    /// </summary>
    public string? Command { get; init; }

    /// <summary>
    /// Gets a value indicating whether the entry comes from the designer's built-in design assembly: the client shows it
    /// in its place among the designer's own commands; other entries are appended under a separator.
    /// </summary>
    public bool? BuiltIn { get; init; }
}

/// <summary>Result of <c>contextMenu/items</c>.</summary>
public sealed record ContextMenuItemsResult
{
    /// <summary>Gets the entries, in menu order (a submenu's entries after it).</summary>
    public required ContextMenuItem[] Items { get; init; }
}

/// <summary>Runs an extension's context menu entry on the selection (Phase 16r): one undo step.</summary>
[RpcMethod("contextMenu/run", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record ContextMenuRunParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the selected components, the primary first (those the entries were listed for).</summary>
    public required string[] ComponentIds { get; init; }

    /// <summary>Gets the entry (<see cref="ContextMenuItem.Id"/>).</summary>
    public required string ItemId { get; init; }
}

/// <summary>
/// The connection wants the server's log (Phase 16r): its warnings and errors (or, with <see cref="Level"/>, from that
/// level up) arrive as <c>log/entry</c> notifications, for the IDE's own output window. The designer's own entries carry no file contents.
/// </summary>
[RpcMethod("log/subscribe", RpcMessageKind.ClientNotification)]
public sealed record LogSubscribeParams
{
    /// <summary>Gets the lowest level sent: trace, debug, information, warning (the default), error or critical.</summary>
    public string? Level { get; init; }
}

/// <summary>One entry of the server's log (Phase 16r), sent to connections that sent <c>log/subscribe</c>.</summary>
[RpcMethod("log/entry", RpcMessageKind.ServerNotification)]
public sealed record LogEntryParams
{
    /// <summary>Gets the level: trace, debug, information, warning, error or critical.</summary>
    public required string Level { get; init; }

    /// <summary>Gets the category (the logger's name, for example <c>WpfNT.Designer.Server.Rpc.DesignerSession</c>).</summary>
    public required string Category { get; init; }

    /// <summary>Gets the message: the logger's formatted message (names, paths, positions and codes); an exception by its type only.</summary>
    public required string Message { get; init; }

    /// <summary>Gets the time, ISO 8601 UTC.</summary>
    public required string Time { get; init; }
}

/// <summary>
/// Reads a file the server named in one of the document's problems (Phase 16r): standalone mode shows a file that is
/// not XAML read-only at the problem's line. Other files are refused.
/// </summary>
[RpcMethod("source/read", RpcMessageKind.Request, Result = typeof(SourceReadResult))]
public sealed record SourceReadParams
{
    /// <summary>Gets the document whose problems name the file.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the file, as the problem names it.</summary>
    public required string Path { get; init; }
}

/// <summary>Result of <c>source/read</c>.</summary>
public sealed record SourceReadResult
{
    /// <summary>Gets the file's text.</summary>
    public required string Text { get; init; }
}
