using System.Linq;
using System.Text.RegularExpressions;
using Excise.Objects.Localization;

namespace Excise.Redaction.CopyCheck;

/// <summary>
/// The terms a redacted-copy pass scrubs and later verifies: captured area
/// text, requested terms, reviewed terms, and the source-repair notes.
/// </summary>
internal static class RedactedCopyTermSetup
{
    /// <summary><see cref="RedactedCopySafetyPolicy.SourceRepairedNotePrefix"/></summary>
    internal const string SourceRepairedNotePrefix = "SOURCE REPAIRED ON OPEN: ";

    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    internal static void Collect(RedactedCopySafetyWork work)
    {
        var request = work.Request;
        work.CapturedTerms = CleanTerms(request.RedactionAreas.Select(area => area.CapturedText));
        work.RequestedTerms = CleanTerms(request.RequestedTerms);
        work.Terms = work.CapturedTerms.Concat(work.RequestedTerms).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // #2567: these were redacted, and are verified, one by one under their own options.
        work.ReviewedTerms = CleanTerms(request.Reviewed?.Terms.Select(t => t.Term) ?? []);
        work.AllTerms = work.Terms.Concat(work.ReviewedTerms).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // #2246: an area mark's captured text has the spaces of the selection's
        // word breaks, so a tracked word reads 'K E S T R E L' while the carriers
        // spell it 'KESTREL'. Carriers are scrubbed for it with separators left
        // out; a term the user typed keeps the user's separator rule.
        work.TermGroups =
        [
            (Terms: work.CapturedTerms, Rules: work.TermRules.IgnoringSeparators()),
            (Terms: work.RequestedTerms, Rules: work.TermRules),
        ];
        work.TermGroups = work.TermGroups.Where(group => group.Terms.Length > 0).ToArray();

        if (request.SkippedRedactionAreaCount > 0)
        {
            work.Warnings.Add(
                MessageText.Format(Messages.RedactionAreaSWereSkippedBecause, request.SkippedRedactionAreaCount));
        }

        // #2276: a file repaired on open is redacted as the parser reconstructed it.
        // What the damage cut off or overwrote was never read, so it was never
        // checked; say so rather than let the copy pass as a plain success.
        foreach (var loadWarning in request.SourceLoadWarnings ?? work.Document.LoadWarnings)
            work.Warnings.Add(MessageText.Format(Messages.TheRedactionCoversOnlyWhatThe, SourceRepairedNotePrefix, loadWarning));
    }

    internal static string[] CleanTerms(IEnumerable<string?> raw) => raw
        .Where(term => !string.IsNullOrWhiteSpace(term))
        .Select(term => NormalizeForSearch(term!))
        .Where(term => !string.IsNullOrWhiteSpace(term))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static string NormalizeForSearch(string value) =>
        Whitespace.Replace(value.Trim(), " ");
}
