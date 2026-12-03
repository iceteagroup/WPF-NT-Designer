// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using WpfNT.Designer.Hosts;

namespace WpfNT.Designer.VisualStudio;

/// <summary>
/// One designer server per project, started with <see cref="ServerLauncher"/> (<c>--host vs</c>, <c>--parent-pid</c>
/// of devenv, so closing Visual Studio stops it). The server is WPFNT_DESIGNER_SERVER, else the one bundled in the
/// extension (<c>server\</c>).
/// </summary>
internal sealed class ServerManager : IDisposable
{
    private readonly Dictionary<string, Task<RunningServer>> starting = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RunningServer> running = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> withMcp = new(StringComparer.OrdinalIgnoreCase);
    // The connections that receive each server's log (Phase 16r), by project; the server's stderr is shown until then.
    private readonly Dictionary<string, RpcConnection> logs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string> log;
    private readonly Func<bool> mcp;
    private readonly Func<SnapSettings> snapping;

    public ServerManager(Action<string> log, Func<bool> mcp, Func<SnapSettings> snapping)
    {
        this.log = log;
        this.mcp = mcp;
        this.snapping = snapping;
    }

    /// <summary>A running server started with the MCP endpoint (Phase 14), preferring the given project's.</summary>
    public RunningServer? WithMcp(string? project)
    {
        lock (running)
        {
            string key = project ?? string.Empty;
            if (withMcp.Contains(key) && running.TryGetValue(key, out RunningServer? own) && !own.Process.HasExited)
            {
                return own;
            }

            foreach (KeyValuePair<string, RunningServer> server in running)
            {
                if (withMcp.Contains(server.Key) && !server.Value.Process.HasExited)
                {
                    return server.Value;
                }
            }

            return null;
        }
    }

    public static string ServerPath()
    {
        string bundled = Path.Combine(Path.GetDirectoryName(typeof(ServerManager).Assembly.Location)!, "server", "WpfNT.Designer.Server.dll");
        string? configured = Environment.GetEnvironmentVariable("WPFNT_DESIGNER_SERVER");
        if (!string.IsNullOrEmpty(configured) && File.Exists(configured))
        {
            return configured!;
        }

        return File.Exists(bundled)
            ? bundled
            : throw new InvalidOperationException("The designer server was not found. Set WPFNT_DESIGNER_SERVER to WpfNT.Designer.Server.dll.");
    }

    public async Task<RunningServer> ForProjectAsync(string? project)
    {
        string key = project ?? string.Empty;
        Task<RunningServer>? start;
        lock (running)
        {
            if (running.TryGetValue(key, out RunningServer? server) && !server.Process.HasExited)
            {
                return server;
            }

            if (!starting.TryGetValue(key, out start))
            {
                bool on = mcp();
                start = ServerLauncher.StartAsync(ServerPath(), "dotnet", project, line => StartupLog(key, line), host: "vs", mcp: on, snapping: snapping());
                starting[key] = start;
                if (on)
                {
                    withMcp.Add(key);
                }
                else
                {
                    withMcp.Remove(key);
                }
            }
        }

        try
        {
            RunningServer started = await start.ConfigureAwait(false);
            lock (running)
            {
                running[key] = started;
            }

            await SubscribeLogAsync(key, started).ConfigureAwait(false);
            return started;
        }
        finally
        {
            lock (running)
            {
                if (starting.TryGetValue(key, out Task<RunningServer>? current) && current == start)
                {
                    starting.Remove(key);
                }
            }
        }
    }

    // The server's stderr, until the extension's own connection gets its log (log/subscribe).
    private void StartupLog(string key, string line)
    {
        lock (running)
        {
            if (logs.ContainsKey(key))
            {
                return;
            }
        }

        log(line);
    }

    // Phase 16r: the server's warnings and errors in the Output pane, from a connection of the extension's own.
    private async Task SubscribeLogAsync(string key, RunningServer server)
    {
        try
        {
            RpcConnection connection = await RpcConnection.ConnectAsync(server.Port, server.Token, dark: false).ConfigureAwait(false);
            connection.On(HostLog.EntryMethod, entry => log(HostLog.Line((string?)entry["level"], (string?)entry["category"], (string?)entry["message"])));
            await connection.NotifyAsync(HostLog.SubscribeMethod, new Newtonsoft.Json.Linq.JObject { ["level"] = "warning" }).ConfigureAwait(false);
            lock (running)
            {
                if (logs.TryGetValue(key, out RpcConnection? old))
                {
                    old.Dispose();
                }

                logs[key] = connection;
            }
        }
        catch (Exception e)
        {
            // The log is a convenience: whatever goes wrong here must not keep the designer from opening.
            log($"The designer server's log is not shown here: {e.Message}");
        }
    }

    public void Dispose()
    {
        lock (running)
        {
            foreach (RpcConnection connection in logs.Values)
            {
                connection.Dispose();
            }

            logs.Clear();
            foreach (RunningServer server in running.Values)
            {
                try
                {
                    if (!server.Process.HasExited)
                    {
                        server.Process.Kill();
                    }
                }
                catch (InvalidOperationException)
                {
                }
            }

            running.Clear();
        }
    }
}
