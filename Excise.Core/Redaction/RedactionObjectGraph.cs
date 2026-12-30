using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// The object-graph walks the output-profile removals and carrier scrubs share.
/// </summary>
internal static class RedactionObjectGraph
{
    /// <summary>A widget annotation or a form field, whether or not /AcroForm lists it.</summary>
    internal static bool IsFormObject(PdfDocument document, PdfDictionary d) =>
        d.ResolveName(document, "Subtype") == "Widget" || d.GetOptional("FT") != null;

    /// <summary>A structure-tree content item: it names an object or a stream, and draws nothing.</summary>
    internal static bool IsContentItem(PdfDocument document, PdfDictionary dict) =>
        dict.ResolveName(document, "Type") is "OBJR" or "MCR";

    /// <summary>
    /// The object, or null when it can't be read. Harmless: the save reads through the same store, so an object that
    /// can't be read here isn't written either.
    /// </summary>
    internal static PdfObject Resolve(PdfDocument document, PdfObject obj)
    {
        try { return document.Resolve(obj); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return PdfNull.Instance; }
    }

    /// <summary>The pages the page tree gives; <see cref="Apply"/> refuses each one skipped.</summary>
    internal static IEnumerable<PdfPage> SafePages(PdfDocument document)
    {
        for (var i = 1; i <= document.PageCount; i++)
        {
            PdfPage page;
            try { page = document.GetPage(i); }
            // Reported once per page as a refusal at the end of Apply.
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { continue; }
            yield return page;
        }
    }

    internal static IEnumerable<PdfDictionary> Annotations(PdfDocument document)
    {
        foreach (var page in SafePages(document))
        {
            if (Resolve(document, page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance)
                is not PdfArray annots) continue;
            foreach (var item in annots)
                if (Resolve(document, item) is PdfDictionary annot)
                    yield return annot;
        }
    }

    /// <summary>
    /// Every dictionary reachable from the trailer, once each — including
    /// stream dictionaries and dictionaries nested directly inside another
    /// object. Same walk <c>PdfAttachmentGraph.ReachableFileSpecs</c> uses
    /// (#1582): enumerate the reachable OBJECT NUMBERS, then descend through
    /// the direct objects inside each.
    /// </summary>
    /// <remarks>
    /// <para>The direct objects inside each indirect one are walked with a
    /// worklist and a visited set, in the same pre-order the recursion had,
    /// with no depth cap: the cap (64) left an action nested deeper than that
    /// in direct dictionaries out of the list, so no pass ever saw it and a
    /// <c>/Launch</c> filename survived a clean report.</para>
    /// <para>No catch around <c>ComputeReachableObjects</c>: it catches what one
    /// object throws itself, and an empty list here would make every pass that
    /// reads it remove and refuse nothing in silence. An object
    /// <c>GetObject</c> throws on is skipped; the save reads objects through the
    /// same store and does not write one it cannot read either.</para>
    /// </remarks>
    internal static List<PdfDictionary> ReachableDictionaries(PdfDocument document)
    {
        var result = new List<PdfDictionary>();
        var reachable = document.ComputeReachableObjects();

        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>();
        // Only a dictionary or an array holds more. A reference is a separate object,
        // enumerated by number below.
        void Push(PdfObject value)
        {
            if (value is PdfDictionary or PdfArray) pending.Push(value);
        }
        void Walk(PdfObject root)
        {
            Push(root);
            while (pending.TryPop(out var obj))
            {
                if (!visited.Add(obj)) continue;
                switch (obj)
                {
                    // PdfStream derives from PdfDictionary, so the dictionary case
                    // covers a stream's own dictionary entries too.
                    case PdfDictionary dict:
                        result.Add(dict);
                        foreach (var value in dict.Values.Reverse()) Push(value);
                        break;
                    case PdfArray array:
                        for (var i = array.Count - 1; i >= 0; i--) Push(array[i]);
                        break;
                }
            }
        }

        // The catalog is reachable by definition; include the trailer's own
        // dictionary chain so /Info and /Encrypt are not missed.
        Walk(document.Catalog);
        foreach (var objectNumber in reachable.OrderBy(n => n))
        {
            PdfObject obj;
            try { obj = document.GetObject(objectNumber); }
            // See the remarks: the writer cannot write an object the store cannot read either.
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { continue; }
            Walk(obj);
        }
        return result;
    }
}
