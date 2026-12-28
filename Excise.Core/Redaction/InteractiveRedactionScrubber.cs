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

        changed |= ScrubFormFields(page, IntersectsAny([area]), orphans);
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
    private static Func<PdfPage, PdfField, IReadOnlyList<PdfFieldWidget>, bool> IntersectsAny(
        IReadOnlyList<PdfRectangle> areas)
        => (page, _, widgets) => areas.Count > 0 && widgets.Any(w =>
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
    /// out of the appearance's own content (via <see cref="AppearanceStreamRedactor"/>)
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
    /// <see cref="SettleWidgetAppearances"/> now decides per widget.</para>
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
        var byRect = IntersectsAny(unattributedAreas.Select(a => a.Normalize()).ToList());
        changed |= ScrubFormFields(
            page,
            (p, field, widgets) => drawn.Contains(field.RawDictionary)
                                   || field.WidgetDictionaries.Any(drawn.Contains)
                                   || byRect(p, field, widgets),
            orphans, term, caseSensitive, wholeWord, state, separators, drawn);
        foreach (var area in matchAreas)
            changed |= RemoveIntersectingAnnotations(page, area.Normalize(), orphans, removedAnnots);

        FinishRemoval(page.Document, orphans, removedAnnots);

        if (changed)
            page.InvalidateTextExtractionCache();

        return changed;
    }

    /// <summary>
    /// Cut the term out of a value carrier in place. Returns false when the
    /// carrier does not hold the term — in which case it is LEFT ALONE, since
    /// deleting a value that never contained the match is pure destruction.
    /// </summary>
    private static bool RedactStringEntry(
        PdfDocument document,
        PdfDictionary dictionary,
        string key,
        string term,
        bool caseSensitive,
        OrphanCandidates orphans,
        bool wholeWord = false,
        SeparatorMatching separators = default)
    {
        var raw = dictionary.GetOptional(key);
        if (raw == null) return false;
        // #2658: a list with several choices has an array, and a long value may be a stream.
        if (document.Resolve(raw) is PdfArray values)
        {
            var cuts = values.Select(v => MarkupText.StringOrStream(document, v, out _) is { } text
                ? TermMatch.Mask(text, [term], caseSensitive, wholeWord, separators) : null).ToList();
            if (cuts.TrueForAll(c => c == null)) return false;
            orphans.Watch(raw);
            dictionary[key] = new PdfArray(values.Select((v, i) => cuts[i] is { } cut ? new PdfString(cut) : v).ToArray());
            return true;
        }
        if (MarkupText.StringOrStream(document, raw, out _) is not { } value) return false;

        var redacted = TermMatch.Mask(value, [term], caseSensitive, wholeWord, separators);
        if (redacted == null) return false;

        // The old value may be its own indirect object still holding the term.
        // Capturing it here lets the unreachability prune drop it once the
        // field points at the direct replacement instead.
        orphans.Watch(raw);
        dictionary.SetString(key, redacted);
        return true;
    }

    /// <summary>
    /// Cut the term out of each <c>/Opt</c> entry rather than dropping the
    /// option list. Entries are either a string or a two-element
    /// [export, display] array (§12.7.4.4); both forms are handled.
    /// </summary>
    private static bool RedactOptionList(
        PdfDocument document,
        PdfDictionary field,
        string term,
        bool caseSensitive,
        OrphanCandidates orphans,
        bool wholeWord = false,
        SeparatorMatching separators = default)
    {
        var raw = field.GetOptional("Opt");
        if (raw == null) return false;
        if (document.Resolve(raw) is not PdfArray options) return false;

        var changed = false;
        for (var i = 0; i < options.Count; i++)
        {
            switch (document.Resolve(options[i]))
            {
                case PdfString entry:
                    if (TermMatch.Mask(entry.Value, [term], caseSensitive, wholeWord, separators) is { } cut)
                    {
                        options[i] = new PdfString(cut);
                        changed = true;
                    }
                    break;

                case PdfArray pair:
                    for (var j = 0; j < pair.Count; j++)
                    {
                        if (document.Resolve(pair[j]) is PdfString s2 &&
                            TermMatch.Mask(s2.Value, [term], caseSensitive, wholeWord, separators) is { } cut2)
                        {
                            pair[j] = new PdfString(cut2);
                            changed = true;
                        }
                    }
                    break;
            }
        }

        if (changed)
            orphans.Watch(raw);
        return changed;
    }

    /// <summary>
    /// #2039 — a choice field names its selection by the SAVE value of an
    /// <c>[save display]</c> option pair (§12.7.4.4; XFA 3.3 p758-760): <c>/V</c>
    /// "CAN" while the widget shows "Canada". Cutting the term out of the value
    /// strings cannot reach that: "CAN" does not contain "Canada", yet it says
    /// which option was chosen as plainly as the display text did. So for every
    /// pair whose display text holds the term, its save value is blanked and
    /// any <c>/V</c> or <c>/DV</c> selecting it is removed, with <c>/I</c> (the
    /// selected indices, which point at the same option) when the selection
    /// changed. Pairs whose display does not hold the term are left alone.
    /// </summary>
    private static bool RedactChoiceSelection(
        PdfDocument document,
        PdfDictionary field,
        string term,
        bool caseSensitive,
        OrphanCandidates orphans,
        bool wholeWord,
        SeparatorMatching separators)
    {
        if (document.Resolve(field.GetOptional("Opt") ?? PdfNull.Instance) is not PdfArray options)
            return false;

        var saves = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in options)
        {
            if (document.Resolve(item) is not PdfArray { Count: >= 2 } pair
                || document.Resolve(pair[0]) is not PdfString save
                || document.Resolve(pair[1]) is not PdfString display
                || !TermMatch.Holds(display.Value, [term], caseSensitive, wholeWord, separators))
                continue;
            saves.Add(save.Value);
            pair[0] = new PdfString(string.Empty);
        }
        if (saves.Count == 0)
            return false;
        orphans.Watch(field.GetOptional("Opt"));

        var selectionChanged = false;
        foreach (var key in new[] { "V", "DV" })
        {
            var raw = field.GetOptional(key);
            switch (raw == null ? null : document.Resolve(raw))
            {
                case PdfString s when saves.Contains(s.Value):
                    orphans.Watch(raw);
                    field.Remove(key);
                    selectionChanged = true;
                    break;

                case PdfArray values:
                    var kept = new PdfArray();
                    foreach (var v in values)
                    {
                        if (document.Resolve(v) is PdfString s2 && saves.Contains(s2.Value))
                            continue;
                        kept.Add(v);
                    }
                    if (kept.Count != values.Count)
                    {
                        orphans.Watch(raw);
                        field[key] = kept;
                        selectionChanged = true;
                    }
                    break;
            }
        }
        if (selectionChanged)
            field.Remove("I");
        return true;
    }

    private static bool ScrubFormFields(
        PdfPage page,
        Func<PdfPage, PdfField, IReadOnlyList<PdfFieldWidget>, bool> selected,
        OrphanCandidates orphans,
        string? term = null,
        bool caseSensitive = false,
        bool wholeWord = false,
        TermScrubState? state = null,
        SeparatorMatching separators = default,
        HashSet<PdfDictionary>? drewTerm = null)
    {
        state ??= new TermScrubState();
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
        var appearances = term == null ? null
            : new WidgetAppearanceCut(page, new TermQuery(term, caseSensitive, wholeWord, separators), state);
        // #1499: every widget this scrub ran over, so its appearance can be
        // accounted for ONCE at the end (see SettleWidgetAppearances). A
        // HashSet<PdfDictionary> is reference-keyed — PdfDictionary does not
        // override Equals — which is what dedupes the merged field/widget dict.
        var touchedWidgets = new HashSet<PdfDictionary>();
        foreach (var field in fields)
        {
            var widgets = field.Widgets.Count > 0
                ? field.Widgets
                : field.Rect is { } rect
                    ? new[] { new PdfFieldWidget(rect, field.PageNumber, exportValue: null) }
                    : Array.Empty<PdfFieldWidget>();

            if (!selected(page, field, widgets))
                continue;
            // #2567: a field the reviewer kept.
            if (page.Document.RedactionLedger.Kept is { } kept
                && (kept.Holds(field.RawDictionary) || field.WidgetDictionaries.Any(kept.Holds)))
                continue;

            // #1760: /V on a Button holds an on/off STATE NAME
            // (checkbox/radio), never human-readable text — but a PUSHBUTTON's
            // /AP/N is very commonly a direct content stream that draws a
            // CUSTOM CAPTION as real glyphs (issue15053: "This Button can be
            // toggled", painted text, no /V at all). The value carriers
            // (V/DV/RV/Opt) genuinely do not apply to a button and stay
            // skipped, but the #1098 appearance-stream rewrite must NOT be —
            // this used to skip buttons entirely, including that rewrite,
            // which is exactly how a pushbutton's caption survived a redaction
            // that reported success. Signature fields USED to be excluded on
            // the same "no text" assumption — but #669 fixed TextExtractor to
            // read a signature widget's /AP/N appearance text (a real
            // "Digitally signed by…" block), so a match can now legitimately
            // reach here for a Signature field too, and skipping it would be
            // exactly the "found but not removable" gap #660 already had to
            // fix for FreeText. Removing /V on a Signature field drops the
            // reference to the signature dictionary (whose /Reason, /Name,
            // /Location strings can restate the same text as the appearance)
            // — since Save() only serializes objects reachable from the
            // trailer, letting that reference go is enough for the dictionary
            // to fall out of the saved bytes with no separate prune step
            // needed for it specifically.
            var isButton = field.FieldType == PdfFieldType.Button;

            orphans.Watch(field.RawDictionary.GetOptional("AP"));

            // #2059: a widget whose appearance does not draw the term keeps it,
            // unless the cut value may be shown in a form the term search cannot
            // see: a format or keystroke action (§12.6.3) shows /V as "$1,234.50"
            // or a reordered date. Then no appearance of the field is kept on
            // the strength of not holding the term.
            var valueMayBeRestated = false;
            if (term != null)
            {
                if (!isButton)
                {
                    // #1038: cut the term out, keep the rest of the value. See
                    // ScrubTerm for what deleting it instead cost on a real file.
                    var valueCut = RedactStringEntry(
                        page.Document, field.RawDictionary, "V", term, caseSensitive, orphans, wholeWord, separators);
                    changed |= RedactStringEntry(
                        page.Document, field.RawDictionary, "DV", term, caseSensitive, orphans, wholeWord, separators);
                    // #1581: /RV, the rich-text value (§12.7.4.3). It is an
                    // independent carrier — a field can have /RV and NO /V at
                    // all — and mutool DRAWS it, so the term stayed both in
                    // the file and on the page while every /V assertion read
                    // clean.
                    // #2658: dropped, not cut, when it or the plain value holds the term.
                    if (field.RawDictionary.GetOptional("RV") is { } rich
                        && (valueCut || (MarkupText.StringOrStream(page.Document, rich, out _) is { } richText
                            && MarkupText.Readings(richText).Any(r => TermMatch.Holds(r, [term], caseSensitive, wholeWord, separators)))))
                    {
                        orphans.Watch(rich);
                        valueCut |= field.RawDictionary.Remove("RV");
                    }
                    changed |= valueCut;
                    // A producer may hang /AA on each widget rather than the field.
                    var formats = HasFormatAction(page.Document, field.RawDictionary)
                                  || field.WidgetDictionaries.Any(w => HasFormatAction(page.Document, w));
                    valueMayBeRestated = valueCut && formats;

                    // #2369: the other way round. The page showed "(202) 555-0143" and the term was cut
                    // from there; /V holds 2025550143, which no search for the term finds. What a format
                    // did cannot be undone character by character, so the value goes. A file redacted before
                    // has lost its format scripts, so a number shown from a stored number counts too.
                    if (!valueCut && drewTerm != null
                        && (formats ? term.Any(char.IsLetterOrDigit) : term.Any(char.IsDigit) && field.Value?.Any(char.IsDigit) == true)
                        && (drewTerm.Contains(field.RawDictionary) || field.WidgetDictionaries.Any(drewTerm.Contains)))
                    {
                        var dropped = false;
                        foreach (var key in new[] { "V", "DV", "RV" })
                        {
                            orphans.Watch(field.RawDictionary.GetOptional(key));
                            dropped |= field.RawDictionary.Remove(key);
                        }
                        if (dropped)
                        {
                            state.DroppedFormattedValues++;
                            changed = true;
                        }
                    }
                }
                // #1098/#1760: rewrite the appearance to remove the term's
                // GLYPHS so the field (button caption included) still renders
                // its remaining text in readers that ignore /NeedAppearances.
                // Drops /AP (leak-safe) only if the rewrite can't be done —
                // for a checkbox/radio whose /AP/N is a STATE DICTIONARY
                // (§12.5.6.19), AppearanceStreamRedactor correctly refuses to
                // rewrite it (no readable stream), so this falls back to
                // dropping /AP: the same fail-closed policy every other field
                // type already gets when its widget rect intersects the match.
                changed |= appearances!.Cut(field.RawDictionary, valueMayBeRestated);
            }
            else
            {
                if (!isButton)
                {
                    changed |= field.RawDictionary.Remove("V");
                    changed |= field.RawDictionary.Remove("DV");
                    changed |= field.RawDictionary.Remove("RV");   // #1581
                }
                // Area mode knows only a rectangle, so the whole appearance goes.
                changed |= field.RawDictionary.Remove("AP");
            }

            // Choice fields (combo/list boxes) restate every option string in
            // /Opt independent of /V — a list box's full option list is what
            // TextExtractor now surfaces for search/redaction (#661). Leaving
            // /Opt behind after wiping V/DV/AP would be a redaction leak: the
            // matched text would still sit in the saved file bytes, and a
            // reader that regenerates the appearance from NeedAppearances
            // would draw the option list right back. Stripped for every
            // Choice field here (not just list boxes) since a combo box's
            // /Opt carries the same risk even though it isn't rendered as
            // extractable text today.
            if (field.FieldType == PdfFieldType.Choice)
            {
                // #2039: before the display strings are cut, so the options
                // whose display holds the term can still be told apart.
                if (term != null)
                    changed |= RedactChoiceSelection(
                        page.Document, field.RawDictionary, term, caseSensitive, orphans, wholeWord, separators);
                changed |= term != null
                    ? RedactOptionList(
                        page.Document, field.RawDictionary, term, caseSensitive, orphans, wholeWord, separators)
                    : field.RawDictionary.Remove("Opt");
            }

            foreach (var widget in field.WidgetDictionaries)
            {
                orphans.Watch(widget.GetOptional("AP"));
                changed |= term != null
                    ? appearances!.Cut(widget, valueMayBeRestated)
                    : widget.Remove("AP");
            }

            // #1499: the widgets whose appearance this field's scrub just
            // settled. A field that is its own widget has it in
            // WidgetDictionaries already (PdfAcroFormParser adds the field dict
            // for /Subtype /Widget); a field with neither is the odd
            // rect-derived case handled above, where RawDictionary is the only
            // holder there is.
            if (field.WidgetDictionaries.Count > 0)
            {
                foreach (var widget in field.WidgetDictionaries)
                    touchedWidgets.Add(widget);
            }
            else
            {
                touchedWidgets.Add(field.RawDictionary);
            }
        }

        if (changed)
            changed |= SettleWidgetAppearances(page.Document, touchedWidgets);

        return changed;
    }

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
        if (document.Resolve(widget.GetOptional("AP") ?? PdfNull.Instance) is not PdfDictionary ap)
            return false;
        return document.Resolve(ap.GetOptional("N") ?? PdfNull.Instance) is PdfDictionary;
    }

    /// <summary>
    /// #2059 — does (or did, before the redaction profile removed its scripts)
    /// the field carry a format (<c>/F</c>) or keystroke (<c>/K</c>) action
    /// (§12.6.3)? Either can make an appearance show the value in a form other
    /// than <c>/V</c>'s text.
    /// </summary>
    private static bool HasFormatAction(PdfDocument document, PdfDictionary field)
    {
        // The action may be inherited from a parent field.
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        for (var at = field; at != null && visited.Add(at);
             at = document.Resolve(at.GetOptional("Parent") ?? PdfNull.Instance) as PdfDictionary)
        {
            if (document.RedactionLedger.HadFormatAction(at)
                || (document.Resolve(at.GetOptional("AA") ?? PdfNull.Instance) is PdfDictionary actions
                    && (actions.GetOptional("F") != null || actions.GetOptional("K") != null)))
                return true;
        }
        return false;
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
