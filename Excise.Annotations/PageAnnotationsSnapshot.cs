using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Annotations;

/// <summary>
/// A page's <c>/Annots</c> array, and a form widget's place in the field tree, as they were before an
/// annotation was deleted, so the delete can be undone exactly. Take it with <see cref="Capture"/>
/// before <see cref="PdfAnnotationAuthoring.RemoveAnnotation"/>; <see cref="Restore"/> is its inverse.
/// </summary>
/// <remarks>
/// Restoring puts the array's entries back in their original order and re-links the widget into the
/// field tree (#2015), whether or not a save happened in between. The array is re-read from the page of
/// the document passed to <see cref="Restore"/>, which a caller takes at undo time: a save can reopen
/// the document (#1876), and the page on screen is then the reopened one.
/// </remarks>
public sealed class PageAnnotationsSnapshot
{
    private readonly IReadOnlyList<PdfObject> _entries;
    private readonly FieldTreeLinkSnapshot _fieldTree;

    /// <summary>The page's number, from 1.</summary>
    internal int PageNumber { get; }

    private PageAnnotationsSnapshot(
        int pageNumber, IReadOnlyList<PdfObject> entries, FieldTreeLinkSnapshot fieldTree)
    {
        PageNumber = pageNumber;
        _entries = entries;
        _fieldTree = fieldTree;
    }

    /// <summary>
    /// Capture the state that deleting <paramref name="annotation"/> from page <paramref name="pageNumber"/>
    /// would change. Returns null when the page has no <c>/Annots</c> array (there is nothing to delete).
    /// </summary>
    public static PageAnnotationsSnapshot? Capture(PdfDocument document, int pageNumber, PdfAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(annotation);

        if (document.GetPage(pageNumber).Dictionary.ResolveArray(document, "Annots") is not { } annots)
        {
            return null;
        }

        return new PageAnnotationsSnapshot(
            pageNumber,
            annots.ToList(),
            FieldTreeLinkSnapshot.Capture(document, annotation.RawDictionary));
    }

    /// <summary>
    /// Put the page's <c>/Annots</c> entries back as captured, in <paramref name="current"/> (the document
    /// open now; null skips the page), and the widget's field-tree links back where they were.
    /// </summary>
    public void Restore(PdfDocument? current)
    {
        if (current != null &&
            current.GetPage(PageNumber).Dictionary.ResolveArray(current, "Annots") is { } annots)
        {
            while (annots.Count > 0) annots.RemoveAt(annots.Count - 1);
            foreach (var entry in _entries) annots.Add(entry);
            current.GetPage(PageNumber).InvalidateTextExtractionCache();
        }

        _fieldTree.Restore();
    }
}
