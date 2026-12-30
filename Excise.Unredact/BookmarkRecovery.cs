using Excise.Content.Text;
using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Unredact;

/// <summary>
/// Bookmarks that repeat words which are blacked out on the page they lead to (#3009), and a document title that
/// repeats blacked-out words. Both are visible, so most of them say nothing: only one that has other words where the page has a box is reported. What counts is the text
/// beside the box: the bookmark has to go on from it, and to return to it where it goes that far.
/// </summary>
internal static class BookmarkRecovery
{
    /// <param name="Carrier">What still has the words: a bookmark or the document's title.</param>
    /// <param name="Words">The words that the page has boxes for.</param>
    /// <param name="Parts">
    /// The words by box. Which words are read is certain. Where a line of boxes breaks them is worked out from the
    /// widths, so it can be a word off.
    /// </param>
    internal sealed record Hit(string Carrier, string Words, int PageNumber, IReadOnlyList<RecoveredPart> Parts);

    /// <summary>What <see cref="Hit.Carrier"/> says for the title of the document.</summary>
    internal const string DocumentTitle = "document title";

    private static string BookmarkCarrier(int pageNumber) => $"bookmark to page {pageNumber}";

    /// <summary>How many words beside a box are compared at most.</summary>
    private const int MostBeside = 6;

    /// <summary>A letter is about half as wide as its line is high.</summary>
    private const double LetterWidth = 0.5;

    /// <summary>How far above the box a bookmark to a heading that is blacked out whole may lead, in line heights.</summary>
    private const double AboveHeading = 3;

    private sealed record Token(string Text, string Key);

    /// <summary>A word on the page, or a box.</summary>
    private sealed record Item(string Key, PdfRectangle Rect, RedactionMark? Mark);

    private sealed record Run(List<RedactionMark> Marks, List<string> Before, List<string> After, double LineHeight)
    {
        public double Width => Marks.Sum(mark => mark.Rect.Width);
    }

    private sealed record Page(List<Run> Runs, string Shown);

    internal static IReadOnlyCollection<Hit> Scan(
        PdfDocument document, IReadOnlyList<RedactionMark> marks, Action<string> incomplete, CancellationToken cancellationToken)
    {
        var byPage = marks.ToLookup(mark => mark.PageNumber);
        var pages = new Dictionary<int, Page?>();
        var hits = new Dictionary<string, (Hit Hit, double Distance)>();
        foreach (var bookmark in Bookmarks(document))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (bookmark.PageNumber is not { } first) continue;
            // Some programs make a bookmark of a whole paragraph, which can go on to the next page.
            Look(bookmark.Title, BookmarkCarrier(first), Enumerable.Range(first, 2), first, bookmark.DestinationTop);
        }
        // The document's title leads nowhere, so any page with a box can repeat it. A bookmark's place counts for more.
        foreach (var title in CarrierTextRecovery.TitlesOf(document))
            Look(title, DocumentTitle, byPage.Select(marksOnPage => marksOnPage.Key).Order(), leadsTo: null, top: null);
        return [.. hits.Values.Select(found => found.Hit)];

        void Look(string text, string carrier, IEnumerable<int> numbers, int? leadsTo, double? top)
        {
            var title = Tokens(text);
            if (title.Count == 0) return;
            foreach (var number in numbers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!byPage[number].Any()) continue;
                if (!pages.TryGetValue(number, out var page))
                    pages[number] = page = Read(document, number, byPage[number], incomplete);
                if (page == null) continue;

                foreach (var run in page.Runs)
                {
                    var found = Between(title, run, page.Shown)
                        ?? (number == leadsTo && IsWholeHeading(title, run, page.Shown, top) ? (0, title.Count) : null);
                    if (found is not { } at) continue;
                    // Paragraphs can begin alike. Each bookmark leads to its own, so the nearest one above the box counts.
                    var distance = leadsTo == null ? double.MaxValue : Distance(top, run, number == leadsTo);
                    var id = run.Marks[0].Id;
                    if (distance < 0 || (hits.TryGetValue(id, out var nearer) && nearer.Distance <= distance)) continue;
                    var words = title.GetRange(at.From, at.To - at.From);
                    hits[id] = (new Hit(carrier, string.Join(' ', words.Select(word => word.Text)), number,
                        Share(words, run, endsInside: at.To == title.Count)), distance);
                }
            }
        }
    }

    /// <summary>How far the box is below the place the bookmark leads to. Negative when it is above it.</summary>
    private static double Distance(double? top, Run run, bool onItsPage)
    {
        var box = run.Marks[0].Rect.Normalize();
        if (!onItsPage) return double.MaxValue / 2;
        if (top is not { } leadsTo) return double.MaxValue;
        return leadsTo < box.Bottom ? -1 : Math.Max(0, leadsTo - box.Top);
    }

    private static IEnumerable<PdfOutlineItem> Bookmarks(PdfDocument document)
    {
        var waiting = new Stack<PdfOutlineItem>(PdfOutlineParser.Parse(document).Reverse());
        while (waiting.TryPop(out var item))
        {
            yield return item;
            foreach (var child in item.Children.Reverse()) waiting.Push(child);
        }
    }

    // ── The words of the bookmark ─────────────────────────────────────

    /// <summary>
    /// Where the bookmark has words between those beside the boxes. Null when it doesn't go through this place, when it
    /// has nothing there, or when the words don't fill the boxes.
    /// </summary>
    private static (int From, int To)? Between(List<Token> title, Run run, string shown)
    {
        for (var from = 0; from < title.Count; from++)
        {
            // Everything beside the box has to agree, as far as the bookmark goes.
            var before = Math.Min(from, run.Before.Count);
            if (!Agree(title, from - before, run.Before, run.Before.Count - before, before)) continue;
            // One word, such as the number of a heading, is enough only when the bookmark begins with it.
            if (before == 1 && from != 1) continue;

            for (var to = from; to <= title.Count; to++)
            {
                var after = Math.Min(title.Count - to, run.After.Count);
                if (!Agree(title, to, run.After, 0, after)) continue;
                if (to < title.Count && (after == 0 || (after == 1 && to + after < title.Count))) continue;
                // A box at the beginning has only what follows it to go by, as in "[...] v. Example Corp".
                if (before == 0 && (from > 0 || after < 2 || AnyIsShown(title, to, shown))) continue;
                if (to == from) break; // it goes on after the box as if nothing were missing

                var letters = Letters(title, from, to) * run.LineHeight * LetterWidth;
                var fits = letters <= run.Width * 2 && (to == title.Count || letters >= run.Width * 0.4);
                if (!fits || IsShown(title, from - before, Math.Min(title.Count, to + after), shown)) break;
                // With little beside the box, or nothing after it, the words themselves have to be missing from the page.
                if ((before + after < 3 || after == 0) && IsShown(title, from, to, shown)) break;
                return (from, to);
            }
        }
        return null;
    }

    private static bool Agree(List<Token> title, int at, List<string> beside, int from, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var (word, shown) = (title[at + i].Key, beside[from + i]);
            // A long bookmark is cut off, often in the middle of a word.
            var isCutOff = at + i == title.Count - 1 && title.Count > MostBeside && shown.StartsWith(word, StringComparison.Ordinal);
            if (word != shown && !isCutOff) return false;
        }
        return true;
    }

    /// <summary>Whether the boxes hide the whole heading that the bookmark leads to.</summary>
    private static bool IsWholeHeading(List<Token> title, Run run, string shown, double? top)
    {
        var box = run.Marks[0].Rect.Normalize();
        if (top is not { } leadsTo || leadsTo < box.Bottom || leadsTo > box.Top + AboveHeading * run.LineHeight) return false;
        var letters = Letters(title, 0, title.Count) * run.LineHeight * LetterWidth;
        return letters >= run.Width * 0.5 && letters <= run.Width * 2
            && !AnyIsShown(title, title.Count, shown);
    }

    /// <summary>Whether the page shows one of the first words, short ones such as "the" aside.</summary>
    private static bool AnyIsShown(List<Token> title, int count, string shown) =>
        title.Take(count).Any(word => word.Key.Length > 3 && IsShown([word], 0, 1, shown));

    private static int Letters(List<Token> title, int from, int to) =>
        title.Skip(from).Take(to - from).Sum(word => word.Text.Length + 1) - 1;

    private static bool IsShown(List<Token> title, int from, int to, string shown) =>
        shown.Contains($" {string.Join(' ', title.Skip(from).Take(to - from).Select(word => word.Key))} ", StringComparison.Ordinal);

    /// <summary>The words by box, by the widths of the boxes.</summary>
    private static List<RecoveredPart> Share(List<Token> words, Run run, bool endsInside)
    {
        double letters = Letters(words, 0, words.Count);
        var perLetter = endsInside ? Math.Min(run.LineHeight * LetterWidth, run.Width / letters) : run.Width / letters;
        var parts = new List<RecoveredPart>();
        var next = 0;
        var at = 0.0;
        var end = 0.0;
        foreach (var mark in run.Marks)
        {
            var box = mark.Rect.Normalize();
            end += box.Width;
            var from = next;
            var used = 0.0;
            while (next < words.Count && (at + words[next].Text.Length * perLetter / 2 <= end || mark == run.Marks[^1]))
            {
                var width = (words[next].Text.Length + 1) * perLetter;
                at += width;
                used += width;
                next++;
            }
            if (next == from) break;
            var right = next < words.Count ? box.Right : Math.Min(box.Right, box.Left + used);
            parts.Add(new RecoveredPart(mark.Id, string.Join(' ', words.GetRange(from, next - from).Select(word => word.Text)),
                new PdfRectangle(box.Left, box.Bottom, right, box.Top)));
        }
        return parts;
    }

    private static List<Token> Tokens(string text) =>
        [.. text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(word => new Token(word, Key(word))).Where(word => word.Key.Length > 0)];

    /// <summary>What two spellings of a word share: a bookmark often has other quotation marks and capitals than its heading.</summary>
    private static string Key(string word) =>
        string.Concat(word.Normalize(System.Text.NormalizationForm.FormKC).Where(char.IsLetterOrDigit)).ToLowerInvariant();

    // ── The page ──────────────────────────────────────────────────────

    private static Page? Read(PdfDocument document, int number, IEnumerable<RedactionMark> marks, Action<string> incomplete)
    {
        try
        {
            var boxes = marks.ToList();
            var letters = document.GetPage(number).Letters
                .Where(letter => !letter.IsInHiddenOptionalContent && !boxes.Exists(box => IsUnder(letter, box.Rect))).ToList();
            var words = TextExtractor.BuildWords(letters).Select(word => new Item(Key(word.Text), word.BoundingBox.Normalize(), null))
                .Where(word => word.Key.Length > 0).ToList();
            if (words.Count == 0) return null;
            var lineHeight = words.Select(word => word.Rect.Height).Order().ElementAt(words.Count / 2);
            var items = words.Concat(boxes
                .Where(box => box.Rect.Height >= lineHeight * 0.5 && box.Rect.Height <= lineHeight * 2.5)
                .Select(box => new Item("", box.Rect.Normalize(), box))).ToList();

            var inOrder = InReadingOrder(items, lineHeight);
            var runs = new List<Run>();
            for (var i = 0; i < inOrder.Count; i++)
            {
                if (inOrder[i].Mark == null) continue;
                var end = i;
                while (end < inOrder.Count && inOrder[end].Mark != null) end++;
                runs.Add(new Run(
                    [.. inOrder.GetRange(i, end - i).Select(item => item.Mark!)],
                    [.. inOrder.Take(i).Reverse().TakeWhile(item => item.Mark == null).Take(MostBeside).Reverse().Select(item => item.Key)],
                    [.. inOrder.Skip(end).TakeWhile(item => item.Mark == null).Take(MostBeside).Select(item => item.Key)],
                    lineHeight));
                i = end;
            }
            return new Page(runs, $" {string.Join(' ', inOrder.Where(item => item.Mark == null).Select(item => item.Key))} ");
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            incomplete($"page {number}: {ex.GetType().Name}");
            return null;
        }
    }

    private static bool IsUnder(Letter letter, PdfRectangle box)
    {
        var glyph = letter.GlyphRectangle.Normalize();
        var (x, y) = ((glyph.Left + glyph.Right) / 2, (glyph.Bottom + glyph.Top) / 2);
        var area = box.Normalize();
        return x >= area.Left && x <= area.Right && y >= area.Bottom && y <= area.Top;
    }

    /// <summary>Line by line from the top, each from the left.</summary>
    private static List<Item> InReadingOrder(List<Item> items, double lineHeight)
    {
        var lines = new List<List<Item>>();
        var middle = 0.0;
        foreach (var item in items.OrderByDescending(Middle))
        {
            if (lines.Count == 0 || middle - Middle(item) > lineHeight * 0.5)
            {
                lines.Add([]);
                middle = Middle(item);
            }
            lines[^1].Add(item);
        }
        return [.. lines.SelectMany(line => line.OrderBy(item => item.Rect.Left))];

        static double Middle(Item item) => (item.Rect.Bottom + item.Rect.Top) / 2;
    }
}
