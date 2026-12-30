using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport.Content;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Typography;

/// <summary>
/// #2216: ISO 32000-2 §9.4.4 moves every glyph by (w0·Tfs + Tc + Tw)·Th,
/// whatever the font type. A non-embedded TrueType Arial with no /Widths was
/// positioned by the walker with Tc and drawn by the renderer without it, so
/// the ink drifted away from the selection and redaction boxes.
/// </summary>
public class StandardFontSpacingRenderTests
{
    private const int Dpi = 100;

    [Theory]
    [Trait("Kind", "Unit")]
    [InlineData("<< /Type /Font /Subtype /TrueType /BaseFont /Arial /Encoding /WinAnsiEncoding >>")]
    [InlineData("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")]
    public void CharSpacing_MovesEveryLaterGlyph(string fontDict)
    {
        // Eight glyphs: the last one's ink starts 7 x Tc = 14pt further right
        // with 2 Tc than with none. The ink of one glyph is the same either way.
        var shift = RightmostInkPt(fontDict, "2 Tc") - RightmostInkPt(fontDict, "0 Tc");
        shift.Should().BeApproximately(14, 1.0, "seven Tc advances of 2pt precede the last glyph");
    }

    private static double RightmostInkPt(string fontDict, string spacing)
    {
        var pdf = ContentStreamFixture.Build(
            $"BT /F1 24 Tf {spacing} 1 0 0 1 20 600 Tm (iiiiWWWW) Tj ET",
            fontObject: $"5 0 obj\n{fontDict}\nendobj\n");
        using var doc = PdfDocument.Open(pdf);
        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        for (var x = bitmap.Width - 1; x >= 0; x--)
            for (var y = 0; y < bitmap.Height; y++)
            {
                var p = bitmap.GetPixel(x, y);
                if (Math.Min(p.Red, Math.Min(p.Green, p.Blue)) < 160)
                    return x * 72.0 / Dpi;
            }
        throw new InvalidOperationException("no ink");
    }
}
