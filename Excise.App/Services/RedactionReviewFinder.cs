using System.Globalization;
using System.Text;
using Excise.App.Models;
using Excise.Core.Document;
using Excise.Core.Editing;
using Excise.Core.Redaction;
using Excise.Core.Text;
using Excise.Redaction;

namespace Excise.App.Services;

/// <summary>What a review of a term lists (#2568).</summary>
/// <param name="Matches">The matches that can be marked.</param>
/// <param name="Notes">What to check by eye.</param>
/// <param name="Mentions">Where the term is besides the pages.</param>
internal sealed record RedactionReview(
    IReadOnlyList<FoundTextMatch> Matches, IReadOnlyList<ReviewNote> Notes, CarrierMentions Mentions);

/// <summary>Finds what redacting a term would remove, and what it would not reach (#2568). Runs on a worker.</summary>
internal static class RedactionReviewFinder
{
    /// <param name="documentBytes">The open document as edited: a snapshot, so later edits cannot disturb the search.</param>
    public static RedactionReview Find(
        byte[] documentBytes,
        SearchTerm term,
        RedactionOptions profile,
        IReadOnlyList<PdfTypewriterTextOperation> typedText,
        Action<int, int>? progress,
        CancellationToken cancellationToken)
    {
        using var document = PdfDocument.Open(documentBytes);
        var options = term.Options(profile);
        var found = document.FindTextMatches(term.Text, options, progress, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var pictures = ImageTextCoverage.PagesThatMayHoldImageText(document, cancellationToken);
        return new RedactionReview(
            found.Matches, Notes(found, pictures, term, options, typedText), CarrierMentions.Find(document, term.Text, options));
    }

    /// <summary>The matches on one page, to mark a single search result.</summary>
    public static IReadOnlyList<FoundTextMatch> FindOnPage(
        byte[] documentBytes, SearchTerm term, RedactionOptions profile, int pageNumber)
    {
        using var document = PdfDocument.Open(documentBytes);
        return document.FindTextMatches(term.Text, term.Options(profile), onlyPage: pageNumber).Matches;
    }

    private static List<ReviewNote> Notes(
        TextMatchFindings found, IReadOnlyList<int> pictures, SearchTerm term, RedactionOptions options,
        IReadOnlyList<PdfTypewriterTextOperation> typedText)
    {
        var notes = new List<ReviewNote>();
        foreach (var candidate in found.HyphenatedCandidates)
            notes.Add(new ReviewNote($"Page {candidate.PageNumber}: {candidate} may be one word split across lines.", [candidate.PageNumber]));
        foreach (var candidate in found.WordWrapCandidates)
            notes.Add(new ReviewNote($"Page {candidate.PageNumber}: {candidate} may be one phrase split across lines.", [candidate.PageNumber]));
        foreach (var page in found.UnreadPages)
            notes.Add(new ReviewNote($"Page {page.PageNumber}: {page.Reason}.", [page.PageNumber]));
        foreach (var typed in typedText)
            if (TermMatch.Holds(typed.Text, [term.Text], options.CaseSensitive, options.WholeWord, options.Separators))
                notes.Add(new ReviewNote(
                    $"Page {typed.PageNumber}: text you added holds it, and redaction does not remove added text. Edit or delete that text.",
                    [typed.PageNumber], PdfPageRect.FromContentPoints(typed.PageNumber, typed.Bounds)));
        if (pictures.Count > 0)
            notes.Add(new ReviewNote(
                $"{(pictures.Count == 1 ? "Page" : "Pages")} {PageList(pictures)} {(pictures.Count == 1 ? "has" : "have")} pictures. Text inside pictures is not searched.",
                pictures));
        return notes;
    }

    /// <summary>"1, 3–5, 9" for ascending page numbers.</summary>
    internal static string PageList(IReadOnlyList<int> pages)
    {
        var text = new StringBuilder();
        for (var i = 0; i < pages.Count; i++)
        {
            var from = i;
            while (i + 1 < pages.Count && pages[i + 1] == pages[i] + 1) i++;
            if (text.Length > 0) text.Append(", ");
            text.Append(CultureInfo.CurrentCulture, $"{pages[from]}");
            if (i > from) text.Append(i == from + 1 ? ", " : "–").Append(CultureInfo.CurrentCulture, $"{pages[i]}");
        }
        return text.ToString();
    }
}
