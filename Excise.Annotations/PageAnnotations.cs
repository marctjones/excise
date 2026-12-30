using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Annotations;

/// <summary>Takes comments, links and form fields off a page. The one place that does so for whole pages (#2909).</summary>
internal static class PageAnnotations
{
    /// <summary>
    /// Take every annotation that <paramref name="goes"/> off <paramref name="page"/>. What else still
    /// names one, such as the structure tree, is the caller's to cut.
    /// </summary>
    /// <returns>Those taken off, in page order.</returns>
    /// <remarks>
    /// The page's saved text is dropped with them: what a form field or a text box shows is read as
    /// text of the page (#669), so a page read before would still give the text that was removed.
    /// </remarks>
    internal static List<PdfDictionary> Remove(PdfDocument document, PdfPage page, Func<PdfDictionary, bool> goes)
    {
        var removed = new List<PdfDictionary>();
        if (RedactionObjectGraph.Resolve(document, page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance)
            is not PdfArray annotations) return removed;

        var kept = new List<PdfObject>();
        foreach (var item in annotations)
        {
            if (RedactionObjectGraph.Resolve(document, item) is PdfDictionary annotation && goes(annotation))
                removed.Add(annotation);
            else
                kept.Add(item);
        }
        if (removed.Count == 0) return removed;

        page.Dictionary["Annots"] = new PdfArray(kept);
        page.InvalidateTextExtractionCache();
        return removed;
    }
}
