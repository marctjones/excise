using System.Globalization;
using System.Text;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>A picture to put on a page (#2462).</summary>
/// <param name="Image">The stored pixels: a JPEG as it is, or lossless samples.</param>
/// <param name="Turn">Lays the stored image, a unit square, in the unit square the way it is to be seen.</param>
/// <param name="Width">Its natural width in points, as seen.</param>
/// <param name="Height">Its natural height in points, as seen.</param>
internal sealed record PdfPicture(
    PdfImage Image, (double A, double B, double C, double D, double E, double F) Turn, double Width, double Height);

/// <summary>How a watermark is drawn.</summary>
/// <param name="Opacity">From 0 (clear) to 1.</param>
/// <param name="Size">The part of the page's visible width and height it may fill, from 0 to 1.</param>
/// <param name="Behind">Drawn before the page's own content, so anything opaque on the page covers it.</param>
internal sealed record PictureWatermark(double Opacity, double Size, bool Behind);

/// <summary>A page as it was before a watermark: its content, and the image name added to its resources.</summary>
internal sealed record UnmarkedPage(int PageNumber, byte[] Content, string? AddedImage);

/// <summary>Pictures placed on a page as a Stamp annotation, or drawn into pages as a watermark (#2462).</summary>
internal static class PdfPictures
{
    /// <summary>Add a picture filling <paramref name="rect"/>, upright as the page is seen.</summary>
    internal static PdfAnnotation AddPicture(
        this PdfDocument document, int pageNumber, PdfRectangle rect, PdfPicture picture, string? author)
    {
        var box = rect.Normalize();
        var rotation = document.GetPage(pageNumber).Rotation;
        // Drawn at the size the reader sees, then turned by /Matrix, as signature pictures are.
        var (width, height) = rotation is 90 or 270 ? (box.Height, box.Width) : (box.Width, box.Height);
        var appearance = new PdfStream(Encoding.ASCII.GetBytes(
            $"q\n{Numbers(width, 0, 0, height, 0, 0)} cm\n{Draw(picture, "Im0")}Q\n"));
        appearance.SetName("Type", "XObject");
        appearance.SetName("Subtype", "Form");
        appearance["BBox"] = PdfArray.FromRectangle(0, 0, width, height);
        appearance["Resources"] = new PdfDictionary
        {
            ["XObject"] = new PdfDictionary { ["Im0"] = document.GetOrAddDrawnImage(picture.Image) },
        };
        PdfSignaturePictures.KeepUpright(appearance, rotation);

        var annotation = document.AddStampAnnotation(pageNumber, box, appearance, "Picture");
        if (!string.IsNullOrWhiteSpace(author))
            annotation.RawDictionary.SetString("T", author);
        return annotation;
    }

    /// <summary>Draw a picture in the middle of each page, as page content marked as a watermark.</summary>
    /// <returns>What <see cref="RemoveWatermark"/> needs to take it off again.</returns>
    internal static IReadOnlyList<UnmarkedPage> AddWatermark(
        this PdfDocument document, IEnumerable<int> pageNumbers, PdfPicture picture, PictureWatermark options)
    {
        var before = new List<UnmarkedPage>();
        try
        {
            foreach (var number in pageNumbers)
            {
                var page = document.GetPage(number);
                var names = ImageNames(document, page);
                var content = page.GetContentStreamBytes();
                var openStates = options.Behind ? 0 : OpenStates(page);

                var name = page.AddImage(picture.Image);
                before.Add(new UnmarkedPage(number, content, names.Contains(name) ? null : name));

                var opacity = Math.Clamp(options.Opacity, 0, 1);
                var state = opacity < 1 ? $"/{page.AddOpacityState(null, opacity)} gs\n" : "";
                // §14.8.2.2.2: an artifact, so a screen reader and a reflowing reader leave it out.
                var mark = "/Artifact <</Type /Pagination /Subtype /Watermark>> BDC\nq\n"
                    + state + Centred(page, picture, options.Size) + " cm\n" + Draw(picture, name) + "Q\nEMC\n";
                var old = Encoding.Latin1.GetString(content);
                // On top, the page's own content is closed off first, so a scale it leaves behind does not move the picture.
                var marked = options.Behind
                    ? mark + old
                    : "q\n" + old + "\n" + string.Concat(Enumerable.Repeat("Q\n", openStates + 1)) + mark;
                page.SetContentStreamBytes(Encoding.Latin1.GetBytes(marked));
            }
        }
        catch
        {
            document.RemoveWatermark(before);
            throw;
        }
        return before;
    }

    /// <summary>Put the pages back as they were; the picture then leaves the file on the next save.</summary>
    internal static void RemoveWatermark(this PdfDocument document, IReadOnlyList<UnmarkedPage> before)
    {
        foreach (var (number, content, image) in before)
        {
            var page = document.GetPage(number);
            page.SetContentStreamBytes(content);
            if (image != null)
                page.Resources?.ResolveDictionary(document, "XObject")?.Remove(image);
        }
    }

    private static HashSet<string> ImageNames(PdfDocument document, PdfPage page) =>
        page.Resources?.ResolveDictionary(document, "XObject") is { } images
            ? [.. images.Keys.Select(k => k.Value)]
            : [];

    /// <summary>How many graphics states the page's content saves and never restores.</summary>
    private static int OpenStates(PdfPage page)
    {
        var open = 0;
        foreach (var op in page.GetContentStream().Operators)
        {
            if (op.Name == "q")
                open++;
            else if (op.Name == "Q" && open > 0)
                open--;
        }
        return open;
    }

    /// <summary>The matrix that puts a unit square in the middle of the visible page, upright as it is seen.</summary>
    private static string Centred(PdfPage page, PdfPicture picture, double size)
    {
        var box = page.EffectiveCropBox.Normalize();
        var sideways = page.Rotation is 90 or 270;
        var (seenWidth, seenHeight) = sideways ? (box.Height, box.Width) : (box.Width, box.Height);
        var scale = Math.Clamp(size, 0.01, 1) * Math.Min(seenWidth / picture.Width, seenHeight / picture.Height);
        var (w, h) = (picture.Width * scale, picture.Height * scale);
        var left = box.Left + (box.Width - (sideways ? h : w)) / 2;
        var bottom = box.Bottom + (box.Height - (sideways ? w : h)) / 2;
        return page.Rotation switch
        {
            90 => Numbers(0, w, -h, 0, left + h, bottom),
            180 => Numbers(-w, 0, 0, -h, left + w, bottom + h),
            270 => Numbers(0, -w, h, 0, left, bottom + w),
            _ => Numbers(w, 0, 0, h, left, bottom),
        };
    }

    private static string Draw(PdfPicture picture, string name)
    {
        var (a, b, c, d, e, f) = picture.Turn;
        return $"{Numbers(a, b, c, d, e, f)} cm\n/{name} Do\n";
    }

    private static string Numbers(params double[] values) =>
        string.Join(' ', values.Select(v => v.ToString("0.#####", CultureInfo.InvariantCulture)));
}
