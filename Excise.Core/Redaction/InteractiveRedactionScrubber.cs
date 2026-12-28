using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// Removes page-adjacent interactive structures that can visibly overlap a
/// redaction rectangle but live outside the page content stream.
/// </summary>
internal static class InteractiveRedactionScrubber
{
    public static bool ScrubArea(PdfPage page, PdfRectangle area)
    {
        area = area.Normalize();
        var changed = false;
        var orphans = new OrphanCandidates(page.Document);
        var removedAnnots = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);

        changed |= FormFieldScrubber.Scrub(page, IntersectsAny(page, [area]), new WholeFieldCut(orphans));
        changed |= RemoveIntersectingAnnotations(page, area, orphans, removedAnnots);

        FinishRemoval(page.Document, orphans, removedAnnots);

        if (changed)
            page.InvalidateTextExtractionCache();

        return changed;
    }

    /// <summary>
    /// The area selection: a field is scrubbed when one of its widgets on this
    /// page has a <c>/Rect</c> that intersects one of <paramref name="areas"/>.
    /// </summary>
    private static Func<PdfField, IReadOnlyList<PdfFieldWidget>, bool> IntersectsAny(
        PdfPage page, IReadOnlyList<PdfRectangle> areas)
        => (_, widgets) => areas.Count > 0 && widgets.Any(w =>
            w.PageNumber == page.PageNumber && areas.Any(a => w.Rect.IntersectsWith(a)));

    /// <summary>
    /// #1038 — the TERM-AWARE scrub. Removes the matched term from a form
    /// field's value carriers instead of deleting the carriers wholesale.
    ///
    /// <para><b>Why this exists.</b> <see cref="ScrubArea"/> knows only a
    /// rectangle, so its only safe move is to drop <c>/V</c>, <c>/DV</c>,
    /// <c>/Opt</c> and <c>/AP</c> entirely. On a field whose widget is large,
    /// that deletes everything the field holds in order to remove one word. On
    /// <c>issue18036.pdf</c> — a certificate of insurance whose body is a
    /// read-only multiline <c>/Tx</c> field — redacting <c>certificate</c>
    /// destroyed <b>545 of 568 characters</b>, measured, and reported success.
    /// The whole-operator fallback everyone assumed was responsible for that
    /// class of damage never ran (0 firings in 235 redactions).</para>
    ///
    /// <para><c>RedactText</c> knows the term, so it can do the surgery the
    /// rectangle cannot: cut the matched substring out of each value string and
    /// leave the rest of the field intact.</para>
    ///
    /// <para><b>/AP is now rewritten, not dropped (#1098).</b> The appearance
    /// stream holds the term as drawn GLYPHS; the glyph-removal engine cuts them
    /// out of the appearance's own content (via <see cref="WidgetAppearanceCut"/>)
    /// so the field still renders its remaining text in readers that ignore
    /// <c>/NeedAppearances</c>. It falls back to dropping <c>/AP</c> (the old
    /// leak-safe move) only when the appearance is not text-extractable — a
    /// subsetted font with no ToUnicode, the #637 limitation.</para>
    ///
    /// <para><b>/NeedAppearances is no longer set just because something changed
    /// (#1499).</b> It used to be, at the end of every scrub — which contradicted
    /// the paragraph above (the flag tells the viewer to discard the appearance
    /// #1098 had just rewritten) and, because PDF/A forbids the flag
    /// (ISO 19005-2 6.4.1#3, ISO 19005-1 6.9#1), silently cost a redacted PDF/A
    /// form its conformance.
    /// <see cref="FormFieldScrubber"/> now decides per widget.</para>
    /// </summary>
    public static bool ScrubTerm(
        PdfPage page, PdfRectangle area, string term, bool caseSensitive,
        bool wholeWord = false,   // #1052
        SeparatorMatching separators = default)
    {
        if (string.IsNullOrEmpty(term)) return ScrubArea(page, area);
        area = area.Normalize();
        return ScrubTerm(page, [area], Array.Empty<PdfDictionary>(), [area], term, caseSensitive, wholeWord,
            new TermScrubState(), separators);
    }

    /// <summary>
    /// #2041 — the term scrub for one page pass of <c>RedactText</c>, every
    /// interactive match at once.
    ///
    /// <para><b>Fields are selected by what their appearance DRAWS.</b> A
    /// letter read from a widget's appearance names that widget
    /// (<see cref="Letter.SourceWidget"/>), and the field owning it is scrubbed
    /// wherever the glyph landed. Selecting by rectangle (the match box against
    /// the widget <c>/Rect</c>) missed a scrolled multiline field: its
    /// appearance draws the lines below <c>/Rect</c> that its <c>/BBox</c>
    /// clips, the file holds them and search finds them, and no field was
    /// scrubbed (pdfjs annotation-text-widget.pdf: "Etiam" located, 0 removed,
    /// reported survived). The match box can also fall on ANOTHER widget, whose
    /// appearance the scrub would then drop for not holding the term.</para>
    ///
    /// <para><paramref name="unattributedAreas"/> are the boxes of match letters
    /// no widget drew (a field's <c>/V</c> laid out in its <c>/Rect</c>, a
    /// hidden widget's text): those still select by rectangle, as before.
    /// <paramref name="matchAreas"/> (every interactive match) drive the
    /// non-widget annotation removal, unchanged.</para>
    /// </summary>
    internal static bool ScrubTerm(
        PdfPage page,
        IReadOnlyList<PdfRectangle> matchAreas,
        IReadOnlyCollection<PdfDictionary> drawingWidgets,
        IReadOnlyList<PdfRectangle> unattributedAreas,
        string term,
        bool caseSensitive,
        bool wholeWord,
        TermScrubState state,
        SeparatorMatching separators = default)
    {
        var changed = false;
        var orphans = new OrphanCandidates(page.Document);
        var removedAnnots = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);

        var drawn = new HashSet<PdfDictionary>(drawingWidgets, ReferenceEqualityComparer.Instance);
        var byRect = IntersectsAny(page, unattributedAreas.Select(a => a.Normalize()).ToList());
        changed |= FormFieldScrubber.Scrub(
            page,
            (field, widgets) => drawn.Contains(field.RawDictionary)
                                || field.WidgetDictionaries.Any(drawn.Contains)
                                || byRect(field, widgets),
            new TermFieldCut(page, new TermQuery(term, caseSensitive, wholeWord, separators), state, orphans, drawn));
        foreach (var area in matchAreas)
            changed |= RemoveIntersectingAnnotations(page, area.Normalize(), orphans, removedAnnots);

        FinishRemoval(page.Document, orphans, removedAnnots);

        if (changed)
            page.InvalidateTextExtractionCache();

        return changed;
    }

    /// <summary>
    /// #1753 — remove every non-widget annotation whose <c>/Rect</c> is sized
    /// to one of <paramref name="words"/> (<see cref="WordDecorationRemover.IsSizedTo"/>):
    /// an Underline or StrikeOut whose Rect is the stroke alone misses the
    /// glyph centreline the area scrub tests, and at the word's width it states
    /// the removed word's width: beside a closed gap, and on top of the
    /// covering box under every width policy (an annotation draws above the
    /// page). Returns how many went.
    /// </summary>
    public static int RemoveWordSizedAnnotations(PdfPage page, IReadOnlyList<PdfRectangle> words)
    {
        var orphans = new OrphanCandidates(page.Document);
        var removedAnnots = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var removed = RemoveAnnotations(page, rect => words.Any(word => WordDecorationRemover.IsSizedTo(rect, word)),
            orphans, removedAnnots);
        FinishRemoval(page.Document, orphans, removedAnnots);
        if (removed > 0)
            page.InvalidateTextExtractionCache();
        return removed;
    }

    private static bool RemoveIntersectingAnnotations(
        PdfPage page,
        PdfRectangle area,
        OrphanCandidates orphans,
        HashSet<PdfDictionary> removedAnnots)
        => RemoveAnnotations(page, rect => rect.IntersectsWith(area), orphans, removedAnnots) > 0;

    /// <summary>
    /// Remove every non-widget annotation whose <c>/Rect</c> <paramref name="matches"/>,
    /// and the Popup whose <c>/Parent</c> is one of them: its window, whose
    /// <c>/Parent</c> would keep it in the file (the profile's removal drops it
    /// the same way). Each removed dictionary is added to
    /// <paramref name="removedAnnots"/> for <see cref="FinishRemoval"/>.
    /// Returns how many matched; a Popup removed with its parent is not counted.
    /// </summary>
    private static int RemoveAnnotations(
        PdfPage page,
        Func<PdfRectangle, bool> matches,
        OrphanCandidates orphans,
        HashSet<PdfDictionary> removedAnnots)
    {
        var annotsObj = page.Dictionary.GetOptional("Annots");
        if (annotsObj == null)
            return 0;

        if (page.Document.Resolve(annotsObj) is not PdfArray annots)
            return 0;

        var removed = 0;
        for (var i = annots.Count - 1; i >= 0; i--)
        {
            var annotObj = annots[i];
            if (page.Document.Resolve(annotObj) is not PdfDictionary annot)
                continue;

            if (!TryGetRect(page.Document, annot.GetOptional("Rect"), out var rect) ||
                !matches(rect))
            {
                continue;
            }

            if (page.Document.RedactionLedger.Kept?.Holds(annot) == true)
                continue;   // #2567: a comment the reviewer kept

            var subtype = annot.GetNameOrNull("Subtype");
            if (subtype == "Widget")
            {
                // AcroForm field values/appearances are scrubbed above while
                // preserving empty widgets. Removing widgets here would make
                // ordinary field redaction more destructive than necessary.
                continue;
            }

            orphans.Watch(annotObj);
            annots.RemoveAt(i);
            removedAnnots.Add(annot);
            removed++;
        }

        if (removed > 0)
        {
            for (var i = annots.Count - 1; i >= 0; i--)
            {
                if (page.Document.Resolve(annots[i]) is PdfDictionary popup
                    && popup.GetNameOrNull("Subtype") == "Popup"
                    && page.Document.Resolve(popup.GetOptional("Parent") ?? PdfNull.Instance) is PdfDictionary parent
                    && removedAnnots.Contains(parent))
                {
                    orphans.Watch(annots[i]);
                    annots.RemoveAt(i);
                    removedAnnots.Add(popup);
                }
            }
        }

        return removed;
    }

    /// <summary>
    /// #2045: an annotation taken off its page is still in the file while the
    /// structure tree names it (§14.7.5.3 <c>/OBJR</c>), <c>/Contents</c> and
    /// all. The profile's own walk cuts those items; the cut, and any removed
    /// annotation still reachable after it, go on the ledger (rule 6: reported,
    /// never silent). Then what nothing reaches any more is freed.
    /// </summary>
    private static void FinishRemoval(
        PdfDocument document, OrphanCandidates orphans, HashSet<PdfDictionary> removedAnnots)
    {
        if (removedAnnots.Count > 0)
        {
            var refusals = new List<CarrierResult>();
            var cut = RedactionFeatureStripper.CutRemovedAnnotations(document, removedAnnots, refusals);
            document.RedactionLedger.RecordAnnotationCut(cut, refusals);
        }
        orphans.FreeUnreachable();
    }

    private static bool TryGetRect(PdfDocument document, PdfObject? rectObj, out PdfRectangle rect)
    {
        rect = default;
        if (rectObj == null)
            return false;

        if (document.Resolve(rectObj) is not PdfArray array || array.Count < 4)
            return false;

        if (!array[0].TryGetNumber(out var left) ||
            !array[1].TryGetNumber(out var bottom) ||
            !array[2].TryGetNumber(out var right) ||
            !array[3].TryGetNumber(out var top))
        {
            return false;
        }

        rect = new PdfRectangle(left, bottom, right, top).Normalize();
        return true;
    }
}
