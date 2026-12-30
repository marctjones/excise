using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Excise.Core.Xfa;

namespace Excise.Core.Redaction;

/// <summary>
/// What a redaction did NOT examine, so the caller can say so.
/// </summary>
/// <remarks>
/// <para>
/// Redaction has carriers it cannot match precisely. An AREA redaction knows a
/// rectangle, not a term, so it cannot ask "does this bookmark mention what I
/// removed?" — and deriving terms from the box to find out actively corrupts
/// the document (a box over ordinary prose yields <c>you got time file</c>,
/// turning <c>Younger</c> into <c>Ynger</c>). A TEXT redaction knows a term but
/// skips carriers when it is shorter than
/// <c>PdfDocumentSanitizer</c>'s three-character floor.
/// </para>
/// <para>
/// <b>The decided policy is to surface these, not guess</b> (#916, #905).
/// Silently stripping them destroys a document's navigation and every unrelated
/// comment because of a redaction on one page; silently skipping them lets
/// excise report success while a bookmark titled after the redacted content is
/// visible in the sidebar without the page being opened. Both silent options
/// fail the same way — the user cannot tell what happened.
/// </para>
/// <para>
/// This type therefore reports POSSIBILITY, not leakage. It does not and cannot
/// know whether a surviving bookmark relates to the redacted content; saying it
/// does would be the guess this exists to avoid. Word the output accordingly.
/// </para>
/// </remarks>
internal sealed record RedactionCarrierAudit(
    int OutlineTitleCount,
    int AnnotationsWithTextCount,
    int UnexaminedXfaPacketCount,
    int PageLabelPrefixCount,
    int NameTreeKeyCount,
    int SignatureCount,
    int OptionalContentStringCount,
    int UnexecutedOperandStringCount,
    IReadOnlyList<string> TermsBelowScrubFloor)
{
    /// <summary>True when anything at all was left unexamined.</summary>
    public bool HasUnexaminedCarriers =>
        OutlineTitleCount > 0 || AnnotationsWithTextCount > 0 ||
        UnexaminedXfaPacketCount > 0 || PageLabelPrefixCount > 0 || NameTreeKeyCount > 0 ||
        SignatureCount > 0 || OptionalContentStringCount > 0 || UnexecutedOperandStringCount > 0 ||
        TermsBelowScrubFloor.Count > 0 || Unread.Count > 0;

    /// <summary>What could not be read, by carrier: neither found nor known to be absent.</summary>
    public IReadOnlyList<(string Carrier, string What)> Unread { get; private init; } = [];

    /// <summary>
    /// Shortest term <c>PdfDocumentSanitizer</c> will act on. Mirrored here
    /// rather than referenced because the sanitizer's copy is private; the
    /// selftest below pins them equal so the two cannot drift.
    /// </summary>
    public const int ScrubFloor = 3;

    /// <summary>
    /// Inspect a document AFTER redaction for carriers the redaction could not
    /// reach, plus any terms that fell below the scrub floor.
    /// </summary>
    /// <param name="document">The redacted document.</param>
    /// <param name="requestedTerms">
    /// Terms the caller asked to redact, if any. Area redaction has none — pass
    /// null or empty and only the positionless carriers are reported.
    /// </param>
    public static RedactionCarrierAudit Inspect(
        PdfDocument document,
        IEnumerable<string>? requestedTerms = null)
        => Inspect(document, requestedTerms, MatchRules.Default);

    /// <summary>
    /// <see cref="Inspect(PdfDocument, IEnumerable{string})"/> under the rules
    /// the redaction's scrub used, so a carrier still holding a spelling the scrub
    /// matches but did not cut (a ReportOnly carrier) is reported.
    /// </summary>
    internal static RedactionCarrierAudit Inspect(
        PdfDocument document,
        IEnumerable<string>? requestedTerms,
        MatchRules scrubRules,
        KeptCarriers? kept = null)   // #2567: comments and fields left on purpose are no finding
    {
        ArgumentNullException.ThrowIfNull(document);

        var normalizedTerms = (requestedTerms ?? Array.Empty<string>())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var shortTerms = normalizedTerms
            .Where(t => !string.IsNullOrWhiteSpace(t) && t.Trim().Length < ScrubFloor)
            .ToList();
        var actionableTerms = normalizedTerms
            .Where(t => t.Length >= ScrubFloor)
            .ToList();

        // With no usable term (manual rectangle or a 1-2 character preview),
        // every positionless carrier remains unexamined. With an actionable
        // term, the caller's surgical scrub has examined these carriers; only
        // exact values that still contain the term are findings.
        IReadOnlyList<string>? termsToFind = actionableTerms.Count > 0 ? actionableTerms : null;

        // #2246: what survived, with separators left out, so a spacing difference
        // between the term and the carrier does not read as removed. A term inside
        // a longer word, or in another case, is a finding too.
        var rules = scrubRules.InAnyCase().InsideWords().IgnoringSeparators();

        var unread = new List<(string, string)>();
        return new RedactionCarrierAudit(
            CountOutlineTitles(document, termsToFind, rules, unread),
            CountAnnotationsWithText(document, termsToFind, rules, kept, unread),
            CountUnexaminedXfaPackets(document, termsToFind, rules, unread),
            CountPageLabelPrefixes(document, termsToFind, rules, unread),
            CountNameTreeKeys(document, termsToFind, rules, unread),
            CountSignatures(document, termsToFind, rules, unread),
            CountOptionalContentStrings(document, termsToFind, rules, unread),
            CountUnexecutedOperandStrings(document, termsToFind, rules, unread),
            shortTerms) { Unread = unread };
    }

    /// <summary>
    /// Human-readable lines for a report or dialog. Empty when nothing was left
    /// unexamined, so a caller can append unconditionally.
    /// </summary>
    /// <remarks>
    /// Deliberately phrased as "not examined" rather than "may contain" — the
    /// audit has no evidence either way, and overstating it trains people to
    /// dismiss the warning.
    /// </remarks>
    public IReadOnlyList<string> Describe() => Findings().Select(f => f.Text).ToList();

    /// <summary><see cref="Describe"/>, each line with the carrier it is about.</summary>
    internal IReadOnlyList<(string Carrier, string Text)> Findings()
    {
        var lines = new List<(string, string)>();

        if (OutlineTitleCount > 0)
        {
            lines.Add(("bookmarks",
                $"{OutlineTitleCount} bookmark title(s) were not examined — bookmarks carry no " +
                "position, so excise cannot tell which relate to the redacted content."));
        }

        if (AnnotationsWithTextCount > 0)
        {
            lines.Add(("annotation text",
                $"{AnnotationsWithTextCount} annotation(s) with text were not examined — only " +
                "annotations overlapping a redaction area on the same page are scrubbed."));
        }

        if (UnexaminedXfaPacketCount > 0)
        {
            lines.Add(("XFA form packets",
                $"{UnexaminedXfaPacketCount} XFA form XML packet(s) were not examined — the " +
                "packet was malformed, unsafe to parse, or no captured redaction text was available."));
        }

        if (PageLabelPrefixCount > 0)
        {
            lines.Add(("page labels",
                $"{PageLabelPrefixCount} page-label prefix(es) were not examined — a viewer shows them " +
                "in its page-number box, and they carry no position."));
        }

        if (NameTreeKeyCount > 0)
        {
            lines.Add(("name-tree keys",
                $"{NameTreeKeyCount} name-tree key(s) (named destinations, scripts, templates) were not " +
                "examined — a key is not drawn on any page."));
        }

        if (SignatureCount > 0)
        {
            lines.Add(("signatures",
                $"{SignatureCount} signature dictionar(ies) or certificate(s) were not examined — they name the " +
                "signer and carry no position; the maximum profile removes them."));
        }

        if (OptionalContentStringCount > 0)
        {
            lines.Add(("layer names",
                $"{OptionalContentStringCount} layer name(s) or label(s) were not examined — a viewer shows them " +
                "in its layers panel, and they carry no position."));
        }

        if (UnexecutedOperandStringCount > 0)
        {
            lines.Add(("undrawn values in page content",
                $"{UnexecutedOperandStringCount} value(s) in page content that no operator draws or executes " +
                "(strings, names, comments, unknown keywords) were not examined — " +
                "no viewer shows them, but they are in the file, and they carry no position."));
        }

        foreach (var (carrier, what) in Unread.Distinct())
            lines.Add((carrier, $"{what} could not be read, so excise couldn't check whether the redacted content is there."));

        foreach (var term in TermsBelowScrubFloor)
        {
            lines.Add(("document metadata",
                $"'{Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay(term)}' is shorter than {ScrubFloor} characters, so document metadata was not " +
                "scrubbed for it. Page content was still redacted."));
        }

        return lines;
    }

    private static int CountOutlineTitles(PdfDocument document, IReadOnlyList<string>? terms, MatchRules rules, List<(string, string)> unread)
    {
        try
        {
            return CountTitles(PdfOutlineParser.Parse(document), terms, rules);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // A parse failure is an unexamined carrier, never evidence that the document has no bookmark text.
            unread.Add(("bookmarks", "the bookmarks"));
            return 0;
        }
    }

    private static int CountTitles(
        IReadOnlyList<PdfOutlineItem> items, IReadOnlyList<string>? terms, MatchRules rules)
    {
        var n = 0;
        foreach (var item in items)
        {
            if (!string.IsNullOrWhiteSpace(item.Title) && Matches(item.Title, terms, rules)) n++;
            n += CountTitles(item.Children, terms, rules);
        }
        return n;
    }

    private static int CountAnnotationsWithText(
        PdfDocument document, IReadOnlyList<string>? terms, MatchRules rules, KeptCarriers? kept, List<(string, string)> unread)
    {
        var n = 0;
        for (var p = 1; p <= document.PageCount; p++)
        {
            try
            {
                var page = document.GetPage(p);
                if (page.Dictionary.ResolveArray(document, "Annots") is not { } annotations)
                {
                    continue;
                }

                foreach (var item in annotations)
                {
                    if (document.Resolve(item) is not PdfDictionary annotation) continue;
                    if (kept?.Holds(annotation) == true) continue;
                    // #2661: the same entries the term scrub reads, indirect and rich text included.
                    var damaged = false;
                    if (AnnotationText.Keys.Any(key =>
                        {
                            var text = MarkupText.StringOrStream(document, annotation.GetOptional(key), out var unreadable);
                            damaged |= unreadable;
                            return !string.IsNullOrWhiteSpace(text) && MarkupText.Readings(text).Any(r => Matches(r, terms, rules));
                        }))
                    {
                        n++;
                    }
                    else if (damaged)
                    {
                        unread.Add(("annotation text", $"the text of an annotation on page {p}"));
                    }
                }
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                unread.Add(("annotation text", $"the annotations on page {p}"));
            }
        }
        return n;
    }

    private static int CountPageLabelPrefixes(PdfDocument document, IReadOnlyList<string>? terms, MatchRules rules, List<(string, string)> unread)
    {
        try
        {
            return PdfNumberTree.Enumerate(document, document.Catalog.GetOptional("PageLabels"))
                .Count(pair => document.Resolve(pair.Value) is PdfDictionary label
                               && document.Resolve(label.GetOptional("P") ?? PdfNull.Instance) is PdfString prefix
                               && !string.IsNullOrWhiteSpace(prefix.Value) && Matches(prefix.Value, terms, rules));
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            unread.Add(("page labels", "the page labels"));
            return 0;
        }
    }

    /// <summary>
    /// Keys are identifiers ("page.3", "section.2.1") more often than prose, so
    /// they are counted against a term only: with none there is nothing to find.
    /// </summary>
    private static int CountNameTreeKeys(PdfDocument document, IReadOnlyList<string>? terms, MatchRules rules, List<(string, string)> unread)
    {
        if (terms == null) return 0;
        try
        {
            var keys = new List<string>();
            if (document.Catalog.ResolveDictionary(document, "Names") is { } names)
                foreach (var (_, tree) in names)
                    keys.AddRange(PdfNameTree.Enumerate(document, tree)
                        .Select(pair => document.Resolve(pair.Key)).OfType<PdfString>().Select(key => key.Value));
            if (document.Catalog.ResolveDictionary(document, "Dests") is { } legacy)
                keys.AddRange(legacy.Keys.Select(key => key.Value));
            return keys.Count(key => Matches(key, terms, rules));
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            unread.Add(("name-tree keys", "the name-tree keys"));
            return 0;
        }
    }

    /// <summary>
    /// #1861: every signature dictionary and <c>/DSS</c> when there is no term (an
    /// area redaction over a signature block is the common case); against a term,
    /// each signer string and certificate that still holds it.
    /// </summary>
    private static int CountSignatures(PdfDocument document, IReadOnlyList<string>? terms, MatchRules rules, List<(string, string)> unread)
    {
        try
        {
            var signatures = RedactionFeatureStripper.SignatureDictionaries(document);
            if (terms == null) return signatures.Count + (document.Catalog.GetOptional("DSS") != null ? 1 : 0);
            return signatures.Sum(sig => RedactionFeatureStripper.SignerKeys.Count(
                       key => document.Resolve(sig.GetOptional(key) ?? PdfNull.Instance) is PdfString value
                              && Matches(value.Value, terms, rules)))
                   + RedactionFeatureStripper.CertificateData(document, signatures).Count(
                       bytes => Matches(System.Text.Encoding.UTF8.GetString(bytes), terms, rules)
                                || Matches(System.Text.Encoding.BigEndianUnicode.GetString(bytes), terms, rules));
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            unread.Add(("signatures", "the signatures"));
            return 0;
        }
    }

    /// <summary>
    /// #1862: every layer name and label when there is no term, like outline
    /// titles; against a term, each optional-content string that still holds it.
    /// </summary>
    private static int CountOptionalContentStrings(PdfDocument document, IReadOnlyList<string>? terms, MatchRules rules, List<(string, string)> unread)
    {
        try
        {
            var strings = terms == null
                ? PdfDocumentSanitizer.OptionalContentLabels(document)
                : PdfDocumentSanitizer.OptionalContentStrings(document);
            return strings.Count(s => !string.IsNullOrWhiteSpace(s.Text) && Matches(s.Text, terms, rules));
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            unread.Add(("layer names", "the layer names"));
            return 0;
        }
    }

    /// <summary>
    /// #2256: every non-blank string in a content stream that no operator draws
    /// when there is no term (an area cannot place one); against a term, each
    /// such string that still holds it.
    /// </summary>
    private static int CountUnexecutedOperandStrings(PdfDocument document, IReadOnlyList<string>? terms, MatchRules rules, List<(string, string)> unread)
    {
        try
        {
            var count = 0;
            MarkedContentCarrierScrubber.RewriteEveryContentStream(document, mayHold: null, content =>
            {
                count += UnexecutedOperandScrubber.CountHolding(
                    content, s => !string.IsNullOrWhiteSpace(s) && Matches(s, terms, rules));
                return null;
            }, out var unreadable);
            // A stream it cannot read was not examined either; an area redaction
            // has no term stage to report it.
            if (unreadable > 0)
                unread.Add(("undrawn values in page content", $"{unreadable} content stream(s)"));
            return count;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            unread.Add(("undrawn values in page content", "the undrawn values in page content"));
            return 0;
        }
    }

    private static int CountUnexaminedXfaPackets(
        PdfDocument document,
        IReadOnlyList<string>? terms,
        MatchRules rules, List<(string, string)> unread)
    {
        try
        {
            return XfaXmlCarrier.CountUnexaminedPackets(document, terms, rules);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            unread.Add(("XFA form packets", "the XFA form packets"));
            return 0;
        }
    }

    private static bool Matches(string value, IReadOnlyList<string>? terms, MatchRules rules) =>
        terms == null || TermMatch.Holds(value, terms, rules);
}
