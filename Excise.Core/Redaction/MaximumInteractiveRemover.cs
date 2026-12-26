using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Maximum-profile removals of links, markup, field names, and interactive form content (#1586, #1857).
/// </summary>
internal static class MaximumInteractiveRemover
{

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
    internal static (int Links, int Markup, int ReanchoredFiles) RemoveAnnotations(
        PdfDocument document, bool removeLinks, bool removeMarkup, bool keepAttachments,
        HashSet<PdfDictionary> removed)
    {
        int links = 0, markup = 0;
        var orphanedFileSpecs = new List<PdfObject>();
        foreach (var page in RedactionObjectGraph.SafePages(document))
        {
            if (RedactionObjectGraph.Resolve(document, page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance)
                is not PdfArray annots) continue;

            var keep = new List<PdfObject>();
            foreach (var item in annots)
            {
                if (RedactionObjectGraph.Resolve(document, item) is PdfDictionary annot)
                {
                    var subtype = annot.GetNameOrNull("Subtype");
                    if (removeLinks && subtype == "Link")
                    {
                        if (keepAttachments) orphanedFileSpecs.AddRange(RedactionAttachmentAnchor.FileSpecsUnder(document, annot));
                        links++;
                        removed.Add(annot);
                        continue;
                    }
                    if (removeMarkup && subtype != null && HiddenAnnotationRemover.MarkupSubtypes.Contains(subtype))
                    {
                        if (keepAttachments)
                        {
                            orphanedFileSpecs.AddRange(RedactionAttachmentAnchor.FileSpecsUnder(document, annot));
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
        return (links, markup, RedactionAttachmentAnchor.ReanchorOrphanedFiles(document, orphanedFileSpecs));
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
    internal static int RemoveFieldNames(PdfDocument document)
    {
        if (RedactionObjectGraph.Resolve(document, document.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance)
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
            var resolved = RedactionObjectGraph.Resolve(document, node);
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
    internal static (int Flattened, int Signatures, int Unpainted, bool FormRemains) FlattenInteractive(
        PdfDocument document)
    {
        var flattened = 0;
        try { flattened = document.FlattenAcroForm(); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { /* FormRemains reports it */ }

        int signatures = 0, unpainted = 0;
        foreach (var page in RedactionObjectGraph.SafePages(document))
        {
            if (RedactionObjectGraph.Resolve(document, page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance)
                is not PdfArray annots) continue;
            var keep = new List<PdfObject>();
            foreach (var item in annots)
            {
                if (RedactionObjectGraph.Resolve(document, item) is PdfDictionary annot && annot.GetNameOrNull("Subtype") == "Widget")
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
            RedactionObjectGraph.Resolve(document, document.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance) is PdfDictionary);
    }

    /// <summary>§12.7.4.1: <c>/FT</c> is inheritable, so a widget kid finds it on an ancestor.</summary>
    internal static string? FieldType(PdfDocument document, PdfDictionary field)
    {
        PdfDictionary? node = field;
        for (var depth = 0; node != null && depth < 32; depth++)
        {
            if (node.GetNameOrNull("FT") is { } type) return type;
            node = RedactionObjectGraph.Resolve(document, node.GetOptional("Parent") ?? PdfNull.Instance) as PdfDictionary;
        }
        return null;
    }
}
