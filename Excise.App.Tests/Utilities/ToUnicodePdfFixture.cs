using System.IO;
using System.Text;
using Excise.TestSupport;

namespace Excise.App.Tests.Utilities;

/// <summary>
/// Minimal single-page PDF whose text is one Tj of character codes
/// 0x41.. ('A'..) with a /ToUnicode CMap mapping each code to an arbitrary
/// Unicode scalar. Lets search tests store EXACT code points — ligatures,
/// combining marks, harakat, zero-width characters, fullwidth forms — and
/// prove what extraction yields versus what a typed needle must match.
/// Same shape as <c>Excise.TestSupport.Text.RtlPdfFixtures.SingleTj</c>.
/// </summary>
internal static class ToUnicodePdfFixture
{
    /// <summary>
    /// Build the PDF bytes for a page storing <paramref name="scalars"/> in
    /// logical order (codes 'A', 'B', … map to the scalars one-to-one).
    /// </summary>
    public static byte[] Build(int[] scalars)
    {
        var codes = new char[scalars.Length];
        for (int i = 0; i < scalars.Length; i++) codes[i] = (char)(0x41 + i);
        var content = $"BT /F1 24 Tf 100 700 Td ({new string(codes)}) Tj ET";

        var entries = new StringBuilder();
        for (int i = 0; i < scalars.Length; i++)
            entries.Append($"<{0x41 + i:X2}> <{scalars[i]:X4}>\n");

        var cmap =
            "/CIDInit /ProcSet findresource begin\n" +
            "12 dict begin\n" +
            "begincmap\n" +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
            "/CMapName /Adobe-Identity-UCS def\n" +
            "/CMapType 2 def\n" +
            "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n" +
            $"{scalars.Length} beginbfchar\n{entries}endbfchar\n" +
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
