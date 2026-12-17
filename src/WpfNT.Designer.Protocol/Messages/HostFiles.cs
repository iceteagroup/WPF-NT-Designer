// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>
/// Reads another file's text from the IDE (Phase 16g): the buffer of the file when the IDE has it open, so the
/// designer computes its edit against unsaved changes. Sent only to a connection that declared
/// <see cref="InitializeParams.HostEditsFiles"/>.
/// </summary>
[RpcMethod("host/readFile", RpcMessageKind.ServerRequest, Result = typeof(HostReadFileResult))]
public sealed record HostReadFileParams
{
    /// <summary>Gets the full path of the file.</summary>
    public required string Path { get; init; }
}

/// <summary>Result of <c>host/readFile</c>.</summary>
public sealed record HostReadFileResult
{
    /// <summary>Gets the buffer's text, or null when the IDE does not have the file open (the designer reads the disk).</summary>
    public string? Text { get; init; }
}

/// <summary>
/// Edits another file in the IDE (Phase 16g): the code-behind of a new event handler, App.xaml or a dictionary of a
/// new resource. The host applies the edits to the file's buffer, opening it as a document when needed, and does not
/// save it. With <see cref="DocumentEdits"/>, the designer document's own edits of the same designer step are applied
/// with them as one undo step of the IDE (instead of the <c>document/sourceChanged</c> the host would get). Hosts
/// answer it at once, never behind their own requests to the server, and refuse paths outside the workspace.
/// </summary>
[RpcMethod("host/editFile", RpcMessageKind.ServerRequest, Result = typeof(HostEditFileResult))]
public sealed record HostEditFileParams
{
    /// <summary>Gets the full path of the file.</summary>
    public required string Path { get; init; }

    /// <summary>Gets the file's edits, in order, each against the text produced by the previous ones.</summary>
    public required TextEdit[] Edits { get; init; }

    /// <summary>
    /// Gets the SHA-256 (lower-case hex, of the UTF-8 text) of the file text the edits were computed from: the host
    /// refuses when its text is no longer that one.
    /// </summary>
    public required string BaseHash { get; init; }

    /// <summary>Gets the designer document the edit belongs to.</summary>
    public required int DocumentId { get; init; }

    /// <summary>
    /// Gets the designer document's own edits of the same step (against the text host and designer last agreed on),
    /// or null when the step changed only the other file.
    /// </summary>
    public TextEdit[]? DocumentEdits { get; init; }

    /// <summary>
    /// Gets the SHA-256 of the document text <see cref="DocumentEdits"/> apply to: the host refuses when neither its
    /// buffer nor the text it last agreed on with the designer has this hash (a buffer with it is edited as it is).
    /// </summary>
    public string? DocumentBaseHash { get; init; }

    /// <summary>Gets a name for the IDE's undo step (Visual Studio's and Rider's undo menus show it).</summary>
    public string? Label { get; init; }
}

/// <summary>Result of <c>host/editFile</c>.</summary>
public sealed record HostEditFileResult
{
    /// <summary>
    /// Gets a value indicating whether the edits were applied. When false nothing was applied (the designer then does
    /// not make the step), and when the document's buffer had moved on the host sends it with <c>document/update</c>.
    /// </summary>
    public required bool Applied { get; init; }

    /// <summary>Gets why the edits were not applied, for people.</summary>
    public string? Message { get; init; }

    /// <summary>
    /// Gets the document's buffer when the edits were refused because it moved on since the text the designer computed
    /// <see cref="HostEditFileParams.DocumentEdits"/> against (Phase 16h). The host then agrees on this text and
    /// does not send it: the designer re-applies its edit on it and asks again (with this text's hash as
    /// <see cref="HostEditFileParams.DocumentBaseHash"/>), or, when the edit overlaps the typing, takes the buffer as it is.
    /// </summary>
    public string? DocumentText { get; init; }
}

/// <summary>
/// Opens a XAML file in the IDE's designer (MCP open_document): the host opens the file with the designer, or brings
/// its designer forward when it is open, and answers once it asked the IDE to. The designer page then opens the
/// document as usual (<c>document/open</c>). Sent only to a connection that declared
/// <see cref="InitializeParams.HostEditsFiles"/>; hosts refuse paths outside the workspace.
/// </summary>
[RpcMethod("host/openDocument", RpcMessageKind.ServerRequest, Result = typeof(HostOpenDocumentResult))]
public sealed record HostOpenDocumentParams
{
    /// <summary>Gets the full path of the file.</summary>
    public required string Path { get; init; }
}

/// <summary>Result of <c>host/openDocument</c>.</summary>
public sealed record HostOpenDocumentResult
{
    /// <summary>Gets a value indicating whether the IDE is opening the file in the designer.</summary>
    public required bool Opened { get; init; }

    /// <summary>Gets why it is not, for people.</summary>
    public string? Message { get; init; }
}

/// <summary>
/// Saves files through the IDE (MCP save): the host saves the open documents among the paths (the XAML and the
/// code-behind the designer edited in the IDE's buffers), so the IDE's dirty state follows, and answers once they are
/// written. Sent only to a connection that declared <see cref="InitializeParams.HostEditsFiles"/>; a host that does not
/// know the request answers with an error, and the server then writes the XAML itself.
/// </summary>
[RpcMethod("host/saveFiles", RpcMessageKind.ServerRequest, Result = typeof(HostSaveFilesResult))]
public sealed record HostSaveFilesParams
{
    /// <summary>Gets the full paths of the files to save.</summary>
    public required string[] Paths { get; init; }
}

/// <summary>Result of <c>host/saveFiles</c>.</summary>
public sealed record HostSaveFilesResult
{
    /// <summary>Gets the paths the IDE saved (open and changed); the others were not open or had no changes.</summary>
    public required string[] Saved { get; init; }
}
