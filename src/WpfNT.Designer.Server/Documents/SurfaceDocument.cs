// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using Microsoft.Extensions.Logging;
using WpfNT.Designer.Server.Streaming;
using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server.Documents;

/// <summary>An open document: its surface in the surface host, its frame stream and the clients attached to it.</summary>
internal sealed class SurfaceDocument
{
    private readonly List<IDocumentClient> clients = [];

    private SurfaceDocument(int id, string path, HostDocument host, FrameStreamer streamer, Func<byte[], Task> sendFrame)
    {
        Id = id;
        Path = path;
        Host = host;
        Streamer = streamer;
        SendFrame = sendFrame;
        LastBounds = (host.Width, host.Height);
    }

    public int Id { get; }

    /// <summary>Gets the path the document was opened with (a file, <c>sample:</c> or <c>type:</c>).</summary>
    public string Path { get; }

    /// <summary>Gets the sender of frames to the session that opened the document (panel clients get no frames).</summary>
    public Func<byte[], Task> SendFrame { get; }

    /// <summary>Gets the clients that receive the document's notifications, the opening session first.</summary>
    public IDocumentClient[] Clients
    {
        get
        {
            lock (clients)
            {
                return [.. clients];
            }
        }
    }

    public HostDocument Host { get; }

    /// <summary>
    /// Gets or sets the watcher of the document's file in standalone mode (WPF-1): a write by another editor is taken
    /// while the designer has no unsaved changes. Disposed when the document closes.
    /// </summary>
    public FileSystemWatcher? FileWatcher { get; set; }

    /// <summary>
    /// Gets or sets the disk text a save was refused for (it changed on disk under unsaved designer changes): the next
    /// save over that same text overwrites it.
    /// </summary>
    public string? RefusedDiskText { get; set; }

    // Set while a request of this document waits for its IDE host with the request gate left (Phase 16g).
    private TaskCompletionSource? hostWait;

    /// <summary>Gets a task that completes when the document stops waiting for its IDE host, or null.</summary>
    public Task? HostWait => Volatile.Read(ref hostWait)?.Task;

    /// <summary>Marks the document as waiting for its IDE host (the caller holds the request gate).</summary>
    public void BeginHostWait() => Volatile.Write(ref hostWait, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

    /// <summary>Ends the wait (the caller holds the request gate again); requests waiting for it go on.</summary>
    public void EndHostWait() => Interlocked.Exchange(ref hostWait, null)?.TrySetResult();

    public FrameStreamer Streamer { get; }

    /// <summary>Gets or sets the editor of a XAML document (null for samples, controls and unreadable files).</summary>
    public Editing.DocumentEditor? Editor { get; set; }

    /// <summary>Gets or sets the root size last reported to the client.</summary>
    public (double Width, double Height) LastBounds { get; set; }

    /// <summary>Gets or sets why the IDE buffer last sent with <c>document/update</c> did not parse (the surface keeps the last text that did), or null.</summary>
    public Protocol.Messages.Diagnostic? TextError { get; set; }

    /// <summary>
    /// Gets or sets the text of the last <c>document/update</c> that did not parse (the sender agrees on it; the
    /// designer keeps the last text that did), or null (Phase 16g).
    /// </summary>
    public string? UnparsedText { get; set; }

    /// <summary>
    /// Gets or sets the text that did not parse that an undo took back (WPF-2) and the text the undo left, for redo to
    /// bring the broken text again while nothing changed since; null when the last undo was not of such a text.
    /// </summary>
    public (string Broken, string Kept)? UndoneUnparsedText { get; set; }

    /// <summary>
    /// Gets the document's recent changes and the IDE updates already taken (Phase 16h): what an IDE update
    /// computed against an older text is rebased through.
    /// </summary>
    public Editing.TextHistory History { get; } = new();

    /// <summary>Gets or sets the diagnostics last sent to the clients (JSON), to send only changes.</summary>
    public string? LastDiagnostics { get; set; }

    /// <summary>Gets or sets whether the diagnostics last sent said the surface is stale.</summary>
    public bool LastStale { get; set; }

    /// <summary>Gets or sets a value indicating whether the client shows a non-empty glyph layer for this document.</summary>
    public bool HasGlyphLayer { get; set; }

    public void Attach(IDocumentClient client)
    {
        lock (clients)
        {
            clients.Add(client);
        }
    }

    public void Detach(IDocumentClient client)
    {
        lock (clients)
        {
            clients.Remove(client);
        }
    }

    /// <summary>Opens a document. Returns null with a message for people when it cannot be opened.</summary>
    public static async Task<(SurfaceDocument? Document, string? Error)> OpenAsync(
        int id, string path, SurfaceHostManager hosts, Func<byte[], Task> sendFrame, bool allowCompression, ILogger logger, Protocol.Messages.EditorTheme? theme = null)
    {
        HostDocument host;
        try
        {
            host = await hosts.OpenAsync(path, theme: theme);
        }
        catch (SurfaceHostException e)
        {
            return (null, e.Message);
        }

        var streamer = new FrameStreamer((uint)id, (v, full) => hosts.RenderFrameAsync(host, (uint)id, v, full, allowCompression), sendFrame, logger);
        return (new SurfaceDocument(id, path, host, streamer, sendFrame), null);
    }
}
