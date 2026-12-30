using Excise.Authoring.Editing;
using Excise.Content.Text;
using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Microsoft.Extensions.Logging;
using System.Text;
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
                    matches.AddRange(SearchWithRegex(searchTerm, page, i, rules));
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
                        page, searchTerm, rules, useRegex, coverage);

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
    /// Search for text in a specific page. The matches carry its 0-based index.
    /// </summary>
    public List<SearchMatch> SearchInPage(
        PdfPage page,
        string searchTerm,
        MatchRules rules,
        bool useRegex = false,
        SearchCoverage? coverage = null)
    {
        var pageIndex = page.PageNumber - 1;
        var matches = new List<SearchMatch>();

        try
        {
            // #1485: the page's text, walked once and kept. Letters are bounded
            // to a few pages, so searching through them re-walked every evicted
            // page on every search.
            // Same shape the document index holds, so both searches run one
            // matching code path.
            var stored = PageTextStore.Get(page);

            if (useRegex)
            {
                matches.AddRange(SearchWithRegex(searchTerm, stored, pageIndex, rules));
            }
            else
            {
                matches.AddRange(SearchText(stored, searchTerm, pageIndex, rules));
            }

            // Annotation text (sticky-note bodies, free-text callouts,
            // filled form-field values) lives outside the page content
            // stream and is not in the page's text.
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
                    || a.RawDictionary.GetOptional("V") is Excise.Objects.Primitives.PdfString { Value.Length: > 0 })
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
                foreach (var m in MatchTextInBox(
                    contents!, annot.Rect, pageIndex, "annotation",
                    searchTerm, rules, useRegex))
                    yield return m;
            }

            // /V — current value of a form widget. Pull a string out of
            // the raw dict (annot.V isn't exposed on PdfAnnotation since
            // it's field-level, but the underlying RawDictionary keeps it).
            var vObj = annot.RawDictionary.GetOptional("V");
            if (vObj is Excise.Objects.Primitives.PdfString vStr)
            {
                if (!string.IsNullOrEmpty(vStr.Value))
                {
                    foreach (var m in MatchTextInBox(
                        vStr.Value, annot.Rect, pageIndex, "form value",
                        searchTerm, rules, useRegex))
                        yield return m;
                }
            }
        }
    }

    /// <summary>
    /// Add the matches in text typed onto the pages and not saved, each after the other matches of its page.
    /// </summary>
    public void AddTypedText(
        List<SearchMatch> matches, IReadOnlyList<PdfTypewriterTextOperation> typedText, DocumentSearchQuery query)
    {
        if (string.IsNullOrWhiteSpace(query.Text))
            return;
        foreach (var box in typedText)
        {
            var pageIndex = box.PageNumber - 1;
            var found = MatchTextInBox(
                box.Text, box.Bounds, pageIndex, "typed text", query.Text, query.Rules, query.UseRegex).ToList();
            var next = matches.FindIndex(match => match.PageIndex > pageIndex);
            matches.InsertRange(next < 0 ? matches.Count : next, found);
        }
    }

    /// <summary>
    /// Apply the same matching mode (substring / whole-word / regex)
    /// the page-content path uses, but on a single annotation-text
    /// blob, or on a box of typed text. Each match emits a SearchMatch positioned at the
    /// annotation's or the box's rect (caller doesn't have per-character positions
    /// in this text source).
    /// </summary>
    private IEnumerable<SearchMatch> MatchTextInBox(
        string text,
        PdfRectangle rect,
        int pageIndex,
        string source,
        string searchTerm,
        MatchRules rules,
        bool useRegex)
    {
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
                yield return BuildMatchInBox(rect, pageIndex, match.Value, text, match.Index, match.Length, source);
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
            yield return BuildMatchInBox(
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
        ex is not RegexMatchTimeoutException && Excise.Objects.ExceptionPolicy.IsRecoverable(ex);

    /// <summary>
    /// The caller's substring needle in the matching space, exactly as redaction
    /// reads it (<c>Fold(term).Trim()</c>, #942): search must show what redaction
    /// would remove, so a trailing space does not hide a hit. A needle that folds
    /// to nothing (a lone zero-width space) is empty and matches nothing; an empty
    /// needle would otherwise never advance the page scan (#1848).
    /// </summary>
    private static string NormalizeNeedle(string searchTerm) =>
        MatchingNormalization.Fold(searchTerm).Trim();

    private static SearchMatch BuildMatchInBox(
        PdfRectangle rect,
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
            // Position: the annotation's /Rect or the typed box (PDF Y-up). Normalize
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
    private IEnumerable<SearchMatch> SearchWithRegex(
        string pattern, PageTextStore.PageText page, int pageIndex, MatchRules rules)
    {
        try
        {
            // Arabic can be stored as shaped presentation forms (#632), Latin
            // text as ligature code points (#722), and accents in either
            // canonical spelling (#724) while the user types plain/precomposed
            // letters; both sides are folded into the canonical matching space.
            var options = rules.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase;
            var regex = new Regex(MatchingNormalization.Fold(pattern), options, RegexTimeout);
            return page.Find?.FindPattern(regex).ConvertAll(found => ShownMatch(found, pageIndex)) ?? [];
        }
        catch (Exception ex) when (IsSearchFailure(ex))
        {
            _logger.LogError(ex, "Invalid regex pattern: {Pattern}", pattern);
            return [];
        }
    }

    /// <summary>
    /// The matches of a term in the page's text: the ones redaction would remove, found by the same search
    /// (<see cref="SearchablePage"/>).
    /// </summary>
    private static IEnumerable<SearchMatch> SearchText(
        PageTextStore.PageText page, string searchTerm, int pageIndex, MatchRules rules) =>
        page.Find?.Find(new TermQuery(searchTerm, rules)).ConvertAll(found => ShownMatch(found, pageIndex)) ?? [];

    private static SearchMatch ShownMatch(PageFindMatch found, int pageIndex)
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
    }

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
