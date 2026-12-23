using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Tests.Content;
using Excise.Core.Text;
using Xunit;

namespace Excise.Core.Tests.Text;

/// <summary>Copied text with its formatting, for apps that keep it (#2621).</summary>
public class CopiedFormattingTests
{
    // The size is in the text matrix ("1 Tf"), as many producers write it. "office" is broken over the
    // line end, and \256 is the "fi" ligature of the standard encoding.
    private const string Content =
        "BT /F1 1 Tf 12 0 0 12 72 700 Tm (The tenant signs the ) Tj /F2 1 Tf (final) Tj /F1 1 Tf ( lease at the attor-) Tj "
        + "12 0 0 12 72 686 Tm (ney of\\256ce on Monday & then the landlord signs) Tj "
        + "12 0 0 12 72 672 Tm (it too.) Tj "
        + "12 0 0 12 72 630 Tm (12 Main Street) Tj 12 0 0 12 72 616 Tm (Springfield) Tj ET";

    private const string Fonts = "/F2 << /Type /Font /Subtype /Type1 /BaseFont /Times-BoldItalic >>";

    private const string Link =
        "/Annots [<< /Type /Annot /Subtype /Link /Rect [70 612 200 627] /A << /S /URI /URI (https://example.com/?a=1&b=2) >> >>"
        + " << /Type /Annot /Subtype /Link /Rect [70 626 200 645] /A << /S /URI /URI (file:///etc/hosts) >> >>]";

    [Fact]
    public void HtmlAndRtf_SayTheSameWords_WithTheirStyleParagraphsAndWebLinks()
    {
        using var document = PdfDocument.Open(ContentStreamFixture.Build(
            Content, "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /StandardEncoding >>\nendobj\n",
            extraFontResources: Fonts, extraPageEntries: Link));
        var page = document.GetPage(1);
        var reading = TextSelectionEngine.SortReadingOrder(page.Letters);
        var selection = TextSelectionEngine.BuildSelection(
            reading, page.Letters, reading[0], reading[^1], TextSelectionEngine.EstimateColumnGap(reading));
        selection.Text.Should().Contain("attorney office");

        var (html, rtf) = CopiedFormatting.Build(
            [new CopiedPart(page, selection.Text, selection.TextLetters)], joinLines: true);

        WithoutSpaces(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]*>", ""))).Should().Be(WithoutSpaces(selection.Text));
        html.Should().Contain("<span style=\"font-family:'Times New Roman',serif;font-size:12pt\"><b><i>final </i></b></span>");
        html.Should().Contain("attorney office on Monday &amp; then the landlord signs it too.</span></p>", "a wrapped line runs on");
        html.Should().Contain("12 Main Street</span><br>", "an address keeps its lines, and a file: link is not carried");
        html.Should().Contain("<a href=\"https://example.com/?a=1&amp;b=2\">");
        html.Should().NotContain("file:");
        rtf.Should().Contain("\\fs24\\b\\i final }").And.Contain("HYPERLINK \"https://example.com/?a=1&b=2\"");

        static string WithoutSpaces(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
    }
}
