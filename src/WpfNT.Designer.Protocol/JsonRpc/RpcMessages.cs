// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Protocol.JsonRpc;

/// <summary>A JSON-RPC error object.</summary>
public sealed record RpcError
{
    /// <summary>Gets the error code (<see cref="RpcErrorCodes"/>).</summary>
    public required int Code { get; init; }

    /// <summary>Gets a message for people.</summary>
    public required string Message { get; init; }

    /// <summary>Gets additional data, if any.</summary>
    public JsonElement? Data { get; init; }
}

/// <summary>A parsed incoming JSON-RPC message.</summary>
public abstract record RpcIncoming;

/// <summary>A request: has an id and expects a response.</summary>
/// <param name="Id">The request id (number or string).</param>
/// <param name="Method">The method name.</param>
/// <param name="Params">The parameters, if any.</param>
public sealed record RpcRequest(JsonElement Id, string Method, JsonElement? Params) : RpcIncoming;

/// <summary>A notification: no id, no response.</summary>
/// <param name="Method">The method name.</param>
/// <param name="Params">The parameters, if any.</param>
public sealed record RpcNotification(string Method, JsonElement? Params) : RpcIncoming;

/// <summary>A response to a request this side sent.</summary>
/// <param name="Id">The id of the request.</param>
/// <param name="Result">The result, on success.</param>
/// <param name="Error">The error, on failure.</param>
public sealed record RpcResponse(JsonElement Id, JsonElement? Result, RpcError? Error) : RpcIncoming;

/// <summary>A message that could not be understood; answer with <see cref="Error"/> (if <see cref="Id"/> is known).</summary>
/// <param name="Id">The id, when one could be read.</param>
/// <param name="Error">The error to report.</param>
public sealed record RpcInvalid(JsonElement? Id, RpcError Error) : RpcIncoming;
