using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Annotations;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Annotations;

/// <summary>
/// Render-mode evidence for the five annotation-subtypes.json subtypes not
/// covered by any row in tests/annotation-synthesis-policy.json (Popup,
/// Caret, Movie, Screen, Watermark) -- SelectSynthesis has no case for any of
/// them (AnnotationAppearancePolicy.cs), so they have no from-scratch drawing
/// and rely entirely on the GENERIC /AP normal-appearance path
/// (ResolveNormalAppearance + Form XObject paint) that every subtype shares.
/// This proves that generic path actually draws for each of these five
/// specific subtype tags, not just for the subtypes SelectSynthesis knows by
/// name.
/// </summary>
[Trait("Kind", "Unit")]
public class AnnotationAppearanceStreamRenderTests
{
    private const int PageSize = 100;

    [Theory]
    [InlineData("Popup")]
    [InlineData("Caret")]
    [InlineData("Movie")]
    [InlineData("Screen")]
    [InlineData("Watermark")]
    public void SubtypeWithNormalAppearanceStream_Renders(string subtype)
    {
        var path = WriteTemp(AnnotationWithApPdf(subtype));
        try
        {
            using var doc = PdfDocument.Open(path);
            using var bmp = new SkiaRenderer().RenderPage(doc.GetPage(1),
                new RenderOptions
                {
                    Dpi = 72,
                    AntiAlias = false,
                    BackgroundColor = SKColors.White,
                    ShowCommentAnnotations = true,
                    RevealHiddenAnnotations = true,
                });

            var c = bmp.GetPixel(PageSize / 2, PageSize / 2);
            (c.Red > 240 && c.Green < 15 && c.Blue < 15).Should().BeTrue(
                $"a /{subtype} annotation with a real /AP /N appearance stream must paint through the generic Form XObject path");
        }
        finally { File.Delete(path); }
    }

    private static byte[] AnnotationWithApPdf(string subtype)
    {
        const string apContent = "1 0 0 rg 0 0 100 100 re f";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 {PageSize} {PageSize}] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Annots [6 0 R] >>",
            RawPdf.Stream(""),
            RawPdf.Stream(apContent, $"/Type /XObject /Subtype /Form /BBox [0 0 {PageSize} {PageSize}]"),
            $"<< /Type /Annot /Subtype /{subtype} /Rect [0 0 {PageSize} {PageSize}] /AP << /N 5 0 R >> >>"
        ]);
    }

    private static string WriteTemp(byte[] bytes)
    {
        var p = Path.Combine(Path.GetTempPath(), $"excise-annot-ap-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(p, bytes);
        return p;
    }
}
