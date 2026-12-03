// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json.Serialization;

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>The IDE or environment hosting the web client.</summary>
public enum HostKind
{
    /// <summary>Visual Studio.</summary>
    [JsonStringEnumMemberName("vs")]
    VisualStudio,

    /// <summary>Visual Studio Code.</summary>
    [JsonStringEnumMemberName("vscode")]
    VSCode,

    /// <summary>JetBrains Rider.</summary>
    [JsonStringEnumMemberName("rider")]
    Rider,

    /// <summary>A browser opened by the server itself (development and tests).</summary>
    [JsonStringEnumMemberName("standalone")]
    Standalone,
}

/// <summary>The colour theme of the host.</summary>
public enum ThemeKind
{
    /// <summary>Light theme.</summary>
    [JsonStringEnumMemberName("light")]
    Light,

    /// <summary>Dark theme.</summary>
    [JsonStringEnumMemberName("dark")]
    Dark,

    /// <summary>High-contrast theme.</summary>
    [JsonStringEnumMemberName("highContrast")]
    HighContrast,
}

/// <summary>First request of every connection. Nothing else is accepted before it succeeds.</summary>
[RpcMethod("session/initialize", RpcMessageKind.Request, Result = typeof(InitializeResult))]
public sealed record InitializeParams
{
    /// <summary>Gets the client's protocol version; must equal <see cref="ProtocolInfo.Version"/>.</summary>
    public required int ProtocolVersion { get; init; }

    /// <summary>Gets the device pixel ratio of the client.</summary>
    public required double Dpr { get; init; }

    /// <summary>Gets the host theme.</summary>
    public required ThemeKind Theme { get; init; }

    /// <summary>Gets the host the client runs in.</summary>
    public required HostKind Host { get; init; }

    /// <summary>
    /// Gets a value indicating whether this connection edits the IDE's buffers of other files (Phase 16g): it answers
    /// <c>host/readFile</c> and <c>host/editFile</c>. Only an IDE host's own connection (the one that keeps the
    /// document's buffer in sync) sends it; the designer page and the tool windows do not.
    /// </summary>
    public bool? HostEditsFiles { get; init; }
}

/// <summary>Result of <c>session/initialize</c>.</summary>
public sealed record InitializeResult
{
    /// <summary>Gets the server's protocol version.</summary>
    public required int ProtocolVersion { get; init; }

    /// <summary>Gets the server's product version, for diagnostics.</summary>
    public required string ServerVersion { get; init; }

    /// <summary>Gets an identifier of this session, for logs.</summary>
    public required string SessionId { get; init; }
}
