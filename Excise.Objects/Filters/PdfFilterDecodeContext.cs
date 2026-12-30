using Excise.Objects.Primitives;

namespace Excise.Objects.Filters;

/// <param name="MaxDecodedBytes">Decoding to more than this is refused (<see cref="StreamDecodeLimits"/>).</param>
internal readonly record struct PdfFilterDecodeContext(
    PdfDictionary? DecodeParms,
    PdfStream? Stream,
    long MaxDecodedBytes = StreamDecodeLimits.MaxDecompressedBytes);
