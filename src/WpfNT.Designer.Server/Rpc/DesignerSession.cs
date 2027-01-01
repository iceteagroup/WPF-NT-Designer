// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Protocol;
using WpfNT.Designer.Protocol.JsonRpc;
using WpfNT.Designer.Protocol.Messages;
using WpfNT.Designer.Server.Documents;
using WpfNT.Designer.Server.Hosting;
using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server.Rpc;

/// <summary>
/// One WebSocket connection: text messages are JSON-RPC 2.0, binary messages are frames (server to client only).
/// Nothing but <c>session/initialize</c> is accepted until the session is initialized. Parameters and file contents
/// are never logged; only method names, ids and timings (at debug level).
/// <para>
/// The receive loop only reads (Phase 16g): the client's requests go, in order, to one processing loop that
/// handles them one at a time as before, while answers to the server's own requests (<c>host/readFile</c>,
/// <c>host/editFile</c> to an IDE host) and <c>frame/ack</c> are handled on the receive loop. So a request that waits
/// for an IDE host's answer never waits behind that host's own request, which may itself be waiting for the request
/// gate. Acks now run alongside a request being handled (they used to wait for it): an ack only moves the frame
/// streamer's window (<c>FrameStreamer.Ack</c> is thread-safe) and looks the document up under the documents lock;
/// it reads no editor state.
/// </para>
/// </summary>
internal sealed partial class DesignerSession(WebSocket socket, ServerInfo server, SurfaceHostManager hosts, DocumentRegistry registry, bool allowCompression, ILogger logger)
    : IDocumentClient
{
    /// <summary>
    /// Gets a value indicating whether this is the MCP endpoint's own session: its requests are the agent's, so they
    /// do not make a document the one the user works in.
    /// </summary>
    public bool IsAgent { get; init; }

    /// <summary>The largest number of documents open at once in one session.</summary>
    public const int MaxDocuments = 32;

    /// <summary>The largest text message accepted (16 MB).</summary>
    public const int MaxMessageSize = 16 * 1024 * 1024;

    private readonly SemaphoreSlim sendLock = new(1, 1);
    private readonly string sessionId = Guid.NewGuid().ToString("N")[..12];
    // The documents this session can address: the ones it opened (owned) and the ones it attached to.
    private readonly Dictionary<int, SurfaceDocument> documents = [];
    private readonly HashSet<int> owned = [];
    // The client's requests (and invalid messages), handled in order by the processing loop.
    private readonly Channel<RpcIncoming> inbox = Channel.CreateUnbounded<RpcIncoming>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    // The server's requests to this client waiting for their answers, by id (Phase 16g).
    private readonly ConcurrentDictionary<long, TaskCompletionSource<RpcResponse>> serverRequests = new();
    private long lastServerRequest;
    private bool initialized;
    private bool editsFiles;
    // The load errors last logged per document (Phase 16r).
    private readonly ConcurrentDictionary<int, string> loggedProblems = new();

    private delegate Task<JsonElement> RequestHandler(object parameters, CancellationToken cancellationToken);

    /// <summary>Runs the receive loop until the client closes or <paramref name="cancellationToken"/> fires.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        LogOpened(logger, sessionId);
        hosts.Reloaded += OnReloaded;
        server.Preferences.Changed += OnPreferencesChanged;
        registry.Settings.Changed += OnOptionsChanged;
        var buffer = new ArrayBufferWriter<byte>(4096);
        Task processing = ProcessAsync(cancellationToken);
        try
        {
            while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                buffer.ResetWrittenCount();
                ValueWebSocketReceiveResult result;
                do
                {
                    if (buffer.WrittenCount > MaxMessageSize)
                    {
                        await CloseAsync(WebSocketCloseStatus.MessageTooBig, $"Messages are limited to {MaxMessageSize} bytes.", cancellationToken);
                        return;
                    }

                    result = await socket.ReceiveAsync(buffer.GetMemory(64 * 1024), cancellationToken);
                    buffer.Advance(result.Count);
                }
                while (!result.EndOfMessage && result.MessageType != WebSocketMessageType.Close);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await CloseAsync(WebSocketCloseStatus.NormalClosure, "Closed by the client.", cancellationToken);
                    return;
                }

                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    await CloseAsync(WebSocketCloseStatus.PolicyViolation, "Binary messages are server-to-client frames only.", cancellationToken);
                    return;
                }

                RpcIncoming incoming = RpcCodec.Parse(buffer.WrittenSpan);
                if (incoming is RpcResponse response)
                {
                    CompleteServerRequest(response);
                }
                else if (incoming is RpcNotification notification)
                {
                    // frame/ack (back-pressure) on the receive loop, alongside a request being handled.
                    HandleNotification(notification);
                }
                else
                {
                    inbox.Writer.TryWrite(incoming);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (WebSocketException e)
        {
            LogSocketError(logger, sessionId, e.WebSocketErrorCode);
        }
        finally
        {
            inbox.Writer.TryComplete();
            foreach (TaskCompletionSource<RpcResponse> waiting in serverRequests.Values)
            {
                waiting.TrySetException(new HostRequestException("The connection closed."));
            }

            try
            {
                await processing;
            }
            catch (Exception e)
            {
                LogProcessingFailed(logger, e, sessionId);
            }

            hosts.Reloaded -= OnReloaded;
            server.Host.Log.Unsubscribe(this);
            logQueue?.Complete();
            server.Preferences.Changed -= OnPreferencesChanged;
            registry.Settings.Changed -= OnOptionsChanged;
            (SurfaceDocument Document, bool Owned)[] open;
            lock (documents)
            {
                open = [.. documents.Values.Select(d => (d, owned.Contains(d.Id)))];
                documents.Clear();
                owned.Clear();
            }

            foreach ((SurfaceDocument document, bool isOwned) in open)
            {
                if (isOwned)
                {
                    await CloseOwnedAsync(document);
                }
                else
                {
                    document.Detach(this);
                }
            }

            LogClosed(logger, sessionId);
        }
    }

    // The processing loop: the client's requests (and invalid messages), one at a time, in the order they came.
    private async Task ProcessAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (RpcIncoming incoming in inbox.Reader.ReadAllAsync(cancellationToken))
            {
                switch (incoming)
                {
                    case RpcRequest request:
                        await SendAsync(await DispatchAsync(request, cancellationToken), WebSocketMessageType.Text, cancellationToken);
                        break;
                    case RpcInvalid invalid:
                        await SendAsync(RpcCodec.WriteError(invalid.Id, invalid.Error), WebSocketMessageType.Text, cancellationToken);
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException)
        {
            // The connection is gone; the receive loop ends too.
        }
        catch (Exception e)
        {
            // Requests can no longer be answered: end the connection rather than queue requests nobody answers.
            LogProcessingFailed(logger, e, sessionId);
            inbox.Writer.TryComplete();
            socket.Abort();
        }
    }

    // An answer to one of the server's requests (Phase 16g); any other is unexpected.
    private void CompleteServerRequest(RpcResponse response)
    {
        if (response.Id.ValueKind == JsonValueKind.Number && response.Id.TryGetInt64(out long id) && serverRequests.TryRemove(id, out TaskCompletionSource<RpcResponse>? waiting))
        {
            waiting.TrySetResult(response);
            return;
        }

        LogUnexpectedResponse(logger, sessionId, response.Id.ToString());
    }

    /// <inheritdoc/>
    bool IDocumentClient.EditsFiles => editsFiles;

    /// <inheritdoc/>
    async Task<JsonElement> IDocumentClient.RequestAsync(string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        if (socket.State != WebSocketState.Open)
        {
            throw new HostRequestException("The IDE's connection is closed.");
        }

        long id = Interlocked.Increment(ref lastServerRequest);
        var answer = new TaskCompletionSource<RpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        serverRequests[id] = answer;
        try
        {
            await SendAsync(RpcCodec.WriteRequest(id, method, parameters), WebSocketMessageType.Text, cancellationToken);
            RpcResponse response;
            try
            {
                response = await answer.Task.WaitAsync(server.HostRequestTimeout, cancellationToken);
            }
            catch (TimeoutException)
            {
                throw new HostRequestException($"The IDE did not answer {method} within {server.HostRequestTimeout.TotalSeconds:0} seconds.");
            }

            LogServerRequest(logger, sessionId, method);
            return response.Error is { } error
                ? throw new HostRequestException($"The IDE refused {method}: {error.Message}")
                : response.Result ?? throw new HostRequestException($"The IDE answered {method} without a result.");
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException)
        {
            throw new HostRequestException("The IDE's connection closed.");
        }
        finally
        {
            serverRequests.TryRemove(id, out _);
        }
    }

    private async Task<byte[]> DispatchAsync(RpcRequest request, CancellationToken cancellationToken)
    {
        RpcMethodInfo? method = ProtocolCatalog.Find(request.Method);
        if (method is null)
        {
            return Error(request, RpcErrorCodes.MethodNotFound, $"Unknown method '{request.Method}'.");
        }

        if (method.Kind != RpcMessageKind.Request)
        {
            return Error(request, RpcErrorCodes.InvalidRequest, $"'{request.Method}' is not a request a client can send.");
        }

        if (!initialized && method.Name != "session/initialize")
        {
            return Error(request, RpcErrorCodes.NotInitialized, "The session is not initialized: send session/initialize first.");
        }

        RequestHandler? handler = method.Name switch
        {
            "session/initialize" => InitializeAsync,
            "document/open" => OpenDocumentAsync,
            "document/attach" => AttachDocumentAsync,
            "document/text" => DocumentTextAsync,
            "xaml/complete" => CompleteAsync,
            "document/update" => UpdateDocumentAsync,
            "document/close" => CloseDocumentAsync,
            "viewport/set" => SetViewportAsync,
            "view/options" => SetViewOptionsAsync,
            "designer/options" => DesignerOptionsAsync,
            "view/templateScope" => SetTemplateScopeAsync,
            "view/scroll" => ScrollViewAsync,
            "selection/hitTest" => HitTestAsync,
            "selection/set" => SetSelectionAsync,
            "drag/begin" => BeginDragAsync,
            "drag/commit" => CommitDragAsync,
            "drag/cancel" => CancelDragAsync,
            "component/add" => AddComponentAsync,
            "component/delete" => DeleteComponentsAsync,
            "component/setDesignFlags" => SetDesignFlagsAsync,
            "clipboard/copy" => CopyAsync,
            "clipboard/cut" => CutAsync,
            "clipboard/paste" => PasteAsync,
            "toolbox/list" => ListToolboxAsync,
            "toolbox/choose" => ChooseToolboxAsync,
            "binding/members" => BindingMembersAsync,
            "binding/types" => BindingTypesAsync,
            "binding/setContext" => SetDataContextAsync,
            "binding/resources" => BindingResourcesAsync,
            "project/images" => ProjectImagesAsync,
            "document/designSize" => DesignSizeAsync,
            "document/setDesignSize" => SetDesignSizeAsync,
            "snapLines/list" => ListSnapLinesAsync,
            "snapLines/set" => SetSnapLinesAsync,
            "snapLines/move" => MoveSnapLineAsync,
            "input/key" => KeyAsync,
            "input/pointer" => PointerAsync,
            "undo" => UndoAsync,
            "redo" => RedoAsync,
            "document/save" => SaveAsync,
            "document/outline" => OutlineAsync,
            "action/list" => ListActionsAsync,
            "action/invoke" => InvokeActionAsync,
            "property/openEditor" => OpenEditorAsync,
            "property/openCategoryEditor" => OpenCategoryEditorAsync,
            "editor/setTheme" => SetEditorThemeAsync,
            "property/list" => ListPropertiesAsync,
            "property/set" => SetPropertyAsync,
            "property/setMany" => SetPropertiesAsync,
            "property/convertToLocal" => ConvertToLocalAsync,
            "property/locate" => LocatePropertyAsync,
            "property/newTypes" => NewTypesAsync,
            "property/new" => NewObjectAsync,
            "property/setTransform" => SetTransformAsync,
            "event/create" => CreateEventAsync,
            "code/locate" => LocateCodeAsync,
            "component/textEdit" => TextEditAsync,
            "grid/track" => GridTrackAsync,
            "layout/pin" => PinAsync,
            "layout/arrange" => ArrangeAsync,
            "resource/create" => CreateResourceAsync,
            "resource/targets" => ResourceTargetsAsync,
            "resource/tree" => ResourceTreeAsync,
            "resource/rename" => RenameResourceAsync,
            "resource/delete" => DeleteResourceAsync,
            "resource/apply" => ApplyResourceAsync,
            "resource/add" => AddResourceAsync,
            "resource/setValue" => SetResourceValueAsync,
            "component/reparent" => ReparentAsync,
            "document/reload" => ReloadDocumentAsync,
            "artboard/preferences" => ArtboardPreferencesAsync,
            "artboard/setPreferences" => SetArtboardPreferencesAsync,
            "tool/set" => SetToolAsync,
            "contextMenu/items" => ContextMenuItemsAsync,
            "contextMenu/run" => RunContextMenuAsync,
            "source/read" => ReadSourceAsync,
            _ => null,
        };
        if (handler is null)
        {
            return Error(request, RpcErrorCodes.MethodNotFound, $"'{request.Method}' is part of protocol version {ProtocolInfo.Version} but not implemented by this server yet.");
        }

        object? parameters;
        try
        {
            JsonElement json = request.Params ?? JsonDocument.Parse("{}").RootElement;
            parameters = json.Deserialize(method.ParamsTypeInfo);
        }
        catch (JsonException e)
        {
            // JsonException messages name the member path, not values.
            return Error(request, RpcErrorCodes.InvalidParams, $"Invalid params for '{request.Method}': {e.Message}");
        }

        if (parameters is null)
        {
            return Error(request, RpcErrorCodes.InvalidParams, $"'{request.Method}' needs params.");
        }

        long start = Stopwatch.GetTimestamp();
        bool gated = method.Name != "session/initialize";
        if (gated)
        {
            await EnterGateAsync(DocumentIdOf(request.Params), cancellationToken);
        }

        try
        {
            if (server.DispatchHook is { } hook)
            {
                await hook(request.Method);
            }

            JsonElement result = await handler(parameters, cancellationToken);
            if (!IsAgent && DocumentIdOf(request.Params) is int worked)
            {
                registry.Activate(worked);
            }

            LogHandled(logger, sessionId, request.Method, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            return RpcCodec.WriteResult(request.Id, result);
        }
        catch (RpcException e)
        {
            return RpcCodec.WriteError(request.Id, e.Error);
        }
        catch (SurfaceHostException e)
        {
            // WPF-4: the surface host stopped or was stopped for not answering; its message is for people, and the next
            // request starts a new host.
            LogHandlerFailed(logger, e, sessionId, request.Method);
            return Error(request, RpcErrorCodes.InternalError, e.Message);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Also a cancellation the session did not ask for (a timeout inside a handler): an error, not the end.
            LogHandlerFailed(logger, e, sessionId, request.Method);
            return Error(request, RpcErrorCodes.InternalError, $"The server failed while handling '{request.Method}'. See the server log.");
        }
        finally
        {
            if (gated)
            {
                registry.Gate.Release();
            }
        }
    }

    // The request gate (every session's requests one at a time), entered only when the request's document is not
    // waiting for its IDE host: a request that waits for the IDE leaves the gate meanwhile, so requests for
    // other documents go on, while those for its document wait for it.
    private async Task EnterGateAsync(int? documentId, CancellationToken cancellationToken)
    {
        await registry.Gate.WaitAsync(cancellationToken);
        try
        {
            while (documentId is int id && registry.HostWaitOf(id) is { } busy)
            {
                registry.Gate.Release();
                try
                {
                    await busy.WaitAsync(cancellationToken);
                }
                finally
                {
                    await registry.Gate.WaitAsync(CancellationToken.None);
                }
            }
        }
        catch
        {
            registry.Gate.Release();
            throw;
        }
    }

    // The documentId of a request's params, if it has one.
    private static int? DocumentIdOf(JsonElement? parameters) =>
        parameters is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty("documentId", out JsonElement id) && id.TryGetInt32(out int value) ? value : null;

    private Task<JsonElement> InitializeAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (InitializeParams)parameters;
        if (initialized)
        {
            throw new RpcException(RpcErrorCodes.AlreadyInitialized, "The session is already initialized.");
        }

        if (p.ProtocolVersion != ProtocolInfo.Version)
        {
            LogVersionMismatch(logger, sessionId, p.ProtocolVersion, ProtocolInfo.Version);
            throw new RpcException(
                RpcErrorCodes.ProtocolVersionMismatch,
                $"Protocol version mismatch: the client speaks version {p.ProtocolVersion}, this server speaks version {ProtocolInfo.Version}. "
                + "Update the designer extension and the designer server to the same release.",
                JsonSerializer.SerializeToElement(new InitializeResult { ProtocolVersion = ProtocolInfo.Version, ServerVersion = server.Version, SessionId = sessionId }, ProtocolJsonContext.Default.InitializeResult));
        }

        initialized = true;
        clientHost = p.Host;
        // Only an IDE host's own connection edits other files' buffers; standalone has no IDE buffers.
        editsFiles = p.HostEditsFiles == true && p.Host != HostKind.Standalone;
        LogInitialized(logger, sessionId, p.Host, p.Theme, p.Dpr);
        var result = new InitializeResult { ProtocolVersion = ProtocolInfo.Version, ServerVersion = server.Version, SessionId = sessionId };
        return Task.FromResult(JsonSerializer.SerializeToElement(result, ProtocolJsonContext.Default.InitializeResult));
    }

    // log/subscribe (Phase 16r): the server's log from a level up (warning by default) goes to this connection as
    // log/entry notifications, for the IDE's output window. Sending never logs (that would feed the log back to itself).
    private void SubscribeLog(JsonElement? json)
    {
        if (!initialized)
        {
            LogIgnoredNotification(logger, sessionId, "log/subscribe");
            return;
        }

        LogSubscribeParams? p = null;
        try
        {
            p = json?.Deserialize(ProtocolJsonContext.Default.LogSubscribeParams);
        }
        catch (JsonException)
        {
        }

        static byte[] Entry(string level, string category, string message, string time) => RpcCodec.WriteNotification("log/entry", JsonSerializer.SerializeToElement(
            new LogEntryParams { Level = level, Category = category, Message = message, Time = time }, ProtocolJsonContext.Default.LogEntryParams));

        // A bounded queue per connection: a connection that does not keep up loses entries (counted, and said so).
        logQueue?.Complete();
        logQueue = new LogQueue(LogQueueCapacity, SendQuietlyAsync, lost => Entry("warning", "WpfNT.Designer.Server.Rpc.DesignerSession", $"{lost} log entries were dropped: the connection did not keep up.", DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture)));
        LogQueue queue = logQueue;
        server.Host.Log.Subscribe(this, SubscribedLogSink.Parse(p?.Level), (level, category, message, time) =>
            queue.Post(Entry(SubscribedLogSink.Name(level), category, message, time)));
    }

    /// <summary>The most log entries waiting for one connection (Phase 16r).</summary>
    public const int LogQueueCapacity = 256;

    private LogQueue? logQueue;

    private async Task SendQuietlyAsync(byte[] message)
    {
        try
        {
            await SendAsync(message, WebSocketMessageType.Text, CancellationToken.None);
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            // The connection is going away; the entry is still in the server's own log.
        }
    }

    // A document's load errors go to the log (Phase 16r: the IDE's output window shows them): where and which kind,
    // never the message, which can quote the file.
    private void LogLoadProblems(SurfaceDocument document, Diagnostic[] diagnostics)
    {
        // Once per set of errors (file and kind): text typed in an IDE that moves the error's position logs nothing new.
        string errors = string.Join("\n", diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Path}|{d.Code}").Order(StringComparer.Ordinal));
        if (loggedProblems.TryGetValue(document.Id, out string? logged) && logged == errors)
        {
            return;
        }

        loggedProblems[document.Id] = errors;
        foreach (Diagnostic d in diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
        {
            LogLoadProblem(logger, d.Path ?? document.Host.Path, d.Line ?? 0, d.Column ?? 0, d.Code ?? "document-load");
        }
    }

    private void HandleNotification(RpcNotification notification)
    {
        // JSON-RPC: notifications are never answered, not even with errors.
        RpcMethodInfo? method = ProtocolCatalog.Find(notification.Method);
        if (method?.Kind != RpcMessageKind.ClientNotification)
        {
            LogIgnoredNotification(logger, sessionId, notification.Method);
            return;
        }

        if (notification.Method == "log/subscribe")
        {
            SubscribeLog(notification.Params);
            return;
        }

        // frame/ack: back-pressure.
        if (notification.Params is not { } json)
        {
            LogIgnoredNotification(logger, sessionId, notification.Method);
            return;
        }

        FrameAckParams? ack;
        try
        {
            ack = json.Deserialize(ProtocolJsonContext.Default.FrameAckParams);
        }
        catch (JsonException)
        {
            ack = null;
        }

        SurfaceDocument? document = null;
        if (ack is not null && initialized)
        {
            lock (documents)
            {
                documents.TryGetValue(ack.DocumentId, out document);
            }
        }

        if (document is not null)
        {
            document.Streamer.Ack(ack!.Seq);
        }
        else
        {
            LogIgnoredNotification(logger, sessionId, notification.Method);
        }
    }

    private async Task<JsonElement> OpenDocumentAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (DocumentOpenParams)parameters;
        long started = Stopwatch.GetTimestamp();
        (SurfaceDocument document, int id) = await OpenSurfaceAsync(p.Path, cancellationToken);
        await AttachEditorAsync(document, p.Path, cancellationToken);
        WatchFile(document);
        LogDocumentOpened(logger, sessionId, id);
        var result = new DocumentOpenResult
        {
            DocumentId = id,
            RootBounds = new Protocol.Messages.Rect { X = 0, Y = 0, Width = document.Host.Width, Height = document.Host.Height },
            Diagnostics = DiagnosticsOf(document),
        };
        document.LastDiagnostics = JsonSerializer.Serialize(result.Diagnostics, ProtocolJsonContext.Default.DiagnosticArray);
        LogLoadProblems(document, result.Diagnostics);
        server.Host.Telemetry.Event("document/open", Stopwatch.GetElapsedTime(started));
        return JsonSerializer.SerializeToElement(result, ProtocolJsonContext.Default.DocumentOpenResult);
    }

    // Everything wrong with a document, for the client (Phase 9f): what failed to load (with the exception and
    // element), why the project's code is missing, the text error the surface is stale for, and extension failures
    // from the last edit. Messages and stack frames go to the client only, never to the log.
    private Diagnostic[] DiagnosticsOf(SurfaceDocument document, IEnumerable<WpfNT.Designer.Core.Hosting.HostDiagnostic>? failures = null)
    {
        string path = document.Host.Path;
        string? documentPath = path.StartsWith("sample:", StringComparison.Ordinal) || path.StartsWith("type:", StringComparison.Ordinal) || path.StartsWith("editor:", StringComparison.Ordinal) ? null : path;
        var list = new List<Diagnostic>();
        if (document.TextError is { } text)
        {
            list.Add(text);
        }

        if (hosts.ProjectProblem is { } problem)
        {
            list.Add(new Diagnostic { Severity = DiagnosticSeverity.Warning, Code = "project-load", Message = problem, Path = hosts.ProjectPath });
        }

        foreach (WpfNT.Designer.Core.Hosting.HostDiagnostic d in document.Host.Diagnostics.Concat(failures ?? []))
        {
            string code = d.Code ?? (d.IsError ? "document-load" : "element-load");
            list.Add(new Diagnostic
            {
                Severity = code == "not-visual" ? DiagnosticSeverity.Info : d.IsError ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                Message = d.Message,
                Code = code,
                Path = code == "project-load" ? hosts.ProjectPath : d.Path ?? documentPath,
                Line = d.Line,
                Column = d.Column,
                ComponentId = d.ComponentId,
                Exception = d.Exception,
            });
        }

        return [.. list];
    }

    // Sends the document's diagnostics to its clients when they changed since the last time (or always with force).
    private async Task SendDiagnosticsAsync(SurfaceDocument document, IEnumerable<WpfNT.Designer.Core.Hosting.HostDiagnostic>? failures = null)
    {
        Diagnostic[] diagnostics = DiagnosticsOf(document, failures);
        string json = JsonSerializer.Serialize(diagnostics, ProtocolJsonContext.Default.DiagnosticArray);
        bool stale = document.TextError is not null;
        if (json == document.LastDiagnostics && stale == document.LastStale)
        {
            return;
        }

        (document.LastDiagnostics, document.LastStale) = (json, stale);
        LogLoadProblems(document, diagnostics);
        await NotifyAsync(document.Id, "diagnostics/update", new DiagnosticsUpdateParams { DocumentId = document.Id, Diagnostics = diagnostics, Stale = stale ? true : null }, ProtocolJsonContext.Default.DiagnosticsUpdateParams);
    }

    // Opens a surface (a file, sample, project type or property editor) as a new document of this session.
    private async Task<(SurfaceDocument Document, int Id)> OpenSurfaceAsync(string path, CancellationToken cancellationToken, EditorTheme? theme = null)
    {
        int count;
        lock (documents)
        {
            count = documents.Count;
        }

        if (count >= MaxDocuments)
        {
            throw new RpcException(RpcErrorCodes.DocumentOpenFailed, $"A session can have at most {MaxDocuments} open documents.");
        }

        int id = registry.NextId();
        (SurfaceDocument? document, string? error) = await SurfaceDocument.OpenAsync(
            id, path, hosts, frame => SendAsync(frame, WebSocketMessageType.Binary, CancellationToken.None), allowCompression, logger, theme);
        if (document is null)
        {
            throw new RpcException(RpcErrorCodes.DocumentOpenFailed, error!);
        }

        document.Attach(this);
        lock (documents)
        {
            documents.Add(id, document);
            owned.Add(id);
        }

        registry.Add(document);
        return (document, id);
    }

    private Task<JsonElement> CloseDocumentAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (DocumentCloseParams)parameters;
        SurfaceDocument? document;
        bool isOwned;
        lock (documents)
        {
            if (!documents.Remove(p.DocumentId, out document))
            {
                throw new RpcException(RpcErrorCodes.DocumentNotFound, $"Document {p.DocumentId} is not open.");
            }

            isOwned = owned.Remove(p.DocumentId);
        }

        if (isOwned)
        {
            _ = CloseOwnedAsync(document);
        }
        else
        {
            // A panel client closing its view of a document only detaches; the document stays open.
            document.Detach(this);
        }

        return Task.FromResult(Empty());
    }

    // Closes an editor surface whose element is gone, in the background; a failure is logged (Phase 16h).
    internal void CloseLostEditor(SurfaceDocument editor) =>
        _ = CloseLostEditorAsync(editor).ContinueWith(
            t => LogIgnoredNotification(logger, sessionId, "closing an editor whose element is gone failed: " + t.Exception?.GetBaseException().Message),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);

    // An editor surface whose element is gone after an edit or a restart (Phase 16h): closed like document/close, and its
    // clients get editor/surfaceClosed (the dialog closes).
    private async Task CloseLostEditorAsync(SurfaceDocument editor)
    {
        bool isOwned;
        lock (documents)
        {
            if (!documents.Remove(editor.Id))
            {
                return; // closed already
            }

            isOwned = owned.Remove(editor.Id);
        }

        var closed = new EditorSurfaceClosedParams { DocumentId = editor.Id, Message = "The editor was closed: the element it edits is no longer in the document." };
        await NotifyAsync(editor.Id, "editor/surfaceClosed", closed, ProtocolJsonContext.Default.EditorSurfaceClosedParams);
        if (isOwned)
        {
            await CloseOwnedAsync(editor);
        }
    }

    // Closes a document this session opened and tells the panel clients attached to it.
    private async Task CloseOwnedAsync(SurfaceDocument document)
    {
        registry.Remove(document.Id);
        document.FileWatcher?.Dispose();
        document.FileWatcher = null;
        document.Streamer.Close();
        document.Detach(this);
        byte[] closed = RpcCodec.WriteNotification("document/closed", JsonSerializer.SerializeToElement(new DocumentClosedParams { DocumentId = document.Id }, ProtocolJsonContext.Default.DocumentClosedParams));
        foreach (IDocumentClient client in document.Clients)
        {
            client.Detached(document.Id);
            await SendToAsync(client, closed);
        }

        await hosts.CloseAsync(document.Host);
    }

    private async Task<JsonElement> AttachDocumentAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (DocumentAttachParams)parameters;
        if (!registry.TryGet(p.DocumentId, out SurfaceDocument document) || registry.TryGetEditorOwner(p.DocumentId, out _))
        {
            throw new RpcException(RpcErrorCodes.DocumentNotFound, $"Document {p.DocumentId} is not open.");
        }

        lock (documents)
        {
            if (documents.ContainsKey(p.DocumentId))
            {
                throw new RpcException(RpcErrorCodes.InvalidRequest, $"Document {p.DocumentId} is already open in this session.");
            }

            if (documents.Count >= MaxDocuments)
            {
                throw new RpcException(RpcErrorCodes.DocumentOpenFailed, $"A session can have at most {MaxDocuments} open documents.");
            }

            documents.Add(p.DocumentId, document);
        }

        document.Attach(this);
        LogDocumentAttached(logger, sessionId, p.DocumentId);
        if (document.LastDiagnostics is { } last && JsonSerializer.Deserialize(last, ProtocolJsonContext.Default.DiagnosticArray) is { Length: > 0 } current)
        {
            // A host attaching to a document that has problems already gets them, for its own error list.
            await NotifyAsync(document.Id, "diagnostics/update", new DiagnosticsUpdateParams { DocumentId = document.Id, Diagnostics = current, Stale = document.LastStale ? true : null }, ProtocolJsonContext.Default.DiagnosticsUpdateParams, client => client == this);
        }

        var result = new DocumentAttachResult
        {
            DocumentId = document.Id,
            RootBounds = new Protocol.Messages.Rect { X = 0, Y = 0, Width = document.Host.Width, Height = document.Host.Height },
            Editable = document.Editor is not null,
            Selection = document.Editor is { } editor ? [.. editor.Selection.Select(Core.Editing.ComponentIds.Of)] : [],
        };
        return JsonSerializer.SerializeToElement(result, ProtocolJsonContext.Default.DocumentAttachResult);
    }

    /// <inheritdoc/>
    Task IDocumentClient.SendTextAsync(byte[] message) => SendAsync(message, WebSocketMessageType.Text, CancellationToken.None);

    /// <inheritdoc/>
    void IDocumentClient.Detached(int documentId)
    {
        lock (documents)
        {
            documents.Remove(documentId);
        }
    }

    // A client that went away while a message was on its way is not an error of the sender.
    private async Task SendToAsync(IDocumentClient client, byte[] message)
    {
        try
        {
            await client.SendTextAsync(message);
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException or OperationCanceledException)
        {
            LogIgnoredNotification(logger, sessionId, "send to a closed client failed");
        }
    }

    // After a rebuild the surface host was restarted with the new project code: re-render every document (the
    // streamer sends only what changed) and report a new root size.
    private void OnReloaded()
    {
        SurfaceDocument[] open;
        lock (documents)
        {
            open = [.. documents.Values.Where(d => owned.Contains(d.Id))];
        }

        foreach (SurfaceDocument document in open)
        {
            (double width, double height) = (document.Host.Width, document.Host.Height);
            if ((width, height) != document.LastBounds)
            {
                document.LastBounds = (width, height);
                var changed = new SurfaceSizeChangedParams { DocumentId = document.Id, RootBounds = new Protocol.Messages.Rect { X = 0, Y = 0, Width = width, Height = height } };
                _ = NotifyAsync(document.Id, "surface/sizeChanged", changed, ProtocolJsonContext.Default.SurfaceSizeChangedParams);
            }

            if (registry.TryGetEditorOwner(document.Id, out _) && !hosts.IsOpen(document.Host))
            {
                // An editor surface whose element is gone (Phase 16h): closed, and its clients are told.
                CloseLostEditor(document);
                continue;
            }

            if (registry.TryGetEditorOwner(document.Id, out _))
            {
                // An editor surface opened again in the new host under the same id (Phase 16h): the client redraws it.
                document.Streamer.Invalidate(full: true);
                var reset = new EditorSurfaceResetParams { DocumentId = document.Id, Size = new Size { Width = width, Height = height } };
                _ = NotifyAsync(document.Id, "editor/surfaceReset", reset, ProtocolJsonContext.Default.EditorSurfaceResetParams);
                continue;
            }

            document.Streamer.Invalidate();
            // New project code can fix (or break) what failed to load.
            _ = SendDiagnosticsAsync(document);
            if (document.Editor is { } editor)
            {
                // New project code can change every element's layout: refresh it and the glyphs.
                _ = RefreshLayoutAsync(document, editor);
            }
        }
    }

    private async Task RefreshLayoutAsync(SurfaceDocument document, Editing.DocumentEditor editor)
    {
        try
        {
            await LayOutKeepingMenusAsync(document, editor, CancellationToken.None);
            await SendSelectionAsync(document.Id, editor, selectionChanged: false);
        }
        catch (Exception e) when (e is SurfaceHostException or WebSocketException or ObjectDisposedException)
        {
            LogIgnoredNotification(logger, sessionId, "layout refresh failed: " + e.Message);
        }
    }

    private Task<JsonElement> SetViewportAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ViewportSetParams)parameters;
        SurfaceDocument? document;
        lock (documents)
        {
            documents.TryGetValue(p.DocumentId, out document);
        }

        if (document is null)
        {
            throw new RpcException(RpcErrorCodes.DocumentNotFound, $"Document {p.DocumentId} is not open.");
        }

        var viewport = new RenderViewport { Zoom = p.Zoom, Dpr = p.Dpr, ScrollX = p.ScrollX, ScrollY = p.ScrollY, Width = p.Width, Height = p.Height };
        if (viewport.Validate() is { } problem)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "Invalid viewport: " + problem);
        }

        document.Streamer.SetViewport(viewport);
        return Task.FromResult(Empty());
    }

    private static JsonElement Empty() =>
        JsonSerializer.SerializeToElement(EmptyResult.Instance, ProtocolJsonContext.Default.EmptyResult);

    private static byte[] Error(RpcRequest request, int code, string message) =>
        RpcCodec.WriteError(request.Id, new RpcError { Code = code, Message = message });

    private async Task SendAsync(byte[] message, WebSocketMessageType type, CancellationToken cancellationToken)
    {
        await sendLock.WaitAsync(cancellationToken);
        try
        {
            if (socket.State == WebSocketState.Open)
            {
                await socket.SendAsync(message, type, endOfMessage: true, cancellationToken);
            }
        }
        finally
        {
            sendLock.Release();
        }
    }

    private async Task CloseAsync(WebSocketCloseStatus status, string reason, CancellationToken cancellationToken)
    {
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            await socket.CloseAsync(status, reason, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Session {SessionId}: connection opened.")]
    private static partial void LogOpened(ILogger logger, string sessionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Session {SessionId}: connection closed.")]
    private static partial void LogClosed(ILogger logger, string sessionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Path}({Line},{Column}): load error {Code}; the designer shows it.")]
    private static partial void LogLoadProblem(ILogger logger, string path, int line, int column, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Session {SessionId}: WebSocket error {Code}.")]
    private static partial void LogSocketError(ILogger logger, string sessionId, WebSocketError code);

    // The client's host (initialize): in IDE hosts the IDE owns undo; standalone, the designer's history does.
    private HostKind clientHost = HostKind.Standalone;

    [LoggerMessage(Level = LogLevel.Information, Message = "Session {SessionId}: initialized (host {Host}, theme {Theme}, dpr {Dpr}).")]
    private static partial void LogInitialized(ILogger logger, string sessionId, HostKind host, ThemeKind theme, double dpr);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Session {SessionId}: protocol version mismatch (client {Client}, server {Server}).")]
    private static partial void LogVersionMismatch(ILogger logger, string sessionId, int client, int server);

    [LoggerMessage(Level = LogLevel.Information, Message = "Session {SessionId}: document {DocumentId} opened.")]
    private static partial void LogDocumentOpened(ILogger logger, string sessionId, int documentId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Session {SessionId}: attached to document {DocumentId}.")]
    private static partial void LogDocumentAttached(ILogger logger, string sessionId, int documentId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Session {SessionId}: {Method} handled in {Milliseconds:F1} ms.")]
    private static partial void LogHandled(ILogger logger, string sessionId, string method, double milliseconds);

    [LoggerMessage(Level = LogLevel.Error, Message = "Session {SessionId}: {Method} failed.")]
    private static partial void LogHandlerFailed(ILogger logger, Exception exception, string sessionId, string method);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Session {SessionId}: notification {Method} ignored.")]
    private static partial void LogIgnoredNotification(ILogger logger, string sessionId, string method);

    [LoggerMessage(Level = LogLevel.Error, Message = "Session {SessionId}: request handling failed; the connection is closed.")]
    private static partial void LogProcessingFailed(ILogger logger, Exception exception, string sessionId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Session {SessionId}: {Method} answered by the IDE.")]
    private static partial void LogServerRequest(ILogger logger, string sessionId, string method);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Session {SessionId}: unexpected response with id {Id}.")]
    private static partial void LogUnexpectedResponse(ILogger logger, string sessionId, string id);
}

/// <summary>Thrown by request handlers to answer with a specific JSON-RPC error.</summary>
internal sealed class RpcException(int code, string message, JsonElement? data = null) : Exception(message)
{
    public RpcError Error { get; } = new() { Code = code, Message = message, Data = data };
}

/// <summary>Facts about the running server.</summary>
/// <param name="Version">The server's product version.</param>
/// <param name="Toolbox">The toolbox choices (Choose Items).</param>
/// <param name="Preferences">The artboard and designer preferences (Phase 16p).</param>
/// <param name="HostRequestTimeout">How long the server waits for an IDE host's answer (Phase 16g).</param>
/// <param name="DispatchHook">Work run before each request is handled (tests only).</param>
/// <param name="ProjectReloadHook">Work run before the project reloads after another file's change (tests only).</param>
internal sealed record ServerInfo(string Version, Editing.ToolboxSettings Toolbox, Editing.ArtboardPreferences Preferences, TimeSpan HostRequestTimeout, Func<string, Task>? DispatchHook = null, Func<Task>? ProjectReloadHook = null, IHostAdapter? HostAdapter = null)
{
    /// <summary>Gets the host adapter (its log and telemetry sinks; Phase 16r).</summary>
    public IHostAdapter Host => HostAdapter ?? Fallback;

    private static readonly IHostAdapter Fallback = new StandaloneHostAdapter();
}
