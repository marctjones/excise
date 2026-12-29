using System.Text;
using AwesomeAssertions;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Tests.TestSupport;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Text.Segmentation;

/// <summary>
/// #2256: a string in a content stream that no operator draws kept the term in
/// the saved file, and redaction reported success. No reader shows these
/// strings, so a text oracle cannot see the leak: the oracle is
/// <see cref="SavedPdfLeakScanner"/>, which inflates streams and decodes every
/// string object itself (hex and escapes included). MuPDF's words before and
/// after prove the scrub changed nothing any reader draws.
/// </summary>
public class UnexecutedOperandCarrierTests
{
    private const string Term = "SECRET";
    private const string Row = "content-stream strings no operator draws";
    private const string Shown = "BT /F1 12 Tf 72 700 Td (Hello public) Tj ET ";

    // MuPDF draws each of these without complaint.
    public static TheoryData<string> Shapes() => new()
    {
        Shown + "(SECRET file) 1 0 0 1 0 0 cm",                  // a stray before a fixed arity
        Shown + "(SECRET file) w 0 0 m",                         // a string where a number goes
        Shown + "(SECRET file) 0 0 1 scn",                       // in a variable-arity operator
        Shown + "BX (SECRET file) xyz EX",                       // ended by a keyword that is no operator
        Shown + "(SECRET file)",                                 // at the end of the stream
        "BT /F1 12 Tf 72 700 Td <</K (SECRET file)>> (Hello public) Tj ET",
        "BT /F1 12 Tf 72 700 Td [(SECRET file)] (Hello public) Tj ET",
        "BT /F1 12 Tf 72 700 Td [(Hello public)] (SECRET file) TJ ET",     // after a TJ's array
        Shown + "<5345435245542066696c65> 1 0 0 1 0 0 cm",       // hex
        Shown + "(S\\105CRET file) 1 0 0 1 0 0 cm",             // an octal escape
        Shown + "q 10 0 0 10 50 50 cm (SECRET file) BI /W 1 /H 1 /BPC 8 /CS /G ID x EI Q",          // before BI
        Shown + "q 10 0 0 10 50 50 cm BI /W 1 /H 1 /BPC 8 /CS /G /Note (SECRET file) ID x EI Q",   // a key §8.9.7 does not define
        "/Span (SECRET file) BDC " + Shown + "EMC",              // a string where BDC takes its properties
        "(SECRET file) <<>> BDC " + Shown + "EMC",               // a string where BDC takes its tag
        Shown + "/Tag (SECRET file) DP",
        // #2257: comments, names and keywords nothing executes.
        Shown + "% SECRET file\n0 0 m",                         // a comment between operators
        Shown + "\n% SECRET file",                              // after the last operator
        "% SECRET file\n" + Shown,                              // before the first
        "BT /F1 12 Tf 72 700 Td [(Hello) % SECRET file\n( public)] TJ ET",   // inside an array
        Shown + Utf8("% café SECRET file\n") + "0 0 m",          // a UTF-8 comment
        Shown + "/SECRET 1 0 0 1 0 0 cm",                        // a name no operator takes
        Shown + "<</SECRET 1>> 1 0 0 1 0 0 cm",                  // a key of a dictionary no operator takes
        Shown + "q 10 0 0 10 50 50 cm BI /W 1 /H 1 /BPC 8 /CS /G /SECRET 1 ID x EI Q",   // an undefined inline image key
        Shown + "BX (a) SECRET EX 0 0 m",                        // a keyword that is no operator
        // Dropping only the keyword would hand (Other words) to the Tj, which
        // MuPDF and Poppler both show then; the word comparison catches it.
        "BT /F1 12 Tf 72 700 Td (Hello public) Tj BX (Other words) SECRET Tj EX ET",
        Shown + "/SECRET w",                                     // a name in a slot that takes a number
        Shown + "1 0 0 1 0 /SECRET cm",
        Shown + "[/SECRET] 0 d",
        Shown + "<</SECRET 1>> w",
        Shown + "<</K SECRET>> 1 0 0 1 0 0 cm",                  // a bareword a dictionary drops
    };

    private static string Utf8(string text) => Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(text));

    // MuPDF reports a syntax error in each of these and exits 1, before and
    // after (the masked operands keep their place), so neither MuPDF helper
    // returns its text: the drawn-text comparison is not available here, the
    // byte scan still is.
    public static TheoryData<string> ShapesMuPdfRejects() => new()
    {
        Shown + "(SECRET file) xyz 0 0 m",                       // an unknown keyword outside BX..EX
        Shown + "(SECRET file) EI 0 0 m",                        // ended by a stray EI
        "BT /F1 12 Tf 72 700 Td [(Hello public) [(SECRET file)]] TJ ET",   // nested in a TJ array
        Shown + "1 SECRET 0 0 m",                                // a keyword that is no operator, outside BX..EX
        "% SECRET file",                                         // a stream that is only a comment (draws nothing)
        "BT /F1 12 Tf 72 700 Td [(Hello public) SECRET] TJ ET",  // a bareword an array drops
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void AStringNoOperatorDraws_LeavesTheFile_AndNothingDrawnChanges(string content)
    {
        foreach (var profile in new[] { RedactionProfile.Standard, RedactionProfile.Maximum })
            AssertScrubbed(Excise.Core.Tests.Content.ContentStreamFixture.Build(content), profile, compareDrawn: true);
    }

    [Theory]
    [MemberData(nameof(ShapesMuPdfRejects))]
    public void AStringNoOperatorDraws_InAStreamMuPdfRejects_LeavesTheFile(string content)
    {
        foreach (var profile in new[] { RedactionProfile.Standard, RedactionProfile.Maximum })
            AssertScrubbed(Excise.Core.Tests.Content.ContentStreamFixture.Build(content), profile, compareDrawn: false);
    }

    [Fact]
    public void AStringNoOperatorDraws_InAFormXObject_LeavesTheFile()
    {
        const string form = "(SECRET file) 1 0 0 1 0 0 cm 0 0 m";
        var pdf = Excise.Core.Tests.Content.ContentStreamFixture.Build(Shown + "q /Fm0 Do Q",
            extraObjects: $"6 0 obj\n<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Length {form.Length} >>\n"
                + $"stream\n{form}\nendstream\nendobj\n",
            extraResources: "/XObject << /Fm0 6 0 R >>");
        AssertScrubbed(pdf, RedactionProfile.Standard, compareDrawn: true);
    }

    [Fact]
    public void AnOperatorNoReaderImplements_IsKept_WithTheTermMaskedFromItsOperands()
    {
        using var document = PdfDocument.Open(Excise.Core.Tests.Content.ContentStreamFixture.Build(Shown + "BX (SECRET file) xyz EX 0 0 m"));
        document.RedactText(Term, RedactionOptions.Default);
        var saved = document.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, Term).Should().BeEmpty();
        using var reopened = PdfDocument.Open(saved);
        var stream = Encoding.Latin1.GetString(reopened.GetPage(1).GetContentStreamBytes());
        stream.Should().Contain("xyz").And.Contain("BX").And.Contain("EX", "only the term leaves, not the operator");
        stream.Should().Contain("file", "Strip cuts the term, not the whole string");
    }

    [Fact]
    public void AStrayDictionaryBeforeABdc_IsNotReadAsItsPropertyList()
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        // §14.6.2: BDC takes the last two operands, so the property list is the
        // SECOND dictionary. MuPDF reads its /ActualText as the span's text.
        var pdf = Excise.Core.Tests.Content.ContentStreamFixture.Build(
            "<</K (SECRET key)>> /Span <</ActualText (SECRET file)>> BDC " + Shown + "EMC");
        var input = MutoolTextOracle.ExtractAllPages(pdf);

        using var document = PdfDocument.Open(pdf);
        var report = document.RedactText(Term, RedactionOptions.Default);
        var saved = document.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, Term).Should().BeEmpty();
        MutoolTextOracle.ExtractAllPages(saved).Should().NotContain(Term);
        report.Carriers.Should().Contain(c => c.Carrier == Row && c.Scrubbed, "the stray dictionary is dead");

        MutoolTextOracle.SkipIfItLacks("reads the glyphs, not /ActualText", input.Trim() == "Hello public");
        input.Should().Contain(Term, "input-side control: MuPDF reads the executed list");
    }

    [Fact]
    public void ACommentInAFormXObject_LeavesTheFile()
    {
        const string form = "% SECRET file\n0 0 m";
        var pdf = Excise.Core.Tests.Content.ContentStreamFixture.Build(Shown + "q /Fm0 Do Q",
            extraObjects: $"6 0 obj\n<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Length {form.Length} >>\n"
                + $"stream\n{form}\nendstream\nendobj\n",
            extraResources: "/XObject << /Fm0 6 0 R >>");
        AssertScrubbed(pdf, RedactionProfile.Standard, compareDrawn: true);
    }

    [Fact]
    public void ReportOnly_KeepsACommentAndSaysItHoldsTheTerm()
    {
        using var document = PdfDocument.Open(Excise.Core.Tests.Content.ContentStreamFixture.Build(Shown + "% SECRET file\n0 0 m"));
        var report = document.RedactText(Term, RedactionOptions.Default with
        {
            CarrierPolicy = CarrierScrubPolicy.Default.With(RedactionCarriers.UnexecutedOperands, CarrierScrubMode.ReportOnly),
        });

        report.Carriers.Should().ContainSingle(c => c.Carrier == Row).Which.Scrubbed.Should().BeFalse();
        report.IsCleanSuccess.Should().BeFalse();
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), Term).Should().NotBeEmpty();
    }

    // Values this carrier does not rewrite: a marked-content tag (executed; not
    // a resource, but renaming it changes the structure), a number, and a hex
    // string whose letters are not hex digits (the decoded value is not the
    // term the bytes spell). The backstop reports each; none is reported clean.
    [Theory]
    [InlineData("/SECRET BMC " + Shown + "EMC", Term)]
    [InlineData(Shown + "123456789 1 0 0 1 0 0 cm", "123456789")]
    [InlineData(Shown + "<SECRET> 1 0 0 1 0 0 cm", Term)]
    public void AValueTheScrubCannotReach_IsReportedNotClean(string content, string term)
    {
        using var document = PdfDocument.Open(Excise.Core.Tests.Content.ContentStreamFixture.Build(content));
        var report = document.RedactText(term, RedactionOptions.Default);

        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), term).Should().NotBeEmpty("control: the term really stays");
        report.Carriers.Should().ContainSingle(c => c.Carrier == Row)
            .Which.RefusedReason.Should().Contain("still hold the term");
        report.IsCleanSuccess.Should().BeFalse();
    }

    [Fact]
    public void ANameAnOperatorExecutes_IsNotRenamed()
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        // /SECRET names the page's font: renaming it would leave Tf a dangling
        // resource. Resource names are not this carrier (#2257).
        var pdf = Excise.Core.Tests.Content.ContentStreamFixture.Build(
            "BT /SECRET 12 Tf 72 700 Td (Hello public) Tj ET /x 1 0 0 1 0 0 cm",
            extraFontResources: "/SECRET 5 0 R");
        var before = MutoolStextOracle.Words(pdf, 1, 792);
        before.Select(w => w.Text).Should().Contain("Hello", "input-side control: the font resolves");

        using var document = PdfDocument.Open(pdf);
        var report = document.RedactText(Term, RedactionOptions.ForProfile(RedactionProfile.Maximum));
        var saved = document.SaveToBytes();

        MutoolStextOracle.Words(saved, 1, 792).Select(w => (w.Text, Math.Round(w.Left, 2)))
            .Should().Equal(before.Select(w => (w.Text, Math.Round(w.Left, 2))));
        using var reopened = PdfDocument.Open(saved);
        Encoding.Latin1.GetString(reopened.GetPage(1).GetContentStreamBytes()).Should().Contain("/SECRET 12 Tf");
        report.Carriers.Should().ContainSingle(c => c.Carrier == Row)
            .Which.RefusedReason.Should().Contain("still hold the term", "the name stays, so the row must say so");
        report.IsCleanSuccess.Should().BeFalse();
    }

    [Fact]
    public void ADrawnString_IsLeftToTheGlyphPipeline()
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        // The drawn SECRET is removed as glyphs (and counted); the dead one by this carrier.
        using var document = PdfDocument.Open(Excise.Core.Tests.Content.ContentStreamFixture.Build(
            "BT /F1 12 Tf 72 700 Td (SECRET public) Tj ET (SECRET file) 1 0 0 1 0 0 cm"));
        var report = document.RedactText(Term, RedactionOptions.Default);
        var saved = document.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, Term).Should().BeEmpty();
        MutoolTextOracle.ExtractAllPages(saved).Should().NotContain(Term).And.Contain("public");
        report.VerifiedRemovals.Should().Be(1, "one occurrence was drawn");
        report.Carriers.Should().ContainSingle(c => c.Carrier == Row).Which.Scrubbed.Should().BeTrue();
    }

    [Fact]
    public void ReportOnly_KeepsTheStringAndSaysItHoldsTheTerm()
    {
        using var document = PdfDocument.Open(Excise.Core.Tests.Content.ContentStreamFixture.Build(Shown + "(SECRET file) 1 0 0 1 0 0 cm"));
        var report = document.RedactText(Term, RedactionOptions.Default with
        {
            CarrierPolicy = CarrierScrubPolicy.Default.With(RedactionCarriers.UnexecutedOperands, CarrierScrubMode.ReportOnly),
        });

        report.Carriers.Should().ContainSingle(c => c.Carrier == Row)
            .Which.RefusedReason.Should().Contain("HOLDS THE TERM");
        report.IsCleanSuccess.Should().BeFalse();
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), Term).Should().NotBeEmpty();
    }

    [Fact]
    public void TheAudit_CountsAStringThatStillHoldsTheTerm()
    {
        using var document = PdfDocument.Open(Excise.Core.Tests.Content.ContentStreamFixture.Build(Shown + "(SECRET file) 1 0 0 1 0 0 cm"));
        RedactionCarrierAudit.Inspect(document, new[] { Term }).UnexecutedOperandStringCount.Should().Be(1);
        RedactionCarrierAudit.Inspect(document, new[] { "absent" }).UnexecutedOperandStringCount.Should().Be(0);
        RedactionCarrierAudit.Inspect(document).UnexecutedOperandStringCount
            .Should().Be(1, "an area redaction has no term, so every such string is unexamined");
    }

    private static void AssertScrubbed(byte[] pdf, RedactionProfile profile, bool compareDrawn)
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        SavedPdfLeakScanner.FindTerm(pdf, Term).Should().NotBeEmpty("input-side control: the scanner sees the term");
        var before = compareDrawn ? MutoolStextOracle.Words(pdf, 1, 792) : null;
        before?.Should().NotBeEmpty("sanity: MuPDF draws the shown text");

        using var document = PdfDocument.Open(pdf);
        var report = document.RedactText(Term, RedactionOptions.ForProfile(profile));
        var saved = document.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, Term).Should().BeEmpty($"{profile}: no copy of the term stays in the file");
        report.Carriers.Should().ContainSingle(c => c.Carrier == Row).Which.Scrubbed.Should().BeTrue();

        if (before == null) return;
        var after = MutoolStextOracle.Words(saved, 1, 792);
        after.Select(w => (w.Text, Math.Round(w.Left, 2), Math.Round(w.Bottom, 2)))
            .Should().Equal(before.Select(w => (w.Text, Math.Round(w.Left, 2), Math.Round(w.Bottom, 2))),
                "nothing any reader draws changed");
    }
}
