using Excise.Core.Document;

namespace Excise.Annotations;

/// <summary>
/// Where an annotation sits in a document: its page, its place in the page's annotation list and
/// its <c>/NM</c> when it has one. Unlike a <see cref="PdfAnnotation"/> it keeps no document alive,
/// and it still finds the annotation after a save reopened the document (#2372, #2508).
/// </summary>
/// <param name="PageNumber">1-based page.</param>
/// <param name="Index">Position in <see cref="PdfPage.GetAnnotations()"/>; -1 when unknown.</param>
/// <param name="Name">The annotation's <c>/NM</c>, or null.</param>
public sealed record PdfAnnotationLocator(int PageNumber, int Index, string? Name)
{
    /// <summary>The locator of <paramref name="annotation"/>, which is on page <paramref name="pageNumber"/>.</summary>
    public static PdfAnnotationLocator For(PdfDocument document, int pageNumber, PdfAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(annotation);

        var annotations = document.GetPage(pageNumber).GetAnnotations();
        var index = -1;
        for (var i = 0; i < annotations.Count && index < 0; i++)
            if (ReferenceEquals(annotations[i].RawDictionary, annotation.RawDictionary)) index = i;
        return new PdfAnnotationLocator(pageNumber, index, annotation.Name);
    }

    /// <summary>
    /// The annotation in <paramref name="document"/>, or null when it is gone. The position wins
    /// when the name there agrees, because a file may repeat an <c>/NM</c>; then the name; then,
    /// for an annotation re-created under a new name by redo, the position alone.
    /// </summary>
    public PdfAnnotation? Find(PdfDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (PageNumber < 1 || PageNumber > document.PageCount)
            return null;

        var annotations = document.GetPage(PageNumber).GetAnnotations();
        var atIndex = Index >= 0 && Index < annotations.Count ? annotations[Index] : null;
        if (atIndex != null && (Name == null || atIndex.Name == Name))
            return atIndex;
        return (Name == null ? null : annotations.FirstOrDefault(a => a.Name == Name)) ?? atIndex;
    }
}
