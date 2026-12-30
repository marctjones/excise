using System.Linq;
using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Redaction;
using Excise.TestSupport;
using Excise.TestSupport.Content;
using Xunit;

namespace Excise.Content.Tests.Text;

/// <summary>
/// #2607: a marked-content <c>/ActualText</c> says what its glyphs stand for (ISO 32000-2
/// §14.9.4). Page text, words and copied text read it, as MuPDF does; the letters keep what
/// each glyph says; redaction finds a term in either reading. The fixtures draw letter groups
/// the way LibreOffice and Typst draw Hindi: some of a word's letters are in a span whose
/// glyphs read as something else.
/// </summary>
public class ActualTextReadingTests
{
    /// <summary>"The KESTREL flies": K, then ES drawn as "qz", T, then REL drawn as "w".</summary>
    private const string SplitWord =
        "BT /F1 12 Tf 72 700 Td (The K) Tj /Span <</ActualText (ES)>> BDC (qz) Tj EMC (T) Tj "
        + "/Span <</ActualText <FEFF00520045004C>>> BDC (w) Tj EMC ( flies) Tj ET";

    private static PdfDocument Open(string content, string extraObjects = "", string extraResources = "") =>
        PdfDocument.Open(ContentStreamFixture.Build(content, extraObjects: extraObjects, extraResources: extraResources));

    [Fact]
    public void PageTextAndWords_ReadTheActualText_AndTheLettersKeepTheGlyphs()
    {
        using var document = Open(SplitWord);
        var page = document.GetPage(1);

        page.Text.Should().Be("The KESTREL flies");
        page.GetWords().Select(w => w.Text).Should().Equal("The", "KESTREL", "flies");
        string.Concat(page.Letters.Select(l => l.Value)).Should().Be("The KqzTw flies",
            "redaction must still see what the glyphs say (#1191)");
        page.PaintedText.Should().Be("The KqzTw flies");
        if (MutoolTextOracle.IsAvailable)
        {
            var read = MutoolTextOracle.ExtractAllPages(ContentStreamFixture.Build(SplitWord));
            MutoolTextOracle.SkipIfItLacks("reads the glyphs, not /ActualText", read.Contains("The KqzTw flies"));
            read.Should().Contain("The KESTREL flies");
        }
    }

    [Fact]
    public void CopiedText_ReadsTheActualText_ExceptWhereTheSelectionCutsASpan()
    {
        using var document = Open(SplitWord);
        var letters = document.GetPage(1).Letters;

        TextSelectionEngine.BuildSelection(letters, letters, letters[0], letters[^1], double.PositiveInfinity)
            .Text.Should().Be("The KESTREL flies");
        TextSelectionEngine.BuildSelection(letters, letters, letters[0], letters[5], double.PositiveInfinity)
            .Text.Should().Be("The Kq", "half a span cannot say the span's text");
    }

    [Theory]
    [InlineData("KESTREL")]
    [InlineData("stre")]
    public void Redaction_FindsATermOnlyTheActualTextSpells(string term)
    {
        using var document = Open(SplitWord);

        var report = document.RedactText(term, RedactionOptions.Default);

        report.Pages.Single().MatchesLocated.Should().Be(1);
        report.IsCleanSuccess.Should().BeTrue();
        var saved = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, "qz").Should().BeEmpty("the glyphs that draw the term go");
        SavedPdfLeakScanner.FindTerm(saved, "REL").Should().BeEmpty("a span whose glyphs went says nothing");
        using var reopened = PdfDocument.Open(saved);
        var kept = string.Concat(reopened.GetPage(1).Letters.Select(l => l.Value));
        kept.Should().StartWith("The ").And.EndWith(" flies");
        if (MutoolTextOracle.IsAvailable)
            MutoolTextOracle.ExtractAllPages(saved).Should().NotContainEquivalentOf(term);
    }

    [Fact]
    public void AHarmlessActualText_DoesNotHideWhatTheGlyphsSpell()
    {
        using var document = Open("BT /F1 12 Tf 72 700 Td /Span <</ActualText (weather)>> BDC (KESTREL) Tj EMC ET");
        document.GetPage(1).Text.Should().Be("weather");

        document.RedactText("KESTREL", RedactionOptions.Default).Pages.Single().MatchesLocated.Should().Be(1);

        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "KESTREL").Should().BeEmpty();
    }

    [Fact]
    public void TheSafetyCheck_SearchesBothReadings()
    {
        using var document = Open("BT /F1 12 Tf 72 700 Td /Span <</ActualText (weather)>> BDC (KESTREL) Tj EMC ET");

        foreach (var term in new[] { "KESTREL", "weather" })
            RedactedCopySafetyPolicy.Evaluate(document,
                    RedactedCopySafetyRequest.ForTerms(new[] { term }, RedactionOptions.Default) with
                    {
                        // Check only: scrubbing would cut "weather" out of the /ActualText first.
                        Options = new RedactedCopySafetyOptions { ScrubRequestedTerms = false },
                    })
                .RemainingTermCount.Should().Be(1, term);
    }

    [Fact]
    public void OneActualTextOverSeveralWords_LosesTheTermAndKeepsTheGlyphs()
    {
        // Which glyphs draw KESTREL is not known, and none of them reads as it.
        using var document = Open(
            "BT /F1 12 Tf 72 700 Td /Span <</ActualText (KESTREL chapter one)>> BDC (Public line) Tj EMC ET");
        document.GetPage(1).GetWords().Select(w => w.Text).Should().Equal("KESTREL", "chapter", "one");

        document.RedactText("KESTREL", RedactionOptions.Default);

        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "KESTREL").Should().BeEmpty();
        string.Concat(document.GetPage(1).Letters.Select(l => l.Value)).Should().Be("Public line");
    }

    [Theory]
    [InlineData("/Span <</ActualText (outer)>> BDC /Span <</ActualText (inner)>> BDC (ab) Tj EMC (cd) Tj EMC", "outer")]
    [InlineData("/Span <</ActualText (SEAL)>> BDC /Fm0 Do EMC", "SEAL")]
    [InlineData("/Span /P1 BDC (ab) Tj EMC", "named")]
    [InlineData("/Span <</ActualText ()>> BDC (ab) Tj EMC", "ab")]
    [InlineData("/Span <</ActualText (abc)>> BDC (abc) Tj EMC", "abc")]
    [InlineData("/Span <</ActualText (abc)>> BDC (ac) Tj EMC", "abc")]
    [InlineData("/Span <</ActualText (ac)>> BDC (abc) Tj EMC", "ac")]
    public void TheSpanInForce_IsTheOutermostOne(string shown, string expected)
    {
        using var document = Open($"BT /F1 12 Tf 72 700 Td {shown} ET",
            extraObjects: "6 0 obj\n<< /ActualText (named) >>\nendobj\n"
                + "7 0 obj\n<< /Type /XObject /Subtype /Form /BBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> "
                + "/Length 35 >>\nstream\nBT /F1 12 Tf 72 700 Td (xyz) Tj ET \nendstream\nendobj\n",
            extraResources: "/Properties << /P1 6 0 R >> /XObject << /Fm0 7 0 R >>");

        document.GetPage(1).Text.Should().Be(expected);
    }

    [Fact]
    public void AnEndedSpan_DoesNotReachTheTextAfterIt()
    {
        using var document = Open(
            "BT /F1 12 Tf 72 700 Td /Span <</ActualText (one)>> BDC (x) Tj EMC ( two ) Tj "
            + "/Span <</ActualText (one)>> BDC (y) Tj EMC ET");

        document.GetPage(1).Text.Trim().Should().Be("one two one", "two spans with one text are two spans");
    }
}
