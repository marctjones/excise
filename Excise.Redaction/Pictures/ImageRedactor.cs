using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Content;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Filters;
using Excise.Objects.Primitives;
using Excise.Redaction.Glyphs;

namespace Excise.Redaction.Pictures;

/// <summary>
/// What goes from the pictures of a page: one rectangle, or several that lie along turned text or a word's ink. It
/// counts as one region.
/// </summary>
/// <param name="Parts">The rectangles, in page space.</param>
/// <param name="IsWord">The area was made from a word, not drawn by a person around what they want gone.</param>
internal sealed record PictureArea(IReadOnlyList<PdfRectangle> Parts, bool IsWord);

/// <summary>
/// Removes image invocations whose page-space bounding box overlaps a
/// redaction rectangle — both named image XObjects (<c>Do</c>) and
/// inline images (<c>BI…ID…EI</c>). Complements <see cref="GlyphRemover"/>,
/// which handles text. Together they cover the commonly-leakable content
/// types on a PDF page.
/// </summary>
/// <remarks>
/// <para>
/// Algorithm: for a <c>Do</c> naming an <c>/Image</c> XObject, map the unit
/// square through the CTM the parser stamped on the operator
/// (<see cref="ContentOperator.GraphicsTransform"/>) and test the chosen
/// overlap strategy against the redaction area. If it hits, drop the
/// <c>Do</c> op. A <c>BI</c> op is treated the same way, and dropping it removes the
/// embedded pixel bytes the parser captured on
/// <see cref="ContentOperator.InlineImageData"/> (#354). An image with no
/// stamp cannot be placed, so it is dropped and counted (#1830).
/// </para>
/// <para>
/// Form XObjects (non-image Do targets) pass through unchanged; redacting
/// the contents of a form would require recursing into its own content
/// stream, which is a larger change (tracked in #355).
/// </para>
/// </remarks>
internal static class ImageRedactor
{
    /// <summary>
    /// Return a new operator list with image <c>Do</c>s that overlap
    /// <paramref name="redactionArea"/> removed.
    /// </summary>
    /// <param name="operations">Input operator list; not mutated.</param>
    /// <param name="page">Page whose <c>/Resources /XObject</c> names the
    /// <c>Do</c> target is looked up in.</param>
    /// <param name="redactionArea">Redaction rectangle in page-space
    /// (content-stream) coordinates.</param>
    /// <param name="strategy">Which overlap rule decides removal.</param>
    /// <param name="removedCount">Set to the number of image ops dropped.</param>
    public static List<ContentOperator> ProcessOperations(
        IReadOnlyList<ContentOperator> operations,
        PdfPage page,
        PdfRectangle redactionArea,
        GlyphRemovalStrategy strategy,
        out int removedCount)
        => ProcessOperations(operations, page, redactionArea, strategy, out removedCount, out _);

    /// <summary>
    /// As <see cref="ProcessOperations(IReadOnlyList{ContentOperator}, PdfPage, PdfRectangle, GlyphRemovalStrategy, out int)"/>,
    /// additionally reporting how many images were REGION-redacted in place
    /// (#1195) rather than dropped wholesale. Asserting this fired is what keeps
    /// the fail-secure fallback from silently masking "the region path never ran".
    /// </summary>
    public static List<ContentOperator> ProcessOperations(
        IReadOnlyList<ContentOperator> operations,
        PdfPage page,
        PdfRectangle redactionArea,
        GlyphRemovalStrategy strategy,
        out int removedCount,
        out int regionEditedCount)
        => ProcessOperations(operations, page, redactionArea, strategy,
            out removedCount, out regionEditedCount, touchedImages: null);

    /// <summary>
    /// As above, additionally adding every image stream this pass region-edited
    /// or dropped to <paramref name="touchedImages"/> (#1493). Both replace the
    /// image on THIS page only; any other page (or another <c>Do</c> on this
    /// one) that still references the same stream keeps the original pixels,
    /// and <c>RedactText</c> reports those references instead of hiding them.
    /// </summary>
    public static List<ContentOperator> ProcessOperations(
        IReadOnlyList<ContentOperator> operations,
        PdfPage page,
        PdfRectangle redactionArea,
        GlyphRemovalStrategy strategy,
        out int removedCount,
        out int regionEditedCount,
        List<PdfStream>? touchedImages)
        => ProcessOperations(operations, page, [new PictureArea([redactionArea], IsWord: false)], strategy,
            out removedCount, out regionEditedCount, touchedImages);

    /// <summary>
    /// As above for all the areas of a page at once, so an image is read and written once however many words on
    /// it go.
    /// </summary>
    public static List<ContentOperator> ProcessOperations(
        IReadOnlyList<ContentOperator> operations,
        PdfPage page,
        IReadOnlyList<PictureArea> redactionAreas,
        GlyphRemovalStrategy strategy,
        out int removedCount,
        out int regionEditedCount,
        List<PdfStream>? touchedImages)
    {
        removedCount = 0;
        regionEditedCount = 0;
        var output = new List<ContentOperator>(operations.Count);

        foreach (var op in operations)
        {
            var image = ResolveImageStream(op, page);
            var bounds = op.Name == "BI" ? op.BoundingBox : op.GraphicsTransform?.UnitSquareBounds();
            var hits = image == null && op.Name != "BI" ? []
                : redactionAreas
                    .Select(area => area with { Parts = area.Parts.Where(part => bounds is not { } b || strategy.Selects(b, part)).ToList() })
                    .Where(area => area.Parts.Count > 0).ToList();
            if (hits.Count == 0)
            {
                output.Add(op);
                continue;
            }

            // #1493: region-edited or dropped, the image is replaced on
            // this page only. Record it so the pages still drawing the
            // original can be reported.
            if (image != null) touchedImages?.Add(image);

            // #1195: if the redaction area only PARTIALLY covers the
            // image, try to destroy just the covered samples instead
            // of dropping the whole image. Fail-secure: any decline
            // drops the operator, and an inline image's pixels with it.
            if (WithoutAreas(op, image, page, hits) is { } edited)
            {
                output.Add(edited);
                regionEditedCount += hits.Count;
            }
            else
            {
                removedCount++;
            }
        }

        return output;
    }

    /// <summary>What draws the picture without the part in the areas, or null when it has to go whole.</summary>
    private static ContentOperator? WithoutAreas(ContentOperator op, PdfStream? image, PdfPage page, List<PictureArea> hits)
    {
        if (op.GraphicsTransform is not { } placed
            || hits.Exists(area => area.Parts.Any(part => part.Contains(placed.UnitSquareBounds())))) return null;
        // A word's ink isn't looked for in these, and it can reach out of the word's box.
        if (hits.Exists(area => area.IsWord) && (image == null || PictureSamples.HasMask(image))) return null;
        if ((image ?? InlineImage(op, page)) is not { } picture
            || !ImageRegionRedactor.TryRegionRedact(page, picture, placed, hits.SelectMany(area => area.Parts).ToList(), out var newName))
            return null;
        return new ContentOperator("Do", new PdfObject[] { new PdfName(newName) }) { GraphicsTransform = placed };
    }

    /// <summary>An inline image as the image XObject it could have been, or null when it can't be read.</summary>
    private static PdfStream? InlineImage(ContentOperator op, PdfPage page)
    {
        if (op.InlineImageData is not { } data || op.Operands is not [PdfDictionary parameters, ..]) return null;
        var entries = InlineImageNames.WithFullNames(parameters);
        // Any other name is one of the page's color spaces (§8.9.7).
        if (entries.GetOptional("ColorSpace") is PdfName space
            && page.Resources?.ResolveDictionary(page.Document, "ColorSpace")?.GetOptional(space.Value) is { } own)
            entries["ColorSpace"] = own;
        var image = new PdfStream(entries, data);
        try
        {
            if (image.IsFiltered) new StreamDecompressor().Decompress(image);
            return image;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    public static void PruneUnusedImageXObjects(PdfPage page, IReadOnlyList<ContentOperator> survivingPageOperations)
    {
        var resources = page.Resources;
        // #1050: RESOLVE. /Resources /XObject is routinely an indirect
        // reference, and the non-resolving read returned null — so this method
        // returned early and pruned NOTHING. The redacted image XObject then
        // survived in the saved file, recoverable with `mutool extract`. Same
        // shape as #1040's second leak, on the raster path instead of the text
        // one.
        var xobjects = resources != null
            ? resources.ResolveDictionary(page.Document, "XObject")
            : null;
        if (xobjects == null)
            return;

        var survivingNames = new HashSet<string>(
            survivingPageOperations
                .Where(op => op.Name == "Do" && op.Operands.Count > 0)
                .Select(op => op.GetName(0))
                .Where(name => !string.IsNullOrEmpty(name))
                .Select(name => name!),
            StringComparer.Ordinal);

        foreach (var key in xobjects.Keys.Select(k => k.Value).ToArray())
        {
            if (survivingNames.Contains(key))
                continue;

            var xobject = xobjects.GetOptional(key);
            if (xobject == null ||
                page.Document.Resolve(xobject) is not PdfStream stream ||
                !string.Equals(stream.ResolveName(page.Document, "Subtype"), "Image", StringComparison.Ordinal))
            {
                continue;
            }

            if (IsUsedByOtherPageSharingXObjectDictionary(page, xobjects, key))
                continue;

            xobjects.Remove(key);
        }
    }

    private static bool IsUsedByOtherPageSharingXObjectDictionary(
        PdfPage redactedPage,
        PdfDictionary xobjects,
        string name)
    {
        for (var pageNumber = 1; pageNumber <= redactedPage.Document.PageCount; pageNumber++)
        {
            if (pageNumber == redactedPage.PageNumber)
                continue;

            var page = redactedPage.Document.GetPage(pageNumber);
            // Resolved on both sides, or two pages sharing one /XObject dict
            // through a reference would compare unequal and the shared-use
            // check would wrongly conclude the object is unused.
            var otherXObjects = page.Resources?.ResolveDictionary(page.Document, "XObject");
            if (!ReferenceEquals(otherXObjects, xobjects))
                continue;

            if (ContentUsesXObjectName(page.GetContentStream().Operators, name))
                return true;
        }

        return false;
    }

    private static bool ContentUsesXObjectName(IReadOnlyList<ContentOperator> operations, string name) =>
        operations.Any(op =>
            op.Name == "Do" &&
            op.Operands.Count > 0 &&
            string.Equals(op.GetName(0), name, StringComparison.Ordinal));

    /// <summary>The image XObject a <c>Do</c> targets, or null if it is not an image.</summary>
    internal static PdfStream? ResolveImageStream(ContentOperator op, PdfPage page)
    {
        if (op.Name != "Do" || op.Operands.Count == 0) return null;
        var name = op.GetName(0);
        if (string.IsNullOrEmpty(name)) return null;
        if (page.GetXObject(name) is not PdfStream stream) return null;
        return string.Equals(stream.ResolveName(page.Document, "Subtype"), "Image", StringComparison.Ordinal)
            ? stream : null;
    }
}
