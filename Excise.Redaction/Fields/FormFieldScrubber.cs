using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Fields;

/// <summary>What one scrub takes out of each form field it selects.</summary>
internal interface IFormFieldCut
{
    /// <summary>
    /// Cut <paramref name="field"/>'s values and the appearances of the field and its widgets.
    /// Returns whether anything changed.
    /// </summary>
    bool Cut(PdfField field);
}

/// <summary>
/// Runs a cut over the form fields a redaction selects on one page, then sees to it that every
/// widget it touched can still be drawn. What is cut is the <see cref="IFormFieldCut"/>'s business:
/// <see cref="WholeFieldCut"/> where only a rectangle is known, <see cref="TermFieldCut"/> where the
/// term is.
/// </summary>
internal static class FormFieldScrubber
{
    /// <param name="selected">Whether a field, with its widgets, is one to scrub.</param>
    public static bool Scrub(
        PdfPage page, Func<PdfField, IReadOnlyList<PdfFieldWidget>, bool> selected, IFormFieldCut cut)
    {
        IReadOnlyList<PdfField> fields;
        // #2040: every field with a widget on this page, not only those whose
        // FIRST widget is here: a match or an area on page 2 of a field
        // repeated on pages 1 and 2 otherwise scrubbed nothing.
        try { fields = page.GetFormFieldsWithWidgetsOnPage(); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // #2365: fields that cannot be listed were not checked against the
            // redaction. Returning quietly let an area redaction report success
            // over a widget that may still show the redacted value.
            RecordUnreadableFormFields(page, ex);
            return false;
        }

        var changed = false;
        // #1499: every widget this scrub ran over, so its appearance can be
        // accounted for ONCE at the end (see SettleWidgetAppearances). A
        // HashSet<PdfDictionary> is reference-keyed — PdfDictionary does not
        // override Equals — which is what dedupes the merged field/widget dict.
        var touchedWidgets = new HashSet<PdfDictionary>();
        foreach (var field in fields)
        {
            if (!selected(field, WidgetsOf(field)) || IsKept(page.Document, field))
                continue;

            changed |= cut.Cut(field);

            // #1499: the widgets whose appearance this field's scrub just
            // settled. A field that is its own widget has it in
            // WidgetDictionaries already (PdfAcroFormParser adds the field dict
            // for /Subtype /Widget); a field with neither is the odd
            // rect-derived case (WidgetsOf), where RawDictionary is the only
            // holder there is.
            if (field.WidgetDictionaries.Count > 0)
                touchedWidgets.UnionWith(field.WidgetDictionaries);
            else
                touchedWidgets.Add(field.RawDictionary);
        }

        if (changed)
            changed |= SettleWidgetAppearances(page.Document, touchedWidgets);

        return changed;
    }

    /// <summary>The field's widgets, or one made of its own <c>/Rect</c> when it lists none.</summary>
    private static IReadOnlyList<PdfFieldWidget> WidgetsOf(PdfField field) =>
        field.Widgets.Count > 0 ? field.Widgets
        : field.Rect is { } rect ? [new PdfFieldWidget(rect, field.PageNumber, exportValue: null)]
        : [];

    /// <summary>#2567: a field the reviewer kept.</summary>
    private static bool IsKept(PdfDocument document, PdfField field) =>
        document.RedactionLedger.Kept is { } kept
        && (kept.Holds(field.RawDictionary) || field.WidgetDictionaries.Any(kept.Holds));

    /// <summary>
    /// #1499 — decide, PER WIDGET, what the scrubbed form still needs.
    ///
    /// <para><b>What this replaces.</b> The scrub used to end with
    /// <c>SetAcroFormNeedAppearances()</c> whenever ANYTHING changed. That is
    /// wrong twice over. It contradicts #1098 — the appearance stream was just
    /// rewritten to remove the term's glyphs, and the flag asks the viewer to
    /// throw that away and re-typeset from <c>/V</c>. And
    /// <c>/NeedAppearances</c> is forbidden by PDF/A (ISO 19005-2 6.4.1#3,
    /// ISO 19005-1 6.9#1), so redacting one field silently cost the whole
    /// output file its conformance.</para>
    ///
    /// <para>The rule now:</para>
    /// <list type="bullet">
    ///   <item>Widget still has an <c>/AP /N</c> — #1098 rewrote it, or it was
    ///     never dropped. It is accurate for the scrubbed value. Nothing to
    ///     do, and no flag: this is the common path and it is now PDF/A-clean
    ///     for every document, not only archival ones.</item>
    ///   <item>Widget has no appearance and the document targets PDF/A — write
    ///     an EMPTY one. An appearance is required (19005-2 6.3.3#1, 19005-1
    ///     6.9#2) and the flag that used to stand in for it is forbidden
    ///     (19005-2 6.4.1#3, 19005-1 6.9#1). ⚠️ 19005-1 has no zero-size
    ///     exemption where 19005-2 does, so a degenerate widget that
    ///     <see cref="AcroFormAuthoring.TryWriteEmptyAppearance"/> refuses stays
    ///     non-conformant under PDF/A-1b — the #623 invisible-signature shape,
    ///     unchanged by this fix.</item>
    ///   <item>An area emptied the field: <see cref="WholeFieldCut"/> has already drawn
    ///     its border, so it counts as the first case.</item>
    ///   <item>Widget has no appearance and the document is not PDF/A — set the
    ///     flag exactly as before, so a viewer that honours it still draws the
    ///     remaining value. #1499's acceptance: non-PDF/A behaves as
    ///     before.</item>
    /// </list>
    ///
    /// <para>⚠️ An already-set <c>/NeedAppearances</c> on the INPUT is left
    /// alone. Clearing it would change how fields this redaction never touched
    /// are rendered, which is outside the requested delta.</para>
    /// </summary>
    private static bool SettleWidgetAppearances(PdfDocument document, IEnumerable<PdfDictionary> widgets)
    {
        var changed = false;
        var needAppearances = false;
        // Hoisted: the getter inflates and decodes the XMP packet, and this runs
        // once per widget, per page, per term.
        var targetsPdfA = document.TargetsPdfA;

        foreach (var widget in widgets)
        {
            if (HasNormalAppearance(document, widget))
                continue;

            if (targetsPdfA)
            {
                // No fallback to the flag here — PDF/A forbids it. When even an
                // empty appearance cannot be written (no readable /Rect, or the
                // zero-size invisible-signature shape #623 deliberately keeps
                // appearance-less), leaving the widget as it is is the only move
                // that does not break conformance by itself.
                changed |= AcroFormAuthoring.TryWriteEmptyAppearance(document, widget);
                continue;
            }

            needAppearances = true;
        }

        if (needAppearances)
        {
            document.SetAcroFormNeedAppearances();
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Does <paramref name="widget"/> still carry a resolvable <c>/AP /N</c>?
    /// <c>/N</c> is a stream for text and choice widgets and a state dictionary
    /// for buttons (§12.5.5) — <see cref="PdfStream"/> derives from
    /// <see cref="PdfDictionary"/>, so one check covers both. An <c>/AP</c>
    /// whose <c>/N</c> resolves to neither is as good as absent.
    /// </summary>
    private static bool HasNormalAppearance(PdfDocument document, PdfDictionary widget)
    {
        if (widget.ResolveDictionary(document, "AP") is not { } ap)
            return false;
        return ap.ResolveDictionary(document, "N") is not null;
    }

    private static void RecordUnreadableFormFields(PdfPage page, Exception ex)
    {
        var carrier = $"form fields on page {page.PageNumber}";
        var ledger = page.Document.RedactionLedger;
        if (ledger.AnnotationCutRefusals.Any(r => r.Carrier == carrier)) return;
        // Widgets are annotations: the refusal rides with the annotation rows,
        // which every redaction report and the redacted-copy dialog read.
        ledger.RecordAnnotationCut(0, [new CarrierResult(carrier, false,
            $"the page's form fields could not be read ({ex.GetType().Name}), so none was checked against " +
            "the redaction; a field there may still show the redacted text")]);
    }
}
