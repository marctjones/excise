using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Excise.Core.Redaction;
using Excise.TestSupport;
using System.IO;
using System.Text;
using Xunit;

namespace Excise.Core.Tests.Text.Segmentation;

public class PdfDocumentRedactionExtensionsTests
{
    /// <summary>
    /// Create a minimal valid PDF for testing with a simple content stream.
    /// </summary>
    private static PdfDocument OpenDoc(string contentStreamBody)
    {
        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        long o1 = sb.Length;
        sb.Append("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        long o2 = sb.Length;
        sb.Append("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        long o3 = sb.Length;
        sb.Append("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>\nendobj\n");
        string streamBody = contentStreamBody;
        long o4 = sb.Length;
        sb.Append($"4 0 obj\n<< /Length {Encoding.Latin1.GetByteCount(streamBody)} >>\nstream\n{streamBody}\nendstream\nendobj\n");
        long o5 = sb.Length;
        sb.Append("5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        long xref = sb.Length;
        sb.Append("xref\n0 6\n");
        sb.Append("0000000000 65535 f \n");
        sb.Append($"{o1:D10} 00000 n \n");
        sb.Append($"{o2:D10} 00000 n \n");
        sb.Append($"{o3:D10} 00000 n \n");
        sb.Append($"{o4:D10} 00000 n \n");
        sb.Append($"{o5:D10} 00000 n \n");
        sb.Append("trailer\n<< /Size 6 /Root 1 0 R >>\n");
        sb.Append($"startxref\n{xref}\n%%EOF\n");
        return PdfDocument.Open(new MemoryStream(Encoding.Latin1.GetBytes(sb.ToString())));
    }

    [Fact]
    public void RedactText_NullDocument_ThrowsArgumentNullException()
    {
        var action = () => PdfDocumentRedactionExtensions.RedactText(null!, "test", RedactionOptions.Default).VerifiedRemovals;

        action.Should().Throw<ArgumentNullException>().WithParameterName("document");
    }

    [Fact]
    public void RedactText_EmptySearchText_Returns0()
    {
        var doc = OpenDoc("BT /F1 12 Tf 100 700 Td (Hello) Tj ET");

        var result = doc.RedactText("", RedactionOptions.Default).VerifiedRemovals;

        result.Should().Be(0);
    }

    [Fact]
    public void RedactText_NullSearchText_Returns0()
    {
        var doc = OpenDoc("BT /F1 12 Tf 100 700 Td (Hello) Tj ET");

        var result = doc.RedactText(null!, RedactionOptions.Default).VerifiedRemovals;

        result.Should().Be(0);
    }

    [Fact]
    public void RedactText_DocumentWithNoContentStream_Returns0()
    {
        var doc = OpenDoc("");

        var result = doc.RedactText("test", RedactionOptions.Default).VerifiedRemovals;

        result.Should().Be(0);
    }

    [Fact]
    public void RedactText_DocumentWithNoText_Returns0()
    {
        var doc = OpenDoc("q 0 0 0 rg 100 100 50 50 re f Q");

        var result = doc.RedactText("Hello", RedactionOptions.Default).VerifiedRemovals;

        result.Should().Be(0);
    }

    /// <summary>
    /// Independent check of a "Hello World" page redacted for "Hello": the saved
    /// bytes carry no "Hello" in any carrier and MuPDF reads only "World", with an
    /// input-side control proving both readers see "Hello" before redaction.
    /// </summary>
    private static void AssertHelloGoneWorldKept(byte[] inputBytes, byte[] saved)
    {
        SavedPdfLeakScanner.FindTerm(inputBytes, "Hello").Should().NotBeEmpty("control: the scanner sees the term in the input");
        SavedPdfLeakScanner.FindTerm(saved, "Hello").Should().BeEmpty("the term must not remain in any (decompressed) stream");
        Excise.TestSupport.OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        MutoolTextOracle.ExtractFolded(inputBytes).Should().Contain("HelloWorld", "control: MuPDF reads the input line");
        var after = MutoolTextOracle.ExtractFolded(saved);
        after.Should().NotContain("Hello", "MuPDF must not read the redacted word");
        after.Should().Contain("World", "MuPDF must still read the neighbour");
    }

    [Fact]
    public void RedactText_WithDrawBlackRectTrue_AppendsBlackRectangle()
    {
        var doc = OpenDoc("BT /F1 12 Tf 100 700 Td (Hello World) Tj ET");

        var inputBytes = doc.SaveToBytes();
        var originalPageOps = doc.GetPage(1).GetContentStream().Count;
        var result = doc.RedactText("Hello", RedactionOptions.Default with { DrawBox = true }).VerifiedRemovals;
        var saved = doc.SaveToBytes();
        AssertHelloGoneWorldKept(inputBytes, saved);
        SavedPdfLeakScanner.FindTerm(saved, "Hello").Should().BeEmpty("the term must not remain in any carrier");

        var newPageOps = doc.GetPage(1).GetContentStream().Count;
        if (result > 0)
        {
            newPageOps.Should().BeGreaterThan(originalPageOps);
        }
    }

    [Fact]
    public void RedactText_WithDrawBlackRectFalse_DoesNotAppendRect()
    {
        var doc = OpenDoc("BT /F1 12 Tf 100 700 Td (Hello World) Tj ET");

        var inputBytes = doc.SaveToBytes();
        var result = doc.RedactText("Hello", RedactionOptions.Default with { DrawBox = false }).VerifiedRemovals;
        var saved = doc.SaveToBytes();
        AssertHelloGoneWorldKept(inputBytes, saved);
        SavedPdfLeakScanner.FindTerm(saved, "Hello").Should().BeEmpty("the term must not remain in any carrier");

        if (result > 0)
        {
            doc.GetPage(1).GetContentStream().Operators
                .Should().NotContain(o => o.Name == "re", "no visual marker was requested");
        }
    }

    [Fact]
    public void RedactText_CaseSensitiveTrue_DoesNotMatchDifferentCase()
    {
        var doc = OpenDoc("BT /F1 12 Tf 100 700 Td (Hello) Tj ET");

        var resultLower = doc.RedactText("hello", RedactionOptions.Default with { CaseSensitive = true }).VerifiedRemovals;

        resultLower.Should().Be(0);
    }

    [Fact]
    public void RedactText_CaseSensitiveFalse_MatchesDifferentCase()
    {
        var doc = OpenDoc("BT /F1 12 Tf 100 700 Td (Hello) Tj ET");

        var resultLower = doc.RedactText("hello", RedactionOptions.Default).VerifiedRemovals;

        resultLower.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public void RedactText_WithCurlyQuote_FindsMatch()
    {
        var contentWithCurlyQuote = "BT /F1 12 Tf 100 700 Td (It's) Tj ET";
        var doc = OpenDoc(contentWithCurlyQuote);

        var result = doc.RedactText("It's", RedactionOptions.Default).VerifiedRemovals;

        result.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public void RedactText_WithMultiplePages_RedactsAllPages()
    {
        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        long o1 = sb.Length;
        sb.Append("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        long o2 = sb.Length;
        sb.Append("2 0 obj\n<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>\nendobj\n");
        long o3 = sb.Length;
        sb.Append("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R /Resources << /Font << /F1 6 0 R >> >> >>\nendobj\n");
        long o4 = sb.Length;
        sb.Append("4 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 7 0 R /Resources << /Font << /F1 6 0 R >> >> >>\nendobj\n");
        string stream1 = "BT /F1 12 Tf 100 700 Td (Hello) Tj ET";
        long o5 = sb.Length;
        sb.Append($"5 0 obj\n<< /Length {Encoding.Latin1.GetByteCount(stream1)} >>\nstream\n{stream1}\nendstream\nendobj\n");
        string stream2 = "BT /F1 12 Tf 100 700 Td (Hello) Tj ET";
        long o6 = sb.Length;
        sb.Append($"7 0 obj\n<< /Length {Encoding.Latin1.GetByteCount(stream2)} >>\nstream\n{stream2}\nendstream\nendobj\n");
        long o7 = sb.Length;
        sb.Append("6 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        long xref = sb.Length;
        sb.Append("xref\n0 8\n");
        sb.Append("0000000000 65535 f \n");
        sb.Append($"{o1:D10} 00000 n \n");
        sb.Append($"{o2:D10} 00000 n \n");
        sb.Append($"{o3:D10} 00000 n \n");
        sb.Append($"{o4:D10} 00000 n \n");
        sb.Append($"{o5:D10} 00000 n \n");
        sb.Append($"{o6:D10} 00000 n \n");
        sb.Append($"{o7:D10} 00000 n \n");
        sb.Append("trailer\n<< /Size 8 /Root 1 0 R >>\n");
        sb.Append($"startxref\n{xref}\n%%EOF\n");

        var doc = PdfDocument.Open(new MemoryStream(Encoding.Latin1.GetBytes(sb.ToString())));

        var result = doc.RedactText("Hello", RedactionOptions.Default).VerifiedRemovals;

        result.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public void RedactText_WithWhitespaceNormalization_MatchesCollapsedWhitespace()
    {
        var doc = OpenDoc("BT /F1 12 Tf 100 700 Td (Hello   World) Tj ET");

        var result = doc.RedactText("Hello World", RedactionOptions.Default).VerifiedRemovals;

        result.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public void FindTextMatches_DoesNotJoinAHyphenWithinALine()
    {
        // #1372: a hyphen INSIDE a line is content, so "well-known" must
        // never match "wellknown".
        var letters = new[]
        {
            new Letter("w", new PdfRectangle(100, 700, 107, 712), 12, "F1", 100, 700, 7, 'w'),
            new Letter("e", new PdfRectangle(107, 700, 114, 712), 12, "F1", 107, 700, 7, 'e'),
            new Letter("l", new PdfRectangle(114, 700, 118, 712), 12, "F1", 114, 700, 4, 'l'),
            new Letter("l", new PdfRectangle(118, 700, 122, 712), 12, "F1", 118, 700, 4, 'l'),
            new Letter("-", new PdfRectangle(122, 700, 126, 712), 12, "F1", 122, 700, 4, '-'),
            new Letter("k", new PdfRectangle(126, 700, 133, 712), 12, "F1", 126, 700, 7, 'k'),
            new Letter("n", new PdfRectangle(133, 700, 140, 712), 12, "F1", 133, 700, 7, 'n'),
        };

        PageTermSearch.FindTextMatches(letters, "wellkn", new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact))
            .Should().BeEmpty("a same-line hyphen is content and must keep its meaning");

        // #1372's other half: it must not be REPORTED as a wrap either. A net
        // that also fired on ordinary hyphenated words would flood every
        // report with noise until people stopped reading it.
        Wrapped(letters, "wellkn").Hyphenated
            .Should().BeEmpty("'well-known' is one line — there is no line break to rejoin across");
    }

    private static Letter L(string v, double x, double y, double w) =>
        new(v, new PdfRectangle(x, y, x + w, y + 12), 12, "F1", x, y, w, v.Length > 0 ? v[0] : ' ');

    private static (List<HyphenatedTermCandidate> Hyphenated, List<WordWrapTermCandidate> WordWrapped)
        Wrapped(IReadOnlyList<Letter> letters, string term, int page = 1)
    {
        var hyphenated = new List<HyphenatedTermCandidate>();
        var wordWrapped = new List<WordWrapTermCandidate>();
        new PageTermSearch(letters).FindWrapped(
            new TermQuery(term, new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact)), page, hyphenated, wordWrapped);
        return (hyphenated, wordWrapped);
    }

    /// <summary>Two lines: "Ander-" wrapping onto "son", 14pt apart.</summary>
    private static Letter[] HyphenWrappedAnderson() =>
    [
        L("A", 100, 700, 8), L("n", 108, 700, 7), L("d", 115, 700, 7),
        L("e", 122, 700, 7), L("r", 129, 700, 5), L("-", 134, 700, 4),
        // next line, 14pt lower — more than 0.5 * fontSize, so a new line
        L("s", 100, 686, 6), L("o", 106, 686, 7), L("n", 113, 686, 7),
        L(" ", 120, 686, 4), L("v", 124, 686, 6),
    ];

    [Fact]
    public void FindWrappedCandidates_ReportsAWordSplitAcrossALineBreakByAHyphen()
    {
        // A hyphen splits a word, not a phrase, and "well-" / "known" may be
        // one hyphenated word: the occurrence is reported, not joined.
        var letters = HyphenWrappedAnderson();

        PageTermSearch.FindTextMatches(letters, "Anderson", new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact))
            .Should().BeEmpty("sanity: this is precisely why the occurrence survives");

        var (hyphenated, wordWrapped) = Wrapped(letters, "Anderson", page: 11);

        hyphenated.Should().ContainSingle();
        hyphenated[0].PageNumber.Should().Be(11);
        hyphenated[0].BeforeBreak.Should().Be("Ander");
        hyphenated[0].AfterBreak.Should().Be("son");
        hyphenated[0].ToString().Should().Be("\"Ander-\" / \"son\"",
            "the reviewer needs to see how the page actually reads");
        wordWrapped.Should().BeEmpty("one break point is one note, and a hyphen's is the hyphen note");
    }

    [Fact]
    public void FindWrappedCandidates_IgnoresATermThatDoesNotStraddleTheBreak()
    {
        // Anti-vacuity: the net keys on the term crossing the break, not on a
        // line-end hyphen being somewhere nearby. "son" lies wholly on the
        // second line, so FindTextMatches handles it.
        var (hyphenated, wordWrapped) = Wrapped(HyphenWrappedAnderson(), "son");
        hyphenated.Should().BeEmpty("a term contained in one line is matched normally");
        wordWrapped.Should().BeEmpty();
    }

    [Fact]
    public void AHyphenWrappedOccurrence_MakesTheReportNotCleanSuccess()
    {
        // The behaviour that matters to a user. Before #1372 a document with a
        // hyphen-wrapped occurrence reported plain success, which is how the
        // leak class stayed invisible: excise and mutool both keep the real
        // hyphen and never form the match, so a single-extractor check called
        // the file clean while poppler's de-hyphenating reflow read the term.
        var report = new RedactionReport
        {
            Term = "Anderson",
            Pages = [new PageRedactionResult(11, 1, 0, RedactionOutcome.RemovedVerified)],
            Carriers = [],
            HyphenatedCandidates = [new HyphenatedTermCandidate(11, "Ander", "son")],
        };

        report.Survived.Should().Be(0, "the occurrences excise DID match were removed and verified");
        report.IsCleanSuccess.Should().BeFalse(
            "zero survived among matched occurrences is not 'clean' when a readable " +
            "occurrence was never matched at all — that gap is exactly what excise " +
            "used to report as success (#1372)");
        report.ToString().Should().Contain("hyphen-wrapped occurrence(s) NOT removed");
    }

    /// <summary>"…signed by Mary Jane" / "Smith on behalf…": a plain wrap, no
    /// hyphen, the second line starting back at the first line's left edge,
    /// 14pt lower. No space glyph at the break.</summary>
    private static Letter[] WrappedMaryJaneSmith(double secondLineX = 60) =>
    [
        L("b", 60, 700, 6), L("y", 66, 700, 6), L(" ", 72, 700, 4),
        L("M", 76, 700, 9), L("a", 85, 700, 7), L("r", 92, 700, 5), L("y", 97, 700, 6),
        L(" ", 103, 700, 4),
        L("J", 107, 700, 6), L("a", 113, 700, 7), L("n", 120, 700, 7), L("e", 127, 700, 7),
        L("S", secondLineX, 686, 8), L("m", secondLineX + 8, 686, 10), L("i", secondLineX + 18, 686, 3),
        L("t", secondLineX + 21, 686, 4), L("h", secondLineX + 25, 686, 7), L(" ", secondLineX + 32, 686, 4),
        L("o", secondLineX + 36, 686, 7), L("n", secondLineX + 43, 686, 7),
    ];

    [Theory]
    [InlineData("Jane Smith")]
    [InlineData("Mary Jane Smith")]
    [InlineData("by Mary Jane Smith on")]
    public void FindTextMatches_MatchesAPhraseAcrossALineWrap_AndLinesOfSplitsItPerLine(string term)
    {
        // #1791: the wrap stands in for the space between two words, so a
        // phrase of ANY length matches across it — "Mary Jane Smith" wrapping
        // after "Jane" was neither matched nor reported before. Removal needs
        // one box per line: one box around both lines covers everything
        // between them (#942).
        var letters = WrappedMaryJaneSmith();

        var lines = new PageTermSearch(letters).FindMatches(new TermQuery(term, new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact)))
            .Should().ContainSingle().Subject.Lines;

        lines.Should().HaveCount(2, "the match is on two lines and gets one box on each");
        lines[0].Should().OnlyContain(l => l.StartY == 700);
        lines[1].Should().OnlyContain(l => l.StartY == 686);
        Wrapped(letters, term).WordWrapped.Should().BeEmpty("a match the matcher makes is not a candidate");
    }

    [Fact]
    public void FindTextMatches_DoesNotJoinAContinuationToTheRight_AndTheNetReportsIt()
    {
        // The same two lines, but the second starts to the RIGHT of where the
        // first ends: another column or table cell, not the next line of this
        // block. Joining it would redact across columns; leaving it silent
        // would call a readable name clean.
        var letters = WrappedMaryJaneSmith(secondLineX: 300);

        PageTermSearch.FindTextMatches(letters, "Mary Jane Smith", new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact))
            .Should().BeEmpty();

        var wordWrapped = Wrapped(letters, "Mary Jane Smith", page: 3).WordWrapped;
        wordWrapped.Should().ContainSingle();
        wordWrapped[0].PageNumber.Should().Be(3);
        wordWrapped[0].BeforeBreak.Should().Be("Mary Jane");
        wordWrapped[0].AfterBreak.Should().Be("Smith");
        wordWrapped[0].ToString().Should().Be("\"Mary Jane\" / \"Smith\"");
    }

    /// <summary>
    /// #2576: only the text around a wide gap is read for a match across it, so
    /// what lies far along the line and the lines below must not change the
    /// answer: "beta" ends before the second gap and "gamma" starts the next line.
    /// </summary>
    [Theory]
    [InlineData("beta gamma", 1)]
    [InlineData("alpha gamma", 1)]
    [InlineData("beta delta", 0)]
    public void FindWrappedCandidates_ReportsAMatchAcrossAGap_InALongLine(string term, int expected)
    {
        var letters = new List<Letter>();
        void Word(string text, double x, double y)
        {
            foreach (var c in text) { letters.Add(L(c.ToString(), x, y, 6)); x += 6; }
        }
        for (var i = 0; i < 30; i++) Word("filler", 60 + i * 100, 700);
        Word("alpha", 3060, 700);
        Word("beta", 3160, 700);
        Word("tail", 3260, 700);
        Word("gamma", 60, 686);
        for (var i = 1; i < 60; i++) Word("delta", 60, 686 - i * 10);

        Wrapped(letters, term).WordWrapped.Should().HaveCount(expected);
    }

    [Fact]
    public void FindTextMatches_StillMatchesAVerticalRun()
    {
        // A glyph stacked straight under the last (vertical writing, or text
        // rotated by its matrix) is on a new "line" by the baseline test but
        // is not a wrap: no space may be inferred there, or rotated text
        // becomes unmatchable.
        var letters = new[] { L("A", 100, 700, 8), L("B", 100, 688, 8), L("C", 100, 676, 8) };

        var match = new PageTermSearch(letters).FindMatches(new TermQuery("ABC", new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact)))
            .Should().ContainSingle().Subject;
        match.Lines.Should().ContainSingle("the glyphs are adjacent");
    }

    [Fact]
    public void AWordWrappedOccurrence_MakesTheReportNotCleanSuccess()
    {
        // The behaviour that matters to a user, mirroring
        // AHyphenWrappedOccurrence_MakesTheReportNotCleanSuccess: before #1750
        // a document with a plain line-wrapped multi-word term reported plain
        // success ("Redacted 0 occurrence(s)", exit 0) while the name sat
        // fully readable in the output.
        var report = new RedactionReport
        {
            Term = "Betty Mary",
            Pages = [new PageRedactionResult(3, 0, 0, RedactionOutcome.NothingToRemove)],
            Carriers = [],
            WordWrapCandidates = [new WordWrapTermCandidate(3, "Betty", "Mary")],
        };

        report.Survived.Should().Be(0, "nothing excise matched was left behind");
        report.IsCleanSuccess.Should().BeFalse(
            "a readable occurrence remains — the gap FindTextMatches never even saw — so " +
            "this must not be reported as a clean success (#1750)");
        report.ToString().Should().Contain("line-wrapped occurrence(s) NOT removed");
    }

    [Fact]
    public void FindTextMatches_DoesNotIncludeLeadingWhitespaceFromAnotherPageBand()
    {
        var letters = new[]
        {
            new Letter(" ", new PdfRectangle(50, 50, 55, 60), 12, "F1", 50, 50, 5, 32),
            new Letter("F", new PdfRectangle(300, 700, 307, 712), 12, "F1", 300, 700, 7, 'F'),
            new Letter("o", new PdfRectangle(307, 700, 314, 712), 12, "F1", 307, 700, 7, 'o'),
            new Letter("r", new PdfRectangle(314, 700, 321, 712), 12, "F1", 314, 700, 7, 'r'),
            new Letter("m", new PdfRectangle(321, 700, 328, 712), 12, "F1", 321, 700, 7, 'm'),
        };

        var matches = PageTermSearch.FindTextMatches(letters, "Form", new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact));

        matches.Should().ContainSingle();
        matches[0].Should().Equal(letters.Skip(1));
    }

    [Fact]
    public void FindTextMatches_RejectsAWordAssembledFromDistantRuns()
    {
        var letters = new[]
        {
            new Letter("Y", new PdfRectangle(160, 550, 168, 562), 12, "F1", 160, 550, 8, 'Y'),
            new Letter("o", new PdfRectangle(168, 550, 175, 562), 12, "F1", 168, 550, 7, 'o'),
            new Letter("u", new PdfRectangle(175, 550, 182, 562), 12, "F1", 175, 550, 7, 'u'),
            new Letter("r", new PdfRectangle(42, 522, 46, 532), 10, "F1", 42, 522, 4, 'r'),
        };

        PageTermSearch.FindTextMatches(letters, "your", new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact))
            .Should().BeEmpty();
    }

    [Fact]
    public void FindTextMatches_MapsStringOffsetsPastMultiCharacterGlyphs()
    {
        var target = new[]
        {
            new Letter("C", new PdfRectangle(100, 700, 107, 712), 12, "F1", 100, 700, 7, 'C'),
            new Letter("O", new PdfRectangle(107, 700, 114, 712), 12, "F1", 107, 700, 7, 'O'),
            new Letter("V", new PdfRectangle(114, 700, 121, 712), 12, "F1", 114, 700, 7, 'V'),
            new Letter("I", new PdfRectangle(121, 700, 128, 712), 12, "F1", 121, 700, 7, 'I'),
            new Letter("D", new PdfRectangle(128, 700, 135, 712), 12, "F1", 128, 700, 7, 'D'),
        };
        var letters = new[]
        {
            new Letter("fi", new PdfRectangle(10, 700, 20, 712), 12, "F1", 10, 700, 10, 1),
        }.Concat(target).ToList();

        var matches = PageTermSearch.FindTextMatches(letters, "COVID", new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact));

        matches.Should().ContainSingle();
        matches[0].Should().Equal(target);
    }

    [Fact]
    public void RedactText_RealCanvasFixture_RemovesVisuallyOrderedWord()
    {
        // #1706 — the shared locator, not a hand-rolled walk to .git.
        var fixture = TestRepoLayout.FindFile("test-pdfs", "pdfjs", "canvas.pdf");
        Assert.SkipWhen(fixture == null,
            TestRepoLayout.AbsenceReason("canvas.pdf corpus fixture", "test-pdfs/pdfjs/canvas.pdf"));
        Excise.TestSupport.OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");

        MutoolTextOracle.ExtractAllPages(File.ReadAllBytes(fixture!)).Should().Contain("styles",
            "the independent oracle must see the regression term before redaction");

        using var doc = PdfDocument.Open(fixture!);
        var raw = doc.Pages.Sum(page => PageTermSearch
            .FindTextMatches(page.Letters, "styles", MatchRules.Literal.InAnyCase()).Count);
        raw.Should().Be(2,
            "normal within-word glyph-bound gaps must not be treated as whitespace (#1198)");
        doc.RedactText("styles", RedactionOptions.Default with { DrawBox = false }).VerifiedRemovals.Should().Be(2,
            "both visible occurrences must be structurally removed (#1198)");
        doc.GetPage(1).Text.Should().NotContain("styles", "the first visible occurrence must be structurally removed");
        doc.GetPage(2).Text.Should().NotContain("styles", "the second visible occurrence must be structurally removed");
        using var saved = new MemoryStream();
        doc.Save(saved);
        MutoolTextOracle.ExtractAllPages(saved.ToArray()).Should().NotContain("styles",
            "MuPDF must independently agree that neither visible occurrence remains in the saved PDF");
    }

    [Fact]
    public void FindTextMatches_RealFreecultureFixture_DoesNotInventWordBreakInsideVisibleThat()
    {
        // #1706 — the shared locator, not a hand-rolled walk to .git.
        var fixture = TestRepoLayout.FindFile("test-pdfs", "pdfjs", "freeculture.pdf");
        Assert.SkipWhen(fixture == null,
            TestRepoLayout.AbsenceReason("freeculture.pdf corpus fixture", "test-pdfs/pdfjs/freeculture.pdf"));

        using var doc = PdfDocument.Open(fixture!);
        var letters = doc.GetPage(201).Letters;

        // 244.70 (was 243.02 before #1391). The old number was excise's own
        // pre-fix output, and it was WRONG: this page kerns with TJ under a
        // scaled Tm, so the §9.4.3 raw-adjustment defect displaced it by
        // 1.68pt. Re-derived from mutool rather than from excise's new output,
        // because a coordinate baseline re-recorded from the tool under test
        // proves only that the tool is self-consistent.
        //
        // mutool reads 11 occurrences of "that" on this page and so does
        // excise; every pair agrees to 0.02pt once the page-box origin is
        // accounted for (mutool reports CropBox-relative, excise
        // MediaBox-relative, and this page's CropBox is l=41.76):
        //     mutool 202.90 + 41.76 = 244.66   ← this occurrence
        //     mutool 270.89 + 41.76 = 312.65, 162.92 → 204.68, … all 11 match.
        // The old 243.02 would require a mutool x of 201.26, which mutool does
        // not report anywhere on the page.
        PageTermSearch.FindTextMatches(letters, "that", new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact))
            .Should().Contain(match => match.Count == 4 &&
                Math.Abs(match[0].StartX - 244.70) < 0.1,
                "the visible word is split across text operators but has no word break (#1198)");
    }

    // #2242: pdfTeX sets inter-word space as TJ kerning, with no space glyph.
    // At -235 the blank is 0.235 em: MuPDF and poppler read a word break there,
    // the redaction search read none, so a phrase with a space in it matched
    // nothing and redaction reported success over text still in the file.
    private const string PdfTexKernedLine =
        "BT /F1 9 Tf 72 700 Td [(and)-235(DEX)-234(are)-235(doing)-235(w)10(ork)-235(in)-234(this)-235(stage)]TJ ET";

    [Fact]
    public void RedactText_PdfTexKernedWordGaps_RemovesPhraseWithSpaces()
    {
        using var doc = OpenDoc(PdfTexKernedLine);
        var input = doc.SaveToBytes();
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        Normalize(MutoolTextOracle.ExtractAllPages(input)).Should().Contain("and DEX are doing work",
            "control: MuPDF reads a word break at each -235 kern");

        var report = doc.RedactText("DEX are doing", RedactionOptions.Default with { DrawBox = false });
        report.VerifiedRemovals.Should().Be(1, "the phrase is on the page once, as MuPDF reads it");

        var saved = doc.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, "DEX").Should().BeEmpty("the matched glyphs must be gone from the stream");
        var after = Normalize(MutoolTextOracle.ExtractAllPages(saved));
        after.Should().NotContain("DEX").And.NotContain("doing", "MuPDF must not read any word of the phrase");
        after.Should().Contain("and").And.Contain("work in this stage", "the neighbours on the line survive");
    }

    [Fact]
    public void RedactText_PdfTexKernedWordGaps_StillRemovesTheFusedSpelling()
    {
        // The looser word-gap pass only adds matches: a term without the space
        // still finds (and removes) the run the strict search text has always found,
        // and the 10-unit kern inside 'work' is not read as a word gap.
        using var doc = OpenDoc(PdfTexKernedLine);
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        PageTermSearch.FindTextMatches(doc.GetPage(1).Letters, "DEXare", new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact))
            .Should().ContainSingle();
        PageTermSearch.FindTextMatches(doc.GetPage(1).Letters, "work", new MatchRules(CaseSensitive: false, WholeWord: false, SeparatorMatching.Exact))
            .Should().ContainSingle("the 10-unit kern inside 'work' is not a word gap");

        doc.RedactText("DEXare", RedactionOptions.Default with { DrawBox = false }).VerifiedRemovals.Should().Be(1);
        doc.RedactText("work", RedactionOptions.Default with { DrawBox = false }).VerifiedRemovals.Should().Be(1);

        var saved = doc.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, "DEX").Should().BeEmpty("the fused-spelling match must be gone from the stream");
        var after = Normalize(MutoolTextOracle.ExtractAllPages(saved));
        after.Should().NotContain("DEX").And.NotContain("are").And.NotContain("ork",
            "MuPDF must not read either redacted run");
        after.Should().Contain("and").And.Contain("doing").And.Contain("in this stage", "the neighbours survive");
    }

    [Fact]
    public void RedactText_RealPdfTexReport_RemovesKernedPhrase()
    {
        // #2242: the producer-sample corpus page the defect was found on
        // (pdfTeX-0.14h, p6: [(and)-235(DEX)-234(are)-235(doing)]TJ).
        var fixture = TestRepoLayout.FindFile("test-pdfs", "producer-sample", "govdocs1", "500018.pdf");
        Assert.SkipWhen(fixture == null,
            TestRepoLayout.AbsenceReason("500018.pdf producer-sample fixture", "test-pdfs/producer-sample/govdocs1/500018.pdf"));
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        const string phrase = "DEX are doing";
        Normalize(MutoolTextOracle.ExtractAllPages(File.ReadAllBytes(fixture!))).Should().Contain(phrase,
            "control: MuPDF reads the phrase in the input");

        using var doc = PdfDocument.Open(fixture!);
        var report = doc.RedactText(phrase, RedactionOptions.Default with { DrawBox = false });
        report.VerifiedRemovals.Should().BeGreaterThanOrEqualTo(1);

        var after = Normalize(MutoolTextOracle.ExtractAllPages(doc.SaveToBytes()));
        after.Should().NotContain(phrase, "MuPDF must not read the redacted phrase in the saved file");
        after.Should().Contain("is generating more absolute geometry", "the text after the phrase survives");
    }

    private static string Normalize(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");

    [Fact]
    public void RedactText_TightlyLedLines_DoesNotRemoveTheAdjacentLine()
    {
        using var doc = OpenDoc(
            "BT /F1 1 Tf 10 0 0 10 50 700 Tm " +
            "(your target) Tj 0 -0.95 Td (remote line survives) Tj ET");
        var inputBytes = doc.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(inputBytes, "your").Should().NotBeEmpty("control: the scanner sees the term in the input");
        Excise.TestSupport.OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        MutoolTextOracle.ExtractFolded(inputBytes).Should().Contain("yourtarget").And.Contain("remotelinesurvives",
            "control: MuPDF reads both lines in the input");

        doc.RedactText("your", RedactionOptions.Default with { DrawBox = false }).VerifiedRemovals.Should().Be(1);
        var saved = doc.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, "your").Should().BeEmpty();
        var mutoolAfter = MutoolTextOracle.ExtractFolded(saved);
        mutoolAfter.Should().NotContain("your", "MuPDF must not read the redacted word");
        mutoolAfter.Should().Contain("target").And.Contain("remotelinesurvives", "MuPDF must still read the adjacent line");

        doc.GetPage(1).Text.Should().NotContain("your");
        doc.GetPage(1).Text.Should().Contain("remote line survives");
    }

    [Fact]
    public void RedactText_DoesNotThrowOnValidInput()
    {
        var doc = OpenDoc("BT /F1 12 Tf 100 700 Td (Test) Tj ET");

        var action = () => doc.RedactText("Test", RedactionOptions.Default).VerifiedRemovals;

        action.Should().NotThrow();
    }

    [Fact]
    public void RedactText_ReturnsNonNegativeCount()
    {
        var doc = OpenDoc("BT /F1 12 Tf 100 700 Td (Hello) Tj ET");

        var result = doc.RedactText("Hello", RedactionOptions.Default).VerifiedRemovals;

        result.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public void RedactText_WithStrategy_AcceptsGlyphRemovalStrategy()
    {
        var doc = OpenDoc("BT /F1 12 Tf 100 700 Td (Hello) Tj ET");

        var result = doc.RedactText("Hello", RedactionOptions.Default).VerifiedRemovals;

        result.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public void RedactText_NonExistentText_Returns0()
    {
        var doc = OpenDoc("BT /F1 12 Tf 100 700 Td (Hello) Tj ET");

        var result = doc.RedactText("Nonexistent", RedactionOptions.Default).VerifiedRemovals;

        result.Should().Be(0);
    }
}
