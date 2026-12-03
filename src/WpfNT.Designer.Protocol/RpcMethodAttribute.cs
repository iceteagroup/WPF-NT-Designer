// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Protocol;

/// <summary>Who sends a protocol message and whether it expects a response.</summary>
public enum RpcMessageKind
{
    /// <summary>Client-to-server request; the server answers with <see cref="RpcMethodAttribute.Result"/>.</summary>
    Request,

    /// <summary>Client-to-server notification (no response).</summary>
    ClientNotification,

    /// <summary>Server-to-client notification (no response).</summary>
    ServerNotification,

    /// <summary>
    /// Server-to-client request (Phase 16g): sent only to a client that declared it can answer (an IDE host's own
    /// connection, <c>hostEditsFiles</c>); the client answers with <see cref="RpcMethodAttribute.Result"/>.
    /// </summary>
    ServerRequest,
}

/// <summary>
/// Marks the parameters type of a protocol method. This is the single definition of every message: the server's
/// dispatcher, the TypeScript generator (tools/WpfNT.Designer.ProtocolTsGen) and the tests all read it.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RpcMethodAttribute(string name, RpcMessageKind kind) : Attribute
{
    /// <summary>Gets the JSON-RPC method name, for example <c>session/initialize</c>.</summary>
    public string Name { get; } = name;

    /// <summary>Gets the message kind.</summary>
    public RpcMessageKind Kind { get; } = kind;

    /// <summary>Gets or sets the result type of a <see cref="RpcMessageKind.Request"/> or <see cref="RpcMessageKind.ServerRequest"/>.</summary>
    public Type? Result { get; init; }
}
