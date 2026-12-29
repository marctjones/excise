using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>Which appearances an annotation stores, and which one is painted (#2898).</summary>
public class AnnotationAppearancesTests
{
    [Fact]
    public void All_ListsEveryModeAndState_AndEntriesNoReaderShows()
    {
        using var document = With("/AP << /X 8 0 R /D 9 0 R /N << /On 8 0 R /Off 9 0 R /Bad 1 >> >>");

        AnnotationAppearances.All(document, Only(document))
            .Select(a => (a.Mode, a.State, a.ObjectNumber))
            .Should().Equal(("N", "On", 8), ("N", "Off", 9), ("D", null, 9), ("X", null, 8));
    }

    [Theory]
    [InlineData("/AP << /N 8 0 R >>", 8)]
    [InlineData("/AP << /N 8 0 R >> /AS /Off", 8)]
    [InlineData("/AP << /N << /On 8 0 R /Off 9 0 R >> >> /AS /Off", 9)]
    [InlineData("/AP << /N << /On 8 0 R /Off 9 0 R >> >> /AS /Other", 0)]
    [InlineData("/AP << /N << /On 8 0 R /Off 9 0 R >> >>", 0)]
    [InlineData("/AP << /N << /On 8 0 R >> >>", 8)]
    [InlineData("/AP << /D 8 0 R >>", 0)]
    [InlineData("", 0)]
    public void Shown_IsTheNormalOne_InTheStateTheAnnotationIsIn(string entries, int expected)
    {
        using var document = With(entries);

        var shown = AnnotationAppearances.Shown(document, Only(document));

        ReferenceEquals(shown, expected == 0 ? null : document.GetObject(expected)).Should().BeTrue();
    }

    private static PdfDocument With(string entries)
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page("/Annots [7 0 R]"));
        pdf.Set(7, $"<< /Type /Annot /Subtype /Stamp /Rect [10 10 90 40] {entries} >>");
        pdf.SetStream(8, "/Type /XObject /Subtype /Form /BBox [0 0 80 30]", "0 0 80 30 re f");
        pdf.SetStream(9, "/Type /XObject /Subtype /Form /BBox [0 0 80 30]", "0 0 40 30 re f");
        return PdfDocument.Open(pdf.Build());
    }

    private static PdfDictionary Only(PdfDocument document) => RedactionObjectGraph.Annotations(document).Single();
}
