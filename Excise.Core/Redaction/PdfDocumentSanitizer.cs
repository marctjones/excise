using Excise.Core.Document;
using Excise.Core.Text;
using Excise.Core.Xfa;

namespace Excise.Core.Redaction;

/// <summary>
/// Removes redacted terms from document-level text carriers (issue #608).
/// </summary>
/// <remarks>
/// Glyph removal is only as strong as the weakest carrier still holding the
/// string. A document routinely restates the text of its own pages in places
/// the content stream knows nothing about:
///
///   /Info          — Title, Author, Subject, Keywords
///   /Metadata      — the XMP packet, which is plain-text XML
///   /AcroForm /XFA — form-template and form-data XML packets
///   /Outlines      — bookmark titles, shown in the reader's sidebar
///   annotation /Contents — comment and markup text
///
/// A redacted name surviving in a bookmark title is visible in the navigation
/// pane without even opening the page. None of these carriers are reachable by
/// text extraction, so a content-stream assertion reports the document clean.
///
/// <para>
/// Scrubbing is <b>surgical</b>: only the offending substring is excised, and
/// unrelated values are left alone. The tempting alternative — deleting /Info,
/// /Metadata and /Outlines wholesale — would satisfy every leak assertion while
/// destroying the document's metadata and navigation. Callers that genuinely
/// want scorched earth should strip those dictionaries explicitly.
/// </para>
/// <para>
/// This is the DOCUMENT-level half of redaction. The PAGE-level half (content
/// stream, annotations, form fields, structure tree) is handled by
/// <c>PdfPageRedactionExtensions.RedactArea</c>.
/// </para>
/// <para>
/// Each carrier family has its own owner. This type keeps the public scrub
/// entry points and orders those owners.
/// </para>
/// </remarks>
public static class PdfDocumentSanitizer
{
    /// <summary>
    /// Shortest term we will act on. Excising one- and two-character fragments
    /// from every metadata string would corrupt unrelated values for no security
    /// benefit.
    /// </summary>
    private const int MinTermLength = 3;

    /// <summary>
    /// Remove every occurrence of <paramref name="terms"/> from the document's
    /// non-page text carriers.
    /// </summary>
    /// <returns>True if any carrier was modified.</returns>
    /// <param name="caseSensitive">
    /// Must match how the CALLER matched page content. #905: RedactText defaults
    /// to case-INsensitive glyph removal while this scrub was hard-coded to
    /// Ordinal, so redacting "smith" cleared the page and left "Smith" sitting in
    /// /Info /Title — the tool reporting success over a document that still names
    /// the person. An under-redaction is the failure that matters here, so the
    /// default is case-INsensitive: over-scrubbing metadata is recoverable, a
    /// surviving name is not.
    /// </param>
    public static bool ScrubTerms(
        PdfDocument document, IEnumerable<string> terms, bool caseSensitive = false)
        => ScrubTerms(document, terms, caseSensitive, RedactionCarriers.All);

    /// <summary>
    /// As <see cref="ScrubTerms(PdfDocument, IEnumerable{string}, bool)"/>, but
    /// scrubbing only the carriers in <paramref name="carriers"/> (#1188).
    /// <see cref="RedactionCarriers.All"/> is the default and the safe choice —
    /// disabling a carrier can leave the term in the document.
    /// </summary>
    public static bool ScrubTerms(
        PdfDocument document, IEnumerable<string> terms, bool caseSensitive,
        RedactionCarriers carriers)
        => ScrubTerms(document, terms, caseSensitive, carriers, CarrierScrubPolicy.Default).Changed;

    /// <summary>
    /// As the other overloads, but with a per-carrier <see cref="CarrierScrubMode"/>
    /// (#1188/#1169) and a per-carrier report of what actually ran.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="CarrierScrubPolicy.Default"/> is <see cref="CarrierScrubMode.Strip"/>
    /// on every carrier, which is byte-for-byte the pre-#1188 behaviour — the
    /// bool-returning overloads above are this method with that policy.
    /// </para>
    /// <para>
    /// ⚠️ The returned rows are the ONLY way a caller can tell a scrubbed
    /// carrier from a <see cref="CarrierScrubMode.ReportOnly"/> one that still
    /// holds the term. Ignoring them turns an opt-in policy into a silent leak.
    /// </para>
    /// </remarks>
    public static CarrierScrubOutcome ScrubTerms(
        PdfDocument document, IEnumerable<string> terms, bool caseSensitive,
        RedactionCarriers carriers, CarrierScrubPolicy policy, bool wholeWord = false)
        // The separator rule every front end defaults to (RedactionOptions.MatchHyphenAsSpace).
        => ScrubTerms(document, terms, caseSensitive, carriers, policy, wholeWord, SeparatorMatching.Default);

    /// <summary>
    /// <see cref="ScrubTerms(PdfDocument, IEnumerable{string}, bool, RedactionCarriers, CarrierScrubPolicy, bool)"/>
    /// with the term redaction's separator rule, so a carrier loses every spelling
    /// the page matcher removed.
    /// </summary>
    internal static CarrierScrubOutcome ScrubTerms(
        PdfDocument document, IEnumerable<string> terms, bool caseSensitive,
        RedactionCarriers carriers, CarrierScrubPolicy policy, bool wholeWord, SeparatorMatching separators)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(policy);

        var comparer = caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var present = terms
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(comparer)
            .ToList();

        // The MinTermLength floor applies to STRIP and not to REMOVEWHOLE
        // (#1586). Stripping "of" out of every /Alt in a document corrupts
        // unrelated values for no security benefit — that is what the floor is
        // for, and it stays. RemoveWhole excises no fragment: it drops the
        // value, which is destruction the caller chose deliberately (it is
        // Maximum's mode, and Maximum already declares the output no longer
        // accessible). Applying the floor there instead left a 2-character
        // term sitting in a carrier under the one profile whose whole promise
        // is that no carrier keeps it.
        var actionable = present.Where(t => t.Length >= MinTermLength).ToList();
        var belowFloor = present.Count != actionable.Count;

        if (present.Count == 0) return CarrierScrubOutcome.Empty;
        if (actionable.Count == 0 && !AnyCarrierRemovesWhole(carriers, policy))
            return CarrierScrubOutcome.Empty;

        var changed = false;
        var invalidation = PdfDocumentDerivedStateScope.None;
        var rows = new List<CarrierScrubResult>();

        // One carrier stage: build its scrub context, run it, record the row.
        void Stage(
            RedactionCarriers carrier,
            Func<CarrierScrub, bool> run,
            PdfDocumentDerivedStateScope scope = PdfDocumentDerivedStateScope.None,
            string? unsupportedRemoveWholeReason = null,
            Func<bool>? carrierPresent = null)
        {
            if ((carriers & carrier) == 0) return;

            var mode = policy.ModeFor(carrier);
            if (mode == CarrierScrubMode.RemoveWhole && unsupportedRemoveWholeReason != null)
            {
                // Nothing to refuse when the document does not have this carrier
                // at all — a refusal row there is noise that trains people to
                // ignore refusal rows.
                if (carrierPresent != null && !carrierPresent()) return;

                // Never silently downgrade to a mode the caller did not ask for.
                rows.Add(new CarrierScrubResult(carrier, mode, TermFound: false,
                    Modified: false, RefusedReason: unsupportedRemoveWholeReason));
                return;
            }

            var stageTerms = mode == CarrierScrubMode.RemoveWhole ? present : actionable;
            if (stageTerms.Count == 0)
            {
                // Every term this caller gave is below the floor and this
                // carrier strips rather than removes whole. Say so — a silently
                // absent row reads as "nothing to do here".
                rows.Add(new CarrierScrubResult(carrier, mode, TermFound: false, Modified: false,
                    RefusedReason:
                        $"every term is under {MinTermLength} characters; the {CarrierScrubMode.Strip} " +
                        $"scrub floor is {MinTermLength}. Use {CarrierScrubMode.RemoveWhole} for this carrier " +
                        "to drop the whole value instead"));
                return;
            }

            var scrub = new CarrierScrub(stageTerms, caseSensitive, mode, wholeWord, separators);
            var stageChanged = run(scrub);
            changed |= stageChanged;
            if (stageChanged) invalidation |= scope;
            rows.Add(new CarrierScrubResult(carrier, mode, scrub.TermFound, stageChanged,
                // A carrier that DID run, but on a reduced term list, is not a
                // clean outcome for the terms it could not act on.
                scrub.Unexamined ?? (belowFloor && mode != CarrierScrubMode.RemoveWhole
                    ? $"one or more terms are under {MinTermLength} characters and were not "
                      + $"scrubbed from this carrier (the {CarrierScrubMode.Strip} floor)"
                    : null)));
        }

        Stage(RedactionCarriers.Info, s => InfoAndXmpCarrierScrubber.ScrubInfo(document, s), PdfDocumentDerivedStateScope.Metadata);
        Stage(RedactionCarriers.Xmp, s => InfoAndXmpCarrierScrubber.ScrubXmpMetadata(document, s), PdfDocumentDerivedStateScope.Metadata);
        Stage(RedactionCarriers.Xfa, s => XfaCarrierScrubber.Scrub(document, s), PdfDocumentDerivedStateScope.None,
            // An XFA packet is one XML form: dropping it wholesale destroys the
            // form rather than one value, and there is no "the value the term was
            // in" to remove without re-deciding the XML semantics. Refuse and say
            // so (the carrier policy: surface, don't guess).
            unsupportedRemoveWholeReason:
                "RemoveWhole is not defined for the XFA packet — dropping it destroys the whole form; use Strip or ReportOnly",
            carrierPresent: () => XfaXmlCarrier.CountUnexaminedPackets(document, null) > 0);
        Stage(RedactionCarriers.Outlines, s => OutlineCarrierScrubber.ScrubOutlines(document, s));
        Stage(RedactionCarriers.Annotations, s => AnnotationCarrierScrubber.ScrubAnnotationContents(document, s));
        Stage(RedactionCarriers.FormFields, s => FormFieldCarrierScrubber.ScrubFormFieldNames(document, s));
        Stage(RedactionCarriers.StructTree, s => StructTreeCarrierScrubber.ScrubStructTree(document, s), PdfDocumentDerivedStateScope.StructureAndTagging); // #1151
        Stage(RedactionCarriers.JavaScript, s => JavaScriptCarrierScrubber.ScrubJavaScript(document, s), PdfDocumentDerivedStateScope.CatalogActionsAndNames); // #1151
        Stage(RedactionCarriers.EmbeddedFiles, s => EmbeddedFileCarrierScrubber.ScrubEmbeddedFiles(document, s), PdfDocumentDerivedStateScope.Attachments); // #1151
        Stage(RedactionCarriers.ActionUris, s => ActionUriCarrierScrubber.ScrubActionUris(document, s), PdfDocumentDerivedStateScope.CatalogActionsAndNames); // #1168
        Stage(RedactionCarriers.MarkedContent, s => MarkedContentTermScrubber.ScrubMarkedContent(document, s)); // #1854
        Stage(RedactionCarriers.PageLabels, s => PageLabelCarrierScrubber.ScrubPageLabels(document, s), PdfDocumentDerivedStateScope.PageLabels); // #1853
        Stage(RedactionCarriers.NameTreeKeys, s => NameTreeKeyCarrierScrubber.ScrubNameTreeKeys(document, s), PdfDocumentDerivedStateScope.CatalogActionsAndNames); // #1852
        Stage(RedactionCarriers.Signatures, s => SignatureCarrierScrubber.ScrubSignatures(document, s)); // #1861
        Stage(RedactionCarriers.OptionalContent, s => OptionalContentCarrierScrubber.ScrubOptionalContent(document, s), PdfDocumentDerivedStateScope.OptionalContent); // #1862
        Stage(RedactionCarriers.UnexecutedOperands, s => UnexecutedOperandTermScrubber.ScrubUnexecutedOperands(document, s)); // #2256

        if (invalidation != PdfDocumentDerivedStateScope.None)
            document.InvalidateDerivedState(invalidation);

        return new CarrierScrubOutcome(changed, rows);
    }

    /// <summary>
    /// Whether any in-scope carrier is set to
    /// <see cref="CarrierScrubMode.RemoveWhole"/> — the one mode the
    /// <see cref="MinTermLength"/> floor does not apply to.
    /// </summary>
    private static bool AnyCarrierRemovesWhole(RedactionCarriers carriers, CarrierScrubPolicy policy)
        => CarrierScrubPolicy.AllCarriers.Any(
            c => (carriers & c) != 0 && policy.ModeFor(c) == CarrierScrubMode.RemoveWhole);

    /// <summary>
    /// Every text string in the optional-content tree, with the key that holds it
    /// (an array element reports its array's key) and a writer for its slot. The
    /// walk starts at the catalog's <c>/OCProperties</c> and at every reachable
    /// <c>/Type /OCG</c>, so a layer that only a <c>/Properties</c> or <c>/OC</c>
    /// entry names is reached too. It does not enter a stream or the page tree.
    /// </summary>
    internal static List<(string Key, string Text, Action<string> Write)> OptionalContentStrings(PdfDocument document)
        => OptionalContentCarrierScrubber.OptionalContentStrings(document);

    /// <summary>
    /// The <see cref="OptionalContentStrings"/> a person wrote: a tool-written
    /// <c>/Creator</c> and a <c>/Lang</c> tag are left out, as recovery leaves out
    /// <c>/Info /Producer</c>. The scrub still cuts the term from them.
    /// </summary>
    internal static IEnumerable<(string Key, string Text, Action<string> Write)> OptionalContentLabels(PdfDocument document) =>
        OptionalContentCarrierScrubber.OptionalContentLabels(document);
}
