using System.Text;
using Excise.Core.Document;
using Excise.Core.Primitives;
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
/// </remarks>
public static class PdfDocumentSanitizer
{
    private static readonly string[] InfoKeys =
        { "Title", "Author", "Subject", "Keywords", "Creator", "Producer" };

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

        Stage(RedactionCarriers.Info, s => ScrubInfo(document, s), PdfDocumentDerivedStateScope.Metadata);
        Stage(RedactionCarriers.Xmp, s => ScrubXmpMetadata(document, s), PdfDocumentDerivedStateScope.Metadata);
        Stage(RedactionCarriers.Xfa, s => ScrubXfa(document, s), PdfDocumentDerivedStateScope.None,
            // An XFA packet is one XML form: dropping it wholesale destroys the
            // form rather than one value, and there is no "the value the term was
            // in" to remove without re-deciding the XML semantics. Refuse and say
            // so (the carrier policy: surface, don't guess).
            unsupportedRemoveWholeReason:
                "RemoveWhole is not defined for the XFA packet — dropping it destroys the whole form; use Strip or ReportOnly",
            carrierPresent: () => XfaXmlCarrier.CountUnexaminedPackets(document, null) > 0);
        Stage(RedactionCarriers.Outlines, s => ScrubOutlines(document, s));
        Stage(RedactionCarriers.Annotations, s => ScrubAnnotationContents(document, s));
        Stage(RedactionCarriers.FormFields, s => ScrubFormFieldNames(document, s));
        Stage(RedactionCarriers.StructTree, s => ScrubStructTree(document, s), PdfDocumentDerivedStateScope.StructureAndTagging); // #1151
        Stage(RedactionCarriers.JavaScript, s => ScrubJavaScript(document, s), PdfDocumentDerivedStateScope.CatalogActionsAndNames); // #1151
        Stage(RedactionCarriers.EmbeddedFiles, s => ScrubEmbeddedFiles(document, s), PdfDocumentDerivedStateScope.Attachments); // #1151
        Stage(RedactionCarriers.ActionUris, s => ScrubActionUris(document, s), PdfDocumentDerivedStateScope.CatalogActionsAndNames); // #1168
        Stage(RedactionCarriers.MarkedContent, s => ScrubMarkedContent(document, s)); // #1854
        Stage(RedactionCarriers.PageLabels, s => ScrubPageLabels(document, s), PdfDocumentDerivedStateScope.PageLabels); // #1853
        Stage(RedactionCarriers.NameTreeKeys, s => ScrubNameTreeKeys(document, s), PdfDocumentDerivedStateScope.CatalogActionsAndNames); // #1852
        Stage(RedactionCarriers.Signatures, s => ScrubSignatures(document, s)); // #1861
        Stage(RedactionCarriers.OptionalContent, s => ScrubOptionalContent(document, s), PdfDocumentDerivedStateScope.OptionalContent); // #1862
        Stage(RedactionCarriers.UnexecutedOperands, s => ScrubUnexecutedOperands(document, s)); // #2256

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
    /// The per-carrier scrub decision, in one place (#1188). Each carrier walker
    /// asks this what to write instead of cutting the term itself, so
    /// <see cref="CarrierScrubMode"/> cannot be honoured in one carrier and
    /// forgotten in another.
    /// </summary>
    private sealed class CarrierScrub
    {
        private readonly IReadOnlyList<string> _terms;
        private readonly bool _caseSensitive;
        private readonly bool _wholeWord;

        internal CarrierScrub(
            IReadOnlyList<string> terms, bool caseSensitive, CarrierScrubMode mode,
            bool wholeWord = false, SeparatorMatching separators = default)
        {
            _terms = terms;
            _caseSensitive = caseSensitive;
            Mode = mode;
            _wholeWord = wholeWord;
            Separators = separators;
        }

        internal CarrierScrubMode Mode { get; }

        /// <summary>True once any value in this carrier was seen to hold a term.</summary>
        internal bool TermFound { get; private set; }

        /// <summary>Why part of this carrier could not be examined or scrubbed; the row reports it.</summary>
        internal string? Unexamined { get; set; }

        /// <summary>
        /// Record a hit a carrier detected its own way (XFA parses XML rather
        /// than reading string-keyed values).
        /// </summary>
        internal void MarkTermFound() => TermFound = true;

        internal IReadOnlyList<string> Terms => _terms;
        internal bool CaseSensitive => _caseSensitive;

        /// <summary>The term redaction's separator rule.</summary>
        internal SeparatorMatching Separators { get; }

        /// <summary>Does <paramref name="value"/> hold a term, by this redaction's own rule? Records nothing.</summary>
        internal bool Matches(string? value) => TermMatch.Holds(value, _terms, _caseSensitive, _wholeWord, Separators);

        /// <summary>Does <paramref name="value"/> hold a term? Records the hit.</summary>
        internal bool Hits(string? value)
        {
            if (!Matches(value)) return false;
            TermFound = true;
            return true;
        }

        /// <summary>
        /// What should replace <paramref name="value"/>? False means write
        /// nothing — either no match, or the mode forbids modifying.
        /// <paramref name="replacement"/> is empty when the whole value goes;
        /// each call site already knows what "empty" means for its key (remove
        /// it, or substitute a placeholder).
        /// </summary>
        internal bool TryApply(string? value, out string replacement, bool trim = true)
        {
            replacement = value ?? string.Empty;
            if (!Hits(value) || Mode == CarrierScrubMode.ReportOnly) return false;

            // Strip cuts the term out (TermMatch.Mask); RemoveWhole drops the value.
            replacement = Mode == CarrierScrubMode.Strip
                ? TermMatch.Mask(value!, _terms, _caseSensitive, _wholeWord, Separators)!
                : string.Empty;
            if (trim) replacement = replacement.Trim();
            return true;
        }

        /// <summary>
        /// <see cref="TryApply"/> for XML text, where a letter can be written as a character code (#2657).
        /// Everything outside the cut stays as it was written.
        /// </summary>
        internal bool TryApplyXml(string xml, out string replacement)
        {
            var cut = TryApply(xml, out replacement);
            if (MarkupText.Decode(replacement) is not { Text: var text, Offsets: var offsets } || !Hits(text) || Mode == CarrierScrubMode.ReportOnly)
                return cut;

            var source = replacement;
            var masked = Mode == CarrierScrubMode.Strip
                ? TermMatch.Mask(text, _terms, _caseSensitive, _wholeWord, Separators)! : string.Empty;
            // A cut only takes characters out, so what is left is found in order in the text, each with its source.
            var kept = new StringBuilder(source.Length);
            var at = 0;
            for (var i = 0; i < text.Length && at < masked.Length; i++)
            {
                if (text[i] != masked[at]) continue;
                kept.Append(source, offsets[i], offsets[i + 1] - offsets[i]);
                at++;
            }
            replacement = at == masked.Length ? kept.ToString() : string.Empty;
            return true;
        }
    }

    /// <summary>
    /// #2658: cut the term from a field's <c>/V</c> or <c>/DV</c>: a string, a text stream (§7.9.3), or
    /// the array a list with several choices has (§12.7.5.4).
    /// </summary>
    private static bool ScrubFieldValue(PdfDocument document, PdfDictionary field, string key, CarrierScrub scrub)
    {
        if (document.Resolve(field.GetOptional(key) ?? PdfNull.Instance) is PdfArray values)
        {
            var kept = new PdfArray();
            var changed = false;
            foreach (var item in values)
            {
                var text = MarkupText.StringOrStream(document, item, out var unreadable);
                if (unreadable) scrub.Unexamined = UnreadableFieldValue;
                if (scrub.TryApply(text, out var cut, trim: false))
                {
                    kept.Add((PdfObject)new PdfString(cut));
                    changed = true;
                }
                else kept.Add(item);
            }
            if (changed) field[key] = kept;
            return changed;
        }

        // A signature field's value is a dictionary, which another carrier owns.
        var value = MarkupText.StringOrStream(document, field.GetOptional(key), out var undecoded);
        if (undecoded) scrub.Unexamined = UnreadableFieldValue;
        if (!scrub.TryApply(value, out var scrubbed, trim: false)) return false;
        field.SetString(key, scrubbed);
        return true;
    }

    private const string UnreadableFieldValue = "a form field's value could not be decoded, so it was not examined and may still hold the term";

    /// <summary>
    /// #2658: drop rich text (<c>/RV</c>, <c>/RC</c>) that holds the term, or that restates a plain value
    /// that did. The plain value is what most readers show, and cutting inside markup is not reliable.
    /// </summary>
    private static bool DropRichText(PdfDocument document, PdfDictionary holder, string key, CarrierScrub scrub, bool plainCut)
    {
        if (holder.GetOptional(key) is not { } raw) return false;
        var text = MarkupText.StringOrStream(document, raw, out var unreadable);
        var hit = false;
        if (text != null)
            foreach (var reading in MarkupText.Readings(text)) hit |= scrub.Hits(reading);
        if ((hit || plainCut) && scrub.Mode != CarrierScrubMode.ReportOnly) return holder.Remove(key);
        if (unreadable) scrub.Unexamined = "rich text could not be decoded, so it was not examined and may still hold the term";
        return false;
    }

    /// <summary>
    /// XFA is XML, not a string-keyed dictionary, so it cannot go through
    /// <see cref="CarrierScrub.TryApply"/> per value. Strip rewrites the packet;
    /// ReportOnly only counts packets holding the term. (RemoveWhole is refused
    /// upstream.)
    /// </summary>
    private static bool ScrubXfa(PdfDocument document, CarrierScrub scrub)
    {
        if (scrub.Mode == CarrierScrubMode.ReportOnly)
        {
            if (XfaXmlCarrier.CountUnexaminedPackets(document, scrub.Terms, scrub.CaseSensitive, scrub.Separators) > 0)
                scrub.MarkTermFound();   // record the hit without touching the packet
            return false;
        }

        var result = XfaXmlCarrier.ScrubTerms(document, scrub.Terms, scrub.CaseSensitive, scrub.Separators);
        if (result.Changed || result.UnexaminedPacketCount > 0)
            scrub.MarkTermFound();
        return result.Changed;
    }

    private static bool ScrubInfo(PdfDocument document, CarrierScrub scrub)
    {
        var info = document.Info;
        if (info == null) return false;

        var changed = false;
        foreach (var key in InfoKeys)
        {
            var value = ResolveStringOrNull(document, info, key);
            if (!scrub.TryApply(value, out var scrubbed)) continue;

            if (scrubbed.Length == 0)
                info.Remove(key);
            else
                info[key] = new PdfString(scrubbed);

            changed = true;
        }
        return changed;
    }

    private static bool ScrubXmpMetadata(PdfDocument document, CarrierScrub scrub)
    {
        // #1129: EVERY reachable /Metadata packet, not just the catalog's.
        // §14.3.2 permits XMP on any object; a real CDC PDF kept the redacted
        // term in a page-level packet while the catalog packet scrubbed clean.
        var changed = false;
        foreach (var stream in document.EnumerateMetadataStreams())
        {
            if (stream.IsFiltered && !stream.TryEnsureDecoded())
            {
                scrub.Unexamined = "an XMP packet could not be decoded, so it was not examined and may still hold the term";   // #1863
                continue;
            }

            // The XMP packet is plain-text XML. We treat it as text rather than
            // parsing it: a redacted name can appear in dc:title, dc:description,
            // pdf:Keywords, or a custom schema we have never heard of, and a
            // text-level excision catches all of them.
            // A NUL means it is not UTF-8 text (UTF-16, or bytes of other objects), which this
            // search cannot read through.
            if (stream.DecodedData.AsSpan().Contains((byte)0))
                scrub.Unexamined = "an XMP packet is not UTF-8 text, so it was not fully examined and may still hold the term";
            var xmp = Encoding.UTF8.GetString(stream.DecodedData);
            // RemoveWhole empties the packet rather than cutting the term out of
            // it: an XMP packet is one value, and a shredded packet's surviving
            // schema is exactly the structure #1169 says can reveal the term.
            if (!scrub.TryApplyXml(xmp, out var scrubbed)) continue;

            // Write through the ENCODED bytes, not the decoded ones. The writer
            // serializes EncodedData; SetDecodedData only populates the decode
            // cache, so scrubbing that way would leave the secret in the saved
            // file while every in-memory read reported it gone.
            //
            // Storing the packet raw (dropping /Filter) is the conformant shape:
            // XMP must be readable without decompression anyway (§14.3.2).
            var bytes = Encoding.UTF8.GetBytes(scrubbed);
            stream.Remove("Filter");
            stream.Remove("DecodeParms");
            stream.SetEncodedData(bytes);
            stream["Length"] = new PdfInteger(bytes.Length);
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// #1130 — AcroForm field NAMES (<c>/T</c>) and tooltips (<c>/TU</c>) carry
    /// human-readable text. A passport form named a field "Your name as printed
    /// on your most recent U..." and leaked the redacted term there, in a
    /// carrier no per-area scrub reaches (the field's widget need not overlap a
    /// redaction).
    ///
    /// <para>Cut the term out, keeping the rest, like #1038 does for <c>/V</c>.
    /// <c>/T</c> is referenced by name from <c>/Kids</c> parent chains and JS
    /// <c>getField()</c>, so excising it can break form logic — but a surviving
    /// secret is the failure that matters (the carrier policy: under-redaction
    /// over form fidelity). This is document-level and runs once, so it covers
    /// every field, not only those over a redaction box.</para>
    /// </summary>
    private static bool ScrubFormFieldNames(PdfDocument document, CarrierScrub scrub)
    {
        // Walk the raw /AcroForm/Fields tree, recursing through /Kids. The
        // leaking /T is often on a NON-TERMINAL parent field (< /Kids [...]
        // /T (Your name ...) >), which GetAcroForm().Fields does not enumerate.
        // Fields outside that tree are walked too: extracting or merging pages leaves
        // widgets on a page with no /AcroForm, and viewers still show their tooltips.
        var changed = false;
        var visited = new HashSet<PdfDictionary>();
        var stack = new Stack<PdfObject>(
            Excise.Core.Redaction.RedactionFeatureStripper.ReachableDictionaries(document)
                .Where(Excise.Core.Redaction.RedactionFeatureStripper.IsFormObject));
        if (document.Resolve(document.Catalog?.GetOptional("AcroForm") ?? PdfNull.Instance) is PdfDictionary acro
            && document.Resolve(acro.GetOptional("Fields") ?? PdfNull.Instance) is PdfArray rootFields)
            foreach (var f in rootFields) stack.Push(f);

        while (stack.Count > 0)
        {
            if (document.Resolve(stack.Pop()) is not PdfDictionary node || !visited.Add(node))
                continue;

            // /T, /TU are labels — trailing residue after a cut is noise, so trim.
            foreach (var key in new[] { "T", "TU" })
            {
                if (document.Resolve(node.GetOptional(key) ?? PdfNull.Instance) is not PdfString str)
                    continue;
                if (!scrub.TryApply(str.Value, out var scrubbed)) continue;
                node.SetString(key, scrubbed);
                changed = true;
            }

            // #2567: a field the reviewer kept keeps its value; its name and tooltip were cut above.
            var keptField = document.RedactionLedger.Kept?.Holds(node) == true;

            // #1151: /V and /DV (the field VALUE and default value) are carriers
            // too — the #1115 canary survived there because only the AREA path
            // (#1038) scrubbed /V, so a value whose widget does not overlap a box
            // leaked. These are SEMANTIC values, so cut without trimming, exactly
            // as #1038 does — "Fallback SECRET" becomes "Fallback ", not
            // "Fallback" (and a second pass over an already-cut value is a no-op).
            //
            // #1581/#1586 adds /RV, the RICH-TEXT value (§12.7.4.3), for the
            // same reason one step further on. The area path now scrubs it too,
            // but the area path could not reach the measured trap at all: the
            // widget sat at [72 600 272 620] while the term was drawn at y 680,
            // so no match box ever overlapped it — and /RV needs no /V, so
            // nothing else on the field drew excise's attention either. mutool
            // DRAWS /RV, which is the part that makes it not merely a file-bytes
            // leak: the redacted name was still on the page in another reader.
            if (!keptField)
            {
                var valueCut = ScrubFieldValue(document, node, "V", scrub);
                changed |= valueCut | ScrubFieldValue(document, node, "DV", scrub);
                changed |= DropRichText(document, node, "RV", scrub, valueCut);
            }

            // Again for the fields no page lists; the annotation scrub sees only those on a page.
            if (!keptField) changed |= ScrubCaptionsAndOptions(document, node, scrub);

            if (node.GetOptional("Parent") is { } parent) stack.Push(parent);
            if (document.Resolve(node.GetOptional("Kids") ?? PdfNull.Instance) is PdfArray kids)
                foreach (var k in kids) stack.Push(k);
        }
        return changed;
    }

    /// <summary>
    /// #1151 — the structure tree restates text OUTSIDE the content stream in
    /// <c>/ActualText</c>, <c>/Alt</c> and <c>/E</c> (§14.9.4), and it survives
    /// glyph removal untouched (#636). #636's scrubber is AREA-based; this is the
    /// document-level, term-based one RedactText was missing — walk /StructTreeRoot
    /// through /K and cut the term from those three keys.
    /// </summary>
    private static bool ScrubStructTree(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        var visited = new HashSet<PdfDictionary>();
        // An element can outlive its tree: with a missing or damaged root it is still
        // reached from its parent, its kids or an outline item's /SE, and is saved.
        var stack = new Stack<PdfObject>(
            Excise.Core.Redaction.RedactionFeatureStripper.ReachableDictionaries(document)
                .Where(d => d.GetNameOrNull("Type") == "StructElem"));
        if (document.Catalog?.GetOptional("StructTreeRoot") is { } root) stack.Push(root);
        while (stack.Count > 0)
        {
            if (document.Resolve(stack.Pop()) is not PdfDictionary node || !visited.Add(node))
                continue;
            // #1583: /T, the element title, is in this list too — see
            // StructureTreeRedactionScrubber.StructureElementTextCarriers.
            foreach (var key in Excise.Core.Redaction.StructureTreeRedactionScrubber.StructureElementTextCarriers)
            {
                if (document.Resolve(node.GetOptional(key) ?? PdfNull.Instance) is not PdfString str)
                    continue;
                if (!scrub.TryApply(str.Value, out var scrubbed)) continue;
                node.SetString(key, scrubbed);
                changed = true;
            }
            var kids = document.Resolve(node.GetOptional("K") ?? PdfNull.Instance);
            if (kids is PdfArray arr) foreach (var k in arr) stack.Push(k);
            else if (kids is PdfDictionary d) stack.Push(d);
        }
        return changed;
    }

    /// <summary>
    /// #1854 — marked-content <c>/ActualText</c>, <c>/Alt</c> and <c>/E</c>: the
    /// page's text to every extractor, whatever glyphs the span paints.
    /// </summary>
    private static bool ScrubMarkedContent(PdfDocument document, CarrierScrub scrub)
    {
        var changed = Excise.Core.Redaction.MarkedContentCarrierScrubber.ScrubTerm(
            document, value => scrub.TryApply(value, out var replacement) ? replacement : null, out var unreadable);
        // #2607: page text reads /ActualText, and a named property list is not in the content
        // stream, so no rewrite of the stream would drop the text already extracted.
        if (changed)
            for (var page = 1; page <= document.PageCount; page++)
                document.GetPage(page).InvalidateTextExtractionCache();
        if (unreadable > 0)
            scrub.Unexamined = $"{unreadable} content stream(s) could not be read, so their marked-content " +
                               "property lists were not examined and may still hold the term";
        return changed;
    }

    /// <summary>
    /// #2256 — strings in a content stream that no operator draws: in no
    /// reader's text, but in the file's bytes.
    /// </summary>
    private static bool ScrubUnexecutedOperands(PdfDocument document, CarrierScrub scrub)
    {
        var changed = Excise.Core.Redaction.UnexecutedOperandScrubber.ScrubTerm(
            document, value => scrub.TryApply(value, out var replacement) ? replacement : null, out var unreadable);
        if (unreadable > 0)
            scrub.Unexamined = $"{unreadable} content stream(s) could not be read, so the strings in them " +
                               "that no operator draws were not examined and may still hold the term";
        else if (Excise.Core.Redaction.UnexecutedOperandScrubber.CountStreamsHolding(document,
                     scrub.Matches, ignoreDrawnText: document.RedactionLedger.Kept != null) is > 0 and var residual)
        {
            // #2257 backstop: the term is still in the bytes somewhere this
            // scrub does not reach. Never report that clean. ReportOnly keeps
            // it on purpose: there the row says it holds the term.
            if (scrub.Mode == CarrierScrubMode.ReportOnly) scrub.MarkTermFound();
            else scrub.Unexamined = $"{residual} content stream(s) still hold the term in their bytes, outside any " +
                               "text or value this redaction removes (a resource name, a marked-content tag, " +
                               "a malformed string or a number); a tool reading the file may find it";
        }
        return changed;
    }

    /// <summary>
    /// #1151 — JavaScript actions carry text in their <c>/JS</c> source. A
    /// document-level <c>/Names/JavaScript</c> name tree, plus <c>/OpenAction</c>
    /// and catalog <c>/AA</c>, can restate a redacted string; cut it out (the
    /// source is plain text, unlike an embedded binary).
    /// </summary>
    private static bool ScrubJavaScript(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        // #2647: arrays too, since one can hold itself. Each node is then read once, so the walk ends
        // without a limit that could stop it before the last script.
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<PdfObject>();

        var names = document.Resolve(document.Catalog?.GetOptional("Names") ?? PdfNull.Instance) as PdfDictionary;
        if (names != null) stack.Push(names.GetOptional("JavaScript") ?? PdfNull.Instance);
        if (document.Catalog?.GetOptional("OpenAction") is { } oa) stack.Push(oa);
        if (document.Catalog?.GetOptional("AA") is { } aa) stack.Push(aa);

        while (stack.Count > 0)
        {
            var obj = document.Resolve(stack.Pop());
            if (obj is PdfDictionary node)
            {
                if (!visited.Add(node)) continue;
                if (document.Resolve(node.GetOptional("JS") ?? PdfNull.Instance) is PdfString js
                    && scrub.TryApply(js.Value, out var scrubbedJs))
                {
                    node.SetString("JS", scrubbedJs);
                    changed = true;
                }
                // Name-tree nodes (/Names, /Kids) and action chains (/Next).
                foreach (var key in new[] { "Names", "Kids", "Next" })
                    if (node.GetOptional(key) is { } sub) stack.Push(sub);
            }
            else if (obj is PdfArray a && visited.Add(a))
            {
                foreach (var e in a) stack.Push(e);
            }
        }
        return changed;
    }

    /// <summary>
    /// #1151 — an embedded file is a whole-binary carrier: you cannot surgically
    /// cut a term out of arbitrary bytes without risking corruption, so the safe
    /// action (the carrier policy: under-redaction over fidelity) is to REMOVE
    /// the attachment whose content contains the term — and ONLY that one, not
    /// every attachment. Matches on the decoded content, so an unrelated
    /// attachment survives.
    /// </summary>
    /// <remarks>
    /// ⚠️ <see cref="CarrierScrubMode.Strip"/> and
    /// <see cref="CarrierScrubMode.RemoveWhole"/> are the SAME thing here, and
    /// that is a property of the carrier, not a silent downgrade: an attachment
    /// is opaque bytes plus its name and description — there is no substring to
    /// cut without risking corruption, so a hit always removes the whole file.
    /// <see cref="CarrierScrubMode.ReportOnly"/> detects and leaves it.
    /// </remarks>
    private static bool ScrubEmbeddedFiles(PdfDocument document, CarrierScrub scrub)
    {
        var files = document.GetEmbeddedFiles();
        if (files.Count == 0) return false;
        var tree = document.Resolve(document.Catalog?.GetOptional("Names") ?? PdfNull.Instance) is PdfDictionary names
            ? document.Resolve(names.GetOptional("EmbeddedFiles") ?? PdfNull.Instance) as PdfDictionary
            : null;

        var remove = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var f in files)
        {
            var hit = false;
            if (f.Bytes is { Length: > 0 } bytes)
            {
                var latin1 = Encoding.Latin1.GetString(bytes);
                var utf8 = Encoding.UTF8.GetString(bytes);
                hit = scrub.Hits(latin1) || scrub.Hits(utf8);
            }
            // #1428: the payload wasn't the only carrier -- an attachment whose
            // /Desc or filename (/F, /UF, read via FileName) carries the term but
            // whose bytes don't was never flagged for removal at all, regardless
            // of whether it came from the catalog or an annotation's own /FS.
            if (!hit && !string.IsNullOrEmpty(f.Description))
                hit = scrub.Hits(f.Description);
            if (!hit && !string.IsNullOrEmpty(f.FileName))
                hit = scrub.Hits(f.FileName);
            if (hit)
                remove.Add(f.RawDictionary);
        }
        // #1852: the /EmbeddedFiles key names the attachment as much as /UF does.
        foreach (var (key, value) in PdfNameTree.Enumerate(document, tree))
            if (document.Resolve(value) is PdfDictionary fs && document.Resolve(key) is PdfString name && scrub.Hits(name.Value))
                remove.Add(fs);
        if (remove.Count == 0) return false;
        if (scrub.Mode == CarrierScrubMode.ReportOnly) return false;   // hit recorded, file kept

        var changed = false;
        if (tree != null)
            changed |= FilterEmbeddedFileTree(document, tree, remove);

        changed |= FilterAssociatedFiles(document, document.Catalog, remove);
        for (var p = 1; p <= document.PageCount; p++)
        {
            var page = document.GetPage(p);
            changed |= FilterAssociatedFiles(document, page.Dictionary, remove);
            // #1428: a /FileAttachment annotation's /FS is not reachable from
            // /Names/EmbeddedFiles or /AF at all -- it can only be removed by
            // dropping the annotation that owns it. An attachment can't be
            // half-removed (its description/filename/bytes are one carrier), so
            // this removes the whole annotation, matching how
            // InteractiveRedactionScrubber.RemoveIntersectingAnnotations treats
            // a matched annotation elsewhere in this pipeline.
            changed |= FilterAnnotationFileAttachments(document, page.Dictionary, remove);
        }
        return changed;
    }

    // Remove /FileAttachment annotations whose /FS resolves into `remove` from a
    // page's /Annots array (§12.5.6.15) -- the whole annotation, since a file
    // attachment can't be partially scrubbed.
    private static bool FilterAnnotationFileAttachments(PdfDocument document, PdfDictionary pageDict, HashSet<PdfDictionary> remove)
    {
        if (document.Resolve(pageDict.GetOptional("Annots") ?? PdfNull.Instance) is not PdfArray annots)
            return false;

        var changed = false;
        for (var i = annots.Count - 1; i >= 0; i--)
        {
            if (document.Resolve(annots[i]) is not PdfDictionary annot)
                continue;
            if (annot.GetNameOrNull("Subtype") != "FileAttachment")
                continue;
            if (document.Resolve(annot.GetOptional("FS") ?? PdfNull.Instance) is not PdfDictionary fs || !remove.Contains(fs))
                continue;

            annots.RemoveAt(i);
            changed = true;
        }
        return changed;
    }

    // Remove (name, filespec) pairs whose resolved filespec is in `remove` from a
    // /Names/EmbeddedFiles name tree. The rewrite also drops each /Limits, which
    // repeated the removed key (#1852).
    private static bool FilterEmbeddedFileTree(PdfDocument document, PdfDictionary root, HashSet<PdfDictionary> remove)
    {
        var pairs = PdfNameTree.Enumerate(document, root).ToList();
        var kept = pairs.Where(p => !(document.Resolve(p.Value) is PdfDictionary fs && remove.Contains(fs))).ToList();
        if (kept.Count == pairs.Count) return false;
        PdfNameTree.Rewrite(document, root, kept);
        return true;
    }

    // Remove matching filespecs from an /AF (associated files) array (§7.7.4).
    private static bool FilterAssociatedFiles(PdfDocument document, PdfDictionary? owner, HashSet<PdfDictionary> remove)
    {
        if (owner == null || document.Resolve(owner.GetOptional("AF") ?? PdfNull.Instance) is not PdfArray af)
            return false;
        var kept = new PdfArray();
        var changed = false;
        foreach (var e in af)
        {
            if (document.Resolve(e) is PdfDictionary fs && remove.Contains(fs)) { changed = true; continue; }
            kept.Add(e);
        }
        if (changed) owner.Set("AF", kept);
        return changed;
    }

    /// <summary>
    /// Read a string value, RESOLVING an indirect reference first — the load-
    /// bearing difference from <see cref="PdfDictionary.GetStringOrNull"/>, which
    /// returns null the moment the value is stored as <c>N 0 R</c> rather than a
    /// literal.
    ///
    /// <para>#1155: foss-primer stores every bookmark title as an indirect string
    /// object (<c>/Title 60 0 R</c> → <c>60 0 obj (Familiarize yourself…)</c>),
    /// and <see cref="ScrubOutlines"/> read those with <c>GetStringOrNull</c>, got
    /// null, and walked past a real carrier while reporting the scrub complete.
    /// The <c>CanaryInjectionLeakTests</c> suite missed it because its fixture
    /// writes the title as a DIRECT literal (<c>/Title (canary)</c>). /Info values
    /// and annotation /Contents can be indirect for the same reason, so every
    /// string-valued carrier in this file must resolve before it reads.</para>
    /// </summary>
    private static string? ResolveStringOrNull(PdfDocument document, PdfDictionary dict, string key) =>
        document.Resolve(dict.GetOptional(key) ?? PdfNull.Instance) is PdfString s ? s.Value : null;

    /// <summary>
    /// Every bookmark in the file: the /First and /Next tree a reader shows, plus any other
    /// dictionary shaped like an outline item. In a damaged list an item can be reachable only
    /// through its neighbour's /Prev, and it is saved all the same.
    /// </summary>
    private static List<PdfDictionary> OutlineItems(PdfDocument document)
    {
        var items = new List<PdfDictionary>();
        var visited = new HashSet<PdfDictionary>();
        var stack = new Stack<PdfObject>(
            Excise.Core.Redaction.RedactionFeatureStripper.ReachableDictionaries(document)
                .Where(d => d.ContainsKey("Title") && (d.ContainsKey("Parent") || d.ContainsKey("Prev") || d.ContainsKey("Next"))));
        if (document.Resolve(document.Catalog?.GetOptional("Outlines") ?? PdfNull.Instance) is PdfDictionary outlines
            && outlines.GetOptional("First") is { } first)
            stack.Push(first);
        while (stack.Count > 0)
        {
            if (document.Resolve(stack.Pop()) is not PdfDictionary item || !visited.Add(item)) continue;
            items.Add(item);
            if (item.GetOptional("Next") is { } next) stack.Push(next);
            if (item.GetOptional("First") is { } child) stack.Push(child);
        }
        return items;
    }

    private static bool ScrubOutlines(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        foreach (var item in OutlineItems(document))
        {
            if (!scrub.TryApply(ResolveStringOrNull(document, item, "Title"), out var scrubbed)) continue;
            // An emptied bookmark keeps its destination but loses its label; removing the node
            // entirely would renumber the outline tree and orphan its children. RemoveWhole
            // arrives here with an empty replacement, so it lands on the same "[redacted]"
            // placeholder — the whole label is gone and no residue is left to infer the term from.
            item["Title"] = new PdfString(scrubbed.Length == 0 ? "[redacted]" : scrubbed);
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// #1853 — a page-label prefix (§12.4.2 <c>/P</c>) is shown in a viewer's
    /// page-number box. It carries its own separator ("Appendix " + "1"), so the
    /// cut does not trim; a prefix left empty or blank is removed, and the page
    /// keeps its numbering style.
    /// </summary>
    private static bool ScrubPageLabels(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        foreach (var (_, value) in PdfNumberTree.Enumerate(document, document.Catalog.GetOptional("PageLabels")))
        {
            if (document.Resolve(value) is not PdfDictionary label
                || !scrub.TryApply(ResolveStringOrNull(document, label, "P"), out var scrubbed, trim: false))
                continue;
            if (string.IsNullOrWhiteSpace(scrubbed))
                label.Remove("P");
            else
                label["P"] = new PdfString(scrubbed);
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// #1852 — a name-tree key (§7.9.6) is text, and some producers name a
    /// destination after its heading. Every tree under the catalog's /Names is
    /// walked, and the legacy /Dests dictionary, whose keys are names;
    /// /EmbeddedFiles keys belong to <see cref="ScrubEmbeddedFiles"/>, which
    /// removes the attachment. A key is masked as an outline title is and made
    /// unique again, and the tree is rewritten as one sorted leaf, so no key is
    /// out of order and no /Limits repeats the old key. Renaming keeps every
    /// value: a script, template or named page is not lost with its key.
    /// </summary>
    /// <remarks>
    /// A destination is found by name, so each /Dest, /OpenAction and GoTo /D in
    /// the object graph that names a renamed one is renamed with it (never a
    /// GoToR or GoToE /D, which names a destination in another file). What the
    /// graph does not hold cannot be rewritten: another file's GoToR, a URL's
    /// #nameddest= fragment, a script that names the destination. Both profiles
    /// remove scripts and GoToR actions.
    /// </remarks>
    private static bool ScrubNameTreeKeys(PdfDocument document, CarrierScrub scrub)
    {
        var names = document.Resolve(document.Catalog.GetOptional("Names") ?? PdfNull.Instance) as PdfDictionary;
        var legacy = document.Resolve(document.Catalog.GetOptional("Dests") ?? PdfNull.Instance) as PdfDictionary;
        var destTree = document.Resolve(names?.GetOptional("Dests") ?? PdfNull.Instance) as PdfDictionary;

        // One map for both destination stores: a /Dest name is resolved against either.
        var destTaken = KeyTexts(document, destTree);
        destTaken.UnionWith(legacy?.Keys.Select(k => k.Value) ?? []);
        var destRenames = new Dictionary<string, string>(StringComparer.Ordinal);

        var changed = false;
        foreach (var (tree, value) in names ?? new PdfDictionary())
        {
            if (tree.Value == "EmbeddedFiles" || document.Resolve(value) is not PdfDictionary root) continue;
            var isDests = tree.Value == "Dests";
            changed |= RenameTreeKeys(document, root, scrub,
                isDests ? destTaken : KeyTexts(document, root),
                isDests ? destRenames : new Dictionary<string, string>(StringComparer.Ordinal));
        }

        foreach (var key in legacy?.Keys ?? [])
        {
            if (MaskKey(scrub, key.Value, destTaken, destRenames) is not { } masked) continue;
            var target = legacy!.GetOptional(key.Value)!;
            legacy.Remove(key.Value);
            legacy.Set(masked, target);
            changed = true;
        }

        return RenameDestinationReferences(document, scrub, destTaken, destRenames) | changed;
    }

    private static HashSet<string> KeyTexts(PdfDocument document, PdfDictionary? root) =>
        PdfNameTree.Enumerate(document, root).Select(p => document.Resolve(p.Key)).OfType<PdfString>()
            .Select(k => k.Value).ToHashSet(StringComparer.Ordinal);

    private static bool RenameTreeKeys(
        PdfDocument document, PdfDictionary root, CarrierScrub scrub, HashSet<string> taken, Dictionary<string, string> renames)
    {
        var pairs = new List<(PdfObject Key, PdfObject Value)>();
        var renamed = false;
        foreach (var (key, value) in PdfNameTree.Enumerate(document, root))
        {
            var masked = document.Resolve(key) is PdfString text ? MaskKey(scrub, text.Value, taken, renames) : null;
            pairs.Add((masked is null ? key : new PdfString(masked), value));
            renamed |= masked != null;
        }
        // A /Limits bound repeats a key; a stale one can hold a key that is gone.
        var staleBound = PdfNameTree.Nodes(document, root).Any(node =>
            document.Resolve(node.GetOptional("Limits") ?? PdfNull.Instance) is PdfArray limits
            && limits.Any(bound => document.Resolve(bound) is PdfString b && scrub.TryApply(b.Value, out _)));
        if (!renamed && !staleBound) return false;
        PdfNameTree.Rewrite(document, root, pairs);
        return true;
    }

    /// <summary>The masked, still unique replacement for a key that holds a term; null when it holds none.</summary>
    private static string? MaskKey(
        CarrierScrub scrub, string key, HashSet<string> taken, Dictionary<string, string> renames)
    {
        if (renames.TryGetValue(key, out var done)) return done;
        if (!scrub.TryApply(key, out var masked)) return null;
        var stem = masked.Length == 0 ? "[redacted]" : masked;
        var unique = stem;
        for (var n = 2; !taken.Add(unique); n++) unique = $"{stem} {n}";
        return renames[key] = unique;
    }

    /// <summary>
    /// A reference takes its destination's new name. One that names no destination
    /// is masked as a key would be (#1862): it resolves to nothing, and it still
    /// carries the term.
    /// </summary>
    private static bool RenameDestinationReferences(
        PdfDocument document, CarrierScrub scrub, HashSet<string> taken, Dictionary<string, string> renames)
    {
        var changed = false;
        foreach (var dict in Excise.Core.Redaction.RedactionFeatureStripper.ReachableDictionaries(document))
            foreach (var slot in dict.GetNameOrNull("S") == "GoTo" ? GoToSlots : DestinationSlots)
            {
                switch (document.Resolve(dict.GetOptional(slot) ?? PdfNull.Instance))
                {
                    case PdfString name when MaskKey(scrub, name.Value, taken, renames) is { } renamed:
                        dict.Set(slot, new PdfString(renamed));
                        changed = true;
                        break;
                    case PdfName name when MaskKey(scrub, name.Value, taken, renames) is { } renamed:
                        dict.Set(slot, new PdfName(renamed));
                        changed = true;
                        break;
                }
            }
        return changed;
    }

    private static readonly string[] DestinationSlots = { "Dest", "OpenAction" };
    private static readonly string[] GoToSlots = { "Dest", "OpenAction", "D" };

    /// <summary>
    /// #1861 — a signature dictionary's <c>/Name</c>, <c>/Reason</c>, <c>/Location</c>
    /// and <c>/ContactInfo</c> are cut like any kept carrier. A certificate is DER,
    /// and removing the signature is the form flatten's (Maximum), so a term in
    /// one is refused rather than cut.
    /// </summary>
    private static bool ScrubSignatures(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        var signatures = Excise.Core.Redaction.RedactionFeatureStripper.SignatureDictionaries(document);
        foreach (var sig in signatures)
            foreach (var key in Excise.Core.Redaction.RedactionFeatureStripper.SignerKeys)
            {
                if (!scrub.TryApply(ResolveStringOrNull(document, sig, key), out var scrubbed)) continue;
                if (scrubbed.Length == 0) sig.Remove(key);
                else sig[key] = new PdfString(scrubbed);
                changed = true;
            }
        if (Excise.Core.Redaction.RedactionFeatureStripper.CertificateData(document, signatures).Any(
                bytes => scrub.Hits(Encoding.UTF8.GetString(bytes)) || scrub.Hits(Encoding.BigEndianUnicode.GetString(bytes))))
            scrub.Unexamined = "a certificate (a signature's /Contents or /Cert, or the /DSS) holds the term and was kept: "
                + "a name cannot be cut out of DER, and the maximum profile removes the signature";
        return changed;
    }

    /// <summary>
    /// #1862 — every string in the optional-content tree is a label a viewer can
    /// show. RemoveWhole leaves an empty string: a layer's <c>/Name</c> is required
    /// (Table 96).
    /// </summary>
    private static bool ScrubOptionalContent(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        foreach (var (_, text, write) in OptionalContentStrings(document))
        {
            if (!scrub.TryApply(text, out var scrubbed)) continue;
            write(scrubbed);
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// Every text string in the optional-content tree, with the key that holds it
    /// (an array element reports its array's key) and a writer for its slot. The
    /// walk starts at the catalog's <c>/OCProperties</c> and at every reachable
    /// <c>/Type /OCG</c>, so a layer that only a <c>/Properties</c> or <c>/OC</c>
    /// entry names is reached too. It does not enter a stream or the page tree.
    /// </summary>
    internal static List<(string Key, string Text, Action<string> Write)> OptionalContentStrings(PdfDocument document)
    {
        var found = new List<(string, string, Action<string>)>();
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(PdfObject Node, string Key)>(
            Excise.Core.Redaction.RedactionFeatureStripper.ReachableDictionaries(document)
                .Where(d => d.GetNameOrNull("Type") == "OCG")
                .Select(d => ((PdfObject)d, "OCG")));
        if (document.Catalog.GetOptional("OCProperties") is { } properties) stack.Push((properties, "OCProperties"));

        while (stack.Count > 0)
        {
            var (node, key) = stack.Pop();
            switch (document.Resolve(node))
            {
                case PdfStream:
                    break;
                case PdfDictionary dict when dict.GetNameOrNull("Type") is not ("Page" or "Pages") && visited.Add(dict):
                    foreach (var (name, value) in dict)
                        if (document.Resolve(value) is PdfString text)
                            found.Add((name.Value, text.Value, s => dict[name] = new PdfString(s)));
                        else
                            stack.Push((value, name.Value));
                    break;
                case PdfArray array when visited.Add(array):
                    for (var i = 0; i < array.Count; i++)
                    {
                        var index = i;
                        if (document.Resolve(array[i]) is PdfString text)
                            found.Add((key, text.Value, s => array[index] = new PdfString(s)));
                        else
                            stack.Push((array[i], key));
                    }
                    break;
            }
        }
        return found;
    }

    /// <summary>
    /// The <see cref="OptionalContentStrings"/> a person wrote: a tool-written
    /// <c>/Creator</c> and a <c>/Lang</c> tag are left out, as recovery leaves out
    /// <c>/Info /Producer</c>. The scrub still cuts the term from them.
    /// </summary>
    internal static IEnumerable<(string Key, string Text, Action<string> Write)> OptionalContentLabels(PdfDocument document) =>
        OptionalContentStrings(document).Where(s => s.Key is not ("Creator" or "Lang"));

    private static bool ScrubAnnotationContents(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;

        for (int i = 1; i <= document.PageCount; i++)
        {
            var page = document.GetPage(i);
            if (document.Resolve(page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance) is not PdfArray annots)
                continue;

            foreach (var annotObj in annots)
            {
                if (document.Resolve(annotObj) is not PdfDictionary annot) continue;
                if (document.RedactionLedger.Kept?.Holds(annot) == true) continue;   // #2567

                // /Contents is the comment text; /T is the author-supplied title;
                // /RC is the RICH-TEXT variant of the comment (§12.7.3.4 / §12.5.6.2)
                // — an XHTML string that RESTATES /Contents and is a separate carrier.
                // #1185: a /Text sticky note kept "sticky note test1" in /RC after
                // /Contents was scrubbed, an intra-annotation asymmetry exactly like
                // the /A /URI one below. Excising the term from the raw string works
                // whether the value is plain or XHTML markup.
                // /Subj is the "subject" text string on markup annotations (Table 170,
                // §12.5.6.2) — a separate free-text carrier from /Contents, not scrubbed
                // by anything before this. /OverlayText is Redact-specific (Table 192,
                // §12.5.6.23): the text a viewer draws over the redacted region when no
                // /RO overlay form is present — the annotation's OWN stated replacement
                // text, and until this fix nothing in the codebase read it at all.
                var contentsCut = false;
                foreach (var key in new[] { "Contents", "T", "Subj", "OverlayText" })
                {
                    var value = ResolveStringOrNull(document, annot, key);
                    if (!scrub.TryApply(value, out var scrubbed)) continue;

                    if (scrubbed.Length == 0)
                        annot.Remove(key);
                    else
                        annot[key] = new PdfString(scrubbed);

                    contentsCut |= key == "Contents";
                    changed = true;
                }
                changed |= DropRichText(document, annot, "RC", scrub, contentsCut);

                changed |= RemoveMatchingPreviewCopy(document, annot, scrub);

                changed |= ScrubCaptionsAndOptions(document, annot, scrub);

                // #1155 scrubbed the link annotation's /A /URI from HERE, because
                // a link restates its /Contents in its URI and the two must not
                // diverge. #1168 then gave URI actions their own complete walk
                // (ScrubActionUris), which reaches every annotation's /A as well
                // — so this call had become a duplicate.
                //
                // #1188/#1169 makes the duplicate actively WRONG rather than
                // merely redundant: scrubbing the URI under the ANNOTATIONS
                // carrier's scrub context applied the Annotations carrier's mode
                // and scope to a URI. Setting ActionUris to RemoveWhole or
                // ReportOnly (the whole point of #1169 — a known URL's residue
                // reveals the term) was silently overridden by Annotations=Strip,
                // and turning ActionUris OFF still stripped the URI while the
                // report said the carrier was disabled. The ActionUris stage now
                // owns every /URI, so its flag and its mode both mean what they
                // say.
            }
        }

        return changed;
    }

    /// <summary>A widget's button captions and a choice field's options (#1194).</summary>
    private static bool ScrubCaptionsAndOptions(PdfDocument document, PdfDictionary annot, CarrierScrub scrub)
    {
        var changed = false;
        // #1194: the widget's appearance-characteristics captions (/MK /CA
        // normal, /AC down, /RC rollover — §12.5.6.19 / §12.7.4.3) are the
        // button's visible LABEL, a separate string carrier. issue15053 kept
        // "This Button can be toggled" in /MK /CA after /V was scrubbed.
        if (document.Resolve(annot.GetOptional("MK") ?? PdfNull.Instance) is PdfDictionary mk)
        {
            foreach (var capKey in new[] { "CA", "AC", "RC" })
            {
                var cap = (document.Resolve(mk.GetOptional(capKey) ?? PdfNull.Instance) as PdfString)?.Value;
                if (!scrub.TryApply(cap, out var scrubbedCap)) continue;
                mk[capKey] = new PdfString(scrubbedCap);
                changed = true;
            }
        }

        // #1194: a choice field's /Opt is the list of selectable options
        // (§12.7.4.4) — an array of strings OR [export, display] pairs.
        // listbox_form kept "Saskatchewan" in /Opt after redaction; the
        // find-step never saw it (not page content). Excise the term from
        // each option string, keeping the array structure so the form is
        // not corrupted. /Opt may sit on the widget (merged) or the parent
        // field.
        var optHolder = annot.ContainsKey("Opt") ? annot
            : document.Resolve(annot.GetOptional("Parent") ?? PdfNull.Instance) as PdfDictionary;
        if (optHolder != null &&
            document.Resolve(optHolder.GetOptional("Opt") ?? PdfNull.Instance) is PdfArray opt)
        {
            for (var oi = 0; oi < opt.Count; oi++)
            {
                var item = document.Resolve(opt[oi]);
                if (item is PdfString os)
                {
                    if (scrub.TryApply(os.Value, out var so)) { opt[oi] = new PdfString(so); changed = true; }
                }
                else if (item is PdfArray pair)   // [export, display]
                {
                    for (var pi = 0; pi < pair.Count; pi++)
                        if (document.Resolve(pair[pi]) is PdfString ps
                            && scrub.TryApply(ps.Value, out var sp))
                        {
                            pair[pi] = new PdfString(sp);
                            changed = true;
                        }
                }
            }
        }
        return changed;
    }

    /// <summary>
    /// macOS Preview keeps a private second copy of an annotation it edited under
    /// <c>/AAPL:AKExtras</c>: a plain annotation dictionary and a base64 keyed archive,
    /// each able to restate <c>/Contents</c>. The copy goes whole when it holds the term;
    /// the annotation itself, which every reader uses, stays.
    /// </summary>
    private static bool RemoveMatchingPreviewCopy(PdfDocument document, PdfDictionary annot, CarrierScrub scrub)
    {
        const string key = "AAPL:AKExtras";
        if (document.Resolve(annot.GetOptional(key) ?? PdfNull.Instance) is not PdfDictionary extras) return false;

        var copy = document.Resolve(extras.GetOptional("AAPL:AKPDFAnnotationDictionary") ?? PdfNull.Instance) as PdfDictionary;
        var hit = false;
        foreach (var entry in extras.Concat(copy ?? new PdfDictionary()))
        {
            if (document.Resolve(entry.Value) is not PdfString text) continue;
            hit |= scrub.TryApply(text.Value, out _);

            // Archive strings are ASCII or big-endian UTF-16 at any byte offset.
            var archive = new byte[text.Value.Length];
            if (!Convert.TryFromBase64String(text.Value, archive, out var length)) continue;
            hit |= scrub.TryApply(System.Text.Encoding.Latin1.GetString(archive, 0, length), out _);
            hit |= scrub.TryApply(System.Text.Encoding.BigEndianUnicode.GetString(archive, 0, length), out _);
            hit |= length > 1 && scrub.TryApply(System.Text.Encoding.BigEndianUnicode.GetString(archive, 1, length - 1), out _);
        }
        return hit && annot.Remove(key);
    }

    /// <summary>
    /// #1155 — excise the term from a URI action's <c>/URI</c> string (§12.6.4.7),
    /// following the <c>/Next</c> chain (§12.6.3) so a term in a chained action is
    /// reached too. The action may be an indirect reference or an array of them.
    /// </summary>
    private static bool ScrubUriAction(
        PdfDocument document, PdfObject? actionObj, CarrierScrub scrub)
    {
        var changed = false;
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<PdfObject?>();
        stack.Push(actionObj);

        while (stack.Count > 0)
        {
            var resolved = document.Resolve(stack.Pop() ?? PdfNull.Instance);
            if (resolved is PdfArray arr)
            {
                if (!visited.Add(arr)) continue; // #2647: an array can hold itself
                foreach (var a in arr) stack.Push(a);
                continue;
            }
            if (resolved is not PdfDictionary action || !visited.Add(action)) continue;

            // #1169: this is the carrier where Strip can REVEAL the term --
            // https://www.irs.gov/your-account minus "your" reads back as
            // https://www.irs.gov/-account to anyone who knows the site. Under
            // RemoveWhole the whole /URI goes instead, leaving no surrounding
            // structure to reconstruct from.
            var uri = ResolveStringOrNull(document, action, "URI");
            if (scrub.TryApply(uri, out var scrubbed))
            {
                if (scrubbed.Length == 0)
                    action.Remove("URI");
                else
                    action["URI"] = new PdfString(scrubbed);
                changed = true;
            }

            stack.Push(action.GetOptional("Next"));
        }

        return changed;
    }

    /// <summary>
    /// #1168 — a URI action (§12.6.4.7) can restate a redacted term in its
    /// <c>/URI</c> far from a page annotation's <c>/A</c>, which #1155 covered.
    /// This reaches every OTHER action-dictionary location the spec allows one
    /// in: catalog <c>/OpenAction</c> and <c>/AA</c> (§12.6), each page's
    /// <c>/AA</c>, each annotation's <c>/A</c> and <c>/AA</c> (§12.6.3), each
    /// AcroForm field's <c>/A</c> and <c>/AA</c> (walking <c>/Kids</c>), and each
    /// outline item's <c>/A</c> (§12.3.3). Every hit routes through
    /// <see cref="ScrubUriAction"/>, which already follows the <c>/Next</c> chain
    /// and dedups — re-scrubbing the annotation <c>/A</c> that
    /// <see cref="ScrubAnnotationContents"/> already handled is a harmless no-op
    /// (the term is gone), so this owns the complete set without the two methods
    /// having to agree on annotation enumeration.
    /// </summary>
    private static bool ScrubActionUris(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        var catalog = document.Catalog;

        // Catalog-level: /OpenAction (may instead be a destination array, which
        // has no /URI — ScrubUriAction ignores it) and document /AA.
        changed |= ScrubUriAction(document, catalog?.GetOptional("OpenAction"), scrub);
        changed |= ScrubAdditionalActions(document, catalog?.GetOptional("AA"), scrub);

        // Every page and its annotations.
        for (int i = 1; i <= document.PageCount; i++)
        {
            var page = document.GetPage(i);
            changed |= ScrubAdditionalActions(document, page.Dictionary.GetOptional("AA"), scrub);

            if (document.Resolve(page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance) is PdfArray annots)
                foreach (var annotObj in annots)
                    if (document.Resolve(annotObj) is PdfDictionary annot)
                    {
                        changed |= ScrubUriAction(document, annot.GetOptional("A"), scrub);
                        changed |= ScrubAdditionalActions(document, annot.GetOptional("AA"), scrub);
                    }
        }

        // AcroForm fields — a non-terminal field carries no widget on a page, so
        // the annotation walk above does not reach it. Walk /Fields and /Kids.
        if (document.Resolve(catalog?.GetOptional("AcroForm") ?? PdfNull.Instance) is PdfDictionary acro
            && document.Resolve(acro.GetOptional("Fields") ?? PdfNull.Instance) is PdfArray fields)
        {
            var fieldStack = new Stack<PdfObject>();
            foreach (var f in fields) fieldStack.Push(f);
            var visitedFields = new HashSet<PdfDictionary>();
            var guard = 0;
            while (fieldStack.Count > 0 && guard++ < 100_000)
            {
                if (document.Resolve(fieldStack.Pop()) is not PdfDictionary field || !visitedFields.Add(field)) continue;
                changed |= ScrubUriAction(document, field.GetOptional("A"), scrub);
                changed |= ScrubAdditionalActions(document, field.GetOptional("AA"), scrub);
                if (document.Resolve(field.GetOptional("Kids") ?? PdfNull.Instance) is PdfArray kids)
                    foreach (var k in kids) fieldStack.Push(k);
            }
        }

        // Outline items — /A can be a URI action; ScrubOutlines only touches /Title.
        foreach (var item in OutlineItems(document))
            changed |= ScrubUriAction(document, item.GetOptional("A"), scrub);

        return changed;
    }

    /// <summary>
    /// #1168 — an additional-actions (<c>/AA</c>) dictionary (§12.6.3) maps
    /// trigger names (<c>/E</c>, <c>/X</c>, <c>/WC</c>, …) to action dictionaries.
    /// Scrub the URI of each entry's action (and its <c>/Next</c> chain).
    /// </summary>
    private static bool ScrubAdditionalActions(PdfDocument document, PdfObject? aaObj, CarrierScrub scrub)
    {
        if (document.Resolve(aaObj ?? PdfNull.Instance) is not PdfDictionary aa) return false;
        var changed = false;
        foreach (var key in aa.Keys)
            changed |= ScrubUriAction(document, aa.GetOptional(key.Value), scrub);
        return changed;
    }
}
