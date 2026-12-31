using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Excise.Redaction.Carriers;

namespace Excise.Redaction.Fields;

/// <summary>
/// The cut of an area redaction. It knows only a rectangle, not what is under it, so the field's
/// values and the whole appearance go. <see cref="TermFieldCut"/> keeps the rest of the field.
/// </summary>
internal sealed class WholeFieldCut(OrphanCandidates orphans) : IFormFieldCut
{
    // The pictures a button shows beside its captions (Table 192).
    private static readonly string[] IconKeys = ["I", "RI", "IX"];

    public bool Cut(PdfField field)
    {
        var dictionary = field.RawDictionary;
        orphans.Watch(dictionary.GetOptional("AP"));

        var changed = false;
        // A button's /V is an on/off state name, never text (#1760).
        if (field.FieldType != PdfFieldType.Button)
        {
            changed |= dictionary.Remove("V");
            changed |= dictionary.Remove("DV");
            changed |= dictionary.Remove("RV");   // #1581
        }
        changed |= dictionary.Remove("AP");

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
            changed |= dictionary.Remove("Opt");

        foreach (var widget in field.WidgetDictionaries)
        {
            orphans.Watch(widget.GetOptional("AP"));
            changed |= widget.Remove("AP");
            changed |= RemoveCaptionsAndIcons(field, widget);
        }
        changed |= RemoveCaptionsAndIcons(field, dictionary);
        if (changed)
            DrawEmptied(field);
        return changed;
    }

    /// <summary>
    /// Draws the border of each emptied widget. Without an appearance, readers would be asked to draw
    /// the whole form again, and the fields beside it would change. A checkbox or radio button still
    /// needs that, because the rest of its group keeps its state. A PDF/A file gets an empty
    /// appearance from <see cref="FormFieldScrubber"/>, because a border's color may not be allowed there.
    /// </summary>
    private static void DrawEmptied(PdfField field)
    {
        if (field.FieldType == PdfFieldType.Button && !field.IsPushButton || field.Document.TargetsPdfA)
            return;
        foreach (var widget in field.WidgetDictionaries.DefaultIfEmpty(field.RawDictionary))
            AcroFormAuthoring.TryWriteBorderAppearance(field.Document, widget);
    }

    /// <summary>What a button shows is also in its <c>/MK</c>, and a reader can draw it again from there.</summary>
    private bool RemoveCaptionsAndIcons(PdfField field, PdfDictionary widget)
    {
        if (widget.ResolveDictionary(field.Document, "MK") is not { } looks)
            return false;
        var changed = false;
        foreach (var key in FormFieldCarrierScrubber.CaptionKeys.Concat(IconKeys))
        {
            orphans.Watch(looks.GetOptional(key));
            changed |= looks.Remove(key);
        }
        return changed;
    }
}
