using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Core.Redaction.Recovery;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction.Recovery;

/// <summary>Text that a word was cut out of, beside text that only looks odd.</summary>
public sealed class BrokenTextTests
{
    // ── Links ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("https://www.irs.gov/-account", "https://www.irs.gov/[…]-account", "your")]
    [InlineData("https://www.irs.gov/view--account", "https://www.irs.gov/view-[…]-account", "your")]
    [InlineData("https://www.irs.gov/view_your_", "https://www.irs.gov/view_your_[…]", "account")]
    [InlineData("https://..example.com/a", "https://[…]..example.com/a", null)]
    public void ALink_WithTheWordInItsText(string address, string shown, string? word)
    {
        var broken = Scan(Link(address, "View your account")).Should().Contain(b => b.Shown == shown).Which;

        broken.Kind.Should().Be("link");
        broken.PageNumber.Should().Be(1);
        broken.Words.Should().Equal(word == null ? [] : [word]);
    }

    [Fact]
    public void ALink_WithTheWholeAddressElsewhere()
    {
        var pdf = new RawPdf("See https://example.com/files/letter-holloway-2021.pdf for more");
        pdf.Set(3, RawPdf.Page("/Annots [<< /Type /Annot /Subtype /Link /Rect [10 10 20 20] /A << /S /URI /URI (https://example.com/files/letter--2021.pdf) >> >>]"));

        Scan(pdf.Build()).Should().ContainSingle().Which.Words.Should().Equal("holloway");
    }

    [Theory]
    [InlineData("https://www.irs.gov/your-account")]
    [InlineData("https://en.wikipedia.org/wiki/Alice_Corp._v._CLS_Bank_International")]
    [InlineData("https://example.com/a_-_b/")]
    [InlineData("https://example.com/---/b")]
    [InlineData("https://example.com/_layouts/start")]
    [InlineData("https://example.com/watch?v=-ab_")]
    [InlineData("mailto:jane.holloway@example.com")]
    [InlineData("page2.html")]
    public void AWholeLink_IsNotListed(string address) => Scan(Link(address, "View your account")).Should().BeEmpty();

    // ── Scripts ───────────────────────────────────────────────────────

    [Theory]
    [InlineData("app.rt('Hello');", "ale")]
    [InlineData("app.('Hello');", "alert")]
    [InlineData("var f = ('Total').value;", "getField")]
    [InlineData("('SUM', new Array('A', 'B'));", "AFSimple_Calculate")]
    [InlineData(" (var i = 0; i < 3; i++) { app.beep(i); }", "for")]
    [InlineData("if (event.value > 3) { app.beep(0); } el { app.beep(1); }", null)]
    [InlineData("var x = 1; swh (x) { case 1: app.beep(0); }", "itc")]
    [InlineData("var  = 5; app.beep(holloway);", "holloway")]
    [InlineData("AFNumber_Fat(2, 0);", "orm")]
    public void AScript_SuggestsTheMissingPart(string script, string? word)
    {
        var broken = Scan(Script(script));

        if (word == null) broken.Should().ContainSingle("it no longer reads");
        else broken.SelectMany(b => b.Words).Should().Contain(word);
        broken.Should().OnlyContain(b => b.Kind == "script");
    }

    [Theory]
    [InlineData("app.alert('Hello');")]
    [InlineData("var total = 1; this.getField('A').value = total; mine(total); function mine(t) { return t; }")]
    [InlineData("let a = `x`; const f = () => a;")]
    [InlineData("var n = items[0].@name.toString();")]
    [InlineData("// app.rt(\n'app.rt('; /* for ( */")]
    [InlineData("event.value = ('a' + event.value).toUpperCase();")]
    public void AWholeScript_IsNotListed(string script) => Scan(Script(script)).Should().BeEmpty();

    [Theory]
    [InlineData("Applicant ", "Applicant name", "field name")]
    [InlineData("Applicant name", "Applicant ", "script")]
    public void AScriptAndAField_ThatNoLongerAgree(string field, string asked, string kind)
    {
        var pdf = Script($"this.getField('{asked}').value = 1;", $"/AcroForm << /Fields [<< /FT /Tx /T ({field}) >>] >>");

        Scan(pdf).Should().Contain(b => b.Kind == kind && b.Words.SequenceEqual(new[] { "name" }));
    }

    // ── Names ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("spouse__first", "applicant_name_first", "", "name")]       // built the same way
    [InlineData("spouse_na_", "spouse_na_maiden", "", "maiden")]            // a similar name
    [InlineData("date__birth", "city", "Date of birth", null)]              // "of" is too short to be cut
    [InlineData("letter__case", "city", "Letter in the Holloway case", null)]
    [InlineData("letter__case", "city", "Letter Holloway case", "Holloway")]
    [InlineData("undefined_", "undefined_2", "", null)]                     // Acrobat's own names
    [InlineData("Text1_", "Text2", "A box", null)]
    public void AName_IsListedWhenSomethingFillsTheHole(string name, string other, string tooltip, string? word)
    {
        var pdf = new RawPdf();
        pdf.Set(1, $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [<< /FT /Tx /T ({name}) /TU ({tooltip}) >> << /FT /Tx /T ({other}) >>] >> >>");

        Scan(pdf.Build()).SelectMany(b => b.Words).Should().Equal(word == null ? [] : [word]);
    }

    [Fact]
    public void ADestination_ThatNoLongerHasTheNameALinkUses()
    {
        var pdf = new RawPdf();
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /Dests << /claim-of- [3 0 R /Fit] >> >>");
        pdf.Set(3, RawPdf.Page("/Annots [<< /Type /Annot /Subtype /Link /Rect [10 10 20 20] /Dest /claim-of-holloway >>]"));

        Scan(pdf.Build()).Should().Contain(b => b.Kind == "destination name" && b.Words.Contains("holloway"));
    }

    // ── Attached data ─────────────────────────────────────────────────

    [Theory]
    [InlineData("a.xml", "<r><applicant_>1</applicant_name></r>", "name")]
    [InlineData("a.xml", "<r><>1</holloway></r>", "holloway")]
    [InlineData("a.xml", "<r><p><tax>1</tax></p><p><taxNumber>1</taxNumber></p><p><taxNumber>1</taxNumber></p></r>", "Number")]
    [InlineData("a.json", """[{"claim_":1},{"claim_name":2},{"claim_name":3}]""", "name")]
    [InlineData("a.xml", "<r><p><tax>1</tax></p><p><tax>1</tax></p></r>", null)]
    [InlineData("a.html", "<html><body><p>One<p>Two<table><tr><th>A<td>1</table></body></html>", null)]
    [InlineData("a.txt", "claim_ claim_name", null)]
    public void AttachedData(string name, string content, string? word)
    {
        var pdf = new RawPdf();
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(a) 7 0 R] >> >> >>");
        pdf.Set(7, $"<< /Type /Filespec /F ({name}) /UF ({name}) /EF << /F 8 0 R >> >>");
        pdf.SetStream(8, "/Type /EmbeddedFile", content);

        Scan(pdf.Build()).SelectMany(b => b.Words).Distinct().Should().Equal(word == null ? [] : [word]);
    }

    [Theory]
    [InlineData("BrokenLink", "your")]
    [InlineData("BrokenScript", "alert")]
    [InlineData("BrokenFieldName", "name")]
    public void TheFixtures_GiveTheMissingWord(string fixture, string word) =>
        Scan(FailureModeFixtures.VariantsFor("text-broken-by-a-cut").Single(variant => variant.Name == fixture).Build!())
            .Should().Contain(broken => broken.Words.Contains(word));

    // ── In a report ───────────────────────────────────────────────────

    [Theory]
    [InlineData(48, true)]      // "holloway" is 47.3 points wide in Helvetica 12
    [InlineData(90, false)]
    public void AWordThatFitsAMark_IsLinkedToIt(int width, bool fits)
    {
        var report = RecoveryScanner.Scan(BesideAMark(width));

        var finding = report.AllFindings.Should().ContainSingle(f => f.Channel == RecoveryScanner.Channels.BrokenText).Which;
        finding.Confidence.Should().Be(RecoveryConfidence.Candidate);
        finding.Candidates.Should().Equal("holloway");
        (finding.MarkId != null).Should().Be(fits);
        RecoveryFindingClassifier.Classify(finding).Should().Be(
            fits ? RecoveryFindingClass.RedactionResidue : RecoveryFindingClass.DocumentFurniture);
        RecoveryFindingClassifier.HasLeftBehindText(report).Should().BeFalse("a guess is not recovered text");
    }

    // ── Files ─────────────────────────────────────────────────────────

    private static BrokenText[] Scan(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return [.. BrokenTextRecovery.Scan(document,
            CarrierTextRecovery.ScanForBrokenText(document, TestContext.Current.CancellationToken),
            reason => Assert.Fail(reason), TestContext.Current.CancellationToken)];
    }

    private static byte[] Link(string address, string text)
    {
        var pdf = new RawPdf(text);
        pdf.Set(3, RawPdf.Page($"/Annots [<< /Type /Annot /Subtype /Link /Rect [70 710 300 740] /A << /S /URI /URI ({address}) >> >>]"));
        return pdf.Build();
    }

    private static byte[] Script(string script, string catalog = "", string text = "Ordinary page text")
    {
        var pdf = new RawPdf(text);
        pdf.Set(1, $"<< /Type /Catalog /Pages 2 0 R /OpenAction << /S /JavaScript /JS 7 0 R >> {catalog} >>");
        pdf.SetStream(7, "", script);
        return pdf.Build();
    }

    internal static byte[] BesideAMark(int width)
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page("/Annots [<< /Type /Annot /Subtype /Link /Rect [10 10 20 20] "
            + "/A << /S /URI /URI (https://example.com/claim--file) >> >> << /Type /Annot /Subtype /Link /Rect [10 30 20 40] "
            + "/A << /S /URI /URI (https://example.com/claim-holloway-file) >> >>]"));
        pdf.SetStream(5, "", $"{RawPdf.ShowText("Claim of")} 0 g 130 717 {width} 13 re f BT /F1 12 Tf {131 + width} 720 Td (against the city) Tj ET");
        return pdf.Build();
    }
}
