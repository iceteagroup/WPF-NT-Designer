// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;

namespace WpfNT.Designer.McpLauncher;

/// <summary>
///  The WPF NT agent skill (skills/wpf-nt/SKILL.md of this repository, embedded in the launcher): how to build WPF NT
///  apps (templates, the designer's files, themes, modern controls, markup, build and run per target, common errors,
///  and which MCP server to use). The launcher's install writes it into the user-scope skills folder of the agents
///  found, beside the MCP entries (<see cref="AgentConfigs"/>), and its uninstall removes it. A SKILL.md the designer
///  did not write (no <see cref="Marker"/>) is never replaced or removed.
/// </summary>
internal static class AgentSkills
{
    /// <summary>The skill's name: its folder under each skills folder and the name in its front matter.</summary>
    public const string Name = "wpf-nt";

    /// <summary>The text that marks a SKILL.md as the designer's own (in the comment under its front matter).</summary>
    public const string Marker = "Installed by the WPF NT designer";

    /// <summary>
    ///  The user-scope skills folders the launcher knows: Claude Code's; Copilot's (VS Code, Visual Studio, Copilot CLI);
    ///  and the shared one the other agents read (Cursor, Codex, Gemini CLI, Junie; Copilot CLI and Visual Studio too).
    /// </summary>
    public static IReadOnlyList<SkillFolder> Known(string home, string? localAppData)
    {
        bool Has(string folder) => Directory.Exists(Path.Combine(home, folder));
        bool visualStudio = OperatingSystem.IsWindows() && localAppData is not null && Directory.Exists(Path.Combine(localAppData, "Microsoft", "VisualStudio"));
        return
        [
            new("Claude Code", Path.Combine(home, ".claude", "skills"), Has(".claude") || File.Exists(Path.Combine(home, ".claude.json"))),
            new("GitHub Copilot", Path.Combine(home, ".copilot", "skills"), Has(".copilot") || Has(".vscode") || visualStudio),
            new("Cursor, Codex, Gemini CLI, Junie", Path.Combine(home, ".agents", "skills"), Has(".agents") || Has(".cursor") || Has(".codex") || Has(".gemini") || Has(".junie")),
        ];
    }

    /// <summary>The skill's SKILL.md, as embedded in the launcher.</summary>
    public static string Content()
    {
        using Stream stream = typeof(AgentSkills).Assembly.GetManifestResourceStream("SKILL.md")
            ?? throw new InvalidOperationException("The launcher has no embedded SKILL.md.");
        using StreamReader reader = new(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Writes (or, with <paramref name="remove"/>, deletes) the skill in each folder whose agent is installed.</summary>
    public static List<string> Apply(IEnumerable<SkillFolder> folders, string content, bool remove)
    {
        List<string> report = [];
        foreach (SkillFolder folder in folders)
        {
            if (!folder.Installed)
            {
                continue;
            }

            string directory = Path.Combine(folder.Path, Name);
            string file = Path.Combine(directory, "SKILL.md");
            try
            {
                string? before = File.Exists(file) ? File.ReadAllText(file) : null;
                if (before is not null && !before.Contains(Marker, StringComparison.Ordinal))
                {
                    report.Add($"Skill for {folder.Agents}: {file} skipped (a skill of that name the designer did not write).");
                    continue;
                }

                if (remove)
                {
                    if (before is null)
                    {
                        report.Add($"Skill for {folder.Agents}: {file} unchanged.");
                        continue;
                    }

                    File.Delete(file);
                    if (!Directory.EnumerateFileSystemEntries(directory).Any())
                    {
                        Directory.Delete(directory);
                    }

                    report.Add($"Skill for {folder.Agents}: removed from {file}.");
                    continue;
                }

                if (before == content)
                {
                    report.Add($"Skill for {folder.Agents}: {file} unchanged.");
                    continue;
                }

                Directory.CreateDirectory(directory);
                string temp = file + ".nt-designer.tmp";
                File.WriteAllText(temp, content, new UTF8Encoding(false));
                File.Move(temp, file, overwrite: true);
                report.Add($"Skill for {folder.Agents}: written to {file}.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                report.Add($"Skill for {folder.Agents}: {file} skipped ({e.Message}).");
            }
        }

        return report;
    }
}

/// <summary>A user-scope skills folder: the agents that read it, its path, whether one of them is installed.</summary>
internal sealed record SkillFolder(string Agents, string Path, bool Installed);
