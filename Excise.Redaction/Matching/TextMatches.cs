using System;
using System.Collections.Generic;
using Excise.Content.Text.Search;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Matching;

/// <summary>Where a match of a term lies.</summary>
internal enum TextMatchPlace
{
    /// <summary>Text the page's own content draws.</summary>
    Page,

    /// <summary>A form field's text. The field is one match, however often it holds the term and on however many pages.</summary>
    FormField,

    /// <summary>The text of a comment or another annotation. The annotation is one match.</summary>
    Comment,
}

/// <summary>
/// One match <c>FindTextMatches</c> found (#2567). <paramref name="PageNumber"/> and <paramref name="Order"/> name it: its position among the
/// page's matches, from 0. <paramref name="Boxes"/> has one box per line it covers, in content-stream points.
/// </summary>
/// <param name="PageNumber">The 1-based page.</param>
/// <param name="Order">Its position among the page's matches.</param>
/// <param name="Before">A few words before it.</param>
/// <param name="Text">What the page reads there.</param>
/// <param name="After">A few words after it.</param>
/// <param name="Boxes">One box per line.</param>
/// <param name="Place">Page text, a form field or a comment.</param>
/// <param name="IsHidden">The file holds it and the page does not show it.</param>
internal sealed record FoundTextMatch(
    int PageNumber,
    int Order,
    string Before,
    string Text,
    string After,
    IReadOnlyList<PdfRectangle> Boxes,
    TextMatchPlace Place,
    bool IsHidden);

/// <summary>A page the search could not read, or could read only in part, so it may hold matches nobody saw.</summary>
internal sealed record UnreadPage(int PageNumber, string Reason);

/// <summary>What redacting a term would remove from the pages, found without changing the document (#2567).</summary>
internal sealed record TextMatchFindings(
    string Term,
    IReadOnlyList<FoundTextMatch> Matches,
    IReadOnlyList<HyphenatedTermCandidate> HyphenatedCandidates,
    IReadOnlyList<WordWrapTermCandidate> WordWrapCandidates,
    IReadOnlyList<UnreadPage> UnreadPages);

/// <summary>
/// One term to redact after a review: every match goes except <paramref name="Keep"/>, which
/// <c>FindTextMatches</c> returned for the same term and options.
/// </summary>
internal sealed record ReviewedTerm(string Term, RedactionOptions Options, IReadOnlyList<FoundTextMatch> Keep);

/// <summary>What became of one <see cref="ReviewedTerm"/>, read from the finished document.</summary>
/// <param name="Term">The term.</param>
/// <param name="Report">The engine's report of its removal.</param>
/// <param name="Marked">Matches that were to go.</param>
/// <param name="LeftPages">The page of each match left on purpose.</param>
/// <param name="FailedPages">The page of each match that was to go and is still found.</param>
/// <param name="LostPages">The page of each match that was to stay and is gone.</param>
/// <param name="RestatedCount">Marked-content values that still read the term to other programs.</param>
internal sealed record ReviewedTermOutcome(
    string Term,
    RedactionReport Report,
    int Marked,
    IReadOnlyList<int> LeftPages,
    IReadOnlyList<int> FailedPages,
    IReadOnlyList<int> LostPages,
    int RestatedCount)
{
    /// <summary>Matches that were to go and are no longer found.</summary>
    public int Removed => Math.Max(0, Marked - FailedPages.Count);
}
