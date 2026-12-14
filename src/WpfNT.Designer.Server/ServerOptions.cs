// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using Microsoft.Extensions.Logging;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Server;

/// <summary>Command-line options of the designer server.</summary>
internal sealed record ServerOptions
{
    public const string Usage = """
        Usage: WpfNT.Designer.Server [options]

          --host vs|vscode|rider|standalone  Host adapter (default: standalone).
          --port <n>                         Port on 127.0.0.1; 0 picks a free port (default: 0).
                                             The first stdout line is JSON: {"port":n[,"url":"..."]}.
          --project <path.csproj>            Project to open.
          --file <path>                      File to open, a built-in sample (sample:basic, sample:large) or a
                                             control of the project (type:Namespace.Class).
          --parent-pid <pid>                 Exit when this process exits.
          --log <path>                       Also write the log to this file.
          --log-level <level>                trace|debug|information|warning|error|critical|none (default: information).
          --client-dir <dir>                 Web client files served in standalone mode (default: wwwroot next to the server).
          --no-browser                       Standalone: do not open a browser.
          --settings-dir <dir>               Where the designer keeps its settings, such as the toolbox's Choose
                                             Items (default: WpfNT.Designer in the local application data).
          --mcp                              Serve the MCP endpoint (Streamable HTTP at /mcp, same token as a
                                             Bearer header) so AI agents can read and edit open documents, with a
                                             discovery file in ~/.nt-designer/wpf for the launcher
                                             (wpf-nt-designer-mcp). Under an IDE host it also adds the launcher
                                             to the user config of every agent found.
          --no-mcp-register                  With --mcp: do not write the launcher into the agents' configs.
          --no-mcp-headless                  With --mcp: open_document only asks the IDE to open a file, never
                                             opens it in the server alone (no IDE designer shows it).
          --snap-to-grid                     Drags snap to the grid (Visual Studio's Snap to gridlines; off by default).
          --no-snaplines                     Drags do not snap to snap lines (Snap to snaplines; on by default).
          --show-grid                        Draw the snapping grid on the artboard (Show snapping grid; off by default).
          --grid-size <n>                    Grid size in design units, from 2 to 100 (default: 8).
                                             The page's toolbar and designer/options change these while it runs.
          --frame-compression lz4|none       Frame payload compression (default: lz4, used when it saves space).
          --render-out <path>                Render --file once to a raw BGRA file and exit (tests, diagnostics):
                                             "BGRA", u32 width, u32 height (little-endian), premultiplied pixels.
          --render-scale <s>                 Scale for --render-out (zoom, default 1).
          --render-size <WxH>                Size for --render-out in design units (default: the root's size).
          --help                             Show this help.

        The session token comes from the WPFNT_DESIGNER_TOKEN environment variable (set by the host); in standalone
        mode a random token is generated when it is not set.
        """;

    public HostKind Host { get; init; } = HostKind.Standalone;

    public int Port { get; init; }

    public string? Project { get; init; }

    public string? File { get; init; }

    public int? ParentPid { get; init; }

    public string? LogPath { get; init; }

    public LogLevel LogLevel { get; init; } = LogLevel.Information;

    public string? ClientDir { get; init; }

    /// <summary>Gets the folder of the designer's settings (Phase 16o), or null for the default.</summary>
    public string? SettingsDir { get; init; }

    public bool NoBrowser { get; init; }

    /// <summary>Gets a value indicating whether the MCP endpoint is served (Phase 14; off by default).</summary>
    public bool Mcp { get; init; }

    /// <summary>
    /// Gets where the MCP endpoint's discovery file is written (the root, <c>~/.nt-designer</c>; null writes none): the
    /// launcher finds the server through it. Program sets it with <see cref="Mcp"/>; the tests use their own.
    /// </summary>
    public string? McpDiscoveryRoot { get; init; }

    /// <summary>
    /// Gets a value indicating whether, under an IDE host and with <see cref="Mcp"/>, the MCP launcher is added to the
    /// user config of every agent found (<c>--no-mcp-register</c> turns it off).
    /// </summary>
    public bool McpRegister { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether the MCP open_document may open a file in the server alone (headless) when no
    /// IDE designer can show it (<c>--no-mcp-headless</c> turns it off).
    /// </summary>
    public bool McpHeadless { get; init; } = true;

    public bool Help { get; init; }

    /// <summary>Gets the snapping and grid options the server starts with (Phase 16b; the host's settings).</summary>
    public DesignerOptions Designer { get; init; } = Editing.DesignerSettings.Defaults;

    public bool FrameCompression { get; init; } = true;

    /// <summary>Gets how long the server waits for an IDE host to answer one of its requests (Phase 16g).</summary>
    public TimeSpan HostRequestTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Gets work run before each request is handled (tests only: a fault in request handling).</summary>
    internal Func<string, Task>? DispatchHook { get; init; }

    /// <summary>Gets work run before the project reloads after another file's change (tests only: a reload that fails).</summary>
    internal Func<Task>? ProjectReloadHook { get; init; }

    public string? RenderOut { get; init; }

    public double RenderScale { get; init; } = 1;

    public (double Width, double Height)? RenderSize { get; init; }

    /// <summary>Parses the command line. Returns the options or an error message for people.</summary>
    public static (ServerOptions? Options, string? Error) Parse(IReadOnlyList<string> args)
    {
        var options = new ServerOptions();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Count; i++)
        {
            string name = args[i];
            if (!seen.Add(name))
            {
                return (null, $"{name} is given more than once.");
            }

            if (name is "--help" or "-h")
            {
                options = options with { Help = true };
                continue;
            }

            if (name == "--mcp")
            {
                options = options with { Mcp = true };
                continue;
            }

            if (name == "--no-mcp-register")
            {
                options = options with { McpRegister = false };
                continue;
            }

            if (name == "--no-mcp-headless")
            {
                options = options with { McpHeadless = false };
                continue;
            }

            if (name is "--snap-to-grid" or "--no-snaplines" or "--show-grid")
            {
                options = options with
                {
                    Designer = options.Designer with
                    {
                        SnapToGrid = options.Designer.SnapToGrid || name == "--snap-to-grid",
                        SnapToSnapLines = options.Designer.SnapToSnapLines && name != "--no-snaplines",
                        ShowGrid = options.Designer.ShowGrid || name == "--show-grid",
                    },
                };
                continue;
            }

            if (name == "--no-browser")
            {
                options = options with { NoBrowser = true };
                continue;
            }

            if (!name.StartsWith("--", StringComparison.Ordinal))
            {
                return (null, $"Unexpected argument '{name}'.");
            }

            if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                return (null, $"{name} needs a value.");
            }

            string value = args[++i];
            switch (name)
            {
                case "--host":
                    HostKind? host = value switch
                    {
                        "vs" => HostKind.VisualStudio,
                        "vscode" => HostKind.VSCode,
                        "rider" => HostKind.Rider,
                        "standalone" => HostKind.Standalone,
                        _ => null,
                    };
                    if (host is null)
                    {
                        return (null, $"--host must be vs, vscode, rider or standalone; got '{value}'.");
                    }

                    options = options with { Host = host.Value };
                    break;
                case "--port":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port > 65535)
                    {
                        return (null, $"--port must be a number from 0 to 65535; got '{value}'.");
                    }

                    options = options with { Port = port };
                    break;
                case "--project":
                    if (!System.IO.File.Exists(value))
                    {
                        return (null, $"--project: '{value}' does not exist.");
                    }

                    options = options with { Project = Path.GetFullPath(value) };
                    break;
                case "--file":
                    if (value.StartsWith(Core.Samples.SampleSurfaces.Prefix, StringComparison.Ordinal)
                        || value.StartsWith(SurfaceHost.SurfaceHostMain.TypePrefix, StringComparison.Ordinal))
                    {
                        options = options with { File = value };
                        break;
                    }

                    if (!System.IO.File.Exists(value))
                    {
                        return (null, $"--file: '{value}' does not exist.");
                    }

                    options = options with { File = Path.GetFullPath(value) };
                    break;
                case "--frame-compression":
                    if (value is not ("lz4" or "none"))
                    {
                        return (null, $"--frame-compression must be lz4 or none; got '{value}'.");
                    }

                    options = options with { FrameCompression = value == "lz4" };
                    break;
                case "--render-out":
                    options = options with { RenderOut = Path.GetFullPath(value) };
                    break;
                case "--render-scale":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double scale)
                        || scale < Core.Rendering.RenderViewport.MinZoom || scale > Core.Rendering.RenderViewport.MaxZoom)
                    {
                        return (null, $"--render-scale must be a number from {Core.Rendering.RenderViewport.MinZoom} to {Core.Rendering.RenderViewport.MaxZoom}; got '{value}'.");
                    }

                    options = options with { RenderScale = scale };
                    break;
                case "--render-size":
                    string[] parts = value.Split('x');
                    if (parts.Length != 2
                        || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double w)
                        || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double h)
                        || w <= 0 || h <= 0)
                    {
                        return (null, $"--render-size must be WIDTHxHEIGHT; got '{value}'.");
                    }

                    options = options with { RenderSize = (w, h) };
                    break;
                case "--grid-size":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double grid)
                        || !double.IsFinite(grid) || grid < Editing.DesignerSettings.MinGridSize || grid > Editing.DesignerSettings.MaxGridSize)
                    {
                        return (null, $"--grid-size must be a number from {Editing.DesignerSettings.MinGridSize} to {Editing.DesignerSettings.MaxGridSize}; got '{value}'.");
                    }

                    options = options with { Designer = options.Designer with { GridSize = grid } };
                    break;
                case "--parent-pid":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0)
                    {
                        return (null, $"--parent-pid must be a positive number; got '{value}'.");
                    }

                    options = options with { ParentPid = pid };
                    break;
                case "--log":
                    options = options with { LogPath = Path.GetFullPath(value) };
                    break;
                case "--log-level":
                    LogLevel? level = value.ToLowerInvariant() switch
                    {
                        "trace" => LogLevel.Trace,
                        "debug" => LogLevel.Debug,
                        "information" or "info" => LogLevel.Information,
                        "warning" => LogLevel.Warning,
                        "error" => LogLevel.Error,
                        "critical" => LogLevel.Critical,
                        "none" => LogLevel.None,
                        _ => null,
                    };
                    if (level is null)
                    {
                        return (null, $"--log-level must be trace, debug, information, warning, error, critical or none; got '{value}'.");
                    }

                    options = options with { LogLevel = level.Value };
                    break;
                case "--client-dir":
                    options = options with { ClientDir = Path.GetFullPath(value) };
                    break;
                case "--settings-dir":
                    options = options with { SettingsDir = Path.GetFullPath(value) };
                    break;
                default:
                    return (null, $"Unknown option '{name}'.");
            }
        }

        if (options.RenderOut is not null && options.File is null)
        {
            return (null, "--render-out needs --file.");
        }

        return (options, null);
    }
}
