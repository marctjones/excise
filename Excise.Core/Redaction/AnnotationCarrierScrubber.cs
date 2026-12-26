using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>Term-scrubs annotation contents, subjects, overlay text, rich text and Preview copies.</summary>
internal static class AnnotationCarrierScrubber
{
    internal static bool ScrubAnnotationContents(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;

        for (int i = 1; i <= document.PageCount; i++)
        {
            var page = document.GetPage(i);
            if (document.Resolve(page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance) is not PdfArray annots)
                continue;

            foreach (var annotObj in annots)
            {
                if (document.Resolve(annotObj) is not PdfDictionary annot) continue;
                if (document.RedactionLedger.Kept?.Holds(annot) == true) continue;   // #2567

                // /Contents is the comment text; /T is the author-supplied title;
                // /RC is the RICH-TEXT variant of the comment (§12.7.3.4 / §12.5.6.2)
                // — an XHTML string that RESTATES /Contents and is a separate carrier.
                // #1185: a /Text sticky note kept "sticky note test1" in /RC after
                // /Contents was scrubbed, an intra-annotation asymmetry exactly like
                // the /A /URI one below. Excising the term from the raw string works
                // whether the value is plain or XHTML markup.
                // /Subj is the "subject" text string on markup annotations (Table 170,
                // §12.5.6.2) — a separate free-text carrier from /Contents, not scrubbed
                // by anything before this. /OverlayText is Redact-specific (Table 192,
                // §12.5.6.23): the text a viewer draws over the redacted region when no
                // /RO overlay form is present — the annotation's OWN stated replacement
                // text, and until this fix nothing in the codebase read it at all.
                var contentsCut = false;
                foreach (var key in new[] { "Contents", "T", "Subj", "OverlayText" })
                {
                    var value = CarrierStringReader.ResolveStringOrNull(document, annot, key);
                    if (!scrub.TryApply(value, out var scrubbed)) continue;

                    if (scrubbed.Length == 0)
                        annot.Remove(key);
                    else
                        annot[key] = new PdfString(scrubbed);

                    contentsCut |= key == "Contents";
                    changed = true;
                }
                changed |= CarrierStringReader.DropRichText(document, annot, "RC", scrub, contentsCut);

                changed |= RemoveMatchingPreviewCopy(document, annot, scrub);

                changed |= FormFieldCarrierScrubber.ScrubCaptionsAndOptions(document, annot, scrub);

                // #1155 scrubbed the link annotation's /A /URI from HERE, because
                // a link restates its /Contents in its URI and the two must not
                // diverge. #1168 then gave URI actions their own complete walk
                // (ScrubActionUris), which reaches every annotation's /A as well
                // — so this call had become a duplicate.
                //
                // #1188/#1169 makes the duplicate actively WRONG rather than
                // merely redundant: scrubbing the URI under the ANNOTATIONS
                // carrier's scrub context applied the Annotations carrier's mode
                // and scope to a URI. Setting ActionUris to RemoveWhole or
                // ReportOnly (the whole point of #1169 — a known URL's residue
                // reveals the term) was silently overridden by Annotations=Strip,
                // and turning ActionUris OFF still stripped the URI while the
                // report said the carrier was disabled. The ActionUris stage now
                // owns every /URI, so its flag and its mode both mean what they
                // say.
            }
        }

        return changed;
    }

    /// <summary>
    /// macOS Preview keeps a private second copy of an annotation it edited under
    /// <c>/AAPL:AKExtras</c>: a plain annotation dictionary and a base64 keyed archive,
    /// each able to restate <c>/Contents</c>. The copy goes whole when it holds the term;
    /// the annotation itself, which every reader uses, stays.
    /// </summary>
    internal static bool RemoveMatchingPreviewCopy(PdfDocument document, PdfDictionary annot, CarrierScrub scrub)
    {
        const string key = "AAPL:AKExtras";
        if (document.Resolve(annot.GetOptional(key) ?? PdfNull.Instance) is not PdfDictionary extras) return false;

        var copy = document.Resolve(extras.GetOptional("AAPL:AKPDFAnnotationDictionary") ?? PdfNull.Instance) as PdfDictionary;
        var hit = false;
        foreach (var entry in extras.Concat(copy ?? new PdfDictionary()))
        {
            if (document.Resolve(entry.Value) is not PdfString text) continue;
            hit |= scrub.TryApply(text.Value, out _);

            // Archive strings are ASCII or big-endian UTF-16 at any byte offset.
            var archive = new byte[text.Value.Length];
            if (!Convert.TryFromBase64String(text.Value, archive, out var length)) continue;
            hit |= scrub.TryApply(System.Text.Encoding.Latin1.GetString(archive, 0, length), out _);
            hit |= scrub.TryApply(System.Text.Encoding.BigEndianUnicode.GetString(archive, 0, length), out _);
            hit |= length > 1 && scrub.TryApply(System.Text.Encoding.BigEndianUnicode.GetString(archive, 1, length - 1), out _);
        }
        return hit && annot.Remove(key);
    }
}
