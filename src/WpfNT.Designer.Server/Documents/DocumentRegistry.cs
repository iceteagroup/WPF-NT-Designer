// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Server.Documents;

/// <summary>A connection that receives a document's notifications: the session that opened it or a panel client.</summary>
internal interface IDocumentClient
{
    /// <summary>Sends a JSON-RPC text message to the client.</summary>
    Task SendTextAsync(byte[] message);

    /// <summary>The document was closed by the session that opened it; forget its identifier.</summary>
    void Detached(int documentId);

    /// <summary>
    /// Gets a value indicating whether the client edits the IDE's buffers of other files (an IDE host's own connection
    /// that declared <c>hostEditsFiles</c>, Phase 16g): it answers <c>host/readFile</c> and <c>host/editFile</c>.
    /// </summary>
    bool EditsFiles { get; }

    /// <summary>
    /// Sends a server-to-client request and waits for the answer (Phase 16g). Throws <see cref="HostRequestException"/>
    /// when the client answers with an error, does not answer within the time limit, or the connection closes.
    /// </summary>
    Task<System.Text.Json.JsonElement> RequestAsync(string method, System.Text.Json.JsonElement parameters, CancellationToken cancellationToken);
}

/// <summary>A server-to-client request that failed: an error answer, no answer in time, or a closed connection.</summary>
internal sealed class HostRequestException(string message) : Exception(message);

/// <summary>
/// The documents open in the server, shared by every session: document identifiers are unique server-wide so
/// a panel client can attach to a document by the identifier the designer page got from <c>document/open</c>.
/// </summary>
internal sealed class DocumentRegistry
{
    private readonly Dictionary<int, SurfaceDocument> documents = [];
    private readonly Dictionary<int, int> editorOwners = [];
    private readonly Dictionary<int, DateTimeOffset> activeAt = [];
    private int lastId;

    /// <summary>
    /// Gets the gate every request passes through: requests of all sessions run one at a time, so a panel client and
    /// the designer page never edit a document concurrently.
    /// </summary>
    public SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>Gets the server's snapping and grid options, shared by every session (Phase 16b).</summary>
    public Editing.DesignerSettings Settings { get; } = new();

    public int NextId() => Interlocked.Increment(ref lastId);

    public void Add(SurfaceDocument document)
    {
        lock (documents)
        {
            documents.Add(document.Id, document);
            activeAt[document.Id] = DateTimeOffset.UtcNow;
        }

        Activated?.Invoke(document.Id);
    }

    /// <summary>Raised after the user worked in a document (the MCP discovery file records when).</summary>
    public event Action<int>? Activated;

    /// <summary>
    /// The user worked in the document's designer (a request of a session that is not the MCP endpoint's): the MCP
    /// tools act on the document the user worked in last when they are given none.
    /// </summary>
    public void Activate(int id)
    {
        lock (documents)
        {
            if (!documents.ContainsKey(id))
            {
                return;
            }

            activeAt[id] = DateTimeOffset.UtcNow;
        }

        Activated?.Invoke(id);
    }

    /// <summary>When the user last worked in the document's designer (UTC), or null.</summary>
    public DateTimeOffset? ActiveAt(int id)
    {
        lock (documents)
        {
            return activeAt.TryGetValue(id, out DateTimeOffset at) ? at : null;
        }
    }

    public bool TryGet(int id, out SurfaceDocument document)
    {
        lock (documents)
        {
            return documents.TryGetValue(id, out document!);
        }
    }

    public void Remove(int id)
    {
        lock (documents)
        {
            documents.Remove(id);
            editorOwners.Remove(id);
            activeAt.Remove(id);
        }
    }

    /// <summary>Gets the open documents, without property editor surfaces, by identifier.</summary>
    public SurfaceDocument[] Documents()
    {
        lock (documents)
        {
            return [.. documents.Values.Where(d => !editorOwners.ContainsKey(d.Id)).OrderBy(d => d.Id)];
        }
    }

    /// <summary>Records that <paramref name="surface"/> is a property editor surface editing <paramref name="owner"/>.</summary>
    public void SetEditorOwner(int surface, int owner)
    {
        lock (documents)
        {
            editorOwners[surface] = owner;
        }
    }

    /// <summary>
    /// Gets a task that completes when the document (or the document an editor surface edits) stops waiting for its IDE
    /// host (Phase 16g), or null when it is not waiting.
    /// </summary>
    public Task? HostWaitOf(int id)
    {
        SurfaceDocument? document;
        lock (documents)
        {
            if (editorOwners.TryGetValue(id, out int owner))
            {
                id = owner;
            }

            documents.TryGetValue(id, out document);
        }

        return document?.HostWait;
    }

    public bool TryGetEditorOwner(int surface, out int owner)
    {
        lock (documents)
        {
            return editorOwners.TryGetValue(surface, out owner);
        }
    }

    /// <summary>Gets the open editor surfaces of a document.</summary>
    public SurfaceDocument[] EditorsOf(int owner)
    {
        lock (documents)
        {
            return [.. editorOwners.Where(e => e.Value == owner && documents.ContainsKey(e.Key)).Select(e => documents[e.Key])];
        }
    }
}
