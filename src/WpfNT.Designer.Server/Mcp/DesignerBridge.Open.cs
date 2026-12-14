// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using WpfNT.Designer.Protocol;
using WpfNT.Designer.Protocol.Messages;
using WpfNT.Designer.Server.Documents;

namespace WpfNT.Designer.Server.Mcp;

/// <summary>
/// open_document: a XAML file in the IDE's designer when an IDE is attached (<c>host/openDocument</c> to the IDE host
/// of an open designer), else in the server alone (headless: the tools see and change it, no IDE view shows it).
/// </summary>
internal sealed partial class DesignerBridge
{
    /// <summary>How long open_document waits for the IDE's designer to open the document.</summary>
    internal static TimeSpan IdeOpenTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets a value indicating whether open_document may open a file headless (<c>--no-mcp-headless</c>).</summary>
    public bool AllowHeadless { get; init; } = true;

    public async Task<string> OpenDocumentAsync(string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new McpException("Give the full path of a .xaml file.");
        }

        string full;
        try
        {
            full = System.IO.Path.GetFullPath(path.Trim().Trim('"'));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new McpException($"'{path}' is not a file path: {e.Message}");
        }

        if (!full.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
        {
            throw new McpException($"{System.IO.Path.GetFileName(full)} is not a .xaml file; the designer opens XAML views, windows, pages and dictionaries.");
        }

        if (!File.Exists(full))
        {
            throw new McpException($"{full} does not exist.");
        }

        // The IDE host of the designer the user worked in last, else of any open designer.
        IDocumentClient? ide = (Active() is { } active ? [active] : Array.Empty<SurfaceDocument>())
            .Concat(registry.Documents())
            .Where(d => d.HostWait is null)
            .SelectMany(d => d.Clients)
            .FirstOrDefault(c => c.EditsFiles);
        SurfaceDocument? open = Find(full);
        string? refused = null;
        if (ide is not null)
        {
            try
            {
                JsonElement answer = await ide.RequestAsync(
                    "host/openDocument",
                    JsonSerializer.SerializeToElement(new HostOpenDocumentParams { Path = full }, ProtocolJsonContext.Default.HostOpenDocumentParams),
                    cancellationToken);
                HostOpenDocumentResult? result = answer.Deserialize(ProtocolJsonContext.Default.HostOpenDocumentResult);
                if (result is { Opened: true })
                {
                    SurfaceDocument shown = open ?? await WaitForAsync(full, cancellationToken)
                        ?? throw new McpException($"The IDE was asked to open {System.IO.Path.GetFileName(full)} in the designer, but its designer did not open it within {IdeOpenTimeout.TotalSeconds:0} seconds. Its tab may show why.");
                    registry.Activate(shown.Id);
                    return Opened(shown, "ide", alreadyOpen: open is not null);
                }

                refused = result?.Message ?? "The IDE did not open it.";
            }
            catch (Exception e) when (e is HostRequestException or JsonException)
            {
                // An IDE host from before host/openDocument answers with an error: open it here instead.
                refused = e.Message;
            }
        }

        if (open is not null)
        {
            registry.Activate(open.Id);
            return Opened(open, open.Clients.Any(c => c.EditsFiles) ? "ide" : "headless", alreadyOpen: true);
        }

        if (!AllowHeadless)
        {
            throw new McpException(ide is null
                ? $"No IDE designer is open to open {System.IO.Path.GetFileName(full)} in, and this server does not open files on its own (--no-mcp-headless). Ask the user to open it in the designer."
                : $"The IDE did not open {System.IO.Path.GetFileName(full)}: {refused}");
        }

        // The endpoint's own session opens it, so it is the document's owner (no document/attach).
        DocumentOpenResult opened;
        await connectLock.WaitAsync(cancellationToken);
        try
        {
            client ??= await LoopbackClient.ConnectAsync(runSession, cancellationToken);
            opened = await client.RequestAsync("document/open", new DocumentOpenParams { Path = full }, ProtocolJsonContext.Default.DocumentOpenParams, ProtocolJsonContext.Default.DocumentOpenResult, cancellationToken);
            attached.Add(opened.DocumentId);
        }
        finally
        {
            connectLock.Release();
        }

        registry.Activate(opened.DocumentId);
        SurfaceDocument d = registry.TryGet(opened.DocumentId, out SurfaceDocument found) ? found : throw new McpException($"{full} did not open.");
        return Opened(d, "headless", alreadyOpen: false, note: refused is null ? null : $"The IDE did not open it ({refused}); it is open in the designer server only.");
    }

    private string Opened(SurfaceDocument d, string shownIn, bool alreadyOpen, string? note = null) => new JsonObject
    {
        ["document"] = d.Id,
        ["path"] = d.Path,
        ["rootType"] = d.Editor?.Model.Root.LocalName,
        ["editable"] = d.Editor is not null,
        ["shownIn"] = shownIn,
        ["alreadyOpen"] = alreadyOpen ? true : null,
        ["note"] = note ?? (shownIn == "headless" ? "No IDE view shows this document: it is open in the designer server only. Save it with save; render shows it." : null),
        ["problems"] = d.LastStale ? new JsonArray(new JsonObject { ["severity"] = "error", ["code"] = "not-loaded", ["message"] = "The XAML did not load; check says why." }) : null,
    }.ToJsonString(Json);

    private SurfaceDocument? Find(string path) =>
        registry.Documents().FirstOrDefault(d => string.Equals(System.IO.Path.GetFullPath(d.Path), path, OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

    private async Task<SurfaceDocument?> WaitForAsync(string path, CancellationToken cancellationToken)
    {
        DateTime until = DateTime.UtcNow + IdeOpenTimeout;
        while (DateTime.UtcNow < until)
        {
            if (Find(path) is { } d)
            {
                return d;
            }

            await Task.Delay(100, cancellationToken);
        }

        return null;
    }
}
