// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WpfNT.Designer.Hosts;

/// <summary>A server's snapping options as it sends them, with the version it adds one to on every change.</summary>
public sealed record ServerSnapOptions(SnapSettings Settings, long Version);

/// <summary>
/// Keeps an IDE's snapping settings and every running server's snapping options in step (Phase 16b); Visual
/// Studio's twin of the VS Code extension's <c>SnapMirror</c>. Its work runs one step at a time, in order:
/// <see cref="ReconcileAsync"/> sends the settings to each server whose options differ from them, once per server
/// however many designers it has; <see cref="NotifiedAsync"/> (<c>designer/optionsChanged</c>) drops options no newer
/// than the server already gave, writes to the settings only what changed on that server, and then reconciles, which
/// passes the change on to the other servers and never back to the one it came from. When the server's options were
/// never known (its first send failed), nothing tells what the button changed: they are only taken as known, nothing is
/// written, and the settings stay what the servers get. The servers are sent to in parallel; one that does not answer in
/// time is skipped until it answers, so it delays no later step. One server that cannot take the options does not stop
/// the others.
/// </summary>
public sealed class SnapMirror
{
    private readonly Func<SnapSettings> read;
    private readonly Func<SnapSettings, Task> write;
    private readonly Action<string> log;
    private readonly TimeSpan timeout;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object serversLock = new();
    private readonly Dictionary<object, ServerState> servers = [];
    private readonly HashSet<object> watched = [];

    /// <param name="read">Reads the IDE's settings.</param>
    /// <param name="write">Writes the IDE's settings (all four values).</param>
    /// <param name="log">Logs a failure.</param>
    /// <param name="timeout">How long a server has to answer a send (default 10 seconds).</param>
    public SnapMirror(Func<SnapSettings> read, Func<SnapSettings, Task> write, Action<string> log, TimeSpan? timeout = null)
    {
        this.read = read;
        this.write = write;
        this.log = log;
        this.timeout = timeout ?? TimeSpan.FromSeconds(10);
    }

    /// <summary>
    /// A designer connected to <paramref name="server"/>: <paramref name="send"/> sets the server's options
    /// (<c>designer/options</c>) and returns them, or null when it cannot. Dispose the result when the designer closes.
    /// </summary>
    public IDisposable Attach(object server, Func<SnapSettings, Task<ServerSnapOptions?>> send)
    {
        lock (serversLock)
        {
            if (!servers.TryGetValue(server, out ServerState? state))
            {
                state = new ServerState();
                servers[server] = state;
            }

            state.Senders.Add(send);
        }

        return new Detach(() =>
        {
            lock (serversLock)
            {
                if (servers.TryGetValue(server, out ServerState? state) && state.Senders.Remove(send) && state.Senders.Count == 0)
                {
                    servers.Remove(server);
                }
            }
        });
    }

    /// <summary>The server is gone (it exited): a new one starts its versions over.</summary>
    public void Forget(object server)
    {
        lock (serversLock)
        {
            servers.Remove(server);
            watched.Remove(server);
        }
    }

    /// <summary>Forgets the server when its process exits; once per server, however many designers attach to it.</summary>
    public void ForgetOnExit(object server, Process process)
    {
        lock (serversLock)
        {
            if (!watched.Add(server))
            {
                return;
            }
        }

        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => Forget(server);
        if (process.HasExited)
        {
            Forget(server);
        }
    }

    /// <summary>The settings changed (or a designer attached): the servers whose options differ take them.</summary>
    public async Task ReconcileAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await SendSettingsAsync().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>A server announced its options (<c>designer/optionsChanged</c>).</summary>
    public async Task NotifiedAsync(object server, ServerSnapOptions options)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ServerState? state;
            lock (serversLock)
            {
                servers.TryGetValue(server, out state);
            }

            if (state is null || options.Version <= state.Version)
            {
                return;
            }

            SnapSettings now = options.Settings.Normalized();
            SnapSettings? known = state.Known;
            state.Known = now;
            state.Version = options.Version;
            state.Unresponsive = false;
            if (known is not { } before)
            {
                // Never known (the first send failed): what changed cannot be told, so nothing is written.
                await SendSettingsAsync().ConfigureAwait(false);
                return;
            }

            SnapSettings settings = read().Normalized();
            SnapSettings next = settings with
            {
                SnapToGrid = now.SnapToGrid != before.SnapToGrid ? now.SnapToGrid : settings.SnapToGrid,
                SnapToSnapLines = now.SnapToSnapLines != before.SnapToSnapLines ? now.SnapToSnapLines : settings.SnapToSnapLines,
                ShowGrid = now.ShowGrid != before.ShowGrid ? now.ShowGrid : settings.ShowGrid,
                GridSize = now.GridSize != before.GridSize ? now.GridSize : settings.GridSize,
            };
            if (next != settings)
            {
                await write(next).ConfigureAwait(false);
            }

            await SendSettingsAsync().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            log($"Could not mirror the snapping options: {e.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    // The servers are sent to in parallel. One that does not answer in time is marked unresponsive and skipped (no step
    // waits for it again); a send to it still goes out in the background, and its answer, or a notification from it,
    // brings it back.
    private async Task SendSettingsAsync()
    {
        SnapSettings settings = read().Normalized();
        KeyValuePair<object, ServerState>[] targets;
        lock (serversLock)
        {
            targets = [.. servers];
        }

        await Task.WhenAll(targets.Select(t => SendToAsync(t.Key, t.Value, settings))).ConfigureAwait(false);
    }

    private async Task SendToAsync(object server, ServerState state, SnapSettings settings)
    {
        if (state.Known == settings)
        {
            return;
        }

        Func<SnapSettings, Task<ServerSnapOptions?>>[] senders;
        lock (serversLock)
        {
            senders = [.. state.Senders];
        }

        if (state.Unresponsive)
        {
            Probe(server, state, senders, settings);
            return;
        }

        // The server's designers one after the other until one delivers: one closed or failing connection does not keep
        // the server's other designers from it, and one server that cannot take the options does not stop the others.
        // A send that does not answer in time means the server does not answer: its other designers are not tried.
        ServerSnapOptions? result = null;
        Exception? failure = null;
        foreach (Func<SnapSettings, Task<ServerSnapOptions?>> send in senders)
        {
            try
            {
                result = await WithTimeoutAsync(send, settings).ConfigureAwait(false);
                if (result is not null)
                {
                    break;
                }
            }
            catch (TimeoutException e)
            {
                state.Unresponsive = true;
                failure = e;
                break;
            }
            catch (Exception e)
            {
                failure = e;
            }
        }

        if (result is not null)
        {
            Adopt(state, result);
        }
        else if (failure is not null)
        {
            log($"Could not set the snapping options: {failure.Message}");
        }
    }

    // An unresponsive server: the settings go out in the background, outside the gate; when it answers, it is back.
    private void Probe(object server, ServerState state, Func<SnapSettings, Task<ServerSnapOptions?>>[] senders, SnapSettings settings)
    {
        if (state.Probing || senders.Length == 0)
        {
            return;
        }

        state.Probing = true;
        _ = ProbeAsync(server, state, senders[0], settings);
    }

    private async Task ProbeAsync(object server, ServerState state, Func<SnapSettings, Task<ServerSnapOptions?>> send, SnapSettings settings)
    {
        ServerSnapOptions? result;
        try
        {
            result = await send(settings).ConfigureAwait(false);
        }
        catch (Exception)
        {
            state.Probing = false;
            return;
        }

        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            state.Probing = false;
            bool current;
            lock (serversLock)
            {
                current = servers.TryGetValue(server, out ServerState? now) && now == state;
            }

            if (result is not null && current)
            {
                state.Unresponsive = false;
                Adopt(state, result);
                await SendSettingsAsync().ConfigureAwait(false); // the settings may have changed since
            }
        }
        catch (Exception e)
        {
            log($"Could not set the snapping options: {e.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    private static void Adopt(ServerState state, ServerSnapOptions result)
    {
        if (result.Version >= state.Version)
        {
            state.Known = result.Settings.Normalized();
            state.Version = result.Version;
        }
    }

    private async Task<ServerSnapOptions?> WithTimeoutAsync(Func<SnapSettings, Task<ServerSnapOptions?>> start, SnapSettings settings)
    {
        Task<ServerSnapOptions?> send = start(settings);
        using var cancel = new CancellationTokenSource();
        Task done = await Task.WhenAny(send, Task.Delay(timeout, cancel.Token)).ConfigureAwait(false);
        if (done != send)
        {
            // A late failure of the send is observed here, not left to TaskScheduler.UnobservedTaskException.
            _ = send.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw new TimeoutException($"No answer in {timeout.TotalSeconds:0} s.");
        }

        cancel.Cancel();
        return await send.ConfigureAwait(false);
    }

    private sealed class ServerState
    {
        public List<Func<SnapSettings, Task<ServerSnapOptions?>>> Senders { get; } = [];

        public SnapSettings? Known { get; set; }

        public long Version { get; set; } = -1;

        public bool Unresponsive { get; set; }

        public bool Probing { get; set; }
    }

    private sealed class Detach(Action action) : IDisposable
    {
        private Action? action = action;

        public void Dispose() => Interlocked.Exchange(ref action, null)?.Invoke();
    }
}
