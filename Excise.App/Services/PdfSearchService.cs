using Excise.Core.Primitives;
using Microsoft.Extensions.Logging;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Core.Text;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Excise.App.Models;

namespace Excise.App.Services;

/// <summary>
/// Service for searching text within PDF documents
/// </summary>
internal class PdfSearchService
{
    private readonly ILogger<PdfSearchService> _logger;

    public PdfSearchService(ILogger<PdfSearchService> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Progress report emitted as the service walks the document.
    /// Consumed via IProgress&lt;SearchProgress&gt; — typical use is to
    /// drive a status bar / inline spinner / determinate progress
    /// indicator while a long search runs on a large file.
    /// </summary>
    public readonly record struct SearchProgress(
        int PagesScanned, int TotalPages, int MatchesFound);

    /// <summary>
    /// Search for text in a PDF file
    /// </summary>
    /// <param name="pdfPath">Path to the PDF file</param>
    /// <param name="searchTerm">Text to search for</param>
    /// <param name="rules">The rules the text is matched by. A regular expression takes only the case rule.</param>
    /// <param name="useRegex">Whether to treat searchTerm as a regular expression</param>
    /// <param name="progress">Pages scanned so far.</param>
    /// <returns>List of search matches</returns>
    public List<SearchMatch> Search(
        string pdfPath,
        string searchTerm,
        MatchRules rules,
        bool useRegex = false,
        IProgress<SearchProgress>? progress = null)
    {
        var matches = new List<SearchMatch>();

        if (string.IsNullOrWhiteSpace(searchTerm))
        {
            _logger.LogWarning("Search term is empty");
            return matches;
        }

        try
        {
            using var document = PdfDocument.Open(pdfPath);
            return Search(document, searchTerm, rules, useRegex, progress: progress);
        }
        catch (Exception ex) when (IsSearchFailure(ex))
        {
            _logger.LogError(ex, "Error searching PDF: {Message}", ex.Message);
            return matches;
        }
    }

    /// <summary>
    /// Search for text in an already-open PDF document. Use this overload
    /// when the caller already holds a parsed <see cref="PdfDocument"/> —
    /// re-parsing on every keystroke makes typed search unusable on
    /// large files. The optional <paramref name="cancellationToken"/>
    /// lets a debounced caller drop a stale search when a newer
    /// keystroke supersedes it.
    /// </summary>
    /// <summary>
    /// Search using the document's <see cref="DocumentTextIndex"/>. The first
    /// search extracts the pages the index does not hold yet and keeps them, so
    /// later queries skip per-page extraction (the dominant cost) and are
    /// nearly instant.
    /// </summary>
    public List<SearchMatch> Search(
        DocumentTextIndex index,
        string searchTerm,
        MatchRules rules,
        bool useRegex = false,
        CancellationToken cancellationToken = default,
        IProgress<SearchProgress>? progress = null,
        SearchCoverage? coverage = null)
    {
        var matches = new List<SearchMatch>();
        if (index == null || string.IsNullOrWhiteSpace(searchTerm))
            return matches;

        var totalPages = index.PageCount;
        var i = 0;
        try
        {
            progress?.Report(new SearchProgress(0, totalPages, 0));

            for (; i < totalPages; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // #2311: the index is filled lazily. A page no search or build
                // has reached yet is indexed here, once, and kept.
                index.EnsurePageIndexed(i, cancellationToken);
                var page = index.GetPage(i);
                if (index.IsPageUnreadable(i))
                    coverage?.UnsearchedPages.Add(i); // #2385
                else
                    coverage?.AddRead(i, page, index.GetPageAnnotations(i).Count > 0);
                if (useRegex)
                    matches.AddRange(SearchWithRegex(searchTerm, page.Words, i, rules));
                else
                    matches.AddRange(SearchText(page, searchTerm, i, rules));
                // Comments and form values are not page text, so the index does
                // not hold them; read them as live search does (#2311). Before,
                // a search that landed on the built index missed them.
                matches.AddRange(SearchAnnotations(index.GetPageAnnotations(i), searchTerm, i,
                    rules, useRegex));

                if (progress != null && ((i & 3) == 0 || i == totalPages - 1))
                    progress.Report(new SearchProgress(i + 1, totalPages, matches.Count));
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Indexed search cancelled at page progress; returning partial results");
        }
        catch (Exception ex) when (IsSearchFailure(ex))
        {
            _logger.LogError(ex, "Error searching index: {Message}", ex.Message);
            AddRemainingPages(coverage, i, totalPages);
        }
        return matches;
    }

    public List<SearchMatch> Search(
        PdfDocument document,
        string searchTerm,
        MatchRules rules,
        bool useRegex = false,
        CancellationToken cancellationToken = default,
        IProgress<SearchProgress>? progress = null,
        SearchCoverage? coverage = null)
    {
        if (document == null || string.IsNullOrWhiteSpace(searchTerm))
            return new List<SearchMatch>();

        var matches = new List<SearchMatch>();
        var totalPages = document.PageCount;
        var i = 0;

        try
        {
            _logger.LogInformation("Searching for '{SearchTerm}' in PDF with {PageCount} pages",
                searchTerm, totalPages);

            // Initial 0/N report so the UI can show the spinner+text
            // immediately rather than waiting for page 1 to finish.
            progress?.Report(new SearchProgress(0, totalPages, 0));

            // Sequential search through pages
            for (; i < totalPages; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    var page = document.GetPage(i + 1);
                    var pageMatches = SearchInPage(
                        page, searchTerm, rules, useRegex, i, coverage);

                    matches.AddRange(pageMatches);
                }
                catch (Exception ex) when (IsSearchFailure(ex))
                {
                    _logger.LogWarning(ex, "Error searching page {PageIndex}", i);
                    coverage?.UnsearchedPages.Add(i); // #2385
                }

                // Emit progress at i=0, every 4 pages, and on the last page
                if (progress != null && ((i & 3) == 0 || i == totalPages - 1))
                    progress.Report(new SearchProgress(i + 1, totalPages, matches.Count));
            }

            _logger.LogInformation("Found {MatchCount} matches for '{SearchTerm}'",
                matches.Count, searchTerm);

            return matches;
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Search cancelled; returning partial results");
            return matches;
        }
        catch (Exception ex) when (IsSearchFailure(ex))
        {
            _logger.LogError(ex, "Error searching PDF: {Message}", ex.Message);
            AddRemainingPages(coverage, i, totalPages);
            return matches;
        }
    }

    /// <summary>A search that stopped at <paramref name="from"/> did not search the pages after it (#2385).</summary>
    private static void AddRemainingPages(SearchCoverage? coverage, int from, int totalPages)
    {
        if (coverage is null)
            return;
        for (var page = from; page < totalPages; page++)
            coverage.UnsearchedPages.Add(page);
    }

    /// <summary>
    /// Search for text in a specific page
    /// </summary>
    public List<SearchMatch> SearchInPage(
        PdfPage page,
        string searchTerm,
        MatchRules rules,
        bool useRegex = false,
        int pageIndex = 0,
        SearchCoverage? coverage = null)
    {
        var matches = new List<SearchMatch>();

        try
        {
            // #1485: the page's compact words, walked once and kept, not
            // page.GetWords(). Letters are bounded to a few pages, so reading
            // words through them re-walked every evicted page on every search.
            // Same shape the document index holds, so both searches run one
            // matching code path.
            var stored = PageWordStore.Get(page);

            if (useRegex)
            {
                matches.AddRange(SearchWithRegex(searchTerm, stored.Words, pageIndex, rules));
            }
            else
            {
                matches.AddRange(SearchText(stored, searchTerm, pageIndex, rules));
            }

            // Annotation text (sticky-note bodies, free-text callouts,
            // filled form-field values) lives outside the page content
            // stream and is invisible to page.Text / page.GetWords().
            // Without this scan, find-in-document silently misses every
            // comment and form value — exactly the case the renderer
            // started covering once /AP / /Contents / /V got wired in.
            matches.AddRange(SearchAnnotations(page, searchTerm, pageIndex,
                rules, useRegex));

            coverage?.AddRead(pageIndex, stored, !stored.HasText && SearchableAnnotations(page).Count > 0);
        }
        catch (Exception ex) when (IsSearchFailure(ex))
        {
            _logger.LogWarning(ex, "Error searching page {PageIndex}: {Message}",
                pageIndex, ex.Message);
            coverage?.UnsearchedPages.Add(pageIndex); // #2385: no matches here is not "not found"
        }

        return matches;
    }

    /// <summary>
    /// Walk a page's <c>/Annots</c> array and search the body text
    /// fields users expect to be searchable: <c>/Contents</c> for
    /// markup annotations (Text, FreeText, Highlight, Stamp, etc.) and
    /// <c>/V</c> for filled form-field widgets. Each match is reported
    /// at the annotation's <c>/Rect</c> — granular per-glyph positions
    /// aren't available without parsing the appearance stream, and the
    /// rect is what users want to highlight anyway.
    /// </summary>
    private IEnumerable<SearchMatch> SearchAnnotations(
        PdfPage page,
        string searchTerm,
        int pageIndex,
        MatchRules rules,
        bool useRegex)
    {
        if (page.Dictionary.GetOptional("Annots") == null)
            return [];

        IReadOnlyList<PdfAnnotation> annots;
        try { annots = page.GetAnnotations(); }
        catch (Exception ex) when (IsSearchFailure(ex))
        {
            _logger.LogDebug(ex, "GetAnnotations failed on page {PageIndex}", pageIndex);
            return [];
        }

        return SearchAnnotations(annots, searchTerm, pageIndex, rules, useRegex);
    }

    /// <summary>
    /// The annotations on <paramref name="page"/> whose <c>/Contents</c> or
    /// string <c>/V</c> search reads; empty when the page has none or they
    /// cannot be parsed. The text index keeps these per page (#2311), so a
    /// search on the index does not re-parse every page's <c>/Annots</c>.
    /// </summary>
    internal static IReadOnlyList<PdfAnnotation> SearchableAnnotations(PdfPage page)
    {
        if (page.Dictionary.GetOptional("Annots") == null)
            return [];
        try
        {
            return page.GetAnnotations()
                .Where(a => !string.IsNullOrEmpty(a.Contents)
                    || a.RawDictionary.GetOptional("V") is Excise.Core.Primitives.PdfString { Value.Length: > 0 })
                .ToArray();
        }
        catch (Exception ex) when (IsSearchFailure(ex))
        {
            return [];
        }
    }

    private IEnumerable<SearchMatch> SearchAnnotations(
        IReadOnlyList<PdfAnnotation> annots,
        string searchTerm,
        int pageIndex,
        MatchRules rules,
        bool useRegex)
    {
        foreach (var annot in annots)
        {
            // /Contents — body text for sticky notes, FreeText callouts,
            // markup tooltips, etc.
            var contents = annot.Contents;
            if (!string.IsNullOrEmpty(contents))
            {
                foreach (var m in MatchAnnotationText(
                    contents!, annot, pageIndex, "annotation",
                    searchTerm, rules, useRegex))
                    yield return m;
            }

            // /V — current value of a form widget. Pull a string out of
            // the raw dict (annot.V isn't exposed on PdfAnnotation since
            // it's field-level, but the underlying RawDictionary keeps it).
            var vObj = annot.RawDictionary.GetOptional("V");
            if (vObj is Excise.Core.Primitives.PdfString vStr)
            {
                if (!string.IsNullOrEmpty(vStr.Value))
                {
                    foreach (var m in MatchAnnotationText(
                        vStr.Value, annot, pageIndex, "form value",
                        searchTerm, rules, useRegex))
                        yield return m;
                }
            }
        }
    }

    /// <summary>
    /// Apply the same matching mode (substring / whole-word / regex)
    /// the page-content path uses, but on a single annotation-text
    /// blob. Each match emits a SearchMatch positioned at the
    /// annotation's rect (caller doesn't have per-character positions
    /// in this text source).
    /// </summary>
    private IEnumerable<SearchMatch> MatchAnnotationText(
        string text,
        PdfAnnotation annot,
        int pageIndex,
        string source,
        string searchTerm,
        MatchRules rules,
        bool useRegex)
    {
        var rect = annot.Rect;

        // Fold both sides into the canonical matching space — Arabic
        // presentation forms (#632), Latin ligatures (#722), canonical NFC
        // composition (#724); identity for other text. Indices below are
        // all within the folded string.
        text = MatchingNormalization.Fold(text);

        if (useRegex)
        {
            Regex regex;
            try
            {
                regex = new Regex(MatchingNormalization.Fold(searchTerm),
                    rules.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase, RegexTimeout);
            }
            catch (ArgumentException) { yield break; }
            foreach (Match match in regex.Matches(text))
            {
                yield return BuildAnnotationMatch(rect, pageIndex, match.Value, text, match.Index, match.Length, source);
            }
            yield break;
        }

        // Substring search.
        searchTerm = NormalizeNeedle(searchTerm);
        if (searchTerm.Length == 0) yield break;
        int startIndex = 0;
        while (startIndex < text.Length)
        {
            int found = TermMatch.IndexOf(text, searchTerm, rules, startIndex, out var length);
            if (found < 0) break;
            yield return BuildAnnotationMatch(
                rect, pageIndex,
                text.Substring(found, length),
                text, found, length, source);
            startIndex = found + Math.Max(1, length);
        }
    }

    /// <summary>
    /// How long one regular-expression match may run. A pattern can backtrack for hours
    /// on a few dozen characters; past this the search stops and throws
    /// <see cref="RegexMatchTimeoutException"/>, so it is never read as "no matches".
    /// </summary>
    internal TimeSpan RegexTimeout { get; init; } = TimeSpan.FromSeconds(2);

    private static bool IsSearchFailure(Exception ex) =>
        ex is not RegexMatchTimeoutException && Excise.Core.ExceptionPolicy.IsRecoverable(ex);

    /// <summary>
    /// The caller's substring needle in the matching space, exactly as redaction
    /// reads it (<c>Fold(term).Trim()</c>, #942): search must show what redaction
    /// would remove, so a trailing space does not hide a hit. A needle that folds
    /// to nothing (a lone zero-width space) is empty and matches nothing; an empty
    /// needle would otherwise never advance the page scan (#1848).
    /// </summary>
    private static string NormalizeNeedle(string searchTerm) =>
        MatchingNormalization.Fold(searchTerm).Trim();

    private static SearchMatch BuildAnnotationMatch(
        Excise.Core.Primitives.PdfRectangle rect,
        int pageIndex,
        string matched,
        string fullText,
        int matchIndex,
        int matchLength,
        string source)
    {
        var (context, start) = GetContext(fullText, matchIndex, matchLength);
        return new SearchMatch
        {
            PageIndex = pageIndex,
            MatchedText = matched,
            // Position: the annotation's /Rect (PDF Y-up). Normalize
            // so X/Y are the lower-left corner regardless of how the
            // PDF stored the rect ordering.
            X = Math.Min(rect.Left, rect.Right),
            Y = Math.Min(rect.Bottom, rect.Top),
            Width = Math.Abs(rect.Right - rect.Left),
            Height = Math.Abs(rect.Top - rect.Bottom),
            Context = UiText.Format(Strings.In, context, source),
            ContextMatchStart = start,
        };
    }

    /// <summary>
    /// Search using regular expression
    /// </summary>
    private List<SearchMatch> SearchWithRegex(
        string pattern,
        IReadOnlyList<IndexedWord> words,
        int pageIndex,
        MatchRules rules)
    {
        var matches = new List<SearchMatch>();

        // Arabic can be stored as shaped presentation forms (#632), Latin
        // text as ligature code points (#722), and accents in either
        // canonical spelling (#724) while the user types plain/precomposed
        // letters; fold both sides into the canonical matching space. All
        // index arithmetic below (word spans, contexts) is done consistently
        // in folded space.
        // #924: the haystack comes from the WORDS, not from page.Text, which
        // drops content on multi-column pages. BuildSearchableText folds as it goes.
        var (pageText, wordSpans) = BuildSearchableText(words);
        pattern = MatchingNormalization.Fold(pattern);

        try
        {
            var options = rules.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase;
            var regex = new Regex(pattern, options, RegexTimeout);
            var regexMatches = regex.Matches(pageText);

            foreach (Match match in regexMatches)
            {
                if (TryFindLineBoxes(wordSpans, match.Index, match.Length, out var first, out var further))
                    matches.Add(PageMatch(pageIndex, pageText, match.Index, match.Length, first, further));
            }
        }
        catch (Exception ex) when (IsSearchFailure(ex))
        {
            _logger.LogError(ex, "Invalid regex pattern: {Pattern}", pattern);
        }

        return matches;
    }

    /// <summary>
    /// The matches of a term in the page's text: the ones redaction would remove, found by the same search
    /// (<see cref="SearchablePage"/>).
    /// </summary>
    private static IEnumerable<SearchMatch> SearchText(
        PageWordStore.PageText page, string searchTerm, int pageIndex, MatchRules rules) =>
        page.Find?.Find(new TermQuery(searchTerm, rules)).Select(found =>
        {
            var before = found.StartsPage ? found.Before : "..." + found.Before;
            return new SearchMatch
            {
                PageIndex = pageIndex,
                MatchedText = found.Text,
                X = found.Boxes[0].Left,
                Y = found.Boxes[0].Bottom,
                Width = found.Boxes[0].Width,
                Height = found.Boxes[0].Height,
                FurtherLines = found.Boxes.Skip(1).ToList(),
                Context = before + found.Text + found.After + (found.EndsPage ? "" : "..."),
                ContextMatchStart = before.Length,
            };
        }) ?? [];

    /// <summary>
    /// Build the searchable text FROM the words, together with an exact span
    /// per word — replacing a correlation against <see cref="PdfPage.Text"/>
    /// that both lost content and lost words silently (#924).
    ///
    /// WHY THIS REPLACED THE OLD APPROACH
    ///
    /// The previous version took `page.Text` as the haystack and located each
    /// word in it with a forward `IndexOf`. Two failures came from that:
    ///
    ///   1. `page.Text` DROPS CONTENT on multi-column pages (#899). Measured on
    ///      page 117 of irs-1040-instructions.pdf, it holds 2885 characters
    ///      where the letter stream holds 3928 — so "insurance company",
    ///      "Form 1095-A" and "net premium tax credit" are all visible on the
    ///      page, present in the words, and absent from the haystack. Default
    ///      and regex search could not find them; only whole-words mode, which
    ///      reads the words directly, could.
    ///   2. When that `IndexOf` failed, the word was simply not added to the
    ///      span list — no error, no log. The same silent-loss shape as the bug
    ///      it was a victim of.
    ///
    /// Building the haystack from the words makes both impossible by
    /// construction: every word contributes text and gets a span, and the spans
    /// are exact offsets rather than re-derived ones.
    ///
    /// SEPARATOR. Words are joined with a single space, which is what a user
    /// types between words. `page.Text` concatenates letters with no separator
    /// at all, which is why #899 also observed run-together output like
    /// "fileif" and "withheldif" — so phrase search across a word boundary
    /// ("net premium tax credit") now works where it previously could not.
    /// A term that only matched BECAUSE of a missing space no longer matches;
    /// that is the intended direction.
    /// </summary>
    private static (string Text, List<WordSpan> Spans) BuildSearchableText(IReadOnlyList<IndexedWord> words)
    {
        var sb = new StringBuilder();
        var spans = new List<WordSpan>(words.Count);

        foreach (var word in words)
        {
            // Fold here so the haystack and the caller's folded search term are
            // in the same matching space (#632, #722, #724), and so span
            // offsets refer to folded text like every other index below.
            var wordText = MatchingNormalization.Fold(word.Text);
            if (wordText.Length == 0)
                continue;

            if (sb.Length > 0)
                sb.Append(' ');

            spans.Add(new WordSpan(sb.Length, sb.Length + wordText.Length, word));
            sb.Append(wordText);
        }

        return (sb.ToString(), spans);
    }

    private static SearchMatch PageMatch(
        int pageIndex, string text, int index, int length, PdfRectangle first, IReadOnlyList<PdfRectangle> further)
    {
        var (context, start) = GetContext(text, index, length);
        return new SearchMatch
        {
            PageIndex = pageIndex,
            MatchedText = text.Substring(index, length),
            X = first.Left,
            Y = first.Bottom,
            Width = first.Width,
            Height = first.Height,
            FurtherLines = further,
            Context = context,
            ContextMatchStart = start,
        };
    }

    /// <summary>
    /// The boxes of the words under [<paramref name="startIndex"/>, +<paramref name="length"/>):
    /// one for each line the match runs over, around all of its words on that line (#2612).
    /// </summary>
    /// <remarks>The spans are exact offsets into the haystack, so a word that occurs twice on
    /// the page keeps its own box (#96).</remarks>
    private static bool TryFindLineBoxes(
        List<WordSpan> wordSpans,
        int startIndex,
        int length,
        out PdfRectangle first,
        out IReadOnlyList<PdfRectangle> further)
    {
        first = default;
        List<PdfRectangle>? more = null;
        var found = false;
        PdfRectangle line = default;
        var matchEndIndex = startIndex + length;

        foreach (var span in wordSpans)
        {
            if (span.Start >= matchEndIndex)
                break;
            if (span.End <= startIndex)
                continue;

            var box = span.Word.BoundingBox;
            if (!found)
            {
                line = box;
                found = true;
            }
            else if (OnOneLine(line, box))
            {
                line = new PdfRectangle(
                    Math.Min(line.Left, box.Left), Math.Min(line.Bottom, box.Bottom),
                    Math.Max(line.Right, box.Right), Math.Max(line.Top, box.Top));
            }
            else
            {
                if (more is null)
                {
                    first = line;
                    more = [];
                }
                else
                {
                    more.Add(line);
                }
                line = box;
            }
        }

        if (more is null)
            first = line;
        else
            more.Add(line);
        further = more ?? (IReadOnlyList<PdfRectangle>)[];
        return found;
    }

    /// <summary>Whether two boxes share at least half the height of the lower one. The words of a
    /// line that runs up the page do not, and each keeps a box of its own.</summary>
    private static bool OnOneLine(PdfRectangle a, PdfRectangle b) =>
        Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom) >= 0.5 * Math.Min(a.Height, b.Height);

    private readonly record struct WordSpan(int Start, int End, IndexedWord Word);

    /// <summary>
    /// Get surrounding context for a match
    /// </summary>
    private static (string Text, int MatchStart) GetContext(string pageText, int matchIndex, int matchLength, int contextChars = 30)
    {
        int start = Math.Max(0, matchIndex - contextChars);
        int end = Math.Min(pageText.Length, matchIndex + matchLength + contextChars);

        string prefix = start > 0 ? "..." : "";
        string suffix = end < pageText.Length ? "..." : "";

        return (string.Concat(prefix, pageText.AsSpan(start, end - start), suffix), prefix.Length + matchIndex - start);
    }
}
