using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Text;

namespace Excise.RenderTools.CopyBench;

/// <summary>
/// What Copy in the app puts on the clipboard for a drag over a document (#2767), without a window.
/// The steps are those of <c>ContinuousPageView.Selection</c> in Excise.Avalonia with the default
/// preferences: the same reading order, the same range between the two ends, the same formats.
/// </summary>
internal sealed class ExciseCopy
{
    private sealed record PageLetters(PdfPage Page, IReadOnlyList<Letter> Raw, List<Letter> Reading);

    private readonly List<PageLetters> _pages;

    public ExciseCopy(PdfDocument document)
    {
        _pages = Enumerable.Range(1, document.PageCount).Select(document.GetPage)
            .Select(page => new PageLetters(page, page.Letters, TextSelectionEngine.SortReadingOrder(page.Letters, ReadingOrderStrategy.ColumnAware)))
            .Where(page => page.Reading.Count > 0)
            .ToList();
    }

    /// <summary>A drag from the first letter of the document to the last.</summary>
    public (string Html, string Rtf, string Text) All() =>
        _pages.Count == 0
            ? throw new InvalidDataException("The document has no text.")
            : Copy(0, _pages[0].Reading[0], _pages.Count - 1, _pages[^1].Reading[^1]);

    /// <summary>
    /// A drag over a partial selection. Where the reading order has mixed up the words of its ends, the letters are
    /// looked up in the order of the page's content instead: the drag is the same, and the copy shows what went wrong.
    /// </summary>
    public (string Html, string Rtf, string Text) Part(CopySelection part)
    {
        try
        {
            return Part(part, page => page.Reading);
        }
        catch (InvalidDataException)
        {
            return Part(part, page => page.Raw);
        }
    }

    private (string Html, string Rtf, string Text) Part(CopySelection part, Func<PageLetters, IReadOnlyList<Letter>> order)
    {
        var letters = new List<(char Character, int Page, Letter Letter)>();
        for (var page = 0; page < _pages.Count; page++)
            foreach (var letter in order(_pages[page]))
                foreach (var c in LatinLigatures.Fold(letter.Value))
                    if (!char.IsWhiteSpace(c)) letters.Add((c, page, letter));
        var (first, last) = part.Find(string.Concat(letters.Select(l => l.Character)));
        return Copy(letters[first].Page, letters[first].Letter, letters[last].Page, letters[last].Letter);
    }

    private (string Html, string Rtf, string Text) Copy(int firstPage, Letter first, int lastPage, Letter last)
    {
        var parts = new List<CopiedPart>();
        for (var i = firstPage; i <= lastPage; i++)
        {
            var (page, raw, reading) = _pages[i];
            var selection = TextSelectionEngine.BuildSelection(
                reading, raw,
                i == firstPage ? first : reading[0],
                i == lastPage ? last : reading[^1],
                TextSelectionEngine.EstimateColumnGap(reading));
            if (selection.Text.Length > 0) parts.Add(new CopiedPart(page, selection.Text, selection.TextLetters));
        }
        return CopiedFormatting.Build(parts, readLayout: true);
    }
}
