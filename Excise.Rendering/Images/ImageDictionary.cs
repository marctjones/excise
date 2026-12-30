using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Rendering.Images;

/// <summary>What a picture's dictionary says about its data. Nothing here decodes samples.</summary>
internal static class ImageDictionary
{
    internal static bool IsTerminalDctFilter(IReadOnlyList<string> filters)
        => filters.Count > 0 && IsDctFilter(filters[^1]);

    private static bool IsDctFilter(string filter)
        => string.Equals(filter, "DCTDecode", StringComparison.Ordinal)
           || string.Equals(filter, "DCT", StringComparison.Ordinal);

    internal static byte[] GetTerminalDctData(PdfStream stream, IReadOnlyList<string> filters)
        => filters.Count == 1 ? stream.EncodedData : stream.DecodedDataOrEmpty;

    // The JPX codestream a chained image presents to the codec is the bytes
    // AFTER the generalized filters (ASCIIHex/ASCII85/LZW/Flate/RunLength) but
    // BEFORE JPXDecode, which the filter pipeline passes through untouched
    // (JpxFilterDecoder catches the deliberate NotSupportedException and returns
    // its input). For a lone /JPXDecode the raw bytes already ARE the codestream;
    // for a chain like [ASCIIHex LZW JPXDecode] the raw bytes are still
    // outer-encoded and feeding them to the codec decodes to nothing — a blank
    // image (jpx_lzw.pdf). Mirror of GetTerminalDctData; #1196.
    internal static byte[] GetTerminalJpxData(PdfStream stream)
        => stream.Filters.Count == 1 ? stream.EncodedData : stream.DecodedDataOrEmpty;

    internal static int? GetTerminalDctDecodeParmsColorTransform(
        PdfStream stream, IReadOnlyList<string> filters, PdfDocument document)
    {
        try
        {
            var parmsObject = stream.GetOptional("DecodeParms") ?? stream.GetOptional("DP");
            if (parmsObject == null || filters.Count == 0)
                return null;

            PdfDictionary? parms = null;
            var resolved = document.Resolve(parmsObject);
            if (resolved is PdfDictionary dictionary && filters.Count == 1)
            {
                parms = dictionary;
            }
            else if (resolved is PdfArray array)
            {
                var filterIndex = filters.Count - 1;
                if (filterIndex >= 0 && filterIndex < array.Count)
                    parms = document.Resolve(array[filterIndex]) as PdfDictionary;
            }

            if (parms == null)
                return null;

            var colorTransformObj = parms.GetOptional("ColorTransform");
            if (!document.TryGetNumber(colorTransformObj, out var colorTransform))
                return null;

            var value = (int)colorTransform;
            return value is 0 or 1 ? value : null;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// Name a stream's /Filter chain for diagnostics. Which filter produced a
    /// short buffer is the whole point of the message — "an image failed" is
    /// not actionable, "JBIG2Decode returned 189 of 1036800 bytes" is.
    /// </summary>
    internal static string DescribeFilters(PdfStream stream, PdfDocument document)
    {
        var filter = stream.GetOptional("Filter");
        var resolved = filter == null ? null : document.Resolve(filter);
        return resolved switch
        {
            PdfName n => "/" + n.Value,
            PdfArray a => a.Count == 0
                ? "no filter"
                : string.Join(" -> ", a.Select(x =>
                    document.Resolve(x) is PdfName fn ? "/" + fn.Value : "?")),
            _ => "no filter",
        };
    }

    /// <summary>
    /// Parse /Mask in its colour-key form: an array of 2 x n integers giving an
    /// inclusive [min max] range per colour component (PDF 32000-1 §8.9.6.4).
    /// Returns null when /Mask is absent or is the stencil (stream) form.
    /// </summary>
    /// <remarks>
    /// The component-count mismatch is handled deliberately rather than by
    /// accident. pdfium's bug_343075986.pdf carries <c>/Mask [0 0 0 0 0 0]</c>
    /// — six entries — against a 1-component /Indexed colour space, where the
    /// spec calls for two. Probing that mismatch is part of what the fixture is
    /// for. We use as many leading pairs as the image actually has components
    /// and ignore the surplus, which masks the intended index (0, "mask out
    /// black" per the fixture's own comment) instead of discarding the mask.
    ///
    /// Too FEW pairs is the dangerous direction and is rejected outright:
    /// silently masking on a subset of components would make unrelated pixels
    /// transparent, and for a redaction tool dropping ink that should be
    /// visible is worse than keeping ink that should not.
    /// </remarks>
    internal static int[]? TryGetColorKeyMask(PdfDocument document, PdfStream stream, int componentsPerPixel)
    {
        if (componentsPerPixel <= 0)
            return null;
        if (stream.ResolveArray(document, "Mask") is not { } maskArray)
            return null;
        if (maskArray.Count < componentsPerPixel * 2)
            return null;

        var ranges = new int[componentsPerPixel * 2];
        for (int i = 0; i < ranges.Length; i++)
        {
            try
            {
                ranges[i] = (int)document.Resolve(maskArray[i]).GetNumber();
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                return null;   // a non-numeric entry means this is not a usable colour key
            }
        }

        return ranges;
    }

    internal static double[]? GetImageDecodeArray(PdfDocument document, PdfStream stream)
    {
        if (stream.ResolveArray(document, "Decode") is not { } decodeArray)
            return null;

        var values = new double[decodeArray.Count];
        for (var i = 0; i < values.Length; i++)
            values[i] = decodeArray.NumberAt(i, document, i % 2);
        return values;
    }

    /// <summary>
    /// §11.6.4.3: an image's own <c>/SMask</c>, its <c>/Mask</c> (explicit or
    /// colour key), or a non-zero <c>/SMaskInData</c> overrides the graphics
    /// state's soft mask for that image.
    /// </summary>
    internal static bool ImageOverridesGraphicsStateSoftMask(PdfStream imageStream, PdfDocument document)
    {
        if (imageStream.GetOptional("SMask") != null || imageStream.GetOptional("Mask") != null)
            return true;
        return imageStream.GetOptional("SMaskInData") is { } inDataObject &&
               document.TryGetNumber(document.Resolve(inDataObject), out var inData) &&
               inData != 0;
    }

    /// <summary>The number <paramref name="obj"/> is or refers to; false for anything else.</summary>
    internal static bool TryGetNumber(this PdfDocument document, PdfObject? obj, out double value)
    {
        value = 0;
        if (obj == null)
            return false;

        try
        {
            return document.Resolve(obj).TryGetNumber(out value);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            value = 0;
            return false;
        }
    }
}
