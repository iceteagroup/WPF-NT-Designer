// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Buffers;
using System.Text.Json;

namespace WpfNT.Designer.Protocol.JsonRpc;

/// <summary>
/// Reads and writes JSON-RPC 2.0 messages (text WebSocket messages). Members are always written in the order
/// <c>jsonrpc, id, method, params, result, error</c>, so both sides of the protocol produce identical bytes.
/// </summary>
public static class RpcCodec
{
    private const string Version = "2.0";

    /// <summary>Parses one message. Never throws for bad input: problems come back as <see cref="RpcInvalid"/>.</summary>
    /// <param name="utf8">The UTF-8 message text.</param>
    /// <returns>The parsed message.</returns>
    public static RpcIncoming Parse(ReadOnlySpan<byte> utf8)
    {
        JsonDocument document;
        try
        {
            var reader = new Utf8JsonReader(utf8);
            document = JsonDocument.ParseValue(ref reader);
        }
        catch (JsonException)
        {
            return Invalid(null, RpcErrorCodes.ParseError, "The message is not valid JSON.");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Invalid(null, RpcErrorCodes.InvalidRequest, "A JSON-RPC message must be an object (batches are not supported).");
            }

            JsonElement? id = null;
            if (root.TryGetProperty("id", out JsonElement idElement))
            {
                if (idElement.ValueKind is not (JsonValueKind.Number or JsonValueKind.String or JsonValueKind.Null))
                {
                    return Invalid(null, RpcErrorCodes.InvalidRequest, "The id must be a number, a string or null.");
                }

                id = idElement.Clone();
            }

            if (!root.TryGetProperty("jsonrpc", out JsonElement version) || version.ValueKind != JsonValueKind.String || version.GetString() != Version)
            {
                return Invalid(id, RpcErrorCodes.InvalidRequest, "The jsonrpc member must be \"2.0\".");
            }

            if (root.TryGetProperty("method", out JsonElement method))
            {
                if (method.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(method.GetString()))
                {
                    return Invalid(id, RpcErrorCodes.InvalidRequest, "The method must be a non-empty string.");
                }

                JsonElement? parameters = null;
                if (root.TryGetProperty("params", out JsonElement p))
                {
                    if (p.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                    {
                        return Invalid(id, RpcErrorCodes.InvalidRequest, "The params must be an object or an array.");
                    }

                    parameters = p.Clone();
                }

                return id is null
                    ? new RpcNotification(method.GetString()!, parameters)
                    : new RpcRequest(id.Value, method.GetString()!, parameters);
            }

            bool hasResult = root.TryGetProperty("result", out JsonElement result);
            bool hasError = root.TryGetProperty("error", out JsonElement error);
            if (id is null || hasResult == hasError)
            {
                return Invalid(id, RpcErrorCodes.InvalidRequest, "A response needs an id and exactly one of result and error.");
            }

            if (hasResult)
            {
                return new RpcResponse(id.Value, result.Clone(), null);
            }

            if (error.ValueKind != JsonValueKind.Object
                || !error.TryGetProperty("code", out JsonElement code) || code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out int codeValue)
                || !error.TryGetProperty("message", out JsonElement message) || message.ValueKind != JsonValueKind.String)
            {
                return Invalid(id, RpcErrorCodes.InvalidRequest, "The error must be an object with an integer code and a string message.");
            }

            JsonElement? data = error.TryGetProperty("data", out JsonElement d) ? d.Clone() : null;
            return new RpcResponse(id.Value, null, new RpcError { Code = codeValue, Message = message.GetString()!, Data = data });
        }
    }

    /// <summary>Writes a request.</summary>
    /// <param name="id">The request id.</param>
    /// <param name="method">The method.</param>
    /// <param name="parameters">The parameters, if any.</param>
    /// <returns>The UTF-8 message.</returns>
    public static byte[] WriteRequest(long id, string method, JsonElement? parameters) =>
        Write(w =>
        {
            w.WriteNumber("id", id);
            w.WriteString("method", method);
            WriteOptional(w, "params", parameters);
        });

    /// <summary>Writes a notification.</summary>
    /// <param name="method">The method.</param>
    /// <param name="parameters">The parameters, if any.</param>
    /// <returns>The UTF-8 message.</returns>
    public static byte[] WriteNotification(string method, JsonElement? parameters) =>
        Write(w =>
        {
            w.WriteString("method", method);
            WriteOptional(w, "params", parameters);
        });

    /// <summary>Writes a successful response.</summary>
    /// <param name="id">The id of the request.</param>
    /// <param name="result">The result.</param>
    /// <returns>The UTF-8 message.</returns>
    public static byte[] WriteResult(JsonElement id, JsonElement result) =>
        Write(w =>
        {
            w.WritePropertyName("id");
            id.WriteTo(w);
            w.WritePropertyName("result");
            result.WriteTo(w);
        });

    /// <summary>Writes an error response.</summary>
    /// <param name="id">The id of the request, or null when it could not be read.</param>
    /// <param name="error">The error.</param>
    /// <returns>The UTF-8 message.</returns>
    public static byte[] WriteError(JsonElement? id, RpcError error) =>
        Write(w =>
        {
            w.WritePropertyName("id");
            if (id is { } value)
            {
                value.WriteTo(w);
            }
            else
            {
                w.WriteNullValue();
            }

            w.WriteStartObject("error");
            w.WriteNumber("code", error.Code);
            w.WriteString("message", error.Message);
            WriteOptional(w, "data", error.Data);
            w.WriteEndObject();
        });

    private static RpcInvalid Invalid(JsonElement? id, int code, string message) =>
        new(id, new RpcError { Code = code, Message = message });

    private static void WriteOptional(Utf8JsonWriter writer, string name, JsonElement? value)
    {
        if (value is { } element)
        {
            writer.WritePropertyName(name);
            element.WriteTo(writer);
        }
    }

    private static byte[] Write(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", Version);
            body(writer);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
