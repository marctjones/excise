using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Counts and, under RemoveWhole, drops structure-tree /Alt and /ActualText with no content link (#1586).
/// </summary>
internal static class UnlinkedAlternateText
{
    /// <summary>
    /// How many structure elements carry <c>/Alt</c> or <c>/ActualText</c> with
    /// NO content link — no <c>/MCID</c> and no <c>/OBJR</c> anywhere under
    /// <c>/K</c> (#1586).
    /// </summary>
    /// <remarks>
    /// <para>The measured trap: a <c>/Figure</c> whose <c>/Alt</c> describes an
    /// image an AREA redaction blacked out.
    /// <c>StructureTreeRedactionScrubber</c> has two passes and both are blind
    /// to it by construction — pass 1 needs a structural link to the redaction
    /// area, pass 2 content-matches the carrier against text the glyph pass
    /// REMOVED, and an image redaction removes no text.</para>
    /// <para><b>Counted, not removed.</b> Deleting the <c>/Alt</c> of every
    /// figure near a redaction would be a guess: an image can be blacked out in
    /// one corner and correctly described everywhere else, and an <c>/Alt</c> is
    /// all a blind reader gets. So Standard SURFACES it (a carrier row that
    /// makes <c>IsCleanSuccess</c> false) and Maximum removes the whole value.
    /// Same shape as <c>HyphenatedTermCandidate</c>: report the gap, do not
    /// paper over it.</para>
    /// </remarks>
    internal static int CountUnlinkedAlternateText(PdfDocument document)
        => UnlinkedAlternateTextElements(document).Count;

    /// <summary>The elements <see cref="CountUnlinkedAlternateText"/> counts.</summary>
    internal static List<PdfDictionary> UnlinkedAlternateTextElements(PdfDocument document)
    {
        var found = new List<PdfDictionary>();
        if (RedactionObjectGraph.Resolve(document, document.Catalog.GetOptional("StructTreeRoot") ?? PdfNull.Instance)
            is not PdfDictionary root) return found;

        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<PdfObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            if (RedactionObjectGraph.Resolve(document, stack.Pop()) is not PdfDictionary node || !visited.Add(node))
                continue;

            var kids = node.GetOptional("K");
            if (node.ResolveName(document, "Type") == "StructElem"
                && (node.GetOptional("Alt") != null || node.GetOptional("ActualText") != null)
                && !HasContentLink(document, kids))
            {
                found.Add(node);
            }

            switch (RedactionObjectGraph.Resolve(document, kids ?? PdfNull.Instance))
            {
                case PdfArray array: foreach (var k in array) stack.Push(k); break;
                case PdfDictionary dict: stack.Push(dict); break;
            }
        }
        return found;
    }

    /// <summary>
    /// Deal with the unlinked alternate text <see
    /// cref="CountUnlinkedAlternateText"/> found: REMOVE it when the
    /// structure-tree carrier is in <see cref="CarrierScrubMode.RemoveWhole"/>
    /// (Maximum), otherwise leave it and let the caller REPORT it.
    /// </summary>
    /// <returns>
    /// <c>Refused</c> — elements left in place for the caller to raise as a
    /// carrier refusal; <c>Removed</c> — elements whose alternate text was
    /// dropped.
    /// </returns>
    internal static (int Refused, int Removed) ResolveUnlinkedAlternateText(
        PdfDocument document, RedactionOptions options)
    {
        if ((options.Carriers & Excise.Core.Redaction.RedactionCarriers.StructTree) == 0) return (0, 0);
        var count = CountUnlinkedAlternateText(document);
        if (count == 0) return (0, 0);
        if (options.CarrierPolicy.ModeFor(Excise.Core.Redaction.RedactionCarriers.StructTree)
            != Excise.Core.Redaction.CarrierScrubMode.RemoveWhole)
        {
            return (count, 0);
        }

        var removed = 0;
        foreach (var element in UnlinkedAlternateTextElements(document))
        {
            var had = element.Remove("Alt") | element.Remove("ActualText");
            if (had) removed++;
        }
        document.InvalidateDerivedState(PdfDocumentDerivedStateScope.StructureAndTagging);
        return (0, removed);
    }

    /// <summary>
    /// Whether <paramref name="kids"/> reaches any marked-content id or object
    /// reference — i.e. whether the element is tied to actual page content.
    /// </summary>
    internal static bool HasContentLink(PdfDocument document, PdfObject? kids)
    {
        // #2647: each node is read once, however many kids share it.
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject?>();
        pending.Push(kids);
        while (pending.Count > 0)
        {
            switch (RedactionObjectGraph.Resolve(document, pending.Pop() ?? PdfNull.Instance))
            {
                case PdfInteger: return true;                      // a bare MCID
                case PdfArray array when visited.Add(array):
                    foreach (var item in array) pending.Push(item);
                    break;
                case PdfDictionary dict when visited.Add(dict):
                    var type = dict.ResolveName(document, "Type");
                    if (type is "MCR" or "OBJR") return true;
                    if (dict.GetOptional("MCID") != null) return true;
                    // A nested StructElem is a link only if ITS kids reach content.
                    pending.Push(dict.GetOptional("K"));
                    break;
            }
        }
        return false;
    }
}
