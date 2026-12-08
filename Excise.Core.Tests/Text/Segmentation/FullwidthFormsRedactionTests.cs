using System;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Tests.Text;
using Excise.Core.Text.Segmentation;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Text.Segmentation;

/// <summary>
/// Fullwidth/halfwidth form folding in redaction matching (#727).
///
/// CJK documents write embedded Latin letters and digits as FULLWIDTH
/// forms (U+FF01–U+FF5E: "ＡＢＣ", "１２３") and katakana as HALFWIDTH
/// forms (U+FF61–U+FF9F: "ｶﾀｶﾅ"). A user's needle is typed with a regular
/// keyboard: "ABC", "123", "カタカナ". Before the fix these tests cover,
/// <c>RedactText("ABC")</c> returned 0 against stored "ＡＢＣ" and
/// reported success while the text stayed in the file — CLAUDE.md
/// limitation #1 (silent redaction failure) for names, account numbers
/// and dates in Japanese/Chinese/Korean documents.
///
/// The ground truth is the Unicode compatibility decomposition (NFKC) of
/// the Halfwidth and Fullwidth Forms block U+FF00–U+FFEF (deterministic;
/// not a tool's opinion): U+FF21 → "A", U+FF76 → "カ", and the halfwidth
/// voiced pair U+FF76 U+FF9E composes to "ガ". The fold is scoped to THAT
/// BLOCK ONLY — deliberately not whole-string NFKC, which would also
/// rewrite superscripts, circled numbers, and other compatibility
/// characters and loosen matching (pinned by scope guards).
///
/// Saved-bytes assertions follow the redaction test rules: ASCII +
/// UTF-16BE + UTF-8 views of the written file, checked for the text in
/// both widths and for the raw character-code carrier, with anti-vacuity
/// checks that the carrier existed before redaction.
/// </summary>
public class FullwidthFormsRedactionTests
{
    [Theory]
    [InlineData("ABC", new[] { 0xFF21, 0xFF22, 0xFF23 })]  // ＡＢＣ
    [InlineData("123", new[] { 0xFF11, 0xFF12, 0xFF13 })]  // １２３
    [InlineData("abc", new[] { 0xFF41, 0xFF42, 0xFF43 })]  // ａｂｃ
    public void RedactText_AsciiNeedle_RemovesFullwidthText(
        string plainNeedle, int[] fullwidthScalars)
    {
        var pdf = RtlPdfFixtures.SingleTj(fullwidthScalars, visualOrder: false);
        using var doc = PdfDocument.Open(pdf);
        // Deliberately NOT pinning a deterministic /ID here. This is the theory
        // that flaked (#1295), so it is the one that must run against a REAL
        // random identifier — the shared scanner's exclusion is what makes it
        // deterministic now, and pinning the ID locally would hide a
        // regression in that exclusion behind a second, redundant mechanism.

        var storedText = string.Concat(fullwidthScalars.Select(char.ConvertFromUtf32));

        // Anti-vacuity: the fullwidth text must be present — extracted with
        // its raw fullwidth code points, carried as raw character codes.
        doc.GetPage(1).Text.Should().Contain(storedText,
            "sanity: the fixture must extract fullwidth for this test to prove anything");
        doc.GetPage(1).Text.Should().NotContain(plainNeedle,
            "sanity: the ASCII spelling must NOT be extractable, or matching would succeed without width folding");
        SearchableTextOf(doc.SaveToBytes()).Should().Contain("(ABC)",
            "sanity: the glyph-code carrier must be present before redaction");
        Excise.TestSupport.OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        MutoolTextOracle.ExtractFolded(pdf).Should().Contain(MutoolTextOracle.Fold(plainNeedle),
            "control: the independent oracle must read the text in the input");

        var removed = doc.RedactText(plainNeedle, RedactionOptions.Default).VerifiedRemovals;

        removed.Should().BeGreaterThan(0,
            $"an ASCII needle '{plainNeedle}' must match fullwidth '{storedText}'; " +
            "0 matches is the silent-failure mode this test exists to prevent (#727)");

        var saved = doc.SaveToBytes();
        var searchable = SearchableTextOf(saved);
        searchable.Should().NotContain(plainNeedle, "the text must not survive in ASCII");
        searchable.Should().NotContain(storedText, "nor fullwidth");
        searchable.Should().NotContain("(ABC)", "nor as its raw character codes");
        MutoolTextOracle.ExtractFolded(saved).Should().NotContain(MutoolTextOracle.Fold(plainNeedle),
            "MuPDF must not read the text out of the saved file");
        SavedPdfLeakScanner.FindTerm(saved, "(ABC)").Should().BeEmpty();

        using var reopened = PdfDocument.Open(saved);
        reopened.GetPage(1).Text.Should().NotContainAny(plainNeedle, storedText);
    }

    [Fact]
    public void RedactText_KatakanaNeedle_RemovesHalfwidthKatakana()
    {
        // Stored halfwidth ｶﾀｶﾅ; typed regular katakana カタカナ.
        var scalars = new[] { 0xFF76, 0xFF80, 0xFF76, 0xFF85 };
        var storedText = "\uFF76\uFF80\uFF76\uFF85";  // halfwidth katakana
        var typedNeedle = "\u30AB\u30BF\u30AB\u30CA";  // regular katakana
        var pdf = RtlPdfFixtures.SingleTj(scalars, visualOrder: false);
        using var doc = PdfDocument.Open(pdf);

        doc.GetPage(1).Text.Should().Contain(storedText,
            "sanity: the fixture must extract halfwidth");
        doc.GetPage(1).Text.Should().NotContain(typedNeedle);
        Excise.TestSupport.OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        MutoolTextOracle.ExtractFolded(pdf).Should().Contain(MutoolTextOracle.Fold(typedNeedle),
            "control: the independent oracle must read the katakana in the input");

        var removed = doc.RedactText(typedNeedle, RedactionOptions.Default).VerifiedRemovals;

        removed.Should().BeGreaterThan(0,
            "a regular-katakana needle must match halfwidth katakana (#727)");

        var saved = doc.SaveToBytes();
        var searchable = SearchableTextOf(saved);
        searchable.Should().NotContain(storedText);
        searchable.Should().NotContain(typedNeedle);
        searchable.Should().NotContain("(ABCD)");
        MutoolTextOracle.ExtractFolded(saved).Should().NotContain(MutoolTextOracle.Fold(typedNeedle),
            "MuPDF must not read the katakana out of the saved file");
        SavedPdfLeakScanner.FindTerm(saved, "(ABCD)").Should().BeEmpty();
    }

    [Fact]
    public void RedactText_VoicedKatakanaNeedle_RemovesHalfwidthPair()
    {
        // Halfwidth voiced katakana is TWO code points (ｶ + ﾞ,
        // U+FF76 U+FF9E); the typed needle is ONE (ガ, U+30AC). The width
        // fold produces カ + combining U+3099, which must then canonically
        // compose to match — the width and canonical stages must compose
        // correctly across letter boundaries.
        var scalars = new[] { 0xFF76, 0xFF9E };
        var pdf = RtlPdfFixtures.SingleTj(scalars, visualOrder: false);
        using var doc = PdfDocument.Open(pdf);

        var removed = doc.RedactText("\u30AC", RedactionOptions.Default).VerifiedRemovals;  // ga (voiced ka)

        removed.Should().BeGreaterThan(0,
            "the halfwidth base+voiced-mark pair must fold and compose to ガ (#727)");

        var searchable = SearchableTextOf(doc.SaveToBytes());
        searchable.Should().NotContain("\uFF76\uFF9E");
        searchable.Should().NotContain("\u30AC");
        searchable.Should().NotContain("(AB)");
    }

    [Fact]
    public void RedactText_FullwidthNeedle_AlsoRemovesAsciiText()
    {
        // The mirror image: ASCII stored, fullwidth needle pasted from a
        // CJK document. Folding applies to BOTH sides.
        var scalars = "ABC".Select(c => (int)c).ToArray();
        var pdf = RtlPdfFixtures.SingleTj(scalars, visualOrder: false);
        using var doc = PdfDocument.Open(pdf);

        var removed = doc.RedactText("\uFF21\uFF22\uFF23", RedactionOptions.Default).VerifiedRemovals;  // fullwidth ABC

        removed.Should().BeGreaterThan(0,
            "a fullwidth needle must match ASCII text (#727)");

        var searchable = SearchableTextOf(doc.SaveToBytes());
        searchable.Should().NotContain("\uFF21\uFF22\uFF23");
    }

    [Fact]
    public void RedactText_AsciiNeedle_DoesNotTouchUnrelatedText()
    {
        // Scope guard: redacting the fullwidth text must leave other text on
        // the same line intact.
        var scalars = new[] { 0xFF21, 0xFF22, 0xFF23, (int)' ' }
            .Concat("xyz".Select(c => (int)c)).ToArray();
        var pdf = RtlPdfFixtures.SingleTj(scalars, visualOrder: false);
        using var doc = PdfDocument.Open(pdf);

        Excise.TestSupport.OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        var inputText = MutoolTextOracle.ExtractFolded(pdf);
        inputText.Should().Contain("ABC", "control: the independent oracle must read the word in the input");
        inputText.Should().Contain("xyz", "control: and the neighbour");

        var removed = doc.RedactText("ABC", RedactionOptions.Default).VerifiedRemovals;

        removed.Should().BeGreaterThan(0);

        var saved = doc.SaveToBytes();
        using var reopened = PdfDocument.Open(saved);
        var text = reopened.GetPage(1).Text;
        text.Should().Contain("xyz", "unrelated text on the same line must survive");
        text.Should().NotContain("ABC");
        var mutoolText = MutoolTextOracle.ExtractFolded(saved);
        mutoolText.Should().Contain("xyz", "MuPDF must still read the neighbour");
        mutoolText.Should().NotContain("ABC", "MuPDF must not read the word out of the saved file");
        SavedPdfLeakScanner.FindTerm(saved, "(ABC").Should().BeEmpty();
    }

    [Theory]
    [InlineData("2", new[] { 0x00B2 })]   // superscript two ²
    [InlineData("1", new[] { 0x2460 })]   // circled digit one ①
    [InlineData("TEL", new[] { 0x2121 })] // telephone sign ℡
    public void RedactText_CompatibilityCharsOutsideTheBlock_AreNotFolded(
        string needle, int[] storedScalars)
    {
        // Scope guard: the fold is the U+FF00–U+FFEF block ONLY. Whole-string
        // NFKC would also fold superscripts, circled numbers and squared
        // signs — that creep must not happen.
        var pdf = RtlPdfFixtures.SingleTj(storedScalars, visualOrder: false);
        using var doc = PdfDocument.Open(pdf);

        var removed = doc.RedactText(needle, RedactionOptions.Default).VerifiedRemovals;

        removed.Should().Be(0,
            "compatibility characters outside the Halfwidth and Fullwidth Forms " +
            "block must keep their identity (no whole-string NFKC creep)");
    }

    /// <summary>
    /// Carrier-agnostic view of the saved file, per the redaction test rules:
    /// ASCII (raw codes, hex carriers) + UTF-16BE (PDF Unicode text strings)
    /// + UTF-8 (XMP metadata).
    ///
    /// The trailer <c>/ID</c> is a random 16-byte identifier written as
    /// uppercase hex, so a short needle like "123" or "ABC" can occur there by
    /// chance even though no page text survived. That exclusion is now the
    /// SHARED SCANNER's job (<see cref="SavedPdfLeakScanner.MaskFileIdentifier"/>),
    /// not each test's — every real carrier (content streams, ToUnicode,
    /// /ActualText, XMP, annotations, and text strings) remains searchable.
    ///
    /// <para>⚠️ This docstring used to describe a per-test "pin the /ID before
    /// saving" step that the body had stopped doing: #1049's migration to the
    /// shared scanner dropped the exclusion, and the flake it had fixed came
    /// straight back (#1295 — four observed failures with a provably clean
    /// redacted page). Documentation that describes an intention rather than
    /// the code is how a fix gets silently un-made.</para>
    /// </summary>
    private static string SearchableTextOf(byte[] saved)
    {
        // #1049: routed through the shared scanner, which ALSO searches inside
        // /FlateDecode streams. The hand-rolled ASCII + UTF-16BE concatenation
        // this replaced could not see into a compressed stream, and excise
        // compresses on save — it declared #1040's leaking output clean.
        // See SavedPdfLeakScannerTests for the proof of that blindness, and
        // for the /ID exclusion pinned in both directions (#1295).
        return SavedPdfLeakScanner.AllCarriersText(saved);
    }
}
