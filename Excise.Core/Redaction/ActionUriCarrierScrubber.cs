using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>Term-scrubs URI actions, including /Next chains and additional-action dictionaries (#1155, #1168).</summary>
internal static class ActionUriCarrierScrubber
{
    /// <summary>
    /// #1155 — excise the term from a URI action's <c>/URI</c> string (§12.6.4.7),
    /// following the <c>/Next</c> chain (§12.6.3) so a term in a chained action is
    /// reached too. The action may be an indirect reference or an array of them.
    /// </summary>
    internal static bool ScrubUriAction(
        PdfDocument document, PdfObject? actionObj, CarrierScrub scrub)
    {
        var changed = false;
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<PdfObject?>();
        stack.Push(actionObj);

        while (stack.Count > 0)
        {
            var resolved = document.Resolve(stack.Pop() ?? PdfNull.Instance);
            if (resolved is PdfArray arr)
            {
                if (!visited.Add(arr)) continue; // #2647: an array can hold itself
                foreach (var a in arr) stack.Push(a);
                continue;
            }
            if (resolved is not PdfDictionary action || !visited.Add(action)) continue;

            // #1169: this is the carrier where Strip can REVEAL the term --
            // https://www.irs.gov/your-account minus "your" reads back as
            // https://www.irs.gov/-account to anyone who knows the site. Under
            // RemoveWhole the whole /URI goes instead, leaving no surrounding
            // structure to reconstruct from.
            var uri = CarrierStringReader.ResolveStringOrNull(document, action, "URI");
            if (scrub.TryApply(uri, out var scrubbed))
            {
                if (scrubbed.Length == 0)
                    action.Remove("URI");
                else
                    action["URI"] = new PdfString(scrubbed);
                changed = true;
            }

            stack.Push(action.GetOptional("Next"));
        }

        return changed;
    }

    /// <summary>
    /// #1168 — a URI action (§12.6.4.7) can restate a redacted term in its
    /// <c>/URI</c> far from a page annotation's <c>/A</c>, which #1155 covered.
    /// This reaches every OTHER action-dictionary location the spec allows one
    /// in: catalog <c>/OpenAction</c> and <c>/AA</c> (§12.6), each page's
    /// <c>/AA</c>, each annotation's <c>/A</c> and <c>/AA</c> (§12.6.3), each
    /// AcroForm field's <c>/A</c> and <c>/AA</c> (walking <c>/Kids</c>), and each
    /// outline item's <c>/A</c> (§12.3.3). Every hit routes through
    /// <see cref="ScrubUriAction"/>, which already follows the <c>/Next</c> chain
    /// and dedups — re-scrubbing the annotation <c>/A</c> that
    /// <see cref="ScrubAnnotationContents"/> already handled is a harmless no-op
    /// (the term is gone), so this owns the complete set without the two methods
    /// having to agree on annotation enumeration.
    /// </summary>
    internal static bool ScrubActionUris(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        var catalog = document.Catalog;

        // Catalog-level: /OpenAction (may instead be a destination array, which
        // has no /URI — ScrubUriAction ignores it) and document /AA.
        changed |= ScrubUriAction(document, catalog?.GetOptional("OpenAction"), scrub);
        changed |= ScrubAdditionalActions(document, catalog?.GetOptional("AA"), scrub);

        // Every page and its annotations.
        for (int i = 1; i <= document.PageCount; i++)
        {
            var page = document.GetPage(i);
            changed |= ScrubAdditionalActions(document, page.Dictionary.GetOptional("AA"), scrub);

            if (document.Resolve(page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance) is PdfArray annots)
                foreach (var annotObj in annots)
                    if (document.Resolve(annotObj) is PdfDictionary annot)
                    {
                        changed |= ScrubUriAction(document, annot.GetOptional("A"), scrub);
                        changed |= ScrubAdditionalActions(document, annot.GetOptional("AA"), scrub);
                    }
        }

        // AcroForm fields — a non-terminal field carries no widget on a page, so
        // the annotation walk above does not reach it. Walk /Fields and /Kids.
        if (document.Resolve(catalog?.GetOptional("AcroForm") ?? PdfNull.Instance) is PdfDictionary acro
            && document.Resolve(acro.GetOptional("Fields") ?? PdfNull.Instance) is PdfArray fields)
        {
            var fieldStack = new Stack<PdfObject>();
            foreach (var f in fields) fieldStack.Push(f);
            var visitedFields = new HashSet<PdfDictionary>();
            var guard = 0;
            while (fieldStack.Count > 0 && guard++ < 100_000)
            {
                if (document.Resolve(fieldStack.Pop()) is not PdfDictionary field || !visitedFields.Add(field)) continue;
                changed |= ScrubUriAction(document, field.GetOptional("A"), scrub);
                changed |= ScrubAdditionalActions(document, field.GetOptional("AA"), scrub);
                if (document.Resolve(field.GetOptional("Kids") ?? PdfNull.Instance) is PdfArray kids)
                    foreach (var k in kids) fieldStack.Push(k);
            }
        }

        // Outline items — /A can be a URI action; ScrubOutlines only touches /Title.
        foreach (var item in OutlineCarrierScrubber.OutlineItems(document))
            changed |= ScrubUriAction(document, item.GetOptional("A"), scrub);

        return changed;
    }

    /// <summary>
    /// #1168 — an additional-actions (<c>/AA</c>) dictionary (§12.6.3) maps
    /// trigger names (<c>/E</c>, <c>/X</c>, <c>/WC</c>, …) to action dictionaries.
    /// Scrub the URI of each entry's action (and its <c>/Next</c> chain).
    /// </summary>
    internal static bool ScrubAdditionalActions(PdfDocument document, PdfObject? aaObj, CarrierScrub scrub)
    {
        if (document.Resolve(aaObj ?? PdfNull.Instance) is not PdfDictionary aa) return false;
        var changed = false;
        foreach (var key in aa.Keys)
            changed |= ScrubUriAction(document, aa.GetOptional(key.Value), scrub);
        return changed;
    }
}
