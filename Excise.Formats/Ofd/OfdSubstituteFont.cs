using System.Globalization;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;
using Excise.Formats.Shared;

namespace Excise.Formats.Ofd;

/// <summary>
/// A font the document names and does not hold. Letters of a Latin font come from the closest of the 14
/// standard PDF fonts; everything else from a Chinese font that the viewer finds on the computer.
/// </summary>
internal sealed class OfdSubstituteFont
{
    /// <summary>The names under which Windows and PDF viewers know the usual Chinese faces.</summary>
    private static readonly (string[] Names, string Font)[] Chinese =
    [
        (["楷", "kaiti", "kai", "simkai"], "KaiTi"),
        (["仿宋", "fangsong", "simfang"], "FangSong"),
        (["雅黑", "yahei", "等线", "dengxian"], "MicrosoftYaHei"),
        (["黑", "simhei", "heiti", "stxihei", "pingfang", "gothic", "sanscjk", "hansans"], "SimHei"),
        (["宋", "明", "simsun", "song", "ming", "mincho", "serifcjk", "hanserif", "founder", "fz"], "SimSun"),
    ];

    private readonly PdfDocument _document;
    private readonly string _latin, _chinese;
    private readonly bool _isChinese;
    private readonly PdfReference?[] _references = new PdfReference?[2];
    private readonly PdfDictionary _chineseFont = new();
    private readonly SortedSet<int> _used = [];

    /// <param name="document">The PDF.</param>
    /// <param name="font">The Font resource; null when the text names one that is not there.</param>
    /// <param name="isBold">The font or the text is bold.</param>
    /// <param name="isItalic">The font or the text is italic.</param>
    public OfdSubstituteFont(PdfDocument document, System.Xml.Linq.XElement? font, bool isBold, bool isItalic)
    {
        _document = document;
        var names = $"{font.Text("FontName")} {font.Text("FamilyName")}".ToLowerInvariant();
        var known = Chinese.FirstOrDefault(c => c.Names.Any(names.Contains));
        _chinese = known.Font ?? (font.Flag("Serif", true) ? "SimSun" : "SimHei");
        _isChinese = known.Font != null || names.Any(c => c > 0x2E7F);

        // The size of a standard font's slant and weight is part of its name.
        (isBold, isItalic) = (isBold || names.Contains("bold"), isItalic || names.Contains("italic") || names.Contains("oblique"));
        if (font.Flag("FixedWidth", false) || names.Contains("courier") || names.Contains("mono") || names.Contains("consolas"))
            _latin = "Courier" + Style("-Bold", "-Oblique", "-BoldOblique", "");
        else if (font.Flag("Serif", false) || names.Contains("times") || names.Contains("serif") && !names.Contains("sans") || names.Contains("georgia") || names.Contains("cambria") || names.Contains("garamond"))
            _latin = "Times" + Style("-Bold", "-Italic", "-BoldItalic", "-Roman");
        else
            _latin = "Helvetica" + Style("-Bold", "-Oblique", "-BoldOblique", "");

        string Style(string bold, string italic, string both, string neither) =>
            isBold && isItalic ? both : isBold ? bold : isItalic ? italic : neither;
    }

    /// <summary>Its letters come from a standard font, which has bold and slanted ones of its own; a Chinese one does not.</summary>
    public bool IsStandard => !_isChinese;

    /// <summary>A character's place in one of the two fonts.</summary>
    /// <param name="Font">The font in the PDF.</param>
    /// <param name="Code">Its code there, in hex.</param>
    /// <param name="Width">Its width in thousandths of an em.</param>
    public readonly record struct Letter(PdfReference Font, string Code, double Width);

    public Letter Find(Rune character)
    {
        if (!_isChinese && character.IsBmp && WinAnsiEncoding.TryMap((char)character.Value, out var code)
            && StandardFontMetrics.TryGetWidthByGlyphName(_latin, WinAnsiEncoding.Names[code], out var width))
            return new Letter(_references[0] ??= AddStandard(), code.ToString("X2", CultureInfo.InvariantCulture), width);

        _used.Add(character.Value);
        return new Letter(_references[1] ??= _document.AddIndirectObject(_chineseFont),
            Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(character.ToString())), IsNarrow(character.Value) ? 500 : 1000);
    }

    /// <summary>The printable ASCII characters, half an em wide in Chinese fonts.</summary>
    private static bool IsNarrow(int character) => character is >= 0x20 and <= 0x7E;

    private PdfReference AddStandard()
    {
        var font = new PdfDictionary();
        font.SetName("Type", "Font");
        font.SetName("Subtype", "Type1");
        font.SetName("BaseFont", _latin);
        font.SetName("Encoding", "WinAnsiEncoding");
        return _document.AddIndirectObject(font);
    }

    /// <summary>Write the Chinese font, once all of its characters are known.</summary>
    public void Finish()
    {
        if (_used.Count == 0)
            return;
        var descriptor = new PdfDictionary();
        descriptor.SetName("Type", "FontDescriptor");
        descriptor.SetName("FontName", _chinese);
        descriptor.SetInt("Flags", 4 | (_chinese is "SimHei" or "MicrosoftYaHei" ? 0 : 2));
        descriptor["FontBBox"] = PdfArray.FromRectangle(0, -140, 1000, 860);
        descriptor.SetNumber("ItalicAngle", 0);
        descriptor.SetNumber("Ascent", 860);
        descriptor.SetNumber("Descent", -140);
        descriptor.SetNumber("CapHeight", 700);
        descriptor.SetNumber("StemV", 80);

        var system = new PdfDictionary();
        system.SetString("Registry", "Adobe");
        system.SetString("Ordering", "GB1");
        system.SetInt("Supplement", 5);
        var descendant = new PdfDictionary();
        descendant.SetName("Type", "Font");
        descendant.SetName("Subtype", "CIDFontType2");
        descendant.SetName("BaseFont", _chinese);
        descendant["CIDSystemInfo"] = system;
        descendant["FontDescriptor"] = _document.AddIndirectObject(descriptor);
        descendant.SetInt("DW", 1000);
        // Characters 1 to 95 of Adobe-GB1 are the printable ASCII ones.
        descendant["W"] = new PdfArray(new PdfInteger(1), new PdfInteger(95), new PdfInteger(500));

        _chineseFont.SetName("Type", "Font");
        _chineseFont.SetName("Subtype", "Type0");
        _chineseFont.SetName("BaseFont", _chinese);
        _chineseFont.SetName("Encoding", "UniGB-UTF16-H");
        _chineseFont["DescendantFonts"] = new PdfArray(_document.AddIndirectObject(descendant));
        _chineseFont["ToUnicode"] = _document.AddIndirectObject(PdfStream.CreateCompressed(Encoding.ASCII.GetBytes(ToUnicode())));
    }

    private string ToUnicode()
    {
        var map = new StringBuilder("""
            /CIDInit /ProcSet findresource begin
            12 dict begin
            begincmap
            /CMapType 2 def
            /CMapName /Excise-UTF16-UCS def
            3 begincodespacerange
            <0000> <D7FF>
            <D800DC00> <DBFFDFFF>
            <E000> <FFFF>
            endcodespacerange

            """.ReplaceLineEndings("\n"));
        foreach (var chunk in _used.Chunk(100))
        {
            map.Append(CultureInfo.InvariantCulture, $"{chunk.Length} beginbfchar\n");
            foreach (var character in chunk)
            {
                var code = Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(char.ConvertFromUtf32(character)));
                map.Append(CultureInfo.InvariantCulture, $"<{code}> <{code}>\n");
            }
            map.Append("endbfchar\n");
        }
        return map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString();
    }
}
