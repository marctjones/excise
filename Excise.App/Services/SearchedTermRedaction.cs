using Excise.App.Models;
using Excise.Core.Document;
using Excise.Core.Editing;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Text;
using Excise.Redaction;

namespace Excise.App.Services;

/// <summary>
/// Applies the marks made from searches (#2569): each search's term once, with the rules it was found by. Only what
/// is marked goes. The matches are found again, and one that no mark stands for is kept, whether it was unticked,
/// its mark was removed, or it was not there when the user looked. The report counts it as left.
/// </summary>
internal sealed class SearchedTermRedaction
{
    private readonly PdfDocument _document;
    private readonly Dictionary<SearchTerm, List<int>> _notFound;
    private readonly List<SearchTerm> _terms;
    private readonly RedactionOptions _redaction;
    private readonly List<TypedPage> _typed = [];
    private readonly List<PdfPageRect> _marked;

    private SearchedTermRedaction(
        PdfDocument document, List<SearchTerm> terms, Dictionary<SearchTerm, List<int>> notFound,
        List<PdfPageRect> marked, ReviewedRedaction? reviewed, RedactionOptions redaction) =>
        (_document, _terms, _notFound, _marked, Reviewed, _redaction) =
            (document, terms, notFound, marked, reviewed, redaction);

    /// <summary>What is redacted; null when no mark's match was found any more.</summary>
    public ReviewedRedaction? Reviewed { get; }

    /// <summary>Find what <paramref name="marks"/> stand for, before anything changes. Their pages all exist.</summary>
    public static SearchedTermRedaction Find(
        PdfDocument document, IReadOnlyList<RedactionAreaTransaction> marks, RedactionOptions redaction)
    {
        var terms = new List<SearchTerm>();
        var reviewed = new List<ReviewedTerm>();
        var notFound = new Dictionary<SearchTerm, List<int>>();
        var marked = new List<PdfPageRect>();
        foreach (var group in marks.GroupBy(m => m.Match!.Term))
        {
            var options = group.Key.Options(redaction);
            var byPage = group.ToLookup(m => m.PageNumber);
            var hit = new HashSet<RedactionAreaTransaction>(ReferenceEqualityComparer.Instance);
            var keep = new List<FoundTextMatch>();
            foreach (var match in document.FindTextMatches(group.Key.Text, options).Matches)
            {
                // Text drawn twice in one place is one mark to the user, so every mark there counts.
                var over = byPage[match.PageNumber].Where(m => m.Match!.IsSameAs(match.Boxes, match.Place)).ToList();
                if (over.Count == 0) keep.Add(match);
                else marked.AddRange(match.Boxes.Select(box => PdfPageRect.FromContentPoints(match.PageNumber, box)));
                hit.UnionWith(over);
            }
            notFound[group.Key] = group.Where(m => !hit.Contains(m)).Select(m => m.PageNumber).ToList();
            terms.Add(group.Key);
            // With none of its marks found, redacting the term would only cut what the user did not mark.
            if (hit.Count > 0) reviewed.Add(new ReviewedTerm(group.Key.Text, options, keep));
        }

        return new SearchedTermRedaction(
            document, terms, notFound, marked,
            reviewed.Count > 0 ? ReviewedRedaction.Prepare(document, reviewed) : null, redaction);
    }

    /// <summary>
    /// The marked matches that one of <paramref name="areas"/> touches, as areas themselves. Where gaps close to
    /// nothing, also those beside one: the word before the area would run into the match, which is then no longer
    /// found as a word.
    /// </summary>
    public IEnumerable<PdfPageRect> MarkedUnder(IReadOnlyList<PdfPageRect> areas) =>
        _marked.Where(box => areas.Any(area => area.PageNumber == box.PageNumber && Touches(area, box)));

    private bool Touches(PdfPageRect area, PdfPageRect box)
    {
        var page = _document.GetPage(box.PageNumber);
        var match = PdfCoordinateMapper.ToContentPoints(page, box).ToPdfRectangle().Normalize();
        if (_redaction.Width == WidthPolicy.CloseGap)
        {
            // The match's line height is about an em, more than a space, whichever way the line runs.
            var reach = Math.Min(match.Width, match.Height);
            match = match.Width >= match.Height
                ? new PdfRectangle(match.Left - reach, match.Bottom, match.Right + reach, match.Top)
                : new PdfRectangle(match.Left, match.Bottom - reach, match.Right, match.Top + reach);
        }
        return PdfCoordinateMapper.ToContentPoints(page, area).ToPdfRectangle().Normalize().IntersectsWith(match);
    }

    /// <summary>Redact each term once.</summary>
    /// <param name="areasRedacted">The areas redacted since <see cref="Find"/>.</param>
    public void Redact(IReadOnlyCollection<PdfPageRect> areasRedacted)
    {
        if (areasRedacted.Count > 0)
            Reviewed?.FollowAreas(
                areasRedacted.ToLookup(
                    a => a.PageNumber,
                    a => PdfCoordinateMapper.ToContentPoints(_document.GetPage(a.PageNumber), a).ToPdfRectangle()),
                _redaction.Strategy);
        Reviewed?.Apply();
    }

    private sealed record TypedPage(SearchTerm Term, int PageNumber, int Before)
    {
        public int Added { get; set; }
    }

    /// <summary>Typed text is drawn after the redaction, so it can bring a term back. Count what is there without it.</summary>
    public void BeforeTypedText(IReadOnlyList<PdfTypewriterTextOperation> operations)
    {
        foreach (var term in _terms)
        {
            var options = term.Options(_redaction);
            foreach (var page in operations
                .Where(o => o.IsPending && o.HasText
                    && TermMatch.Holds(o.Text, [term.Text], options.CaseSensitive, options.WholeWord, options.Separators))
                .Select(o => o.PageNumber).Distinct().Order())
                _typed.Add(new TypedPage(term, page, Count(term, page)));
        }
    }

    public void AfterTypedText()
    {
        foreach (var typed in _typed)
            typed.Added = Math.Max(0, Count(typed.Term, typed.PageNumber) - typed.Before);
    }

    private int Count(SearchTerm term, int page) =>
        _document.FindTextMatches(term.Text, term.Options(_redaction), onlyPage: page).Matches.Count;

    /// <summary>
    /// The report with what only this knows: marks whose match was not found count as not removed, and typed text
    /// that holds a term is named instead of being counted as a removal that failed.
    /// </summary>
    public RedactedCopySafetyReport Complete(RedactedCopySafetyReport report, IReadOnlyCollection<int>? pagesGoingOut)
    {
        var warnings = report.Warnings.ToList();
        var outcomes = new List<ReviewedTermOutcome>();
        var next = 0;
        foreach (var term in _terms)
        {
            // Outcomes are in the order the terms went in; none came back when the check itself failed.
            var wasRedacted = Reviewed != null && next < Reviewed.Terms.Count && Reviewed.Terms[next].Term == term.Text
                && Reviewed.Terms[next].Options == term.Options(_redaction);
            var outcome = wasRedacted && next < report.ReviewedTerms.Count ? report.ReviewedTerms[next] : null;
            if (wasRedacted) next++;

            var missing = _notFound[term];
            if (missing.Count > 0)
                warnings.Add($"{missing.Count} marked {(missing.Count == 1 ? "match" : "matches")} of “{term.Text}”, on " +
                    $"{Pages(missing)}, {(missing.Count == 1 ? "was" : "were")} not found where marked and not removed.");
            foreach (var page in _typed.Where(t => t.Term == term))
                warnings.Add($"Text you added on page {page.PageNumber} holds “{term.Text}”. Redaction does not remove added text.");
            if (outcome == null) continue;

            var failed = outcome.FailedPages.ToList();
            foreach (var page in _typed.Where(t => t.Term == term))
                for (var i = 0; i < page.Added; i++) failed.Remove(page.PageNumber);
            outcomes.Add(outcome with
            {
                Marked = outcome.Marked + missing.Count,
                FailedPages = failed.Concat(missing).Order().ToList(),
                LeftPages = pagesGoingOut == null
                    ? outcome.LeftPages
                    : outcome.LeftPages.Where(p => pagesGoingOut.Contains(p - 1)).ToList(),
            });
        }

        return report with
        {
            Warnings = warnings,
            ReviewedTerms = outcomes,
            ReviewNotes = Notes(pagesGoingOut),
        };
    }

    private List<string> Notes(IReadOnlyCollection<int>? pagesGoingOut)
    {
        var notes = new List<string>();
        var pictures = ImageTextCoverage.PagesThatMayHoldImageText(_document)
            .Where(p => pagesGoingOut == null || pagesGoingOut.Contains(p - 1)).ToList();
        if (pictures.Count > 0)
            notes.Add($"Text inside pictures was not searched. {Capital(Pages(pictures))} {(pictures.Count == 1 ? "has" : "have")} pictures.");
        // #1715: with the spacing kept, the gap is as wide as what was in it. The other settings close it, or
        // leave a gap that is not as wide as the text was.
        if (!_redaction.CloseWidth)
            notes.Add("The spacing of the lines was kept, so the size of a gap can hint at how long the removed text was.");
        else if (_redaction.Width == WidthPolicy.QuantizeGap)
            notes.Add("Gaps were rounded up, so the size of one can still hint roughly at how long the removed text was.");
        return notes;
    }

    /// <summary>"page 4" or "pages 4 and 9"; a page with several matches is named once.</summary>
    internal static string Pages(IEnumerable<int> pages)
    {
        var distinct = pages.Distinct().Order().ToList();
        return $"{(distinct.Count == 1 ? "page" : "pages")} {RedactionReviewFinder.PageList(distinct)}";
    }

    private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}
