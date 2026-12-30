using System.Linq;
using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.TestSupport.Content;
using Xunit;

namespace Excise.Content.Tests;

/// <summary>
/// The #990 gate: ISO 32000-2 §8.4.5 Table 58 lets an ExtGState set the text
/// state's FONT and SIZE —
///
/// <code>/Font [ &lt;font-ref&gt; &lt;size&gt; ]</code>
///
/// — exactly the two parameters <c>Tf</c> sets.
///
/// <para><b>Why this was a defect and not a gap.</b> <c>SkiaRenderer</c>
/// implemented it; NEITHER content parser did. So for a producer that selects
/// fonts through <c>gs</c>, the renderer drew one font while the text model
/// measured glyph widths and decoded character codes through the PREVIOUS one:
/// wrong glyph cells (the geometry redaction removes on) and the wrong
/// <c>/ToUnicode</c>. #980's differential could not see it, because it compares
/// the two parsers to each other and they were wrong the same way — the #983
/// shape, one operator over.</para>
///
/// <para>It is fixed in <see cref="ContentStreamWalker"/>, which is the single
/// content-stream state machine since #992, so both sinks get it from one
/// implementation rather than two that must agree.</para>
///
/// <para>The fixture makes the font change OBSERVABLE without relying on the
/// size: /F1 is Helvetica and the ExtGState font is Courier, whose widths are a
/// flat 600 against Helvetica's proportional table. A parser that ignored
/// <c>/Font</c> would keep Helvetica's metrics and put the glyphs somewhere
/// else.</para>
/// </summary>
public class ExtGStateFontTests
{
    private const string ExtGStateResources =
        "/ExtGState << /GS1 << /Font [ 6 0 R 12 ] >> >>";

    private const string CourierObject =
        "6 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>\nendobj\n";

    private static PdfPage BuildPage(string content) =>
        PdfDocument.Open(ContentStreamFixture.Build(
            content,
            extraObjects: CourierObject,
            extraResources: ExtGStateResources)).GetPage(1);

    /// <summary>
    /// <c>gs</c> carrying a Table 58 <c>/Font</c> must select that font's
    /// METRICS, in both sinks. Compared against the same text shown after an
    /// explicit <c>/F2 12 Tf</c> — the other spelling of the same operation —
    /// so the assertion is "the two spellings agree", not a transcribed number.
    /// </summary>
    [Fact]
    public void ExtGStateFont_SelectsTheFontsMetrics_InBothSinks()
    {
        const string viaGs =
            "BT /F1 12 Tf 1 0 0 1 72 700 Tm /GS1 gs (iiii) Tj ET";
        const string viaTf =
            "BT /F1 12 Tf 1 0 0 1 72 700 Tm /F2 12 Tf (iiii) Tj ET";

        var gsLetters = Letters(viaGs);
        var tfLetters = Letters(viaTf);

        gsLetters.Should().HaveCount(4);
        gsLetters.Select(l => l.Width).Should().Equal(tfLetters.Select(l => l.Width),
            "§8.4.5 Table 58: /Font in an ExtGState sets the same font Tf does, "
            + "so the glyph advances must be Courier's either way (#990)");

        Box(viaGs).Should().Be(Box(viaTf),
            "and the operator bounding box redaction intersects against must "
            + "move with it, not stay on the previous font's metrics");
    }

    /// <summary>
    /// The control. Without the <c>gs</c>, the letters keep Helvetica's
    /// proportional widths — so the assertion above is not satisfied by every
    /// font producing the same answer.
    /// </summary>
    [Fact]
    public void WithoutTheExtGState_TheMetricsAreTheOriginalFonts()
    {
        const string plain = "BT /F1 12 Tf 1 0 0 1 72 700 Tm (iiii) Tj ET";
        const string viaGs = "BT /F1 12 Tf 1 0 0 1 72 700 Tm /GS1 gs (iiii) Tj ET";

        Letters(plain).First().Width.Should().NotBeApproximately(
            Letters(viaGs).First().Width, 1e-6,
            "Helvetica's 'i' is 222/1000 em and Courier's is 600/1000 — if these "
            + "matched, the test above would prove nothing");
    }

    /// <summary>
    /// A font set through <c>gs</c> is graphics state (§8.4.1 Table 52), so
    /// <c>Q</c> restores it. This is #990's half of #983 and could not be
    /// written until <c>/Font</c> was implemented — the parameter has to be
    /// settable before "does Q restore it?" means anything.
    /// </summary>
    [Fact]
    public void ExtGStateFont_SetInsideQ_DoesNotSurviveQ()
    {
        const string prologue = "BT /F1 12 Tf 1 0 0 1 72 700 Tm (iiii) Tj ET\n";
        const string probe = "BT 1 0 0 1 72 600 Tm (iiii) Tj ET";

        var neutral = Letters(prologue + probe);
        var bracketed = Letters(prologue + "q /GS1 gs Q\n" + probe);
        var leaked = Letters(prologue + "/GS1 gs\n" + probe);

        // Sensitivity first: if the probe cannot see the font change, the
        // restore assertion below is vacuous.
        leaked.Last().Width.Should().NotBeApproximately(neutral.Last().Width, 1e-6,
            "the probe must be able to observe a gs-set font, or this proves nothing");

        bracketed.Select(l => l.Width).Should().Equal(neutral.Select(l => l.Width),
            "§8.4.1 Table 52: Q restores the font, however it was set (#983/#990)");
    }

    /// <summary>
    /// The parser stamps each text-showing operator with its text state,
    /// including which ExtGState selected the font, because redaction re-applies
    /// that ExtGState when it rebuilds the run (#1830). A later <c>Tf</c> and a
    /// <c>Q</c> both undo it. With neither operator there is no font at all
    /// (§9.3.1: Tf has no initial value), not an invented one.
    /// </summary>
    [Theory]
    [InlineData("BT /F1 12 Tf 1 0 0 1 72 700 Tm /GS1 gs (iiii) Tj ET", "F1", "GS1")]
    [InlineData("BT /GS1 gs /F1 12 Tf 1 0 0 1 72 700 Tm (iiii) Tj ET", "F1", null)]
    [InlineData("BT /F1 12 Tf ET q /GS1 gs Q BT 1 0 0 1 72 700 Tm (iiii) Tj ET", "F1", null)]
    [InlineData("BT 1 0 0 1 72 700 Tm (iiii) Tj ET", "", null)]
    public void Parser_StampsWhichExtGStateSelectedTheFont(string content, string fontName, string? extGState)
    {
        var page = BuildPage(content);
        var state = new ContentStreamParser(page.GetContentStreamBytes(), page).Parse()
            .Operators.Single(op => op.Name == "Tj").TextState;

        state.Should().NotBeNull();
        state!.FontName.Should().Be(fontName);
        state.FontExtGState.Should().Be(extGState);
    }

    /// <summary>
    /// #2292: a <c>gs</c> inside a form XObject names the FORM's ExtGState
    /// (§8.10.1), which shadows a page entry of the same name. The page's /GS1
    /// selects Helvetica 10, the form's /GS1 Courier 30. The walker read the
    /// page's, so the form's run was measured as Helvetica 10 (43 pt wide)
    /// where mutool, pdftotext and the renderer all have Courier 30 (144 pt):
    /// wrong glyph cells for redaction. Pinned against mutool, not excise.
    /// </summary>
    [Fact]
    public void ExtGStateInsideAForm_ResolvesTheFormsOwnResources_AsMutoolDoes()
    {
        Excise.TestSupport.OracleTools.Require(MutoolStextOracle.IsAvailable, "mutool not installed");

        const string form = "BT /GS1 gs 72 600 Td (FormText) Tj ET";
        var pdf = ContentStreamFixture.Build(
            "BT /GS1 gs 72 700 Td (PageText) Tj ET\n/Fm1 Do",
            extraObjects: CourierObject
                + "7 0 obj\n<< /Type /XObject /Subtype /Form /BBox [0 0 612 792] "
                + "/Resources << /ExtGState << /GS1 << /Font [ 6 0 R 30 ] >> >> >> "
                + $"/Length {form.Length} >>\nstream\n{form}\nendstream\nendobj\n",
            extraResources: "/ExtGState << /GS1 << /Font [ 5 0 R 10 ] >> >> /XObject << /Fm1 7 0 R >>");

        var mutool = MutoolStextOracle.Words(pdf, 1, 792).Single(w => w.Text == "FormText");
        (mutool.Right - mutool.Left).Should().BeGreaterThan(100,
            "mutool sets the form's run in the form's Courier 30");

        var run = new TextExtractor(PdfDocument.Open(pdf).GetPage(1)) { IncludeFormFieldValues = false }
            .ExtractLetters()
            .Where(l => Math.Abs(l.StartY - 600) < 1)
            .ToList();
        run.Should().HaveCount(8);
        run[0].StartX.Should().BeApproximately(mutool.Left, 1);
        (run[^1].StartX + run[^1].Width - run[0].StartX).Should().BeApproximately(mutool.Right - mutool.Left, 2,
            "the glyph cells redaction removes on carry the form's font, as mutool reads it");
        run.Should().OnlyContain(l => Math.Abs(l.FontSize - 30) < 0.01);
    }

    private static IReadOnlyList<Letter> Letters(string content) =>
        new TextExtractor(BuildPage(content)) { IncludeFormFieldValues = false }
            .ExtractLetters();

    private static PdfRectangle? Box(string content)
    {
        var page = BuildPage(content);
        return new ContentStreamParser(page.GetContentStreamBytes(), page).Parse()
            .Operators.Single(op => op.Name == "Tj").BoundingBox;
    }
}
