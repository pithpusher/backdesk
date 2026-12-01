using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Backdesk.Core;

/// <summary>Minimal PNG encoder for 32-bit BGRA top-down pixel buffers (stored as RGB).</summary>
public static class Png
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] Encode(ReadOnlySpan<byte> bgra, int width, int height)
    {
        var raw = new byte[height * (1 + width * 3)];
        var o = 0;
        for (var y = 0; y < height; y++)
        {
            raw[o++] = 0; // filter: none
            var row = bgra.Slice(y * width * 4, width * 4);
            for (var x = 0; x < width; x++)
            {
                raw[o++] = row[x * 4 + 2];
                raw[o++] = row[x * 4 + 1];
                raw[o++] = row[x * 4];
            }
        }

        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 2; // colour type RGB
        Chunk(ms, "IHDR", ihdr);
        using (var z = new MemoryStream())
        {
            using (var zs = new ZLibStream(z, CompressionLevel.Fastest, leaveOpen: true))
            {
                zs.Write(raw);
            }

            Chunk(ms, "IDAT", z.ToArray());
        }

        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var typed = new byte[4 + data.Length];
        for (var i = 0; i < 4; i++)
        {
            typed[i] = (byte)type[i];
        }

        data.CopyTo(typed, 4);
        s.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(len, Crc(typed));
        s.Write(len);
    }

    private static uint Crc(byte[] data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        }

        return c ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (var n = 0u; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            t[n] = c;
        }

        return t;
    }
}

public sealed record FrameStats(double NonBlackFraction, int DistinctColors, bool IsBlack);

/// <summary>Black-frame detection and pixel hashing for BGRA buffers.</summary>
public static class FrameAnalysis
{
    public const double MinNonBlack = 0.01;
    public const int MinDistinctColors = 16;

    public static FrameStats Analyze(ReadOnlySpan<byte> bgra, int width, int height)
    {
        var pixels = width * height;
        if (pixels <= 0)
        {
            return new FrameStats(0, 0, true);
        }

        var step = Math.Max(1, pixels / 20000);
        var sampled = 0;
        var nonBlack = 0;
        var colors = new HashSet<int>();
        for (var i = 0; i < pixels; i += step)
        {
            var p = i * 4;
            var rgb = bgra[p] | (bgra[p + 1] << 8) | (bgra[p + 2] << 16);
            sampled++;
            if (rgb != 0)
            {
                nonBlack++;
            }

            if (colors.Count < 4096)
            {
                colors.Add(rgb);
            }
        }

        var fraction = Math.Round((double)nonBlack / sampled, 4);
        return new FrameStats(fraction, colors.Count, fraction < MinNonBlack && colors.Count < MinDistinctColors);
    }

    public static string Hash(ReadOnlySpan<byte> bgra) => Convert.ToHexStringLower(SHA256.HashData(bgra));
}
