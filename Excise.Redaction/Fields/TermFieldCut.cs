using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction.Carriers;

namespace Excise.Redaction.Fields;

/// <summary>
/// The cut of a text redaction: the term leaves the field's values, options and appearances, and the
/// rest of the field stays (#1038). See <see cref="InteractiveRedactionScrubber.ScrubTerm(PdfPage,
/// PdfRectangle, TermQuery)"/> for why.
/// </summary>
internal sealed class TermFieldCut : IFormFieldCut
{
    private static readonly string[] SelectionKeys = ["V", "DV"];
    private static readonly string[] ValueKeys = ["V", "DV", "RV"];

    private readonly PdfDocument _document;
    private readonly TermQuery _query;
    private readonly TermScrubState _state;
    private readonly OrphanCandidates _orphans;
    private readonly IReadOnlySet<PdfDictionary> _drewTerm;
    private readonly WidgetAppearanceCut _appearances;

    /// <param name="drewTerm">The widgets whose appearance the term was found in.</param>
    public TermFieldCut(
        PdfPage page, TermQuery query, TermScrubState state, OrphanCandidates orphans, IReadOnlySet<PdfDictionary> drewTerm)
    {
        _document = page.Document;
        _query = query;
        _state = state;
        _orphans = orphans;
        _drewTerm = drewTerm;
        _appearances = new WidgetAppearanceCut(page, query, state);
    }

    /// <remarks>
    /// <para>#1760: /V on a Button holds an on/off STATE NAME
    /// (checkbox/radio), never human-readable text — but a PUSHBUTTON's
    /// /AP/N is very commonly a direct content stream that draws a
    /// CUSTOM CAPTION as real glyphs (issue15053: "This Button can be
    /// toggled", painted text, no /V at all). The value carriers
    /// (V/DV/RV/Opt) genuinely do not apply to a button and stay
    /// skipped, but the #1098 appearance-stream rewrite must NOT be —
    /// this used to skip buttons entirely, including that rewrite,
    /// which is exactly how a pushbutton's caption survived a redaction
    /// that reported success.</para>
    ///
    /// <para>Signature fields USED to be excluded on
    /// the same "no text" assumption — but #669 fixed TextExtractor to
    /// read a signature widget's /AP/N appearance text (a real
    /// "Digitally signed by…" block), so a match can now legitimately
    /// reach here for a Signature field too, and skipping it would be
    /// exactly the "found but not removable" gap #660 already had to
    /// fix for FreeText. Removing /V on a Signature field drops the
    /// reference to the signature dictionary (whose /Reason, /Name,
    /// /Location strings can restate the same text as the appearance)
    /// — since Save() only serializes objects reachable from the
    /// trailer, letting that reference go is enough for the dictionary
    /// to fall out of the saved bytes with no separate prune step
    /// needed for it specifically.</para>
    /// </remarks>
    public bool Cut(PdfField field)
    {
        var dictionary = field.RawDictionary;
        _orphans.Watch(dictionary.GetOptional("AP"));

        var changed = false;
        // #2059: a widget whose appearance does not draw the term keeps it,
        // unless the cut value may be shown in a form the term search cannot
        // see: a format or keystroke action (§12.6.3) shows /V as "$1,234.50"
        // or a reordered date. Then no appearance of the field is kept on
        // the strength of not holding the term.
        var valueMayBeRestated = false;
        if (field.FieldType != PdfFieldType.Button)
            changed |= CutValue(field, out valueMayBeRestated);

        // #1098/#1760: rewrite the appearance to remove the term's
        // GLYPHS so the field (button caption included) still renders
        // its remaining text in readers that ignore /NeedAppearances.
        // Drops /AP (leak-safe) only if the rewrite can't be done —
        // for a checkbox/radio whose /AP/N is a STATE DICTIONARY
        // (§12.5.6.19), AppearanceStreamRedactor correctly refuses to
        // rewrite it (no readable stream), so this falls back to
        // dropping /AP: the same fail-closed policy every other field
        // type already gets when its widget rect intersects the match.
        changed |= _appearances.Cut(dictionary, valueMayBeRestated);

        if (field.FieldType == PdfFieldType.Choice)
        {
            // #2039: before the display strings are cut, so the options
            // whose display holds the term can still be told apart.
            changed |= CutSelection(dictionary);
            changed |= CutOptions(dictionary);
        }

        changed |= CutCaptions(dictionary);
        foreach (var widget in field.WidgetDictionaries)
        {
            changed |= CutCaptions(widget);
            _orphans.Watch(widget.GetOptional("AP"));
            changed |= _appearances.Cut(widget, valueMayBeRestated);
        }
        return changed;
    }

    /// <summary>A button's captions. A button without an appearance shows them itself.</summary>
    private bool CutCaptions(PdfDictionary widget)
    {
        var changed = false;
        if (widget.ResolveDictionary(_document, "MK") is { } looks)
        {
            foreach (var key in FormFieldCarrierScrubber.CaptionKeys)
                changed |= CutString(looks, key);
        }
        return changed;
    }

    /// <summary>
    /// The values a text, choice or signature field stores: <c>/V</c>, <c>/DV</c> and <c>/RV</c>.
    /// </summary>
    /// <param name="mayBeRestated">Whether an appearance can show the cut value in a form the term
    /// search does not see.</param>
    private bool CutValue(PdfField field, out bool mayBeRestated)
    {
        var dictionary = field.RawDictionary;
        // #1038: cut the term out, keep the rest of the value. See
        // ScrubTerm for what deleting it instead cost on a real file.
        var valueCut = CutString(dictionary, "V");
        var changed = CutString(dictionary, "DV");
        valueCut |= DropRichText(dictionary, valueCut);

        // A producer may hang /AA on each widget rather than the field.
        var formats = HasFormatAction(dictionary) || field.WidgetDictionaries.Any(HasFormatAction);
        mayBeRestated = valueCut && formats;

        if (!valueCut && ShowedAStoredValueFormatted(field, formats))
            changed |= DropStoredValue(dictionary);
        return changed || valueCut;
    }

    /// <summary>
    /// #1581: <c>/RV</c>, the rich-text value (§12.7.4.3). It is an independent carrier — a field can
    /// have /RV and NO /V at all — and mutool DRAWS it, so the term stayed both in the file and on the
    /// page while every /V assertion read clean. #2658: dropped, not cut, when it or the plain value
    /// holds the term.
    /// </summary>
    private bool DropRichText(PdfDictionary field, bool valueCut)
    {
        if (field.GetOptional("RV") is not { } rich || !(valueCut || RichTextHoldsTerm(rich)))
            return false;
        _orphans.Watch(rich);
        return field.Remove("RV");
    }

    private bool RichTextHoldsTerm(PdfObject rich) =>
        MarkupText.StringOrStream(_document, rich, out _) is { } text && MarkupText.Readings(text).Any(_query.IsIn);

    /// <summary>
    /// #2369: the other way round. The page showed "(202) 555-0143" and the term was cut
    /// from there; /V holds 2025550143, which no search for the term finds. What a format
    /// did cannot be undone character by character, so the value goes. A file redacted before
    /// has lost its format scripts, so a number shown from a stored number counts too.
    /// </summary>
    private bool ShowedAStoredValueFormatted(PdfField field, bool formats) =>
        (formats ? _query.Text.Any(char.IsLetterOrDigit) : _query.Text.Any(char.IsDigit) && field.Value?.Any(char.IsDigit) == true)
        && (_drewTerm.Contains(field.RawDictionary) || field.WidgetDictionaries.Any(_drewTerm.Contains));

    private bool DropStoredValue(PdfDictionary field)
    {
        var dropped = false;
        foreach (var key in ValueKeys)
        {
            _orphans.Watch(field.GetOptional(key));
            dropped |= field.Remove(key);
        }
        if (dropped)
            _state.DroppedFormattedValues++;
        return dropped;
    }

    /// <summary>
    /// Cut the term out of a value carrier in place. Returns false when the
    /// carrier does not hold the term — in which case it is LEFT ALONE, since
    /// deleting a value that never contained the match is pure destruction.
    /// </summary>
    private bool CutString(PdfDictionary dictionary, string key)
    {
        var raw = dictionary.GetOptional(key);
        if (raw == null) return false;
        // #2658: a list with several choices has an array, and a long value may be a stream.
        if (_document.Resolve(raw) is PdfArray values)
        {
            var cuts = values.Select(v => MarkupText.StringOrStream(_document, v, out _) is { } text
                ? _query.CutFrom(text) : null).ToList();
            if (cuts.TrueForAll(c => c == null)) return false;
            _orphans.Watch(raw);
            dictionary[key] = new PdfArray(values.Select((v, i) => cuts[i] is { } cut ? new PdfString(cut) : v).ToArray());
            return true;
        }
        if (MarkupText.StringOrStream(_document, raw, out _) is not { } value) return false;

        var redacted = _query.CutFrom(value);
        if (redacted == null) return false;

        // The old value may be its own indirect object still holding the term.
        // Capturing it here lets the unreachability prune drop it once the
        // field points at the direct replacement instead.
        _orphans.Watch(raw);
        dictionary.SetString(key, redacted);
        return true;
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
    private bool CutSelection(PdfDictionary field)
    {
        if (field.ResolveArray(_document, "Opt") is not { } options)
            return false;

        var saves = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in options)
        {
            if (_document.Resolve(item) is not PdfArray { Count: >= 2 } pair
                || _document.Resolve(pair[0]) is not PdfString save
                || _document.Resolve(pair[1]) is not PdfString display
                || !_query.IsIn(display.Value))
                continue;
            saves.Add(save.Value);
            pair[0] = new PdfString(string.Empty);
        }
        if (saves.Count == 0)
            return false;
        _orphans.Watch(field.GetOptional("Opt"));

        if (ForgetSelection(field, saves))
            field.Remove("I");
        return true;
    }

    /// <summary>Take the options <paramref name="saves"/> names out of the field's value and default value.</summary>
    private bool ForgetSelection(PdfDictionary field, HashSet<string> saves)
    {
        var changed = false;
        foreach (var key in SelectionKeys)
        {
            var raw = field.GetOptional(key);
            switch (raw == null ? null : _document.Resolve(raw))
            {
                case PdfString s when saves.Contains(s.Value):
                    _orphans.Watch(raw);
                    field.Remove(key);
                    changed = true;
                    break;

                case PdfArray values:
                    var kept = new PdfArray();
                    foreach (var v in values)
                    {
                        if (_document.Resolve(v) is PdfString s2 && saves.Contains(s2.Value))
                            continue;
                        kept.Add(v);
                    }
                    if (kept.Count != values.Count)
                    {
                        _orphans.Watch(raw);
                        field[key] = kept;
                        changed = true;
                    }
                    break;
            }
        }
        return changed;
    }

    /// <summary>
    /// Cut the term out of each <c>/Opt</c> entry rather than dropping the
    /// option list. Entries are either a string or a two-element
    /// [export, display] array (§12.7.4.4); both forms are handled.
    /// </summary>
    private bool CutOptions(PdfDictionary field)
    {
        var raw = field.GetOptional("Opt");
        if (raw == null) return false;
        if (_document.Resolve(raw) is not PdfArray options) return false;

        var changed = false;
        for (var i = 0; i < options.Count; i++)
        {
            switch (_document.Resolve(options[i]))
            {
                case PdfString entry:
                    if (_query.CutFrom(entry.Value) is { } cut)
                    {
                        options[i] = new PdfString(cut);
                        changed = true;
                    }
                    break;

                case PdfArray pair:
                    for (var j = 0; j < pair.Count; j++)
                    {
                        if (_document.Resolve(pair[j]) is PdfString s2 &&
                            _query.CutFrom(s2.Value) is { } cut2)
                        {
                            pair[j] = new PdfString(cut2);
                            changed = true;
                        }
                    }
                    break;
            }
        }

        if (changed)
            _orphans.Watch(raw);
        return changed;
    }

    /// <summary>
    /// #2059 — does (or did, before the redaction profile removed its scripts)
    /// the field carry a format (<c>/F</c>) or keystroke (<c>/K</c>) action
    /// (§12.6.3)? Either can make an appearance show the value in a form other
    /// than <c>/V</c>'s text.
    /// </summary>
    private bool HasFormatAction(PdfDictionary field)
    {
        // The action may be inherited from a parent field.
        foreach (var at in FieldTree.SelfAndAbove(_document.Resolve, field))
        {
            if (_document.RedactionLedger.HadFormatAction(at)
                || (at.ResolveDictionary(_document, "AA") is { } actions
                    && (actions.GetOptional("F") != null || actions.GetOptional("K") != null)))
                return true;
        }
        return false;
    }
}
