using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Core.Graphics;

/// <summary>Draws on the pages of a document.</summary>
public static class PdfPageDrawing
{
    /// <summary>
    /// Gets a graphics context for drawing on this page. Each call returns a new one, so disposing one
    /// leaves the others usable.
    /// </summary>
    public static PdfGraphics GetGraphics(this PdfPage page) => new(page);

    /// <summary>
    /// Name of a page <c>/XObject</c> holding <paramref name="image"/>: the document's one
    /// XObject for an equal image, under the name this page already gives it, else added as
    /// <c>Im{n}</c> (the first name not already in use).
    /// </summary>
    internal static string AddImage(this PdfPage page, PdfImage image) =>
        page.AddImageResource(page.Document.GetOrAddDrawnImage(image));

    /// <summary>The document's one XObject for <paramref name="image"/>, added when it has none.</summary>
    internal static PdfReference GetOrAddDrawnImage(this PdfDocument document, PdfImage image) =>
        document.GetOrAddDrawnImage(image.Identity, () => image.AddTo(document));
}
