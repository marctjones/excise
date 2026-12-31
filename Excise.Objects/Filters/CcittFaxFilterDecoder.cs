using Excise.Objects.Filters.Ccitt;

namespace Excise.Objects.Filters;

/// <summary>/CCITTFaxDecode (ISO 32000-2 §7.4.6): reads the parameters from the dictionaries for <see cref="CcittFaxDecoder"/>.</summary>
internal sealed class CcittFaxFilterDecoder : AliasedFilterDecoder
{
    public CcittFaxFilterDecoder()
        : base("CCITTFaxDecode", "CCF")
    {
    }

    public override byte[] Decode(byte[] data, PdfFilterDecodeContext context)
        => Decode(data, context, StreamDecodeLimits.MaxDecompressedBytes);

    /// <summary>
    /// <see cref="Decode(byte[], PdfFilterDecodeContext)"/> with an explicit
    /// decode ceiling, for the #2104 bomb tests (the production ceiling is
    /// 512 MiB of real allocation).
    /// </summary>
    internal byte[] Decode(byte[] data, PdfFilterDecodeContext context, long maxDecodedBytes)
    {
        var parms = context.DecodeParms;
        int rows = parms?.GetDirectInt("Rows", 0) ?? 0;
        if (rows <= 0)
            rows = context.Stream?.GetDirectInt("Height", 0) ?? 0;
        return CcittFaxDecoder.Decode(data, new CcittFaxParameters(
            K: parms?.GetDirectInt("K", 0) ?? 0,
            Columns: parms?.GetDirectInt("Columns", 1728) ?? 1728,
            Rows: rows,
            BlackIs1: parms?.GetDirectBool("BlackIs1", false) ?? false,
            EndOfLine: parms?.GetDirectBool("EndOfLine", false) ?? false,
            EncodedByteAlign: parms?.GetDirectBool("EncodedByteAlign", false) ?? false), maxDecodedBytes);
    }
}
