using System.IO.Compression;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Rendering.Differential;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Renderer.RendererTestHelpers;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// #2199: the content-stream walker dropped the <c>null</c>, <c>true</c> and
/// <c>false</c> literals inside arrays. pdf.js issue14256.pdf image #8 gives
/// <c>/F [/AHx /Fl] /DP [null &lt;&lt;/Predictor 15 …&gt;&gt;]</c>; losing the
/// <c>null</c> moved the predictor onto the first filter and the image drew as
/// noise. Abbreviated-over-full key precedence was already right (mutool and
/// Ghostscript agree on all nine Table 92 pairs, in both orders).
/// </summary>
[Trait("Kind", "Oracle")]
public class InlineImageArrayLiteralTests
{
    // A 2x1 DeviceGray row with the PNG Sub predictor: tag 1, then 0x80, 0x10.
    // With the predictor the pixels are 0x80, 0x90; without it they are the raw
    // bytes 0x01, 0x80 (the tag byte read as a pixel). The left pixel tells them apart.
    internal const byte WithPredictorLeft = 0x80;
    internal const byte WithoutPredictorLeft = 0x01;

    private static string FlateHex()
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(new byte[] { 1, 0x80, 0x10 });
        return Convert.ToHexString(ms.ToArray()) + ">";
    }

    internal static string Content() =>
        "q 100 0 0 100 0 0 cm BI /W 2 /H 1 /BPC 8 /CS /G /F [/AHx /Fl] " +
        "/DP [null << /Predictor 15 /Colors 1 /BitsPerComponent 8 /Columns 2 >>] " +
        "/DecodeParms [null null] ID " + FlateHex() + " EI Q";

    internal static byte LeftPixel(SKBitmap bitmap) => bitmap.GetPixel(bitmap.Width / 4, bitmap.Height / 2).Red;

    [Fact]
    public void NullInDecodeParmsArray_ExciseAppliesThePredictorAsMutoolDoes()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool is required");
        var pdf = CreatePdfWithContentAndPageSize(Content(), width: 100, height: 100);
        var path = Path.Combine(Path.GetTempPath(), $"excise-2199-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            using var reference = MutoolReferenceRenderer.RenderPage(path, 1, 72);
            reference.Should().NotBeNull();
            ((int)LeftPixel(reference!)).Should().BeCloseTo(WithPredictorLeft, 4,
                "mutool is the oracle: /DP's second element is the Flate predictor");

            using var doc = PdfDocument.Open(pdf);
            using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1),
                new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });
            ((int)LeftPixel(bitmap)).Should().BeCloseTo(WithPredictorLeft, 4,
                $"without the null the predictor lands on /AHx and the left pixel is {WithoutPredictorLeft}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NullInDecodeParmsArray_SurvivesARewriteThatMutoolRenders()
    {
        // Redaction rewrites the content stream from the parsed operators. A
        // dropped null would be written as /DP [<<…>>] and break the image in
        // every viewer, not just excise.
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool is required");
        var parsed = new ContentStreamParser(Encoding.ASCII.GetBytes(Content())).Parse();
        var rewritten = Encoding.Latin1.GetString(new ContentStreamWriter().Write(parsed));
        var pdf = CreatePdfWithContentAndPageSize(rewritten, width: 100, height: 100);
        var path = Path.Combine(Path.GetTempPath(), $"excise-2199-rw-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            using var reference = MutoolReferenceRenderer.RenderPage(path, 1, 72);
            reference.Should().NotBeNull();
            ((int)LeftPixel(reference!)).Should().BeCloseTo(WithPredictorLeft, 4,
                "the rewritten stream must still hand the predictor to the Flate filter");
        }
        finally
        {
            File.Delete(path);
        }
    }
}

/// <summary>
/// #2199 in the push gate: excise's own render of the fixture whose expected
/// pixel <see cref="InlineImageArrayLiteralTests"/> pins against mutool.
/// </summary>
[Trait("Kind", "Unit")]
public class InlineImageArrayLiteralRenderTests
{
    [Fact]
    public void NullInDecodeParmsArray_PredictorReachesTheFlateFilter()
    {
        var pdf = CreatePdfWithContentAndPageSize(InlineImageArrayLiteralTests.Content(), width: 100, height: 100);
        using var doc = PdfDocument.Open(pdf);
        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        ((int)InlineImageArrayLiteralTests.LeftPixel(bitmap)).Should().BeCloseTo(
            InlineImageArrayLiteralTests.WithPredictorLeft, 4,
            $"without the null the predictor lands on /AHx and the left pixel is {InlineImageArrayLiteralTests.WithoutPredictorLeft}");
    }
}
