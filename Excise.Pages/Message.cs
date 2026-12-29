using System.Buffers.Binary;

namespace Excise.Pages;

/// <summary>
/// One question or answer: a JSON object in UTF-8, and other bytes after it. On the wire the two lengths come
/// first, each four bytes with the least significant first.
/// </summary>
internal readonly record struct Message(ReadOnlyMemory<byte> Json, byte[] Rest, bool RestWasTooLarge = false)
{
    /// <summary>How long the rest is.</summary>
    public long RestLength { get; init; } = Rest.Length;

    /// <summary>
    /// Writes a rest that is too large to be held beside everything else, in place of <see cref="Rest"/>. It has to
    /// write <see cref="RestLength"/> bytes, which were counted before.
    /// </summary>
    public Action<Stream>? WriteRest { get; init; }

    /// <summary>The most JSON in one message, either way.</summary>
    public const int MaxJsonBytes = 16 * 1024 * 1024;

    /// <summary>The next message, or null at the end of the input.</summary>
    /// <remarks>A rest over <paramref name="maxRestBytes"/> is read and dropped, so that the question can be answered.</remarks>
    public static Message? Read(Stream input, int maxRestBytes)
    {
        Span<byte> lengths = stackalloc byte[8];
        var read = input.ReadAtLeast(lengths, lengths.Length, throwOnEndOfStream: false);
        if (read == 0)
            return null;
        if (read < lengths.Length)
            throw new EndOfStreamException("The input ended inside a message.");

        var jsonBytes = BinaryPrimitives.ReadUInt32LittleEndian(lengths);
        var restBytes = BinaryPrimitives.ReadUInt32LittleEndian(lengths[4..]);
        if (jsonBytes > MaxJsonBytes)
            throw new InvalidDataException($"A question says it has {jsonBytes} bytes of JSON.");

        var json = new byte[jsonBytes];
        input.ReadExactly(json);
        if (restBytes > maxRestBytes)
        {
            Skip(input, restBytes);
            return new Message(json, [], RestWasTooLarge: true);
        }

        var rest = GC.AllocateUninitializedArray<byte>((int)restBytes);
        input.ReadExactly(rest);
        return new Message(json, rest);
    }

    public void Write(Stream output)
    {
        Span<byte> lengths = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(lengths, (uint)Json.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(lengths[4..], (uint)RestLength);
        output.Write(lengths);
        output.Write(Json.Span);
        if (WriteRest == null)
        {
            output.Write(Rest);
        }
        else
        {
            using var counted = new CountedStream(output);
            WriteRest(counted);
            // The caller already has the other length, so nothing after this could be read.
            if (counted.Length != RestLength)
                throw new InvalidDataException($"The rest was {counted.Length} bytes and not {RestLength}.");
        }
        output.Flush();
    }

    private static void Skip(Stream input, long bytes)
    {
        var buffer = new byte[64 * 1024];
        while (bytes > 0)
        {
            var part = (int)Math.Min(bytes, buffer.Length);
            input.ReadExactly(buffer, 0, part);
            bytes -= part;
        }
    }
}
