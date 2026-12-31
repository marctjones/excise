using Excise.Content.Text;
using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects.Primitives;
using Excise.Redaction.Carriers;

namespace Excise.Redaction;

/// <summary>
/// The report rows that a redaction by term, a redaction by area and the check of the finished copy share:
/// what went with the redacted text, and what was left because it could not be read or rewritten.
/// </summary>
internal static class ReportRows
{
    /// <summary>#1753/#1905: the report row for the decorations sized to a redacted word that went with it.</summary>
    internal static RedactedFeatureRemoval DecorationRemovalRow(int count) => new(
        "underline, box or highlight sized to a redacted word", count,
        "left in place it would state the removed word's width, beside a closed gap or around "
        + "or on top of the covering box");

    /// <summary>
    /// #2045/#1753: the structure-tree items the redaction's own annotation
    /// removal cut since the ledger read <paramref name="cutBefore"/> and
    /// <paramref name="refusalsBefore"/>, added to the profile's row of the same
    /// name (one row, whichever pass cut), and every annotation still reachable
    /// after the cut, as a refused carrier.
    /// </summary>
    internal static void AddAnnotationCutRows(
        PdfDocument document, int cutBefore, int refusalsBefore,
        List<RedactedFeatureRemoval> removals, ICollection<CarrierResult> carriers)
    {
        var ledger = document.RedactionLedger;
        foreach (var refusal in ledger.AnnotationCutRefusals.Skip(refusalsBefore))
            carriers.Add(refusal);
        var cut = ledger.AnnotationStructureItemsCut - cutBefore;
        if (cut <= 0) return;
        var index = removals.FindIndex(r => r.Feature == StructureTreeObjectCut.CutItemsRow);
        if (index >= 0)
            removals[index] = removals[index] with { Count = removals[index].Count + cut };
        else
            removals.Add(new RedactedFeatureRemoval(StructureTreeObjectCut.CutItemsRow, cut,
                "an /OBJR that named an annotation the redaction removed, and would have kept it and its text in the file"));
    }

    /// <summary>
    /// #1863: one "not scrubbed" row per form a page draws that excise could
    /// not decode, naming the pages. None of its text reached a letter, so
    /// nothing in it was matched or removed; the form is kept and reported,
    /// never skipped in silence (CLAUDE.md rules 5 and 6).
    /// </summary>
    internal static IEnumerable<CarrierResult> UndecodableFormResults(
        IEnumerable<(PdfStream Form, int Page)> drawn) =>
        drawn.GroupBy(d => d.Form, d => d.Page)
            .Select(g => new CarrierResult(
                $"form XObject {g.Key.ObjectNumber ?? 0} {g.Key.GenerationNumber ?? 0} R on page(s) " +
                string.Join(", ", g.Distinct()),
                false,
                !g.Key.IsFiltered || g.Key.TryEnsureDecoded()
                ? "the pages draw it too often to read every copy, so not all of the text it draws was examined"
                : $"its /Filter {string.Join(" ", g.Key.Filters.Select(f => "/" + f))} could not be decoded" +
                (g.Key.DecodeFailureReason is { } why ? $" ({why})" : "") +
                ", so the text it draws was not examined and was left in place"));

    /// <summary>
    /// One "not scrubbed" row per tiling-pattern cell, soft-mask group or
    /// Type3 glyph procedure a page draws that itself draws text. Extraction
    /// does not make that text page letters, so the glyph pass can neither
    /// match nor remove it, and the saved file keeps it. Reported, never left
    /// behind in silence (CLAUDE.md rules 5 and 6).
    /// </summary>
    /// <param name="drawn">The carriers and the pages that draw them.</param>
    /// <param name="query">A term redaction's term and rules: only carriers whose text contains it
    /// (or could not be read) are reported. Null for an area redaction, which
    /// has no term and does not map the carrier's text to page space, so every
    /// carrier with text on the page is reported.</param>
    /// <param name="reachable">Objects the saved file still holds; a carrier
    /// the redaction removed is not reported. Null keeps every row.</param>
    internal static IEnumerable<CarrierResult> NestedTextCarrierResults(
        IEnumerable<(NestedTextCarrier Carrier, int Page)> drawn,
        TermQuery? query, ISet<int>? reachable,
        Func<NestedTextCarrier, int, bool>? rewrite = null)
    {
        bool Holds(NestedTextCarrier c)
        {
            if (c.Text == null || query is not var (term, rules)) return true;
            var comparison = rules.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            // Over-report rather than miss: the carrier's spacing is not the page's.
            return c.Text.Contains(term, comparison) ||
                   RemoveWhitespace(c.Text).Contains(RemoveWhitespace(term), comparison) ||
                   TermMatch.Holds(c.Text, [term], rules.InsideWords());
        }

        return drawn
            .Where(d => Holds(d.Carrier))
            .Where(d => reachable == null || d.Carrier.Stream.ObjectNumber is not { } n || reachable.Contains(n))
            .GroupBy(d => d.Carrier.Stream, d => d)
            .Select(g =>
            {
                var c = g.First().Carrier;
                var label = $"text inside {c.Kind} {c.Stream.ObjectNumber ?? 0} {c.Stream.GenerationNumber ?? 0} R on page(s) " +
                    string.Join(", ", g.Select(d => d.Page).Distinct().OrderBy(p => p));
                if (c.Text != null && rewrite != null && rewrite(c, g.Min(d => d.Page)))
                    return new CarrierResult(label, true, null);
                var what = c.Text == null
                    ? $"{c.Unread ?? "it could not be read"}, so the text it may draw was not examined"
                    : query == null
                        ? "excise does not read or rewrite text drawn inside it, and the text it draws may lie in the redacted area"
                        : "it draws text containing the term, and excise could not rewrite its stream without it";
                return new CarrierResult(label, false, what + "; it was left in place and the saved file keeps it");
            })
            .ToList();

        static string RemoveWhitespace(string s) => new(s.Where(ch => !char.IsWhiteSpace(ch)).ToArray());
    }

    /// <summary>The report row for the drawings an area redaction took out.</summary>
    internal static RedactedFeatureRemoval DrawingRemovalRow(int count) => new(
        "line, shape or shading under a redaction", count,
        "removed, or cut at the edge of the area where it reached beyond it");

    /// <summary>One row for each place of <paramref name="document"/> that may hold text and can't be read.</summary>
    internal static IEnumerable<CarrierResult> UnreadRows(PdfDocument document) =>
        WholeFileCheck.Find(document, [], document.RedactionLedger.Kept is { } kept ? kept.Holds : null, isSavedFile: false).Unread
            .Select(place => new CarrierResult(place.Describe(), false, Messages.WholeFilePlaceUnread));
}
