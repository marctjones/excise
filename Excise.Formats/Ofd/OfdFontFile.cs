using System.Buffers.Binary;
using System.Text;
using Excise.Core.Fonts;
using Excise.Formats.Shared;

namespace Excise.Formats.Ofd;

/// <summary>
/// Makes the font files in OFD documents whole. OFD names glyphs by number, so programs leave out the
/// tables that say which character a glyph is, or embed the outlines of an OpenType font alone.
/// </summary>
internal static class OfdFontFile
{
    /// <param name="data">The font file.</param>
    /// <param name="part">Its name in the package.</param>
    /// <param name="name">What the document calls the font.</param>
    /// <exception cref="InvalidDataException">It is not a font Excise can read.</exception>
    public static PackageFontFile Read(byte[] data, string part, string name)
    {
        try
        {
            return PackageFontFile.Read(Whole(data, name), part, 0);
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException($"The font {part} can't be read.", ex);
        }
    }

    private static byte[] Whole(byte[] data, string name)
    {
        if (data is [1, 0, >= 4 and < 32, >= 1 and <= 4, ..])
            return Wrap(data, name);
        var isOpenType = data.AsSpan().StartsWith("OTTO"u8);
        if (!isOpenType && !data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0, 1, 0, 0]) && !data.AsSpan().StartsWith("true"u8))
            return data;

        var tables = Tables(data);
        if (tables.ContainsKey("cmap") && tables.ContainsKey("name"))
            return data;
        tables.TryAdd("cmap", EmptyCharacterMap);
        tables.TryAdd("name", NameTable(name));
        return Write(tables, isOpenType);
    }

    /// <summary>A character map without characters.</summary>
    private static byte[] EmptyCharacterMap => [0, 0, 0, 0];

    private static SortedDictionary<string, byte[]> Tables(byte[] data)
    {
        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
        for (var i = 0; i < count; i++)
        {
            var record = data.AsSpan(12 + i * 16, 16);
            var offset = checked((int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]));
            var length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]));
            // The last table of a cut file is kept as far as it goes.
            if (offset < data.Length)
                tables[Encoding.ASCII.GetString(record[..4])] = data.AsSpan(offset, Math.Min(length, data.Length - offset)).ToArray();
        }
        return tables;
    }

    /// <summary>The outlines of an OpenType font (a bare CFF font) with the few tables a font file must have.</summary>
    private static byte[] Wrap(byte[] cff, string name)
    {
        var font = CffParser.Parse(cff);
        if (font == null || font.NumGlyphs is < 1 or > ushort.MaxValue)
            throw new InvalidDataException("The font has no outlines that can be read.");
        var em = font.UnitsPerEm is > 0 and <= 16384 ? font.UnitsPerEm : 1000;
        short ascent = (short)(font.YMax > 0 ? font.YMax : em * 88 / 100), descent = (short)(font.YMin < 0 ? font.YMin : -em * 12 / 100);

        var head = new byte[54];
        Put(head, 0, 1, 0, 1, 0);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(12), 0x5F0F3CF5);
        Put(head, 16, 3, em);
        Put(head, 36, font.XMin, font.YMin, font.XMax, font.YMax, 0, 3, 2, 0, 0);
        var hhea = new byte[36];
        Put(hhea, 0, 1, 0, ascent, descent);
        Put(hhea, 34, font.NumGlyphs);
        var maxp = new byte[6];
        Put(maxp, 0, 0, 0x5000, font.NumGlyphs);
        var hmtx = new byte[font.NumGlyphs * 4];
        for (var glyph = 0; glyph < font.NumGlyphs; glyph++)
            Put(hmtx, glyph * 4, glyph < font.AdvanceWidths.Length ? Math.Clamp(font.AdvanceWidths[glyph], 0, ushort.MaxValue) : em);

        return Write(new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["CFF "] = cff, ["cmap"] = EmptyCharacterMap, ["head"] = head, ["hhea"] = hhea, ["hmtx"] = hmtx, ["maxp"] = maxp, ["name"] = NameTable(name),
        }, isOpenType: true);
    }

    /// <summary>A name table with the PostScript name alone.</summary>
    private static byte[] NameTable(string name)
    {
        var text = Encoding.BigEndianUnicode.GetBytes(PostScriptName(name));
        var table = new byte[18 + text.Length];
        Put(table, 0, 0, 1, 18, 3, 1, 0x409, 6, text.Length, 0);
        text.CopyTo(table, 18);
        return table;
    }

    /// <summary>The letters and digits of a font's name, or "OfdFont" for one without any, as many Chinese names are.</summary>
    public static string PostScriptName(string name)
    {
        var letters = string.Concat(name.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '+' or '_').Take(60));
        return letters.Any(char.IsAsciiLetter) ? letters : "OfdFont";
    }

    private static void Put(byte[] table, int at, params ReadOnlySpan<int> values)
    {
        foreach (var value in values)
        {
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(at), unchecked((ushort)value));
            at += 2;
        }
    }

    private static byte[] Write(SortedDictionary<string, byte[]> tables, bool isOpenType)
    {
        var header = 12 + tables.Count * 16;
        using var file = new MemoryStream();
        file.Write(new byte[header]);
        var records = new byte[header];
        (isOpenType ? "OTTO"u8 : [0, 1, 0, 0]).CopyTo(records);
        var power = (int)Math.Log2(tables.Count);
        Put(records, 4, tables.Count, 16 << power, power, (tables.Count - (1 << power)) * 16);
        var at = 12;
        foreach (var (tag, table) in tables)
        {
            Encoding.ASCII.GetBytes(tag).CopyTo(records, at);
            BinaryPrimitives.WriteUInt32BigEndian(records.AsSpan(at + 4), CheckSum(table));
            BinaryPrimitives.WriteUInt32BigEndian(records.AsSpan(at + 8), (uint)file.Length);
            BinaryPrimitives.WriteUInt32BigEndian(records.AsSpan(at + 12), (uint)table.Length);
            file.Write(table);
            while (file.Length % 4 != 0)
                file.WriteByte(0);
            at += 16;
        }
        var result = file.ToArray();
        records.CopyTo(result, 0);
        return result;
    }

    private static uint CheckSum(byte[] table)
    {
        uint sum = 0;
        for (var i = 0; i < table.Length; i++)
            sum = unchecked(sum + ((uint)table[i] << (24 - i % 4 * 8)));
        return sum;
    }
}
