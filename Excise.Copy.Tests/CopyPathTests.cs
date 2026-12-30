using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Core.Document;

namespace Excise.Copy.Tests;

/// <summary>
/// Drive the same copy code the app uses, on constructed PDFs. Constructed
/// cases of #2773–#2777 live in <c>CopiedFormattingTests</c>. The original
/// <c>agreement.fodt</c> fixture is recorded in <see cref="KnownCopyFaults"/>.
/// </summary>
[Trait("Kind", "Unit")]
public class CopyPathTests
{
    [Fact]
    public void WholePageCopy_OfAShortDocument_KeepsTheWordsInHtmlRtfAndPlain()
    {
        var pdf = CopyDriver.Pdf(CopyDriver.Lines(
            (72, 700, "The tenant signs the lease."),
            (72, 680, "The landlord signs it too.")));
        var (html, rtf, text, selected) = CopyDriver.CopyPage(pdf);

        selected.Should().Contain("tenant").And.Contain("landlord");
        var source = SourceFromSelection(selected);
        AssertWords(CopyFormat.Html, html, source);
        AssertWords(CopyFormat.Rtf, rtf, source);
        AssertWords(CopyFormat.Plain, text, source);
        html.Should().Contain("tenant");
        rtf.Should().Contain("tenant");
        text.Should().Contain("tenant");
    }

    [Fact]
    public void APartialSelection_ThatStartsAndEndsMidLine_CopiesOnlyThatSpan()
    {
        var pdf = CopyDriver.Pdf(CopyDriver.Lines(
            (72, 700, "Alpha bravo charlie delta echo."),
            (72, 680, "Foxtrot golf hotel india juliet.")));
        using var document = PdfDocument.Open(pdf);
        var page = document.GetPage(1);
        var reading = TextSelectionEngine.SortReadingOrder(page.Letters);
        var start = LetterAt(reading, "bravo", last: false);
        var end = LetterAt(reading, "hotel", last: true);
        var (html, rtf, text, selected) = CopyDriver.CopyRange(page, start, end);

        selected.Should().Contain("bravo").And.Contain("hotel");
        selected.Should().NotContain("Alpha");
        selected.Should().NotContain("juliet");
        html.Should().Contain("bravo").And.Contain("hotel");
        rtf.Should().Contain("bravo");
        text.Should().Contain("bravo").And.NotContain("Alpha");
    }

    [Fact]
    public void ATwoColumnPage_CopiesTheLeftColumnThenTheRight()
    {
        // Eight lines is the structured-page floor TextSelectionEngine uses for column order.
        var lines = new List<(int X, int Y, string Text)>();
        for (var i = 0; i < 8; i++)
        {
            lines.Add((72, 700 - i * 16, $"Left line {i + 1} of the first column."));
            lines.Add((330, 700 - i * 16, $"Right line {i + 1} of the second column."));
        }
        var pdf = CopyDriver.Pdf(CopyDriver.Lines([.. lines]));
        var (_, _, text, selected) = CopyDriver.CopyPage(pdf);
        var left = selected.IndexOf("Left line 1", StringComparison.Ordinal);
        var right = selected.IndexOf("Right line 1", StringComparison.Ordinal);
        left.Should().BeGreaterThanOrEqualTo(0);
        right.Should().BeGreaterThan(left, "column-aware reading order takes the left column first");
        text.Should().Contain("Left line 1").And.Contain("Right line 8");
    }

    private static Excise.Content.Text.Letter LetterAt(
        IReadOnlyList<Excise.Content.Text.Letter> reading, string word, bool last)
    {
        var joined = string.Concat(reading.Select(l => l.Value));
        var at = joined.IndexOf(word, StringComparison.Ordinal);
        at.Should().BeGreaterThanOrEqualTo(0);
        var target = last ? at + word.Length - 1 : at;
        var seen = 0;
        foreach (var letter in reading)
        {
            var next = seen + letter.Value.Length;
            if (target >= seen && target < next) return letter;
            seen = next;
        }
        throw new InvalidOperationException(word);
    }

    private static CopiedDocument SourceFromSelection(string selected)
    {
        var doc = CopyReaders.ReadPlain(selected.Replace('\n', ' '));
        if (doc.Paragraphs.Count == 0)
        {
            foreach (var word in CopyReaders.Tokenize(selected))
                doc.Words.Add(new CopiedWord(word, false, false));
        }
        return doc;
    }

    private static void AssertWords(CopyFormat format, string payload, CopiedDocument source)
    {
        var score = CopyScorer.Score(format, payload, source);
        score.WordsMissing.Should().Be(0, score.ToString());
        score.Words.Should().BeGreaterThan(0.8, score.ToString());
    }
}
