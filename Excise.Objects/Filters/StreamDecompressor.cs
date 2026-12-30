using Excise.Objects.Parsing;
using Excise.Objects.Primitives;

namespace Excise.Objects.Filters;

/// <summary>
/// Decompresses PDF streams by applying the stream's /Filter pipeline.
/// ISO 32000-2:2020 Section 7.4.
/// </summary>
internal class StreamDecompressor
{
    private readonly PdfFilterRegistry _filters;

    public StreamDecompressor()
    {
        _filters = PdfFilterRegistry.CreateDefault();
    }

    /// <summary>
    /// Decompress a stream in place, setting its DecodedData property. A stream seen to grow past
    /// <paramref name="maxBytes"/> is refused on the way.
    /// </summary>
    public void Decompress(PdfStream stream, long maxBytes = StreamDecodeLimits.MaxDecompressedBytes)
    {
        var data = stream.EncodedData;
        var filters = stream.Filters;
        var parms = stream.DecodeParams;

        for (int i = 0; i < filters.Count; i++)
        {
            var filterParms = i < parms.Count ? parms[i] : null;
            // What goes into another filter, or a predictor, can be longer than what comes out of it.
            var isResult = i == filters.Count - 1 && filterParms?.ContainsKey("Predictor") != true;
            data = _filters.Decode(filters[i], data, new PdfFilterDecodeContext(
                filterParms, stream, isResult ? maxBytes : StreamDecodeLimits.MaxDecompressedBytes));
        }

        stream.SetDecodedData(data);
    }

    /// <summary>
    /// What a stream holds before the damage in its Flate data, or of its hex or base-85 digits without the bytes
    /// that are none. Null when that isn't what is wrong with it or nothing is left. For showing a damaged file and for finding its objects; the stream itself stays
    /// undecoded, so redaction goes on seeing content that it can't read.
    /// </summary>
    internal byte[]? DecodeUntilDamage(PdfStream stream)
    {
        var data = stream.EncodedData;
        var filters = stream.Filters;
        var parms = stream.DecodeParams;
        try
        {
            for (int i = 0; i < filters.Count; i++)
            {
                var filterParms = i < parms.Count ? parms[i] : null;
                var context = new PdfFilterDecodeContext(filterParms, stream, StreamDecodeLimits.MaxDecompressedBytes);
                try
                {
                    data = _filters.Decode(filters[i], data, context);
                }
                catch (PdfParseException ex) when (!StreamDecodeLimits.IsResourceGuard(ex) && WithoutStrayBytes(filters[i], data) is { } digits)
                {
                    data = _filters.Decode(filters[i], digits, context);
                }
                catch (Exception ex) when (ex is PdfParseException or NotSupportedException && CanBeFlate(filters[i], data) && !StreamDecodeLimits.IsResourceGuard(ex))
                {
                    data = PdfPredictor.ApplyIfNeeded(FlateFilterDecoder.DecodeUntilDamage(data, MaxReadableBytes), filterParms);
                }
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
        return data.Length == 0 ? null : data;
    }

    /// <summary>Whether data is Flate by its filter's name, or by its first bytes when no filter has that name.</summary>
    private bool CanBeFlate(string filter, byte[] data)
        => filter is "FlateDecode" or "Fl" || (!_filters.Knows(filter) && FlateFilterDecoder.LooksLikeZlibHeader(data));

    /// <summary>The digits in ASCIIHex or ASCII85 data; null for other filters.</summary>
    private static byte[]? WithoutStrayBytes(string filter, byte[] data) => filter switch
    {
        "ASCIIHexDecode" or "AHx" => Array.FindAll(data, b => char.IsAsciiHexDigit((char)b) || b == '>'),
        "ASCII85Decode" or "A85" => Array.FindAll(data, b => b is >= 33 and <= 117 or (byte)'z' or (byte)'~'),
        _ => null,
    };

    /// <summary>The most that is read of a damaged stream, a byte at a time.</summary>
    private const int MaxReadableBytes = 64 * 1024 * 1024;

    /// <summary>
    /// Apply a single filter to data.
    /// </summary>
    public byte[] ApplyFilter(string filterName, byte[] data, PdfDictionary? parms)
        => _filters.Decode(filterName, data, new PdfFilterDecodeContext(parms, Stream: null));
}
