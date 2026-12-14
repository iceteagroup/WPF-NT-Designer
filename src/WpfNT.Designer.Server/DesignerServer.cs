// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Protocol;
using WpfNT.Designer.Protocol.Messages;
using WpfNT.Designer.Server.Documents;
using WpfNT.Designer.Server.Hosting;
using WpfNT.Designer.Server.Logging;
using WpfNT.Designer.Server.Mcp;
using WpfNT.Designer.Server.Rpc;
using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server;

/// <summary>
/// The HTTP/WebSocket front of the designer server. Binds to 127.0.0.1 only, accepts requests only for the
/// 127.0.0.1 and localhost host names (DNS rebinding), and upgrades <c>/ws</c> only with the session token.
/// </summary>
internal sealed class DesignerServer : IAsyncDisposable
{
    private const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'";

    private readonly WebApplication app;
    private readonly byte[] tokenBytes;
    private readonly ServerOptions options;

    private DesignerServer(WebApplication app, string token, IHostAdapter host, ServerOptions options)
    {
        this.app = app;
        this.options = options;
        Token = token;
        Host = host;
        tokenBytes = Encoding.UTF8.GetBytes(token);
        Documents.Settings.Update(new DesignerOptionsParams
        {
            SnapToGrid = options.Designer.SnapToGrid,
            SnapToSnapLines = options.Designer.SnapToSnapLines,
            ShowGrid = options.Designer.ShowGrid,
            GridSize = options.Designer.GridSize,
        });
        string settingsDir = options.SettingsDir ?? Editing.ToolboxSettings.DefaultDirectory();
        var preferences = new Editing.ArtboardPreferences(settingsDir, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger<Editing.ArtboardPreferences>());
        ServerInformation = new ServerInfo(Version, new Editing.ToolboxSettings(settingsDir, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger<Editing.ToolboxSettings>()), preferences, options.HostRequestTimeout, options.DispatchHook, options.ProjectReloadHook, host);
        Hosts = new SurfaceHostManager(options.Project, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger<SurfaceHostManager>())
        {
            // Disable project code (Phase 16p) is kept per project: a server that starts on a project whose code was
            // disabled does not run it.
            ProjectCodeDisabled = options.Project is { } project && preferences.ProjectCodeDisabled(project),
        };
        Hosts.InitializeEffects(preferences.EffectsEnabled);
        Hosts.ReadApplicationBuffer = ReadApplicationBufferAsync;

        // The MCP endpoint's designer session: the same session class as a designer page, over an in-memory socket.
        Bridge = new DesignerBridge(
            Documents,
            Hosts,
            (socket, cancellationToken) => new DesignerSession(socket, ServerInformation, Hosts, Documents, allowCompression: false, LoggerFactory.CreateLogger<DesignerSession>()) { IsAgent = true }.RunAsync(cancellationToken),
            LoggerFactory.CreateLogger<DesignerBridge>())
        {
            AllowHeadless = options.McpHeadless,
        };
    }

    // App.xaml's buffer through the IDE host of an open document (host/readFile; Phase 16h), for the restart after
    // a rebuild: not through a document that waits for its IDE meanwhile. Null when no IDE host edits files, App.xaml is
    // not open there, or it does not answer (the file is read then).
    private async Task<string?> ReadApplicationBufferAsync(string path, CancellationToken cancellationToken)
    {
        foreach (WpfNT.Designer.Server.Documents.SurfaceDocument document in Documents.Documents())
        {
            if (document.HostWait is not null || document.Clients.FirstOrDefault(c => c.EditsFiles) is not { } host)
            {
                continue;
            }

            try
            {
                System.Text.Json.JsonElement result = await host.RequestAsync(
                    "host/readFile",
                    System.Text.Json.JsonSerializer.SerializeToElement(new Protocol.Messages.HostReadFileParams { Path = path }, Protocol.ProtocolJsonContext.Default.HostReadFileParams),
                    cancellationToken);
                return System.Text.Json.JsonSerializer.Deserialize(result, Protocol.ProtocolJsonContext.Default.HostReadFileResult)?.Text;
            }
            catch (Exception e) when (e is WpfNT.Designer.Server.Documents.HostRequestException or System.Text.Json.JsonException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>Gets what the MCP tools do (Phase 14); served only with <c>--mcp</c>.</summary>
    public DesignerBridge Bridge { get; }

    /// <summary>The path of the MCP endpoint (Streamable HTTP).</summary>
    public const string McpPath = "/mcp";

    /// <summary>Gets the surface host (the process that loads project code and renders every surface).</summary>
    public SurfaceHostManager Hosts { get; }

    /// <summary>Gets the documents open in all sessions.</summary>
    public DocumentRegistry Documents { get; } = new();

    /// <summary>Gets the session token.</summary>
    public string Token { get; }

    /// <summary>Gets the host adapter.</summary>
    public IHostAdapter Host { get; }

    /// <summary>Gets the bound port, after <see cref="StartAsync"/>.</summary>
    public int Port { get; private set; }

    /// <summary>Gets the URL of the web client with the token, in standalone mode.</summary>
    public string? ClientUrl => !Host.ServesWebClient
        ? null
        : $"http://127.0.0.1:{Port}/?{ProtocolInfo.TokenQueryParameter}={Uri.EscapeDataString(Token)}"
            + (options.File is { } file ? $"&file={Uri.EscapeDataString(file)}" : string.Empty);

    /// <summary>Gets the application's lifetime.</summary>
    public IHostApplicationLifetime Lifetime => app.Lifetime;

    /// <summary>Gets a logger factory for the rest of the server.</summary>
    public ILoggerFactory LoggerFactory => app.Services.GetRequiredService<ILoggerFactory>();

    /// <summary>Creates the server; the token comes from the host, or is generated in standalone mode.</summary>
    public static (DesignerServer? Server, string? Error) Create(ServerOptions options, IHostAdapter host, string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            if (!host.MayGenerateToken)
            {
                return (null, "WPFNT_DESIGNER_TOKEN is not set: the host must pass the session token.");
            }

            token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
        else if (token.Length < 16)
        {
            return (null, "WPFNT_DESIGNER_TOKEN must be at least 16 characters.");
        }

        string? clientDir = null;
        if (host.ServesWebClient)
        {
            clientDir = options.ClientDir ?? Path.Combine(AppContext.BaseDirectory, "wwwroot");
            if (!File.Exists(Path.Combine(clientDir, "index.html")))
            {
                return (null, $"The web client was not found in '{clientDir}'. Build it with 'npm ci && npm run build' in shared/, then rebuild the server, or pass --client-dir.");
            }
        }

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            WebRootPath = clientDir,
        });
        ConfigureLogging(builder.Logging, options, host);
        builder.WebHost.UseKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, options.Port);
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 1024 * 1024;
        });

        DesignerServer? created = null;
        if (options.Mcp)
        {
            // MCP (Phase 14): Streamable HTTP, stateless (the endpoint keeps no per-client state), tools only.
            builder.Services.AddSingleton(_ => created!.Bridge);
            builder.Services
                .AddMcpServer(o =>
                {
                    o.ServerInfo = new ModelContextProtocol.Protocol.Implementation { Name = "wpf-nt-designer", Version = Version };
                    o.ServerInstructions = Mcp.DesignerTools.Instructions;
                })
                .WithHttpTransport(o => o.Stateless = true)
                .WithTools<DesignerTools>();
        }

        WebApplication app = builder.Build();
        var server = new DesignerServer(app, token, host, options);
        created = server;
        server.Configure(clientDir);
        return (server, null);
    }

    /// <summary>Starts listening and reads the bound port.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await Hosts.StartAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        Port = new Uri(address).Port;
        if (options.Mcp && options.McpDiscoveryRoot is { } root)
        {
            DateTimeOffset startedAt = DateTimeOffset.UtcNow;
            string? folder = options.Project is { } project ? Path.GetDirectoryName(project)
                : options.File is { } file && !file.StartsWith("sample:", StringComparison.Ordinal) ? Path.GetDirectoryName(Path.GetFullPath(file))
                : null;
            Discovery = new Mcp.McpDiscoveryFile(
                root,
                Documents,
                () => new McpLauncher.ServerEntry(
                    Environment.ProcessId,
                    new Uri($"http://127.0.0.1:{Port}{McpPath}"),
                    Token,
                    Version,
                    Host.Kind.ToString().ToLowerInvariant(),
                    options.Project,
                    folder,
                    startedAt,
                    Mcp.McpDiscoveryFile.LastActive(Documents)),
                LoggerFactory.CreateLogger<Mcp.McpDiscoveryFile>());
            Discovery.Start();
        }
    }

    /// <summary>Gets the MCP endpoint's discovery file (null without one).</summary>
    internal Mcp.McpDiscoveryFile? Discovery { get; private set; }

    /// <summary>Waits until the server is asked to stop (Ctrl+C, SIGTERM, <see cref="StopAsync"/>).</summary>
    public Task WaitForShutdownAsync() => app.WaitForShutdownAsync();

    /// <summary>Stops the server.</summary>
    public Task StopAsync()
    {
        Discovery?.Dispose();
        return app.StopAsync();
    }

    public async ValueTask DisposeAsync()
    {
        Discovery?.Dispose();
        await Bridge.DisposeAsync();
        await app.DisposeAsync();
        await Hosts.DisposeAsync();
    }

    private static void ConfigureLogging(ILoggingBuilder logging, ServerOptions options, IHostAdapter host)
    {
        logging.ClearProviders();
        logging.SetMinimumLevel(options.LogLevel);

        // ASP.NET Core's own logs only from debug level on: they are noisy and the designer's logs say what matters.
        if (options.LogLevel > LogLevel.Debug)
        {
            logging.AddFilter("Microsoft", LogLevel.Warning);
        }

        // stdout is reserved for the startup JSON line; all logs go to stderr.
        logging.AddSimpleConsole(c => c.SingleLine = true);
        logging.Services.Configure<Microsoft.Extensions.Logging.Console.ConsoleLoggerOptions>(c => c.LogToStandardErrorThreshold = LogLevel.Trace);
        if (options.LogPath is { } path)
        {
            logging.AddProvider(new FileLoggerProvider(path));
        }

        // The IDE's output window (Phase 16r): the connections that sent log/subscribe.
        logging.AddProvider(new LogSinkProvider(host.Log));
    }

    private void Configure(string? clientDir)
    {
        app.Use(async (context, next) =>
        {
            // Only loopback host names: protects against DNS rebinding from web pages.
            string hostName = context.Request.Host.Host;
            if (hostName is not ("127.0.0.1" or "localhost"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            context.Response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers.CacheControl = "no-store";
            await next(context);
        });

        if (options.Mcp)
        {
            // The same host token as the WebSocket, as a Bearer header (MCP clients send headers, not query strings).
            app.Use(async (context, next) =>
            {
                if (context.Request.Path.StartsWithSegments(McpPath))
                {
                    string header = context.Request.Headers.Authorization.ToString();
                    byte[] given = Encoding.UTF8.GetBytes(header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..].Trim() : string.Empty);
                    if (!CryptographicOperations.FixedTimeEquals(given, tokenBytes))
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        context.Response.Headers.WWWAuthenticate = "Bearer";
                        return;
                    }
                }

                await next(context);
            });
            app.MapMcp(McpPath);
        }

        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
        app.Map(ProtocolInfo.WebSocketPath, HandleWebSocketAsync);

        if (clientDir is not null)
        {
            var files = new PhysicalFileProvider(clientDir);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        }
    }

    private async Task HandleWebSocketAsync(HttpContext context)
    {
        string? token = context.Request.Query[ProtocolInfo.TokenQueryParameter];
        if (token is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), tokenBytes))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using System.Net.WebSockets.WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        var session = new DesignerSession(socket, ServerInformation, Hosts, Documents, options.FrameCompression, LoggerFactory.CreateLogger<DesignerSession>());
        await session.RunAsync(app.Lifetime.ApplicationStopping);
    }

    private static string Version { get; } =
        typeof(DesignerServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    private ServerInfo ServerInformation { get; }
}
