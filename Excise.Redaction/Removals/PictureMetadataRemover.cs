using Excise.Objects;
using Excise.Objects.Pictures;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Removals;

/// <summary>
/// Strips camera data, captions and comments stored inside a JPEG or JPEG 2000 picture (#1689, #2610).
/// </summary>
internal static class PictureMetadataRemover
{
    /// <summary>
    /// #1689, #2610: a JPEG or JPEG 2000 picture brings its own metadata into the
    /// PDF: EXIF with the camera and the place, XMP, IPTC captions, comments, and
    /// anything after the picture. No viewer shows it. The compressed picture is not touched.
    /// </summary>
    internal static int RemovePictureMetadata(List<PdfDictionary> reachable, ICollection<CarrierResult> refusals)
    {
        var cleared = 0;
        foreach (var image in reachable.OfType<PdfStream>())
        {
            var filters = image.Filters;
            if (filters.Count == 0 || filters[^1] is not ("DCTDecode" or "DCT" or "JPXDecode")) continue;
            var codec = filters[^1] == "JPXDecode" ? "JPXDecode" : "DCTDecode";
            byte[]? stripped;
            try
            {
                var picture = filters.Count == 1 ? image.EncodedData : image.DecodedData;
                stripped = codec == "JPXDecode" ? Jpeg2000Metadata.Strip(picture) : StripJpeg(picture);
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                refusals.Add(new CarrierResult(
                    image.ObjectNumber is { } n ? $"metadata inside picture {n} 0 R" : "metadata inside a picture", false,
                    $"its {(codec == "JPXDecode" ? "JPEG 2000" : "JPEG")} data is damaged, so camera data, captions or comments in it could not be removed"));
                continue;
            }

            if (stripped == null) continue;

            // The colour transform a JPEG is decoded with stays; an outer filter is dropped with its own.
            var parameters = image.GetOptional("DecodeParms");
            if (filters.Count > 1) parameters = parameters is PdfArray all && all.Count == filters.Count ? all[^1] : null;
            image.ReplaceEncoding(stripped, stripped, codec);
            if (parameters is not (null or PdfNull)) image.Set("DecodeParms", parameters);
            cleared++;
        }
        return cleared;

        static byte[]? StripJpeg(byte[] jpeg)
        {
            var stripped = JpegMetadata.Strip(jpeg);
            // Padding after the end marker is not metadata, and an added end marker is not a removal.
            var length = jpeg.Length;
            while (length > 0 && jpeg[length - 1] is 0 or (byte)'\n' or (byte)'\r' or (byte)' ') length--;
            return stripped.Length < length ? stripped : null;
        }
    }
}
