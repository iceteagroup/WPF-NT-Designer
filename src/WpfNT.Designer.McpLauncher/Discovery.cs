// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WpfNT.Designer.McpLauncher;

/// <summary>
///  The discovery files of the running designer servers: each server with an MCP endpoint writes
///  <c>~/.nt-designer/wpf/&lt;pid&gt;.json</c> (its endpoint, token, project and when the user last worked in it),
///  readable by the user only, and deletes it when it stops. The launcher reads them; nothing else does.
/// </summary>
public static class Discovery
{
    /// <summary>The designer's name: its folder under the discovery root, and its MCP server name.</summary>
    public const string Designer = "wpf";

    /// <summary>The MCP server name agents know the designer by (their config entries, serverInfo).</summary>
    public const string ServerName = "wpf-nt-designer";

    /// <summary>Overrides the discovery root (tests; a user who keeps it elsewhere).</summary>
    public const string RootVariable = "NT_DESIGNER_HOME";

    /// <summary>The discovery root: <c>$NT_DESIGNER_HOME</c>, else <c>~/.nt-designer</c>.</summary>
    public static string DefaultRoot =>
        Environment.GetEnvironmentVariable(RootVariable) is { Length: > 0 } root
            ? root
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nt-designer");

    /// <summary>This designer's folder under a discovery root.</summary>
    public static string Folder(string root) => Path.Combine(root, Designer);

    /// <summary>Writes (or rewrites) a server's discovery file, atomically and readable by the user only.</summary>
    public static void Write(string root, ServerEntry entry)
    {
        string folder = Folder(root);
        CreatePrivateDirectory(root);
        CreatePrivateDirectory(folder);
        string path = Path.Combine(folder, $"{entry.ProcessId}.json");
        string temp = path + ".tmp";
        using (FileStream stream = CreatePrivateFile(temp))
        {
            stream.Write(Encoding.UTF8.GetBytes(entry.ToJson().ToJsonString()));
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Deletes a server's discovery file.</summary>
    public static void Delete(string root, int processId)
    {
        try
        {
            File.Delete(Path.Combine(Folder(root), $"{processId}.json"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left behind: the launcher skips (and removes) the files of processes that are gone.
        }
    }

    /// <summary>The servers running now. The files of servers that are gone are removed.</summary>
    public static List<ServerEntry> Read(string root)
    {
        List<ServerEntry> servers = [];
        string folder = Folder(root);
        if (!Directory.Exists(folder))
        {
            return servers;
        }

        foreach (string file in Directory.EnumerateFiles(folder, "*.json"))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(file), out _))
            {
                continue;
            }

            ServerEntry? entry;
            try
            {
                entry = ServerEntry.FromJson(JsonNode.Parse(File.ReadAllText(file)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                continue;
            }

            if (entry is null)
            {
                continue;
            }

            if (!IsRunning(entry.ProcessId))
            {
                Delete(root, entry.ProcessId);
                continue;
            }

            servers.Add(entry);
        }

        return servers;
    }

    /// <summary>
    ///  The server to forward to: of those whose project folder holds the agent's working folder, else of all, the one
    ///  the user worked in last.
    /// </summary>
    public static ServerEntry? Pick(IReadOnlyList<ServerEntry> servers, string? workingFolder)
    {
        IEnumerable<ServerEntry> candidates = servers;
        if (workingFolder is not null)
        {
            ServerEntry[] here = [.. servers.Where(s => s.Folder is { } f && Contains(f, workingFolder))];
            if (here.Length > 0)
            {
                candidates = here;
            }
        }

        return candidates.OrderByDescending(s => s.ActiveAt ?? s.StartedAt).ThenByDescending(s => s.StartedAt).FirstOrDefault();
    }

    private static bool Contains(string folder, string path)
    {
        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return p.Equals(f, comparison) || p.StartsWith(f + Path.DirectorySeparatorChar, comparison);
    }

    private static bool IsRunning(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            // Under the user's profile, whose ACL already keeps other users out.
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static FileStream CreatePrivateFile(string path)
    {
        FileStreamOptions options = new() { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(path, options);
    }
}

/// <summary>One running designer server, as its discovery file describes it.</summary>
public sealed record ServerEntry(int ProcessId, Uri Endpoint, string Token, string? Version, string? Host, string? Project, string? Folder, DateTimeOffset StartedAt, DateTimeOffset? ActiveAt)
{
    public JsonObject ToJson() => new()
    {
        ["designer"] = Discovery.Designer,
        ["pid"] = ProcessId,
        ["endpoint"] = Endpoint.ToString(),
        ["token"] = Token,
        ["version"] = Version,
        ["host"] = Host,
        ["project"] = Project,
        ["folder"] = Folder,
        ["startedAt"] = StartedAt,
        ["activeAt"] = ActiveAt,
    };

    public static ServerEntry? FromJson(JsonNode? node)
    {
        if (node is not JsonObject o
            || o["pid"]?.GetValue<int>() is not int pid
            || o["endpoint"]?.GetValue<string>() is not string endpoint
            || o["token"]?.GetValue<string>() is not string token
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri)
            || !uri.IsLoopback)
        {
            return null;
        }

        return new ServerEntry(
            pid,
            uri,
            token,
            o["version"]?.GetValue<string>(),
            o["host"]?.GetValue<string>(),
            o["project"]?.GetValue<string>(),
            o["folder"]?.GetValue<string>(),
            o["startedAt"]?.GetValue<DateTimeOffset>() ?? DateTimeOffset.MinValue,
            o["activeAt"]?.GetValue<DateTimeOffset?>());
    }
}
