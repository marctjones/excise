using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Removes appearances and text of Hidden/NoView annotations (#1586, #1799).
/// </summary>
internal static class HiddenAnnotationRemover
{
    /// <summary>§12.5.3 Table 165: Hidden (bit 2) and NoView (bit 6).</summary>
    internal const int AnnotationFlagHidden = 1 << 1;
    internal const int AnnotationFlagNoView = 1 << 5;

    /// <summary>
    /// §12.5.6.2 markup annotations, plus the Popup that belongs to one. A
    /// Redact annotation is NOT here: it is the instruction, and removing it is
    /// the job of the redaction that applies it.
    /// </summary>
    internal static readonly HashSet<string> MarkupSubtypes = new(StringComparer.Ordinal)
    {
        "Text", "FreeText", "Line", "Square", "Circle", "Polygon", "PolyLine",
        "Highlight", "Underline", "Squiggly", "StrikeOut", "Stamp", "Caret",
        "Ink", "Popup", "FileAttachment", "Sound", "Movie",
    };

    // ───────────────────────── hidden appearances ─────────────────────────

    internal static int RemoveHiddenAppearances(PdfDocument document)
    {
        var removed = 0;
        foreach (var annot in RedactionObjectGraph.Annotations(document))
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
    internal static readonly string[] AnnotationTextKeys = { "Contents", "RC", "Subj" };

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
    internal static (int Dropped, int Scrubbed) RemoveHiddenAnnotationText(
        PdfDocument document, bool keepAttachments, HashSet<PdfDictionary> removed)
    {
        int dropped = 0, scrubbed = 0;
        foreach (var page in RedactionObjectGraph.SafePages(document))
        {
            if (RedactionObjectGraph.Resolve(document, page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance)
                is not PdfArray annots) continue;

            var removedDicts = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            foreach (var item in annots)
            {
                if (RedactionObjectGraph.Resolve(document, item) is not PdfDictionary annot) continue;
                if ((annot.GetInt("F", 0) & (AnnotationFlagHidden | AnnotationFlagNoView)) == 0) continue;

                var subtype = annot.GetNameOrNull("Subtype");
                var isMarkup = subtype != null && MarkupSubtypes.Contains(subtype);
                var carriesFile = isMarkup && keepAttachments
                    && (RedactionAttachmentAnchor.FileSpecsUnder(document, annot).Any() || annot.GetOptional("Sound") != null);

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
                if (RedactionObjectGraph.Resolve(document, item) is PdfDictionary annot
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
            => RedactionObjectGraph.Resolve(document, annot.GetOptional(key) ?? PdfNull.Instance) is PdfDictionary target
               && removed.Contains(target);
    }
}
