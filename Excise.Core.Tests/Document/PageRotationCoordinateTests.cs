using System;
using System.IO;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>
/// #356: PdfPage.ToContentStreamCoordinates must map a visual-space rectangle
/// (top-left origin, y-down, rotated dimensions) into content-stream space
/// (MediaBox bottom-left origin, y-up) correctly for every /Rotate value.
/// A plain Y-flip is only right at 0°; at 90/180/270 it redacts the wrong
/// region. Examples use MediaBox [0 0 100 200] and a 10×20 box at the visual
/// top-left corner so each rotation lands in a distinct, hand-checkable place.
/// </summary>
public class PageRotationCoordinateTests
{
    // Visual box: x ∈ [0,10], y ∈ [0,20] (y measured downward from the top).
    private static PdfRectangle VisualTopLeftBox() => new(0, 0, 10, 20);

    /// <summary>#2324: a page turned for viewing maps exactly as one rotated in the file, and the file keeps its own /Rotate.</summary>
    [Theory]
    [InlineData(0, 90)]
    [InlineData(90, 180)]
    [InlineData(270, 90)]
    [InlineData(0, -90)]
    public void TurnedForView_MapsLikeARotatedPage_AndWritesNothing(int rotate, int turn)
    {
        var page = PageWith(rotate);
        var turned = page.TurnedForView(turn);
        var rotated = PageWith(((rotate + turn) % 360 + 360) % 360);

        turned.Rotation.Should().Be(rotated.Rotation);
        turned.VisualWidth.Should().Be(rotated.VisualWidth);
        turned.ToContentStreamCoordinates(VisualTopLeftBox())
            .Should().Be(rotated.ToContentStreamCoordinates(VisualTopLeftBox()));
        page.Rotation.Should().Be(rotate);
        turned.Invoking(p => p.Rotation = 0).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Rotate0_IsPlainYFlip()
    {
        var page = PageWith(rotate: 0);
        var c = page.ToContentStreamCoordinates(VisualTopLeftBox()).Normalize();

        // Visual top-left → content top-left (y near the top = 200).
        c.Left.Should().Be(0);
        c.Right.Should().Be(10);
        c.Bottom.Should().Be(180);
        c.Top.Should().Be(200);
    }

    [Fact]
    public void Rotate90_SwapsAxesToBottomLeft()
    {
        var page = PageWith(rotate: 90);
        var c = page.ToContentStreamCoordinates(VisualTopLeftBox()).Normalize();

        // Clockwise 90°: visual top-left → content bottom-left; dims swap.
        c.Left.Should().Be(0);
        c.Bottom.Should().Be(0);
        c.Right.Should().Be(20);
        c.Top.Should().Be(10);
    }

    [Fact]
    public void Rotate180_MapsToBottomRight()
    {
        var page = PageWith(rotate: 180);
        var c = page.ToContentStreamCoordinates(VisualTopLeftBox()).Normalize();

        c.Left.Should().Be(90);
        c.Right.Should().Be(100);
        c.Bottom.Should().Be(0);
        c.Top.Should().Be(20);
    }

    [Fact]
    public void Rotate270_MapsToTopRight()
    {
        var page = PageWith(rotate: 270);
        var c = page.ToContentStreamCoordinates(VisualTopLeftBox()).Normalize();

        c.Left.Should().Be(80);
        c.Right.Should().Be(100);
        c.Bottom.Should().Be(190);
        c.Top.Should().Be(200);
    }

    [Theory]
    [InlineData(0, 100, 200)]
    [InlineData(90, 200, 100)]
    [InlineData(180, 100, 200)]
    [InlineData(270, 200, 100)]
    public void VisualDimensions_SwapForQuarterTurns(int rotate, double vw, double vh)
    {
        var page = PageWith(rotate);
        page.VisualWidth.Should().Be(vw);
        page.VisualHeight.Should().Be(vh);
    }

    [Fact]
    public void ContentRect_StaysWithinMediaBox_ForAllRotations()
    {
        // A visual rect that fits within the visual bounds of every rotation
        // (the 90/270 visual page is 200×100, so keep both axes ≤ 100) must
        // map inside the MediaBox regardless of rotation — never off-page.
        var visual = new PdfRectangle(30, 40, 60, 90);
        foreach (var rotate in new[] { 0, 90, 180, 270 })
        {
            var c = PageWith(rotate).ToContentStreamCoordinates(visual).Normalize();
            c.Left.Should().BeGreaterThanOrEqualTo(0);
            c.Bottom.Should().BeGreaterThanOrEqualTo(0);
            c.Right.Should().BeLessThanOrEqualTo(100);
            c.Top.Should().BeLessThanOrEqualTo(200);
        }
    }

    [Fact]
    public void NonZeroMediaBoxOrigin_IsOffsetCorrectly()
    {
        // MediaBox [10 20 110 220]: same 100×200 extent shifted by (10,20).
        var page = PageWith(rotate: 0, mediaBox: "[10 20 110 220]");
        var c = page.ToContentStreamCoordinates(new PdfRectangle(0, 0, 10, 20)).Normalize();

        c.Left.Should().Be(10);
        c.Right.Should().Be(20);
        c.Top.Should().Be(220);     // 20 (bottom) + 200 (height)
        c.Bottom.Should().Be(200);  // 220 - 20
    }

    [Theory]
    [InlineData(0, 10, 100, 20, 120)]
    [InlineData(90, 10, 20, 30, 30)]
    [InlineData(180, 50, 20, 60, 40)]
    [InlineData(270, 40, 110, 60, 120)]
    public void EffectiveCropBox_DrivesViewerMapping_ForEveryRotation(
        int rotate,
        double expectedLeft,
        double expectedBottom,
        double expectedRight,
        double expectedTop)
    {
        var page = PageWith(
            rotate,
            mediaBox: "[0 0 100 200]",
            cropBox: "[10 20 60 120]");
        var viewerRect = PdfPageRect.ViewerDips(
            page.PageNumber,
            x: 0,
            y: 0,
            width: 10,
            height: 20,
            renderDpi: 72);

        var content = PdfCoordinateMapper.ToContentPoints(page, viewerRect).ToPdfRectangle().Normalize();

        content.Left.Should().Be(expectedLeft);
        content.Bottom.Should().Be(expectedBottom);
        content.Right.Should().Be(expectedRight);
        content.Top.Should().Be(expectedTop);

        var roundTrip = PdfCoordinateMapper.ToViewerDips(
            page,
            PdfPageRect.FromContentPoints(page.PageNumber, content),
            renderDpi: 72);
        roundTrip.X.Should().BeApproximately(viewerRect.X, 0.001);
        roundTrip.Y.Should().BeApproximately(viewerRect.Y, 0.001);
        roundTrip.Width.Should().BeApproximately(viewerRect.Width, 0.001);
        roundTrip.Height.Should().BeApproximately(viewerRect.Height, 0.001);
    }

    /// <summary>
    /// The continuous view's tile clip (#846): the visual TOP band of a Letter
    /// page maps to a distinct content region under each /Rotate — the axis swap
    /// at 90/270 is what a visual-as-content clip got wrong. Expected regions are
    /// hand-derived from the rotation, first at the origin and then shifted by a
    /// non-zero MediaBox origin.
    /// </summary>
    [Theory]
    [InlineData(0, 0, 0, 612, 396, 0, 396, 612, 792)]
    [InlineData(90, 0, 0, 792, 306, 0, 0, 306, 792)]
    [InlineData(180, 0, 0, 612, 396, 0, 0, 612, 396)]
    [InlineData(270, 0, 0, 792, 306, 306, 0, 612, 792)]
    [InlineData(0, 10, 20, 612, 396, 0, 396, 612, 792)]
    [InlineData(90, 10, 20, 792, 306, 0, 0, 306, 792)]
    [InlineData(180, 10, 20, 612, 396, 0, 0, 612, 396)]
    [InlineData(270, 10, 20, 792, 306, 306, 0, 612, 792)]
    public void VisualTopBand_MapsToContentRegion_ForEveryRotation(
        int rotate, double ox, double oy, double vw, double vh,
        double left, double bottom, double right, double top)
    {
        var page = PageWith(rotate, mediaBox: $"[{ox} {oy} {ox + 612} {oy + 792}]");

        var content = PdfCoordinateMapper.ToContentPoints(
            page, PdfPageRect.VisualPoints(page.PageNumber, 0, 0, vw, vh)).ToPdfRectangle();

        content.Left.Should().BeApproximately(ox + left, 0.001);
        content.Bottom.Should().BeApproximately(oy + bottom, 0.001);
        content.Right.Should().BeApproximately(ox + right, 0.001);
        content.Top.Should().BeApproximately(oy + top, 0.001);
    }

    [Fact]
    public void EffectiveCropBox_ClampsToMediaBox_AndDefinesVisualDimensions()
    {
        var page = PageWith(
            rotate: 0,
            mediaBox: "[0 0 100 200]",
            cropBox: "[-10 -20 60 250]");

        page.EffectiveCropBox.Should().Be(new PdfRectangle(0, 0, 60, 200));
        page.VisualWidth.Should().Be(60);
        page.VisualHeight.Should().Be(200);
    }

    [Fact]
    public void EffectiveCropBox_UsesMediaBox_WhenCropIsDisjoint()
    {
        var page = PageWith(
            rotate: 90,
            mediaBox: "[0 0 100 200]",
            cropBox: "[300 300 400 400]");

        page.EffectiveCropBox.Should().Be(page.MediaBox.Normalize());
        page.VisualWidth.Should().Be(200);
        page.VisualHeight.Should().Be(100);
    }

    private static PdfPage PageWith(
        int rotate,
        string mediaBox = "[0 0 100 200]",
        string? cropBox = null)
    {
        var rotateEntry = rotate == 0 ? "" : $" /Rotate {rotate}";
        var cropBoxEntry = cropBox == null ? "" : $" /CropBox {cropBox}";
        var pdf = BuildOnePager(
            $"<< /Type /Page /Parent 2 0 R /MediaBox {mediaBox}{cropBoxEntry}{rotateEntry} /Contents 4 0 R >>",
            "");
        return PdfDocument.Open(pdf).GetPage(1);
    }

    private static byte[] BuildOnePager(string pageDict, string content)
    {
        using var ms = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); ms.Write(b, 0, b.Length); }

        var bodies = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            pageDict,
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
        };

        W("%PDF-1.4\n");
        var off = new long[bodies.Length + 1];
        for (int i = 0; i < bodies.Length; i++)
        {
            off[i + 1] = ms.Position;
            W($"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }
        long xref = ms.Position;
        W($"xref\n0 {bodies.Length + 1}\n0000000000 65535 f \n");
        for (int i = 1; i <= bodies.Length; i++) W($"{off[i]:D10} 00000 n \n");
        W($"trailer\n<< /Root 1 0 R /Size {bodies.Length + 1} >>\nstartxref\n{xref}\n%%EOF");
        return ms.ToArray();
    }
}
