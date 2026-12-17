// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json.Nodes;
using WpfNT.Designer.McpLauncher;

namespace WpfNT.Designer.Server.Tests.Mcp;

/// <summary>
/// The MCP launcher (wpf-nt-designer-mcp): the server's discovery file, the stdio proxy that forwards an agent's
/// requests to the designer the user works in, and the agents' config entries it writes.
/// </summary>
public sealed class McpLauncherTests : IAsyncLifetime
{
    private readonly string root = Directory.CreateTempSubdirectory("nt-designer-").FullName;
    private McpFixture mcp = null!;

    public async Task InitializeAsync() => mcp = await McpFixture.StartAsync(mcpDiscoveryRoot: root);

    public async Task DisposeAsync()
    {
        await mcp.DisposeAsync();
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task TheServerWritesItsDiscoveryFile_AndTheLauncherForwardsToTheDocumentTheUserWorksIn()
    {
        McpDiscoveryFileOf().Write();
        ServerEntry entry = Assert.Single(Discovery.Read(root));
        Assert.Equal(Environment.ProcessId, entry.ProcessId);
        Assert.Equal($"http://127.0.0.1:{mcp.Server.Port}/mcp", entry.Endpoint.ToString());
        Assert.Equal(TestServer.Token, entry.Token);
        Assert.NotNull(entry.ActiveAt);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(McpDiscoveryFileOf().Path));
        }

        Dictionary<int, JsonNode> replies = await RunProxyAsync(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"wpf_get_context","arguments":{}}}""",
            """{"jsonrpc":"2.0","id":4,"method":"ping"}""");

        Assert.Equal("wpf-nt-designer", replies[1]["result"]!["serverInfo"]!["name"]!.GetValue<string>());
        Assert.Contains("get_context", replies[1]["result"]!["instructions"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains(replies[2]["result"]!["tools"]!.AsArray(), t => t!["name"]!.GetValue<string>() == "wpf_get_context");
        string context = replies[3]["result"]!["content"]![0]!["text"]!.GetValue<string>();
        Assert.Contains("OrderView", context, StringComparison.Ordinal);
        Assert.NotNull(replies[4]["result"]);

        // The tools listed are kept for an agent that starts while no designer runs.
        Assert.True(File.Exists(Path.Combine(Discovery.Folder(root), "tools.json")));

        // The file goes when the server stops.
        McpDiscoveryFileOf().Dispose();
        Assert.Empty(Discovery.Read(root));
        Assert.False(File.Exists(McpDiscoveryFileOf().Path));
    }

    [Fact]
    public async Task WithNoDesignerRunning_TheLauncherStillAnswers()
    {
        McpDiscoveryFileOf().Dispose();
        Dictionary<int, JsonNode> replies = await RunProxyAsync(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"wpf_get_context","arguments":{}}}""",
            """{"jsonrpc":"2.0","id":4,"method":"resources/templates/list"}""");
        Assert.Equal("2025-06-18", replies[1]["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.True(replies[1]["result"]!["capabilities"]!["tools"]!["listChanged"]!.GetValue<bool>());

        // The agent keeps these instructions for its whole session: they hold the XAML files' rule too.
        Assert.Contains("never with your file editing tools on its .xaml file", replies[1]["result"]!["instructions"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(replies[2]["result"]!["tools"]!.AsArray());
        Assert.True(replies[3]["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal(StdioProxy.NotRunning, replies[3]["result"]!["content"]![0]!["text"]!.GetValue<string>());
        Assert.Equal(-32601, replies[4]["error"]!["code"]!.GetValue<int>());

        // A cached list from an earlier session is listed.
        Directory.CreateDirectory(Discovery.Folder(root));
        await File.WriteAllTextAsync(Path.Combine(Discovery.Folder(root), "tools.json"), """{"tools":[{"name":"wpf_get_context","inputSchema":{"type":"object"}}]}""");
        replies = await RunProxyAsync("""{"jsonrpc":"2.0","id":5,"method":"tools/list"}""");
        Assert.Equal("wpf_get_context", replies[5]["result"]!["tools"]![0]!["name"]!.GetValue<string>());
    }

    [Fact]
    public void TheLauncherPicksTheServerOfTheAgentsFolder_ElseTheOneTheUserWorkedInLast()
    {
        DateTimeOffset t = DateTimeOffset.UtcNow;
        ServerEntry Entry(int pid, string folder, int minutesAgo) =>
            new(pid, new Uri($"http://127.0.0.1:{5000 + pid}/mcp"), "token", "1", "vs", null, Path.Combine(root, folder), t.AddHours(-1), t.AddMinutes(-minutesAgo));
        ServerEntry[] servers = [Entry(1, "shop", 30), Entry(2, "crm", 5), Entry(3, "shop", 10)];

        Assert.Equal(2, Discovery.Pick(servers, null)!.ProcessId);
        Assert.Equal(2, Discovery.Pick(servers, Path.Combine(root, "elsewhere"))!.ProcessId);
        Assert.Equal(3, Discovery.Pick(servers, Path.Combine(root, "shop", "src"))!.ProcessId);
        Assert.Equal(3, Discovery.Pick(servers, Path.Combine(root, "shop"))!.ProcessId);
        Assert.Equal(2, Discovery.Pick(servers, Path.Combine(root, "shopping"))!.ProcessId);
        Assert.Null(Discovery.Pick([], null));
    }

    [Fact]
    public void TheFilesOfServersThatAreGone_AreSkippedAndRemoved()
    {
        McpDiscoveryFileOf().Dispose();
        int gone = FindUnusedProcessId();
        Discovery.Write(root, new ServerEntry(gone, new Uri("http://127.0.0.1:1/mcp"), "token", null, null, null, null, DateTimeOffset.UtcNow, null));
        Assert.Empty(Discovery.Read(root));
        Assert.False(File.Exists(Path.Combine(Discovery.Folder(root), $"{gone}.json")));
    }

    [Fact]
    public void TheConfigEntries_AreAddedBesideTheOthers_Once_AndRemoved()
    {
        LauncherCommand command = new("/usr/bin/dotnet", ["/home/u/.nt-designer/wpf/launcher/wpf-nt-designer-mcp.dll"]);

        // JSON: the other servers and settings stay; a second write changes nothing; remove takes only ours.
        string claude = """{ "numStartups": 3, "mcpServers": { "other": { "command": "x" } } }""";
        string written = AgentConfigs.Json(claude, Format.ClaudeCode, command, remove: false)!;
        JsonNode config = JsonNode.Parse(written)!;
        Assert.Equal(3, config["numStartups"]!.GetValue<int>());
        Assert.Equal("x", config["mcpServers"]!["other"]!["command"]!.GetValue<string>());
        JsonNode ours = config["mcpServers"]!["wpf-nt-designer"]!;
        Assert.Equal(("stdio", "/usr/bin/dotnet"), (ours["type"]!.GetValue<string>(), ours["command"]!.GetValue<string>()));
        Assert.Same(written, AgentConfigs.Json(written, Format.ClaudeCode, command, remove: false));
        JsonNode removed = JsonNode.Parse(AgentConfigs.Json(written, Format.ClaudeCode, command, remove: true)!)!;
        Assert.Null(removed["mcpServers"]!["wpf-nt-designer"]);
        Assert.NotNull(removed["mcpServers"]!["other"]);

        // The docs' MCP server beside ours, over HTTP; remove takes it too.
        JsonNode docs = config["mcpServers"]!["wpf-nt-docs"]!;
        Assert.Equal(("http", "https://wpf-nt.org/mcp"), (docs["type"]!.GetValue<string>(), docs["url"]!.GetValue<string>()));
        Assert.Null(removed["mcpServers"]!["wpf-nt-docs"]);

        // Each agent's own shape.
        Assert.Equal("local", JsonNode.Parse(AgentConfigs.Json(null, Format.Copilot, command, false)!)!["mcpServers"]!["wpf-nt-designer"]!["type"]!.GetValue<string>());
        Assert.NotNull(JsonNode.Parse(AgentConfigs.Json("// comment\n{}", Format.VisualStudio, command, false)!)!["servers"]!["wpf-nt-designer"]);
        Assert.Equal("http", JsonNode.Parse(AgentConfigs.Json(null, Format.VisualStudio, command, false)!)!["servers"]!["wpf-nt-docs"]!["type"]!.GetValue<string>());
        Assert.Equal("*", JsonNode.Parse(AgentConfigs.Json(null, Format.Copilot, command, false)!)!["mcpServers"]!["wpf-nt-docs"]!["tools"]![0]!.GetValue<string>());
        Assert.Equal("https://wpf-nt.org/mcp", JsonNode.Parse(AgentConfigs.Json(null, Format.Cursor, command, false)!)!["mcpServers"]!["wpf-nt-docs"]!["url"]!.GetValue<string>());
        Assert.Equal("https://wpf-nt.org/mcp", JsonNode.Parse(AgentConfigs.Json(null, Format.McpServers, command, false)!)!["mcpServers"]!["wpf-nt-docs"]!["url"]!.GetValue<string>());
        Assert.Equal("https://wpf-nt.org/mcp", JsonNode.Parse(AgentConfigs.Json(null, Format.Gemini, command, false)!)!["mcpServers"]!["wpf-nt-docs"]!["httpUrl"]!.GetValue<string>());

        // TOML (Codex): our table is replaced, the others stay.
        string toml = "model = \"o4\"\n\n[mcp_servers.wpf-nt-designer]\ncommand = \"old\"\n\n[mcp_servers.wpf-nt-designer.env]\nA = \"1\"\n\n[mcp_servers.other]\ncommand = \"x\"\n";
        string codex = AgentConfigs.Toml(toml, command, remove: false)!;
        Assert.Equal(
            "model = \"o4\"\n\n[mcp_servers.other]\ncommand = \"x\"\n\n[mcp_servers.wpf-nt-designer]\ncommand = \"/usr/bin/dotnet\"\nargs = [\"/home/u/.nt-designer/wpf/launcher/wpf-nt-designer-mcp.dll\"]\n",
            codex);
        Assert.Equal(codex, AgentConfigs.Toml(codex, command, remove: false));
        Assert.Equal("model = \"o4\"\n\n[mcp_servers.other]\ncommand = \"x\"\n", AgentConfigs.Toml(codex, command, remove: true));
    }

    [Fact]
    public void InstallWritesOnlyTheAgentsThatAreInstalled()
    {
        string home = Directory.CreateTempSubdirectory("nt-home-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(home, ".cursor"));
            Directory.CreateDirectory(Path.Combine(home, ".junie"));
            File.WriteAllText(Path.Combine(home, ".claude.json"), "{}");
            List<string> report = AgentConfigs.Apply(AgentConfigs.Known(home, null), new LauncherCommand("dotnet", ["l.dll"]), remove: false);
            Assert.Equal(3, report.Count);
            Assert.True(File.Exists(Path.Combine(home, ".cursor", "mcp.json")));
            Assert.Contains("mcpServers", File.ReadAllText(Path.Combine(home, ".junie", "mcp", "mcp.json")), StringComparison.Ordinal);
            Assert.Contains("wpf-nt-designer", File.ReadAllText(Path.Combine(home, ".claude.json")), StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(home, ".codex")));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public void TheXamlFilesRuleIsWrittenForClaudeCodeAndCopilot_ScopedToXamlFiles_NeverOverAnotherFile_AndRemoved()
    {
        string home = Directory.CreateTempSubdirectory("nt-home-").FullName;
        try
        {
            // Claude Code (by ~/.claude.json) and Copilot (by ~/.copilot).
            File.WriteAllText(Path.Combine(home, ".claude.json"), "{}");
            Directory.CreateDirectory(Path.Combine(home, ".copilot"));
            IReadOnlyList<RuleFile> files = AgentRules.Known(home, null);
            string claude = Path.Combine(home, ".claude", "rules", "wpf-nt-designer.md");
            string copilot = Path.Combine(home, ".copilot", "instructions", "wpf-nt-designer.instructions.md");

            Assert.Equal(2, AgentRules.Apply(files, remove: false).Count(l => l.Contains("written to", StringComparison.Ordinal)));
            Assert.StartsWith("---\npaths:\n  - \"**/*.xaml\"\n", File.ReadAllText(claude), StringComparison.Ordinal);
            Assert.Contains("applyTo: \"**/*.xaml\"\n", File.ReadAllText(copilot), StringComparison.Ordinal);
            Assert.Contains("wpf_apply", File.ReadAllText(copilot), StringComparison.Ordinal);
            Assert.All(AgentRules.Apply(files, remove: false), l => Assert.Contains("unchanged", l, StringComparison.Ordinal));

            // A file of the same name the designer did not write is neither replaced nor removed.
            File.WriteAllText(copilot, "---\napplyTo: \"**\"\n---\nmine\n");
            Assert.Contains(AgentRules.Apply(files, remove: false), l => l.Contains("skipped", StringComparison.Ordinal));
            AgentRules.Apply(files, remove: true);
            Assert.False(File.Exists(claude));
            Assert.Equal("---\napplyTo: \"**\"\n---\nmine\n", File.ReadAllText(copilot));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public void TheSkillIsWrittenForTheAgentsThatAreInstalled_Once_NeverOverAnotherSkill_AndRemoved()
    {
        string home = Directory.CreateTempSubdirectory("nt-home-").FullName;
        try
        {
            string content = AgentSkills.Content();
            Assert.StartsWith("---\nname: wpf-nt\n", content.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.Contains(AgentSkills.Marker, content, StringComparison.Ordinal);

            // Claude Code (by ~/.claude.json) and Cursor (the shared ~/.agents/skills); no Copilot.
            File.WriteAllText(Path.Combine(home, ".claude.json"), "{}");
            Directory.CreateDirectory(Path.Combine(home, ".cursor"));
            IReadOnlyList<SkillFolder> folders = AgentSkills.Known(home, null);
            string claude = Path.Combine(home, ".claude", "skills", "wpf-nt", "SKILL.md");
            string shared = Path.Combine(home, ".agents", "skills", "wpf-nt", "SKILL.md");

            Assert.Equal(2, AgentSkills.Apply(folders, content, remove: false).Count(l => l.Contains("written to", StringComparison.Ordinal)));
            Assert.Equal(content, File.ReadAllText(claude));
            Assert.Equal(content, File.ReadAllText(shared));
            Assert.False(Directory.Exists(Path.Combine(home, ".copilot")));

            // A second install changes nothing; a newer skill replaces the designer's own.
            Assert.All(AgentSkills.Apply(folders, content, remove: false), l => Assert.Contains("unchanged", l, StringComparison.Ordinal));
            AgentSkills.Apply(folders, content + "\nMore.\n", remove: false);
            Assert.EndsWith("More.\n", File.ReadAllText(claude), StringComparison.Ordinal);

            // A skill of the same name the designer did not write is neither replaced nor removed.
            File.WriteAllText(shared, "---\nname: wpf-nt\ndescription: mine\n---\n");
            Assert.Contains(AgentSkills.Apply(folders, content, remove: false), l => l.Contains("skipped", StringComparison.Ordinal));
            Assert.Contains("description: mine", File.ReadAllText(shared), StringComparison.Ordinal);

            // Remove takes out the designer's own and its folder.
            AgentSkills.Apply(folders, content, remove: true);
            Assert.False(Directory.Exists(Path.GetDirectoryName(claude)));
            Assert.True(File.Exists(shared));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private Server.Mcp.McpDiscoveryFile McpDiscoveryFileOf() => mcp.Server.Server.Discovery!;

    private async Task<Dictionary<int, JsonNode>> RunProxyAsync(params string[] lines)
    {
        using StringReader input = new(string.Join("\n", lines) + "\n");
        await using StringWriter output = new();
        await new StdioProxy(input, output, root, workingFolder: null).RunAsync(CancellationToken.None);
        Dictionary<int, JsonNode> replies = [];
        foreach (string line in output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            JsonNode reply = JsonNode.Parse(line)!;
            if (reply["id"] is JsonNode id)
            {
                replies[id.GetValue<int>()] = reply;
            }
        }

        return replies;
    }

    private static int FindUnusedProcessId()
    {
        HashSet<int> used = [.. System.Diagnostics.Process.GetProcesses().Select(p => p.Id)];
        int id = 999_983;
        while (used.Contains(id))
        {
            id--;
        }

        return id;
    }
}
