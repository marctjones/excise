using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>Document-level term scrub of structure-tree text carriers (#1151, #1583).</summary>
internal static class StructTreeCarrierScrubber
{
    /// <summary>
    /// #1151 — the structure tree restates text OUTSIDE the content stream in
    /// <c>/ActualText</c>, <c>/Alt</c> and <c>/E</c> (§14.9.4), and it survives
    /// glyph removal untouched (#636). #636's scrubber is AREA-based; this is the
    /// document-level, term-based one RedactText was missing — walk /StructTreeRoot
    /// through /K and cut the term from those three keys.
    /// </summary>
    internal static bool ScrubStructTree(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        var visited = new HashSet<PdfDictionary>();
        // An element can outlive its tree: with a missing or damaged root it is still
        // reached from its parent, its kids or an outline item's /SE, and is saved.
        var stack = new Stack<PdfObject>(
            Excise.Core.Redaction.RedactionFeatureStripper.ReachableDictionaries(document)
                .Where(d => d.ResolveName(document, "Type") == "StructElem"));
        if (document.Catalog?.GetOptional("StructTreeRoot") is { } root) stack.Push(root);
        while (stack.Count > 0)
        {
            if (document.Resolve(stack.Pop()) is not PdfDictionary node || !visited.Add(node))
                continue;
            // #1583: /T, the element title, is in this list too — see
            // StructureTreeRedactionScrubber.StructureElementTextCarriers.
            foreach (var key in Excise.Core.Redaction.StructureTreeRedactionScrubber.StructureElementTextCarriers)
            {
                if (document.Resolve(node.GetOptional(key) ?? PdfNull.Instance) is not PdfString str)
                    continue;
                if (!scrub.TryApply(str.Value, out var scrubbed)) continue;
                node.SetString(key, scrubbed);
                changed = true;
            }
            var kids = document.Resolve(node.GetOptional("K") ?? PdfNull.Instance);
            if (kids is PdfArray arr) foreach (var k in arr) stack.Push(k);
            else if (kids is PdfDictionary d) stack.Push(d);
        }
        return StructureNameScrubber.Scrub(document, visited, scrub) | changed;
    }
}
