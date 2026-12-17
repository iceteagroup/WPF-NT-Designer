// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;
using System.Text.Json;

namespace WpfNT.Designer.McpLauncher;

/// <summary>
///  wpf-nt-designer-mcp. With no arguments: the stdio MCP server agents start. <c>install</c> writes its entry into
///  every agent's user config found, the agent skill into their skills folders and the XAML files' rule into their rules folders (<c>--remove</c> takes them out again); <c>config</c> prints the entry.
/// </summary>
public static class Program
{
    public const string Usage = """
        Usage: wpf-nt-designer-mcp [command]

          (none)              Serve MCP on stdin/stdout, forwarding to the WPF NT designer the user works in.
          install [--remove]  Add (or remove) this designer in the user config of every agent found: Claude Code,
                              GitHub Copilot, Visual Studio, Cursor, Gemini CLI, Codex; and the wpf-nt agent skill
                              in their user skills folders (~/.claude/skills, ~/.copilot/skills, ~/.agents/skills),
                              and the rule that .xaml files change through the designer's tools
                              (~/.claude/rules, ~/.copilot/instructions).
          config              Print the config entry, for an agent the launcher does not know.
          --help              Show this help.

        The running designers are found in ~/.nt-designer/wpf (NT_DESIGNER_HOME moves the root).
        """;

    public static async Task<int> Main(string[] args)
    {
        string root = Discovery.DefaultRoot;
        switch (args)
        {
            case []:
                Console.InputEncoding = Encoding.UTF8;
                using (StreamReader input = new(Console.OpenStandardInput(), new UTF8Encoding(false)))
                using (StreamWriter output = new(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = false })
                {
                    await new StdioProxy(input, output, root, Environment.CurrentDirectory).RunAsync(CancellationToken.None).ConfigureAwait(false);
                }

                return 0;

            case ["install", .. var rest] when rest is [] or ["--remove"]:
                bool remove = rest is ["--remove"];
                LauncherCommand command = AgentConfigs.InstallLauncher(root);
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string? localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } l ? l : null;
                foreach (string line in AgentConfigs.Apply(AgentConfigs.Known(home, localAppData), command, remove))
                {
                    Console.Out.WriteLine(line);
                }

                foreach (string line in AgentSkills.Apply(AgentSkills.Known(home, localAppData), AgentSkills.Content(), remove))
                {
                    Console.Out.WriteLine(line);
                }

                foreach (string line in AgentRules.Apply(AgentRules.Known(home, localAppData), remove))
                {
                    Console.Out.WriteLine(line);
                }

                return 0;

            case ["config"]:
                Console.Out.WriteLine(new System.Text.Json.Nodes.JsonObject
                {
                    ["mcpServers"] = new System.Text.Json.Nodes.JsonObject { [Discovery.ServerName] = AgentConfigs.Entry(AgentConfigs.InstallLauncher(root), Format.McpServers) },
                }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                return 0;

            case ["--help" or "-h" or "-?"]:
                Console.Out.WriteLine(Usage);
                return 0;

            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }
}
