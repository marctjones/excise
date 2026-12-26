using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Content;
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
/// </remarks>
internal static class RedactionFeatureStripper
{
    /// <summary>Actions whose whole point is to reach outside this document.</summary>
    private static readonly string[] ExternalActionTypes =
        { "Launch", "SubmitForm", "ImportData", "GoToR", "GoToE" };

    /// <summary>§12.5.3 Table 165: Hidden (bit 2) and NoView (bit 6).</summary>
    private const int AnnotationFlagHidden = 1 << 1;
    private const int AnnotationFlagNoView = 1 << 5;

    /// <summary>
    /// §12.5.6.2 markup annotations, plus the Popup that belongs to one. A
    /// Redact annotation is NOT here: it is the instruction, and removing it is
    /// the job of the redaction that applies it.
    /// </summary>
    private static readonly HashSet<string> MarkupSubtypes = new(StringComparer.Ordinal)
    {
        "Text", "FreeText", "Line", "Square", "Circle", "Polygon", "PolyLine",
        "Highlight", "Underline", "Squiggly", "StrikeOut", "Stamp", "Caret",
        "Ink", "Popup", "FileAttachment", "Sound", "Movie",
    };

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
    /// <see cref="MaxHiddenFormNesting"/>; a page whose content it cannot read or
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
            var (scripts, external, reanchored) = RemoveActions(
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
            Row("/PieceInfo private application data", RemovePieceInfo(document, Reachable()));

        if (options.RemoveThumbnails)
            Row("page thumbnail image(s)", RemoveThumbnails(document));

        if (options.StripDocumentMetadata)
            Row("picture(s) with metadata of their own", RemovePictureMetadata(Reachable(), refusals),
                "camera data, captions and comments stored inside a JPEG or JPEG 2000 picture; the picture itself is unchanged");

        // Every annotation a pass below takes off its page, for CutRemovedAnnotations (#2045).
        var removedAnnots = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        if (options.RemoveHiddenAnnotationAppearances)
        {
            Row("hidden annotation appearance stream(s)", RemoveHiddenAppearances(document));
            // #1799: the appearance is only one carrier. A Hidden/NoView annotation's
            // /Contents, /RC, /Subj and /T are invisible to the reviewer and readable
            // by every other tool, so the annotation goes with them.
            var (droppedAnnots, scrubbedAnnots) = RemoveHiddenAnnotationText(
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
            var (spans, groups) = RemoveHiddenOptionalContent(document, dropped, unreadableForms, refusals,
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
            var (links, markup, reanchoredFromAnnots) = RemoveAnnotations(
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
        var cutItems = removedAnnots.Count > 0 ? CutRemovedAnnotations(document, Reachable(), removedAnnots, refusals) : 0;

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
            var (flattened, signatures, unpainted, formRemains) = FlattenInteractive(document);
            Row("interactive object(s) flattened into the page", flattened);
            Row("signature field(s) removed", signatures,
                "a redacted copy cannot keep a valid signature; its appearance was not painted");
            Row("form widget(s) removed without being painted", unpainted,
                "widgets the flattener could not paint, such as a widget outside /AcroForm");
            if (formRemains)
                refusals.Add(new CarrierResult("/AcroForm", false,
                    "the form could not be flattened, so its field dictionaries and their values are still in the file"));
            var (signatureDictionaries, dss) = RemoveSignatures(document, Reachable().Any(IsSignatureDictionary), refusals);
            Row("signature dictionary(ies) removed", signatureDictionaries,
                "each named its signer; its /Perms entry (DocMDP, UR3) and every other reference to it went too");
            Row("/DSS document security store", dss, "the certificates, OCSP responses and CRLs that name the signers");
            // #1881: after RemoveSignatures, whose walk reaches a signature through its widget.
            if (!formRemains) cutItems += CutFormObjects(document, Reachable(), refusals);
        }

        if (options.RemoveFieldNames)
            Row("form field name(s) and tooltip(s)", RemoveFieldNames(document));

        // #1868: last, because the passes above remove drawers too (an
        // annotation and its appearance, a widget the flatten did not paint).
        // With no row they removed nothing, so the walk they shared still holds.
        var (freed, cutXObjects) = PruneUndrawnXObjects(document,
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

    // ───────────────────────── actions ─────────────────────────

    /// <summary>
    /// Remove every removable action reachable from the document, by WALKING
    /// THE OBJECT GRAPH rather than visiting a list of known locations.
    /// </summary>
    /// <remarks>
    /// <para>The enumerate-the-locations approach is what #1581 is: the old
    /// <c>PdfDocumentSanitizer.ScrubJavaScript</c> knew about the document
    /// JavaScript name tree, <c>/OpenAction</c> and the catalog <c>/AA</c>, and
    /// four traps sat in the places it did not know about — a widget's
    /// <c>/AA /K</c>, a widget's <c>/AA /F</c> holding the script as a STREAM,
    /// a non-terminal field's <c>/A</c>, and a link's <c>/Launch /F</c>. A new
    /// location invented by a producer would have made a fifth.</para>
    /// <para>So: every reachable dictionary is asked whether it holds an action
    /// slot (<c>/A</c>, <c>/AA</c>, <c>/OpenAction</c>), and the <c>/Next</c>
    /// chain of each SURVIVING action is pruned too — a kept <c>/GoTo</c>
    /// whose <c>/Next</c> is a script would otherwise run the script.</para>
    /// </remarks>
    /// <param name="keepAttachments">
    /// When true, an embedded file that the REMOVED action was the only route
    /// to is re-anchored on the catalog <c>/AF</c> array instead of being
    /// silently orphaned.
    /// </param>
    /// <remarks>
    /// <para><b>Why the re-anchoring exists.</b> A <c>/GoToE</c> link's
    /// <c>/T</c> target names an embedded file, and dropping the action drops
    /// the only reference to it — so the file falls out of the saved document.
    /// For the default (attachments are removed anyway) that is fine. For a
    /// caller who passed <c>KeepAttachments</c> it is a silent loss of the
    /// thing they explicitly asked to keep: measured on
    /// <c>AttachmentRedactionTests</c>' all-routes fixture, the attachment
    /// report went from 6 files to 5 with nothing saying which one went or
    /// why.</para>
    /// <para>Re-anchoring keeps both promises — the action is gone, the file
    /// is still there and still listed — and it is REPORTED, because moving an
    /// attachment from an action target to a document-level associated file is
    /// a structural change the caller did not ask for.</para>
    /// </remarks>
    private static (int Scripts, int External, int ReanchoredFiles) RemoveActions(
        PdfDocument document, bool removeScripts, bool removeExternal, bool keepAttachments,
        List<PdfDictionary> reachable)
    {
        int scripts = 0, external = 0;
        // Filespecs reached only through an action we are about to remove.
        var orphanedFileSpecs = new List<PdfObject>();

        void Salvage(PdfDictionary action)
        {
            if (!keepAttachments) return;
            foreach (var spec in FileSpecsUnder(document, action))
                orphanedFileSpecs.Add(spec);
        }

        bool Removable(PdfDictionary action, out bool isScript)
        {
            isScript = action.GetNameOrNull("S") == "JavaScript";
            if (isScript) return removeScripts;
            var type = action.GetNameOrNull("S");
            return removeExternal && type != null && ExternalActionTypes.Contains(type, StringComparer.Ordinal);
        }

        void Count(bool isScript) { if (isScript) scripts++; else external++; }

        // A kept action's /Next chain (§12.6.1) — a list or a single action.
        // Walked with a worklist and a visited set, not recursion with a depth
        // cap: the cap used to stop at 33 actions and leave a script further
        // down the chain in place, unreported. The visited set is the cycle
        // guard (an action whose /Next leads back to itself is pruned once).
        var prunedChains = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        void PruneNext(PdfDictionary head)
        {
            var pending = new Stack<PdfDictionary>();
            pending.Push(head);
            while (pending.TryPop(out var action))
            {
                if (!prunedChains.Add(action)) continue;
                var next = action.GetOptional("Next");
                if (next == null) continue;
                switch (Resolve(document, next))
                {
                    case PdfDictionary single when single.GetOptional("S") != null:
                        if (Removable(single, out var isScript))
                        {
                            Salvage(single);
                            // Drop the rest of the chain with it: the actions after
                            // a removed one were sequenced to run after it, and
                            // re-splicing them would change what the document does
                            // in a way nobody asked for.
                            action.Remove("Next");
                            Count(isScript);
                        }
                        else pending.Push(single);
                        break;

                    case PdfArray array:
                        var keep = new List<PdfObject>();
                        foreach (var item in array)
                        {
                            if (Resolve(document, item) is PdfDictionary a && a.GetOptional("S") != null)
                            {
                                if (Removable(a, out var s)) { Salvage(a); Count(s); continue; }
                                pending.Push(a);
                            }
                            keep.Add(item);
                        }
                        if (keep.Count == 0) action.Remove("Next");
                        else if (keep.Count != array.Count) action["Next"] = new PdfArray(keep);
                        break;
                }
            }
        }

        // One action slot: owner[key] is an action, or (for /AA) a dictionary of
        // event name -> action.
        void PruneSlot(PdfDictionary owner, string key, bool isAdditionalActions)
        {
            var value = owner.GetOptional(key);
            if (value == null) return;
            if (Resolve(document, value) is not PdfDictionary dict) return;

            if (dict.GetOptional("S") != null)
            {
                // A real action. /OpenAction may instead be a destination
                // ARRAY, which Resolve gives us as PdfArray and we never reach.
                if (Removable(dict, out var isScript)) { Salvage(dict); owner.Remove(key); Count(isScript); }
                else PruneNext(dict);
                return;
            }

            if (!isAdditionalActions) return;

            // #2059: a field that formats its value keeps showing it formatted
            // after its script is gone; the term scrub must still know.
            if (dict.GetOptional("F") != null || dict.GetOptional("K") != null)
                document.RedactionLedger.RecordFormatAction(owner);

            // /AA: §12.6.3 Table 197-200 event names. Prune each slot; drop the
            // dictionary when nothing is left, so no empty /AA survives to look
            // like a document that never had one.
            foreach (var eventKey in dict.Keys.Select(k => k.Value).ToList())
                PruneSlot(dict, eventKey, isAdditionalActions: false);
            if (dict.Count == 0) owner.Remove(key);
        }

        foreach (var dict in reachable)
        {
            PruneSlot(dict, "A", isAdditionalActions: false);
            PruneSlot(dict, "AA", isAdditionalActions: true);
            PruneSlot(dict, "OpenAction", isAdditionalActions: false);
        }

        // The document-level JavaScript name tree (§12.6.4.17 /Names
        // /JavaScript): its VALUES are actions the walk above already removed
        // from their own dictionaries, but the tree still names them. Drop the
        // tree — an empty name tree is not a carrier and not navigation.
        if (removeScripts
            && Resolve(document, document.Catalog.GetOptional("Names") ?? PdfNull.Instance)
                is PdfDictionary names
            && names.GetOptional("JavaScript") != null)
        {
            names.Remove("JavaScript");
            scripts++;
            if (names.Count == 0) document.Catalog.Remove("Names");
        }

        return (scripts, external, ReanchorOrphanedFiles(document, orphanedFileSpecs));
    }

    /// <summary>
    /// Every <c>/EF</c>-bearing file specification reachable from
    /// <paramref name="action"/> — a <c>/GoToE</c> <c>/T</c> target, a
    /// <c>/Launch</c> or <c>/ImportData</c> <c>/F</c>, or a <c>/D</c>
    /// destination that names one.
    /// </summary>
    private static IEnumerable<PdfObject> FileSpecsUnder(PdfDocument document, PdfDictionary action)
    {
        var found = new List<PdfObject>();
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        void Walk(PdfObject? value, int depth)
        {
            if (depth > 16 || value == null) return;
            var resolved = Resolve(document, value);
            if (!visited.Add(resolved)) return;
            switch (resolved)
            {
                case PdfDictionary dict:
                    if (dict.GetOptional("EF") != null) { found.Add(value); return; }
                    foreach (var (_, inner) in dict) Walk(inner, depth + 1);
                    break;
                case PdfArray array:
                    foreach (var item in array) Walk(item, depth + 1);
                    break;
            }
        }
        Walk(action, 0);
        return found;
    }

    /// <summary>
    /// Append <paramref name="specs"/> to the catalog <c>/AF</c> array so the
    /// files stay reachable, skipping any that already are.
    /// </summary>
    private static int ReanchorOrphanedFiles(PdfDocument document, List<PdfObject> specs)
    {
        if (specs.Count == 0) return 0;

        var af = Resolve(document, document.Catalog.GetOptional("AF") ?? PdfNull.Instance) as PdfArray;
        var existing = new HashSet<object>(ReferenceEqualityComparer.Instance);
        if (af != null)
            foreach (var item in af) existing.Add(Resolve(document, item));

        var added = 0;
        var target = af ?? new PdfArray();
        foreach (var spec in specs)
        {
            if (!existing.Add(Resolve(document, spec))) continue;
            target.Add(spec);
            added++;
        }
        if (added > 0 && af == null) document.Catalog["AF"] = target;
        return added;
    }

    // ───────────────────────── /PieceInfo, /Thumb ─────────────────────────

    private static int RemovePieceInfo(PdfDocument document, List<PdfDictionary> reachable)
    {
        var removed = 0;
        if (document.Catalog.Remove("PieceInfo")) removed++;
        foreach (var page in SafePages(document))
            if (page.Dictionary.Remove("PieceInfo")) removed++;

        // A form XObject carries /PieceInfo too (§14.5 Table 95), and nothing
        // above reaches one.
        // ⚠️ The list predates the action strip above, so it can hold
        // dictionaries that are now unreachable. Removing /PieceInfo from one
        // of those is a no-op on the output, and re-walking to avoid it would
        // cost the walk this sharing exists to save.
        foreach (var dict in reachable)
            if (dict.GetNameOrNull("Subtype") == "Form" && dict.Remove("PieceInfo"))
                removed++;

        return removed;
    }

    /// <summary>
    /// #1689, #2610: a JPEG or JPEG 2000 picture brings its own metadata into the
    /// PDF: EXIF with the camera and the place, XMP, IPTC captions, comments, and
    /// anything after the picture. No viewer shows it. The compressed picture is not touched.
    /// </summary>
    private static int RemovePictureMetadata(List<PdfDictionary> reachable, ICollection<CarrierResult> refusals)
    {
        var cleared = 0;
        foreach (var image in reachable.OfType<PdfStream>())
        {
            var filters = image.Filters;
            if (filters.Count == 0 || filters[^1] is not ("DCTDecode" or "DCT" or "JPXDecode")) continue;
            var codec = filters[^1] == "JPXDecode" ? "JPXDecode" : "DCTDecode";
            byte[]? stripped;
            try
            {
                var picture = filters.Count == 1 ? image.EncodedData : image.DecodedData;
                stripped = codec == "JPXDecode" ? Jpeg2000Metadata.Strip(picture) : StripJpeg(picture);
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                refusals.Add(new CarrierResult(
                    image.ObjectNumber is { } n ? $"metadata inside picture {n} 0 R" : "metadata inside a picture", false,
                    $"its {(codec == "JPXDecode" ? "JPEG 2000" : "JPEG")} data is damaged, so camera data, captions or comments in it could not be removed"));
                continue;
            }

            if (stripped == null) continue;

            // The colour transform a JPEG is decoded with stays; an outer filter is dropped with its own.
            var parameters = image.GetOptional("DecodeParms");
            if (filters.Count > 1) parameters = parameters is PdfArray all && all.Count == filters.Count ? all[^1] : null;
            image.ReplaceEncoding(stripped, stripped, codec);
            if (parameters is not (null or PdfNull)) image.Set("DecodeParms", parameters);
            cleared++;
        }
        return cleared;

        static byte[]? StripJpeg(byte[] jpeg)
        {
            var stripped = JpegMetadata.Strip(jpeg);
            // Padding after the end marker is not metadata, and an added end marker is not a removal.
            var length = jpeg.Length;
            while (length > 0 && jpeg[length - 1] is 0 or (byte)'\n' or (byte)'\r' or (byte)' ') length--;
            return stripped.Length < length ? stripped : null;
        }
    }

    private static int RemoveThumbnails(PdfDocument document)
    {
        var removed = 0;
        foreach (var page in SafePages(document))
            if (page.Dictionary.Remove("Thumb")) removed++;
        return removed;
    }

    // ───────────────────────── hidden appearances ─────────────────────────

    private static int RemoveHiddenAppearances(PdfDocument document)
    {
        var removed = 0;
        foreach (var annot in Annotations(document))
        {
            var flags = annot.GetInt("F", 0);
            var hidden = (flags & (AnnotationFlagHidden | AnnotationFlagNoView)) != 0;
            // An annotation in an OFF layer is hidden the same way, and by the
            // same argument (invisible to the reviewer, readable to every tool).
            if (!hidden && annot.GetOptional("OC") is { } oc)
                hidden = !OptionalContentVisibility.IsVisibleByDefault(document, oc);
            if (hidden && annot.Remove("AP")) removed++;
        }
        return removed;
    }

    /// <summary>
    /// Text-bearing keys of an annotation dictionary (§12.5.2 Table 170, §12.5.6.2
    /// Table 178): the contents string, its rich-text form and the subject.
    /// <c>/T</c> (author) is added for markup; on a Widget <c>/T</c> is the field
    /// NAME and is not touched here.
    /// </summary>
    private static readonly string[] AnnotationTextKeys = { "Contents", "RC", "Subj" };

    /// <summary>
    /// #1799: drop every Hidden/NoView markup annotation whole, and scrub the
    /// text keys of a Hidden Widget or Link, which must stay (a conditionally
    /// hidden form field is still a field; removing its dictionary would orphan
    /// it in <c>/AcroForm /Fields</c>).
    /// </summary>
    /// <remarks>
    /// A dropped annotation's <c>/Popup</c> and reply (<c>/IRT</c>) children are
    /// dropped with it: a Popup's <c>/Parent</c> would otherwise keep the dropped
    /// dictionary, <c>/Contents</c> and all, reachable in the saved file. A
    /// FileAttachment/Sound/Movie annotation is scrubbed instead of dropped when
    /// <paramref name="keepAttachments"/> is set, because it is the only carrier
    /// of its file (same rule as <see cref="RemoveAnnotations"/>). Annotations
    /// hidden only by an optional-content layer are left to
    /// <see cref="RemoveHiddenOptionalContent"/>. Each dropped annotation is
    /// added to <paramref name="removed"/>, for <see cref="CutRemovedAnnotations"/>.
    /// </remarks>
    private static (int Dropped, int Scrubbed) RemoveHiddenAnnotationText(
        PdfDocument document, bool keepAttachments, HashSet<PdfDictionary> removed)
    {
        int dropped = 0, scrubbed = 0;
        foreach (var page in SafePages(document))
        {
            if (Resolve(document, page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance)
                is not PdfArray annots) continue;

            var removedDicts = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            foreach (var item in annots)
            {
                if (Resolve(document, item) is not PdfDictionary annot) continue;
                if ((annot.GetInt("F", 0) & (AnnotationFlagHidden | AnnotationFlagNoView)) == 0) continue;

                var subtype = annot.GetNameOrNull("Subtype");
                var isMarkup = subtype != null && MarkupSubtypes.Contains(subtype);
                var carriesFile = isMarkup && keepAttachments
                    && (FileSpecsUnder(document, annot).Any() || annot.GetOptional("Sound") != null);

                if (isMarkup && !carriesFile)
                {
                    removedDicts.Add(annot);
                    continue;
                }

                var keys = isMarkup ? AnnotationTextKeys.Append("T") : AnnotationTextKeys;
                var any = false;
                foreach (var key in keys) any |= annot.Remove(key);
                if (any) scrubbed++;
            }
            if (removedDicts.Count == 0) continue;

            var keep = new List<PdfObject>();
            foreach (var item in annots)
            {
                if (Resolve(document, item) is PdfDictionary annot
                    && (removedDicts.Contains(annot)
                        || PointsAtRemoved(document, annot, "Parent", removedDicts)
                        || PointsAtRemoved(document, annot, "IRT", removedDicts)))
                {
                    dropped++;
                    removed.Add(annot);
                    continue;
                }
                keep.Add(item);
            }
            page.Dictionary["Annots"] = new PdfArray(keep);
        }
        return (dropped, scrubbed);

        static bool PointsAtRemoved(
            PdfDocument document, PdfDictionary annot, string key, HashSet<PdfDictionary> removed)
            => Resolve(document, annot.GetOptional(key) ?? PdfNull.Instance) is PdfDictionary target
               && removed.Contains(target);
    }

    // ───────────────────────── hidden optional content ─────────────────────

    /// <summary>
    /// Drop every <c>/OC BDC … EMC</c> span whose group is OFF by default, and
    /// every <c>Do</c> of an XObject with a hidden <c>/OC</c>. Shared by the
    /// page pass and the form-XObject recursion, so the two cannot drift.
    /// </summary>
    /// <remarks>
    /// <para><b>Nesting is the parser's, not counted here.</b> A hidden span
    /// can contain further <c>BDC</c>/<c>BMC</c> pairs; every operator up to
    /// the EMC that balances the hidden one, that EMC included, carries it in
    /// <see cref="ContentOperator.EnclosingSpans"/> (#1848). Nothing inside a
    /// hidden span is evaluated, so a nested group is neither counted nor
    /// recorded.</para>
    /// <para>Every XObject whose <c>Do</c> is dropped goes into
    /// <paramref name="dropped"/>, for <see cref="PruneUndrawnXObjects"/> (#1868, #1872).</para>
    /// </remarks>
    private static (List<ContentOperator> Kept, int Spans) FilterHiddenSpans(
        PdfDocument document,
        IReadOnlyList<ContentOperator> operators,
        PdfDictionary? properties,
        PdfDictionary? xobjects,
        HiddenGroupSet hiddenGroups,
        HashSet<int> dropped)
    {
        var kept = new List<ContentOperator>(operators.Count);
        var hidden = new HashSet<ContentOperator>();
        var count = 0;

        foreach (var op in operators)
        {
            if (op.EnclosingSpans.Any(hidden.Contains))
            {
                RecordDropped(xobjects, op, dropped);
                continue;
            }

            if (op.Name == "BDC" && IsHiddenOcSpan(document, properties, op, hiddenGroups))
            {
                hidden.Add(op);
                count++;
                continue;
            }

            if (op.Name == "Do" && IsHiddenXObject(document, xobjects, op, hiddenGroups))
            {
                RecordDropped(xobjects, op, dropped);
                count++;
                continue;
            }

            kept.Add(op);
        }
        return (kept, count);
    }

    private static void RecordDropped(PdfDictionary? xobjects, ContentOperator op, HashSet<int> dropped)
    {
        if (op.Name == "Do" && op.GetName(0) is { } name && xobjects?.GetOptional(name) is PdfReference target)
            dropped.Add(target.ObjectNum);
    }

    /// <summary>
    /// Recurse into the VISIBLE form XObjects of <paramref name="xobjects"/>
    /// and filter their hidden spans in place. A form whose own <c>/OC</c> is
    /// hidden is skipped — the <c>Do</c> that draws it is already dropped, and
    /// it may be drawn from elsewhere too. A form that cannot be decoded or
    /// parsed is kept and its row put in <paramref name="unreadable"/> (#1866).
    /// </summary>
    /// <remarks>
    /// <para>⚠️ Rewrites the form's stream, but through the #1093 source-preserving
    /// writer: kept operators are copied verbatim, so this cannot reformat a
    /// string or an inline image it merely walked past. A form with no hidden
    /// span is not rewritten at all (<c>count == 0</c> returns early).</para>
    /// <para><b>Nesting.</b> A form already on the path being walked (one that
    /// draws itself, directly or through others) is examined where the cycle
    /// began and skipped after. Recursion stops below
    /// <see cref="MaxHiddenFormNesting"/> levels, and a form there is REFUSED,
    /// never skipped in silence: its hidden spans are not examined, so it goes
    /// into <see cref="HiddenFormWalk.TooDeep"/> unless the walk examines it at
    /// a shallower level from somewhere else.</para>
    /// </remarks>
    private static int RemoveHiddenSpansInForms(
        PdfDocument document,
        PdfDictionary? xobjects,
        HiddenFormWalk walk,
        int depth)
    {
        if (xobjects == null) return 0;

        var removed = 0;
        foreach (var key in xobjects.Keys.Select(k => k.Value).ToList())
        {
            if (Resolve(document, xobjects.GetOptional(key) ?? PdfNull.Instance)
                is not PdfStream form) continue;
            if (form.GetNameOrNull("Subtype") != "Form") continue;
            if (form.GetOptional("OC") is { } oc
                && walk.HiddenGroups.IsToRemove(oc)) continue;
            if (walk.Path.Contains(form)) continue;
            if (depth > MaxHiddenFormNesting)
            {
                if (!walk.Examined.ContainsKey(form))
                    walk.TooDeep.TryAdd(form, new CarrierResult(
                        $"form XObject {form.ObjectNumber ?? 0} {form.GenerationNumber ?? 0} R", false,
                        $"it is drawn more than {MaxHiddenFormNesting + 1} form XObjects deep, so the hidden-layer "
                        + "pass did not examine it or the forms it draws, and left them in place"));
                continue;
            }

            var resources = Resolve(document, form.GetOptional("Resources") ?? PdfNull.Instance)
                as PdfDictionary;
            // #2648: with resources of its own, a form reads the same whoever draws it, so another look
            // finds something new only when it starts higher up and so reaches deeper.
            if (resources != null && walk.Examined.TryGetValue(form, out var seenAt) && seenAt <= depth) continue;
            walk.Examined[form] = Math.Min(depth, walk.Examined.GetValueOrDefault(form, depth));
            walk.TooDeep.Remove(form);

            var properties = Resolve(document, resources?.GetOptional("Properties") ?? PdfNull.Instance)
                as PdfDictionary;
            // §7.8.3: a form with no /Resources draws from its caller's.
            var nested = resources == null ? xobjects
                : Resolve(document, resources.GetOptional("XObject") ?? PdfNull.Instance) as PdfDictionary;

            if (resources != null)
            {
                walk.Path.Add(form);
                try { removed += RemoveHiddenSpansInForms(document, nested, walk, depth + 1); }
                finally { walk.Path.Remove(form); }
            }

            var why = form.IsFiltered && !form.TryEnsureDecoded()
                ? $"its /Filter {string.Join(" ", form.Filters.Select(f => "/" + f))} could not be decoded"
                : null;
            ContentStream? parsed = null;
            // Looked at without source spans first, as the page path below does: a form with no hidden span,
            // the usual case, is never written back, and recording spans hashes every operator (#2075).
            if (why == null)
                try { parsed = new ContentStreamParser(form.DecodedData, null).Parse(); }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { why = "its content could not be parsed"; }
            if (parsed == null)
            {
                // #1866: kept and reported once, never skipped in silence.
                walk.Unreadable.TryAdd(form.ObjectNumber ?? 0, new CarrierResult(
                    $"form XObject {form.ObjectNumber ?? 0} {form.GenerationNumber ?? 0} R",
                    false, why + ", so the hidden-layer pass could not examine it and left it in place"));
                continue;
            }

            var (kept, count) =
                FilterHiddenSpans(document, parsed.Operators, properties, nested, walk.HiddenGroups, walk.Dropped);
            if (count == 0) continue;

            try
            {
                // #1093: parsed again with source spans, so the operators we KEEP are copied verbatim instead
                // of round-tripping through this class's escaping and number formatting. The same bytes, so
                // the same spans are found.
                parsed = new ContentStreamParser(form.DecodedData, null) { TrackSourceSpans = true }.Parse();
                (kept, count) =
                    FilterHiddenSpans(document, parsed.Operators, properties, nested, walk.HiddenGroups, walk.Dropped);
                form.DecodedData = new Excise.Core.Content.ContentStreamWriter()
                    .Write(new ContentStream(kept)
                    {
                        SourceBytes = parsed.SourceBytes,
                        SourceArrayBoundaries = parsed.SourceArrayBoundaries,
                    }, parsed.SourceBytes!);
                removed += count;
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                // Its hidden spans are still in it: kept and reported, like #1866.
                walk.Unreadable.TryAdd(form.ObjectNumber ?? 0, new CarrierResult(
                    $"form XObject {form.ObjectNumber ?? 0} {form.GenerationNumber ?? 0} R", false,
                    "its content could not be written back without its hidden optional-content spans, "
                    + "so they were left in place"));
            }
        }
        return removed;
    }

    /// <summary>
    /// How many form XObjects deep below a page <see cref="RemoveHiddenSpansInForms"/>
    /// recurses (levels 0 to this one are examined). A stack guard, not a cycle
    /// guard (<see cref="HiddenFormWalk.Path"/> is that); a form below it is refused.
    /// </summary>
    private const int MaxHiddenFormNesting = 8;

    /// <summary>The groups whose content one hidden-layer pass removed, and the test for whether an <c>/OC</c> entry's content goes.</summary>
    private sealed class HiddenGroupSet(Func<PdfObject, bool> isToRemove) : HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance)
    {
        public Func<PdfObject, bool> IsToRemove { get; } = isToRemove;
    }

    /// <summary>The state one hidden-layer pass shares across its pages and their forms.</summary>
    private sealed class HiddenFormWalk(
        HiddenGroupSet hiddenGroups, Dictionary<int, CarrierResult> unreadable, HashSet<int> dropped)
    {
        public HiddenGroupSet HiddenGroups { get; } = hiddenGroups;

        /// <summary>Forms kept and refused, by object number (#1866).</summary>
        public Dictionary<int, CarrierResult> Unreadable { get; } = unreadable;

        /// <summary>XObjects whose <c>Do</c> a removed span held (#1868).</summary>
        public HashSet<int> Dropped { get; } = dropped;

        /// <summary>The forms between the page and the one being examined: the cycle guard.</summary>
        public HashSet<PdfStream> Path { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Every form whose own spans the walk examined, with the shallowest level it was at.</summary>
        public Dictionary<PdfStream, int> Examined { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Forms reached only below <see cref="MaxHiddenFormNesting"/>, so never examined.</summary>
        public Dictionary<PdfStream, CarrierResult> TooDeep { get; } = new(ReferenceEqualityComparer.Instance);
    }

    /// <summary>
    /// Drop page content inside <c>/OC</c> marked-content spans whose group is
    /// OFF in the default configuration, XObject invocations whose <c>/OC</c>
    /// is OFF, and annotations in an OFF layer; then remove the now-unused
    /// groups from <c>/OCProperties</c>. Every XObject whose <c>Do</c> is dropped
    /// goes into <paramref name="dropped"/>, and the row of every form it
    /// cannot read into <paramref name="unreadable"/> (#1866). A page whose
    /// content cannot be read or written back is kept and added to
    /// <paramref name="refusals"/>.
    /// </summary>
    /// <remarks>
    /// No new parser: this consumes the walker's operators through
    /// <c>page.GetContentStream</c> and writes them back through
    /// <c>SetContentStream</c> (CLAUDE.md "One walk, many sinks").
    /// </remarks>
    private static (int Spans, int Groups) RemoveHiddenOptionalContent(
        PdfDocument document, HashSet<int> dropped, Dictionary<int, CarrierResult> unreadable,
        ICollection<CarrierResult> refusals, Func<PdfObject, bool> isToRemove, IReadOnlySet<PdfDictionary>? layersToKeep)
    {
        // No /OCProperties means no optional content and nothing to do — and,
        // importantly, no cost on the overwhelming majority of documents.
        if (document.Catalog.GetOptional("OCProperties") == null) return (0, 0);

        var spans = 0;
        var hiddenGroups = new HiddenGroupSet(isToRemove);
        var walk = new HiddenFormWalk(hiddenGroups, unreadable, dropped);

        foreach (var page in SafePages(document))
        {
            var properties = Resolve(document, page.Resources?.GetOptional("Properties") ?? PdfNull.Instance)
                as PdfDictionary;
            var xobjects = Resolve(document, page.Resources?.GetOptional("XObject") ?? PdfNull.Instance)
                as PdfDictionary;

            // A VISIBLE form XObject can hold hidden /OC spans of its own, and
            // its /Properties live in ITS resources (#1586). Without this, the
            // report's "hidden optional-content span(s)" row would overstate:
            // we would have removed the page-level spans and left the ones one
            // level down, which is the kind of partial guarantee this project
            // treats as worse than none. Walked even when the page's own
            // content cannot be read: the forms in its resources may well be.
            spans += RemoveHiddenSpansInForms(document, xobjects, walk, 0);

            // Looked at WITHOUT source spans first: recording them hashes every operator (more than half of the
            // parse), and a page with no hidden span, the usual case, is never written back. Only a page that
            // has something to remove is parsed again with spans, so its write still copies every untouched
            // operator verbatim (#1093). The two parses read the same bytes, so they find the same spans.
            ContentStream content;
            try { content = page.GetContentStream(trackSourceSpans: false); }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                // Measured: one undecodable stream in a /Contents array left the
                // hidden spans of the readable ones, and of the forms they draw,
                // in the file and the report clean. Kept and refused instead.
                refusals.Add(new CarrierResult($"page {page.PageNumber} content stream", false,
                    "it could not be read, so the hidden-layer pass could not examine it and left it in place"));
                continue;
            }
            if (content.Operators.Count == 0) continue;

            var (kept, pageSpans) =
                FilterHiddenSpans(document, content.Operators, properties, xobjects, hiddenGroups, dropped);

            if (pageSpans == 0) continue;
            try
            {
                content = page.GetContentStream(trackSourceSpans: true);
                (kept, pageSpans) =
                    FilterHiddenSpans(document, content.Operators, properties, xobjects, hiddenGroups, dropped);

                page.SetContentStream(new ContentStream(kept)
                {
                    SourceBytes = content.SourceBytes,
                    SourceArrayBoundaries = content.SourceArrayBoundaries,
                });
                spans += pageSpans;
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                refusals.Add(new CarrierResult($"page {page.PageNumber} content stream", false,
                    "it could not be written back without its hidden optional-content spans, so they were left in place"));
            }
        }

        foreach (var (form, row) in walk.TooDeep)
            unreadable.TryAdd(form.ObjectNumber ?? 0, row);

        // Annotations on a hidden layer: their appearance is already gone if
        // RemoveHiddenAnnotationAppearances ran, but the annotation itself can
        // still carry /Contents, /T and an action. Drop it outright.
        var annotationsRemoved = 0;
        foreach (var page in SafePages(document))
        {
            if (Resolve(document, page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance)
                is not PdfArray annots) continue;
            var keep = new List<PdfObject>();
            foreach (var item in annots)
            {
                if (Resolve(document, item) is PdfDictionary annot
                    && annot.GetOptional("OC") is { } oc
                    && isToRemove(oc))
                {
                    annotationsRemoved++;
                    continue;
                }
                keep.Add(item);
            }
            if (keep.Count != annots.Count) page.Dictionary["Annots"] = new PdfArray(keep);
        }
        spans += annotationsRemoved;

        if (layersToKeep != null)
            hiddenGroups.ExceptWith(layersToKeep);
        return (spans, RemoveHiddenGroupDefinitions(document, hiddenGroups));
    }

    /// <summary>
    /// Free every XObject filed in a <c>/Resources /XObject</c> that no content
    /// stream draws: those whose every <c>Do</c> was in removed hidden content
    /// (<paramref name="dropped"/>: #1868, #1872), those only they drew, and
    /// those never drawn at all (#1873), and those a <c>Do</c> invokes that are
    /// of no kind a reader draws, <c>/Subtype</c> absent or <c>/PS</c> (#1893).
    /// Returns the object numbers freed. An
    /// XObject some content stream draws is kept, and its text is the text
    /// walk's. A dropped one that cannot be proved undrawn is kept and added to
    /// <paramref name="refusals"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>Decided for the whole document before anything is removed.</b>
    /// Pages, forms and appearance streams can share one <c>/Resources</c>, so
    /// a page-local decision (the flattener's) would break another stream's
    /// visible <c>Do</c>. The content streams are reached by walking the object
    /// graph: §7.8.2's pages, forms (appearance streams among them), tiling
    /// patterns and Type 3 glyphs.</para>
    /// <para><b>Referenced other than by an <c>/XObject</c> entry</b> (an
    /// appearance, a soft mask's group), an XObject may be drawn without a
    /// <c>Do</c>: it draws, and it is kept unless it was dropped. A
    /// structure-tree content item only names it (#1885), and is cut with it.</para>
    /// <para><b>Cannot prove, so kept:</b> an XObject named by the
    /// <c>/XObject</c> of a stream that could not be read; one filed under a
    /// name that a stream with no <c>/Resources</c> invokes (§7.8.3: its names
    /// resolve in its caller's); and one something still reaches once those
    /// entries are gone, such as the <c>/SMask</c> of a kept image. A dropped
    /// one is reported.</para>
    /// </remarks>
    private static (HashSet<int> Freed, int CutItems) PruneUndrawnXObjects(PdfDocument document, List<PdfDictionary> reachable,
        HashSet<int> dropped, ICollection<CarrierResult> refusals)
    {
        var xobjectDicts = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var dict in reachable)
            if (Resolve(document, dict.GetOptional("XObject") ?? PdfNull.Instance) is PdfDictionary x and not PdfStream)
                xobjectDicts.Add(x);

        var candidates = new Dictionary<int, PdfStream>();
        foreach (var r in xobjectDicts.SelectMany(d => d.Values).OfType<PdfReference>())
            if (!candidates.ContainsKey(r.ObjectNum) && Resolve(document, r) is PdfStream s)
                candidates[r.ObjectNum] = s;
        if (candidates.Count == 0) return (new HashSet<int>(), 0);
        // Referenced by an object that is neither an /XObject nor one of them.
        var elsewhere = new HashSet<int>();
        void Referenced(PdfObject value)
        {
            if (value is PdfReference r) elsewhere.Add(r.ObjectNum);
            else if (value is PdfArray array) foreach (var item in array) Referenced(item);
        }
        foreach (var dict in reachable)
            if (!xobjectDicts.Contains(dict) && !IsContentItem(dict)
                && !(dict is PdfStream { ObjectNumber: { } n } && candidates.ContainsKey(n)))
                foreach (var (_, value) in dict) Referenced(value);

        // Empty when the /Resources has no /XObject; null when there is none (§7.8.3: a caller's apply).
        PdfDictionary? XObjects(PdfObject? resources) =>
            Resolve(document, resources ?? PdfNull.Instance) is PdfDictionary r
                ? Resolve(document, r.GetOptional("XObject") ?? PdfNull.Instance) as PdfDictionary ?? new PdfDictionary()
                : null;
        static byte[]? Decoded(PdfStream s) => !s.IsFiltered || s.TryEnsureDecoded() ? s.DecodedData : null;
        // The objects a content stream's Do operators can name, and whether that
        // is proved: a stream that cannot be read may name any entry, and one
        // with no /Resources any entry of any /XObject under a name it invokes.
        (List<int> Named, bool Proved) Draws(Func<byte[]?> read, PdfDictionary? xobjects)
        {
            List<string>? names;
            try
            {
                var bytes = read();
                names = bytes == null ? null
                    : bytes.AsSpan().IndexOf("Do"u8) < 0 ? new List<string>()
                    : DoOperandNames(bytes);
            }
            // Null names keep every entry: the conservative reading.
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { names = null; }
            var entries = xobjects == null ? xobjectDicts.SelectMany(d => d) : xobjects;
            return (entries.Where(e => names == null || names.Contains(e.Key.Value))
                    .Select(e => e.Value).OfType<PdfReference>().Select(r => r.ObjectNum).ToList(),
                names != null && xobjects != null);
        }

        // Every content stream that is not only an /XObject entry draws. A
        // candidate one of them draws is kept, and a kept form draws in turn.
        var streams = new Queue<(Func<byte[]?> Read, PdfDictionary? XObjects)>();
        var pages = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var page in SafePages(document))
        {
            pages.Add(page.Dictionary);
            streams.Enqueue((page.GetContentStreamBytes, XObjects(page.Resources)));
        }
        var roots = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        void Root(PdfObject value)
        {
            if (Resolve(document, value) is PdfStream s && roots.Add(s)
                && (s.ObjectNumber is not { } n || !candidates.ContainsKey(n) || elsewhere.Contains(n)))
                streams.Enqueue((() => Decoded(s), XObjects(s.GetOptional("Resources"))));
        }
        foreach (var dict in reachable)
        {
            if (dict.GetNameOrNull("Subtype") == "Form" || dict.GetOptional("PatternType") is PdfInteger { Value: 1 })
                Root(dict);
            // A page the page tree walk did not reach still draws in a reader that finds it.
            if (!pages.Contains(dict) && dict.GetOptional("Contents") is { } contents)
                if (Resolve(document, contents) is PdfArray parts) foreach (var part in parts) Root(part);
                else Root(contents);
            foreach (var key in new[] { "CharProcs", "AP" })
                if (Resolve(document, dict.GetOptional(key) ?? PdfNull.Instance) is PdfDictionary procs)
                    foreach (var (_, value) in procs)
                        if (Resolve(document, value) is PdfDictionary states and not PdfStream)
                            foreach (var (_, state) in states) Root(state);
                        else Root(value);
        }

        var kept = new HashSet<int>();
        var unprovable = new HashSet<int>();
        while (streams.TryDequeue(out var stream))
        {
            var (named, proved) = Draws(stream.Read, stream.XObjects);
            foreach (var number in named)
            {
                if (!candidates.TryGetValue(number, out var xobject)) continue;
                // #1893: a Do draws only a form or an image (§8.8); mutool and poppler refuse any other kind.
                if (Resolve(document, xobject.GetOptional("Subtype") ?? PdfNull.Instance) is not PdfName { Value: "Form" or "Image" })
                    continue;
                if (proved) unprovable.Remove(number);
                else if (!kept.Contains(number)) unprovable.Add(number);
                if (kept.Add(number) && xobject.GetNameOrNull("Subtype") != "Image")
                    streams.Enqueue((() => Decoded(xobject), XObjects(xobject.GetOptional("Resources")) ?? stream.XObjects));
            }
        }

        var undrawn = candidates.Keys
            .Where(n => !kept.Contains(n) && (dropped.Contains(n) || !elsewhere.Contains(n))).ToHashSet();
        foreach (var dict in xobjectDicts)
            foreach (var key in dict.Keys.Select(k => k.Value).ToList())
                if (dict.GetOptional(key) is PdfReference r && undrawn.Contains(r.ObjectNum))
                    dict.Remove(key);
        var cut = undrawn.Count == 0 ? 0 : CutContentItems(document, reachable, r => undrawn.Contains(r.ObjectNum));
        var stillReached = FormXObjectFlattener.FreeUnreachable(document, undrawn);

        foreach (var number in unprovable.Concat(stillReached).Where(dropped.Contains))
            refusals.Add(new CarrierResult(
                $"{(candidates[number].GetNameOrNull("Subtype") == "Image" ? "image" : "form")} XObject {number} " +
                $"{candidates[number].GenerationNumber ?? 0} R", false,
                "it was drawn in hidden optional content that was removed and could not be proved unused " +
                "elsewhere, so it was left in place"));
        undrawn.ExceptWith(stillReached);
        return (undrawn, cut);
    }

    /// <summary>
    /// The first operand name of every <c>Do</c> in <paramref name="bytes"/>
    /// (<c>""</c> when it is not a name), as
    /// <c>new ContentStreamParser(bytes) { ComputeOperatorMetadata = false }.Parse()</c>
    /// reads them: the same walk and tokenizer, without state, through a sink
    /// that keeps only the <c>Do</c> names. #1626: the parse built a
    /// <see cref="ContentOperator"/> and an operand copy for every operator of
    /// every content stream in the document on every redaction, to read one
    /// name per <c>Do</c> (130 MB on state-ds11-passport.pdf).
    /// </summary>
    internal static List<string> DoOperandNames(byte[] bytes)
    {
        var walker = new ContentStreamWalker(bytes, page: null) { TrackState = false };
        var sink = new DoNameSink(new List<string>());
        walker.Walk(ref sink);
        return sink.Names;
    }

    private readonly struct DoNameSink(List<string> names) : IContentStreamSink
    {
        public List<string> Names => names;

        public void OnOperator(string name, List<PdfObject> operands)
        {
            if (name == "Do")
                names.Add(operands.Count > 0 && operands[0] is PdfName n ? n.Value : "");
        }

        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) { }
        public void OnTextShowBegin() { }
        public void OnStringBegin() { }
        public void OnGlyph(in WalkedGlyph glyph) { }
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(System.ReadOnlySpan<byte> skipped) { }
    }

    /// <summary>
    /// Whether this <c>BDC</c> opens a span whose optional content is hidden by
    /// default. Records the group so its definition can be removed after.
    /// </summary>
    private static bool IsHiddenOcSpan(
        PdfDocument document, PdfDictionary? properties, ContentOperator op,
        HiddenGroupSet hiddenGroups)
    {
        if (op.Operands.Count < 2) return false;
        if (op.Operands[0] is not PdfName tag || tag.Value != "OC") return false;

        // The property is either named in /Properties (the common form) or an
        // inline dictionary (§8.11.3.2 permits both).
        PdfObject? property = op.Operands[1] switch
        {
            PdfName name => properties?.GetOptional(name.Value),
            PdfDictionary inline => inline,
            _ => null,
        };
        if (property == null) return false;
        if (!hiddenGroups.IsToRemove(property)) return false;

        RecordHiddenGroups(document, property, hiddenGroups);
        return true;
    }

    private static bool IsHiddenXObject(
        PdfDocument document, PdfDictionary? xobjects, ContentOperator op,
        HiddenGroupSet hiddenGroups)
    {
        if (op.Operands.Count < 1 || op.Operands[0] is not PdfName name) return false;
        if (Resolve(document, xobjects?.GetOptional(name.Value) ?? PdfNull.Instance)
            is not PdfStream stream) return false;
        var oc = stream.GetOptional("OC");
        if (oc == null || !hiddenGroups.IsToRemove(oc)) return false;
        RecordHiddenGroups(document, oc, hiddenGroups);
        return true;
    }

    private static void RecordHiddenGroups(
        PdfDocument document, PdfObject property, HiddenGroupSet hiddenGroups)
    {
        if (Resolve(document, property) is not PdfDictionary dict) return;
        if (dict.GetNameOrNull("Type") == "OCG") { hiddenGroups.Add(dict); return; }
        // An OCMD names its groups in /OCGs (one, or an array).
        var ocgs = dict.GetOptional("OCGs");
        if (ocgs == null) return;
        switch (Resolve(document, ocgs))
        {
            case PdfDictionary single when single.GetNameOrNull("Type") == "OCG":
                hiddenGroups.Add(single);
                break;
            case PdfArray array:
                foreach (var item in array)
                    if (Resolve(document, item) is PdfDictionary g && g.GetNameOrNull("Type") == "OCG")
                        hiddenGroups.Add(g);
                break;
        }
    }

    /// <summary>
    /// The groups that content still in the file needs (§8.11.2.2): those that are on, and those named by the
    /// rule of a membership dictionary that shows its content. With "not this layer" undefined, that content
    /// would vanish (#2737).
    /// </summary>
    private static HashSet<PdfDictionary> GroupsInUse(PdfDocument document, PdfDictionary props)
    {
        var inUse = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        if (Resolve(document, props.GetOptional("OCGs") ?? PdfNull.Instance) is PdfArray groups)
            foreach (var item in groups)
                if (Resolve(document, item) is PdfDictionary group && OptionalContentVisibility.IsVisibleByDefault(document, item))
                    inUse.Add(group);

        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>(ReachableDictionaries(document).Where(d =>
            d.GetNameOrNull("Type") == "OCMD" && OptionalContentVisibility.IsVisibleByDefault(document, d)));
        while (pending.TryPop(out var next))
        {
            var value = Resolve(document, next);
            if (value == null || !visited.Add(value)) continue;
            if (value is PdfArray operands)
                foreach (var operand in operands) pending.Push(operand);
            else if (value is PdfDictionary dict && dict.GetNameOrNull("Type") == "OCG")
                inUse.Add(dict);
            else if (value is PdfDictionary rule)
                foreach (var key in new[] { "OCGs", "VE" })
                    if (rule.GetOptional(key) is { } entry) pending.Push(entry);
        }
        return inUse;
    }

    /// <summary>
    /// Remove the OCG DEFINITIONS whose content this pass deleted. Their
    /// <c>/Name</c> is itself a carrier — a layer called "Confidential draft —
    /// Quillfeather" names what was on it — and a group listing content that no
    /// longer exists is noise in a reader's layers pane.
    /// </summary>
    private static int RemoveHiddenGroupDefinitions(
        PdfDocument document, HiddenGroupSet hiddenGroups)
    {
        if (hiddenGroups.Count == 0) return 0;
        if (Resolve(document, document.Catalog.GetOptional("OCProperties") ?? PdfNull.Instance)
            is not PdfDictionary props) return 0;

        var inUse = GroupsInUse(document, props);
        // A group that is off and stays only for a rule loses its /Name, which says what was on it.
        foreach (var group in hiddenGroups.Where(inUse.Contains))
            if (!OptionalContentVisibility.IsVisibleByDefault(document, group))
                group["Name"] = new PdfString("");
        hiddenGroups.ExceptWith(inUse);
        if (hiddenGroups.Count == 0) return 0;

        // The page's /Properties, or a nested list in /Order, can still reach a
        // group after it has left /OCGs (#2747). Its /Name is what the layer was
        // called, so empty it even when a reference we do not drop keeps the object.
        foreach (var group in hiddenGroups)
            group["Name"] = new PdfString("");

        var removed = 0;
        PdfObject? WithoutRemoved(PdfObject item)
        {
            var value = Resolve(document, item);
            if (value is PdfDictionary d && hiddenGroups.Contains(d)) return null;
            if (value is not PdfArray nested) return item;
            var kept = new List<PdfObject>();
            var changed = false;
            foreach (var child in nested)
            {
                var next = WithoutRemoved(child);
                if (next == null) { changed = true; continue; }
                if (!ReferenceEquals(next, child)) changed = true;
                kept.Add(next);
            }
            return changed ? new PdfArray(kept) : item;
        }

        void Filter(PdfDictionary owner, string key)
        {
            if (Resolve(document, owner.GetOptional(key) ?? PdfNull.Instance) is not PdfArray array) return;
            if (WithoutRemoved(array) is PdfArray kept && !ReferenceEquals(kept, array))
                owner[key] = kept;
        }

        void DropProperties(PdfDictionary? resources)
        {
            if (Resolve(document, resources?.GetOptional("Properties") ?? PdfNull.Instance) is not PdfDictionary properties)
                return;
            foreach (var key in properties.Keys.ToList())
            {
                if (Resolve(document, properties.GetOptional(key) ?? PdfNull.Instance) is PdfDictionary group
                    && hiddenGroups.Contains(group))
                    properties.Remove(key.Value);
            }
        }

        Filter(props, "OCGs");
        foreach (var configKey in new[] { "D" })
        {
            if (Resolve(document, props.GetOptional(configKey) ?? PdfNull.Instance)
                is not PdfDictionary config) continue;
            foreach (var arrayKey in new[] { "OFF", "ON", "Order", "Locked", "RBGroups", "AS" })
                Filter(config, arrayKey);
        }

        foreach (var page in SafePages(document))
            DropProperties(page.Resources);
        foreach (var dict in ReachableDictionaries(document))
        {
            if (dict.GetNameOrNull("Subtype") == "Form")
                DropProperties(Resolve(document, dict.GetOptional("Resources") ?? PdfNull.Instance) as PdfDictionary);
        }

        // A group nothing references any more falls out of the saved file (Save
        // serialises only what is reachable from the trailer). Count them as removed.
        removed += hiddenGroups.Count;

        // /OCProperties with no groups left describes nothing.
        if (Resolve(document, props.GetOptional("OCGs") ?? PdfNull.Instance)
            is PdfArray { Count: 0 })
            document.Catalog.Remove("OCProperties");

        return removed;
    }

    // ───────────────────────── Maximum removals ─────────────────────────

    /// <summary>
    /// Remove Link and/or markup annotations (Maximum). An annotation that
    /// CARRIES an embedded file has that file re-anchored when
    /// <paramref name="keepAttachments"/> is set, for the same reason the
    /// action strip does it: <see cref="MarkupSubtypes"/> includes
    /// <c>FileAttachment</c>, <c>Sound</c> and <c>Movie</c>, so removing the
    /// annotation is the only reference to the file — and a caller who
    /// explicitly said to keep attachments losing one silently is the defect,
    /// not the removal. Each annotation taken off a page is added to
    /// <paramref name="removed"/>, for <see cref="CutRemovedAnnotations"/>.
    /// </summary>
    private static (int Links, int Markup, int ReanchoredFiles) RemoveAnnotations(
        PdfDocument document, bool removeLinks, bool removeMarkup, bool keepAttachments,
        HashSet<PdfDictionary> removed)
    {
        int links = 0, markup = 0;
        var orphanedFileSpecs = new List<PdfObject>();
        foreach (var page in SafePages(document))
        {
            if (Resolve(document, page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance)
                is not PdfArray annots) continue;

            var keep = new List<PdfObject>();
            foreach (var item in annots)
            {
                if (Resolve(document, item) is PdfDictionary annot)
                {
                    var subtype = annot.GetNameOrNull("Subtype");
                    if (removeLinks && subtype == "Link")
                    {
                        if (keepAttachments) orphanedFileSpecs.AddRange(FileSpecsUnder(document, annot));
                        links++;
                        removed.Add(annot);
                        continue;
                    }
                    if (removeMarkup && subtype != null && MarkupSubtypes.Contains(subtype))
                    {
                        if (keepAttachments)
                        {
                            orphanedFileSpecs.AddRange(FileSpecsUnder(document, annot));
                            // A Sound annotation's clip is a bare stream under
                            // /Sound, not a file specification, so FileSpecsUnder
                            // cannot see it. Nothing re-anchors a bare stream, so
                            // such an annotation is KEPT rather than silently
                            // stripped of its only carrier.
                            if (annot.GetOptional("Sound") != null) { keep.Add(item); continue; }
                        }
                        markup++;
                        removed.Add(annot);
                        continue;
                    }
                }
                keep.Add(item);
            }
            if (keep.Count != annots.Count) page.Dictionary["Annots"] = new PdfArray(keep);
        }
        return (links, markup, ReanchorOrphanedFiles(document, orphanedFileSpecs));
    }

    /// <summary>
    /// Remove <c>/T</c> and <c>/TU</c> from every AcroForm field node.
    /// </summary>
    /// <remarks>
    /// Walks the field TREE from <c>/AcroForm /Fields</c>, not the page's
    /// widgets, because a non-terminal field node (§12.7.3.2 — <c>/T</c> plus
    /// <c>/Kids</c>, no <c>/FT</c>, no <c>/Subtype /Widget</c>) has a name and
    /// no widget of its own. There are 6 of them in irs-w4 and 30 in irs-1040,
    /// and a type-marker test misses every one.
    /// </remarks>
    private static int RemoveFieldNames(PdfDocument document)
    {
        if (Resolve(document, document.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance)
            is not PdfDictionary acroForm) return 0;

        // A worklist, not recursion with a depth cap: the cap (64, arrays
        // included) left every name below 32 field levels in place, unreported.
        // The seen set is the cycle guard, for arrays as well as fields.
        var removed = 0;
        var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>();
        if (acroForm.GetOptional("Fields") is { } fields) pending.Push(fields);
        while (pending.TryPop(out var node))
        {
            var resolved = Resolve(document, node);
            if (resolved is not (PdfArray or PdfDictionary) || !seen.Add(resolved)) continue;
            switch (resolved)
            {
                case PdfArray array:
                    foreach (var item in array) pending.Push(item);
                    break;
                case PdfDictionary field:
                    if (field.Remove("T")) removed++;
                    if (field.Remove("TU")) removed++;
                    if (field.GetOptional("Kids") is { } kids) pending.Push(kids);
                    break;
            }
        }
        return removed;
    }

    /// <summary>
    /// Flatten the AcroForm into page content through
    /// <see cref="PdfDocument.FlattenAcroForm"/>, which also removes
    /// <c>/AcroForm</c>: while <c>/Fields</c> references the field
    /// dictionaries, the writer ships their <c>/V /DV /RV /MK</c> (#1857).
    /// Then remove every widget still on a page: a signature, which the
    /// flattener skips, and a widget the form parser cannot read. With
    /// <c>/AcroForm</c> gone the carrier scrub no longer reaches either.
    /// </summary>
    /// <remarks>
    /// Annotations other than widgets are handled by the Maximum annotation
    /// removals above; there is deliberately no "burn every annotation into
    /// the page" step, because painting a comment's appearance into the
    /// content stream would make its text part of the page rather than remove
    /// it.
    /// </remarks>
    private static (int Flattened, int Signatures, int Unpainted, bool FormRemains) FlattenInteractive(
        PdfDocument document)
    {
        var flattened = 0;
        try { flattened = document.FlattenAcroForm(); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { /* FormRemains reports it */ }

        int signatures = 0, unpainted = 0;
        foreach (var page in SafePages(document))
        {
            if (Resolve(document, page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance)
                is not PdfArray annots) continue;
            var keep = new List<PdfObject>();
            foreach (var item in annots)
            {
                if (Resolve(document, item) is PdfDictionary annot && annot.GetNameOrNull("Subtype") == "Widget")
                {
                    if (FieldType(document, annot) == "Sig") signatures++;
                    else unpainted++;
                    continue;
                }
                keep.Add(item);
            }
            if (keep.Count == annots.Count) continue;
            page.Dictionary["Annots"] = new PdfArray(keep);
            // A widget's appearance is page text (#669).
            page.InvalidateTextExtractionCache();
        }
        return (flattened, signatures, unpainted,
            Resolve(document, document.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance) is PdfDictionary);
    }

    internal const string CutItemsRow = "structure-tree reference(s) to a removed object";

    /// <summary>A widget annotation or a form field, whether or not /AcroForm lists it.</summary>
    internal static bool IsFormObject(PdfDictionary d) => d.GetNameOrNull("Subtype") == "Widget" || d.GetOptional("FT") != null;

    /// <summary>
    /// #1881: the flatten takes every widget off its page and <c>/AcroForm</c>
    /// away, but a tagged document's structure tree still names a widget
    /// (§14.7.5.3 <c>/OBJR</c>), and the writer ships what is reachable: its
    /// <c>/V /DV /TU</c> with it. Every content item that names a widget or a
    /// field is cut; a form object the graph still reaches after is refused.
    /// </summary>
    private static int CutFormObjects(
        PdfDocument document, List<PdfDictionary> reachable, ICollection<CarrierResult> refusals)
    {
        if (!reachable.Any(IsFormObject)) return 0;
        var cut = CutContentItems(document, reachable, r => Resolve(document, r) is PdfDictionary d && IsFormObject(d));
        foreach (var field in ReachableDictionaries(document).Where(IsFormObject))
            refusals.Add(new CarrierResult($"form field {field.ObjectNumber ?? 0} {field.GenerationNumber ?? 0} R", false,
                "the flatten took it off its page and out of /AcroForm, but the object graph still reaches it, "
                + "so its /V, /DV and /TU are still in the file"));
        return cut;
    }

    /// <summary>
    /// #2045: the Maximum annotation removal and the #1799 hidden-annotation drop
    /// take annotations out of <c>/Annots</c>, but a tagged document's structure
    /// tree still names each one (§14.7.5.3 <c>/OBJR</c>), and the writer ships
    /// what is reachable: a link's <c>/URI</c>, a note's <c>/Contents</c>. Every
    /// content item that names a <paramref name="removed"/> annotation is cut;
    /// one the graph still reaches after is refused. The redaction's own
    /// annotation removal (<see cref="InteractiveRedactionScrubber"/>: an
    /// annotation over a redacted area, or sized to a redacted word, #1753)
    /// calls this overload.
    /// </summary>
    internal static int CutRemovedAnnotations(
        PdfDocument document, HashSet<PdfDictionary> removed, ICollection<CarrierResult> refusals)
        => CutRemovedAnnotations(document, ReachableDictionaries(document), removed, refusals);

    private static int CutRemovedAnnotations(
        PdfDocument document, List<PdfDictionary> reachable, HashSet<PdfDictionary> removed,
        ICollection<CarrierResult> refusals)
    {
        var cut = CutContentItems(document, reachable,
            r => Resolve(document, r) is PdfDictionary d && removed.Contains(d));
        foreach (var annot in ReachableDictionaries(document).Where(removed.Contains))
            refusals.Add(new CarrierResult($"annotation {annot.ObjectNumber ?? 0} {annot.GenerationNumber ?? 0} R", false,
                $"the /{annot.GetNameOrNull("Subtype")} annotation was taken off its page, but the object graph still "
                + "reaches it, so its /Contents and action (a link's /URI) are still in the file"));
        return cut;
    }

    /// <summary>
    /// Remove every structure-tree content item (§14.7.5.2 <c>/MCR</c>,
    /// §14.7.5.3 <c>/OBJR</c>) that names an object <paramref name="gone"/>
    /// selects from the entry or array of <paramref name="reachable"/> that
    /// holds it. Returns how many.
    /// </summary>
    private static int CutContentItems(PdfDocument document, List<PdfDictionary> reachable, Func<PdfReference, bool> gone)
    {
        bool Names(PdfObject value) =>
            Resolve(document, value) is PdfDictionary item && IsContentItem(item) && item.Values.OfType<PdfReference>().Any(gone);
        var cut = 0;
        foreach (var dict in reachable)
            foreach (var key in dict.Keys.Select(k => k.Value).ToList())
                if (Names(dict.GetOptional(key)!)) { dict.Remove(key); cut++; }
                else if (Resolve(document, dict.GetOptional(key)!) is PdfArray items)
                    for (var i = items.Count - 1; i >= 0; i--)
                        if (Names(items[i])) { items.RemoveAt(i); cut++; }
        return cut;
    }

    /// <summary>A structure-tree content item: it names an object or a stream, and draws nothing.</summary>
    private static bool IsContentItem(PdfDictionary dict) => dict.GetNameOrNull("Type") is "OBJR" or "MCR";

    /// <summary>
    /// The certificate signatures that Standard takes out; Maximum's flatten has its own rows. After what the
    /// boxes show was searched, and before the certificates are, so that neither is reported wrongly.
    /// </summary>
    internal static RedactedFeatureRemoval? RemoveVoidedSignatures(
        PdfDocument document, RedactionOptions options, ICollection<CarrierResult> refusals) =>
        options.RemoveVoidedCertification && !options.FlattenInteractiveContent
        && Excise.Core.Signatures.VoidedSignatures.Remove(document, keepsBoxes: true, refusals) is > 0 and var count
            ? new RedactedFeatureRemoval("certificate signature(s)", count,
                "they do not match a redacted copy; the original keeps them")
            : null;

    /// <summary>
    /// #1861: with every signature field flattened away, a signature dictionary is
    /// still reached from <c>/Perms</c> (§12.8.4.1: DocMDP and UR3 each name one),
    /// or from a widget the structure tree still reaches, and <c>/DSS</c>
    /// (§12.8.4.3) holds the certificates, OCSP responses and CRLs that validate
    /// it. Every reference to a signature dictionary goes, and so does
    /// <c>/DSS</c>. A <c>/Perms</c> entry that is not a signature, and a signature
    /// dictionary the object graph still reaches after, are kept and refused.
    /// </summary>
    internal static (int Signatures, int Dss) RemoveSignatures(
        PdfDocument document, bool hadSignatures, ICollection<CarrierResult> refusals)
    {
        var removed = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        if (hadSignatures)
            foreach (var dict in ReachableDictionaries(document).Where(d => !IsSignatureDictionary(d)))
                foreach (var key in dict.Keys.Select(k => k.Value).ToList())
                    if (Resolve(document, dict.GetOptional(key) ?? PdfNull.Instance) is PdfDictionary sig
                        && IsSignatureDictionary(sig))
                    {
                        dict.Remove(key);
                        removed.Add(sig);
                    }

        if (Resolve(document, document.Catalog.GetOptional("Perms") ?? PdfNull.Instance) is PdfDictionary perms)
        {
            if (perms.Count == 0) document.Catalog.Remove("Perms");
            else refusals.Add(new CarrierResult("/Perms", false,
                string.Join(", ", perms.Keys.Select(k => "/" + k.Value)) + " is not a signature dictionary, so it was kept"));
        }
        var dss = document.Catalog.Remove("DSS") ? 1 : 0;

        if (hadSignatures)
            foreach (var sig in SignatureDictionaries(document))
            {
                removed.Remove(sig);
                refusals.Add(new CarrierResult($"signature dictionary {document.GetReferenceTo(sig)?.ObjectNum ?? 0} 0 R", false,
                    "still reachable after every reference the object graph held was removed, so it still names the signer"));
            }
        return (removed.Count, dss);
    }

    /// <summary>§12.8.1 Table 255: the text strings of a signature dictionary that name or place its signer.</summary>
    internal static readonly string[] SignerKeys = { "Name", "Reason", "Location", "ContactInfo" };

    /// <summary>
    /// A signature or document time-stamp dictionary (§12.8.1, §12.8.5). <c>/Type</c>
    /// is optional there and UR3 signatures omit it, so <c>/ByteRange</c>, which
    /// nothing else has, identifies one too.
    /// </summary>
    internal static bool IsSignatureDictionary(PdfDictionary dict) =>
        dict.GetNameOrNull("Type") is "Sig" or "DocTimeStamp" || dict.GetOptional("ByteRange") != null;

    /// <summary>Every signature dictionary the object graph reaches.</summary>
    internal static List<PdfDictionary> SignatureDictionaries(PdfDocument document) =>
        ReachableDictionaries(document).Where(IsSignatureDictionary).ToList();

    /// <summary>
    /// The bytes of every certificate-bearing value of <paramref name="signatures"/>
    /// (<c>/Contents</c>, <c>/Cert</c>) and of the catalog's <c>/DSS</c>: each string
    /// and each decodable stream found by walking them.
    /// </summary>
    internal static IEnumerable<byte[]> CertificateData(PdfDocument document, IEnumerable<PdfDictionary> signatures)
    {
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(PdfObject? Node, int Depth)>();
        stack.Push((document.Catalog.GetOptional("DSS"), 0));
        foreach (var sig in signatures)
        {
            stack.Push((sig.GetOptional("Contents"), 0));
            stack.Push((sig.GetOptional("Cert"), 0));
        }
        while (stack.Count > 0)
        {
            var (node, depth) = stack.Pop();
            if (node == null || depth > 32) continue;
            var value = Resolve(document, node);
            if (!visited.Add(value)) continue;
            switch (value)
            {
                case PdfString s: yield return s.Bytes; break;
                case PdfStream stream:
                    yield return stream.IsFiltered && !stream.TryEnsureDecoded() ? stream.EncodedData : stream.DecodedData;
                    break;
                case PdfDictionary dict: foreach (var (_, v) in dict) stack.Push((v, depth + 1)); break;
                case PdfArray array: foreach (var v in array) stack.Push((v, depth + 1)); break;
            }
        }
    }

    /// <summary>§12.7.4.1: <c>/FT</c> is inheritable, so a widget kid finds it on an ancestor.</summary>
    private static string? FieldType(PdfDocument document, PdfDictionary field)
    {
        PdfDictionary? node = field;
        for (var depth = 0; node != null && depth < 32; depth++)
        {
            if (node.GetNameOrNull("FT") is { } type) return type;
            node = Resolve(document, node.GetOptional("Parent") ?? PdfNull.Instance) as PdfDictionary;
        }
        return null;
    }

    /// <summary>
    /// How many structure elements carry <c>/Alt</c> or <c>/ActualText</c> with
    /// NO content link — no <c>/MCID</c> and no <c>/OBJR</c> anywhere under
    /// <c>/K</c> (#1586).
    /// </summary>
    /// <remarks>
    /// <para>The measured trap: a <c>/Figure</c> whose <c>/Alt</c> describes an
    /// image an AREA redaction blacked out.
    /// <c>StructureTreeRedactionScrubber</c> has two passes and both are blind
    /// to it by construction — pass 1 needs a structural link to the redaction
    /// area, pass 2 content-matches the carrier against text the glyph pass
    /// REMOVED, and an image redaction removes no text.</para>
    /// <para><b>Counted, not removed.</b> Deleting the <c>/Alt</c> of every
    /// figure near a redaction would be a guess: an image can be blacked out in
    /// one corner and correctly described everywhere else, and an <c>/Alt</c> is
    /// all a blind reader gets. So Standard SURFACES it (a carrier row that
    /// makes <c>IsCleanSuccess</c> false) and Maximum removes the whole value.
    /// Same shape as <c>HyphenatedTermCandidate</c>: report the gap, do not
    /// paper over it.</para>
    /// </remarks>
    internal static int CountUnlinkedAlternateText(PdfDocument document)
        => UnlinkedAlternateTextElements(document).Count;

    /// <summary>The elements <see cref="CountUnlinkedAlternateText"/> counts.</summary>
    private static List<PdfDictionary> UnlinkedAlternateTextElements(PdfDocument document)
    {
        var found = new List<PdfDictionary>();
        if (Resolve(document, document.Catalog.GetOptional("StructTreeRoot") ?? PdfNull.Instance)
            is not PdfDictionary root) return found;

        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<PdfObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            if (Resolve(document, stack.Pop()) is not PdfDictionary node || !visited.Add(node))
                continue;

            var kids = node.GetOptional("K");
            if (node.GetNameOrNull("Type") == "StructElem"
                && (node.GetOptional("Alt") != null || node.GetOptional("ActualText") != null)
                && !HasContentLink(document, kids))
            {
                found.Add(node);
            }

            switch (Resolve(document, kids ?? PdfNull.Instance))
            {
                case PdfArray array: foreach (var k in array) stack.Push(k); break;
                case PdfDictionary dict: stack.Push(dict); break;
            }
        }
        return found;
    }

    /// <summary>
    /// Deal with the unlinked alternate text <see
    /// cref="CountUnlinkedAlternateText"/> found: REMOVE it when the
    /// structure-tree carrier is in <see cref="CarrierScrubMode.RemoveWhole"/>
    /// (Maximum), otherwise leave it and let the caller REPORT it.
    /// </summary>
    /// <returns>
    /// <c>Refused</c> — elements left in place for the caller to raise as a
    /// carrier refusal; <c>Removed</c> — elements whose alternate text was
    /// dropped.
    /// </returns>
    internal static (int Refused, int Removed) ResolveUnlinkedAlternateText(
        PdfDocument document, RedactionOptions options)
    {
        if ((options.Carriers & Excise.Core.Redaction.RedactionCarriers.StructTree) == 0) return (0, 0);
        var count = CountUnlinkedAlternateText(document);
        if (count == 0) return (0, 0);
        if (options.CarrierPolicy.ModeFor(Excise.Core.Redaction.RedactionCarriers.StructTree)
            != Excise.Core.Redaction.CarrierScrubMode.RemoveWhole)
        {
            return (count, 0);
        }

        var removed = 0;
        foreach (var element in UnlinkedAlternateTextElements(document))
        {
            var had = element.Remove("Alt") | element.Remove("ActualText");
            if (had) removed++;
        }
        document.InvalidateDerivedState(PdfDocumentDerivedStateScope.StructureAndTagging);
        return (0, removed);
    }

    /// <summary>
    /// Whether <paramref name="kids"/> reaches any marked-content id or object
    /// reference — i.e. whether the element is tied to actual page content.
    /// </summary>
    private static bool HasContentLink(PdfDocument document, PdfObject? kids)
    {
        // #2647: each node is read once, however many kids share it.
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject?>();
        pending.Push(kids);
        while (pending.Count > 0)
        {
            switch (Resolve(document, pending.Pop() ?? PdfNull.Instance))
            {
                case PdfInteger: return true;                      // a bare MCID
                case PdfArray array when visited.Add(array):
                    foreach (var item in array) pending.Push(item);
                    break;
                case PdfDictionary dict when visited.Add(dict):
                    var type = dict.GetNameOrNull("Type");
                    if (type is "MCR" or "OBJR") return true;
                    if (dict.GetOptional("MCID") != null) return true;
                    // A nested StructElem is a link only if ITS kids reach content.
                    pending.Push(dict.GetOptional("K"));
                    break;
            }
        }
        return false;
    }

    // ───────────────────────── shared helpers ─────────────────────────

    private static PdfObject Resolve(PdfDocument document, PdfObject obj)
    {
        try { return document.Resolve(obj); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return PdfNull.Instance; }
    }

    /// <summary>The pages the page tree gives; <see cref="Apply"/> refuses each one skipped.</summary>
    private static IEnumerable<PdfPage> SafePages(PdfDocument document)
    {
        for (var i = 1; i <= document.PageCount; i++)
        {
            PdfPage page;
            try { page = document.GetPage(i); }
            // Reported once per page as a refusal at the end of Apply.
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { continue; }
            yield return page;
        }
    }

    private static IEnumerable<PdfDictionary> Annotations(PdfDocument document)
    {
        foreach (var page in SafePages(document))
        {
            if (Resolve(document, page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance)
                is not PdfArray annots) continue;
            foreach (var item in annots)
                if (Resolve(document, item) is PdfDictionary annot)
                    yield return annot;
        }
    }

    /// <summary>
    /// Every dictionary reachable from the trailer, once each — including
    /// stream dictionaries and dictionaries nested directly inside another
    /// object. Same walk <c>PdfAttachmentGraph.ReachableFileSpecs</c> uses
    /// (#1582): enumerate the reachable OBJECT NUMBERS, then descend through
    /// the direct objects inside each.
    /// </summary>
    /// <remarks>
    /// <para>The direct objects inside each indirect one are walked with a
    /// worklist and a visited set, in the same pre-order the recursion had,
    /// with no depth cap: the cap (64) left an action nested deeper than that
    /// in direct dictionaries out of the list, so no pass ever saw it and a
    /// <c>/Launch</c> filename survived a clean report.</para>
    /// <para>No catch around <c>ComputeReachableObjects</c>: it catches what one
    /// object throws itself, and an empty list here would make every pass that
    /// reads it remove and refuse nothing in silence. An object
    /// <c>GetObject</c> throws on is skipped; the save reads objects through the
    /// same store and does not write one it cannot read either.</para>
    /// </remarks>
    internal static List<PdfDictionary> ReachableDictionaries(PdfDocument document)
    {
        var result = new List<PdfDictionary>();
        var reachable = document.ComputeReachableObjects();

        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>();
        // Only a dictionary or an array holds more. A reference is a separate object,
        // enumerated by number below.
        void Push(PdfObject value)
        {
            if (value is PdfDictionary or PdfArray) pending.Push(value);
        }
        void Walk(PdfObject root)
        {
            Push(root);
            while (pending.TryPop(out var obj))
            {
                if (!visited.Add(obj)) continue;
                switch (obj)
                {
                    // PdfStream derives from PdfDictionary, so the dictionary case
                    // covers a stream's own dictionary entries too.
                    case PdfDictionary dict:
                        result.Add(dict);
                        foreach (var value in dict.Values.Reverse()) Push(value);
                        break;
                    case PdfArray array:
                        for (var i = array.Count - 1; i >= 0; i--) Push(array[i]);
                        break;
                }
            }
        }

        // The catalog is reachable by definition; include the trailer's own
        // dictionary chain so /Info and /Encrypt are not missed.
        Walk(document.Catalog);
        foreach (var objectNumber in reachable.OrderBy(n => n))
        {
            PdfObject obj;
            try { obj = document.GetObject(objectNumber); }
            // See the remarks: the writer cannot write an object the store cannot read either.
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { continue; }
            Walk(obj);
        }
        return result;
    }
}
