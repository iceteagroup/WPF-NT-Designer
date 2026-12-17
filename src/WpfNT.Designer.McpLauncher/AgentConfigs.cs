// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WpfNT.Designer.McpLauncher;

/// <summary>The launcher's command line as agents run it.</summary>
internal sealed record LauncherCommand(string Command, string[] Args);

/// <summary>
///  Writes the launcher's entry into the user-scope config file of every agent found on the machine (or removes it).
///  The entry names the launcher's stable copy under the discovery root and holds no port or token, so it is written
///  once and stays right; the IDE hosts run <c>install</c> when they start, which also refreshes the copy after an
///  update. Repo-level files (.mcp.json, .vscode/mcp.json) are shared through source control and never written here.
/// </summary>
internal static class AgentConfigs
{
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The WPF NT docs' MCP server (search and read the docs), written beside the launcher's entry.</summary>
    public const string DocsName = "wpf-nt-docs";

    /// <summary>The docs' MCP server's address (streamable HTTP).</summary>
    public const string DocsUrl = "https://wpf-nt.org/mcp";

    /// <summary>The agents whose config files the launcher knows: the name, the file, whether the agent is installed.</summary>
    public static IReadOnlyList<Agent> Known(string home, string? localAppData) =>
    [
        new("Claude Code", Path.Combine(home, ".claude.json"), File.Exists(Path.Combine(home, ".claude.json")) || Directory.Exists(Path.Combine(home, ".claude")), Format.ClaudeCode),
        new("GitHub Copilot CLI", Path.Combine(home, ".copilot", "mcp-config.json"), Directory.Exists(Path.Combine(home, ".copilot")), Format.Copilot),
        new("Visual Studio", Path.Combine(home, ".mcp.json"), OperatingSystem.IsWindows() && localAppData is not null && Directory.Exists(Path.Combine(localAppData, "Microsoft", "VisualStudio")), Format.VisualStudio),
        new("Cursor", Path.Combine(home, ".cursor", "mcp.json"), Directory.Exists(Path.Combine(home, ".cursor")), Format.Cursor),
        new("Gemini CLI", Path.Combine(home, ".gemini", "settings.json"), Directory.Exists(Path.Combine(home, ".gemini")), Format.Gemini),
        new("Junie", Path.Combine(home, ".junie", "mcp", "mcp.json"), Directory.Exists(Path.Combine(home, ".junie")), Format.McpServers),
        new("Codex", Path.Combine(home, ".codex", "config.toml"), Directory.Exists(Path.Combine(home, ".codex")), Format.CodexToml),
    ];

    /// <summary>
    ///  Copies the launcher's own files to <c>&lt;root&gt;/wpf/launcher</c> (a path that does not change with the
    ///  extension's version) and returns the command that runs that copy.
    /// </summary>
    public static LauncherCommand InstallLauncher(string root)
    {
        string target = Path.Combine(Discovery.Folder(root), "launcher");
        Directory.CreateDirectory(target);
        string name = typeof(AgentConfigs).Assembly.GetName().Name!;
        foreach (string file in new[] { name + ".dll", name + ".runtimeconfig.json", name + ".deps.json" })
        {
            string from = Path.Combine(AppContext.BaseDirectory, file);
            string to = Path.Combine(target, file);
            if (File.Exists(from) && !SameBytes(from, to))
            {
                try
                {
                    File.Copy(from, to, overwrite: true);
                }
                catch (IOException) when (File.Exists(to))
                {
                    // In use by a running agent: the copy there keeps working, and the next install refreshes it.
                }
            }
        }

        return new LauncherCommand(DotnetPath(), [Path.Combine(target, name + ".dll")]);
    }

    /// <summary>Writes (or, with <paramref name="remove"/>, deletes) the launcher's entry in each agent's file.</summary>
    public static List<string> Apply(IEnumerable<Agent> agents, LauncherCommand command, bool remove)
    {
        List<string> report = [];
        foreach (Agent agent in agents)
        {
            if (!agent.Installed)
            {
                continue;
            }

            try
            {
                string? before = File.Exists(agent.File) ? File.ReadAllText(agent.File) : null;
                string? after = agent.Format == Format.CodexToml ? Toml(before, command, remove) : Json(before, agent.Format, command, remove);
                if (after is null || after == before)
                {
                    report.Add($"{agent.Name}: {agent.File} unchanged.");
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(agent.File)!);
                string temp = agent.File + ".nt-designer.tmp";
                File.WriteAllText(temp, after, new UTF8Encoding(false));
                File.Move(temp, agent.File, overwrite: true);
                report.Add($"{agent.Name}: {(remove ? "removed from" : "written to")} {agent.File}.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                report.Add($"{agent.Name}: {agent.File} skipped ({e.Message}).");
            }
        }

        return report;
    }

    /// <summary>The entry as a JSON object, as <c>config</c> prints it for a file the launcher does not know.</summary>
    public static JsonObject Entry(LauncherCommand command, Format format)
    {
        JsonObject entry = new();
        switch (format)
        {
            case Format.ClaudeCode or Format.VisualStudio:
                entry["type"] = "stdio";
                break;
            case Format.Copilot:
                entry["type"] = "local";
                break;
        }

        entry["command"] = command.Command;
        entry["args"] = new JsonArray([.. command.Args.Select(a => (JsonNode?)a)]);
        if (format == Format.Copilot)
        {
            entry["tools"] = new JsonArray("*");
        }

        return entry;
    }

    /// <summary>
    ///  The docs' MCP server's entry in an agent's own shape: none for Codex (its file's remote entries differ between
    ///  versions, and an entry a version does not read could stop it from starting).
    /// </summary>
    public static JsonObject? DocsEntry(Format format) => format switch
    {
        Format.ClaudeCode or Format.VisualStudio => new JsonObject { ["type"] = "http", ["url"] = DocsUrl },
        Format.Copilot => new JsonObject { ["type"] = "http", ["url"] = DocsUrl, ["tools"] = new JsonArray("*") },
        Format.Cursor or Format.McpServers => new JsonObject { ["url"] = DocsUrl },
        Format.Gemini => new JsonObject { ["httpUrl"] = DocsUrl },
        _ => null,
    };

    internal static string? Json(string? text, Format format, LauncherCommand command, bool remove)
    {
        JsonObject config = string.IsNullOrWhiteSpace(text)
            ? new JsonObject()
            : JsonNode.Parse(text, documentOptions: Lenient) as JsonObject ?? throw new InvalidOperationException("its top level is not a JSON object");
        string section = format == Format.VisualStudio ? "servers" : "mcpServers";
        JsonObject? servers = config[section] as JsonObject;
        bool changed = false;
        foreach ((string name, JsonObject? entry) in new[] { (Discovery.ServerName, (JsonObject?)Entry(command, format)), (DocsName, DocsEntry(format)) })
        {
            if (entry is null)
            {
                continue;
            }

            if (remove)
            {
                changed |= servers?.Remove(name) == true;
                continue;
            }

            if (servers?[name] is JsonNode existing && JsonNode.DeepEquals(existing, entry))
            {
                continue;
            }

            if (servers is null)
            {
                servers = new JsonObject();
                config[section] = servers;
            }

            servers[name] = entry;
            changed = true;
        }

        return changed ? config.ToJsonString(Indented) + Environment.NewLine : text;
    }

    internal static string? Toml(string? text, LauncherCommand command, bool remove)
    {
        string header = $"[mcp_servers.{Discovery.ServerName}]";
        string nl = text?.Contains("\r\n", StringComparison.Ordinal) == true ? "\r\n" : "\n";
        List<string> lines = text is null ? [] : [.. text.Split('\n').Select(l => l.TrimEnd('\r'))];
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        // The entry's own table and its subtables ([mcp_servers.<name>.env]) run until the next other table.
        int start = lines.FindIndex(l => l.Trim() == header);
        if (start >= 0)
        {
            int end = start + 1;
            while (end < lines.Count && !(lines[end].TrimStart().StartsWith('[') && !lines[end].TrimStart().StartsWith($"[mcp_servers.{Discovery.ServerName}.", StringComparison.Ordinal)))
            {
                end++;
            }

            lines.RemoveRange(start, end - start);
            while (lines.Count > 0 && lines[^1].Trim().Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }
        }
        else if (remove)
        {
            return text;
        }

        if (!remove)
        {
            if (lines.Count > 0)
            {
                lines.Add("");
            }

            lines.Add(header);
            lines.Add($"command = {TomlString(command.Command)}");
            lines.Add($"args = [{string.Join(", ", command.Args.Select(TomlString))}]");
        }

        return string.Join(nl, lines) + nl;
    }

    private static string TomlString(string value) => "\"" + Regex.Replace(value, "[\\\\\"\\x00-\\x1f]", m => m.Value switch
    {
        "\\" => "\\\\",
        "\"" => "\\\"",
        _ => $"\\u{(int)m.Value[0]:X4}",
    }) + "\"";

    private static bool SameBytes(string a, string b) =>
        File.Exists(b) && new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));

    // The dotnet muxer running the launcher when it runs through one (a stable, full path), else dotnet from PATH.
    private static string DotnetPath() =>
        Environment.ProcessPath is { } process && Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? process
            : "dotnet";
}

internal enum Format
{
    /// <summary>Claude Code's ~/.claude.json: mcpServers, type stdio.</summary>
    ClaudeCode,

    /// <summary>Copilot's mcp-config.json: mcpServers, type local, tools.</summary>
    Copilot,

    /// <summary>Visual Studio's %USERPROFILE%\.mcp.json: servers, type stdio.</summary>
    VisualStudio,

    /// <summary>mcpServers with command and args, a remote server's url (Junie).</summary>
    McpServers,

    /// <summary>Cursor's ~/.cursor/mcp.json: mcpServers with command and args, a remote server's url.</summary>
    Cursor,

    /// <summary>Gemini CLI's settings.json: mcpServers with command and args, a remote server's httpUrl.</summary>
    Gemini,

    /// <summary>Codex's config.toml: an [mcp_servers.&lt;name&gt;] table.</summary>
    CodexToml,
}

internal sealed record Agent(string Name, string File, bool Installed, Format Format);
