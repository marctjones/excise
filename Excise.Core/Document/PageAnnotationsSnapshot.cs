using Excise.Core.Primitives;

namespace Excise.Core.Document;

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
    private readonly int _pageNumber;
    private readonly IReadOnlyList<PdfObject> _entries;
    private readonly FieldTreeLinkSnapshot _fieldTree;

    private PageAnnotationsSnapshot(
        int pageNumber, IReadOnlyList<PdfObject> entries, FieldTreeLinkSnapshot fieldTree)
    {
        _pageNumber = pageNumber;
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

        if (document.Resolve(document.GetPage(pageNumber).Dictionary.GetOptional("Annots") ?? PdfNull.Instance)
            is not PdfArray annots)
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
            current.Resolve(current.GetPage(_pageNumber).Dictionary.GetOptional("Annots") ?? PdfNull.Instance)
            is PdfArray annots)
        {
            while (annots.Count > 0) annots.RemoveAt(annots.Count - 1);
            foreach (var entry in _entries) annots.Add(entry);
        }

        _fieldTree.Restore();
    }
}
