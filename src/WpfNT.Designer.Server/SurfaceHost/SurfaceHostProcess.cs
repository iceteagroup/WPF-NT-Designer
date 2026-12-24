// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using Microsoft.Extensions.Logging;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Core.Rendering;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>The server's handle on one surface host process: starts it and sends it one request at a time.</summary>
internal sealed partial class SurfaceHostProcess : IAsyncDisposable
{
    private readonly Process process;
    private readonly HostChannel channel;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ILogger logger;
    private readonly string? manifestPath;
    private long nextId = 1;

    private SurfaceHostProcess(Process process, string? manifestPath, ILogger logger)
    {
        this.process = process;
        this.manifestPath = manifestPath;
        this.logger = logger;
        channel = new HostChannel(process.StandardOutput.BaseStream, process.StandardInput.BaseStream);
    }

    /// <summary>Gets the process id.</summary>
    public int ProcessId => process.Id;

    /// <summary>
    /// Gets or sets how long the server waits for an answer before it takes the host for stuck (a control in an endless
    /// loop, a deadlock) and kills it; the next request then starts a new host (WPF-4).
    /// </summary>
    internal TimeSpan RequestTimeout { get; private init; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets a value indicating whether the process has exited.</summary>
    public bool HasExited => process.HasExited;

    /// <summary>Starts a host, with or without project code, and waits until it answers.</summary>
    public static async Task<SurfaceHostProcess> StartAsync(HostProjectManifest? manifest, ILogger logger, CancellationToken cancellationToken = default, TimeSpan? requestTimeout = null, bool codeDisabled = false)
    {
        string? manifestPath = null;
        if (manifest is not null)
        {
            manifestPath = Path.Combine(Path.GetTempPath(), $"wpfnt-designer-host-{Guid.NewGuid():N}.json");
            await File.WriteAllTextAsync(manifestPath, HostChannel.Serialize(manifest), cancellationToken);
        }

        // The host is this same server assembly started with --surface-host, so it has the same dependencies.
        string serverDll = typeof(SurfaceHostProcess).Assembly.Location;
        var info = new ProcessStartInfo(DotnetHost())
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add("exec");
        info.ArgumentList.Add(serverDll);
        info.ArgumentList.Add("--surface-host");
        if (manifestPath is not null)
        {
            info.ArgumentList.Add(manifestPath);
        }

        info.Environment.Remove("WPFNT_DESIGNER_TOKEN"); // the host needs no token
        if (codeDisabled)
        {
            info.Environment[SurfaceHostMain.CodeDisabledVariable] = "1";
        }
        else
        {
            info.Environment.Remove(SurfaceHostMain.CodeDisabledVariable);
        }
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                RelayHostOutput(logger, e.Data);
            }
        };
        process.Start();
        process.BeginErrorReadLine();
        var host = new SurfaceHostProcess(process, manifestPath, logger) { RequestTimeout = requestTimeout ?? TimeSpan.FromSeconds(30) };
        await host.SendAsync(new HostRequest { Id = 0, Operation = HostOperation.Ping }, cancellationToken);
        LogStarted(logger, process.Id, manifest is not null);
        return host;
    }

    /// <summary>Opens a document in the host.</summary>
    public async Task<(int DocumentId, double Width, double Height, HostDiagnostic[] Diagnostics)> OpenAsync(string path, CancellationToken cancellationToken = default, WpfNT.Designer.Protocol.Messages.EditorTheme? theme = null)
    {
        (HostResponse response, _) = await SendAsync(new HostRequest { Id = 0, Operation = HostOperation.Open, Path = path, Theme = theme }, cancellationToken);
        return (response.DocumentId!.Value, response.RootWidth!.Value, response.RootHeight!.Value, response.Diagnostics ?? []);
    }

    /// <summary>Renders a document and returns the encoded frame, or null when nothing changed.</summary>
    public async Task<byte[]?> RenderFrameAsync(int documentId, uint frameDocumentId, RenderViewport viewport, bool full, bool compression, CancellationToken cancellationToken = default)
    {
        (_, byte[] frame) = await SendAsync(
            new HostRequest { Id = 0, Operation = HostOperation.RenderFrame, DocumentId = documentId, FrameDocumentId = frameDocumentId, Viewport = viewport, Full = full, Compression = compression },
            cancellationToken);
        return frame.Length == 0 ? null : frame;
    }

    /// <summary>Gets the layout of a XAML document's elements.</summary>
    public async Task<(HostElementLayout[] Elements, HostViewState[]? ViewState, HostInheritedElement[] Inherited)> LayoutAsync(int documentId, CancellationToken cancellationToken = default)
    {
        (HostResponse response, _) = await SendAsync(new HostRequest { Id = 0, Operation = HostOperation.Layout, DocumentId = documentId }, cancellationToken);
        return (response.Elements ?? [], response.ViewState, response.Inherited ?? []);
    }

    /// <summary>Rebuilds a XAML document's live tree from new text.</summary>
    public async Task<(double Width, double Height, HostDiagnostic[] Diagnostics, bool InPlace)> ReloadAsync(int documentId, string text, CancellationToken cancellationToken = default, (int Start, int Length)? removed = null)
    {
        (HostResponse response, _) = await SendAsync(new HostRequest { Id = 0, Operation = HostOperation.Reload, DocumentId = documentId, Text = text, RemovedSpan = removed is var (start, length) ? [start, length] : null }, cancellationToken);
        return (response.RootWidth!.Value, response.RootHeight!.Value, response.Diagnostics ?? [], response.InPlace);
    }

    /// <summary>Lists an element's smart-tag actions.</summary>
    public async Task<HostResponse> ActionsAsync(int documentId, int index, CancellationToken cancellationToken = default)
    {
        (HostResponse response, _) = await SendAsync(new HostRequest { Id = 0, Operation = HostOperation.Actions, DocumentId = documentId, Index = index }, cancellationToken);
        return response;
    }

    /// <summary>Renders the glyph layer for a primary selection (-1 for none); returns the encoded frame.</summary>
    public async Task<(HostResponse Response, byte[] Frame)> AdornersAsync(int documentId, int index, RenderViewport viewport, uint frameDocumentId, bool compression, bool selectionChanged = true, CancellationToken cancellationToken = default, int[]? selection = null)
    {
        (HostResponse response, ReadOnlyMemory<byte> frame) = await SendAsync(new HostRequest { Id = 0, Operation = HostOperation.Adorners, DocumentId = documentId, Index = index, Selection = selection, Viewport = viewport, FrameDocumentId = frameDocumentId, Compression = compression, SelectionChanged = selectionChanged }, cancellationToken);
        return (response, frame.ToArray());
    }

    /// <summary>Sends a request and returns the response (for simple queries).</summary>
    public async Task<HostResponse> QueryAsync(HostRequest request, CancellationToken cancellationToken = default)
    {
        (HostResponse response, _) = await SendAsync(request, cancellationToken);
        return response;
    }

    /// <summary>Runs an edit command (Phase 6).</summary>
    public async Task<HostResponse> EditAsync(int documentId, HostEdit edit, CancellationToken cancellationToken = default)
    {
        (HostResponse response, _) = await SendAsync(new HostRequest { Id = 0, Operation = HostOperation.Edit, DocumentId = documentId, Edit = edit }, cancellationToken);
        return response;
    }

    /// <summary>Closes a document.</summary>
    public Task CloseAsync(int documentId, CancellationToken cancellationToken = default) =>
        SendAsync(new HostRequest { Id = 0, Operation = HostOperation.Close, DocumentId = documentId }, cancellationToken);

    /// <summary>Ends the host: closes its stdin (it exits by itself), then kills it if it does not.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            process.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or InvalidOperationException or IOException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }

        LogStopped(logger, process.Id);
        process.Dispose();
        if (manifestPath is not null)
        {
            File.Delete(manifestPath);
        }
    }

    private async Task<(HostResponse Response, byte[] Binary)> SendAsync(HostRequest request, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (process.HasExited)
            {
                throw new SurfaceHostException($"The surface host exited (code {process.ExitCode}).");
            }

            request = request with { Id = nextId++ };
            (HostResponse Response, byte[] Binary) reply;
            try
            {
                reply = await ExchangeAsync(request, cancellationToken).WaitAsync(RequestTimeout, cancellationToken)
                    ?? throw new SurfaceHostException("The surface host closed its output.");
            }
            catch (TimeoutException)
            {
                // WPF-4: a host that does not answer is stuck; it is killed so the designer does not hang with it.
                LogStuck(logger, process.Id, request.Operation.ToString(), RequestTimeout.TotalSeconds);
                Kill();
                throw new SurfaceHostStuckException($"The designer's surface host did not answer within {RequestTimeout.TotalSeconds:0} seconds (a control may be stuck in a loop) and was stopped. The designer starts it again with the next change.");
            }
            if (reply.Response.Id != request.Id)
            {
                throw new SurfaceHostException($"The surface host answered request {reply.Response.Id} instead of {request.Id}.");
            }

            return reply.Response.Ok ? reply : throw new SurfaceHostException(reply.Response.Error ?? "The surface host reported an error.");
        }
        catch (IOException e)
        {
            throw new SurfaceHostException($"The surface host connection failed: {e.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<(HostResponse Response, byte[] Binary)?> ExchangeAsync(HostRequest request, CancellationToken cancellationToken)
    {
        await channel.WriteAsync(request, cancellationToken);
        return await channel.ReadResponseAsync(cancellationToken);
    }

    private void Kill()
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(5000); // the next request sees it exited and starts a new host
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It ended by itself.
        }
    }

    private static string DotnetHost()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath && File.Exists(hostPath))
        {
            return hostPath;
        }

        string? current = Environment.ProcessPath;
        return current is not null && Path.GetFileNameWithoutExtension(current).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? current
            : "dotnet";
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Surface host {Pid} started (project code: {HasProject}).")]
    private static partial void LogStarted(ILogger logger, int pid, bool hasProject);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Surface host {Pid} did not answer {Operation} within {Seconds} seconds; it is stopped.")]
    private static partial void LogStuck(ILogger logger, int pid, string operation, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Surface host {Pid} stopped.")]
    private static partial void LogStopped(ILogger logger, int pid);

    /// <summary>
    /// Relays a line of the surface host's stderr (Phase 16r): the host's safe summaries (<see cref="HostStderr.SafePrefix"/>:
    /// names, operations, exception types) at warning; anything else, which can quote the XAML or user code (an
    /// exception's message or stack, a runtime crash dump), at debug only.
    /// </summary>
    internal static void RelayHostOutput(ILogger logger, string line)
    {
        if (line.StartsWith(HostStderr.SafePrefix, StringComparison.Ordinal))
        {
            LogHostOutput(logger, line[HostStderr.SafePrefix.Length..]);
        }
        else
        {
            LogHostDetail(logger, line);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Surface host: {Line}")]
    private static partial void LogHostOutput(ILogger logger, string line);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Surface host output: {Line}")]
    private static partial void LogHostDetail(ILogger logger, string line);
}

/// <summary>A surface host operation failed; the message is for people.</summary>
internal class SurfaceHostException(string message) : Exception(message);

/// <summary>The surface host did not answer in time and was killed (WPF-4); the message is for people.</summary>
internal sealed class SurfaceHostStuckException(string message) : SurfaceHostException(message);
