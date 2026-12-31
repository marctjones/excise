using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction.Fields;

namespace Excise.Redaction.Carriers;

/// <summary>
/// Cuts structure-tree content items that would keep a removed annotation, widget or XObject reachable (#1881, #2045).
/// </summary>
internal static class StructureTreeObjectCut
{
    internal const string CutItemsRow = "structure-tree reference(s) to a removed object";


    /// <summary>
    /// #1881: the flatten takes every widget off its page and <c>/AcroForm</c>
    /// away, but a tagged document's structure tree still names a widget
    /// (§14.7.5.3 <c>/OBJR</c>), and the writer ships what is reachable: its
    /// <c>/V /DV /TU</c> with it. Every content item that names a widget or a
    /// field is cut; a form object the graph still reaches after is refused.
    /// </summary>
    internal static int CutFormObjects(
        PdfDocument document, List<PdfDictionary> reachable, ICollection<CarrierResult> refusals)
    {
        if (!reachable.Any(d => RedactionObjectGraph.IsFormObject(document, d))) return 0;
        var cut = CutContentItems(document, reachable, r => RedactionObjectGraph.Resolve(document, r) is PdfDictionary d && RedactionObjectGraph.IsFormObject(document, d));
        foreach (var field in RedactionObjectGraph.ReachableDictionaries(document).Where(d => RedactionObjectGraph.IsFormObject(document, d)))
            refusals.Add(new CarrierResult($"form field {field.ObjectNumber ?? 0} {field.GenerationNumber ?? 0} R", false,
                "the flatten took it off its page and out of /AcroForm, but the object graph still reaches it, "
                + "so its /V, /DV and /TU are still in the file"));
        return cut;
    }

    /// <summary>
    /// #2045: the Maximum annotation removal and the #1799 hidden-annotation drop
    /// take annotations out of <c>/Annots</c>, but a tagged document's structure
    /// tree still names each one (§14.7.5.3 <c>/OBJR</c>), and the writer ships
    /// what is reachable: a link's <c>/URI</c>, a note's <c>/Contents</c>. Every
    /// content item that names a <paramref name="removed"/> annotation is cut;
    /// one the graph still reaches after is refused. The redaction's own
    /// annotation removal (<see cref="InteractiveRedactionScrubber"/>: an
    /// annotation over a redacted area, or sized to a redacted word, #1753)
    /// calls this overload.
    /// </summary>
    internal static int CutRemovedAnnotations(
        PdfDocument document, HashSet<PdfDictionary> removed, ICollection<CarrierResult> refusals)
        => CutRemovedAnnotations(document, RedactionObjectGraph.ReachableDictionaries(document), removed, refusals);

    internal static int CutRemovedAnnotations(
        PdfDocument document, List<PdfDictionary> reachable, HashSet<PdfDictionary> removed,
        ICollection<CarrierResult> refusals)
    {
        var cut = CutContentItems(document, reachable,
            r => RedactionObjectGraph.Resolve(document, r) is PdfDictionary d && removed.Contains(d));
        foreach (var annot in RedactionObjectGraph.ReachableDictionaries(document).Where(removed.Contains))
            refusals.Add(new CarrierResult($"annotation {annot.ObjectNumber ?? 0} {annot.GenerationNumber ?? 0} R", false,
                $"the /{annot.ResolveName(document, "Subtype")} annotation was taken off its page, but the object graph still "
                + "reaches it, so its /Contents and action (a link's /URI) are still in the file"));
        return cut;
    }

    /// <summary>
    /// Remove every structure-tree content item (§14.7.5.2 <c>/MCR</c>,
    /// §14.7.5.3 <c>/OBJR</c>) that names an object <paramref name="gone"/>
    /// selects from the entry or array of <paramref name="reachable"/> that
    /// holds it. Returns how many.
    /// </summary>
    internal static int CutContentItems(PdfDocument document, List<PdfDictionary> reachable, Func<PdfReference, bool> gone)
    {
        bool Names(PdfObject value) =>
            RedactionObjectGraph.Resolve(document, value) is PdfDictionary item && RedactionObjectGraph.IsContentItem(document, item) && item.Values.OfType<PdfReference>().Any(gone);
        var cut = 0;
        foreach (var dict in reachable)
            foreach (var key in dict.Keys.Select(k => k.Value).ToList())
                if (Names(dict.GetOptional(key)!)) { dict.Remove(key); cut++; }
                else if (RedactionObjectGraph.Resolve(document, dict.GetOptional(key)!) is PdfArray items)
                    for (var i = items.Count - 1; i >= 0; i--)
                        if (Names(items[i])) { items.RemoveAt(i); cut++; }
        return cut;
    }
}
