// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Protocol;
using WpfNT.Designer.Protocol.JsonRpc;
using WpfNT.Designer.Protocol.Messages;
using WpfNT.Designer.Serialization.Xaml;
using WpfNT.Designer.Server.Documents;
using WpfNT.Designer.Server.Editing;

namespace WpfNT.Designer.Server.Rpc;

/// <summary>
/// Other files a designer step changes (Phase 16g, D-130 to D-132): the code-behind of a new event handler, App.xaml or
/// a resource dictionary of a new resource. In an IDE host whose own connection declared <c>hostEditsFiles</c>, the
/// file is read from the IDE's buffer (<c>host/readFile</c>) and edited there (<c>host/editFile</c>), together with the
/// document's own edit as one IDE undo step; the IDE saves it. Otherwise (standalone, or a host without it) the server
/// reads and writes the file on disk. Either way the change is linked to the document's undo step, so the designer's
/// undo and redo revert and repeat it, unless the file changed since (then that part is skipped with a warning).
/// </summary>
internal sealed partial class DesignerSession
{
    // The connection attached to a document that edits other files in the IDE, or null.
    private static IDocumentClient? FileHost(SurfaceDocument document) => document.Clients.FirstOrDefault(c => c.EditsFiles);

    /// <summary>
    /// Reads another file for an edit: the IDE's buffer when the document's IDE host has the file open, else the disk.
    /// A failure of the IDE host or of the disk read is an <see cref="RpcException"/>.
    /// </summary>
    private async Task<string> ReadOtherFileAsync(SurfaceDocument document, string path, CancellationToken cancellationToken)
    {
        (string? text, string? unreadable) = await TryReadOtherFileAsync(document, path, cancellationToken);
        return text ?? throw new RpcException(RpcErrorCodes.InvalidRequest, unreadable!);
    }

    /// <summary>
    /// Reads another file like <see cref="ReadOtherFileAsync"/>, but a disk read that fails (a file the IDE does not
    /// have open, or standalone) is returned as the problem ("X could not be read: ...") rather than thrown. A failure of
    /// the IDE host itself (refused, an error answer, no answer, the connection closed) is still thrown.
    /// </summary>
    private async Task<(string? Text, string? Unreadable)> TryReadOtherFileAsync(SurfaceDocument document, string path, CancellationToken cancellationToken)
    {
        if (FileHost(document) is { } host)
        {
            HostReadFileResult read = await HostRequestAsync(
                document, host, "host/readFile", new HostReadFileParams { Path = path }, ProtocolJsonContext.Default.HostReadFileParams, ProtocolJsonContext.Default.HostReadFileResult, cancellationToken);
            if (read.Text is { } text)
            {
                return (text, null);
            }
        }

        try
        {
            return ((await DiskText.ReadAsync(path, cancellationToken)).Text, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return (null, $"{Path.GetFileName(path)} could not be read: {e.Message}");
        }
    }

    // A request to the document's IDE host. The request gate is left while the IDE answers: requests for other
    // documents go on; those for this document wait (DocumentRegistry.HostWaitOf). The caller holds the gate.
    private async Task<TResult> HostRequestAsync<TParams, TResult>(SurfaceDocument document, IDocumentClient host, string method, TParams parameters, JsonTypeInfo<TParams> parametersInfo, JsonTypeInfo<TResult> resultInfo, CancellationToken cancellationToken)
    {
        JsonElement result;
        document.BeginHostWait();
        registry.Gate.Release();
        try
        {
            result = await host.RequestAsync(method, JsonSerializer.SerializeToElement(parameters, parametersInfo), cancellationToken);
        }
        catch (HostRequestException e)
        {
            throw new RpcException(RpcErrorCodes.InvalidRequest, e.Message);
        }
        finally
        {
            await registry.Gate.WaitAsync(CancellationToken.None);
            document.EndHostWait();
        }

        try
        {
            return result.Deserialize(resultInfo) ?? throw new RpcException(RpcErrorCodes.InvalidRequest, $"The IDE answered {method} with nothing.");
        }
        catch (JsonException)
        {
            throw new RpcException(RpcErrorCodes.InvalidRequest, $"The IDE's answer to {method} is not valid.");
        }
    }

    /// <summary>
    /// Makes another file's change of a designer step. Through the IDE host when the document has one (with the
    /// document's own edit, <paramref name="documentEdit"/> against <paramref name="documentBefore"/>, as one IDE undo
    /// step), else on disk. Returns whether the change was made (and the client the document's edit went to, which must
    /// not get <c>document/sourceChanged</c> for it), or why not: the file changed since (on disk), the IDE refused, or
    /// it did not answer.
    /// </summary>
    private async Task<FileOutcome> ApplyFileChangeAsync(SurfaceDocument document, FileChange change, SourceEdit? documentEdit, string documentBefore, string label, CancellationToken cancellationToken)
    {
        string name = Path.GetFileName(change.Path);
        SourceEdit edit = DocumentEditor.Diff(change.Before, change.After);
        if (FileHost(document) is { } host)
        {
            var parameters = new HostEditFileParams
            {
                Path = change.Path,
                Edits = [new TextEdit { Start = edit.Start, Length = edit.Length, NewText = edit.NewText }],
                BaseHash = TextHash(change.Before),
                DocumentId = document.Id,
                DocumentEdits = documentEdit is { } d ? [new TextEdit { Start = d.Start, Length = d.Length, NewText = d.NewText }] : null,
                DocumentBaseHash = documentEdit is null ? null : TextHash(documentBefore),
                Label = label,
            };
            HostEditFileResult result;
            string? rebased = null;
            string? rebasedOn = null;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    result = await HostRequestAsync(document, host, "host/editFile", parameters, ProtocolJsonContext.Default.HostEditFileParams, ProtocolJsonContext.Default.HostEditFileResult, cancellationToken);
                }
                catch (RpcException e)
                {
                    return FileOutcome.Failed($"{name} was not changed: {e.Message}");
                }

                if (result.Applied)
                {
                    break;
                }

                // The document's buffer moved on (typing) and the IDE gave it with its refusal (Phase 16h): it
                // agrees on that text and does not send it. The step's own edit is re-applied on it and asked again
                // when it does not overlap the typing; otherwise the buffer is taken and the step is not made.
                if (documentEdit is not { } own || result.DocumentText is not { } buffer)
                {
                    return FileOutcome.Failed($"{name} was not changed: {result.Message ?? "the IDE refused the edit."}");
                }

                string documentAfter = string.Concat(documentBefore.AsSpan(0, own.Start), own.NewText, documentBefore.AsSpan(own.Start + own.Length));
                document.History.AddHanded(buffer);
                if (attempt >= MaxRebaseAttempts || TextRebase.Rebase(documentBefore, buffer, documentAfter) is not { } next)
                {
                    return FileOutcome.Failed("Your edit conflicted with typing and was not applied.", buffer);
                }

                SourceEdit shifted = DocumentEditor.Diff(buffer, next);
                parameters = parameters with
                {
                    DocumentEdits = [new TextEdit { Start = shifted.Start, Length = shifted.Length, NewText = shifted.NewText }],
                    DocumentBaseHash = TextHash(buffer),
                };
                rebased = next;
                rebasedOn = buffer;
            }

            // The unsaved buffer is what the designer shows (App.xaml; a dictionary is read from disk).
            return FileOutcome.Made(host, await ReloadForAsync(change, string.Equals(hosts.Project?.ApplicationDefinition, change.Path, WpfNT.Designer.Serialization.Xaml.PathRules.Comparison) ? change.After : null, cancellationToken)) with { RebasedText = rebased, RebasedOn = rebasedOn };
        }

        (string Text, Encoding Encoding) current;
        try
        {
            current = await DiskText.ReadAsync(change.Path, cancellationToken);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return FileOutcome.Failed($"{name} was not changed: {e.Message}");
        }

        if (current.Text != change.Before)
        {
            return FileOutcome.Failed($"{name} changed since this step, so its part of the step was skipped: the designer leaves what was written there since alone.");
        }

        try
        {
            await DiskText.WriteAsync(change.Path, change.After, current.Encoding, cancellationToken);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return FileOutcome.Failed($"{name} was not changed: {e.Message}");
        }

        await NotifyAsync(document.Id, "document/sourceChanged", new SourceChangedParams
        {
            DocumentId = document.Id,
            Path = change.Path,
            Edits = [new TextEdit { Start = edit.Start, Length = edit.Length, NewText = edit.NewText }],
            BaseHash = TextHash(change.Before),
        }, ProtocolJsonContext.Default.SourceChangedParams);
        return FileOutcome.Made(null, await ReloadForAsync(change, null, cancellationToken));
    }

    // Restarts the surface host after a change of App.xaml or a dictionary. The file is changed by then, so a failure
    // here does not undo the step: it is reported (a warning) and the step goes on, the clients told of it as usual.
    private async Task<string?> ReloadForAsync(FileChange change, string? applicationText, CancellationToken cancellationToken)
    {
        if (!change.AffectsRendering)
        {
            return null;
        }

        try
        {
            if (server.ProjectReloadHook is { } hook)
            {
                await hook();
            }

            await hosts.ReloadAsync(cancellationToken, applicationText);
            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogLinkedReloadFailed(logger, e, sessionId);
            return $"{Path.GetFileName(change.Path)} was changed, but the designer could not reload the project to show it: {e.Message}";
        }
    }

    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "Session {SessionId}: reloading the project after another file's change failed.")]
    private static partial void LogLinkedReloadFailed(Microsoft.Extensions.Logging.ILogger logger, Exception exception, string sessionId);

    /// <summary>
    /// Whether another file's change was made, to which client the document's edit went with it, and what failed after
    /// it was made (a warning), or why it was not made.
    /// <para>
    /// Phase 16h: <see cref="RebasedText"/> is the document's text when the step's edit was re-applied on the
    /// IDE's moved buffer; <see cref="Buffer"/> the IDE's buffer the designer must take when it was not (the IDE agreed on
    /// it and does not send it).
    /// </para>
    /// </summary>
    private sealed record FileOutcome(bool Done, IDocumentClient? DeliveredTo, string? Problem, string? Warning = null, string? Buffer = null)
    {
        public string? RebasedText { get; init; }

        public string? RebasedOn { get; init; }

        public static FileOutcome Made(IDocumentClient? deliveredTo, string? warning) => new(true, deliveredTo, null, warning);

        public static FileOutcome Failed(string problem, string? buffer = null) => new(false, null, problem, Buffer: buffer);
    }

    // How often a step whose document buffer keeps moving is re-applied on it before the buffer is taken (Phase 16h).
    private const int MaxRebaseAttempts = 3;

    private static HostDiagnostic Warning(string message, string path) => new() { Message = message, Path = path, Code = "linked-file", IsError = false };

    /// <summary>The SHA-256 of a text's UTF-8 bytes, lower-case hex (<c>host/editFile</c>'s base hash).</summary>
    internal static string TextHash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>Another file's text on disk, read and written in the file's own encoding (its byte order mark kept).</summary>
    private static class DiskText
    {
        public static async Task<(string Text, Encoding Encoding)> ReadAsync(string path, CancellationToken cancellationToken)
        {
            byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            Encoding encoding = bytes switch
            {
                [0xEF, 0xBB, 0xBF, ..] => new UTF8Encoding(true, true),
                [0xFF, 0xFE, ..] => new UnicodeEncoding(false, true, true),
                [0xFE, 0xFF, ..] => new UnicodeEncoding(true, true, true),
                _ => new UTF8Encoding(false, true),
            };
            int preamble = encoding.GetPreamble().Length;
            return (encoding.GetString(bytes, preamble, bytes.Length - preamble), encoding);
        }

        public static Task WriteAsync(string path, string text, Encoding encoding, CancellationToken cancellationToken) =>
            File.WriteAllBytesAsync(path, [.. encoding.GetPreamble(), .. encoding.GetBytes(text)], cancellationToken);
    }
}
