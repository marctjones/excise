using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction.Fields;

namespace Excise.Redaction.Carriers;

/// <summary>Term-scrubs form field names, tooltips, values, rich text, captions and options.</summary>
internal static class FormFieldCarrierScrubber
{
    /// <summary>
    /// #2658: cut the term from a field's <c>/V</c> or <c>/DV</c>: a string, a text stream (§7.9.3), or
    /// the array a list with several choices has (§12.7.5.4).
    /// </summary>
    internal static bool ScrubFieldValue(PdfDocument document, PdfDictionary field, string key, CarrierScrub scrub)
    {
        if (field.ResolveArray(document, key) is { } values)
        {
            var kept = new PdfArray();
            var changed = false;
            foreach (var item in values)
            {
                var text = MarkupText.StringOrStream(document, item, out var unreadable);
                if (unreadable) scrub.Unexamined = FormFieldCarrierScrubber.UnreadableFieldValue;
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
        if (undecoded) scrub.Unexamined = FormFieldCarrierScrubber.UnreadableFieldValue;
        if (!scrub.TryApply(value, out var scrubbed, trim: false)) return false;
        field.SetString(key, scrubbed);
        return true;
    }

    internal const string UnreadableFieldValue = "a form field's value could not be decoded, so it was not examined and may still hold the term";

    /// <summary>
    /// #1130 — AcroForm field NAMES (<c>/T</c>) and tooltips (<c>/TU</c>) carry
    /// human-readable text. A passport form named a field "Your name as printed
    /// on your most recent U..." and leaked the redacted term there, in a
    /// carrier no per-area scrub reaches (the field's widget need not overlap a
    /// redaction).
    ///
    /// <para>Cut the term out of the tooltip, keeping the rest, like #1038 does for
    /// <c>/V</c>. The name goes whole (<see cref="FormNameScrubber"/>), because
    /// <c>applicant_na_</c> still says what was cut. A script's
    /// <c>getField()</c> no longer finds a renamed field — but a surviving
    /// secret is the failure that matters (the carrier policy: under-redaction
    /// over form fidelity). This is document-level and runs once, so it covers
    /// every field, not only those over a redaction box.</para>
    /// </summary>
    internal static bool ScrubFormFieldNames(PdfDocument document, CarrierScrub scrub)
    {
        // Walk the raw /AcroForm/Fields tree, recursing through /Kids. The
        // leaking /T is often on a NON-TERMINAL parent field (< /Kids [...]
        // /T (Your name ...) >), which GetAcroForm().Fields does not enumerate.
        // Fields outside that tree are walked too: extracting or merging pages leaves
        // widgets on a page with no /AcroForm, and viewers still show their tooltips.
        var changed = false;
        var starts = RedactionObjectGraph.ReachableDictionaries(document)
            .Where(d => RedactionObjectGraph.IsFormObject(document, d)).ToList<PdfObject>();
        if (FieldTree.FormEntry(document, "Fields") is { } fields)
            starts.Add(fields);

        var nodes = FieldTree.Connected(document.Resolve, starts).ToList();
        changed |= FormNameScrubber.Scrub(document, nodes, scrub);
        foreach (var node in nodes)
        {
            // A label: trailing residue after a cut is noise, so trim.
            if (document.Resolve(node.GetOptional("TU") ?? PdfNull.Instance) is PdfString tooltip
                && scrub.TryApply(tooltip.Value, out var scrubbed))
            {
                node.SetString("TU", scrubbed);
                changed = true;
            }

            // #2567: a field the reviewer kept keeps its value; its name and tooltip were scrubbed above.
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
                var valueCut = FormFieldCarrierScrubber.ScrubFieldValue(document, node, "V", scrub);
                changed |= valueCut | FormFieldCarrierScrubber.ScrubFieldValue(document, node, "DV", scrub);
                changed |= CarrierStringReader.DropRichText(document, node, "RV", scrub, valueCut);
            }

            // Again for the fields no page lists; the annotation scrub sees only those on a page.
            if (!keptField) changed |= FormFieldCarrierScrubber.ScrubCaptionsAndOptions(document, node, scrub);
        }
        return changed;
    }

    /// <summary>The captions in a widget's <c>/MK</c>: shown, under the pointer, and pressed.</summary>
    internal static readonly string[] CaptionKeys = ["CA", "RC", "AC"];

    /// <summary>A widget's button captions and a choice field's options (#1194).</summary>
    internal static bool ScrubCaptionsAndOptions(PdfDocument document, PdfDictionary annot, CarrierScrub scrub)
    {
        var changed = false;
        // #1194: the widget's appearance-characteristics captions (/MK /CA
        // normal, /AC down, /RC rollover — §12.5.6.19 / §12.7.4.3) are the
        // button's visible LABEL, a separate string carrier. issue15053 kept
        // "This Button can be toggled" in /MK /CA after /V was scrubbed.
        if (annot.ResolveDictionary(document, "MK") is { } mk)
        {
            foreach (var capKey in CaptionKeys)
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
            : annot.ResolveDictionary(document, "Parent");
        if (optHolder != null &&
            optHolder.ResolveArray(document, "Opt") is { } opt)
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
                    var export = pair.Count >= 2 ? document.Resolve(pair[0]) as PdfString : null;
                    var wordsCut = false;
                    for (var pi = 0; pi < pair.Count; pi++)
                        if (document.Resolve(pair[pi]) is PdfString ps
                            && scrub.TryApply(ps.Value, out var sp))
                        {
                            pair[pi] = new PdfString(sp);
                            changed = true;
                            wordsCut |= pi == 1;
                        }
                    if (wordsCut && export is { Bytes.Length: > 0 })
                    {
                        pair[0] = new PdfString(string.Empty);
                        ForgetChoice(document, optHolder, export.Value);
                    }
                }
            }
        }
        return changed;
    }

    /// <summary>
    /// #2966: an answer names its option by the export value, as plainly as by the words that were cut
    /// (see <see cref="TermFieldCut"/>, which does this where the page shows them). So the answer goes too.
    /// </summary>
    private static void ForgetChoice(PdfDocument document, PdfDictionary field, string export)
    {
        bool Names(PdfObject value) => document.Resolve(value) is PdfString text && text.Value == export;

        foreach (var holder in FieldTree.SelfAndAbove(document.Resolve, field))
        {
            foreach (var key in new[] { "V", "DV" })
            {
                if (holder.GetOptional(key) is not { } raw) continue;
                if (document.Resolve(raw) is PdfArray several && several.Any(Names))
                    holder[key] = new PdfArray(several.Where(v => !Names(v)).ToArray());
                else if (Names(raw))
                    holder.Remove(key);
                else
                    continue;
                holder.Remove("I");
            }
        }
    }
}
