using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>Term-scrubs URI actions, including /Next chains and additional-action dictionaries (#1155, #1168).</summary>
internal static class ActionUriCarrierScrubber
{
    private const string Document = "the document";

    /// <summary>
    /// #1155 — excise the term from a URI action's <c>/URI</c> string (§12.6.4.7),
    /// following the <c>/Next</c> chain (§12.6.3) so a term in a chained action is
    /// reached too. The action may be an indirect reference or an array of them.
    /// </summary>
    internal static bool ScrubUriAction(
        PdfDocument document, PdfObject? actionObj, CarrierScrub scrub, string place)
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

            changed |= ScrubAddress(document, action, "URI", scrub, place);

            stack.Push(action.GetOptional("Next"));
        }

        return changed;
    }

    /// <summary>
    /// #1169: this is the carrier where Strip can REVEAL the term -- https://www.irs.gov/your-account
    /// minus "your" reads back as https://www.irs.gov/-account to anyone who knows the site. Under
    /// RemoveWhole, the default, the whole address goes instead. An address that spells the term only
    /// with percent codes goes whole in both modes, because a cut can't be placed in it.
    /// </summary>
    private static bool ScrubAddress(PdfDocument document, PdfDictionary holder, string key, CarrierScrub scrub, string place)
    {
        if (CarrierStringReader.ResolveStringOrNull(document, holder, key) is not { } address) return false;
        if (!scrub.TryApply(address, out var scrubbed))
        {
            if (!address.Contains('%') || !scrub.MustGoWhole(Uri.UnescapeDataString(address))) return false;
            scrubbed = string.Empty;
        }

        if (scrubbed.Length == 0)
        {
            holder.Remove(key);
            scrub.RecordWhole(place);
        }
        else
            holder[key] = new PdfString(scrubbed);
        return true;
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
        changed |= ScrubUriAction(document, catalog?.GetOptional("OpenAction"), scrub, Document);
        changed |= ScrubAdditionalActions(document, catalog?.GetOptional("AA"), scrub, Document);

        // Every page and its annotations.
        for (int i = 1; i <= document.PageCount; i++)
        {
            var page = document.GetPage(i);
            var place = $"page {i}";
            changed |= ScrubAdditionalActions(document, page.Dictionary.GetOptional("AA"), scrub, place);

            if (page.Dictionary.ResolveArray(document, "Annots") is { } annots)
                foreach (var annotObj in annots)
                    if (document.Resolve(annotObj) is PdfDictionary annot)
                    {
                        changed |= ScrubUriAction(document, annot.GetOptional("A"), scrub, place);
                        changed |= ScrubAdditionalActions(document, annot.GetOptional("AA"), scrub, place);
                    }
        }

        // AcroForm fields — a non-terminal field carries no widget on a page, so
        // the annotation walk above does not reach it. Walk /Fields and /Kids.
        foreach (var (field, _, _) in FieldTree.Walk(document))
        {
            changed |= ScrubUriAction(document, field.GetOptional("A"), scrub, "a form field");
            changed |= ScrubAdditionalActions(document, field.GetOptional("AA"), scrub, "a form field");
        }

        // Outline items — /A can be a URI action; ScrubOutlines only touches /Title.
        foreach (var item in OutlineCarrierScrubber.OutlineItems(document))
            changed |= ScrubUriAction(document, item.GetOptional("A"), scrub, "a bookmark");

        // What is left: the address that relative links start from, and any other action.
        if (catalog?.ResolveDictionary(document, "URI") is { } shared)
            changed |= ScrubAddress(document, shared, "Base", scrub, Document);
        foreach (var dictionary in RedactionFeatureStripper.ReachableDictionaries(document))
            changed |= ScrubAddress(document, dictionary, "URI", scrub, Document);

        return changed;
    }

    /// <summary>
    /// #1168 — an additional-actions (<c>/AA</c>) dictionary (§12.6.3) maps
    /// trigger names (<c>/E</c>, <c>/X</c>, <c>/WC</c>, …) to action dictionaries.
    /// Scrub the URI of each entry's action (and its <c>/Next</c> chain).
    /// </summary>
    internal static bool ScrubAdditionalActions(PdfDocument document, PdfObject? aaObj, CarrierScrub scrub, string place)
    {
        if (document.Resolve(aaObj ?? PdfNull.Instance) is not PdfDictionary aa) return false;
        var changed = false;
        foreach (var key in aa.Keys)
            changed |= ScrubUriAction(document, aa.GetOptional(key.Value), scrub, place);
        return changed;
    }
}
