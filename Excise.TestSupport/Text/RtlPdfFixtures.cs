using System.Text;
using Excise.TestSupport;

namespace Excise.Core.Tests.Text;

/// <summary>
/// Minimal RTL fixture PDFs with a deterministic /ToUnicode CMap: character
/// codes 0x41... ('A', 'B', ...) map to the given Unicode scalars in LOGICAL
/// order, so the stream's byte order fully controls extraction order and the
/// expected text is known exactly.
/// </summary>
internal static class RtlPdfFixtures
{
    /// <summary>
    /// One Tj whose glyphs paint the given Unicode scalars left-to-right in
    /// exactly the given STREAM order (positive advances). Character codes
    /// 0x41.. are assigned positionally, so the stream's byte order — and
    /// nothing else — controls extraction order. Limited to 26 glyphs (codes
    /// 'A'..'Z') so the content-stream literal never needs escaping.
    /// </summary>
    public static byte[] SingleTjScalarStream(params int[] scalarsInStreamOrder)
    {
        var codes = Codes(scalarsInStreamOrder.Length);
        var content = $"BT /F1 24 Tf 100 700 Td ({new string(codes)}) Tj ET";
        return Build(content, scalarsInStreamOrder);
    }

    /// <summary>
    /// Logical-order scalars, one Tj per glyph, each positioned explicitly at
    /// the given X (Y fixed at 700). Models producers that write logical-order
    /// codes and place every glyph — including LTR-rendered digits inside an
    /// RTL line — at its visual position.
    /// </summary>
    public static byte[] PerGlyphAtPositions(int[] logicalScalars, int[] xPositions)
    {
        var codes = Codes(logicalScalars.Length);
        var sb = new StringBuilder("BT /F1 24 Tf");
        for (int i = 0; i < codes.Length; i++)
            sb.Append($" 1 0 0 1 {xPositions[i]} 700 Tm ({codes[i]}) Tj");
        sb.Append(" ET");
        return Build(sb.ToString(), logicalScalars);
    }

    /// <summary>
    /// One Tj painting the word left-to-right with positive advances.
    /// <paramref name="visualOrder"/> true = codes reversed (leftmost glyph is
    /// the LAST logical character — the common producer encoding);
    /// false = codes in logical order (renders mirrored; pathological).
    /// </summary>
    public static byte[] SingleTj(int[] logicalScalars, bool visualOrder)
    {
        var codes = Codes(logicalScalars.Length);
        if (visualOrder) System.Array.Reverse(codes);
        var content = $"BT /F1 24 Tf 100 700 Td ({new string(codes)}) Tj ET";
        return Build(content, logicalScalars);
    }

    /// <summary>
    /// Logical-order codes, one Tj per glyph, positioned at decreasing X so
    /// the word displays correctly right-to-left.
    /// </summary>
    public static byte[] PerGlyphDecreasingX(int[] logicalScalars)
    {
        var codes = Codes(logicalScalars.Length);
        var sb = new StringBuilder("BT /F1 24 Tf");
        for (int i = 0; i < codes.Length; i++)
            sb.Append($" 1 0 0 1 {200 - i * 12} 700 Tm ({codes[i]}) Tj");
        sb.Append(" ET");
        return Build(sb.ToString(), logicalScalars);
    }

    /// <summary>
    /// A Latin prefix followed by the visual-order RTL word, all in one Tj.
    /// Latin letters keep their 1:1 identity mapping in the CMap.
    /// </summary>
    public static byte[] SingleTjWithLatinPrefix(string latinPrefix, int[] logicalScalars)
    {
        var codes = Codes(logicalScalars.Length);
        System.Array.Reverse(codes);
        var content = $"BT /F1 24 Tf 100 700 Td ({latinPrefix}{new string(codes)}) Tj ET";

        // Extend the mapping so the prefix maps to itself. Prefix must not
        // collide with the 0x41.. code range used for the RTL scalars.
        var mapping = new StringBuilder();
        foreach (var ch in latinPrefix)
            mapping.Append($"<{(int)ch:X2}> <{(int)ch:X4}>\n");
        for (int i = 0; i < logicalScalars.Length; i++)
            mapping.Append($"<{0x41 + i:X2}> <{logicalScalars[i]:X4}>\n");
        return Build(content, logicalScalars, mapping.ToString(),
            latinPrefix.Length + logicalScalars.Length);
    }

    private static char[] Codes(int count)
    {
        var codes = new char[count];
        for (int i = 0; i < count; i++) codes[i] = (char)(0x41 + i);
        return codes;
    }

    private static byte[] Build(
        string content, int[] scalars, string? bfcharEntries = null, int? bfcharCount = null)
    {
        var entries = bfcharEntries;
        if (entries == null)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < scalars.Length; i++)
                sb.Append($"<{0x41 + i:X2}> <{scalars[i]:X4}>\n");
            entries = sb.ToString();
        }

        var cmap =
            "/CIDInit /ProcSet findresource begin\n" +
            "12 dict begin\n" +
            "begincmap\n" +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
            "/CMapName /Adobe-Identity-UCS def\n" +
            "/CMapType 2 def\n" +
            "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n" +
            $"{bfcharCount ?? scalars.Length} beginbfchar\n{entries}endbfchar\n" +
            "endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> "
                + "/Contents 4 0 R >>",
            RawPdf.Stream(content),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /FirstChar 32 /LastChar 127 "
                + "/ToUnicode 6 0 R >>",
            RawPdf.Stream(cmap),
        ]);
    }

}
