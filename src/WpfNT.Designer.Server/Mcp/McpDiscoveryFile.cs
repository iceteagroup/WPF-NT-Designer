// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using Microsoft.Extensions.Logging;
using WpfNT.Designer.McpLauncher;
using WpfNT.Designer.Server.Documents;

namespace WpfNT.Designer.Server.Mcp;

/// <summary>
/// This server's discovery file (<see cref="Discovery"/>): written when the MCP endpoint starts, rewritten when the
/// user works in a document (at most once a second), deleted when the server stops. The launcher (wpf-nt-designer-mcp)
/// forwards an agent's requests to the server the user worked in last.
/// </summary>
internal sealed class McpDiscoveryFile(string root, DocumentRegistry documents, Func<ServerEntry> entry, ILogger logger) : IDisposable
{
    private static readonly TimeSpan Throttle = TimeSpan.FromSeconds(1);
    private readonly object gate = new();
    private Timer? timer;
    private int pending;
    private bool disposed;

    public string Path => System.IO.Path.Combine(Discovery.Folder(root), $"{Environment.ProcessId}.json");

    /// <summary>When the user last worked in any of the documents, or null.</summary>
    public static DateTimeOffset? LastActive(DocumentRegistry documents) =>
        documents.Documents().Select(d => documents.ActiveAt(d.Id)).Where(a => a is not null).DefaultIfEmpty(null).Max();

    public void Start()
    {
        documents.Activated += OnActivated;
        timer = new Timer(_ => Write(), null, Timeout.Infinite, Timeout.Infinite);
        Write();
    }

    private void OnActivated(int id)
    {
        if (Interlocked.Exchange(ref pending, 1) == 0)
        {
            timer?.Change(Throttle, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Writes the file now (the timer; the tests).</summary>
    internal void Write()
    {
        lock (gate)
        {
            Interlocked.Exchange(ref pending, 0);
            if (disposed)
            {
                return;
            }

            try
            {
                Discovery.Write(root, entry());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("MCP: the discovery file in {Folder} could not be written ({Message}); agents' launchers will not find this server.", Discovery.Folder(root), e.Message);
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
        }

        documents.Activated -= OnActivated;
        timer?.Dispose();
        Discovery.Delete(root, Environment.ProcessId);
    }
}
