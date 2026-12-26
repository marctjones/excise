using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>Walks outline items, including damaged /Prev-only items, and term-scrubs titles.</summary>
internal static class OutlineCarrierScrubber
{
    /// <summary>
    /// Every bookmark in the file: the /First and /Next tree a reader shows, plus any other
    /// dictionary shaped like an outline item. In a damaged list an item can be reachable only
    /// through its neighbour's /Prev, and it is saved all the same.
    /// </summary>
    internal static List<PdfDictionary> OutlineItems(PdfDocument document)
    {
        var items = new List<PdfDictionary>();
        var visited = new HashSet<PdfDictionary>();
        var stack = new Stack<PdfObject>(
            Excise.Core.Redaction.RedactionFeatureStripper.ReachableDictionaries(document)
                .Where(d => d.ContainsKey("Title") && (d.ContainsKey("Parent") || d.ContainsKey("Prev") || d.ContainsKey("Next"))));
        if (document.Resolve(document.Catalog?.GetOptional("Outlines") ?? PdfNull.Instance) is PdfDictionary outlines
            && outlines.GetOptional("First") is { } first)
            stack.Push(first);
        while (stack.Count > 0)
        {
            if (document.Resolve(stack.Pop()) is not PdfDictionary item || !visited.Add(item)) continue;
            items.Add(item);
            if (item.GetOptional("Next") is { } next) stack.Push(next);
            if (item.GetOptional("First") is { } child) stack.Push(child);
        }
        return items;
    }

    internal static bool ScrubOutlines(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        foreach (var item in OutlineCarrierScrubber.OutlineItems(document))
        {
            if (!scrub.TryApply(CarrierStringReader.ResolveStringOrNull(document, item, "Title"), out var scrubbed)) continue;
            // An emptied bookmark keeps its destination but loses its label; removing the node
            // entirely would renumber the outline tree and orphan its children. RemoveWhole
            // arrives here with an empty replacement, so it lands on the same "[redacted]"
            // placeholder — the whole label is gone and no residue is left to infer the term from.
            item["Title"] = new PdfString(scrubbed.Length == 0 ? "[redacted]" : scrubbed);
            changed = true;
        }
        return changed;
    }
}
