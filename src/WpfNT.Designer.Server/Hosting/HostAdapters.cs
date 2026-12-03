// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Server.Hosting;

/// <summary>
/// What differs between IDEs: document dirty state and save, IDE undo,
/// theme colours, "view code" navigation and the logging and telemetry sinks (Phase 16r). Members are added by the phases that need them; in
/// Phase 1 an adapter only says who it is and whether the server serves the web client itself.
/// </summary>
internal interface IHostAdapter
{
    /// <summary>Gets the host kind.</summary>
    HostKind Kind { get; }

    /// <summary>Gets a value indicating whether the server serves the web client over HTTP (standalone only).</summary>
    bool ServesWebClient { get; }

    /// <summary>Gets a value indicating whether the server may generate the session token itself.</summary>
    bool MayGenerateToken { get; }

    /// <summary>
    /// Gets where the server's warnings and errors go for the IDE's output window (Phase 16r): the connections that sent
    /// <c>log/subscribe</c> (the VS Code extension's output channel, Visual Studio's Output pane, Rider's log).
    /// </summary>
    SubscribedLogSink Log { get; }

    /// <summary>Gets the telemetry sink (Phase 16r): event names and durations; drops everything by default.</summary>
    ITelemetrySink Telemetry => NullTelemetrySink.Instance;
}

/// <summary>Standalone mode: the server serves the web client and opens it in a browser.</summary>
internal sealed class StandaloneHostAdapter : IHostAdapter
{
    public HostKind Kind => HostKind.Standalone;

    public bool ServesWebClient => true;

    public bool MayGenerateToken => true;

    public SubscribedLogSink Log { get; } = new();
}

/// <summary>
/// VS Code (Phase 10): the extension shows the web client in webviews from its own files, supplies the token and keeps
/// the IDE buffer in sync (<c>document/update</c> and <c>document/sourceChanged</c>); VS Code owns undo and save.
/// </summary>
internal sealed class VSCodeHostAdapter : IHostAdapter
{
    public HostKind Kind => HostKind.VSCode;

    public bool ServesWebClient => false;

    public bool MayGenerateToken => false;

    public SubscribedLogSink Log { get; } = new();
}

/// <summary>
/// Rider (Phase 11): the backend plugin starts the server with the token; the frontend shows the client in JCEF
/// loaded from the server itself, with <c>host=rider</c> in the page URL. Rider owns undo and save.
/// </summary>
internal sealed class RiderHostAdapter : IHostAdapter
{
    public HostKind Kind => HostKind.Rider;

    public bool ServesWebClient => true;

    public bool MayGenerateToken => false;

    public SubscribedLogSink Log { get; } = new();
}

/// <summary>
/// Visual Studio (Phase 12): like Rider, the extension starts the server with the token and its WebView2
/// loads the client from the server with <c>host=vs</c> in the page URL. Visual Studio owns undo and save.
/// </summary>
internal sealed class VisualStudioHostAdapter : IHostAdapter
{
    public HostKind Kind => HostKind.VisualStudio;

    public bool ServesWebClient => true;

    public bool MayGenerateToken => false;

    public SubscribedLogSink Log { get; } = new();
}

/// <summary>Creates host adapters.</summary>
internal static class HostAdapters
{
    /// <summary>Creates the adapter for a host, or explains why it is not available.</summary>
    public static (IHostAdapter? Adapter, string? Error) Create(HostKind kind) => kind switch
    {
        HostKind.Standalone => (new StandaloneHostAdapter(), null),

        HostKind.VSCode => (new VSCodeHostAdapter(), null),

        HostKind.Rider => (new RiderHostAdapter(), null),
        HostKind.VisualStudio => (new VisualStudioHostAdapter(), null),
        _ => (null, $"Unknown host {kind}."),
    };
}
