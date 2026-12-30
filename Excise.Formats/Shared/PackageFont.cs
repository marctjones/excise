using System.Globalization;
using System.Text;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects.Primitives;

namespace Excise.Formats.Shared;

/// <summary>
/// A font of an XPS or OFD document in the PDF, addressed by glyph number. A PDF font says once what text each glyph stands
/// for, while these formats say it at every use. So when a glyph is used for a second text, that use goes to
/// another <see cref="PackageFont"/> over the same font file, and both copy as they should.
/// </summary>
internal sealed class PackageFont
{
    private readonly PdfDocument _document;
    private readonly PackageFontFile _file;
    private readonly PdfReference _descriptor;
    private readonly Dictionary<int, int>? _glyphToCid;
    private readonly SortedDictionary<int, string?> _glyphs = [];

    private PackageFont(PdfDocument document, PackageFontFile file, PdfReference descriptor)
    {
        (_document, _file, _descriptor) = (document, file, descriptor);
        Reference = document.AddIndirectObject(Dictionary);
        if (file.CidToGlyph is { } cidToGlyph)
        {
            // The codes of such a font are its own character numbers, not glyph numbers.
            _glyphToCid = [];
            foreach (var (cid, glyph) in cidToGlyph)
                _glyphToCid.TryAdd(glyph, cid);
        }
    }

    private PdfDictionary Dictionary { get; } = new();

    public PdfReference Reference { get; }

    /// <summary>A font file in the PDF, and the fonts over it.</summary>
    internal sealed class Family(PdfDocument document, PackageFontFile file)
    {
        private readonly List<PackageFont> _fonts = [];
        private readonly PdfReference _descriptor = AddDescriptor(document, file);

        public PackageFontFile File { get; } = file;

        /// <summary>The first font in which every glyph can stand for its text.</summary>
        public PackageFont For(IReadOnlyList<(int Glyph, string? Text)> uses)
        {
            var font = _fonts.Find(f => f.Fits(uses));
            if (font == null)
                _fonts.Add(font = new PackageFont(document, File, _descriptor));
            foreach (var (glyph, text) in uses)
            {
                if (text != null || !font._glyphs.ContainsKey(glyph))
                    font._glyphs[glyph] = text;
            }
            return font;
        }

        public void Finish() => _fonts.ForEach(f => f.Finish());
    }

    private bool Fits(IReadOnlyList<(int Glyph, string? Text)> uses)
    {
        foreach (var (glyph, text) in uses)
        {
            if (text != null && _glyphs.TryGetValue(glyph, out var known) && known != null && known != text)
                return false;
        }
        return true;
    }

    /// <summary>Whether one run gives a glyph two texts, so that no font fits all of it.</summary>
    public static bool Conflicts(IEnumerable<(int Glyph, string? Text)> uses)
    {
        var seen = new Dictionary<int, string>();
        foreach (var (glyph, text) in uses)
        {
            if (text != null && !seen.TryAdd(glyph, text) && seen[glyph] != text)
                return true;
        }
        return false;
    }

    public int Code(int glyph) => _glyphToCid == null ? glyph : _glyphToCid.GetValueOrDefault(glyph);

    /// <summary>The width as the PDF states it, in thousandths of an em.</summary>
    public double Width(int glyph) => Math.Round(_file.AdvanceEm(glyph) * 1000, 2);

    private static PdfReference AddDescriptor(PdfDocument document, PackageFontFile file)
    {
        var font = file.Font;
        double Em(int units) => Math.Round(units * 1000.0 / font.UnitsPerEm, 2);
        // Outlines that number their characters themselves go in alone: some viewers take those numbers for
        // glyph numbers when a whole OpenType font is around them.
        var outlines = file.CidToGlyph == null ? null : SfntTables.Read(font.Data).Copy("CFF ");
        var program = PdfStream.CreateCompressed(outlines ?? font.Data);
        if (outlines == null)
            program.SetInt("Length1", font.Data.Length);
        if (font.IsCff)
            program.SetName("Subtype", outlines == null ? "OpenType" : "CIDFontType0C");
        var descriptor = new PdfDictionary();
        descriptor.SetName("Type", "FontDescriptor");
        descriptor.SetName("FontName", Name(font));
        descriptor.SetInt("Flags", 4 | (font.IsItalic ? 64 : 0));
        descriptor["FontBBox"] = PdfArray.FromRectangle(Em(font.XMin), Em(font.YMin), Em(font.XMax), Em(font.YMax));
        descriptor.SetNumber("ItalicAngle", font.IsItalic ? -12 : 0);
        descriptor.SetNumber("Ascent", Em(font.Ascent));
        descriptor.SetNumber("Descent", Em(font.Descent));
        descriptor.SetNumber("CapHeight", Em(font.Ascent));
        descriptor.SetNumber("StemV", font.IsBold ? 140 : 80);
        descriptor[font.IsCff ? "FontFile3" : "FontFile2"] = document.AddIndirectObject(program);
        return document.AddIndirectObject(descriptor);
    }

    private static string Name(TrueTypeFontFile font)
    {
        var name = string.Concat(font.PostScriptName.Where(c => c is > ' ' and <= '~' and not ('/' or '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '%' or '#')));
        return name.Length == 0 ? "XpsFont" : name;
    }

    private void Finish()
    {
        var font = _file.Font;
        var descendant = new PdfDictionary();
        descendant.SetName("Type", "Font");
        descendant.SetName("Subtype", font.IsCff ? "CIDFontType0" : "CIDFontType2");
        descendant.SetName("BaseFont", Name(font));
        var system = new PdfDictionary();
        system.SetString("Registry", "Adobe");
        system.SetString("Ordering", "Identity");
        system.SetInt("Supplement", 0);
        descendant["CIDSystemInfo"] = system;
        descendant["FontDescriptor"] = _descriptor;
        descendant.SetInt("DW", 1000);
        var widths = new PdfArray();
        foreach (var glyph in _glyphs.Keys)
        {
            widths.Add(Code(glyph));
            widths.Add(new PdfArray(new PdfReal(Width(glyph))));
        }
        descendant["W"] = widths;
        if (!font.IsCff)
            descendant.SetName("CIDToGIDMap", "Identity");

        Dictionary.SetName("Type", "Font");
        Dictionary.SetName("Subtype", "Type0");
        Dictionary.SetName("BaseFont", Name(font));
        Dictionary.SetName("Encoding", "Identity-H");
        Dictionary["DescendantFonts"] = new PdfArray(_document.AddIndirectObject(descendant));
        Dictionary["ToUnicode"] = _document.AddIndirectObject(PdfStream.CreateCompressed(Encoding.ASCII.GetBytes(ToUnicode())));
    }

    private string ToUnicode()
    {
        var map = new StringBuilder("""
            /CIDInit /ProcSet findresource begin
            12 dict begin
            begincmap
            /CMapType 2 def
            /CMapName /Adobe-Identity-UCS def
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange

            """.ReplaceLineEndings("\n"));
        foreach (var chunk in _glyphs.Where(g => !string.IsNullOrEmpty(g.Value)).Chunk(100))
        {
            map.Append(CultureInfo.InvariantCulture, $"{chunk.Length} beginbfchar\n");
            foreach (var (glyph, text) in chunk)
                map.Append(CultureInfo.InvariantCulture, $"<{Code(glyph):X4}> <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text!))}>\n");
            map.Append("endbfchar\n");
        }
        return map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString();
    }
}
