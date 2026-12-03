// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net.WebSockets;
using System.Text.Json;
using WpfNT.Designer.Protocol;
using WpfNT.Designer.Protocol.JsonRpc;
using WpfNT.Designer.Protocol.Messages;
using WpfNT.Designer.Server.Documents;
using WpfNT.Designer.Server.Editing;

namespace WpfNT.Designer.Server.Rpc;

/// <summary>Phase 16p: Reload designer and the artboard menu's preferences.</summary>
internal sealed partial class DesignerSession
{
    // Visual Studio's "Reload designer": a new surface host loads every open document again (the edited text, not the
    // file); the clients get new frames, layout and diagnostics through the reload event.
    private async Task<JsonElement> ReloadDocumentAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (DocumentReloadParams)parameters;
        SurfaceDocument document = Surface(p.DocumentId); // also a document that cannot be edited (its text does not parse)
        if (clientHost == HostKind.Standalone && document.Editor is { } editor && !ClientsDirty(editor, document)
            && File.Exists(editor.Path) && await File.ReadAllTextAsync(editor.Path, cancellationToken) is { } disk && disk != editor.SavedText)
        {
            // Standalone, the file is the document's only source: Reload designer takes a fix saved to it by another
            // editor (it kept the text the designer opened), unless the designer has unsaved changes of its own.
            await TakeTextAsync(editor, disk, cancellationToken);
            _ = editor.Save(document.UnparsedText);
        }

        await hosts.ReloadAsync(cancellationToken, await ApplicationBufferAsync(document, cancellationToken));
        return Empty();
    }

    // The IDE's buffer of App.xaml (unsaved resources defined there), for a restart of the surface host this
    // server asks for (Reload designer, Disable project code; Phase 16h), through the IDE host of the given document or,
    // without one, of any open document. Null when there is no such IDE, it does not have App.xaml open, or it fails to
    // answer: the new host then reads the file.
    private async Task<string?> ApplicationBufferAsync(SurfaceDocument? document, CancellationToken cancellationToken)
    {
        if (hosts.Project?.ApplicationDefinition is not { } application)
        {
            return null;
        }

        // Not a document that waits for its IDE already (a second wait would replace the first one's, and the requests
        // waiting on it would never go on): the disk then.
        SurfaceDocument? from = document is not null && FileHost(document) is not null && document.HostWait is null
            ? document
            : registry.Documents().FirstOrDefault(d => FileHost(d) is not null && d.HostWait is null);
        if (from is null || FileHost(from) is not { } host)
        {
            return null;
        }

        try
        {
            HostReadFileResult read = await HostRequestAsync(
                from, host, "host/readFile", new HostReadFileParams { Path = application }, ProtocolJsonContext.Default.HostReadFileParams, ProtocolJsonContext.Default.HostReadFileResult, cancellationToken);
            return read.Text;
        }
        catch (RpcException)
        {
            return null;
        }
    }

    private Task<JsonElement> ArtboardPreferencesAsync(object parameters, CancellationToken cancellationToken) =>
        Task.FromResult(JsonSerializer.SerializeToElement(
            new ArtboardPreferencesResult
            {
                ArtboardBackground = server.Preferences.ArtboardBackground,
                EffectsEnabled = hosts.EffectsEnabled,
                ProjectCodeDisabled = hosts.ProjectPath is not null && hosts.ProjectCodeDisabled,
                HasProject = hosts.ProjectPath is not null,
            },
            ProtocolJsonContext.Default.ArtboardPreferencesResult));

    private async Task<JsonElement> SetArtboardPreferencesAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (SetArtboardPreferencesParams)parameters;
        if (p.ArtboardBackground is { } background && background is not (ArtboardPreferences.Plain or ArtboardPreferences.Checkerboard))
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, $"'{background}' is not an artboard background ({ArtboardPreferences.Plain} or {ArtboardPreferences.Checkerboard}).");
        }

        if (p.ProjectCodeDisabled is not null && hosts.ProjectPath is null)
        {
            throw new RpcException(RpcErrorCodes.InvalidRequest, "The designer has no project, so it runs no project code to disable.");
        }

        try
        {
            if (p.ArtboardBackground is { } artboard)
            {
                server.Preferences.SetArtboardBackground(artboard);
            }

            if (p.EffectsEnabled is bool effects)
            {
                server.Preferences.SetEffectsEnabled(effects);
                if (effects != hosts.EffectsEnabled)
                {
                    // Every surface draws again with (or without) its effects.
                    await hosts.SetEffectsAsync(effects, cancellationToken);
                    InvalidateAll();
                }
            }

            if (p.ProjectCodeDisabled is bool disabled && hosts.ProjectPath is { } project)
            {
                server.Preferences.SetProjectCodeDisabled(project, disabled);
                if (disabled != hosts.ProjectCodeDisabled)
                {
                    // The host loads (or no longer loads) the project's assemblies only when it starts.
                    string? application = await ApplicationBufferAsync(null, cancellationToken);
                    hosts.ProjectCodeDisabled = disabled;
                    await hosts.ReloadAsync(cancellationToken, application);
                }
            }
        }
        catch (ArtboardPreferencesException e)
        {
            throw new RpcException(RpcErrorCodes.InternalError, e.Message);
        }

        return Empty();
    }

    // Every document of the server renders again (the streamers send only what changed).
    private void InvalidateAll()
    {
        foreach (SurfaceDocument document in registry.Documents())
        {
            document.Streamer.Invalidate();
        }
    }

    // Another page (or this one) changed the preferences: this client shows them (a second page sees the checkerboard).
    private void OnPreferencesChanged() => _ = NotifyPreferencesAsync();

    private async Task NotifyPreferencesAsync()
    {
        try
        {
            // The values as saved (the host may still be switching to them).
            var changed = new ArtboardPreferencesChangedParams
            {
                ArtboardBackground = server.Preferences.ArtboardBackground,
                EffectsEnabled = server.Preferences.EffectsEnabled,
                ProjectCodeDisabled = hosts.ProjectPath is { } project && server.Preferences.ProjectCodeDisabled(project),
                HasProject = hosts.ProjectPath is not null,
            };
            await SendAsync(RpcCodec.WriteNotification("artboard/preferencesChanged", JsonSerializer.SerializeToElement(changed, ProtocolJsonContext.Default.ArtboardPreferencesChangedParams)), WebSocketMessageType.Text, CancellationToken.None);
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException or OperationCanceledException)
        {
            LogIgnoredNotification(logger, sessionId, "artboard/preferencesChanged to a closed client");
        }
    }
}
