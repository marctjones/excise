using System.Collections.Generic;
using System.IO;

namespace Excise.Core.Fonts;

/// <summary>A place in a CFF font that moves on as it is read (Technical Note #5176 §3 and §5).</summary>
internal struct CffReader(byte[] data)
{
    internal int Position { get; private set; }

    internal void Seek(int position) => Position = position;

    internal byte U8() => data[Position++];

    internal int U16BE()
    {
        var value = (data[Position] << 8) | data[Position + 1];
        Position += 2;
        return value;
    }

    /// <summary>Copies the items of the INDEX here and moves past it.</summary>
    /// <exception cref="InvalidDataException">The offsets go back or run past the font.</exception>
    internal List<byte[]> ReadIndex()
    {
        var offsets = ReadIndexOffsets();
        // Offsets only rise (CFF §5), so the items together are no larger than the font. Checked before
        // anything is copied: a damaged offset can ask for two gigabytes.
        var start = Position - 1;
        for (var i = 0; i + 1 < offsets.Length; i++)
            if (offsets[i] < 0 || offsets[i + 1] < offsets[i] || offsets[i + 1] > data.Length - start)
                throw new InvalidDataException("CFF INDEX offsets run past the font");

        var items = new List<byte[]>(offsets.Length);
        for (var i = 0; i + 1 < offsets.Length; i++)
            items.Add(data[(start + offsets[i])..(start + offsets[i + 1])]);
        if (offsets.Length > 0)
            Position = start + offsets[^1];
        return items;
    }

    /// <summary>Moves past the INDEX here.</summary>
    internal void SkipIndex()
    {
        var offsets = ReadIndexOffsets();
        if (offsets.Length > 0)
            Position += offsets[^1] - 1;
    }

    /// <summary>One more offset than there are items, counted from the byte before the first item; none for an empty INDEX.</summary>
    private int[] ReadIndexOffsets()
    {
        var count = U16BE();
        if (count == 0)
            return [];
        int offSize = U8();
        var offsets = new int[count + 1];
        for (var i = 0; i <= count; i++)
            for (var k = 0; k < offSize; k++)
                offsets[i] = (offsets[i] << 8) | data[Position++];
        return offsets;
    }
}
