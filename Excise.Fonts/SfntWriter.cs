using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Excise.Core.Fonts;

/// <summary>Writes a TrueType or OpenType file from its tables.</summary>
internal static class SfntWriter
{
    /// <summary>The version of a font with TrueType outlines.</summary>
    public const uint TrueType = 0x00010000;

    private const int HeaderLength = 12, EntryLength = 16;

    /// <summary>A new file, with its tables in the order of their names.</summary>
    public static byte[] Write(uint version, IEnumerable<KeyValuePair<string, byte[]>> tables)
    {
        var sorted = tables.OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
        Span<byte> header = stackalloc byte[HeaderLength];
        BinaryPrimitives.WriteUInt32BigEndian(header, version);
        var entrySelector = BitOperations.Log2((uint)sorted.Count);
        var searchRange = EntryLength << entrySelector;
        BinaryPrimitives.WriteUInt16BigEndian(header[6..], (ushort)searchRange);
        BinaryPrimitives.WriteUInt16BigEndian(header[8..], (ushort)entrySelector);
        BinaryPrimitives.WriteUInt16BigEndian(header[10..], (ushort)(sorted.Count * EntryLength - searchRange));
        return Rewrite(header, sorted);
    }

    /// <summary>A file that keeps the version, the search fields and the order of the font it comes from.</summary>
    public static byte[] Rewrite(ReadOnlySpan<byte> header, IReadOnlyList<KeyValuePair<string, byte[]>> tables)
    {
        var offset = HeaderLength + EntryLength * tables.Count;
        var file = new byte[tables.Aggregate((long)offset, (length, table) => length + Padded(table.Value.Length))];
        header[..HeaderLength].CopyTo(file);
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(4), (ushort)tables.Count);

        var head = -1;
        for (var i = 0; i < tables.Count; i++)
        {
            var (tag, data) = tables[i];
            var body = file.AsSpan(offset, data.Length);
            data.CopyTo(body);
            if (tag == "head" && data.Length >= 12)
            {
                // The sum of the whole file goes here, and counts as zero in every sum.
                head = offset + 8;
                body.Slice(8, 4).Clear();
            }

            var entry = file.AsSpan(HeaderLength + EntryLength * i, EntryLength);
            Encoding.Latin1.GetBytes(tag, entry);
            BinaryPrimitives.WriteUInt32BigEndian(entry[4..], Checksum(body));
            BinaryPrimitives.WriteUInt32BigEndian(entry[8..], (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(entry[12..], (uint)data.Length);
            offset += Padded(data.Length);
        }
        if (head >= 0)
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(head), unchecked(0xB1B0AFBA - Checksum(file)));
        return file;
    }

    /// <summary>One font of a TrueType collection as a file of its own, or null when it is not there or is damaged.</summary>
    public static byte[]? FromCollection(byte[] collection, int index)
    {
        if (!IsCollection(collection) || index < 0 || index >= BinaryPrimitives.ReadUInt32BigEndian(collection.AsSpan(8))
            || 12 + 4L * index + 4 > collection.Length)
            return null;
        var start = BinaryPrimitives.ReadUInt32BigEndian(collection.AsSpan(12 + 4 * index));
        if (start > collection.Length)
            return null;
        // The offsets of the tables count from the start of the collection.
        var tables = SfntTables.Read(collection, (int)start);
        return tables.IsDamaged || tables.All.Count == 0
            ? null
            : Rewrite(collection.AsSpan((int)start), [.. tables.All.Select(t => KeyValuePair.Create(t.Tag, tables.Bytes(t).ToArray()))]);
    }

    public static bool IsCollection(ReadOnlySpan<byte> file) => file.Length >= 12 && file.StartsWith("ttcf"u8);

    private static int Padded(int length) => (length + 3) & ~3;

    /// <summary>The sum of the words, the last one filled up with zeros.</summary>
    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        for (; data.Length >= 4; data = data[4..])
            sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(data));
        Span<byte> last = stackalloc byte[4];
        last.Clear();
        data.CopyTo(last);
        return unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(last));
    }
}
