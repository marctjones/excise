using System;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Differential;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// #2236: a JPXDecode image whose PDF <c>/ColorSpace</c> is <c>/Indexed</c>, judged by mutool.
/// The dictionary's colour space overrides the JPX colour information (ISO 32000-2 §7.4.9),
/// so the samples are indices into the PDF lookup and its base space. excise let
/// <c>opj_decompress</c> apply the JP2 <c>pclr</c> palette and drew the result as display RGB:
/// the PDF lookup and its ICC base never applied.
/// </summary>
[Trait("Kind", "Oracle")]
public class JpxIndexedOracleTests
{
    private const int Dpi = 72;

    /// <summary>
    /// pdfjs issue12213 p1: a 4-bit logo with a 16-entry pclr and
    /// <c>[/Indexed [/ICCBased ..] 15 &lt;lookup&gt;]</c>. mutool draws black text and a blue
    /// shield; excise drew light cyan and no black.
    /// </summary>
    [Fact]
    public void Issue12213_IndexedJpx_UsesThePdfLookup_AsMutoolDoes()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "pdfjs", "issue12213.pdf");
        Assert.SkipWhen(path == null, "gitignored pdfjs corpus not present (issue12213.pdf)."); // [requires: corpus:pdfjs]
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");

        // Antialiased 1-px text strokes differ pixel by pixel even between the references
        // (Ghostscript and mutool disagree by more than 64 levels on over half the logo), so
        // compare how much of the page each draws dark and how much blue. At 150 dpi the
        // 684-px image is not downsampled, and mutool, Ghostscript and pdftocairo agree on
        // both counts within 5 %; at 72 dpi mutool's downsampling draws 40 % less black.
        const int dpi = 150;
        using var mutool = MutoolReferenceRenderer.RenderPage(path!, 1, dpi)!;
        using var excise = Render(path!, dpi);
        var (mutoolDark, mutoolBlue) = Classes(mutool);
        var (exciseDark, exciseBlue) = Classes(excise);
        mutoolDark.Should().BeGreaterThan(2000, "fixture sanity: mutool draws the text black");
        mutoolBlue.Should().BeGreaterThan(600, "fixture sanity: mutool draws the shield blue");
        exciseDark.Should().BeInRange((int)(mutoolDark * 0.85), (int)(mutoolDark * 1.15),
            $"excise draws as much black text as mutool ({mutoolDark} px)");
        exciseBlue.Should().BeInRange((int)(mutoolBlue * 0.85), (int)(mutoolBlue * 1.15),
            $"excise draws as much blue shield as mutool ({mutoolBlue} px)");
    }

    private static (int Dark, int Blue) Classes(SKBitmap bitmap)
    {
        int dark = 0, blue = 0;
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var c = bitmap.GetPixel(x, y);
                if (c.Red < 96 && c.Green < 96 && c.Blue < 96)
                    dark++;
                else if (c.Blue > c.Red + 80 && c.Blue > 150)
                    blue++;
            }
        }

        return (dark, blue);
    }

    /// <summary>
    /// Ghent GWG172 p1: <c>[/Indexed [/ICCBased ..] 0 &lt;72 f7 0d&gt;]</c> with a one-entry pclr
    /// of the same value. Drawn right, the image and its surround are one colour, so the
    /// "X" the patch hides does not show. excise drew the raw lookup (121, 248, 14), without
    /// its ICC base, against a surround of (83, 189, 14). mutool and pdftocairo differ by
    /// about 15 in green here, so the colour is checked loosely and the uniformity tightly.
    /// </summary>
    [Fact]
    public void Gwg172_IndexedJpxWithIccBase_IsOneColourWithItsSurround_AsMutoolDraws()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "ghent", "extracted", "patches", "Ghent_PDF_Output_Suite_V50_Patches",
            "Categories", "3-ICC-CMS", "Patches", "GWG172_JPEG2000_compression_ICCBasedRGB_x4.pdf");
        Assert.SkipWhen(path == null, "gitignored Ghent corpus not present (GWG172_JPEG2000_compression_ICCBasedRGB_x4.pdf)."); // [requires: corpus:ghent]
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");

        using var mutool = MutoolReferenceRenderer.RenderPage(path!, 1, Dpi)!;
        using var excise = Render(path!);

        // The green square, located in mutool's render and shrunk by 3 px off its antialiased edge.
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (var y = 0; y < mutool.Height; y++)
        {
            for (var x = 0; x < mutool.Width; x++)
            {
                var m = mutool.GetPixel(x, y);
                if (m.Green > m.Red + 60 && m.Green > m.Blue + 60)
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
            }
        }

        (right - left).Should().BeGreaterThan(40, "fixture sanity: mutool draws the green patch");
        int minR = 255, maxR = 0, minG = 255, maxG = 0, minB = 255, maxB = 0, worst = 0, mutoolSpread = 0;
        var centre = mutool.GetPixel((left + right) / 2, (top + bottom) / 2);
        for (var y = top + 3; y <= bottom - 3; y++)
        {
            for (var x = left + 3; x <= right - 3; x++)
            {
                var e = excise.GetPixel(x, y);
                (minR, maxR) = (Math.Min(minR, e.Red), Math.Max(maxR, e.Red));
                (minG, maxG) = (Math.Min(minG, e.Green), Math.Max(maxG, e.Green));
                (minB, maxB) = (Math.Min(minB, e.Blue), Math.Max(maxB, e.Blue));
                worst = Math.Max(worst, Distance(e, mutool.GetPixel(x, y)));
                mutoolSpread = Math.Max(mutoolSpread, Distance(mutool.GetPixel(x, y), centre));
            }
        }

        // mutool's own patch is not perfectly flat (the image and the vector surround
        // convert through different ICC paths); excise may be a few levels less flat.
        mutoolSpread.Should().BeLessThan(24, "fixture sanity: mutool draws no X");
        Math.Max(maxR - minR, Math.Max(maxG - minG, maxB - minB)).Should().BeLessThanOrEqualTo(mutoolSpread + 8,
            $"the image must be one colour with its surround (no X): excise spans " +
            $"R {minR}-{maxR}, G {minG}-{maxG}, B {minB}-{maxB}; mutool spread {mutoolSpread} around {centre}");
        worst.Should().BeLessThanOrEqualTo(24, "excise's patch colour must be near mutool's");
    }

    private static SKBitmap Render(string path, int dpi = Dpi)
    {
        using var doc = PdfDocument.Open(path);
        return new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = dpi, BackgroundColor = SKColors.White });
    }

    private static int Distance(SKColor a, SKColor b)
        => Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));
}
