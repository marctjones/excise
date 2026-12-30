using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>#2567: the finding half of <c>RedactText</c>, with the same matcher.</summary>
public static partial class PdfDocumentRedactionExtensions
{
    /// <summary>Characters of context shown on each side of a match.</summary>
    private const int ContextLength = 40;

    // Two matches whose centres are this close are one word drawn twice (#1101).
    internal const double OverprintTolerance = 2.0;

    /// <summary>
    /// Every match <see cref="RedactText(PdfDocument, string, RedactionOptions, Action{int, int})"/> would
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

                var occurrences = OccurrencesOn(page, letters, term, options);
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
                new PageTermSearch(letters).FindWrapped(TermQuery.From(term, options), pageNumber, hyphenated, wrapped);
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                unread.Add(new UnreadPage(pageNumber, Messages.ThePageCouldNotBeRead));
            }
            progress?.Invoke(pageNumber, pageCount);
        }

        return new TextMatchFindings(term, found, hyphenated, wrapped, unread);
    }

    /// <summary>One match as a person counts it: every overprinted copy of a word, or a whole field or comment.</summary>
    internal sealed record TextOccurrence(List<Letter> Letters, List<List<Letter>> Lines, InteractiveOwner? Owner)
    {
        /// <summary>The middle of its first line.</summary>
        public (double X, double Y) Centre => CentreOf(Lines[0]);
    }

    /// <summary>The field or annotation that holds a match, as the keys of its dictionaries.</summary>
    internal sealed record InteractiveOwner(bool IsField, IReadOnlyList<object> Keys);

    /// <summary>
    /// What identifies a dictionary while the document changes: its object number, since the store may parse an
    /// unchanged object again, else the instance.
    /// </summary>
    internal static object KeyOf(PdfDictionary dictionary) =>
        dictionary.ObjectNumber is { } number ? number : dictionary;

    /// <summary>The page's matches as a person counts them, in the order the page is read.</summary>
    internal static List<TextOccurrence> OccurrencesOn(
        PdfPage page, IReadOnlyList<Letter> letters, string term, RedactionOptions options)
    {
        var searched = options.IncludeHiddenLayers
            ? letters
            : letters.Where(l => !l.IsInHiddenOptionalContent).ToList();
        var matches = new PageTermSearch(searched).FindMatches(TermQuery.From(term, options));
        var occurrences = new List<TextOccurrence>(matches.Count);
        if (matches.Count == 0) return occurrences;

        var position = new Dictionary<Letter, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < searched.Count; i++) position[searched[i]] = i;
        var ownerOf = new InteractiveOwners(page, term, options);
        foreach (var (matched, lines) in matches.OrderBy(m => position[m.Letters[0]]))
        {
            var owner = ownerOf.Of(matched);
            var same = owner != null
                ? occurrences.Find(o => o.Owner != null && o.Owner.Keys[0].Equals(owner.Keys[0]))
                : occurrences.Find(o => o.Owner == null && Near(o.Centre, CentreOf(lines[0]), OverprintTolerance)
                                        && o.Lines.Count == lines.Count);
            if (same == null)
            {
                occurrences.Add(new TextOccurrence([.. matched], [.. lines], owner));
                continue;
            }
            same.Letters.AddRange(matched);
            if (owner != null) same.Lines.AddRange(lines);
        }
        return occurrences;
    }

    internal static (double X, double Y) CentreOf(IReadOnlyList<Letter> letters) => CentreOf(RedactionBoxes.BoundingBoxOf(letters));

    internal static (double X, double Y) CentreOf(PdfRectangle box) =>
        ((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);

    internal static bool Near((double X, double Y) a, (double X, double Y) b, double tolerance) =>
        Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) <= tolerance;

    internal static bool IsInteractive(Letter letter) =>
        letter.FontName.StartsWith("AcroForm:", StringComparison.Ordinal)
        || letter.FontName.StartsWith("Annotation:", StringComparison.Ordinal);

    /// <summary>Finds the field or annotation a match's letters come from.</summary>
    internal sealed class InteractiveOwners(PdfPage page, string term, RedactionOptions options)
    {
        private IReadOnlyList<PdfField>? _fields;
        private IReadOnlyList<PdfAnnotation>? _annotations;

        public InteractiveOwner? Of(IReadOnlyList<Letter> match)
        {
            if (!IsInteractiveOnlyMatch(match)) return null;
            var centre = CentreOf(match);
            _fields ??= Read(page.GetFormFieldsWithWidgetsOnPage);
            if (match[0].FontName.StartsWith("AcroForm:", StringComparison.Ordinal))
            {
                var widget = match.Select(l => l.SourceWidget).FirstOrDefault(w => w != null);
                var field = widget != null
                    ? _fields.FirstOrDefault(f => DictionariesOf(f).Any(d => KeyOf(d).Equals(KeyOf(widget))))
                    : Best(_fields.Where(f => RectsOf(f).Any(r => Contains(r, centre))),
                        f => string.Join("\n", new[] { f.Value ?? f.DefaultValue }.Concat(f.Options ?? [])));
                if (field != null)
                    return new InteractiveOwner(true, DictionariesOf(field).Select(KeyOf).Distinct().ToList());
                return widget != null ? new InteractiveOwner(true, [KeyOf(widget)]) : null;
            }

            _annotations ??= Read(page.GetAnnotations);
            var annotation = Best(
                _annotations.Where(a => a.Subtype != PdfAnnotationSubtype.Widget && Contains(a.Rect, centre)
                                        && match[0].FontName == $"Annotation:{a.Subtype}"),
                a => a.Contents);
            return annotation == null ? null : new InteractiveOwner(false, [KeyOf(annotation.RawDictionary)]);
        }

        // Of several under the match, the one whose text holds the term.
        private T? Best<T>(IEnumerable<T> candidates, Func<T, string?> text) where T : class
        {
            var all = candidates.ToList();
            return all.Find(c => text(c) is { } value
                                 && TermMatch.Holds(value, [term], options.Rules))
                   ?? all.FirstOrDefault();
        }

        private static IEnumerable<PdfDictionary> DictionariesOf(PdfField field) =>
            field.WidgetDictionaries.Prepend(field.RawDictionary);

        private IEnumerable<PdfRectangle> RectsOf(PdfField field) => field.Widgets.Count > 0
            ? field.Widgets.Where(w => w.PageNumber == page.PageNumber).Select(w => w.Rect)
            : field.Rect is { } rect ? [rect] : [];

        private static bool Contains(PdfRectangle rect, (double X, double Y) point) =>
            rect.Normalize() is var r && point.X >= r.Left - 1 && point.X <= r.Right + 1
            && point.Y >= r.Bottom - 1 && point.Y <= r.Top + 1;

        private static IReadOnlyList<T> Read<T>(Func<IReadOnlyList<T>> read)
        {
            try { return read(); }
            // Harmless: the match itself was read and is offered and removed as page text; only its owner is unknown.
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return []; }
        }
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
            _text = PageSearchText.Of(_lines, _lines.StreamOrder, joinEveryLineChange: true, keepLineEndHyphen: true);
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
            return IsInteractive(letter) ? (letter.FontName, letter.SourceWidget) : (null, null);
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
            var centre = CentreOf(match);
            return match.All(l => l.IsInHiddenOptionalContent)
                   || !Contains(_window, centre)
                   || (match.All(l => l.IsInvisible) && !_images.Exists(i => Contains(i, centre)))
                   || _covered.Exists(box => Contains(box, centre));
        }

        private static bool Contains(PdfRectangle box, (double X, double Y) point) =>
            point.X >= box.Left && point.X <= box.Right && point.Y >= box.Bottom && point.Y <= box.Top;
    }
}
