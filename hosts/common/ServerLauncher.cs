// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace WpfNT.Designer.Hosts;

/// <summary>
/// The designer's snapping and grid options as the IDE stores them (Phase 16b): Visual Studio's Tools &gt; Options
/// page, VS Code's <c>wpfNT.designer.*</c> settings, Rider's settings page. A server starts with them and the IDE
/// changes them with <c>designer/options</c>.
/// </summary>
public sealed record SnapSettings(bool SnapToGrid = false, bool SnapToSnapLines = true, bool ShowGrid = false, double GridSize = 8)
{
    /// <summary>The server's command-line switches for these settings; none for the defaults.</summary>
    public List<string> Arguments()
    {
        var args = new List<string>();
        if (SnapToGrid)
        {
            args.Add("--snap-to-grid");
        }

        if (!SnapToSnapLines)
        {
            args.Add("--no-snaplines");
        }

        if (ShowGrid)
        {
            args.Add("--show-grid");
        }

        double size = ValidGridSize(GridSize);
        if (size != DefaultGridSize)
        {
            args.Add("--grid-size");
            args.Add(size.ToString("R", CultureInfo.InvariantCulture));
        }

        return args;
    }

    /// <summary>The <c>designer/options</c> parameters that set these settings on a running server (JSON).</summary>
    public string ToJson() =>
        "{" +
        $"\"snapToGrid\":{(SnapToGrid ? "true" : "false")}," +
        $"\"snapToSnapLines\":{(SnapToSnapLines ? "true" : "false")}," +
        $"\"showGrid\":{(ShowGrid ? "true" : "false")}," +
        $"\"gridSize\":{ValidGridSize(GridSize).ToString("R", CultureInfo.InvariantCulture)}" +
        "}";

    /// <summary>The default grid size, used for one the server would refuse.</summary>
    public const double DefaultGridSize = 8;

    /// <summary>A grid size the server takes: a finite number from 2 to 100, else <see cref="DefaultGridSize"/>.</summary>
    public static double ValidGridSize(double size) =>
        !double.IsNaN(size) && !double.IsInfinity(size) && size >= 2 && size <= 100 ? size : DefaultGridSize;

    /// <summary>These settings with a grid size the server takes.</summary>
    public SnapSettings Normalized() => this with { GridSize = ValidGridSize(GridSize) };
}

/// <summary>A running designer server.</summary>
public sealed record RunningServer(int Port, string Token, string? Project, Process Process);

/// <summary>
/// Starts the designer server (<c>--host rider|vs --port 0 --parent-pid</c>) with a random session token in
/// <c>WPFNT_DESIGNER_TOKEN</c> and reads the port from the first stdout line. Shared by the Rider backend and the
/// Visual Studio extension (compiled into each); no SDK types, so it is tested alone.
/// </summary>
public static class ServerLauncher
{
    private static readonly Regex PortPattern = new("\"port\"\\s*:\\s*(\\d+)", RegexOptions.CultureInvariant);

    /// <summary>The command line for a server: <c>dotnet server.dll …</c> for a .dll, else the executable itself.</summary>
    public static (string FileName, List<string> Arguments) CommandLine(string serverPath, string dotnetPath, string? project, int parentPid, string host = "rider", bool mcp = false, SnapSettings? snapping = null)
    {
        var args = new List<string> { "--host", host, "--port", "0", "--parent-pid", parentPid.ToString(CultureInfo.InvariantCulture) };
        if (mcp)
        {
            args.Add("--mcp");
        }

        if (snapping is not null)
        {
            args.AddRange(snapping.Arguments());
        }

        if (project is not null)
        {
            args.Add("--project");
            args.Add(project);
        }

        if (serverPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            args.Insert(0, serverPath);
            return (string.IsNullOrEmpty(dotnetPath) ? "dotnet" : dotnetPath, args);
        }

        return (serverPath, args);
    }

    /// <summary>The port in the server's startup line (<c>{"port":5123,…}</c>), or null.</summary>
    public static int? ParsePort(string? line)
    {
        Match match = line is null ? Match.Empty : PortPattern.Match(line);
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and < 65536 ? port : null;
    }

    /// <summary>
    /// The MCP client configuration for a server started with <c>--mcp</c> (Phase 14): the Streamable HTTP endpoint on
    /// the loopback port with the session token as a bearer header, in the <c>mcpServers</c> shape most clients read
    /// (Copilot in Visual Studio and JetBrains, Claude Code, Cursor). The token changes with every server start.
    /// </summary>
    public static string McpConfiguration(int port, string token, string name = "wpf-nt-designer") =>
        "{\n" +
        "  \"mcpServers\": {\n" +
        $"    \"{name}\": {{\n" +
        "      \"type\": \"http\",\n" +
        $"      \"url\": \"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/mcp\",\n" +
        $"      \"headers\": {{ \"Authorization\": \"Bearer {token}\" }}\n" +
        "    }\n" +
        "  }\n" +
        "}\n";

    /// <summary>A random URL-safe token of 32 bytes.</summary>
    public static string NewToken()
    {
        byte[] bytes = new byte[32];
        using (var random = RandomNumberGenerator.Create())
        {
            random.GetBytes(bytes);
        }

        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Starts a server and waits for its port. Log lines (stderr) go to <paramref name="log"/>.</summary>
    public static async Task<RunningServer> StartAsync(string serverPath, string dotnetPath, string? project, Action<string> log, string host = "rider", bool mcp = false, SnapSettings? snapping = null)
    {
        (string fileName, List<string> arguments) = CommandLine(serverPath, dotnetPath, project, Process.GetCurrentProcess().Id, host, mcp, snapping);
        string token = NewToken();
        var info = new ProcessStartInfo(fileName, string.Join(" ", arguments.ConvertAll(Quote)))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        info.EnvironmentVariables["WPFNT_DESIGNER_TOKEN"] = token;
        Process process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {fileName}.");
        string? lastError = null;
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lastError = e.Data;
                log(e.Data);
            }
        };
        process.BeginErrorReadLine();

        Task<string?> firstLine = process.StandardOutput.ReadLineAsync();
        if (await Task.WhenAny(firstLine, Task.Delay(TimeSpan.FromSeconds(60))).ConfigureAwait(false) != firstLine
            || ParsePort(await firstLine.ConfigureAwait(false)) is not { } port)
        {
            try
            {
                process.Kill();
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Already exited: on .NET Framework (Visual Studio) Kill then throws "Access is denied".
            }

            // The server's own reason (its last error line) is what the user needs to see.
            process.WaitForExit(2000);
            throw new InvalidOperationException(lastError is { Length: > 0 }
                ? $"The designer server did not start: {lastError.Replace("error: ", string.Empty)}"
                : "The designer server did not start. See the log (Help | Show Log).");
        }

        return new RunningServer(port, token, project, process);
    }

    // Windows command-line quoting for one argument (also fine for the Unix argument splitting of .NET).
    private static string Quote(string argument) =>
        argument.Length > 0 && argument.IndexOfAny([' ', '\t', '"']) < 0 ? argument : "\"" + argument.Replace("\"", "\\\"") + "\"";
}
