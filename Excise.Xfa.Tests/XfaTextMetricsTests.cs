using System.Xml.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Xfa;
using Excise.TestSupport;

namespace Excise.Core.Tests.Xfa;

/// <summary>#1824: where XFA text wraps and which of it survives, on shapes taken from IRCC's IMM 1344.</summary>
public class XfaTextMetricsTests
{
    private static XfaFontSpec Myriad(double size, bool bold = false, bool italic = false)
        => new("Myriad Pro", size, bold, italic, false, PdfColor.Black);

    /// <summary>
    /// The expected widths are Adobe's: Designer caches each text run's x offset in the template
    /// (<c>renderCache.textRun</c>), and a centred run's width is its box less twice that offset.
    /// </summary>
    [Theory]
    [InlineData("(DISPONIBLE EN FRANÇAIS - IMM 1344 F )", 7, true, 128.09)]
    [InlineData("Date of Birth", 7, false, 36.64)]
    [InlineData("YYYY-MM-DD", 6, false, 34.31)]
    public void MyriadWidth_IsTheWidthDesignerMeasured(string text, double size, bool bold, double expected)
        => Myriad(size, bold).Width(text).Should().BeApproximately(expected, 0.02);

    [Fact]
    public void OtherFaces_KeepTheirSubstitutesWidth()
        => (Myriad(10) with { Typeface = "Arial" }).Width("Hamburg").Should()
            .BeApproximately(PdfFont.Helvetica(10).MeasureWidth("Hamburg"), 0.001);

    private static List<XfaParagraph> Rich(string body) => XfaRichText.Paragraphs(
        XElement.Parse($"<body xmlns=\"http://www.w3.org/1999/xhtml\">{body}</body>"), XfaFontSpec.Default, null);

    private static string[] Lines(string body)
        => Rich(body).Select(p => string.Concat(p.Runs.Select(r => r.Text))).ToArray();

    /// <summary>The line counts are HTML's, as headless Chrome lays out the same paragraphs for pdf.js.</summary>
    [Fact]
    public void ABreakAtTheEndOfAParagraph_OpensNoFurtherLine()
    {
        Lines("<p>a</p><p><br/><br/><br/></p><p>b</p>").Should().Equal("a", "", "", "", "b");
        Lines("<p>a<br/></p><p>b</p>").Should().Equal("a", "b");
        Lines("<p>a</p><p/><p>b</p>").Should().Equal("a", "", "b");
        Lines("<p>a<br/><br/>b</p>").Should().Equal("a", "", "b");
    }

    [Fact]
    public void LinesAfterABreak_KeepTheParagraphsAlignmentAndSpacing()
    {
        var lines = Rich("<p style=\"text-align:center;margin-top:3pt;margin-bottom:5pt\">a<br/>b</p><p>c</p>");

        lines.Select(l => l.HAlign).Should().Equal("center", "center", null);
        lines.Select(l => l.SpaceBefore).Should().Equal(3, 0, 0);
        lines.Select(l => l.SpaceAfter).Should().Equal(0, 5, 0);
    }

    [Fact]
    public void AWordATenthOfAPointTooWide_StaysOnItsLine()
    {
        const string caption = "*Language preference for correspondence";
        var font = Myriad(7, bold: true);
        var paragraphs = XfaText.PlainParagraphs(caption, font);
        var budget = new XfaBudget(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        XfaText.Layout(paragraphs, 131.78, true, XfaParaSpec.Default, font, budget).Lines.Should().ContainSingle();
        XfaText.Layout(paragraphs, 131, true, XfaParaSpec.Default, font, budget).Lines.Should().HaveCount(2);
    }
}
