// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using WpfNT.Designer.Core.Editing;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Protocol;
using WpfNT.Designer.Protocol.JsonRpc;
using WpfNT.Designer.Protocol.Messages;
using WpfNT.Designer.Server.Documents;
using WpfNT.Designer.Server.Editing;

namespace WpfNT.Designer.Server.Rpc;

/// <summary>
/// Phase 16r: the extensibility API's context items and menu entries (<c>tool/set</c>, <c>contextMenu/items</c>,
/// <c>contextMenu/run</c>) and the read-only view of a file a problem names (<c>source/read</c>).
/// </summary>
internal sealed partial class DesignerSession
{
    /// <summary>The largest file <c>source/read</c> returns (2 MB).</summary>
    public const long MaxSourceRead = 2 * 1024 * 1024;

    private static bool IsUnder(string path, string root)
    {
        StringComparison comparison = WpfNT.Designer.Serialization.Xaml.PathRules.Comparison;
        string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, comparison);
    }

    // The client picked a toolbox item, or is back to the pointer: extensions see it as the Tool context item.
    private async Task<JsonElement> SetToolAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ToolSetParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        SurfaceDocument document = DocumentOf(editor);
        HostResponse response = await hosts.QueryAsync(document.Host, new HostRequest { Id = 0, Operation = HostOperation.ViewOptions, SetsTool = true, Tool = string.IsNullOrEmpty(p.ToolboxItemId) ? null : p.ToolboxItemId }, cancellationToken);
        await ReportFailuresAsync(document.Id, response.Failures ?? []);
        return Empty();
    }

    private async Task<JsonElement> ContextMenuItemsAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ContextMenuItemsParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        SurfaceDocument document = DocumentOf(editor);
        int[] indexes = [.. p.ComponentIds.Select(id => ComponentIndex(editor, id))];
        HostResponse response = await hosts.QueryAsync(document.Host, new HostRequest { Id = 0, Operation = HostOperation.ContextMenu, Indexes = indexes }, cancellationToken);
        await ReportFailuresAsync(document.Id, response.Failures ?? []);
        ContextMenuItem[] items = [.. (response.MenuItems ?? []).Select(m => new ContextMenuItem
        {
            Id = m.Id,
            ParentId = m.ParentId,
            Title = m.Title,
            Enabled = m.Enabled,
            Checked = m.Checked,
            Command = m.Command,
            BuiltIn = m.BuiltIn ? true : null,
        })];
        return JsonSerializer.SerializeToElement(new ContextMenuItemsResult { Items = items }, ProtocolJsonContext.Default.ContextMenuItemsResult);
    }

    private async Task<JsonElement> RunContextMenuAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ContextMenuRunParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int[] indexes = [.. p.ComponentIds.Select(id => ComponentIndex(editor, id))];
        if (indexes.Length == 0)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "A context menu entry runs on a selection.");
        }

        await ApplyAsync(editor, () => editor.RunMenuItemAsync(indexes, p.ItemId), cancellationToken);
        return Empty();
    }

    // Only a file one of the document's problems names (the server's own report), never any path a client asks for.
    private async Task<JsonElement> ReadSourceAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (SourceReadParams)parameters;
        SurfaceDocument document;
        lock (documents)
        {
            if (!documents.TryGetValue(p.DocumentId, out document!))
            {
                throw new RpcException(RpcErrorCodes.DocumentNotFound, $"Document {p.DocumentId} is not open in this session.");
            }
        }

        Diagnostic[] diagnostics = document.LastDiagnostics is { } json ? JsonSerializer.Deserialize(json, ProtocolJsonContext.Default.DiagnosticArray) ?? [] : [];
        bool named = diagnostics
            .SelectMany(d => (d.Exception?.Frames ?? []).Select(f => f.Path).Prepend(d.Path))
            .Any(path => path is not null && WpfNT.Designer.Serialization.Xaml.PathRules.Same(path, p.Path));
        if (!named)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "Only a file one of the document's problems names can be read.");
        }

        // A problem can name any path the XAML points at (a merged dictionary's Source): only files under the project's
        // folder or the document's are read, and only up to MaxSourceRead bytes.
        string full = Path.GetFullPath(p.Path);
        string?[] roots = [hosts.ProjectPath is { } project ? Path.GetDirectoryName(Path.GetFullPath(project)) : null, Path.IsPathFullyQualified(document.Host.Path) ? Path.GetDirectoryName(Path.GetFullPath(document.Host.Path)) : null];
        if (!roots.Any(root => root is not null && IsUnder(full, root)))
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "Only files in the project's folder or the document's can be read.");
        }

        try
        {
            if (new FileInfo(full).Length > MaxSourceRead)
            {
                throw new RpcException(RpcErrorCodes.InvalidParams, $"{Path.GetFileName(full)} is larger than {MaxSourceRead / (1024 * 1024)} MB; open it in an editor.");
            }

            return JsonSerializer.SerializeToElement(new SourceReadResult { Text = await File.ReadAllTextAsync(full, cancellationToken) }, ProtocolJsonContext.Default.SourceReadResult);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, $"{Path.GetFileName(p.Path)} could not be read ({e.GetType().Name}).");
        }
    }
}
