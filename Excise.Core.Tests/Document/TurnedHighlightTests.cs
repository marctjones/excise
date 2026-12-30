using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>#2968: a highlight on text that runs up or down in the page's own space stays on its line.</summary>
public class TurnedHighlightTests
{
    private static readonly PdfRectangle Tall = new(100, 100, 114, 400);
    private static readonly PdfRectangle Wide = new(100, 100, 400, 114);

    [Theory]
    // Text that says which way it runs, whatever the page does.
    [InlineData(0, "0 1 -1 0 111 105 Tm", true, 100, 97.2, 114, 402.8, "100 100")]
    [InlineData(90, "0 1 -1 0 111 105 Tm", true, 100, 97.2, 114, 402.8, "100 100")]
    [InlineData(90, "0 -1 1 0 103 395 Tm", true, 100, 97.2, 114, 402.8, "114 400")]
    [InlineData(90, "1 0 0 1 105 103 Tm", false, 97.2, 100, 402.8, 114, "100 114")]
    // A scan: as the page shows.
    [InlineData(90, null, true, 100, 97.2, 114, 402.8, "100 100")]
    [InlineData(270, null, true, 100, 97.2, 114, 402.8, "114 400")]
    [InlineData(180, null, false, 97.2, 100, 402.8, 114, "400 100")]
    [InlineData(0, null, false, 97.2, 100, 402.8, 114, "100 114")]
    public void AHighlight_CoversItsLine_AndStartsWhereTheTextDoes(
        int rotation, string? place, bool tall, double left, double bottom, double right, double top, string first)
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page($"/Rotate {rotation}"));
        pdf.SetStream(5, "", place == null ? "" : $"BT /F1 12 Tf {place} (Some words on a line) Tj ET");
        using var document = PdfDocument.Open(pdf.Build());

        var highlight = document.AddHighlightAnnotation(1, tall ? Tall : Wide);

        highlight.Rect.Left.Should().BeApproximately(left, 0.001);
        highlight.Rect.Bottom.Should().BeApproximately(bottom, 0.001);
        highlight.Rect.Right.Should().BeApproximately(right, 0.001);
        highlight.Rect.Top.Should().BeApproximately(top, 0.001);
        highlight.QuadPoints.Should().Equal(tall ? Tall : Wide);
        var points = highlight.RawDictionary.ResolveArray(document, "QuadPoints")!;
        $"{points.NumberAt(0, document)} {points.NumberAt(1, document)}".Should().Be(first);
        AnnotationLook.Of(document, highlight)!.Rect.Should().Be(highlight.Rect, "drawing it anew changes nothing");
    }
}
