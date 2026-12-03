// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace WpfNT.Designer.Core.Hosting;

/// <summary>
/// Length-prefixed messages over a pair of streams (the host's stdin and stdout): <c>u32 jsonLength, json,
/// u32 binaryLength, binary</c>, little-endian. The binary part carries encoded frames.
/// </summary>
public sealed class HostChannel(Stream input, Stream output)
{
    /// <summary>The largest message part accepted (512 MB, more than an 8192² BGRA frame).</summary>
    public const int MaxPartSize = 512 * 1024 * 1024;

    private readonly SemaphoreSlim writeLock = new(1, 1);

    /// <summary>Writes a request.</summary>
    public Task WriteAsync(HostRequest request, CancellationToken cancellationToken = default) =>
        WriteAsync(request, HostJsonContext.Default.HostRequest, ReadOnlyMemory<byte>.Empty, cancellationToken);

    /// <summary>Writes a response with an optional binary part.</summary>
    public Task WriteAsync(HostResponse response, ReadOnlyMemory<byte> binary, CancellationToken cancellationToken = default) =>
        WriteAsync(response, HostJsonContext.Default.HostResponse, binary, cancellationToken);

    /// <summary>Reads a request, or null at the end of the stream.</summary>
    public async Task<HostRequest?> ReadRequestAsync(CancellationToken cancellationToken = default) =>
        (await ReadAsync(HostJsonContext.Default.HostRequest, cancellationToken))?.Message;

    /// <summary>Reads a response and its binary part, or null at the end of the stream.</summary>
    public async Task<(HostResponse Response, byte[] Binary)?> ReadResponseAsync(CancellationToken cancellationToken = default) =>
        await ReadAsync(HostJsonContext.Default.HostResponse, cancellationToken) is { } r ? (r.Message, r.Binary) : null;

    /// <summary>Serializes a project manifest.</summary>
    public static string Serialize(HostProjectManifest manifest) => JsonSerializer.Serialize(manifest, HostJsonContext.Default.HostProjectManifest);

    /// <summary>Deserializes a project manifest.</summary>
    public static HostProjectManifest? DeserializeManifest(string json) => JsonSerializer.Deserialize(json, HostJsonContext.Default.HostProjectManifest);

    private async Task WriteAsync<T>(T message, JsonTypeInfo<T> info, ReadOnlyMemory<byte> binary, CancellationToken cancellationToken)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(message, info);
        byte[] prefix = new byte[4];
        await writeLock.WaitAsync(cancellationToken);
        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(prefix, json.Length);
            await output.WriteAsync(prefix, cancellationToken);
            await output.WriteAsync(json, cancellationToken);
            BinaryPrimitives.WriteInt32LittleEndian(prefix, binary.Length);
            await output.WriteAsync(prefix, cancellationToken);
            if (binary.Length > 0)
            {
                await output.WriteAsync(binary, cancellationToken);
            }

            await output.FlushAsync(cancellationToken);
        }
        finally
        {
            writeLock.Release();
        }
    }

    private async Task<(T Message, byte[] Binary)?> ReadAsync<T>(JsonTypeInfo<T> info, CancellationToken cancellationToken)
    {
        byte[]? json = await ReadPartAsync(cancellationToken);
        if (json is null)
        {
            return null;
        }

        byte[] binary = await ReadPartAsync(cancellationToken) ?? throw new EndOfStreamException("The stream ended inside a message.");
        T message = JsonSerializer.Deserialize(json, info) ?? throw new InvalidDataException("Empty host message.");
        return (message, binary);
    }

    private async Task<byte[]?> ReadPartAsync(CancellationToken cancellationToken)
    {
        byte[] prefix = new byte[4];
        int read = await input.ReadAtLeastAsync(prefix, 4, throwOnEndOfStream: false, cancellationToken);
        if (read == 0)
        {
            return null;
        }

        if (read < 4)
        {
            throw new EndOfStreamException("The stream ended inside a length prefix.");
        }

        int length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (length is < 0 or > MaxPartSize)
        {
            throw new InvalidDataException($"Invalid host message part length {length}.");
        }

        byte[] part = new byte[length];
        await input.ReadExactlyAsync(part, cancellationToken);
        return part;
    }
}
