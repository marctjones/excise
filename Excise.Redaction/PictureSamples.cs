using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;

namespace Excise.Redaction;

/// <summary>
/// The decoded samples of an image whose pixels excise can read and write back unchanged: what
/// <see cref="ImageRegionRedactor"/> blanks, and what <see cref="ScanWordInk"/> looks for a word's ink in.
/// Of a JPEG only how bright the pixels are: <see cref="JpegArea"/> blanks it.
/// </summary>
internal sealed class PictureSamples
{
    private readonly byte[] _data;
    private readonly double[]? _brightness;   // of each sample value, for one component of up to 8 bits

    private PictureSamples(byte[] data, int width, int height, int bitsPerComponent, int components, double[]? brightness)
    {
        (_data, Width, Height, BitsPerComponent, Components) = (data, width, height, bitsPerComponent, components);
        _brightness = brightness;
        BytesPerRow = BytesInRow(width, components, bitsPerComponent);
    }

    public int Width { get; }
    public int Height { get; }
    public int BitsPerComponent { get; }
    public int Components { get; }
    public long BytesPerRow { get; }

    /// <summary>A copy of the samples to edit. The image's own stay as they are (#1493).</summary>
    public byte[] CopyData() => (byte[])_data.Clone();

    /// <returns>Null when the image's pixels can't be edited, so a redaction has to drop it whole.</returns>
    public static PictureSamples? Read(PdfPage page, PdfStream image)
    {
        // Leak-vector guard: a mask/soft-mask can carry glyph shapes that would
        // show the term through the blacked base. Region-editing the mask too is
        // a follow-up; for now such an image drops wholesale.
        if (image.GetOptional("SMask") != null || image.GetOptional("Mask") != null)
            return null;

        // Region-edit only filters whose decode→Flate re-encode is
        // pixel-faithful. JBIG2's decoder normalizes its output to PDF 1-bit
        // samples, so it uses the same lossless Flate re-embed path as CCITT.
        // JPX does not Core-decode to samples at all (it fails the length
        // gate below, but deny explicitly so the boundary is a decision, not
        // an accident).
        var filters = image.Filters;
        if (filters.Count > 0 && filters[filters.Count - 1] is "JPXDecode")
            return null;

        int width = image.ResolveInt(page.Document, "Width", 0);
        int height = image.ResolveInt(page.Document, "Height", 0);
        if (width <= 0 || height <= 0)
            return null;

        bool imageMask = image.ResolveBool(page.Document, "ImageMask");
        int bpc = imageMask ? 1 : image.ResolveInt(page.Document, "BitsPerComponent", 0);
        int components = imageMask ? 1 : ComponentCount(page, image);
        if (bpc is not (1 or 2 or 4 or 8 or 16) || components <= 0)
            return null;

        try
        {
            if (IsJpeg(image))
                return bpc == 8 && JpegArea.Brightness(image.DecodedData, width, height, components, ColorTransformOf(page, image)) is { } gray
                    ? new PictureSamples(gray, width, height, 8, 1, components == 1 ? BrightnessOf(page, image, 1, 8) : BrightnessOf(8))
                    : null;
            var source = image.DecodedData;
            // THE gate: a length match means DecodedData is pixels, not a codestream.
            return source.LongLength == BytesInRow(width, components, bpc) * height
                ? new PictureSamples(source, width, height, bpc, components, BrightnessOf(page, image, components, bpc))
                : null;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null; // undecodable → caller drops the whole Do
        }
    }

    /// <summary>
    /// How bright a pixel is, 0 to 255. Only differences count: ink is what differs from the paper around it, so an
    /// inverted /Decode or an image mask needs no care.
    /// </summary>
    public double Brightness(int x, int y)
    {
        var row = y * BytesPerRow;
        if (_brightness != null)
        {
            if (BitsPerComponent == 8) return _brightness[_data[row + x]];
            var bit = x * BitsPerComponent;
            var shift = 8 - BitsPerComponent - (bit & 7);
            return _brightness[(_data[row + (bit >> 3)] >> shift) & ((1 << BitsPerComponent) - 1)];
        }

        double At(int component)
        {
            var bit = ((long)x * Components + component) * BitsPerComponent;
            var value = _data[row + (bit >> 3)];
            // The high byte is enough of a 16-bit sample.
            if (BitsPerComponent >= 8) return value;
            var max = (1 << BitsPerComponent) - 1;
            return ((value >> (8 - BitsPerComponent - (int)(bit & 7))) & max) * 255.0 / max;
        }

        return Components switch
        {
            1 => At(0),
            3 => 0.30 * At(0) + 0.59 * At(1) + 0.11 * At(2),
            _ => 255 - Math.Min(255, 0.30 * At(0) + 0.59 * At(1) + 0.11 * At(2) + At(3)),
        };
    }

    private static double[]? BrightnessOf(PdfPage page, PdfStream image, int components, int bitsPerComponent)
    {
        if (components != 1 || bitsPerComponent > 8) return null;
        if (image.GetOptional("ColorSpace") is { } space
            && PdfColorSpace.Parse(page.Document.Resolve(space), page.Document) is { Type: PdfColorSpaceType.Indexed } palette)
            return Enumerable.Range(0, 1 << bitsPerComponent).Select(palette.LookupIndexed)
                .Select(c => 255 * (0.30 * c.R + 0.59 * c.G + 0.11 * c.B)).ToArray();
        return BrightnessOf(bitsPerComponent);
    }

    private static double[] BrightnessOf(int bitsPerSample) =>
        Enumerable.Range(0, 1 << bitsPerSample).Select(v => v * 255.0 / ((1 << bitsPerSample) - 1)).ToArray();

    internal static bool IsJpeg(PdfStream image) => image.Filters is [.., "DCTDecode" or "DCT"];

    private static int? ColorTransformOf(PdfPage page, PdfStream image) =>
        LastDecodeParms(page, image)?.GetOptional("ColorTransform") is { } value
        && page.Document.Resolve(value) is PdfInteger transform ? (int)transform.Value : null;

    /// <summary>The /DecodeParms of the last filter.</summary>
    internal static PdfDictionary? LastDecodeParms(PdfPage page, PdfStream image) =>
        page.Document.Resolve(image.GetOptional("DecodeParms") ?? image.GetOptional("DP") ?? PdfNull.Instance) switch
        {
            PdfDictionary parms => parms,
            PdfArray list when list.Count == image.Filters.Count => page.Document.Resolve(list[list.Count - 1]) as PdfDictionary,
            _ => null,
        };

    private static long BytesInRow(int width, int components, int bitsPerComponent) =>
        ((long)width * components * bitsPerComponent + 7) / 8;

    internal static int ComponentCount(PdfPage page, PdfStream image)
    {
        var csRef = image.GetOptional("ColorSpace");
        if (csRef == null) return -1;
        var cs = page.Document.Resolve(csRef);
        var name = cs switch
        {
            PdfName n => n.Value,
            PdfArray arr when arr.Count > 0 && arr[0] is PdfName n => n.Value,
            _ => null,
        };
        return name switch
        {
            "DeviceGray" or "CalGray" or "G" => 1,
            "DeviceRGB" or "CalRGB" or "RGB" or "Lab" => 3,
            "DeviceCMYK" or "CMYK" => 4,
            "Indexed" or "I" => 1,
            // What the profile states; a wrong number fails the gates like any other.
            "ICCBased" when cs is PdfArray { Count: > 1 } icc && page.Document.Resolve(icc[1]) is PdfStream profile
                && profile.ResolveInt(page.Document, "N", 0) is var n and (1 or 3 or 4) => n,
            // Separation / DeviceN / Pattern and anything unknown:
            // do not guess. A wrong count fails the length gate anyway, but
            // returning -1 is the explicit fail-secure answer.
            _ => -1,
        };
    }
}
