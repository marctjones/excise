using System.Buffers.Binary;
using System.Text;

namespace Excise.Core.Fonts;

/// <summary>
/// The eexec encryption of a Type 1 font program (Adobe Type 1 Font Format
/// §7): the private section after <c>currentfile eexec</c>, and the charstrings
/// inside it. One implementation for the renderer and the font-glyph scrub (#2167).
/// </summary>
internal static class Type1Eexec
{
    public const int EexecSeed = 55665;
    public const int CharStringSeed = 4330;
    private const int C1 = 52845;
    private const int C2 = 22719;

    /// <summary>How the encrypted section is stored.</summary>
    public enum Framing { Binary, Hex, Pfb }

    /// <summary>
    /// The private section decrypted, without its four leading random bytes,
    /// read as far as the program goes; null when the program has no eexec
    /// section. Tolerant: for reading glyph names, not for editing.
    /// </summary>
    public static byte[]? DecryptPrivate(byte[] fontBytes)
    {
        var start = EncryptedStart(fontBytes);
        if (start < 0)
            return null;

        var encrypted = TryReadPfbBinarySegments(fontBytes, start)
            ?? (LooksLikeAsciiHex(fontBytes, start)
                ? ReadAsciiHex(fontBytes, start, out _)
                : fontBytes[start..]);
        if (encrypted.Length <= 4)
            return null;

        var plain = Decrypt(encrypted, EexecSeed);
        return plain.Length > 4 ? plain[4..] : Array.Empty<byte>();
    }

    /// <summary>The offset of the first encrypted byte: after <c>eexec</c> and its white space; -1 when absent.</summary>
    public static int EncryptedStart(byte[] fontBytes)
    {
        var eexec = fontBytes.AsSpan().IndexOf("eexec"u8);
        if (eexec < 0)
            return -1;
        var start = eexec + "eexec".Length;
        while (start < fontBytes.Length && IsAsciiWhite(fontBytes[start]))
            start++;
        return start < fontBytes.Length ? start : -1;
    }

    public static byte[] Decrypt(ReadOnlySpan<byte> encrypted, int seed)
    {
        var r = seed;
        var plain = new byte[encrypted.Length];
        for (var i = 0; i < encrypted.Length; i++)
        {
            var cipher = encrypted[i];
            plain[i] = (byte)(cipher ^ (r >> 8));
            r = ((cipher + r) * C1 + C2) & 0xffff;
        }
        return plain;
    }

    public static byte[] Encrypt(ReadOnlySpan<byte> plain, int seed)
    {
        var r = seed;
        var cipher = new byte[plain.Length];
        for (var i = 0; i < plain.Length; i++)
        {
            var c = (byte)(plain[i] ^ (r >> 8));
            cipher[i] = c;
            r = ((c + r) * C1 + C2) & 0xffff;
        }
        return cipher;
    }

    /// <summary>
    /// A /FontFile stored as PFB (issue14462, #2180) frames its eexec section in
    /// binary segments: 0x80 0x02, a little-endian uint32 length, the data, and
    /// possibly more 0x80 0x02 segments. Decrypting from the header instead of
    /// the data garbles every CharStrings name. Null when not PFB-framed.
    /// </summary>
    public static byte[]? TryReadPfbBinarySegments(byte[] data, int start)
    {
        if (start + 6 > data.Length || data[start] != 0x80 || data[start + 1] != 0x02)
            return null;

        using var collected = new MemoryStream();
        var p = start;
        while (p + 6 <= data.Length && data[p] == 0x80 && data[p + 1] == 0x02)
        {
            long length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p + 2, 4));
            p += 6;
            // Untrusted input: clamp a length that runs past the stream.
            var take = (int)Math.Min(length, data.Length - p);
            collected.Write(data, p, take);
            p += take;
        }

        return collected.ToArray();
    }

    public static bool LooksLikeAsciiHex(byte[] data, int start)
    {
        var significant = 0;
        var hex = 0;
        for (var i = start; i < data.Length && significant < 16; i++)
        {
            var b = data[i];
            if (IsAsciiWhite(b))
                continue;

            significant++;
            if (TryHexValue(b, out _))
                hex++;
        }

        return significant >= 8 && hex == significant;
    }

    /// <summary>The bytes of the hex digits from <paramref name="start"/>; <paramref name="end"/> is the first byte after them.</summary>
    public static byte[] ReadAsciiHex(byte[] data, int start, out int end)
    {
        var nibbles = new List<int>();
        end = start;
        for (var i = start; i < data.Length; i++)
        {
            var b = data[i];
            if (IsAsciiWhite(b))
                continue;
            if (!TryHexValue(b, out var value))
                break;
            nibbles.Add(value);
            end = i + 1;
        }

        if ((nibbles.Count & 1) == 1)
            nibbles.Add(0);

        var bytes = new byte[nibbles.Count / 2];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)((nibbles[i * 2] << 4) | nibbles[i * 2 + 1]);
        return bytes;
    }

    /// <summary><paramref name="bytes"/> as lines of 64 hex digits, each ending in a newline.</summary>
    public static byte[] ToAsciiHex(ReadOnlySpan<byte> bytes)
    {
        var text = new StringBuilder(bytes.Length * 2 + bytes.Length / 32 + 1);
        for (var i = 0; i < bytes.Length; i++)
        {
            text.Append(bytes[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            if (i % 32 == 31 || i == bytes.Length - 1) text.Append('\n');
        }
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    public static bool IsAsciiWhite(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or 0;

    private static bool TryHexValue(byte b, out int value)
    {
        value = b switch
        {
            >= (byte)'0' and <= (byte)'9' => b - '0',
            >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
            >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
            _ => -1,
        };
        return value >= 0;
    }
}
