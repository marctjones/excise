using System.Xml.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Text;
using Excise.Core.Xfa;
using Excise.TestSupport;

namespace Excise.Core.Tests.Xfa;

/// <summary>#2668: text a form sets narrower, and labels narrowed to fit their box, on shapes taken from IRS Form 941.</summary>
public class XfaNarrowTextTests
{
    private const string Title = "Employer Quarterly Federal Tax Return";

    /// <summary>The heading's box: one line high, and about 5% too narrow for the title in Helvetica Bold.</summary>
    private static string Label(string typeface, string attributes = "", string text = Title, string width = "258pt")
        => $"<draw name=\"Title\" x=\"1in\" y=\"1in\" w=\"{width}\" h=\"24pt\"><ui><textEdit/></ui><value><text>{text}</text></value>"
            + $"<font size=\"14pt\" typeface=\"{typeface}\" weight=\"bold\" {attributes}/><para vAlign=\"middle\"/></draw>";

    private static PdfDocument LayOut(string content)
    {
        var document = PdfDocument.Open(XfaTestForms.BuildPdf(XfaTestForms.Template(content, layout: "position")));
        var result = document.ApplyXfaLayout(null, TestContext.Current.CancellationToken);
        result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
        return document;
    }

    private static List<Letter> Letters(PdfDocument document)
        => document.GetPage(1).Letters.Where(l => !string.IsNullOrWhiteSpace(l.Value)).ToList();

    private static int LineCount(IEnumerable<Letter> letters)
        => letters.Select(l => Math.Round(l.GlyphRectangle.Bottom)).Distinct().Count();

    [Theory]
    [InlineData("95%", 0.95)]
    [InlineData("95", 0.95)]
    [InlineData("150%", 1.5)]
    [InlineData("0%", 1)]
    [InlineData("-90%", 1)]
    [InlineData("wide", 1)]
    public void AFontsHorizontalScale_SetsItsWidth(string value, double expected)
    {
        var font = XfaFontSpec.From(XElement.Parse($"<font typeface=\"Arial\" size=\"10pt\" fontHorizontalScale=\"{value}\"/>"), null);

        font.Width("Hamburg").Should().BeApproximately(PdfFont.Helvetica(10).MeasureWidth("Hamburg") * expected, 0.001);
    }

    [Fact]
    public void RichText_InheritsTheScale_AndCanChangeIt()
    {
        var body = XElement.Parse("<body xmlns=\"http://www.w3.org/1999/xhtml\"><p>a<span style=\"xfa-font-horizontal-scale:80%\">b</span></p></body>");

        var runs = XfaRichText.Paragraphs(body, XfaFontSpec.Default with { HorizontalScale = 0.9 }, null)[0].Runs;

        runs.Select(r => r.Font.HorizontalScale).Should().Equal(0.9, 0.8);
    }

    [Fact]
    public void ALabelInAFontTheFormLacks_IsNarrowedToFitItsBox()
    {
        using var document = LayOut(Label("ITC Franklin Gothic Std Book"));

        var letters = Letters(document);
        LineCount(letters).Should().Be(1);
        string.Concat(letters.Select(l => l.Value)).Should().Be(Title.Replace(" ", ""));
        letters.Max(l => l.GlyphRectangle.Right).Should().BeLessThanOrEqualTo(LabelLeft(document) + 258 + 1);
    }

    private static double LabelLeft(PdfDocument document) => Letters(document).Min(l => l.GlyphRectangle.Left);

    /// <summary>Arial has Helvetica's widths, so its wrapping is the author's; and a label far too long stays as it was.</summary>
    [Fact]
    public void ALabelWhoseWidthsAreKnown_OrThatIsFarTooLong_KeepsItsWidth()
    {
        using var known = LayOut(Label("Arial"));
        LineCount(Letters(known)).Should().Be(2);

        using var tooLong = LayOut(Label("ITC Franklin Gothic Std Book", width: "150pt"));
        LineCount(Letters(tooLong)).Should().Be(2);
    }

    [Theory]
    [InlineData("ITC Franklin Gothic Std Book", "")]
    [InlineData("Arial", "fontHorizontalScale=\"80%\"")]
    public void NarrowedText_IsFoundAndRedactedWhereItIsDrawn(string typeface, string attributes)
    {
        const string secret = "Quillfeather";
        const string text = "Employer " + secret + " Federal Tax Return";
        using var document = LayOut(Label(typeface, attributes, text, "245pt"));

        var letters = Letters(document);
        LineCount(letters).Should().Be(1);
        string.Concat(letters.Select(l => l.Value)).Should().Be(text.Replace(" ", ""));
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), secret).Should().NotBeEmpty("the check below must be able to see it");

        // The area of the secret's own letters: it must take them, and only them.
        var hidden = letters.GetRange("Employer".Length, secret.Length);
        var area = new PdfRectangle(hidden[0].GlyphRectangle.Left + 0.5, hidden[0].GlyphRectangle.Bottom,
            hidden[^1].GlyphRectangle.Right - 0.5, hidden[0].GlyphRectangle.Top);
        document.GetPage(1).RedactArea(area, RedactionOptions.Default with { DrawBox = false });

        var saved = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, secret).Should().BeEmpty();
        using var reopened = PdfDocument.Open(saved);
        string.Concat(Letters(reopened).Select(l => l.Value)).Should().Be("EmployerFederalTaxReturn");
    }
}
