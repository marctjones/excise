using Excise.Core.Primitives;

namespace Excise.Core.Filters;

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
    /// Apply a single filter to data.
    /// </summary>
    public byte[] ApplyFilter(string filterName, byte[] data, PdfDictionary? parms)
        => _filters.Decode(filterName, data, new PdfFilterDecodeContext(parms, Stream: null));
}
