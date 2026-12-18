using System.Text;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text.Segmentation;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>
/// #2166: <c>hello_world_2_pages_split_streams.pdf</c> left two of four
/// occurrences readable and reported "Redacted 4". Three defects:
/// a <c>BT</c> inside an open text object made the remover skip the first
/// object; content two pages share was rewritten in place, so one page's edit
/// became the other page's content; and the located count summed every pass,
/// counting a survivor once per pass. Every leak assertion reads the saved file
/// with MuPDF or the decompressing byte scan, never excise's own extractor.
/// </summary>
public class SharedContentAndMalformedTextObjectRedactionTests
{
    private static int MutoolCount(byte[] pdf, string term) =>
        Regex.Matches(MutoolTextOracle.ExtractAllPages(pdf), Regex.Escape(term)).Count;

    [Fact]
    public void PdfiumSplitStreamsFixture_RemovesEveryOccurrence_AndCountsWhatLanded()
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        var path = TestRepoLayout.FindFile("test-pdfs", "pdfium", "hello_world_2_pages_split_streams.pdf");
        Assert.SkipWhen(path == null, TestRepoLayout.AbsenceReason("pdfium corpus",
            "test-pdfs/pdfium/hello_world_2_pages_split_streams.pdf"));
        var original = File.ReadAllBytes(path!);
        var before = MutoolCount(original, "world");
        before.Should().Be(4, "sanity: two pages draw the same two lines");

        using var doc = PdfDocument.Open(original);
        var report = doc.RedactText("world", RedactionOptions.Default);
        var saved = doc.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, "world").Should().BeEmpty();
        var after = MutoolCount(saved, "world");
        after.Should().Be(0, "the first text object is never closed by ET and must still be redacted");
        report.Survived.Should().Be(0);
        report.VerifiedRemovals.Should().Be(before - after, "the headline is what left the saved file");
        for (var page = 1; page <= 2; page++)
            MutoolTextOracle.ExtractPage(saved, page).Should().Contain("Hello").And.Contain("Goodbye",
                "only the term goes, on both pages");
    }

    // A3: one stream, the first BT never closed before the second opens.
    private const string NestedBt = "BT 20 50 Td /F1 12 Tf (Hello, world!) Tj BT 20 100 Td (Goodbye, world!) Tj ET";
    // T1: a show with no BT at all, then a proper text object.
    private const string NoBt = "/F1 12 Tf (Hello, world!) Tj BT /F1 12 Tf 20 100 Td (Goodbye, world!) Tj ET";
    // T2: a show after ET.
    private const string AfterEt = "BT /F1 12 Tf 20 100 Td (Goodbye, world!) Tj ET (Hello, world!) Tj";

    [Theory]
    [InlineData(NestedBt, WidthPolicy.OvershootPreserveLayout)]
    [InlineData(NoBt, WidthPolicy.OvershootPreserveLayout)]
    [InlineData(AfterEt, WidthPolicy.OvershootPreserveLayout)]
    // Width-closing runs the orphan split under the ledger's adjustment.
    [InlineData(NestedBt, WidthPolicy.CloseGap)]
    [InlineData(NoBt, WidthPolicy.CloseGap)]
    [InlineData(AfterEt, WidthPolicy.CloseGap)]
    [InlineData(NoBt, WidthPolicy.FixedMarker)]
    [InlineData(AfterEt, WidthPolicy.FixedMarker)]
    public void TextShownOutsideAClosedTextObject_IsRemoved(string content, WidthPolicy width)
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        var original = BuildPdf(pageCount: 1, ContentsLayout.SharedStream, content);
        MutoolCount(original, "world").Should().Be(2, "sanity: MuPDF reads both shows");

        using var doc = PdfDocument.Open(original);
        var report = doc.RedactText("world", RedactionOptions.Default with { Width = width });
        var saved = doc.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, "world").Should().BeEmpty();
        var text = MutoolTextOracle.ExtractAllPages(saved);
        text.Should().NotContain("world").And.Contain("Hello").And.Contain("Goodbye");
        report.Survived.Should().Be(0);
        report.VerifiedRemovals.Should().Be(2);
    }

    [Theory]
    [InlineData("/x /y (Hello, world!) \"")]
    // #2254: MuPDF draws a " with too few operands; it has no aw/ac to write.
    [InlineData("(Hello, world!) 5 \"")]
    public void ASurvivor_IsNotCountedAsRemoved(string orphanShow)
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        // A " outside every text object whose aw/ac are names: there is no Tw/Tc
        // to write, so the split refuses, and a reconstruction there would move
        // later text. MuPDF draws it (Poppler and Ghostscript refuse the operand
        // types), so it survives and must be reported, not counted (once per
        // pass) as removed. (Before #2249 any orphan ' did; before #2252 one with
        // a stray leading operand did.)
        var original = BuildPdf(pageCount: 1, ContentsLayout.SharedStream,
            "BT /F1 12 Tf 14 TL 20 150 Td (Goodbye, world!) Tj ET " + orphanShow);
        var before = MutoolCount(original, "world");
        before.Should().Be(2, "sanity: MuPDF reads both shows");

        using var doc = PdfDocument.Open(original);
        var report = doc.RedactText("world", RedactionOptions.Default);
        var after = MutoolCount(doc.SaveToBytes(), "world");
        after.Should().Be(1, "the orphan \" is not split; if it ever is, this test needs a new survivor");

        report.Survived.Should().Be(after, "verification agrees with MuPDF on what is left");
        report.VerifiedRemovals.Should().Be(before - after);
        report.IsCleanSuccess.Should().Be(after == 0);
    }

    // #2249: ' and " shows, outside and inside a text object. Each line has
    // unmarked text after the term in the same operand, a later Tj on the same
    // line that draws from the pen the quote operator left, and a later ' line
    // that steps from the line matrix the quote operator set. " also sets
    // Tw/Tc, which "Later on" (a space, so Tw counts) draws under.
    private const string Head = "BT /F1 12 Tf 14 TL 20 150 Td (Goodbye) Tj ";
    private const string QuoteOrphan = Head + "ET (Hello, world! Keep ) ' (Later on) Tj (Next line) '";
    private const string DoubleQuoteOrphan = Head + "ET 4 1 (Hello, world! Keep ) \" (Later on) Tj (Next line) '";
    private const string QuoteInBlock = Head + "(Hello, world! Keep ) ' (Later on) Tj (Next line) ' ET";
    private const string DoubleQuoteInBlock = Head + "4 1 (Hello, world! Keep ) \" (Later on) Tj (Next line) ' ET";

    private static readonly string[] KeptWords = { "Goodbye", "Hello,", "Keep", "Later", "on", "Next", "line" };
    // Words a width-closing profile may move along their line: those after the cut on its line.
    private static readonly string[] ReflowedWords = { "Keep", "Later", "on" };

    [Theory]
    [InlineData(QuoteOrphan, RedactionProfile.Standard)]
    [InlineData(DoubleQuoteOrphan, RedactionProfile.Standard)]
    [InlineData(QuoteInBlock, RedactionProfile.Standard)]
    [InlineData(DoubleQuoteInBlock, RedactionProfile.Standard)]
    [InlineData(QuoteOrphan, RedactionProfile.Maximum)]
    [InlineData(DoubleQuoteOrphan, RedactionProfile.Maximum)]
    [InlineData(QuoteInBlock, RedactionProfile.Maximum)]
    [InlineData(DoubleQuoteInBlock, RedactionProfile.Maximum)]
    public void QuoteOperatorShows_AreCut_AndLaterTextDoesNotMove(string content, RedactionProfile profile)
        => AssertTermCut_AndKeptWordsStay(content, profile);

    // #2252: a show with a stray operand before its own. MuPDF, Poppler and
    // Ghostscript all draw the LAST string (the operand ISO 32000-2's arity
    // makes the operator's), as the walker does. The stray is (world), so the
    // byte scan also proves the undrawn stray left the stream. " keeps numeric
    // aw/ac: MuPDF reads a leading NUMBER stray as aw, the others do not.
    // Tj and TJ lead with a space so MuPDF splits "Goodbye" from "Hello,".
    private const string StrayTjOrphan = Head + "ET (world) ( Hello, world! Keep ) Tj (Later on) Tj (Next line) '";
    private const string StrayTJOrphan = Head + "ET (world) [( Hello, world! Keep )] TJ (Later on) Tj (Next line) '";
    private const string StrayQuoteOrphan = Head + "ET (world) (Hello, world! Keep ) ' (Later on) Tj (Next line) '";
    private const string StrayDoubleQuoteOrphan = Head + "ET (world) 4 1 (Hello, world! Keep ) \" (Later on) Tj (Next line) '";
    private const string StrayTjInBlock = Head + "(world) ( Hello, world! Keep ) Tj (Later on) Tj (Next line) ' ET";
    private const string StrayTJInBlock = Head + "(world) [( Hello, world! Keep )] TJ (Later on) Tj (Next line) ' ET";
    private const string StrayQuoteInBlock = Head + "(world) (Hello, world! Keep ) ' (Later on) Tj (Next line) ' ET";
    private const string StrayDoubleQuoteInBlock = Head + "(world) 4 1 (Hello, world! Keep ) \" (Later on) Tj (Next line) ' ET";

    [Theory]
    [InlineData(StrayTjOrphan, RedactionProfile.Standard)]
    [InlineData(StrayTJOrphan, RedactionProfile.Standard)]
    [InlineData(StrayQuoteOrphan, RedactionProfile.Standard)]
    [InlineData(StrayDoubleQuoteOrphan, RedactionProfile.Standard)]
    [InlineData(StrayTjInBlock, RedactionProfile.Standard)]
    [InlineData(StrayTJInBlock, RedactionProfile.Standard)]
    [InlineData(StrayQuoteInBlock, RedactionProfile.Standard)]
    [InlineData(StrayDoubleQuoteInBlock, RedactionProfile.Standard)]
    [InlineData(StrayTjOrphan, RedactionProfile.Maximum)]
    [InlineData(StrayTJOrphan, RedactionProfile.Maximum)]
    [InlineData(StrayQuoteOrphan, RedactionProfile.Maximum)]
    [InlineData(StrayDoubleQuoteOrphan, RedactionProfile.Maximum)]
    [InlineData(StrayTjInBlock, RedactionProfile.Maximum)]
    [InlineData(StrayTJInBlock, RedactionProfile.Maximum)]
    [InlineData(StrayQuoteInBlock, RedactionProfile.Maximum)]
    [InlineData(StrayDoubleQuoteInBlock, RedactionProfile.Maximum)]
    public void ShowsWithAStrayLeadingOperand_AreCut_AndLaterTextDoesNotMove(string content, RedactionProfile profile)
        => AssertTermCut_AndKeptWordsStay(content, profile);

    // #2254: a stray AFTER the operand. MuPDF draws the last string (TJ: the
    // last array) and skips what follows; Poppler and Ghostscript reject the
    // type and draw nothing, so MuPDF is the oracle that sees this text.
    private const string TrailingTjOrphan = Head + "ET ( Hello, world! Keep ) 5 Tj (Later on) Tj (Next line) '";
    private const string TrailingNameTjOrphan = Head + "ET ( Hello, world! Keep ) /N Tj (Later on) Tj (Next line) '";
    private const string TrailingTJOrphan = Head + "ET [( Hello, world! Keep )] (x) TJ (Later on) Tj (Next line) '";
    private const string TrailingQuoteOrphan = Head + "ET (Hello, world! Keep ) 5 ' (Later on) Tj (Next line) '";
    private const string TrailingDoubleQuoteOrphan = Head + "ET 4 1 (Hello, world! Keep ) 5 \" (Later on) Tj (Next line) '";
    private const string TrailingTjInBlock = Head + "( Hello, world! Keep ) 5 Tj (Later on) Tj (Next line) ' ET";
    private const string TrailingTJInBlock = Head + "[( Hello, world! Keep )] 5 TJ (Later on) Tj (Next line) ' ET";
    private const string TrailingQuoteInBlock = Head + "(Hello, world! Keep ) 5 ' (Later on) Tj (Next line) ' ET";
    private const string TrailingDoubleQuoteInBlock = Head + "4 1 (Hello, world! Keep ) 5 \" (Later on) Tj (Next line) ' ET";

    [Theory]
    [InlineData(TrailingTjOrphan, RedactionProfile.Standard)]
    [InlineData(TrailingNameTjOrphan, RedactionProfile.Standard)]
    [InlineData(TrailingTJOrphan, RedactionProfile.Standard)]
    [InlineData(TrailingQuoteOrphan, RedactionProfile.Standard)]
    [InlineData(TrailingDoubleQuoteOrphan, RedactionProfile.Standard)]
    [InlineData(TrailingTjInBlock, RedactionProfile.Standard)]
    [InlineData(TrailingTJInBlock, RedactionProfile.Standard)]
    [InlineData(TrailingQuoteInBlock, RedactionProfile.Standard)]
    [InlineData(TrailingDoubleQuoteInBlock, RedactionProfile.Standard)]
    [InlineData(TrailingTjOrphan, RedactionProfile.Maximum)]
    [InlineData(TrailingNameTjOrphan, RedactionProfile.Maximum)]
    [InlineData(TrailingTJOrphan, RedactionProfile.Maximum)]
    [InlineData(TrailingQuoteOrphan, RedactionProfile.Maximum)]
    [InlineData(TrailingDoubleQuoteOrphan, RedactionProfile.Maximum)]
    [InlineData(TrailingTjInBlock, RedactionProfile.Maximum)]
    [InlineData(TrailingTJInBlock, RedactionProfile.Maximum)]
    [InlineData(TrailingQuoteInBlock, RedactionProfile.Maximum)]
    [InlineData(TrailingDoubleQuoteInBlock, RedactionProfile.Maximum)]
    public void ShowsWithAStrayTrailingOperand_AreCut_AndLaterTextDoesNotMove(string content, RedactionProfile profile)
        => AssertTermCut_AndKeptWordsStay(content, profile);

    /// <summary>
    /// Redact "world" from <paramref name="content"/>: it leaves the saved bytes
    /// and MuPDF's text, and every kept word keeps its line and (unless the
    /// profile reflows its line) its place.
    /// </summary>
    private static void AssertTermCut_AndKeptWordsStay(string content, RedactionProfile profile)
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        var original = BuildPdf(pageCount: 1, ContentsLayout.SharedStream, content);
        MutoolCount(original, "world").Should().Be(1, "sanity: MuPDF reads the quoted show");
        var before = MutoolStextOracle.Words(original, 1, 792);

        using var doc = PdfDocument.Open(original);
        var report = doc.RedactText("world", RedactionOptions.ForProfile(profile));
        var saved = doc.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, "world").Should().BeEmpty();
        MutoolTextOracle.ExtractAllPages(saved).Should().NotContain("world");
        report.Survived.Should().Be(0);
        report.VerifiedRemovals.Should().Be(1);

        var after = MutoolStextOracle.Words(saved, 1, 792);
        foreach (var word in KeptWords)
        {
            var was = before.Single(w => w.Text == word);
            after.Where(w => w.Text == word).Should().ContainSingle($"'{word}' is not marked and must survive");
            var now = after.Single(w => w.Text == word);
            now.Bottom.Should().BeApproximately(was.Bottom, 0.01, $"'{word}' keeps its line (the T* side effect)");
            if (profile == RedactionProfile.Standard || !ReflowedWords.Contains(word))
                now.Left.Should().BeApproximately(was.Left, 0.01, $"'{word}' keeps its place on the line");
        }
        if (content.Contains('"'))
        {
            // " set Tw 4 and Tc 1; the gap in "Later on" carries both.
            var gap = after.Single(w => w.Text == "on").Left - after.Single(w => w.Text == "Later").Right;
            var gapBefore = before.Single(w => w.Text == "on").Left - before.Single(w => w.Text == "Later").Right;
            gap.Should().BeApproximately(gapBefore, 0.01, "the Tw/Tc that \" set still apply");
        }
    }

    [Theory]
    [InlineData(ContentsLayout.SharedStream)]
    [InlineData(ContentsLayout.SharedArray)]
    [InlineData(ContentsLayout.SharedArrayElement)]
    public void AreaRedactionOnOnePage_LeavesThePageThatSharesItsContentIntact(ContentsLayout layout)
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        var original = BuildPdf(pageCount: 2, layout,
            "BT /F1 12 Tf 72 720 Td (SECRET) Tj ET",
            "BT /F1 12 Tf 72 650 Td (Public) Tj ET");
        for (var page = 1; page <= 2; page++)
            MutoolTextOracle.ExtractPage(original, page).Should().Contain("SECRET").And.Contain("Public",
                "sanity: both pages draw both lines");

        using var doc = PdfDocument.Open(original);
        doc.GetPage(1).RedactArea(new PdfRectangle(0, 710, 612, 740), RedactionOptions.Default);
        var saved = doc.SaveToBytes();

        var page1 = MutoolTextOracle.ExtractPage(saved, 1);
        page1.Should().NotContain("SECRET").And.Contain("Public");
        var page2 = MutoolTextOracle.ExtractPage(saved, 2);
        page2.Should().Contain("SECRET", "page 2 was not marked; its text is not page 1's to remove")
            .And.Contain("Public");
        SavedPdfLeakScanner.FindTerm(saved, "SECRET").Should().NotBeEmpty("page 2 still draws its own copy");

        // Page 1's own output holds no copy of the term: only page 2 reaches the original.
        using var reopened = PdfDocument.Open(saved);
        Encoding.Latin1.GetString(reopened.GetPage(1).GetContentStreamBytes()).Should().NotContain("SECRET");
    }

    [Theory]
    [InlineData(ContentsLayout.SharedStream)]
    [InlineData(ContentsLayout.SharedArray)]
    [InlineData(ContentsLayout.SharedArrayElement)]
    public void TermRedaction_OverSharedContent_RemovesEveryCopy(ContentsLayout layout)
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        var original = BuildPdf(pageCount: 2, layout,
            "BT /F1 12 Tf 72 720 Td (SECRET) Tj ET",
            "BT /F1 12 Tf 72 650 Td (Public) Tj ET");

        using var doc = PdfDocument.Open(original);
        var report = doc.RedactText("SECRET", RedactionOptions.Default);
        var saved = doc.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, "SECRET").Should().BeEmpty();
        for (var page = 1; page <= 2; page++)
            MutoolTextOracle.ExtractPage(saved, page).Should().NotContain("SECRET").And.Contain("Public");
        report.Survived.Should().Be(0);
        report.VerifiedRemovals.Should().Be(2);
    }

    public enum ContentsLayout
    {
        /// <summary>Every page's /Contents is the same stream (one body) or array of the bodies.</summary>
        SharedStream,
        /// <summary>Every page's /Contents is one indirect array.</summary>
        SharedArray,
        /// <summary>Each page has its own array; the elements are the same streams.</summary>
        SharedArrayElement,
    }

    /// <summary>
    /// Pages over a Helvetica /F1. SharedStream with one body points every page
    /// at that stream; with several bodies it behaves like SharedArrayElement.
    /// </summary>
    private static byte[] BuildPdf(int pageCount, ContentsLayout layout, params string[] bodies)
    {
        var objects = new List<string>();
        int Add(string body) { objects.Add(body); return objects.Count; }

        var catalog = Add("");
        var pages = Add("");
        var font = Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        var streams = bodies.Select(b => Add($"<< /Length {Encoding.Latin1.GetByteCount(b)} >>\nstream\n{b}\nendstream")).ToList();
        var elements = string.Join(" ", streams.Select(s => $"{s} 0 R"));
        string contents;
        if (layout == ContentsLayout.SharedArray)
            contents = $"{Add($"[{elements}]")} 0 R";
        else if (layout == ContentsLayout.SharedStream && streams.Count == 1)
            contents = $"{streams[0]} 0 R";
        else
            contents = $"[{elements}]";

        var kids = new List<int>();
        for (var i = 0; i < pageCount; i++)
            kids.Add(Add($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 612 792] /Contents {contents} " +
                         $"/Resources << /Font << /F1 {font} 0 R >> >> >>"));
        objects[catalog - 1] = $"<< /Type /Catalog /Pages {pages} 0 R >>";
        objects[pages - 1] = $"<< /Type /Pages /Kids [{string.Join(" ", kids.Select(k => $"{k} 0 R"))}] /Count {pageCount} >>";

        using var ms = new MemoryStream();
        void W(string s) => ms.Write(Encoding.Latin1.GetBytes(s));
        W("%PDF-1.7\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(ms.Position);
            W($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = ms.Position;
        W($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {objects.Count + 1} /Root {catalog} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }
}
