// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Protocol;

/// <summary>Version and constants of the designer protocol.</summary>
public static class ProtocolInfo
{
    /// <summary>
    /// The protocol version exchanged in <c>session/initialize</c>. Client and server must match exactly; a mismatch
    /// is a hard error (<see cref="JsonRpc.RpcErrorCodes.ProtocolVersionMismatch"/>).
    /// </summary>
    public const int Version = 1;

    /// <summary>The path of the WebSocket endpoint on the server.</summary>
    public const string WebSocketPath = "/ws";

    /// <summary>The query parameter that carries the session token on the WebSocket URL.</summary>
    public const string TokenQueryParameter = "token";
}
