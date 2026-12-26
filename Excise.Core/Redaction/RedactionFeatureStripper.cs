using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// The output-profile removals (#1586): the parts of a document that a
/// redaction takes out WHOLE, because a term scrub cannot make them safe.
/// </summary>
/// <remarks>
/// <para><b>Why removal and not a scrub.</b> Each carrier here fails the term
/// scrub for a structural reason, not because nobody got round to it:</para>
/// <list type="bullet">
///   <item><b>JavaScript</b> can compute the redacted string rather than
///     contain it (<c>"Zan" + "zibar"</c>), so no substring match can find
///     it — and #1581 measured four separate places the scrub never even
///     reached.</item>
///   <item><b>Launch / SubmitForm / ImportData / GoToR / GoToE</b> name
///     something outside the file; the name itself is the leak (#1581's
///     <c>launch-action</c> trap) and a stripped filename reveals its own
///     length and shape.</item>
///   <item><b>/PieceInfo</b> is a producer's PRIVATE dictionary with no
///     schema — there is nothing to parse, and #1583 measured a draft of the
///     page text sitting in one.</item>
///   <item><b>/Thumb</b> is a picture of the page as it was BEFORE the
///     redaction, and nothing regenerates it.</item>
///   <item><b>Content in OFF optional-content layers</b> and <b>appearance
///     streams of hidden annotations</b> are invisible to the person doing the
///     review and fully readable to every tool.</item>
///   <item><b>/Info and XMP</b> admit custom keys and custom schemas, so a
///     targeted scrub must know names a producer is free to invent — #1583's
///     <c>info-custom-key</c> trap is exactly that.</item>
/// </list>
///
/// <para><b>One stripper, both entry points.</b> <c>RedactText</c> and
/// <c>RedactArea</c>/<c>RedactAreas</c> call this, so the profile cannot be
/// honoured on one path and forgotten on the other — the #896 lesson (a safe
/// option that existed in one front end meant every other caller silently got
/// the unsafe one).</para>
///
/// <para><b>Everything is counted and reported.</b> These removals happen
/// without a term match, so the only thing standing between them and "the tool
/// mangled my document" is the report — see
/// <see cref="RedactedFeatureRemoval"/>.</para>
///
/// <para>Each removal family has its own owner. This type orders those
/// owners and keeps the call surface both entry points already use.</para>
/// </remarks>
internal static class RedactionFeatureStripper
{
    internal const string CutItemsRow = StructureTreeObjectCut.CutItemsRow;

    internal static readonly string[] SignerKeys = SignatureDictionaryRemover.SignerKeys;

    /// <summary>
    /// Apply <paramref name="options"/>' profile removals to
    /// <paramref name="document"/>, in place. Returns one row per feature that
    /// was actually present and removed; a feature the document does not have
    /// produces no row.
    /// </summary>
    /// <remarks>
    /// ⚠️ Never throws for a malformed document, and never skips in silence
    /// (CLAUDE.md rule 6): what a pass cannot reach is added to
    /// <paramref name="refusals"/>, which makes <c>IsCleanSuccess</c> false. That
    /// covers the form flatten, whose promise is that no interactive object
    /// survives (#1857, #1881); a form XObject the hidden-layer pass cannot read
    /// (#1866), cannot write back, or reaches only below
    /// <see cref="HiddenOptionalContentRemover.MaxHiddenFormNesting"/>; a page whose content it cannot read or
    /// write back; an XObject it cannot prove unused (#1868, #1872); and a page
    /// the page tree cannot give. <paramref name="isLayerToRemove"/> decides, by an
    /// unresolved <c>/OC</c> entry, which layers the hidden-layer pass takes; null
    /// for every one that is off. A group in <paramref name="layersToKeep"/> stays
    /// defined, whatever content of it goes. The graph walks (actions and their
    /// <c>/Next</c> chains, field names, <see cref="ReachableDictionaries"/>)
    /// have no depth cap to hit: each is a worklist with a visited set.
    /// </remarks>
    internal static IReadOnlyList<RedactedFeatureRemoval> Apply(
        PdfDocument document, RedactionOptions options, ICollection<CarrierResult> refusals,
        Func<PdfObject, bool>? isLayerToRemove = null, IReadOnlySet<PdfDictionary>? layersToKeep = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);

        var rows = new List<RedactedFeatureRemoval>();
        var invalidate = PdfDocumentDerivedStateScope.None;

        void Row(string feature, int count, string? detail = null)
        {
            if (count > 0) rows.Add(new RedactedFeatureRemoval(feature, count, detail));
        }

        // ONE object-graph walk per strip, shared by the two passes that need
        // it (#1586). Both used to call ReachableDictionaries themselves, which
        // on the GUI Apply-All path — one RedactArea per redaction — meant two
        // whole-document walks PER REDACTION. Lazy, so a document with neither
        // pass enabled pays nothing.
        List<PdfDictionary>? reachableCache = null;
        List<PdfDictionary> Reachable() => reachableCache ??= ReachableDictionaries(document);

        if (options.RemoveScripts || options.RemoveExternalActions)
        {
            var (scripts, external, reanchored) = RedactionActionRemover.RemoveActions(
                document, options.RemoveScripts, options.RemoveExternalActions,
                options.KeepAttachments, Reachable());
            Row("JavaScript action(s)", scripts);
            Row("external-effect action(s)", external,
                "Launch/SubmitForm/ImportData/GoToR/GoToE; internal navigation kept");
            Row("embedded file(s) re-anchored at document level", reanchored,
                "their /GoToE or /Launch action was removed and KeepAttachments was requested");
            if (scripts + external > 0)
                invalidate |= PdfDocumentDerivedStateScope.CatalogActionsAndNames;
            if (reanchored > 0)
                invalidate |= PdfDocumentDerivedStateScope.Attachments;
        }

        if (options.RemovePieceInfo)
            Row("/PieceInfo private application data", RedactionPieceInfoRemover.RemovePieceInfo(document, Reachable()));

        if (options.RemoveThumbnails)
            Row("page thumbnail image(s)", RedactionPieceInfoRemover.RemoveThumbnails(document));

        if (options.StripDocumentMetadata)
            Row("picture(s) with metadata of their own", PictureMetadataRemover.RemovePictureMetadata(Reachable(), refusals),
                "camera data, captions and comments stored inside a JPEG or JPEG 2000 picture; the picture itself is unchanged");

        // Every annotation a pass below takes off its page, for CutRemovedAnnotations (#2045).
        var removedAnnots = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        if (options.RemoveHiddenAnnotationAppearances)
        {
            Row("hidden annotation appearance stream(s)", HiddenAnnotationRemover.RemoveHiddenAppearances(document));
            // #1799: the appearance is only one carrier. A Hidden/NoView annotation's
            // /Contents, /RC, /Subj and /T are invisible to the reviewer and readable
            // by every other tool, so the annotation goes with them.
            var (droppedAnnots, scrubbedAnnots) = HiddenAnnotationRemover.RemoveHiddenAnnotationText(
                document, options.KeepAttachments, removedAnnots);
            Row("hidden annotation(s) removed", droppedAnnots,
                "Hidden or NoView flag set; markup annotations only");
            Row("hidden widget/link annotation text carrier(s) scrubbed", scrubbedAnnots,
                "the annotation stays: a hidden form field is still a field");
        }

        // Gated on IncludeHiddenLayers as well: that flag is the caller saying
        // whether a hidden layer is in scope at all. A caller who asked NOT to
        // reach into hidden layers (because the layer is legitimate content
        // they want kept) must not have those layers DELETED instead — that
        // would be the opposite of what they asked for, which is worse than
        // either answer on its own.
        var dropped = new HashSet<int>();
        var unreadableForms = new Dictionary<int, CarrierResult>();
        if (options.RemoveHiddenLayerContent && options.IncludeHiddenLayers)
        {
            var (spans, groups) = HiddenOptionalContentRemover.RemoveHiddenOptionalContent(document, dropped, unreadableForms, refusals,
                isLayerToRemove ?? (oc => !OptionalContentVisibility.IsVisibleByDefault(document, oc)), layersToKeep);
            Row("hidden optional-content span(s)", spans,
                "content in layers that are OFF in the default configuration");
            Row("hidden optional-content group(s)", groups);
            if (spans + groups > 0)
                invalidate |= PdfDocumentDerivedStateScope.OptionalContent;
        }

        // ── Maximum ─────────────────────────────────────────────────────────
        if (options.RemoveBookmarks && document.Catalog.GetOptional("Outlines") != null)
        {
            document.Catalog.Remove("Outlines");
            Row("document outline (bookmarks)", 1);
        }

        if (options.RemoveLinkAnnotations || options.RemoveMarkupAnnotations)
        {
            var (links, markup, reanchoredFromAnnots) = MaximumInteractiveRemover.RemoveAnnotations(
                document, options.RemoveLinkAnnotations, options.RemoveMarkupAnnotations,
                options.KeepAttachments, removedAnnots);
            Row("link annotation(s)", links);
            Row("comment/markup annotation(s)", markup);
            Row("embedded file(s) re-anchored at document level", reanchoredFromAnnots,
                "their FileAttachment/Sound/Movie annotation was removed and KeepAttachments "
                + "was requested");
            if (reanchoredFromAnnots > 0) invalidate |= PdfDocumentDerivedStateScope.Attachments;
        }

        // #2045: off the page is not out of the file while the structure tree names it.
        var cutItems = removedAnnots.Count > 0 ? StructureTreeObjectCut.CutRemovedAnnotations(document, Reachable(), removedAnnots, refusals) : 0;

        // #2042: the rewrite voids a certification; before the flatten, so Maximum's /Legal goes too.
        if (options.RemoveVoidedCertification && Excise.Core.Signatures.CertificationStripper.HasCertification(document))
        {
            var certification = Excise.Core.Signatures.CertificationStripper.Strip(document);
            Row("certification entry(ies) voided by the rewrite", certification.Count,
                Excise.Core.Signatures.CertificationStripper.Summary + " " + string.Join("; ", certification));
        }

        // Before the name strip (#1857): the flatten removes /AcroForm, names and all.
        if (options.FlattenInteractiveContent)
        {
            var (flattened, signatures, unpainted, formRemains) = MaximumInteractiveRemover.FlattenInteractive(document);
            Row("interactive object(s) flattened into the page", flattened);
            Row("signature field(s) removed", signatures,
                "a redacted copy cannot keep a valid signature; its appearance was not painted");
            Row("form widget(s) removed without being painted", unpainted,
                "widgets the flattener could not paint, such as a widget outside /AcroForm");
            if (formRemains)
                refusals.Add(new CarrierResult("/AcroForm", false,
                    "the form could not be flattened, so its field dictionaries and their values are still in the file"));
            var (signatureDictionaries, dss) = SignatureDictionaryRemover.RemoveSignatures(document, Reachable().Any(SignatureDictionaryRemover.IsSignatureDictionary), refusals);
            Row("signature dictionary(ies) removed", signatureDictionaries,
                "each named its signer; its /Perms entry (DocMDP, UR3) and every other reference to it went too");
            Row("/DSS document security store", dss, "the certificates, OCSP responses and CRLs that name the signers");
            // #1881: after RemoveSignatures, whose walk reaches a signature through its widget.
            if (!formRemains) cutItems += StructureTreeObjectCut.CutFormObjects(document, Reachable(), refusals);
        }

        if (options.RemoveFieldNames)
            Row("form field name(s) and tooltip(s)", MaximumInteractiveRemover.RemoveFieldNames(document));

        // #1868: last, because the passes above remove drawers too (an
        // annotation and its appearance, a widget the flatten did not paint).
        // With no row they removed nothing, so the walk they shared still holds.
        var (freed, cutXObjects) = UndrawnXObjectPruner.PruneUndrawnXObjects(document,
            rows.Count == 0 && cutItems == 0 && reachableCache != null ? reachableCache : ReachableDictionaries(document), dropped, refusals);
        Row("XObject(s) drawn only in hidden optional content", freed.Count(dropped.Contains));
        Row("XObject(s) no content stream draws", freed.Count(n => !dropped.Contains(n)),
            "filed in a /Resources /XObject that no content stream left in the file invokes, or invoked with no "
            + "/Subtype a reader draws (neither /Form nor /Image), so no reader shows it");
        Row(CutItemsRow, cutItems + cutXObjects,
            "an /OBJR or /MCR that named a removed annotation, a flattened form field or an XObject no content stream draws, "
            + "and would have kept it and its text in the file");
        foreach (var (form, row) in unreadableForms)
            if (!freed.Contains(form)) refusals.Add(row);

        // Every pass above walks the pages through SafePages, which skips one the
        // page tree cannot give: none of them reached it.
        for (var i = 1; i <= document.PageCount; i++)
        {
            try { document.GetPage(i); }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                refusals.Add(new CarrierResult($"page {i}", false,
                    "it could not be read from the page tree, so the output-profile removals did not reach it"));
            }
        }

        if (invalidate != PdfDocumentDerivedStateScope.None)
            document.InvalidateDerivedState(invalidate);

        return rows;
    }

    /// <summary>
    /// The wholesale <c>/Info</c> + XMP strip, as its OWN phase (#1586).
    /// Returns the report row, or null when there was nothing to remove.
    /// </summary>
    /// <remarks>
    /// <para><b>Why it is not part of <see cref="Apply"/>.</b> Two orderings
    /// pull in opposite directions. The metadata strip must run EARLY — before
    /// the carrier term-scrub, which would otherwise report having scrubbed
    /// values this deletes outright, and before #1499's per-widget appearance
    /// decision, which reads <c>PdfDocument.TargetsPdfA</c> from the packet
    /// this rewrites. The rest of the strip must run LATE on the area path,
    /// because removing an external action can ORPHAN the embedded file it
    /// pointed at (a <c>/GoToE</c> link's <c>/T</c> target), and a caller who
    /// passed <c>KeepAttachments</c> is owed that file in the attachment
    /// report rather than quietly short by one. Measured: it made
    /// <c>AttachmentRedactionTests</c> see 5 files where the fixture has
    /// 6.</para>
    /// <para><c>ScrubDocumentCarriers: false</c> means "the caller handles the
    /// document-level carriers itself" (#896), and <c>/Info</c> and XMP are
    /// two of them — so this respects that opt-out rather than deleting
    /// metadata behind the back of a caller who said it would do the scrub.
    /// Nothing else in this class is a carrier scrub, so nothing else is gated
    /// on it.</para>
    /// </remarks>
    internal static RedactedFeatureRemoval? ApplyMetadataStrip(
        PdfDocument document, RedactionOptions options, string placeholderTitle = PdfUaIdentityXmp.PlaceholderTitle)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);

        if (!options.StripDocumentMetadata || !options.ScrubDocumentCarriers) return null;
        if (!HasDocumentMetadata(document)) return null;

        var preserved = document.ScrubMetadataPreservingPdfAIdentity(scrubAttachments: false, placeholderTitle);
        return new RedactedFeatureRemoval(
            "document /Info dictionary and XMP metadata packet", 1,
            preserved
                ? "the PDF/A and/or PDF/UA identification was retained (#1507/#1586)"
                : null);
    }

    /// <summary>
    /// Whether <paramref name="options"/> removes the accessibility and
    /// interactive structure — what
    /// <see cref="RedactionReport.AccessibilityAndInteractivityRemoved"/>
    /// reports. Read from the FLAGS, not from
    /// <see cref="RedactionOptions.Profile"/>, so a hand-built option set that
    /// does the same damage says so too.
    /// </summary>
    internal static bool DestroysAccessibility(RedactionOptions options) =>
        options.FlattenInteractiveContent || options.RemoveFieldNames
        || options.RemoveBookmarks || options.RemoveLinkAnnotations
        || options.RemoveMarkupAnnotations;

    /// <summary>
    /// Whether the document has anything for the wholesale metadata strip to
    /// take. Checked so a document with no metadata produces no removal row —
    /// a report row for a removal that removed nothing trains people to ignore
    /// the rows.
    /// </summary>
    private static bool HasDocumentMetadata(PdfDocument document)
    {
        if (document.Catalog.GetOptional("Metadata") != null) return true;
        if (document.Info is not { } info) return document.ObjectMetadata().Count > 0;
        // /CreationDate and /ModDate alone are what the strip's own key list
        // clears; any entry counts, because a producer can put text in any key
        // (#1583's info-custom-key trap is /CaseName).
        return info.Count > 0 || document.ObjectMetadata().Count > 0;
    }

    internal static bool IsFormObject(PdfDictionary d) => RedactionObjectGraph.IsFormObject(d);

    internal static int CutRemovedAnnotations(
        PdfDocument document, HashSet<PdfDictionary> removed, ICollection<CarrierResult> refusals)
        => StructureTreeObjectCut.CutRemovedAnnotations(document, removed, refusals);

    internal static RedactedFeatureRemoval? RemoveVoidedSignatures(
        PdfDocument document, RedactionOptions options, ICollection<CarrierResult> refusals)
        => SignatureDictionaryRemover.RemoveVoidedSignatures(document, options, refusals);

    internal static (int Signatures, int Dss) RemoveSignatures(
        PdfDocument document, bool hadSignatures, ICollection<CarrierResult> refusals)
        => SignatureDictionaryRemover.RemoveSignatures(document, hadSignatures, refusals);

    internal static bool IsSignatureDictionary(PdfDictionary dict) =>
        SignatureDictionaryRemover.IsSignatureDictionary(dict);

    internal static List<PdfDictionary> SignatureDictionaries(PdfDocument document) =>
        SignatureDictionaryRemover.SignatureDictionaries(document);

    internal static IEnumerable<byte[]> CertificateData(PdfDocument document, IEnumerable<PdfDictionary> signatures) =>
        SignatureDictionaryRemover.CertificateData(document, signatures);

    internal static int CountUnlinkedAlternateText(PdfDocument document) =>
        UnlinkedAlternateText.CountUnlinkedAlternateText(document);

    internal static (int Refused, int Removed) ResolveUnlinkedAlternateText(
        PdfDocument document, RedactionOptions options)
        => UnlinkedAlternateText.ResolveUnlinkedAlternateText(document, options);

    internal static List<string> DoOperandNames(byte[] bytes) => UndrawnXObjectPruner.DoOperandNames(bytes);

    internal static List<PdfDictionary> ReachableDictionaries(PdfDocument document) =>
        RedactionObjectGraph.ReachableDictionaries(document);
}
