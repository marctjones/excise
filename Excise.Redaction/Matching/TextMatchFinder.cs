using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Excise.Content;
using Excise.Content.Text;
using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects;
using Excise.Objects.Primitives;
using Excise.Redaction.Glyphs;

namespace Excise.Redaction.Matching;

/// <summary>
/// #2567: lists what <c>RedactText</c> would remove, for a review before it does. <see cref="TextOccurrences"/>
/// finds the matches; this adds the words around each one and whether a reader sees it.
/// </summary>
internal static class TextMatchFinder
{
    /// <summary>Characters of context shown on each side of a match.</summary>
    private const int ContextLength = 40;

    /// <summary>
    /// Every match <see cref="PdfDocumentRedactionExtensions.RedactText"/> would
    /// remove from the pages, in page order. Changes nothing.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="term">The text to look for.</param>
    /// <param name="options">The matching rules, as the redaction will use them.</param>
    /// <param name="progress">Called with (pages done, page count).</param>
    /// <param name="cancellationToken">Stops between pages and inside a page's extraction.</param>
    /// <param name="onlyPage">Look on this 1-based page alone.</param>
    internal static TextMatchFindings FindTextMatches(
        this PdfDocument document,
        string term,
        RedactionOptions options,
        Action<int, int>? progress = null,
        CancellationToken cancellationToken = default,
        int? onlyPage = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);

        var found = new List<FoundTextMatch>();
        var hyphenated = new List<HyphenatedTermCandidate>();
        var wrapped = new List<WordWrapTermCandidate>();
        var unread = new List<UnreadPage>();
        if (string.IsNullOrEmpty(term))
            return new TextMatchFindings(term ?? "", found, hyphenated, wrapped, unread);

        var owners = new HashSet<object>();
        var pageCount = document.PageCount;
        progress?.Invoke(0, pageCount);
        for (var pageNumber = 1; pageNumber <= pageCount; pageNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (onlyPage is { } only && only != pageNumber) continue;
            try
            {
                var page = document.GetPage(pageNumber);
                var letters = page.GetLetters(cancellationToken);
                if (page.UndecodableForms is { Count: > 0 })
                    unread.Add(new UnreadPage(pageNumber, Messages.PartOfThePageCouldNot));

                var occurrences = TextOccurrences.On(page, letters, term, options);
                if (occurrences.Count > 0)
                {
                    var painted = new PageReading(letters);
                    // #2607: a match only the page's /ActualText spells is shown as that reads.
                    var read = ActualTextReading.Of(letters) is { } reading ? new PageReading(reading) : null;
                    var visibility = new PageVisibility(page);
                    for (var order = 0; order < occurrences.Count; order++)
                    {
                        var occurrence = occurrences[order];
                        // A field on several pages is one match, listed where it first appears.
                        if (occurrence.Owner is { } owner && !owners.Add(owner.Keys[0])) continue;
                        var (before, text, after) = painted.Around(occurrence);
                        if (read != null && !TermMatch.Holds(text, [term], options.Rules.InsideWords()))
                            (before, text, after) = read.Around(occurrence);
                        found.Add(new FoundTextMatch(
                            pageNumber, order, before, text, after,
                            occurrence.Lines.Select(line => RedactionBoxes.BoundingBoxOf(line).Normalize()).ToList(),
                            occurrence.Owner == null ? TextMatchPlace.Page
                                : occurrence.Owner.IsField ? TextMatchPlace.FormField : TextMatchPlace.Comment,
                            occurrence.Owner == null && visibility.IsHidden(occurrence.Letters)));
                    }
                }
                new PageTermSearch(letters).FindWrapped(options.QueryFor(term), pageNumber, hyphenated, wrapped);
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                unread.Add(new UnreadPage(pageNumber, Messages.ThePageCouldNotBeRead));
            }
            progress?.Invoke(pageNumber, pageCount);
        }

        return new TextMatchFindings(term, found, hyphenated, wrapped, unread);
    }

    /// <summary>The page's text in reading order, for the words around a match.</summary>
    private sealed class PageReading
    {
        private readonly PageLines _lines;
        private readonly PageSearchText _text;
        private readonly Dictionary<Letter, (int From, int To)> _span = new(ReferenceEqualityComparer.Instance);

        public PageReading(IReadOnlyList<Letter> letters)
        {
            _lines = new PageLines(letters);
            _text = PageSearchText.Of(_lines, _lines.StreamOrder, LineEnds.AllJoinedWithHyphens);
            for (var c = 0; c < _text.CharToLetter.Count; c++)
            {
                var letter = LetterAt(c);
                _span.TryAdd(letter, (c, c + letter.Value.Length));
            }
        }

        /// <summary>The <c>/ActualText</c> reading, asked about with the page's own letters.</summary>
        public PageReading(ActualTextReading reading) : this(reading.Letters)
        {
            for (var i = 0; i < reading.Letters.Count; i++)
                if (_span.TryGetValue(reading.Letters[i], out var span))
                    foreach (var glyph in reading.Sources(i)) _span.TryAdd(glyph, span);
        }

        public (string Before, string Text, string After) Around(TextOccurrence occurrence)
        {
            // A field or comment holding the term several times shows its first.
            var spans = occurrence.Lines
                .Select(line => line.Where(_span.ContainsKey).Select(l => _span[l]).ToList())
                .Where(line => line.Count > 0)
                .Select(line => (From: line.Min(s => s.From), To: line.Max(s => s.To)))
                .ToList();
            if (spans.Count == 0) return ("", string.Concat(occurrence.Letters.Select(l => l.Value)), "");
            if (occurrence.Owner != null) spans.RemoveRange(1, spans.Count - 1);

            var text = string.Join(" ", spans.Select(s => Clean(_text.Text[s.From..s.To])));
            return (Before(spans[0].From), text, After(spans[^1].To));
        }

        private string Before(int from)
        {
            var source = SourceAt(from);
            var at = from;
            while (at > 0 && from - at < ContextLength && SourceAt(at - 1) == source) at--;
            // Begin at a whole word.
            if (at > 0 && from - at == ContextLength)
                while (at < from && !char.IsWhiteSpace(_text.Text[at - 1])) at++;
            return Clean(_text.Text[at..from]);
        }

        private string After(int to)
        {
            if (to >= _text.Text.Length) return "";
            var source = SourceAt(to - 1);
            var at = to;
            while (at < _text.Text.Length && at - to < ContextLength && SourceAt(at) == source) at++;
            if (at < _text.Text.Length && at - to == ContextLength)
                while (at > to && !char.IsWhiteSpace(_text.Text[at])) at--;
            return Clean(_text.Text[to..at]);
        }

        private Letter LetterAt(int character) => _lines.View[_text.ViewLetter(_text.CharToLetter[character])];

        // Page text, one widget or one kind of annotation: context never runs from one into another.
        private (string?, PdfDictionary?) SourceAt(int character)
        {
            var letter = LetterAt(character);
            return InteractiveLetters.Is(letter) ? (letter.FontName, letter.SourceWidget) : (null, null);
        }

        // Spaces at the ends stay: they say whether the match is a whole word.
        private static string Clean(string text) =>
            System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");
    }

    /// <summary>Whether a match is on the page for a reader to see.</summary>
    private sealed class PageVisibility
    {
        private readonly PdfRectangle _window;
        private readonly List<PdfRectangle> _covered = [];
        private readonly List<PdfRectangle> _images = [];

        public PageVisibility(PdfPage page)
        {
            _window = page.CropBox.Normalize();
            try
            {
                foreach (var op in page.GetContentStream().Operators)
                {
                    if (op.Name == "BI" && op.BoundingBox is { } inline)
                        _images.Add(inline.Normalize());
                    else if (op.Name == "Do" && op.GetName(0) is { Length: > 0 } name
                             && page.GetXObject(name) is PdfStream stream
                             && stream.ResolveName(page.Document, "Subtype") == "Image"
                             && op.GraphicsTransform is { } transform)
                        _images.Add(transform.UnitSquareBounds().Normalize());
                }
                // Invisible text and text under a picture are judged below: over a scan the picture shows the word.
                _covered.AddRange(HiddenTextDetector.ScanPage(page)
                    .Where(r => r.HiddenBy != HiddenTextDetector.SymbolCmapUnrecoverable
                                && !r.HiddenBy.StartsWith("image", StringComparison.Ordinal)
                                && !r.HiddenBy.StartsWith("inline image", StringComparison.Ordinal)
                                && !r.HiddenBy.StartsWith("invisible text", StringComparison.Ordinal))
                    .Select(r => r.BoundingBox.Normalize()));
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                // The tag is a hint; the match itself is listed either way.
            }
        }

        public bool IsHidden(IReadOnlyList<Letter> match)
        {
            var centre = RedactionBoxes.CentreOf(match);
            return match.All(l => l.IsInHiddenOptionalContent)
                   || !Contains(_window, centre)
                   || (match.All(l => l.IsInvisible) && !_images.Exists(i => Contains(i, centre)))
                   || _covered.Exists(box => Contains(box, centre));
        }

        private static bool Contains(PdfRectangle box, (double X, double Y) point) =>
            point.X >= box.Left && point.X <= box.Right && point.Y >= box.Bottom && point.Y <= box.Top;
    }
}
