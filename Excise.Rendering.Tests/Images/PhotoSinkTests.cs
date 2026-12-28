using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Images;
using SkiaSharp;
using Xunit;
using static Excise.TestSupport.PhotoPageFixtures;

namespace Excise.Rendering.Tests.Images;

/// <summary>#2615: a render reports where the page's photos are, and only those.</summary>
[Trait("Kind", "Unit")]
public class PhotoSinkTests
{
    private static List<SKRect> PhotosOf(string content, PdfRectangleClip? clip = null)
    {
        using var document = PdfDocument.Open(Build(content));
        var drawn = new List<DrawnPicture>();
        using var bitmap = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions
        {
            Dpi = 72,
            ClipRect = clip is { } c ? new SKRect(c.Left, c.Bottom, c.Right, c.Top) : null,
            PhotoSink = drawn,
        });
        return drawn.Where(d => d.Verdict.IsPhoto).Select(d => d.Area).ToList();
    }

    private readonly record struct PdfRectangleClip(float Left, float Bottom, float Right, float Top);

    private static void ShouldBe(SKRect actual, double left, double top, double right, double bottom)
    {
        // Within a pixel of the 612 x 792 page.
        (actual.Left * 612).Should().BeApproximately((float)left, 1.01f);
        (actual.Top * 792).Should().BeApproximately((float)top, 1.01f);
        (actual.Right * 612).Should().BeApproximately((float)right, 1.01f);
        (actual.Bottom * 792).Should().BeApproximately((float)bottom, 1.01f);
    }

    [Fact]
    public void APhoto_IsReportedWhereItIsDrawn_FromTheTopOfThePage() =>
        ShouldBe(PhotosOf(Draw(Picture.Photo, 100, 492, 200, 100)).Should().ContainSingle().Subject, 100, 200, 300, 300);

    [Fact]
    public void ACroppedPhoto_IsReportedAsShown() =>
        ShouldBe(PhotosOf("150 500 50 40 re W n\n" + Draw(Picture.Photo, 100, 492, 200, 100)).Should().ContainSingle().Subject,
            150, 252, 200, 292);

    [Fact]
    public void ABandRender_ReportsItsPart_InPageFractions() =>
        ShouldBe(PhotosOf(Draw(Picture.Photo, 100, 492, 200, 100), new PdfRectangleClip(0, 542, 612, 792))
            .Should().ContainSingle().Subject, 100, 200, 300, 250);

    [Fact]
    public void ScansAndPicturesOnLightPaper_AreNotPhotos()
    {
        PhotosOf(Draw(Picture.Photo, 0, 0, 612, 792)).Should().BeEmpty("a picture as large as the page is the page");
        PhotosOf(Draw(Picture.OnPaper, 100, 492, 200, 100)).Should().BeEmpty("it would be a white box on a dark page");
        PhotosOf("q 200 0 0 100 100 492 cm\nBI /W 8 /H 2 /IM true /F /AHx ID AA55> EI Q\n").Should().BeEmpty("a stencil is ink");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(120)]
    [InlineData(255)]
    public void ASingleTone_IsNotAPhoto(byte shade)
    {
        using var bitmap = new SKBitmap(20, 20);
        bitmap.Erase(new SKColor(shade, shade, shade));

        PhotoReport.LooksLikePhoto(bitmap).Should().BeFalse();
    }
}
