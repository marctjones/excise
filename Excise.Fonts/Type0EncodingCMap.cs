using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Fonts;

/// <summary>
/// How a Type0 font's <c>/Encoding</c> segments and maps its codes
/// (§9.7.6.2). The one resolver both the content-stream walker (extraction
/// and redaction bounds) and the renderer use, so what is drawn is what
/// redaction matches (#2260).
/// </summary>
internal static class Type0EncodingCMap
{
    /// <summary>
    /// Resolves the font's already-resolved <c>/Encoding</c> object.
    /// <c>CMap</c> is null for Identity-H/V, an unknown name, and a stream
    /// that declares nothing usable: those decode as 2-byte codes with
    /// CID = code. <c>Vertical</c> is WMode 1 (§9.7.5.2).
    /// </summary>
    public static (CidCMap? CMap, bool Vertical) Resolve(PdfObject? encoding) => encoding switch
    {
        PdfName { Value: "Identity-H" } => (null, false),
        PdfName { Value: "Identity-V" } => (null, true),
        PdfName name => (PredefinedCMapProvider.TryGetEncodingCMap(name.Value), PredefinedCMapProvider.IsVertical(name.Value)),
        PdfStream stream => FromStream(stream),
        _ => (null, false),
    };

    private static (CidCMap? CMap, bool Vertical) FromStream(PdfStream stream)
    {
        CidCMap? parsed = null;
        try
        {
            parsed = CidCMap.Parse(stream.DecodedData,
                static name => PredefinedCMapProvider.TryGetEncodingCMap(name));
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // Unreadable: fall through to the stride fallback below.
        }

        var vertical = parsed?.WMode == 1;
        if (parsed is { IsEmpty: false })
            return (parsed, vertical);

        // A stream the CMap parser could not read (#659): an EXPLICITLY
        // uniform 1-byte codespace decodes one byte at a time, CID = code;
        // anything else keeps the 2-byte identity default.
        if (!stream.IsFiltered || stream.TryEnsureDecoded())
        {
            var detail = ToUnicodeCMapParser.ParseDetailed(stream.DecodedData);
            if (detail.CodespaceRanges.Count > 0 && detail.MaxCodeBytes == 1)
                return (CidCMap.OneByteIdentity, vertical);
        }

        return (null, vertical);
    }
}
