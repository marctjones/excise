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
        if (!SfntTables.IsFont(data))
            return data;

        var font = SfntTables.Read(data);
        if (font.Contains("cmap") && font.Contains("name"))
            return data;
        var tables = font.All.ToDictionary(table => table.Tag, table => font.Bytes(table).ToArray());
        tables.TryAdd("cmap", EmptyCharacterMap);
        tables.TryAdd("name", NameTable(name));
        return SfntWriter.Write(font.Version == SfntTables.OpenTypeCff ? SfntTables.OpenTypeCff : SfntWriter.TrueType, tables);
    }

    /// <summary>A character map without characters.</summary>
    private static byte[] EmptyCharacterMap => [0, 0, 0, 0];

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

        return SfntWriter.Write(SfntTables.OpenTypeCff, new Dictionary<string, byte[]>
        {
            ["CFF "] = cff, ["cmap"] = EmptyCharacterMap, ["head"] = head, ["hhea"] = hhea, ["hmtx"] = hmtx, ["maxp"] = maxp, ["name"] = NameTable(name),
        });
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
}
