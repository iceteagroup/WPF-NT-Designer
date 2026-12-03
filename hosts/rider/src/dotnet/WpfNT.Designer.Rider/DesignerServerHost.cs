// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JetBrains.Application.Parts;
using JetBrains.Application.Threading;
using JetBrains.Lifetimes;
using JetBrains.ProjectModel;
using JetBrains.Rd.Tasks;
using JetBrains.ReSharper.Feature.Services.Protocol;
using JetBrains.Util;
using JetBrains.Util.Logging;
using JetBrains.Rider.Model;
using WpfNT.Designer.Hosts;

namespace WpfNT.Designer.Rider;

/// <summary>
/// The backend side of the designer: resolves the project of a XAML file with Rider's project model and starts
/// one designer server per project, answering the frontend's <c>startServer</c> call.
/// </summary>
[SolutionComponent(Instantiation.ContainerAsyncAnyThreadSafe)]
public sealed class DesignerServerHost
{
    private static readonly ILogger Log = Logger.GetLogger<DesignerServerHost>();
    private readonly Dictionary<string, Task<RunningServer>> servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> mcp = new(StringComparer.OrdinalIgnoreCase);
    private readonly ISolution solution;
    private readonly IShellLocks locks;

    public DesignerServerHost(Lifetime lifetime, ISolution solution, IShellLocks locks)
    {
        this.solution = solution;
        this.locks = locks;
        WpfNtDesignerModel model = solution.GetProtocolSolution().GetWpfNtDesignerModel();
        model.StartServer.SetAsync(async (_, request) =>
        {
            (RunningServer server, bool withMcp) = await ServerFor(request).ConfigureAwait(false);
            return new ServerInfo(server.Port, server.Token, server.Project, withMcp);
        });
        lifetime.OnTermination(StopAll);
    }

    // A running server keeps the MCP switch it was started with (Phase 14): a change of the setting reaches the
    // servers started after it, so open designers are never cut off. It starts with the snapping options of the
    // settings page (Phase 16j); later changes reach it from the frontend as designer/options.
    private async Task<(RunningServer Server, bool Mcp)> ServerFor(StartServerRequest request)
    {
        string? project = ProjectOf(request.File);
        string key = project ?? string.Empty;
        Task<RunningServer> server;
        lock (servers)
        {
            if (!servers.TryGetValue(key, out server!) || server.IsCompleted && (server.IsFaulted || server.Result.Process.HasExited))
            {
                var snapping = new SnapSettings(request.SnapToGrid, request.SnapToSnapLines, request.ShowGrid, request.GridSize);
                server = ServerLauncher.StartAsync(request.ServerPath, request.DotnetPath, project, line => Log.Info(line), mcp: request.Mcp, snapping: snapping.Normalized());
                servers[key] = server;
                mcp[key] = request.Mcp;
            }
        }

        RunningServer running = await server.ConfigureAwait(false);
        lock (servers)
        {
            return (running, mcp[key]);
        }
    }

    // The project file of the project that contains the file, through the solution's project model.
    private string? ProjectOf(string file)
    {
        using (locks.UsingReadLock())
        {
            VirtualFileSystemPath path = VirtualFileSystemPath.Parse(file, InteractionContext.SolutionContext);
            return solution.FindProjectItemsByLocation(path)
                .Select(item => item.GetProject())
                .FirstOrDefault(p => p?.ProjectFileLocation is { IsEmpty: false })?
                .ProjectFileLocation.FullPath;
        }
    }

    private void StopAll()
    {
        lock (servers)
        {
            foreach (Task<RunningServer> server in servers.Values.Where(s => s.Status == TaskStatus.RanToCompletion))
            {
                try
                {
                    server.Result.Process.Kill();
                }
                catch (InvalidOperationException)
                {
                    // already exited
                }
            }

            servers.Clear();
        }
    }
}
