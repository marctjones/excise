using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Removal;

/// <summary>
/// #1752 — closing the gap moves the text after it, not where the line is
/// anchored, so a centred, right-aligned or justified line kept stating the
/// removed width at its edges (the bench recovered it for 6-8 of 8 fixtures per
/// layout). The line is re-anchored the way it was aligned; a left-aligned line
/// keeps its start.
///
/// <para>Paragraph fixtures of four Helvetica 12 pt lines, each its own text
/// object as the #1752 bench generator writes them; SECRET is in line 2.
/// Positions are read with <c>mutool -F stext</c>, and mutool must not extract
/// the term.</para>
/// </summary>
[Trait("Kind", "Oracle")]
public class RedactionWidthAlignmentTests : IDisposable
{
    private const string Term = "SECRET";
    private const double Size = 12;
    private const double Leading = 14.4;
    private const double Top = 500;
    private const double PageWidth = 600;

    private static readonly string[] Paragraph =
    {
        "The quick brown fox jumps over the lazy dog again and again",
        "Pack my box with SECRET liquor jugs today",
        "Sphinx of black quartz judge my vow",
        "How vexingly quick daft zebras jump over it all",
    };

    private readonly List<string> _temp = new();

    [Fact]
    public void Centred_TheLineStaysCentred()
    {
        var (before, after, closed, saved) = RedactWithFile(Lines(Paragraph, (w, _) => 300 - w / 2));

        FirstOf(after).Should().BeApproximately(FirstOf(before) + closed / 2, 0.3, "the start moves in by half");
        LastOf(after).Should().BeApproximately(LastOf(before) - closed / 2, 0.3, "the end moves in by half");
        OtherLinesStayed(before, after);
        OldStartIsNotInTheFile(before, saved);
    }

    [Fact]
    public void RightAligned_TheLineStaysOnTheRightEdge()
    {
        var (before, after, closed, saved) = RedactWithFile(Lines(Paragraph, (w, _) => 540 - w));

        FirstOf(after).Should().BeApproximately(FirstOf(before) + closed, 0.3);
        LastOf(after).Should().BeApproximately(LastOf(before), 0.3, "the right edge is where it was");
        OtherLinesStayed(before, after);
        OldStartIsNotInTheFile(before, saved);
    }

    [Fact]
    public void Justified_TheLineStillSpansTheColumn_AndItsOldSpacingIsNotInTheFile()
    {
        // Word spacing set per line, as a justifying producer writes it.
        var content = Lines(Paragraph, (_, _) => 50, justifyTo: 490);
        var oldSpacing = WordSpacingOf(content, line: 1);

        var (before, after, _, saved) = RedactWithFile(content);

        FirstOf(after).Should().BeApproximately(FirstOf(before), 0.3);
        LastOf(after).Should().BeApproximately(LastOf(before), 0.3, "the line still ends at the column edge");
        OtherLinesStayed(before, after);
        TwOperands(saved).Should().NotContain(v => Math.Abs(v - oldSpacing) < 1e-3,
            "the rewritten spacing replaces the old one; restating it would state the removed width");
    }

    [Fact]
    public void LeftAligned_TheLineKeepsItsStart()
    {
        var (before, after, closed) = Redact(Lines(Paragraph, (_, _) => 50));

        FirstOf(after).Should().BeApproximately(FirstOf(before), 0.3);
        LastOf(after).Should().BeApproximately(LastOf(before) - closed, 0.3);
        OtherLinesStayed(before, after);
    }

    [Fact]
    public void LoneCentredLine_IsCentredOnThePage()
    {
        var (before, after, closed) = Redact(Lines(new[] { "Report on SECRET matters" }, (w, _) => 300 - w / 2),
            line: 0);

        FirstOf(after, 0).Should().BeApproximately(FirstOf(before, 0) + closed / 2, 0.3);
    }

    /// <summary>
    /// #1904: under FixedMarker the line is re-anchored the way it was aligned
    /// and its marker moves with it, so the redacted page is the SAME whatever
    /// the removed word's width: the edge, the marker and every glyph stand
    /// where they would for any other word. Rendered by mutool, compared pixel
    /// by pixel; the term is gone from the text and from every stream.
    /// </summary>
    [Theory]
    [InlineData("centred")]
    [InlineData("right")]
    [InlineData("justified")]
    [InlineData("justified-term-last")]
    public void FixedMarker_TheRedactedPageDoesNotDependOnTheRemovedWidth(string layout)
        => PageDoesNotDependOnTheRemovedWidth(layout, "SECRET", "MUCHWIDERSECRETWORD");

    [Theory]
    [InlineData("justified", "($1.25)", "($1,234,567.89)")]
    [InlineData("centred", "M\u00fcller", "M\u00fcller-Sch\u00f6nberg")]
    [InlineData("right", "\\x", "C:\\Users\\Pr\u00e9vost")]
    public void FixedMarker_SpecialCharacters_TheRedactedPageDoesNotDependOnTheRemovedWidth(
        string layout, string narrow, string wide)
        => PageDoesNotDependOnTheRemovedWidth(layout, narrow, wide);

    /// <summary>A secret drawn with the fi ligature glyph, searched by its text.</summary>
    [Theory]
    [InlineData("centred")]
    [InlineData("justified")]
    public void FixedMarker_Ligature_TheRedactedPageDoesNotDependOnTheRemovedWidth(string layout) =>
        PageDoesNotDependOnTheRemovedWidth(layout, "of\u00AEce", "of\u00AEcialdoms", "office", "officialdoms");

    private void PageDoesNotDependOnTheRemovedWidth(
        string layout, string narrowSecret, string wideSecret, string? narrowSearch = null, string? wideSearch = null)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var narrow = RedactFixedMarker(layout, narrowSecret, search: narrowSearch);
        var wide = RedactFixedMarker(layout, wideSecret, search: wideSearch);

        using var a = MutoolReferenceRenderer.RenderPage(narrow, 1, 100);
        using var b = MutoolReferenceRenderer.RenderPage(wide, 1, 100);
        a.Should().NotBeNull();
        b.Should().NotBeNull();
        DifferingPixels(a!, b!).Should().BeLessThan(20,
            "a line whose edge or marker moved by the removed width differs over a whole glyph column");
    }

    [Fact]
    public void CloseGap_JustifiedLineEndingInTheTerm_EndsAtTheColumnEdgeWhateverItsWidth()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        // The space before the removed last word is left trailing. Its old
        // width was set to justify the line WITH that word, so leaving it as
        // the line's shortfall stated a share of the word's width.
        var narrow = RedactFixedMarker("justified-term-last", "SECRET", WidthPolicy.CloseGap);
        var wide = RedactFixedMarker("justified-term-last", "MUCHWIDERSECRETWORD", WidthPolicy.CloseGap);

        using var a = MutoolReferenceRenderer.RenderPage(narrow, 1, 100);
        using var b = MutoolReferenceRenderer.RenderPage(wide, 1, 100);
        DifferingPixels(a!, b!).Should().BeLessThan(20);
        LastOf(Glyphs(narrow)).Should().BeApproximately(LastOf(Glyphs(wide)), 0.05);
    }

    [Theory]
    [InlineData("centred")]
    [InlineData("right")]
    [InlineData("justified")]
    public void FixedMarker_TheMarkerSitsInTheGapItsLineKept(string layout)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        // The marker covers no kept glyph, and the glyph after it starts where
        // the marker's room ends: it is beside the text, not stranded.
        var path = RedactFixedMarker(layout, "SECRET");
        var marker = Markers(File.ReadAllBytes(path)).Should().ContainSingle().Subject;
        var line = OnLine(Glyphs(path), 1);
        marker.Bottom.Should().BeLessThan(Top - Leading + 1, "the marker is on the redacted line");
        marker.Top.Should().BeGreaterThan(Top - Leading + 1);
        var before = line.Where(g => g.X < marker.Left).ToList();
        var after = line.Where(g => g.X >= marker.Left).ToList();
        before.Should().NotBeEmpty();
        after.Should().NotBeEmpty();
        after[0].X.Should().BeGreaterThanOrEqualTo(marker.Right - 0.05, "the marker covers nothing that follows it");
        (after[0].X - marker.Right).Should().BeLessThan(Size, "the text that follows starts beside the marker");
    }

    [Fact]
    public void FixedMarker_AreaRedaction_KeepsTheLineBesideItsRectangle()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        // An area redaction's marker is the caller's own rectangle, which the
        // image pass also blacked out beneath, and the line keeps room up to its
        // right edge; it does not move, so neither does the line's start.
        var original = Fixture(Lines(Paragraph, (w, _) => 300 - w / 2));
        using var doc = PdfDocument.Open(original);
        var page = doc.GetPage(1);
        var secret = page.Letters.Where(l => Term.Contains(l.Value) && Math.Abs(l.StartY - (Top - Leading)) < 1)
            .ToList();
        var area = new PdfRectangle(secret.Min(l => l.GlyphRectangle.Left), Top - Leading - 2,
            secret.Max(l => l.GlyphRectangle.Right), Top - Leading + 10);
        page.RedactAreas(new[] { area }, RedactionOptions.Default with { Width = WidthPolicy.FixedMarker });
        var afterPath = WriteTemp(doc.SaveToBytes());

        FirstOf(Glyphs(afterPath)).Should().BeApproximately(FirstOf(Glyphs(WriteTemp(original))), 0.05);
        Markers(File.ReadAllBytes(afterPath)).Should().ContainSingle().Which.Left.Should().BeApproximately(area.Left, 0.01);
        (MutoolTextExtractor.ExtractPage(afterPath, 1) ?? "").Should().NotContain(Term);
    }

    /// <summary>Line 2 of <see cref="Paragraph"/> with <paramref name="secret"/> for SECRET, laid out as <paramref name="layout"/>, redacted under <paramref name="policy"/>.</summary>
    private string RedactFixedMarker(string layout, string secret, WidthPolicy policy = WidthPolicy.FixedMarker, string? search = null)
    {
        // A ligature row draws the secret with the fi glyph and searches its text.
        var term = search ?? secret;
        var lines = Paragraph.Select(l => l.Replace(Term, secret)).ToArray();
        if (layout == "justified-term-last") lines[1] = "Pack my box with liquor jugs today " + secret;
        var content = layout switch
        {
            "centred" => Lines(lines, (w, _) => 300 - w / 2),
            "right" => Lines(lines, (w, _) => 540 - w),
            _ => Lines(lines, (_, _) => 50, justifyTo: 490),
        };
        var original = Fixture(content);
        if (search != null)
            (MutoolTextExtractor.ExtractPage(WriteTemp(original), 1) ?? "").Should().Contain(term,
                "mutool must read the ligature as the term, or the oracle below proves nothing");
        byte[] saved;
        using (var doc = PdfDocument.Open(original))
        {
            doc.RedactText(term, RedactionOptions.Default with { Width = policy, DrawBox = policy == WidthPolicy.FixedMarker })
                .VerifiedRemovals.Should().Be(1);
            doc.RedactionLedger.WidthNotes.Should().BeEmpty("the line was re-anchored, so nothing is left to report");
            saved = doc.SaveToBytes();
        }
        var path = WriteTemp(saved);
        (MutoolTextExtractor.ExtractPage(path, 1) ?? "").Should().NotContain(term);
        Excise.TestSupport.SavedPdfLeakScanner.FindTerm(saved, term).Should().BeEmpty();
        Excise.TestSupport.SavedPdfLeakScanner.FindTerm(saved, secret).Should().BeEmpty();
        return path;
    }

    /// <summary>The filled rectangles the page draws (the redaction markers), read from the saved stream.</summary>
    private static List<PdfRectangle> Markers(byte[] saved)
    {
        using var doc = PdfDocument.Open(saved);
        return doc.GetPage(1).GetContentStream().Operators
            .Where(op => op.Name == "re" && op.Operands.Count == 4)
            .Select(op => op.Operands.Select(o => o.TryGetNumber(out var v) ? v : double.NaN).ToArray())
            .Select(v => new PdfRectangle(v[0], v[1], v[0] + v[2], v[1] + v[3]).Normalize())
            .ToList();
    }

    private static int DifferingPixels(SkiaSharp.SKBitmap a, SkiaSharp.SKBitmap b)
    {
        a.Width.Should().Be(b.Width);
        a.Height.Should().Be(b.Height);
        var n = 0;
        for (var y = 0; y < a.Height; y++)
            for (var x = 0; x < a.Width; x++)
            {
                var p = a.GetPixel(x, y);
                var q = b.GetPixel(x, y);
                if (Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue) > 96) n++;
            }
        return n;
    }

    [Fact]
    public void JustifiedLineWhoseWordSpacingAlsoReachesTextInsideQ_IsReportedAndThatTextStays()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        // q saves the Tw line 2 set and the text inside it still uses it, so
        // rewriting that Tw would widen the spaces of a line far below.
        var lines = Lines(Paragraph, (_, _) => 50, justifyTo: 490).Split('\n').ToList();
        lines.Insert(2, "q BT /F1 12 Tf 50 300 Td (far below with spaces here) Tj ET Q");
        var original = Fixture(string.Join("\n", lines));
        using var doc = PdfDocument.Open(original);
        doc.RedactText(Term, RedactionOptions.Default with { Width = WidthPolicy.CloseGap, DrawBox = false });
        var afterPath = WriteTemp(doc.SaveToBytes());

        doc.RedactionLedger.WidthNotes.Should().ContainSingle().Which.Should().Contain("not re-justified");
        var farY = 792 - 300;
        Glyphs(afterPath).Where(g => Math.Abs(g.Y - farY) < 3).Select(g => g.X)
            .Should().Equal(Glyphs(WriteTemp(original)).Where(g => Math.Abs(g.Y - farY) < 3).Select(g => g.X),
                (a, b) => Math.Abs(a - b) < 0.05, "text outside the redacted line must not move");
        (MutoolTextExtractor.ExtractPage(afterPath, 1) ?? "").Should().NotContain(Term);
    }

    [Fact]
    public void JustifiedLineWhoseLeadInSharesTheLineAbovesWordSpacing_IsRejustifiedOverItsOwnRun()
    {
        // scotus-trump-v-us p.40's shape: the line's lead-in run shows its space
        // under the Tw that justifies the line above; the rest of the line has a
        // Tw of its own. Only that Tw is rewritten and only its spaces widen, so
        // the line still spans the column and the line above does not move.
        var lines = Lines(Paragraph, (_, _) => 50, justifyTo: 490).Split('\n');
        const string lead = "Pack ", rest = "my box with SECRET liquor jugs today";
        var sharedTw = WordSpacingOf(string.Join("\n", lines), line: 0);
        var ownTw = (490 - 50 - NaturalWidth(lead + rest) - sharedTw) / rest.Count(c => c == ' ');
        lines[1] = $"BT /F1 12 Tf 50 {Fmt(Top - Leading)} Td ({lead}) Tj {Fmt(ownTw)} Tw ({rest}) Tj ET";
        var content = string.Join("\n", lines);

        var (before, after, _, saved) = RedactWithFile(content);

        FirstOf(after).Should().BeApproximately(FirstOf(before), 0.3);
        LastOf(after).Should().BeApproximately(LastOf(before), 0.3, "the line still ends at the column edge");
        OtherLinesStayed(before, after);
        TwOperands(saved).Should().NotContain(v => Math.Abs(v - ownTw) < 1e-3)
            .And.Contain(v => Math.Abs(v - sharedTw) < 1e-3, "the shared Tw still justifies the line above");
    }

    [Fact]
    public void JustifiedLineEndingInASpace_StillEndsAtTheColumnEdge()
    {
        // scotus-trump-v-us p.40 again: a negative Tc starts the trailing space
        // inside the last glyph's box. Widening it moves nothing on the line, so
        // counting it as a word space left the line one share short.
        var lines = Lines(Paragraph, (_, _) => 50, justifyTo: 490).Split('\n');
        const string text = "Pack my box with SECRET liquor jugs today";
        const double tc = -0.05;
        var tw = (490 - 50 - NaturalWidth(text) - tc * text.Length) / text.Count(c => c == ' ');
        lines[1] = $"BT /F1 12 Tf {Fmt(tc)} Tc {Fmt(tw)} Tw 50 {Fmt(Top - Leading)} Td ({text} ) Tj 0 Tc ET";

        var (before, after, _) = Redact(string.Join("\n", lines));

        FirstOf(after).Should().BeApproximately(FirstOf(before), 0.3);
        LastOf(after).Should().BeApproximately(LastOf(before), 0.3, "the line still ends at the column edge");
        OtherLinesStayed(before, after);
    }

    [Fact]
    public void JustifiedLineWithAnInvisibleSpaceOfItsOwn_StretchesOnlyTheSpacesItShows()
    {
        // scotus-trump-v-us p.40 once more: an /Artifact space under 3 Tr sits
        // between the footnote mark and the line's first word, with a Tw of its
        // own. Stretching it widened nothing visible and moved the word after it.
        var lines = Lines(Paragraph, (_, _) => 50, justifyTo: 490).Split('\n');
        const string lead = "Pack", rest = "my box with SECRET liquor jugs today";
        var y = Fmt(Top - Leading);
        var restX = 50 + NaturalWidth(lead + " ");
        var tw = (490 - 50 - NaturalWidth(lead + " " + rest)) / rest.Count(c => c == ' ');
        lines[1] = $"BT /F1 12 Tf 50 {y} Td ({lead}) Tj ET\n" +
                   $"BT /F1 12 Tf 0 Tw 3 Tr {Fmt(50 + NaturalWidth(lead))} {y} Td ( ) Tj 0 Tr ET\n" +
                   $"BT /F1 12 Tf {Fmt(tw)} Tw {Fmt(restX)} {y} Td ({rest}) Tj ET";

        var (before, after, _) = Redact(string.Join("\n", lines));

        OnLine(after, 1).First(g => g.Char == "m").X.Should().BeApproximately(
            OnLine(before, 1).First(g => g.Char == "m").X, 0.3, "no visible space stands before it");
        LastOf(after).Should().BeApproximately(LastOf(before), 0.3, "the line still ends at the column edge");
        OtherLinesStayed(before, after);
    }

    [Fact]
    public void JustifiedLineBetweenAHeadingAndAShortLine_IsStillRejustified()
    {
        // scotus-trump-v-us p.2's first body line: the centred heading above
        // and a short line below outvoted the one full neighbour, so the line
        // was read as left-aligned and lost its right margin by the removed
        // width. A neighbour that shares both its edges settles it.
        var lines = Lines(Paragraph, (_, _) => 50, justifyTo: 490).Split('\n');
        string Centred(string text, int i) =>
            $"BT /F1 12 Tf 0 Tw {Fmt(270 - NaturalWidth(text) / 2)} {Fmt(Top - i * Leading)} Td ({text}) Tj ET";
        lines[0] = Centred("Syllabus", 0);
        lines[3] = Centred("Pp. 5 to 15", 3);

        var (before, after, _) = Redact(string.Join("\n", lines));

        FirstOf(after).Should().BeApproximately(FirstOf(before), 0.3);
        LastOf(after).Should().BeApproximately(LastOf(before), 0.3, "the line still ends at the column edge");
        OtherLinesStayed(before, after);
    }

    [Fact]
    public void JustifiedWithOneSharedWordSpacing_IsReportedNotRejustified()
    {
        // Courier: every line below has the same length and spacing, so one Tw
        // justifies them all — rewriting it would move the other lines.
        const string content =
            "BT /F2 12 Tf 2.5 Tw 50 500 Td (alpha bravos delta hotel) Tj 0 -14.4 Td " +
            "(alpha SECRET delta hotel) Tj 0 -14.4 Td (gamma charly delta india) Tj ET";

        using var doc = PdfDocument.Open(Fixture(content));
        doc.RedactText(Term, RedactionOptions.Default with { Width = WidthPolicy.CloseGap, DrawBox = false });
        doc.RedactionLedger.WidthNotes.Should().ContainSingle().Which.Should().Contain("not re-justified");
        MutoolTextExtractor.ExtractPage(WriteTemp(doc.SaveToBytes()), 1).Should().NotContain(Term);
    }

    /// <summary>
    /// #1751 — a table of contents whose next entry is indented: the entry
    /// shares its right edge (the page number) with its neighbour and its left
    /// edge only with an entry further down. Read as right-aligned, the entry
    /// kept its page number and moved its number right by the removed width,
    /// off the margin the other entry still marks, with no note. Both edges are
    /// the page's: it is closed from its start and the short end is reported.
    /// </summary>
    [Theory]
    [InlineData(WidthPolicy.CloseGap)]
    [InlineData(WidthPolicy.FixedMarker)]
    public void TableOfContentsEntry_KeepsItsMargin_AndReportsItsEnd(WidthPolicy policy)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        string Entry(string title, double x, double y)
        {
            var end = x + NaturalWidth(title);
            var dots = new string('.', (int)((528 - 4 - end) / NaturalWidth(".")));
            return $"BT /F1 12 Tf {Fmt(x)} {Fmt(y)} Td ({title}) Tj ET\n" +
                   $"BT /F1 12 Tf {Fmt(528 - NaturalWidth(dots))} {Fmt(y)} Td ({dots}) Tj ET\n" +
                   $"BT /F1 12 Tf {Fmt(540 - NaturalWidth("1"))} {Fmt(y)} Td (1) Tj ET\n";
        }
        var content = Entry($"1. {Term} Heading", 50, Top) + Entry("Content", 70, Top - 2 * Leading) +
                      Entry("Index", 50, Top - 4 * Leading);
        var original = Fixture(content);
        byte[] saved;
        using (var doc = PdfDocument.Open(original))
        {
            doc.RedactText(Term, RedactionOptions.Default with { Width = policy, DrawBox = policy == WidthPolicy.FixedMarker })
                .VerifiedRemovals.Should().Be(1);
            doc.RedactionLedger.WidthNotes.Should().ContainSingle().Which.Should().Contain("not re-justified");
            saved = doc.SaveToBytes();
        }
        Excise.TestSupport.SavedPdfLeakScanner.FindTerm(saved, Term).Should().BeEmpty();
        var afterPath = WriteTemp(saved);
        (MutoolTextExtractor.ExtractPage(afterPath, 1) ?? "").Should().NotContain(Term);

        var y = 792 - Top;
        var before = Glyphs(WriteTemp(original)).Where(g => Math.Abs(g.Y - y) < 3).OrderBy(g => g.X).ToList();
        var after = Glyphs(afterPath).Where(g => Math.Abs(g.Y - y) < 3).OrderBy(g => g.X).ToList();
        after[0].X.Should().BeApproximately(before[0].X, 0.05, "the entry keeps the margin the entry below it marks");
        after.Single(g => g.Char == "H").X.Should().BeLessThan(before.Single(g => g.Char == "H").X - 20,
            "the gap is closed from the entry's start");
    }

    /// <summary>
    /// #1751 (irs-1040 p.1) — a form question ends in a dot leader set one dot
    /// per operator, 12 pt apart, filling up to the answer column. The line was
    /// cut between two dots: the dots before the cut moved with the closed
    /// question and the rest stayed, so one leader space was wider by exactly
    /// the closed width, with no note. The leader now moves as one, keeping its
    /// pitch; it stops short of the answer column, and that is reported.
    /// </summary>
    [Theory]
    [InlineData(WidthPolicy.CloseGap)]
    [InlineData(WidthPolicy.FixedMarker)]
    public void ADotLeader_MovesAsOne_AndItsShortEndIsReported(WidthPolicy policy)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var question = $"Did you sell any {Term} assets this year? (See instructions.) ";
        var end = 50 + NaturalWidth(question);
        var dots = new StringBuilder();
        // One dot per operator, 12 pt apart: the first Td steps from the line's
        // start to the leader, each next one from the dot before.
        var first = Math.Ceiling((end + 6 - 50) / 12) * 12;
        for (var x = first; 50 + x < 480; x += 12)
            dots.Append($"{Fmt(x == first ? first : 12)} 0 Td (.) Tj ");
        var content = $"BT /F1 12 Tf 50 {Fmt(Top)} Td ({question}) Tj {dots}ET\n" +
                      $"BT /F1 12 Tf 500 {Fmt(Top)} Td (Yes) Tj ET\n";
        var original = Fixture(content);
        byte[] saved;
        using (var doc = PdfDocument.Open(original))
        {
            doc.RedactText(Term, RedactionOptions.Default with { Width = policy, DrawBox = policy == WidthPolicy.FixedMarker })
                .VerifiedRemovals.Should().Be(1);
            doc.RedactionLedger.WidthNotes.Should().ContainSingle().Which.Should().Contain("dot leader");
            saved = doc.SaveToBytes();
        }
        Excise.TestSupport.SavedPdfLeakScanner.FindTerm(saved, Term).Should().BeEmpty();
        var afterPath = WriteTemp(saved);
        (MutoolTextExtractor.ExtractPage(afterPath, 1) ?? "").Should().NotContain(Term);

        var y = 792 - Top;
        // The leader: the dots after the question's closing parenthesis.
        List<double> Dots(string path)
        {
            var line = Glyphs(path).Where(g => Math.Abs(g.Y - y) < 3).ToList();
            var paren = line.Last(g => g.Char == ")").X;
            return line.Where(g => g.Char == "." && g.X > paren).Select(g => g.X).OrderBy(x => x).ToList();
        }
        var before = Dots(WriteTemp(original));
        var after = Dots(afterPath);
        before.Count.Should().BeGreaterThan(3);
        after.Should().HaveCount(before.Count);
        var shift = after[0] - before[0];
        shift.Should().BeLessThan(-10, "the leader moved with its closed question");
        after.Zip(before, (a, b) => a - b).Should().OnlyContain(d => Math.Abs(d - shift) < 0.05,
            "every dot moves by the same amount, so the leader keeps its pitch");
        Glyphs(afterPath).Single(g => g.Char == "Y").X.Should().BeApproximately(500, 0.05, "the answer column stays");
    }

    // ---------------------------------------------------------------- helpers

    private (List<MutoolGlyphPositions.Glyph> Before, List<MutoolGlyphPositions.Glyph> After, double Closed)
        Redact(string content, int line = 1)
    {
        var (before, after, closed, _) = RedactWithFile(content, line);
        return (before, after, closed);
    }

    private (List<MutoolGlyphPositions.Glyph> Before, List<MutoolGlyphPositions.Glyph> After, double Closed, byte[] Saved)
        RedactWithFile(string content, int line = 1)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var original = Fixture(content);
        byte[] saved;
        using (var doc = PdfDocument.Open(original))
        {
            doc.RedactText(Term, RedactionOptions.Default with { Width = WidthPolicy.CloseGap, DrawBox = false })
                .VerifiedRemovals.Should().Be(1);
            doc.RedactionLedger.WidthNotes.Should().BeEmpty();
            saved = doc.SaveToBytes();
        }
        var afterPath = WriteTemp(saved);
        (MutoolTextExtractor.ExtractPage(afterPath, 1) ?? "").Should().NotContain(Term);

        var before = Glyphs(WriteTemp(original));
        var after = Glyphs(afterPath);
        var termLine = OnLine(before, line);
        var chars = string.Concat(termLine.Select(g => g.Char));
        var at = chars.IndexOf(Term, StringComparison.Ordinal);
        at.Should().BeGreaterThan(0);
        var closed = termLine[at + Term.Length].X - termLine[at].X;
        return (before, after, closed, saved);
    }

    private static List<MutoolGlyphPositions.Glyph> Glyphs(string path)
    {
        var glyphs = MutoolGlyphPositions.ExtractPage(path, 1);
        glyphs.Should().NotBeNull();
        return glyphs!.ToList();
    }

    /// <summary>The glyphs of paragraph line <paramref name="line"/>, left to right. mutool's y points down.</summary>
    private static List<MutoolGlyphPositions.Glyph> OnLine(List<MutoolGlyphPositions.Glyph> glyphs, int line)
    {
        var y = 792 - (Top - line * Leading);
        return glyphs.Where(g => Math.Abs(g.Y - y) < 3).OrderBy(g => g.X).ToList();
    }

    private static double FirstOf(List<MutoolGlyphPositions.Glyph> glyphs, int line = 1) => OnLine(glyphs, line)[0].X;

    private static double LastOf(List<MutoolGlyphPositions.Glyph> glyphs, int line = 1) => OnLine(glyphs, line)[^1].X;

    private static void OtherLinesStayed(List<MutoolGlyphPositions.Glyph> before, List<MutoolGlyphPositions.Glyph> after)
    {
        foreach (var line in new[] { 0, 2, 3 })
        {
            var b = OnLine(before, line);
            var a = OnLine(after, line);
            a.Select(g => g.X).Should().Equal(b.Select(g => g.X), (x, y) => Math.Abs(x - y) < 0.05,
                $"line {line} is not the redacted line and must not move");
        }
    }

    /// <summary>
    /// One text object per line at x = <paramref name="x"/>(natural width,
    /// line). With <paramref name="justifyTo"/>, every line but the last gets
    /// the Tw that makes it end there; the last sets 0.
    /// </summary>
    private static string Lines(string[] lines, Func<double, int, double> x, double? justifyTo = null)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < lines.Length; i++)
        {
            var natural = NaturalWidth(lines[i]);
            var left = x(natural, i);
            var tw = justifyTo is double edge && i < lines.Length - 1
                ? (edge - left - natural) / lines[i].Count(c => c == ' ')
                : 0;
            sb.Append("BT /F1 12 Tf ");
            if (justifyTo != null) sb.Append(Fmt(tw)).Append(" Tw ");
            sb.Append(Fmt(left)).Append(' ').Append(Fmt(Top - i * Leading)).Append(" Td (")
              .Append(Escape(lines[i])).Append(") Tj ET\n");
        }
        return sb.ToString();
    }

    private static double WordSpacingOf(string content, int line) =>
        double.Parse(content.Split('\n')[line].Split(' ')[4], CultureInfo.InvariantCulture);

    /// <summary>The line's advance with no spacing, as excise measures it — fixture construction, not the oracle.</summary>
    private static double NaturalWidth(string text)
    {
        using var doc = PdfDocument.Open(Fixture($"BT /F1 12 Tf 0 0 Td ({Escape(text)}) Tj ET"));
        var letters = doc.GetPage(1).Letters;
        return letters.Max(l => l.StartX + l.Width);
    }

    /// <summary>
    /// A centred or right-aligned line's original start measures its original
    /// length, removed word included; no positioning operand may restate it.
    /// </summary>
    private static void OldStartIsNotInTheFile(List<MutoolGlyphPositions.Glyph> before, byte[] saved)
    {
        var oldStart = FirstOf(before);
        using var doc = PdfDocument.Open(saved);
        doc.GetPage(1).GetContentStream().Operators
            .Where(op => op.Name is "Td" or "TD" or "Tm")
            .SelectMany(op => op.Operands)
            .Select(o => o.TryGetNumber(out var v) ? v : double.NaN)
            .Should().NotContain(v => Math.Abs(v - oldStart) < 0.05,
                "the line was re-anchored by rewriting its positioning, not by moving it after the fact");
    }

    private static List<double> TwOperands(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        return doc.GetPage(1).GetContentStream().Operators
            .Where(op => op.Name == "Tw" && op.Operands.Count == 1 && op.Operands[0].TryGetNumber(out _))
            .Select(op => { op.Operands[0].TryGetNumber(out var v); return v; })
            .ToList();
    }

    private static string Escape(string text) =>
        text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");

    private static string Fmt(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

    private string WriteTemp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-align-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        _temp.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var path in _temp)
        {
            try { File.Delete(path); } catch { /* best effort */ }
        }
    }

    private static byte[] Fixture(string content)
    {
        var bodies = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Fmt(PageWidth)} 792] /Contents 4 0 R " +
            "/Resources << /Font << /F1 5 0 R /F2 6 0 R >> >> >>",
            $"<< /Length {Encoding.Latin1.GetByteCount(content)} >>\nstream\n{content}\nendstream",
            // Byte 174 draws the fi ligature, for the ligature rows.
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding << /BaseEncoding /WinAnsiEncoding /Differences [174 /fi] >> >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>",
        };
        using var ms = new MemoryStream();
        void Write(string value) => ms.Write(Encoding.Latin1.GetBytes(value));
        Write("%PDF-1.7\n");
        var offsets = new long[bodies.Length + 1];
        for (var i = 0; i < bodies.Length; i++)
        {
            offsets[i + 1] = ms.Position;
            Write($"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }
        var xref = ms.Position;
        Write($"xref\n0 {bodies.Length + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= bodies.Length; i++)
            Write($"{offsets[i]:D10} 00000 n \n");
        Write($"trailer\n<< /Root 1 0 R /Size {bodies.Length + 1} >>\nstartxref\n{xref}\n%%EOF");
        return ms.ToArray();
    }
}
