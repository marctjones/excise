using AwesomeAssertions;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Excise.App.Tests.Unit;

public sealed class DocumentSearchSessionTests
{
    private static readonly DocumentSearchQuery Query = new(
        "needle",
        CaseSensitive: false,
        WholeWords: false,
        UseRegex: false);

    [Fact(Timeout = 30000)]
    public async Task APatternThatRunsTooLong_StopsAndSaysSo_NotNoMatches()
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-regex-{Guid.NewGuid():N}.pdf");
        Excise.App.Tests.Utilities.TestPdfGenerator.CreateTextOnlyPdf(path, [new string('a', 40) + "!"]);
        try
        {
            var service = new PdfSearchService(NullLogger<PdfSearchService>.Instance)
            {
                RegexTimeout = TimeSpan.FromMilliseconds(100),
            };
            using var session = new DocumentSearchSession(service);
            using var document = PdfDocument.Open(path);
            var request = session.Begin(Query with { Text = "(a+)+$", UseRegex = true });

            var result = await Task.Run(() => session.Execute(request, null, document, null));

            result.PatternTimedOut.Should().BeTrue();
            result.Matches.Should().BeEmpty();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Begin_ReplacesAndCancelsPreviousRequest()
    {
        using var session = CreateSession();

        var first = session.Begin(Query);
        var second = session.Begin(Query with { Text = "replacement" });

        first.CancellationToken.IsCancellationRequested.Should().BeTrue();
        session.IsCurrent(first).Should().BeFalse();
        second.CancellationToken.IsCancellationRequested.Should().BeFalse();
        session.IsCurrent(second).Should().BeTrue();
    }

    [Fact]
    public void Cancel_InvalidatesCurrentRequest()
    {
        using var session = CreateSession();
        var request = session.Begin(Query);

        session.Cancel();

        request.CancellationToken.IsCancellationRequested.Should().BeTrue();
        session.IsCurrent(request).Should().BeFalse();
    }

    [Fact]
    public void Execute_StaleRequestThrowsBeforeSearching()
    {
        using var session = CreateSession();
        var stale = session.Begin(Query);
        session.Begin(Query with { Text = "replacement" });

        var act = () => session.Execute(stale, null, null, null);

        act.Should().Throw<OperationCanceledException>();
    }

    [Fact]
    public void Execute_WithoutAnySourceReturnsNoSource()
    {
        using var session = CreateSession();
        var request = session.Begin(Query);

        var result = session.Execute(request, null, null, null);

        result.HasSource.Should().BeFalse();
        result.Matches.Should().BeEmpty();
    }

    [Fact]
    public async Task Execute_PrefersReadyIndexOverDifferentOpenDocument()
    {
        using var indexedDocument = CreateTextDocument("needle only in the index");
        using var openDocument = CreateTextDocument("different live document");
        var index = new DocumentTextIndex(
            indexedDocument,
            NullLogger<DocumentTextIndex>.Instance);
        await index.BuildAsync();
        using var session = CreateSession();
        var request = session.Begin(Query);

        var result = session.Execute(request, index, openDocument, null);

        result.HasSource.Should().BeTrue();
        result.Matches.Should().NotBeEmpty(
            "a ready index must take precedence over the live-document fallback");
    }

    [Fact]
    public void Execute_OnAnUnbuiltIndex_SearchesEveryPage_AndKeepsWhatItRead()
    {
        // #2311: nothing is indexed at open, so the first search must read
        // the pages itself rather than skip them, and leave them indexed.
        using var document = CreateTextDocument("needle in an unbuilt index");
        var index = new DocumentTextIndex(document, NullLogger<DocumentTextIndex>.Instance);
        index.PagesIndexed.Should().Be(0, "fixture: nothing is indexed before a search");
        using var session = CreateSession();

        var result = session.Execute(session.Begin(Query), index, document, null);

        result.Matches.Should().ContainSingle();
        index.IsReady.Should().BeTrue("the search indexed the page it read");
    }

    [Fact]
    public async Task Execute_OnTheIndex_FindsCommentText_AsLiveSearchDoes()
    {
        // Comment and form-value text is not page text; the indexed path used
        // to miss it while the live path found it (#2311).
        using var document = CreateTextDocument("page text");
        document.AddTextAnnotation(1, new Excise.Core.Primitives.PdfRectangle(72, 500, 92, 520), "a needle in a comment");
        var index = new DocumentTextIndex(document, NullLogger<DocumentTextIndex>.Instance);
        await index.BuildAsync();
        using var session = CreateSession();

        var indexed = session.Execute(session.Begin(Query), index, document, null);
        var live = session.Execute(session.Begin(Query), null, document, null);

        live.Matches.Should().ContainSingle("fixture: live search reads comments");
        indexed.Matches.Should().ContainSingle();
    }

    [Fact]
    public void Execute_NamesThePagesItCouldNotRead_OnBothPaths()
    {
        // #2385: a page whose text cannot be extracted used to come back as "no matches",
        // which reads as "the term is not there". Page 2's content stream is corrupt Flate.
        using var document = PdfDocument.Open(TwoPagesSecondUnreadable());
        var index = new DocumentTextIndex(document, NullLogger<DocumentTextIndex>.Instance);
        using var session = CreateSession();

        var live = session.Execute(session.Begin(Query), null, document, null);
        var indexed = session.Execute(session.Begin(Query), index, document, null);

        live.Matches.Should().ContainSingle("fixture: page 1 is readable and holds the term");
        live.Coverage.UnsearchedPages.Should().Equal(1);
        indexed.Matches.Should().ContainSingle();
        indexed.Coverage.UnsearchedPages.Should().Equal(1);
    }

    [Fact]
    public void Execute_ReportsNoUnsearchedPages_WhenEveryPageIsRead()
    {
        using var document = CreateTextDocument("needle");
        using var session = CreateSession();

        var result = session.Execute(session.Begin(Query), null, document, null);

        result.Coverage.UnsearchedPages.Should().BeEmpty();
    }

    [Theory]
    // s = scan, t = page of text, b = blank page, c = scan with a comment
    [InlineData("s", "This document has no text to search")]
    [InlineData("sbs", "This document has no text to search")]
    [InlineData("tst", "No matches (1 page has no text to search)")]
    [InlineData("tss", "No matches (2 pages have no text to search)")]
    [InlineData("c", "No matches (1 page has no text to search)")]
    [InlineData("tb", "No matches")]
    [InlineData("b", "No matches")]
    public void Execute_SaysWhichPagesHaveNoText_OnBothPaths(string pages, string expected)
    {
        // #2376: "No matches" on a scan read as "the word is not there".
        using var document = CreateDocument(pages);
        var index = new DocumentTextIndex(document, NullLogger<DocumentTextIndex>.Instance);
        using var session = CreateSession();

        var live = session.Execute(session.Begin(Query), null, document, null);
        var indexed = session.Execute(session.Begin(Query), index, document, null);

        live.Coverage.AddTo("No matches").Should().Be(expected);
        indexed.Coverage.AddTo("No matches").Should().Be(expected);
    }

    [Fact]
    public void Coverage_CountsUnreadableAndTextlessPagesApart()
    {
        var coverage = new SearchCoverage();
        coverage.UnsearchedPages.Add(0);
        coverage.PagesWithoutText.Add(1);
        coverage.PagesWithoutText.Add(2);

        coverage.AddTo("1 of 3").Should()
            .Be("1 of 3 (1 page could not be searched, 2 pages have no text to search)");
    }

    [Fact]
    public void Dispose_CancelsCurrentAndRejectsNewRequests()
    {
        var session = CreateSession();
        var request = session.Begin(Query);

        session.Dispose();

        request.CancellationToken.IsCancellationRequested.Should().BeTrue();
        session.IsCurrent(request).Should().BeFalse();
        var act = () => session.Begin(Query);
        act.Should().Throw<ObjectDisposedException>();
    }

    private static DocumentSearchSession CreateSession() =>
        new(new PdfSearchService(NullLogger<PdfSearchService>.Instance));

    private static PdfDocument CreateTextDocument(string text)
    {
        var document = PdfDocument.CreateNew();
        var page = document.Pages.AddBlank();
        using var graphics = page.GetGraphics();
        graphics.DrawString(text, PdfFont.Helvetica(18), PdfBrush.Black, 72, 600);
        graphics.Flush();
        return document;
    }

    /// <summary>One page for each letter: s a scan, t text, b blank, c a scan with a comment.</summary>
    private static PdfDocument CreateDocument(string pages)
    {
        var document = PdfDocument.CreateNew();
        for (var i = 0; i < pages.Length; i++)
        {
            var page = document.Pages.AddBlank();
            if (pages[i] == 'b') continue;
            using (var graphics = page.GetGraphics())
            {
                if (pages[i] == 't')
                    graphics.DrawString("other words", PdfFont.Helvetica(18), PdfBrush.Black, 72, 600);
                else
                    graphics.DrawImage(PdfImage.FromRgb(2, 2, new byte[2 * 2 * 3]), 0, 0, 612, 792);
                graphics.Flush();
            }
            if (pages[i] == 'c')
                document.AddTextAnnotation(i + 1, new Excise.Core.Primitives.PdfRectangle(72, 500, 92, 520), "a comment");
        }
        return document;
    }

    /// <summary>Two pages; page 1 says "needle", page 2's /Contents is corrupt FlateDecode data.</summary>
    private static byte[] TwoPagesSecondUnreadable()
    {
        var pdf = new System.Text.StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        void Obj(string body)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{offsets.Count} 0 obj{body}endobj\n");
        }
        const string text = "BT /F1 12 Tf 10 100 Td (needle) Tj ET";
        const string resources = "/Resources<</Font<</F1 6 0 R>>>>";
        Obj("<</Type/Catalog/Pages 2 0 R>>");
        Obj("<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2>>");
        Obj($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]{resources}/Contents 5 0 R>>");
        Obj($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]{resources}/Contents 7 0 R>>");
        Obj($"<</Length {text.Length}>>stream\n{text}\nendstream ");
        Obj("<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>");
        Obj("<</Length 10/Filter/FlateDecode>>stream\n0123456789\nendstream ");
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer<</Size {offsets.Count + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF\n");
        return System.Text.Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
