using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.HiddenContent;

/// <summary>
/// Appearances drawn over the page. A black box a commenting tool drew covers
/// text as a filled rectangle does. Form fields are left out: their boxes are
/// meant to lie on the form's own dotted lines. The page walk stays on
/// <see cref="PageContentWalk"/>; this owner walks those appearances into the
/// same drawing-order lists.
/// </summary>
internal static class HiddenAnnotationWalk
{
    internal static void Walk(PageContentWalk walk, IReadOnlyList<PdfAnnotation> annotations)
    {
        if (walk.Glyphs.Count == 0)
            return;
        walk.TrimMarked(0);
        // A fresh one: what the page's last operators set does not carry over to an annotation (§12.5.5).
        walk.Walker = new ContentStreamWalker([], walk.Page, walk.Fonts);
        if (walk.Page.Resources is { } resources)
            walk.Walker.PushResources(resources);

        foreach (var annotation in annotations)
        {
            walk.CancellationToken.ThrowIfCancellationRequested();
            if (annotation.Subtype is PdfAnnotationSubtype.Widget or PdfAnnotationSubtype.Link or PdfAnnotationSubtype.Popup
                || (annotation.Flags & (PdfAnnotationFlags.Hidden | PdfAnnotationFlags.NoView)) != 0
                || annotation.IsThreadedReply
                || walk.Layers.Find(annotation.RawDictionary.GetOptional("OC")) != null
                || NormalAppearance(walk, annotation.RawDictionary) is not { } appearance
                || !AppearanceMapping.TryFormToPage(walk.Document, appearance, annotation.Rect, out var toPage))
                continue;

            walk.Annotation = AnnotationNames.WithArticle(annotation.Subtype);
            try
            {
                walk.RunForm(appearance, toPage, fromIdentity: true);
            }
            finally
            {
                walk.Annotation = null;
            }
        }
    }

    private static PdfStream? NormalAppearance(PageContentWalk walk, PdfDictionary annotation)
    {
        if (walk.Document.Resolve(annotation.GetOptional("AP") ?? PdfNull.Instance) is not PdfDictionary appearances)
            return null;
        var normal = walk.Document.Resolve(appearances.GetOptional("N") ?? PdfNull.Instance);
        if (normal is PdfDictionary states and not PdfStream)
            normal = annotation.GetNameOrNull("AS") is { } state && states.GetOptional(state) is { } chosen
                ? walk.Document.Resolve(chosen) : null;
        return normal as PdfStream;
    }
}
