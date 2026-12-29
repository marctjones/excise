using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.DjVu;

namespace Excise.App.Services;

/// <summary>
/// The font of the text behind scanned pages. It has no shapes, only a code and a width for each character, so it
/// takes text in any script.
/// </summary>
internal sealed class HiddenTextFont
{
    public const string Name = "Hidden";

    private const string FontName = "ExciseHiddenText";

    /// <summary>
    /// Of an em of 1000: every character is half as wide as the text is high, and stands on the bottom of its box.
    /// Excise takes a letter's box from its line up to the font's size. Letters hanging below the line would leave
    /// part of the picture behind when a word is redacted.
    /// </summary>
    private const int Width = 500, Ascent = 1000, Descent = 0;

    private const double LeaningLine = 1.4;

    /// <summary>On each side of a word in a leaning line.</summary>
    private const int WordsBeside = 3;

    /// <summary>Codes that no character has in UTF-16 on its own. Characters past U+FFFF take them; the others are their own code.</summary>
    private const int FirstFreeCode = 0xD800, LastFreeCode = 0xDFFF;

    private readonly PdfReference _descendant;

    /// <param name="document">Gets what all pages share. It does not depend on the text, so it can be written before any page is read.</param>
    public HiddenTextFont(PdfDocument document)
    {
        _descendant = document.AddIndirectObject(Descendant(document));
        Reference = document.AddIndirectObject(Font(document.AddIndirectObject(ToUnicode([]))));
    }

    /// <summary>The font without any character. It keeps the shared parts in the file until pages use them.</summary>
    public PdfReference Reference { get; }

    /// <summary>For the text of one page. May be asked for on any thread.</summary>
    public PageText NewPage() => new(this);

    /// <summary>The font as one page uses it: with the characters of that page, which makes reading its text quick.</summary>
    internal sealed class PageText(HiddenTextFont font)
    {
        private readonly Dictionary<Rune, int> _codes = [];
        private int _nextFree = FirstFreeCode;

        /// <summary>The font to name in the page's resources, once its text is written.</summary>
        /// <param name="add">Adds an object to the page's.</param>
        public PdfDictionary Font(Func<PdfObject, PdfReference> add) => font.Font(add(ToUnicode(_codes)));

        /// <summary>Writes a page's text over the picture of it. False when there is none.</summary>
        /// <remarks>In points, and not in pixels under a scale: Excise tells lines apart by the font size as it is written.</remarks>
        /// <param name="content">The page's content.</param>
        /// <param name="zone">The text and where it is.</param>
        /// <param name="points">Points in one of the page's pixels.</param>
        /// <param name="rotation">Degrees clockwise the page is turned to be read, which tells how the lines run.</param>
        public bool Write(StringBuilder content, DjVuTextZone zone, double points, int rotation)
        {
            var start = content.Length;
            content.Append("BT 3 Tr\n");
            var empty = content.Length;
            WriteZone(content, zone, points, rotation);
            if (content.Length == empty)
            {
                content.Length = start;
                return false;
            }
            content.Append("ET\n");
            return true;
        }

        private void WriteZone(StringBuilder content, DjVuTextZone zone, double points, int rotation)
        {
            if (zone.Kind < DjVuZoneKind.Word && zone.Children.Count > 0)
            {
                var children = zone.Kind == DjVuZoneKind.Line ? OnOneLine(zone, rotation) : zone.Children;
                for (var i = 0; i < children.Count; i++)
                {
                    var child = children[i];
                    WriteZone(content, child, points, rotation);
                    // Tight words would run together if a reader had to tell them apart by the gap. A wide gap may be
                    // between columns.
                    if (child.Kind == DjVuZoneKind.Word && i + 1 < children.Count
                        && Gap(child, children[i + 1], rotation) is var gap && LineSize(gap, rotation) is var (length, height)
                        && length <= height)
                    {
                        WriteText(content, " ", gap, points, rotation);
                    }
                }
                return;
            }
            WriteText(content, zone.Text, zone, points, rotation);
        }

        /// <summary>
        /// A line's words, all as high as the line. Each has a box of its own around its ink, so "on" and "page" would
        /// stand at different heights and be of different sizes, and readers would not take them for one line.
        /// </summary>
        private static IReadOnlyList<DjVuTextZone> OnOneLine(DjVuTextZone line, int rotation)
        {
            var words = line.Children;
            // A line that is much higher than its words leans, as in a crooked scan: there each word goes by those beside it.
            var straight = LineSize(line, rotation).Height <= LeaningLine * words.Max(word => LineSize(word, rotation).Height);
            var turned = rotation is 90 or 270;
            var across = words.Select(word => turned ? (From: word.Left, To: word.Left + word.Width) : (From: word.Bottom, To: word.Bottom + word.Height)).ToArray();
            var whole = (From: across.Min(word => word.From), To: across.Max(word => word.To));
            var aligned = new List<DjVuTextZone>(words.Count);
            for (var i = 0; i < words.Count; i++)
            {
                var (from, to) = whole;
                if (!straight)
                {
                    var beside = across[Math.Max(0, i - WordsBeside)..Math.Min(words.Count, i + WordsBeside + 1)];
                    (from, to) = (beside.Min(word => word.From), beside.Max(word => word.To));
                }
                aligned.Add(turned ? words[i] with { Left = from, Width = to - from } : words[i] with { Bottom = from, Height = to - from });
            }
            return aligned;
        }

        /// <summary>The place between two words, as high as the first and at least a pixel wide.</summary>
        private static DjVuTextZone Gap(DjVuTextZone word, DjVuTextZone next, int rotation) => rotation switch
        {
            90 => word with { Bottom = word.Bottom + word.Height, Height = Math.Max(1, next.Bottom - word.Bottom - word.Height) },
            180 => word with { Left = Math.Min(word.Left - 1, next.Left + next.Width), Width = Math.Max(1, word.Left - next.Left - next.Width) },
            270 => word with { Bottom = Math.Min(word.Bottom - 1, next.Bottom + next.Height), Height = Math.Max(1, word.Bottom - next.Bottom - next.Height) },
            _ => word with { Left = word.Left + word.Width, Width = Math.Max(1, next.Left - word.Left - word.Width) },
        };

        /// <summary>Along the line and across it, whichever way the line runs.</summary>
        private static (int Length, int Height) LineSize(DjVuTextZone zone, int rotation) =>
            rotation is 90 or 270 ? (zone.Height, zone.Width) : (zone.Width, zone.Height);

        private void WriteText(StringBuilder content, string text, DjVuTextZone zone, double points, int rotation)
        {
            var codes = Encode(text);
            var (length, height) = LineSize(zone, rotation);
            if (codes.Count == 0 || length <= 0 || height <= 0)
                return;
            var stretch = 100.0 * length * 1000 / (codes.Count * (double)Width * height);
            var (right, top) = (zone.Left + zone.Width, zone.Bottom + zone.Height);
            var (a, b, x, y) = rotation switch
            {
                90 => (0, 1, right, zone.Bottom),
                180 => (-1, 0, right, top),
                270 => (0, -1, zone.Left, top),
                _ => (1, 0, zone.Left, zone.Bottom),
            };
            content.Append(CultureInfo.InvariantCulture,
                $"/{Name} {height * points:0.####} Tf {stretch:0.###} Tz {a} {b} {-b} {a} {x * points:0.####} {y * points:0.####} Tm <");
            foreach (var code in codes)
                content.Append(CultureInfo.InvariantCulture, $"{code:X4}");
            content.Append("> Tj\n");
        }

        private List<int> Encode(string text)
        {
            var codes = new List<int>();
            foreach (var rune in (text.Length > 1 ? text.Trim() : text).EnumerateRunes())
            {
                // The text has control characters where a word, line or column ends.
                if (Rune.IsControl(rune))
                    continue;
                if (!_codes.TryGetValue(rune, out var code))
                {
                    if (!rune.IsBmp && _nextFree > LastFreeCode)
                        continue;
                    _codes.Add(rune, code = rune.IsBmp ? rune.Value : _nextFree++);
                }
                codes.Add(code);
            }
            return codes;
        }
    }

    private static PdfDictionary Descendant(PdfDocument document)
    {
        var file = PdfStream.CreateCompressed(EmptyTrueType());
        file.SetInt("Length1", file.DecodedData.Length);

        var descriptor = new PdfDictionary();
        descriptor.SetName("Type", "FontDescriptor");
        descriptor.SetName("FontName", FontName);
        descriptor.SetInt("Flags", 4);
        descriptor["FontBBox"] = Numbers(0, Descent, Width, Ascent);
        descriptor.SetInt("ItalicAngle", 0);
        descriptor.SetInt("Ascent", Ascent);
        descriptor.SetInt("Descent", Descent);
        descriptor.SetInt("CapHeight", Ascent);
        descriptor.SetInt("StemV", 80);
        descriptor["FontFile2"] = document.AddIndirectObject(file);

        var system = new PdfDictionary();
        system.SetString("Registry", "Adobe");
        system.SetString("Ordering", "Identity");
        system.SetInt("Supplement", 0);
        var descendant = new PdfDictionary();
        descendant.SetName("Type", "Font");
        descendant.SetName("Subtype", "CIDFontType2");
        descendant.SetName("BaseFont", FontName);
        descendant["CIDSystemInfo"] = system;
        descendant.SetInt("DW", Width);
        descendant["FontDescriptor"] = document.AddIndirectObject(descriptor);
        // Every character is the font's one empty shape.
        descendant["CIDToGIDMap"] = document.AddIndirectObject(PdfStream.CreateCompressed(new byte[2 * 0x10000]));
        return descendant;
    }

    private PdfDictionary Font(PdfReference toUnicode)
    {
        var font = new PdfDictionary();
        font.SetName("Type", "Font");
        font.SetName("Subtype", "Type0");
        font.SetName("BaseFont", FontName);
        font.SetName("Encoding", "Identity-H");
        font["DescendantFonts"] = new PdfArray(_descendant);
        font["ToUnicode"] = toUnicode;
        return font;
    }

    private static PdfStream ToUnicode(Dictionary<Rune, int> codes)
    {
        var map = new StringBuilder(
            """
            /CIDInit /ProcSet findresource begin
            12 dict begin
            begincmap
            /CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def
            /CMapName /Adobe-Identity-UCS def
            /CMapType 2 def
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange

            """);
        foreach (var part in codes.Chunk(100))
        {
            map.Append(CultureInfo.InvariantCulture, $"{part.Length} beginbfchar\n");
            foreach (var (rune, code) in part)
                map.Append(CultureInfo.InvariantCulture, $"<{code:X4}> <{System.Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(rune.ToString()))}>\n");
            map.Append("endbfchar\n");
        }
        map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return PdfStream.CreateCompressed(Encoding.ASCII.GetBytes(map.ToString()));
    }

    private static PdfArray Numbers(params int[] values) => new(values.Select(value => (PdfObject)new PdfInteger(value)).ToArray());

    /// <summary>A TrueType font with one empty glyph and the tables that PDF asks of an embedded one (ISO 32000-2, 9.9).</summary>
    private static byte[] EmptyTrueType()
    {
        // The font header with its magic number, 1000 units an em, and the box of its letters.
        var head = Words(1, 0, 1, 0, 0, 0, 0x5F0F, 0x3CF5, 0, 1000, 0, 0, 0, 0, 0, 0, 0, 0, 0, Descent, Width, Ascent, 0, 8, 2, 0, 0);
        // One width, for the one glyph.
        var hhea = Words(1, 0, Ascent, Descent, 0, Width, 0, 0, Width, 1, 0, 0, 0, 0, 0, 0, 0, 1);
        var maxp = Words(1, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0);
        (string Tag, byte[] Data)[] tables =
        [
            ("glyf", new byte[4]), ("head", head), ("hhea", hhea), ("hmtx", Words(Width, 0)), ("loca", new byte[4]), ("maxp", maxp),
        ];

        using var font = new MemoryStream();
        font.Write(Words(1, 0, tables.Length, 64, 2, (tables.Length * 16) - 64));
        var offset = 12 + (16 * tables.Length);
        foreach (var (tag, data) in tables)
        {
            font.Write(Encoding.ASCII.GetBytes(tag));
            font.Write(Long(Checksum(data)));
            font.Write(Long((uint)offset));
            font.Write(Long((uint)data.Length));
            offset += Padded(data).Length;
        }
        foreach (var (_, data) in tables)
            font.Write(Padded(data));
        var bytes = font.ToArray();
        // The whole font's sum, at byte 8 of its header table.
        var header = 12 + (16 * tables.Length) + Padded(tables[0].Data).Length;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(header + 8), unchecked(0xB1B0AFBA - Checksum(bytes)));
        return bytes;
    }

    private static uint Checksum(byte[] data)
    {
        var sum = 0u;
        var padded = Padded(data);
        for (var i = 0; i < padded.Length; i += 4)
            sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(padded.AsSpan(i)));
        return sum;
    }

    private static byte[] Padded(byte[] data)
    {
        var padded = new byte[(data.Length + 3) & ~3];
        data.CopyTo(padded, 0);
        return padded;
    }

    private static byte[] Long(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Words(params int[] values)
    {
        var bytes = new byte[2 * values.Length];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2 * i), unchecked((ushort)values[i]));
        return bytes;
    }
}
