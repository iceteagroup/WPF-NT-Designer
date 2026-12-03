// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Protocol.JsonRpc;

/// <summary>JSON-RPC 2.0 error codes, standard and designer-specific (-32000 to -32099).</summary>
public static class RpcErrorCodes
{
    /// <summary>Invalid JSON.</summary>
    public const int ParseError = -32700;

    /// <summary>The JSON is not a valid JSON-RPC 2.0 message (batches are not supported).</summary>
    public const int InvalidRequest = -32600;

    /// <summary>The method does not exist or is not implemented by this server.</summary>
    public const int MethodNotFound = -32601;

    /// <summary>The parameters do not match the method's contract.</summary>
    public const int InvalidParams = -32602;

    /// <summary>The server failed while handling the request.</summary>
    public const int InternalError = -32603;

    /// <summary>The client's protocol version differs from the server's.</summary>
    public const int ProtocolVersionMismatch = -32001;

    /// <summary>A request other than <c>session/initialize</c> arrived before the session was initialized.</summary>
    public const int NotInitialized = -32002;

    /// <summary><c>session/initialize</c> arrived twice on one connection.</summary>
    public const int AlreadyInitialized = -32003;

    /// <summary>The request names a document that is not open in this session.</summary>
    public const int DocumentNotFound = -32004;

    /// <summary>The document could not be opened.</summary>
    public const int DocumentOpenFailed = -32005;

    /// <summary>
    /// The request would replace something the user wrote and needs a confirmation (Phase 16r): the client asks, then
    /// sends it again with the confirming flag (<c>component/add</c>'s <c>replaceContent</c>).
    /// </summary>
    public const int ConfirmationRequired = -32006;
}
