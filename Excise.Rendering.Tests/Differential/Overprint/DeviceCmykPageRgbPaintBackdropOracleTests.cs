using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Overprint;

/// <summary>
/// #2250: on a page whose own <c>/Group</c> is <c>/CS /DeviceCMYK</c>, a shading
/// painted by Skia in RGB, then a <c>0 0 0 1 K</c> hairline across it. The stroke
/// composites in CMYK against the retained backdrop; where that backdrop never
/// learned about the shading it read white, and the stroke's anti-aliased band
/// came out light over the dark shading (pdf.js bug1703683_page2_reduced's seams).
///
/// <para>Judge: mutool. In the band around the stroke, each pixel's change
/// against the paint beside the stroke must lie within <see cref="Tolerance"/>
/// levels of mutool's.</para>
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class DeviceCmykPageRgbPaintBackdropOracleTests
{
    private const int Dpi = 72;

    [Theory]
    [InlineData("sh")]
    [InlineData("pattern")]
    [InlineData("rgbFill")]
    public void BlackHairlineOverRgbPaint_KeepsThePaintUnderItsEdges(string paint)
    {
        var pdf = BuildPdf(paint);
        var mutool = RenderMutool(pdf);
        using var excise = RenderExcise(pdf);

        // Each renderer's change against the paint 12 rows above the stroke, so a
        // difference in how the paint itself is colour-managed (mutool blends the
        // DeviceRGB paint through the page's DeviceCMYK space) does not count.
        var worst = 0;
        var worstAt = (X: 0, Y: 0);
        var bad = 0;
        for (var y = 96; y <= 104; y++)
        {
            for (var x = 40; x < 160; x++)
            {
                var delta = Delta(
                    Change(excise.GetPixel(x, y), excise.GetPixel(x, ReferenceRow)),
                    Change(mutool.GetPixel(x, y), mutool.GetPixel(x, ReferenceRow)));
                if (delta > Tolerance)
                    bad++;
                if (delta > worst)
                {
                    worst = delta;
                    worstAt = (x, y);
                }
            }
        }

        bad.Should().Be(0,
            "the stroke must change the paint as mutool's does; worst {0} at {1}: excise {2} over {3}, mutool {4} over {5}",
            worst,
            worstAt,
            excise.GetPixel(worstAt.X, worstAt.Y),
            excise.GetPixel(worstAt.X, ReferenceRow),
            mutool.GetPixel(worstAt.X, worstAt.Y),
            mutool.GetPixel(worstAt.X, ReferenceRow));
    }

    private const int ReferenceRow = 88;

    // The seam was 240 levels. What is left (up to 46, on saturated blue) is the
    // RGB -> CMYK -> RGB round trip of the folded-in paint: CmykConverter.FromRgb is
    // the naive k = 1 - max, not the inverse of the SWOP table DeviceCmykToRgb
    // uses (#2193, parked).
    private const int Tolerance = 64;

    private static (int R, int G, int B) Change(SKColor pixel, SKColor reference)
        => (pixel.Red - reference.Red, pixel.Green - reference.Green, pixel.Blue - reference.Blue);

    private static int Delta((int R, int G, int B) a, (int R, int G, int B) b)
        => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    private static SKBitmap RenderExcise(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
    }

    private static SKBitmap RenderMutool(byte[] pdf)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var path = Path.Combine(Path.GetTempPath(), $"excise-2250-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
            mutool.Should().NotBeNull("mutool must render the synthetic page");
            return mutool!;
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// A dark DeviceRGB axial shading (or a dark DeviceRGB fill) over 20..180,
    /// then a 0.3-wide <c>0 0 0 1 K</c> line that climbs one point across the page.
    /// The slant keeps its anti-aliased edges: an upright line this thin is drawn as
    /// one solid row of pixels (#2595), which never blends with the paint under it.
    /// </summary>
    private static byte[] BuildPdf(string paint)
    {
        var painting = paint switch
        {
            "sh" => "q 20 20 160 160 re W n /Sh sh Q\n",
            "pattern" => "/Pattern cs /P scn 20 20 160 160 re f\n",
            _ => "0 0 0.5 rg 20 20 160 160 re f\n",
        };
        var content = painting + "0 0 0 1 K 0.3 w 20 100 m 180 101 l S\n";
        const string shading =
            "<< /ShadingType 2 /ColorSpace /DeviceRGB /Coords [20 0 180 0] " +
            "/Function << /FunctionType 2 /Domain [0 1] /C0 [0 0 0.4] /C1 [0 0.2 0.6] /N 1 >> >>";

        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R " +
            "/Group << /S /Transparency /CS /DeviceCMYK >> " +
            $"/Resources << /Shading << /Sh {shading} >> " +
            $"/Pattern << /P << /PatternType 2 /Shading {shading} >> >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
        };

        var latin1 = Encoding.Latin1;
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new long[objects.Count + 1];
        for (var i = 0; i < objects.Count; i++)
        {
            offsets[i + 1] = latin1.GetByteCount(sb.ToString());
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = latin1.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= objects.Count; i++)
            sb.Append($"{offsets[i]:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Root 1 0 R /Size {objects.Count + 1} >>\nstartxref\n{xref}\n%%EOF\n");
        return latin1.GetBytes(sb.ToString());
    }
}
