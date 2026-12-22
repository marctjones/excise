using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Pictures of a signature placed on a page (#2368): image Stamp annotations (ISO 32000-2
/// §12.5.6.12) marked by <c>/Subj</c>, so they can be told from other stamps, moved, and fixed in
/// place. Not certificate signatures.
/// </summary>
internal static class PdfSignaturePictures
{
    /// <summary>The <c>/Subj</c> that marks one.</summary>
    internal const string Subject = "Signature";

    /// <summary>
    /// Add a signature picture filling <paramref name="rect"/>, upright as the page is seen: on a page
    /// with <c>/Rotate</c> the appearance is turned back by its <c>/Matrix</c>. No author is written.
    /// </summary>
    internal static PdfAnnotation AddSignaturePicture(
        this PdfDocument document, int pageNumber, PdfRectangle rect,
        byte[] rgb, int pixelWidth, int pixelHeight, byte[]? alpha, string contents)
    {
        var rotation = document.GetPage(pageNumber).Rotation;
        var box = rect.Normalize();
        // The appearance is drawn at the size the reader sees, which on a page turned sideways has
        // width and height swapped. Turned, it then fits /Rect without stretching. Apple's PDFKit
        // (Preview) draws a turned appearance that has to be stretched to fit in the wrong shape.
        var sideways = rotation is 90 or 270;
        var upright = sideways
            ? new PdfRectangle(box.Left, box.Bottom, box.Left + box.Height, box.Bottom + box.Width)
            : box;
        var annotation = document.AddImageStampAnnotation(
            pageNumber, upright, rgb, pixelWidth, pixelHeight, contents, author: null, alphaPixels: alpha);
        if (sideways)
            MoveTo(annotation, box);
        annotation.RawDictionary.SetString("Subj", Subject);
        KeepUpright(document, annotation, rotation);
        return annotation;
    }

    /// <summary>
    /// Turn an appearance against the page's rotation. A reader fits the turned <c>/BBox</c> to
    /// <c>/Rect</c> (§12.5.5), so no translation or size is needed here.
    /// </summary>
    internal static void KeepUpright(PdfDocument document, PdfAnnotation annotation, int pageRotation)
    {
        if (NormalAppearance(document, annotation) is { } appearance)
            KeepUpright(appearance, pageRotation);
    }

    /// <inheritdoc cref="KeepUpright(PdfDocument, PdfAnnotation, int)"/>
    internal static void KeepUpright(PdfStream appearance, int pageRotation)
    {
        if (MatrixFor(pageRotation) is { } matrix)
            appearance["Matrix"] = new PdfArray(matrix.Select(v => (PdfObject)new PdfInteger(v)).ToArray());
    }

    private static readonly int[] Turned = [90, 180, 270];

    private static int[]? MatrixFor(int pageRotation) => pageRotation switch
    {
        90 => [0, 1, -1, 0, 0, 0],
        180 => [-1, 0, 0, -1, 0, 0],
        270 => [0, -1, 1, 0, 0, 0],
        _ => null,
    };

    internal static bool IsSignaturePicture(PdfAnnotation annotation) =>
        annotation.Subtype == PdfAnnotationSubtype.Stamp && annotation.RawDictionary.GetStringOrNull("Subj") == Subject;

    /// <summary>Change only <c>/Rect</c> (and the modification date).</summary>
    internal static void MoveTo(PdfAnnotation annotation, PdfRectangle rect)
    {
        var box = rect.Normalize();
        annotation.RawDictionary["Rect"] = PdfArray.FromRectangle(box.Left, box.Bottom, box.Right, box.Top);
        annotation.RawDictionary.SetString("M", PdfDate.Format(DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Draw every signature picture into its page, on top, and remove its annotation (#2589). It
    /// looks the same and can no longer be picked up. A hidden one is removed undrawn. Other stamps
    /// and comments stay.
    /// </summary>
    internal static void FixInPlace(PdfDocument document)
    {
        for (var number = 1; number <= document.PageCount; number++)
        {
            var page = document.GetPage(number);
            var signatures = page.GetAnnotations().Where(IsSignaturePicture).ToList();
            const int notShown = (int)(PdfAnnotationFlags.Hidden | PdfAnnotationFlags.NoView);
            AcroFormFlattener.StampWidgetAppearances(document, page, signatures
                .Where(a => (a.RawDictionary.GetInt("F", 0) & notShown) == 0)
                .Select(a => a.RawDictionary)
                .ToList());
            foreach (var signature in signatures)
                document.RemoveAnnotation(number, signature);
        }
    }

    /// <summary>A placed picture's pixels, and the page rotation it was made upright for.</summary>
    internal sealed record Picture(byte[] Rgb, byte[]? Alpha, int Width, int Height, int UprightAt);

    /// <summary>The picture as this class writes it; null when another program has changed its form.</summary>
    internal static Picture? ReadPicture(PdfDocument document, PdfAnnotation annotation)
    {
        if (NormalAppearance(document, annotation) is not { } appearance
            || Resolve<PdfDictionary>(document, appearance, "Resources") is not { } resources
            || Resolve<PdfDictionary>(document, resources, "XObject") is not { } xobjects
            || xobjects.Count != 1
            || Resolve<PdfStream>(document, xobjects, "Im0") is not { } image)
            return null;

        var width = image.GetInt("Width", 0);
        var height = image.GetInt("Height", 0);
        if (width <= 0 || height <= 0 || Samples(image, width, height, "DeviceRGB", 3) is not { } rgb)
            return null;
        byte[]? alpha = null;
        if (Resolve<PdfStream>(document, image, "SMask") is { } mask
            && (alpha = Samples(mask, width, height, "DeviceGray", 1)) == null)
            return null;

        var matrix = Resolve<PdfArray>(document, appearance, "Matrix");
        var uprightAt = matrix == null
            ? 0
            : Turned.FirstOrDefault(r => MatrixFor(r)!.Select((v, i) => (v, i))
                .All(p => p.i < matrix.Count && Math.Abs(matrix.GetNumber(p.i) - p.v) < 1e-6), -1);
        return uprightAt < 0 ? null : new Picture(rgb, alpha, width, height, uprightAt);
    }

    private static byte[]? Samples(PdfStream image, int width, int height, string colorSpace, int components) =>
        image.GetNameOrNull("ColorSpace") == colorSpace
        && image.GetInt("BitsPerComponent", 0) == 8
        && image.DecodedDataOrEmpty is { } data
        && data.LongLength == (long)width * height * components
            ? data
            : null;

    private static PdfStream? NormalAppearance(PdfDocument document, PdfAnnotation annotation) =>
        Resolve<PdfDictionary>(document, annotation.RawDictionary, "AP") is { } appearances
            ? Resolve<PdfStream>(document, appearances, "N")
            : null;

    private static T? Resolve<T>(PdfDocument document, PdfDictionary dictionary, string key) where T : PdfObject =>
        dictionary.GetOptional(key) is { } value ? document.Resolve(value) as T : null;
}
