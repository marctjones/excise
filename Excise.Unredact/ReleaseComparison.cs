using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Unredact;

/// <summary>What a file shows at the place where another release of it has text.</summary>
internal enum HiddenPlace
{
    /// <summary>A redaction mark lies over the place.</summary>
    Mark,

    /// <summary>A hole in a line of text, or a label such as "(b)(6)", stands where the text was.</summary>
    Gap,

    /// <summary>The place is empty, and nothing shows that anything was removed there.</summary>
    Blank,
}

/// <summary>Text that another release of a document has where this one shows a mark, a gap or nothing.</summary>
/// <param name="PageNumber">1-based page of the file that hides the text.</param>
/// <param name="Rect">Where the text belongs on that page.</param>
/// <param name="Text">The text as the other release has it, one line at most.</param>
/// <param name="OtherPageNumber">1-based page of the other release.</param>
/// <param name="Place">What the file shows there instead.</param>
/// <param name="Doubts">Why this may not be the text that was removed. Empty when it was read for certain.</param>
internal sealed record OtherReleaseText(
    int PageNumber, PdfRectangle Rect, string Text, int OtherPageNumber, HiddenPlace Place, IReadOnlyList<string> Doubts)
{
    public bool IsRead => Doubts.Count == 0;
}

/// <summary>A page that has no counterpart to compare it with, and why.</summary>
internal sealed record UncomparedPage(int PageNumber, string Reason);

/// <summary>
/// Compares two releases of one document that were redacted differently, and finds the text that one of them hides and
/// the other still has.
/// </summary>
/// <remarks>
/// <para>Pages are compared by position: a letter that both have in the same place is the same letter. The page
/// may be shifted or have another size. Pages that are laid out differently are compared by the order of their words, which
/// gives guesses only (<see cref="ReleaseWordOrder"/>), and so does the searchable text of scans
/// (<see cref="ReleaseScan"/>). Pages that are only a picture are reported as not compared.</para>
/// <para>Two filled-in copies of one form also agree almost everywhere, and the name in the one is not the name that was
/// blacked out in the other. They give themselves away by other places where both show different text, so a single such
/// place on a page turns its findings into guesses.</para>
/// </remarks>
internal sealed record ReleaseComparison(
    IReadOnlyList<OtherReleaseText> Findings, int PagesCompared, IReadOnlyList<UncomparedPage> NotCompared)
{
    /// <summary>The channel name of these findings in a <see cref="RecoveryReport"/>.</summary>
    public const string Channel = "other-release";

    /// <summary>Of all words compared, the share that may differ before every page counts as doubtful.</summary>
    private const double MostDifferentWords = 0.005;

    /// <summary>Finds what <paramref name="document"/> hides and <paramref name="other"/> has.</summary>
    public static ReleaseComparison Compare(
        PdfDocument document, PdfDocument other, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(other);

        var pages = new List<(int Number, ReleasePageComparison Comparison)>();
        var notCompared = new List<UncomparedPage>();
        foreach (var (pageNumber, otherNumber) in ReleasePagePairs.Find(document, other, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (otherNumber is not { } counterpart)
            {
                notCompared.Add(new UncomparedPage(pageNumber, "no page of the other file has the same text"));
                continue;
            }

            try
            {
                var page = ReleasePageComparison.Compare(document, pageNumber, other, counterpart);
                pages.Add((pageNumber, page));
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                notCompared.Add(new UncomparedPage(pageNumber, "the page could not be read"));
            }
        }

        // Two files of one court have the same header, so a page that has only that needs another page to vouch for the file.
        var isSameDocument = pages.Any(page => page.Comparison is { NotCompared: null, IsPlacedByMargin: false });
        var compared = new List<ReleasePageComparison>();
        foreach (var (number, page) in pages)
        {
            var isVouchedFor = isSameDocument || !page.IsPlacedByMargin;
            var reason = page.NotCompared ?? (isVouchedFor ? null : "only the header and footer of the two pages match");
            if (reason != null) notCompared.Add(new UncomparedPage(number, reason));
            if (reason == null || isVouchedFor && page.Findings.Count > 0) compared.Add(page);
        }
        notCompared.Sort((a, b) => a.PageNumber.CompareTo(b.PageNumber));

        var different = compared.Sum(page => page.DifferentWords);
        var words = different + compared.Sum(page => page.SameWords);
        var documentsDiffer = different > words * MostDifferentWords;
        var findings = compared
            .SelectMany(page => page.Findings.Select(finding =>
                page.DifferentWords > 0 ? Doubted(finding, "the two pages also differ in other places")
                : documentsDiffer ? Doubted(finding, "the two files also differ on other pages")
                : finding))
            .ToList();
        return new ReleaseComparison(findings, compared.Count(page => page.NotCompared == null), notCompared);
    }

    /// <summary>Puts the findings into the report on the document that hides the text.</summary>
    public void AddTo(RecoveryReportBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ChannelRan(Channel);
        if (NotCompared.Count > 0)
            builder.ChannelSkipped(Channel + " (partial)", $"{NotCompared.Count} page(s) could not be compared");

        var gaps = 0;
        foreach (var finding in Findings)
        {
            if (finding.Place == HiddenPlace.Gap)
                builder.AddMarks([new RedactionMark(
                    $"p{finding.PageNumber}g{++gaps}", finding.PageNumber, finding.Rect, RedactionMarkKind.EmptiedRegion,
                    "gap where the other release has text")]);

            var source = $"page {finding.OtherPageNumber} of the other release";
            var location = new RecoveryLocation(finding.PageNumber, finding.Rect, "glyph boxes in the other release");
            builder.AddFinding(finding.IsRead
                ? RecoveredFinding.Certain(Channel, source, finding.Text, location)
                : RecoveredFinding.Candidate(
                    Channel, $"{source}; {string.Join("; ", finding.Doubts)}", [finding.Text], 0, location));
        }
    }

    private static OtherReleaseText Doubted(OtherReleaseText finding, string doubt) =>
        finding with { Doubts = [doubt, .. finding.Doubts] };
}
