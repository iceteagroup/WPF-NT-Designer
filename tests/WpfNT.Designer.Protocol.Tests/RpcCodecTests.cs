// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;
using System.Text.Json;
using WpfNT.Designer.Protocol.JsonRpc;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Protocol.Tests;

public sealed class RpcCodecTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static JsonElement InitializeParamsJson() => JsonSerializer.SerializeToElement(
        new InitializeParams { ProtocolVersion = ProtocolInfo.Version, Dpr = 2, Theme = ThemeKind.Dark, Host = HostKind.Standalone },
        ProtocolJsonContext.Default.InitializeParams);

    [Fact]
    public void GoldenMessages()
    {
        // The TypeScript encoder must produce the same bytes (shared/protocol-ts/test/jsonrpc.test.ts).
        Golden.Check("jsonrpc/request.json", RpcCodec.WriteRequest(7, "session/initialize", InitializeParamsJson()));
        Golden.Check("jsonrpc/notification.json", RpcCodec.WriteNotification("frame/ack", Json("""{"documentId":1,"seq":42}""")));
        Golden.Check("jsonrpc/result.json", RpcCodec.WriteResult(Json("7"), Json("""{"protocolVersion":1,"serverVersion":"1.0.0","sessionId":"s1"}""")));
        Golden.Check("jsonrpc/error.json", RpcCodec.WriteError(Json("7"), new RpcError { Code = RpcErrorCodes.ProtocolVersionMismatch, Message = "Protocol version mismatch." }));
        Golden.Check("jsonrpc/error-null-id.json", RpcCodec.WriteError(null, new RpcError { Code = RpcErrorCodes.ParseError, Message = "The message is not valid JSON.", Data = Json("""{"offset":3}""") }));
    }

    [Fact]
    public void ParsesRequest()
    {
        var request = Assert.IsType<RpcRequest>(RpcCodec.Parse(RpcCodec.WriteRequest(7, "session/initialize", InitializeParamsJson())));
        Assert.Equal(7, request.Id.GetInt32());
        Assert.Equal("session/initialize", request.Method);
        Assert.Equal("dark", request.Params!.Value.GetProperty("theme").GetString());
    }

    [Fact]
    public void ParsesStringIdAndNotification()
    {
        var request = Assert.IsType<RpcRequest>(RpcCodec.Parse("""{"jsonrpc":"2.0","id":"a","method":"undo","params":{"documentId":1}}"""u8));
        Assert.Equal("a", request.Id.GetString());
        var notification = Assert.IsType<RpcNotification>(RpcCodec.Parse("""{"jsonrpc":"2.0","method":"frame/ack"}"""u8));
        Assert.Null(notification.Params);
    }

    [Fact]
    public void ParsesResultAndError()
    {
        var ok = Assert.IsType<RpcResponse>(RpcCodec.Parse("""{"jsonrpc":"2.0","id":3,"result":{}}"""u8));
        Assert.Null(ok.Error);
        var failed = Assert.IsType<RpcResponse>(RpcCodec.Parse("""{"jsonrpc":"2.0","id":3,"error":{"code":-32601,"message":"no"}}"""u8));
        Assert.Equal(RpcErrorCodes.MethodNotFound, failed.Error!.Code);
    }

    [Theory]
    [InlineData("not json", RpcErrorCodes.ParseError)]
    [InlineData("[]", RpcErrorCodes.InvalidRequest)]
    [InlineData("""{"id":1,"method":"undo"}""", RpcErrorCodes.InvalidRequest)]
    [InlineData("""{"jsonrpc":"1.0","id":1,"method":"undo"}""", RpcErrorCodes.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":{},"method":"undo"}""", RpcErrorCodes.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":""}""", RpcErrorCodes.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"undo","params":5}""", RpcErrorCodes.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":1}""", RpcErrorCodes.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"result":{},"error":{"code":1,"message":"x"}}""", RpcErrorCodes.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"error":{"code":"x","message":"x"}}""", RpcErrorCodes.InvalidRequest)]
    public void RejectsInvalidMessages(string text, int code)
    {
        var invalid = Assert.IsType<RpcInvalid>(RpcCodec.Parse(Encoding.UTF8.GetBytes(text)));
        Assert.Equal(code, invalid.Error.Code);
    }

    [Fact]
    public void InvalidMessageKeepsReadableId()
    {
        var invalid = Assert.IsType<RpcInvalid>(RpcCodec.Parse("""{"jsonrpc":"2.0","id":9,"method":7}"""u8));
        Assert.Equal(9, invalid.Id!.Value.GetInt32());
    }
}
