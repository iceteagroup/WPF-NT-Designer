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

        CheckContained(full);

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
            lock (openedHere)
            {
                openedHere.Add(opened.DocumentId);
            }
        }
        finally
        {
            connectLock.Release();
        }

        registry.Activate(opened.DocumentId);
        SurfaceDocument d = registry.TryGet(opened.DocumentId, out SurfaceDocument found) ? found : throw new McpException($"{full} did not open.");
        return Opened(d, "headless", alreadyOpen: false, note: refused is null ? null : $"The IDE did not open it ({refused}); it is open in the designer server only.");
    }

    // The documents open_document opened headless (not the user's).
    private readonly HashSet<int> openedHere = [];

    // The MCP tools act only on files of the user's projects: the server's project, and the projects of the documents
    // the user opened in a designer (the folder with their .csproj, else their own folder). The file's real path is
    // compared, so a link inside a project does not lead out of it.
    private void CheckContained(string full)
    {
        string file = RealPath(full);
        string[] roots = [.. ProjectRoots().Select(RealPath).Distinct(PathComparer)];
        if (roots.Length == 0)
        {
            throw new McpException($"{System.IO.Path.GetFileName(full)} is not opened: the designer tools open files of the user's project only, and no project is known yet. Ask the user to open a file of the project in the designer first.");
        }

        if (!roots.Any(root => Inside(file, root)))
        {
            throw new McpException($"{full} is outside the user's project ({string.Join(", ", roots)}){(file != full ? $": it leads to {file}" : "")}. The designer tools open files of the project only.");
        }
    }

    private IEnumerable<string> ProjectRoots()
    {
        if (hosts.ProjectPath is { } project && System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(project)) is { } projectDir)
        {
            yield return projectDir;
        }

        int[] own;
        lock (openedHere)
        {
            own = [.. openedHere];
        }

        foreach (SurfaceDocument d in registry.Documents())
        {
            // Not a document the tools opened themselves: that would let them widen the scope one file at a time.
            if (own.Contains(d.Id) || d.Host.Path.StartsWith(SurfaceHost.SurfaceHostMain.EditorPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            string? folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(d.Path));
            for (string? up = folder; up is not null; up = System.IO.Path.GetDirectoryName(up))
            {
                if (Directory.Exists(up) && Directory.EnumerateFiles(up, "*.csproj").Any())
                {
                    folder = up;
                    break;
                }
            }

            if (folder is not null)
            {
                yield return folder;
            }
        }
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static bool Inside(string file, string root)
    {
        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string prefix = root.EndsWith(System.IO.Path.DirectorySeparatorChar) ? root : root + System.IO.Path.DirectorySeparatorChar;
        return file.StartsWith(prefix, comparison);
    }

    /// <summary>The path with every link on it (a folder or the file) followed to its final target.</summary>
    internal static string RealPath(string path, int depth = 0)
    {
        string full = System.IO.Path.GetFullPath(path);
        string root = System.IO.Path.GetPathRoot(full) ?? "";
        string current = root;
        foreach (string part in full[root.Length..].Split([System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = System.IO.Path.Combine(current, part);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (depth < 40 && info.Exists && info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
            {
                current = RealPath(target.FullName, depth + 1);
            }
        }

        return System.IO.Path.TrimEndingDirectorySeparator(current) is { Length: > 0 } trimmed && trimmed.Length >= root.Length ? trimmed : current;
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
