using System.IO.Compression;
using Excise.Objects.Parsing;

namespace Excise.Objects.Filters;

/// <summary>
/// Stateless PDF stream filters that do not need document or image-stream context.
/// </summary>
internal static class BasicStreamFilters
{
    /// <summary>
    /// zlib-wrap + deflate, the one encode side of /FlateDecode. Used when a stream
    /// is rewritten (e.g. region-redacted image samples) and must be re-emitted
    /// compressed. The size-optimising callers (the optimizer, embedded font
    /// programs) pass <see cref="CompressionLevel.SmallestSize"/>.
    /// </summary>
    public static byte[] EncodeFlate(byte[] data, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var output = new System.IO.MemoryStream();
        using (var z = new ZLibStream(output, level, leaveOpen: true))
            z.Write(data, 0, data.Length);
        return output.ToArray();
    }

    // Every decoder below takes the #1408 / #2104 decode ceiling and refuses,
    // with StreamDecodeLimits' typed resource guard, the moment its output
    // would cross it. ASCIIHex can only halve its input; it is checked anyway
    // so that "every registry decoder is capped" needs no exceptions.

    public static byte[] DecodeAsciiHex(byte[] data, long maxDecodedBytes = StreamDecodeLimits.MaxDecompressedBytes)
    {
        var output = new List<byte>();
        int highNibble = -1;

        foreach (byte b in data)
        {
            if (b == '>')
                break;

            if (char.IsWhiteSpace((char)b))
                continue;

            int nibble = HexValue((char)b);
            if (nibble < 0)
                throw new PdfParseException($"Invalid hex digit in ASCIIHexDecode: {(char)b}");

            if (highNibble < 0)
            {
                highNibble = nibble;
            }
            else
            {
                StreamDecodeLimits.ThrowIfExceeded(output.Count + 1L, maxDecodedBytes);
                output.Add((byte)((highNibble << 4) | nibble));
                highNibble = -1;
            }
        }

        if (highNibble >= 0)
        {
            StreamDecodeLimits.ThrowIfExceeded(output.Count + 1L, maxDecodedBytes);
            output.Add((byte)(highNibble << 4));
        }

        return output.ToArray();
    }

    public static byte[] DecodeAscii85(byte[] data, long maxDecodedBytes = StreamDecodeLimits.MaxDecompressedBytes)
    {
        var output = new List<byte>();
        var group = new List<int>();

        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];

            if (char.IsWhiteSpace((char)b))
                continue;

            if (b == '~' && i + 1 < data.Length && data[i + 1] == '>')
                break;

            if (b == 'z')
            {
                if (group.Count > 0)
                    throw new PdfParseException("Invalid 'z' in ASCII85 group");

                // 'z' is the one 1:4 expansion in ASCII85.
                StreamDecodeLimits.ThrowIfExceeded(output.Count + 4L, maxDecodedBytes);
                output.AddRange(new byte[4]);
                continue;
            }

            if (b < 33 || b > 117)
                throw new PdfParseException($"Invalid character in ASCII85: {(char)b}");

            group.Add(b - 33);

            if (group.Count == 5)
            {
                StreamDecodeLimits.ThrowIfExceeded(output.Count + 4L, maxDecodedBytes);
                DecodeAscii85Group(group, output, 4);
                group.Clear();
            }
        }

        if (group.Count > 0)
        {
            int originalCount = group.Count;
            while (group.Count < 5)
                group.Add(84);

            int outBytes = originalCount - 1;
            if (outBytes > 0)
                DecodeAscii85Group(group, output, outBytes);
        }

        return output.ToArray();
    }

    public static byte[] DecodeRunLength(byte[] data, long maxDecodedBytes = StreamDecodeLimits.MaxDecompressedBytes)
    {
        var output = new List<byte>();
        int i = 0;

        while (i < data.Length)
        {
            int length = data[i++];

            if (length == 128)
                break;

            if (length < 128)
            {
                int count = length + 1;
                StreamDecodeLimits.ThrowIfExceeded(output.Count + (long)Math.Min(count, data.Length - i), maxDecodedBytes);
                for (int j = 0; j < count && i < data.Length; j++)
                    output.Add(data[i++]);
            }
            else
            {
                int count = 257 - length;
                if (i < data.Length)
                {
                    // A two-byte run expands to 128 bytes: RunLength's bomb ratio.
                    StreamDecodeLimits.ThrowIfExceeded(output.Count + (long)count, maxDecodedBytes);
                    byte b = data[i++];
                    for (int j = 0; j < count; j++)
                        output.Add(b);
                }
            }
        }

        return output.ToArray();
    }

    public static byte[] DecodeBrotli(byte[] data, long maxDecodedBytes = StreamDecodeLimits.MaxDecompressedBytes)
    {
        using var input = new MemoryStream(data);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress, leaveOpen: false);
        using var output = new MemoryStream();
        // Brotli outruns Flate as a bomb (a few bytes can declare megabytes of
        // repeats), so read in chunks and refuse BEFORE a chunk crosses the
        // ceiling, never after CopyTo has already materialised it (#2104).
        var buffer = new byte[81920];
        int read;
        while ((read = brotli.Read(buffer, 0, buffer.Length)) > 0)
        {
            StreamDecodeLimits.ThrowIfExceeded(output.Length + read, maxDecodedBytes);
            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static void DecodeAscii85Group(List<int> group, List<byte> output, int numBytes)
    {
        long value = 0;
        for (int i = 0; i < 5; i++)
            value = value * 85 + group[i];

        var bytes = new byte[4];
        for (int i = 3; i >= 0; i--)
        {
            bytes[i] = (byte)(value & 0xFF);
            value >>= 8;
        }

        output.AddRange(bytes.Take(numBytes));
    }

    private static int HexValue(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        return -1;
    }
}
