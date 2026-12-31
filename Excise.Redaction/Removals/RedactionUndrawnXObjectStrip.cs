using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction.Drawings;

namespace Excise.Redaction.Removals;

/// <summary>
/// XObjects no remaining content stream draws, and the unreadable forms that
/// prune could not prove unused. Last among the profile removals, because the
/// passes above remove drawers too.
/// </summary>
internal static class RedactionUndrawnXObjectStrip
{
    internal static int Apply(
        PdfDocument document,
        IReadOnlyList<RedactedFeatureRemoval> rows,
        int cutItems,
        List<PdfDictionary>? reachableCache,
        HashSet<int> dropped,
        Dictionary<int, CarrierResult> unreadableForms,
        ICollection<CarrierResult> refusals,
        Action<string, int, string?> row)
    {
        // With no row they removed nothing, so the walk they shared still holds.
        var (freed, cutXObjects) = UndrawnXObjectPruner.PruneUndrawnXObjects(document,
            rows.Count == 0 && cutItems == 0 && reachableCache != null ? reachableCache : RedactionObjectGraph.ReachableDictionaries(document), dropped, refusals);
        row("XObject(s) drawn only in hidden optional content", freed.Count(dropped.Contains), null);
        row("XObject(s) no content stream draws", freed.Count(n => !dropped.Contains(n)),
            "filed in a /Resources /XObject that no content stream left in the file invokes, or invoked with no "
            + "/Subtype a reader draws (neither /Form nor /Image), so no reader shows it");
        foreach (var (form, leftover) in unreadableForms)
            if (!freed.Contains(form)) refusals.Add(leftover);
        return cutXObjects;
    }
}
