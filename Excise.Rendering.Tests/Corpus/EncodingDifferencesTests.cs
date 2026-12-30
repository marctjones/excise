using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using System.IO;
using Xunit;

namespace Excise.Rendering.Tests.Corpus;

/// <summary>
/// Regression tests for the /Encoding dictionary + /Differences code path in
/// <see cref="SkiaRenderer"/>. These hand-craft tiny PDFs where a non-printable
/// byte (e.g. 0x01) is mapped to a visible glyph name like /A via the /Encoding
/// dictionary's /Differences array. Without the fix those bytes decode as
/// control characters and draw nothing; with it they draw 'A'.
/// </summary>
[Trait("Kind", "Unit")]
public class EncodingDifferencesTests
{
    [Fact]
    public void DifferencesArray_MapsSubsetCode_ToVisibleGlyph()
    {
        // Content stream uses byte 0x01 (unprintable in WinAnsi). The font's
        // /Encoding dict remaps byte 1 to the glyph /A via /Differences.
        var content = "BT /F1 48 Tf 100 700 Td (\x01) Tj ET";
        var pdf = BuildPdfWithDifferences(content, differenceStartCode: 1, glyphName: "A");

        using var doc = PdfDocument.Open(pdf);
        var renderer = new SkiaRenderer();
        using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 150 });

        // Sample a band where the glyph should draw. The 'A' is at PDF coords
        // roughly (100, 700); at 150 DPI on an 8.5x11 page that's ~ (208, 192px
        // from top). Sweep a generous region to stay robust against font
        // metrics.
        bool foundInk = false;
        for (int y = 140; y < 260 && !foundInk; y++)
        {
            for (int x = 180; x < 320 && !foundInk; x++)
            {
                var p = bitmap.GetPixel(x, y);
                if (p.Red < 200 && p.Green < 200 && p.Blue < 200)
                    foundInk = true;
            }
        }

        foundInk.Should().BeTrue(
            "byte 0x01 remapped via /Differences to /A should render a visible 'A' glyph");
    }

    [Fact]
    public void NamedEncoding_WithoutDifferences_StillRendersCorrectly()
    {
        // Regression guard: the named-encoding fast path must not be broken by
        // the new dictionary code.
        var content = "BT /F1 48 Tf 100 700 Td (A) Tj ET";
        var pdf = BuildPdfWithWinAnsi(content);

        using var doc = PdfDocument.Open(pdf);
        var renderer = new SkiaRenderer();
        using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 150 });

        bool foundInk = false;
        for (int y = 140; y < 260 && !foundInk; y++)
        {
            for (int x = 180; x < 320 && !foundInk; x++)
            {
                var p = bitmap.GetPixel(x, y);
                if (p.Red < 200 && p.Green < 200 && p.Blue < 200)
                    foundInk = true;
            }
        }

        foundInk.Should().BeTrue("a plain WinAnsi 'A' must still render");
    }

    private static byte[] BuildPdfWithDifferences(string content, int differenceStartCode, string glyphName)
    {
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding 6 0 R >>",
            $"<< /Type /Encoding /BaseEncoding /WinAnsiEncoding /Differences [{differenceStartCode} "
                + $"/{glyphName}] >>",
        ], version: "1.4");
    }

    private static byte[] BuildPdfWithWinAnsi(string content)
    {
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }
}
