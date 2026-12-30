using Excise.Core.Primitives;

namespace Excise.Core.Filters;

/// <param name="MaxDecodedBytes">Decoding to more than this is refused (<see cref="StreamDecodeLimits"/>).</param>
internal readonly record struct PdfFilterDecodeContext(
    PdfDictionary? DecodeParms,
    PdfStream? Stream,
    long MaxDecodedBytes = StreamDecodeLimits.MaxDecompressedBytes);
