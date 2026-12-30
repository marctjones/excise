using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>
/// #2077: a page's annotation and link parsers build the catalog's named-destination map only when a link names
/// its destination (it walks the whole name tree; counting redaction marks over a 455-page book built it 455
/// times). The laziness must not change what a named link resolves to.
/// </summary>
public class LazyNamedDestinationTests
{
    private static PdfDocument Open(string page1Annots)
    {
        return PdfDocument.Open(RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R /Dests << /Chap2 [4 0 R /Fit] >> >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] {page1Annots} >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>"
        ], version: "1.4"));
    }

    [Fact]
    public void ALinkThatNamesItsDestination_StillResolvesToThePage()
    {
        var doc = Open("/Annots [<< /Type /Annot /Subtype /Link /Rect [10 10 100 30] /Dest /Chap2 >>]");

        var links = doc.GetPage(1).GetLinks();

        links.Should().ContainSingle().Which.DestinationPage.Should().Be(2);
    }

    [Fact]
    public void AnnotationsWithNoNamedLink_ParseWithoutTheMap()
    {
        var doc = Open("/Annots [<< /Type /Annot /Subtype /Text /Rect [10 10 20 20] /Contents (note) >> << /Type /Annot /Subtype /Redact /Rect [30 30 60 60] >>]");

        var annots = doc.GetPage(1).GetAnnotations();

        annots.Should().HaveCount(2);
        annots.Count(a => a.Subtype == PdfAnnotationSubtype.Redact).Should().Be(1);
    }
}
