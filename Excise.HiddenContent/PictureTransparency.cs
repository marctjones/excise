using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.HiddenContent;

/// <summary>A picture that is drawn fully transparent, with its size in pixels.</summary>
internal readonly record struct TransparentPicture(PdfRectangle Area, int Width, int Height)
{
    public static TransparentPicture From(PdfDocument document, PdfDictionary image, bool isInline, PdfRectangle area)
    {
        return new(area, Size("Width", "W"), Size("Height", "H"));

        int Size(string key, string shortKey) =>
            image.ResolveInt(document, key, isInline ? image.ResolveInt(document, shortKey, 0) : 0);
    }
}

/// <summary>What the masks of a picture leave of it (ISO 32000-2 §8.9.6, §11.6.5.2).</summary>
internal static class PictureTransparency
{
    /// <summary>Opacity up to this is not seen; the same limit as for transparency that is set for drawing.</summary>
    private const double Unseen = 0.01;

    /// <summary>Nothing shows through: it is no stencil and has no mask.</summary>
    public static bool IsOpaque(PdfDocument document, PdfDictionary image) =>
        !image.ResolveBool(document, "ImageMask") && !image.ResolveBool(document, "IM")
        && !image.ContainsKey("SMask") && !image.ContainsKey("Mask") && image.ResolveInt(document, "SMaskInData", 0) == 0;

    /// <summary>Its mask hides all of the picture. Null when the mask cannot be read.</summary>
    public static bool? IsMaskedAway(PdfDocument document, PdfDictionary image)
    {
        // A soft mask overrides an explicit one.
        if (image.ResolveStream(document, "SMask") is { } soft)
            return IsFullyTransparent(document, soft);
        return image.ResolveStream(document, "Mask") is { } mask ? HidesEverything(document, mask, isStencil: true) : false;
    }

    /// <summary>Every sample of a soft mask makes its picture transparent. Null when the mask cannot be read.</summary>
    public static bool? IsFullyTransparent(PdfDocument document, PdfStream softMask) => HidesEverything(document, softMask, isStencil: false);

    private static bool? HidesEverything(PdfDocument document, PdfStream mask, bool isStencil)
    {
        var bits = isStencil ? 1 : mask.ResolveInt(document, "BitsPerComponent", 0);
        int width = mask.ResolveInt(document, "Width", 0), height = mask.ResolveInt(document, "Height", 0);
        if (bits is not (1 or 2 or 4 or 8 or 16) || width <= 0 || height <= 0)
            return null;
        var wasDecoded = mask.IsDecoded;
        try
        {
            if (mask.IsFiltered && !mask.TryEnsureDecoded())
                return null;
            var row = ((long)width * bits + 7) / 8;
            var data = mask.DecodedData;
            if (data.LongLength < row * height)
                return null; // JPEG and JPEG 2000 are not decoded to samples here
            var (from, to) = mask.ResolveArray(document, "Decode").TryGetNumbers(document, 2, out var decode)
                ? (decode[0], decode[1]) : (0, 1);
            if (isStencil)
                (from, to) = (1 - from, 1 - to); // §8.9.6.3: 1 is masked out
            return IsUnseen(data, width, height, bits, from, to);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
        finally
        {
            // The masks of a long scanned book would add up.
            if (!wasDecoded)
                mask.TryReleaseDecoded();
        }
    }

    private static bool IsUnseen(byte[] data, int width, int height, int bits, double from, double to)
    {
        // The high byte is enough of a 16-bit sample.
        var most = bits >= 8 ? 255 : (1 << bits) - 1;
        var isUnseen = Enumerable.Range(0, most + 1).Select(v => from + (to - from) * v / most <= Unseen).ToArray();
        if (!isUnseen.Contains(true))
            return false;
        var step = bits == 16 ? 2 : 1;
        var perByte = Math.Max(1, 8 / bits);
        var row = (int)(((long)width * bits + 7) / 8);
        for (var y = 0; y < height; y++)
        {
            var samples = data.AsSpan((int)((long)y * row), row);
            for (var i = 0; i < row; i += step)
                for (var n = 0; n < perByte && (perByte == 1 || (long)i * perByte + n < width); n++)
                    if (!isUnseen[perByte == 1 ? samples[i] : (samples[i] >> (8 - bits * (n + 1))) & most])
                        return false;
        }
        return true;
    }
}
