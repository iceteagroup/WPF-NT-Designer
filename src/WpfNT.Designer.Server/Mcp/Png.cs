// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Buffers.Binary;
using System.IO.Compression;

namespace WpfNT.Designer.Server.Mcp;

/// <summary>
/// A minimal PNG encoder for <c>wpf_render</c> (Phase 14): 8-bit RGBA, no filtering, zlib-compressed. The designer
/// may not use System.Drawing, and this is all the endpoint needs.
/// </summary>
internal static class Png
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>Encodes premultiplied BGRA pixels (the renderer's format) as an RGBA PNG.</summary>
    public static byte[] FromPremultipliedBgra(ReadOnlySpan<byte> bgra, int width, int height)
    {
        using var raw = new MemoryStream((width * 4 + 1) * height);
        byte[] row = new byte[(width * 4) + 1];
        for (int y = 0; y < height; y++)
        {
            row[0] = 0; // filter: none
            ReadOnlySpan<byte> source = bgra.Slice(y * width * 4, width * 4);
            for (int x = 0; x < width; x++)
            {
                byte b = source[x * 4];
                byte g = source[(x * 4) + 1];
                byte r = source[(x * 4) + 2];
                byte a = source[(x * 4) + 3];
                if (a is > 0 and < 255)
                {
                    r = (byte)Math.Min(255, r * 255 / a);
                    g = (byte)Math.Min(255, g * 255 / a);
                    b = (byte)Math.Min(255, b * 255 / a);
                }

                row[1 + (x * 4)] = r;
                row[2 + (x * 4)] = g;
                row[3 + (x * 4)] = b;
                row[4 + (x * 4)] = a;
            }

            raw.Write(row);
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            raw.Position = 0;
            raw.CopyTo(zlib);
        }

        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; // bit depth
        header[9] = 6; // RGBA
        Chunk(png, "IHDR"u8, header);
        Chunk(png, "IDAT"u8, compressed.ToArray());
        Chunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void Chunk(Stream png, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        png.Write(length);
        png.Write(type);
        png.Write(data);
        uint crc = Crc(Crc(0xFFFFFFFF, type), data) ^ 0xFFFFFFFF;
        Span<byte> tail = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(tail, crc);
        png.Write(tail);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte d in data)
        {
            crc = CrcTable[(crc ^ d) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
