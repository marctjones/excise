using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Fonts;

/// <summary>
/// The glyph-space advance a Type 3 glyph procedure declares in its leading <c>d0</c> or
/// <c>d1</c> (<c>wx</c>, ISO 32000-2 §9.6.5). Only a Type 3 font with no <c>/Widths</c> at
/// all advances by it; a font with <c>/Widths</c> gives a code outside them
/// <c>/MissingWidth</c> (#2434). The walker (extraction, redaction bounds) and the
/// renderer both read it here, so text is found where it is drawn.
/// </summary>
internal static class Type3GlyphWidths
{
    /// <summary>The leading <c>d0</c>/<c>d1</c>'s <c>wx</c>, or null when the procedure starts with neither or cannot be read.</summary>
    public static double? LeadingWx(PdfStream charProc, PdfPage? page, CancellationToken cancellationToken = default)
    {
        try
        {
            // Metadata-free parse (#598): only the first operator's name and operands are read.
            var content = new ContentStreamParser(charProc.DecodedData, page) { ComputeOperatorMetadata = false }
                .Parse(cancellationToken);
            var first = content.Operators.Count > 0 ? content.Operators[0] : null;
            if (first is not { Name: "d0" or "d1" } || first.ExecutedOperands is not { Count: >= 1 } metrics)
                return null;
            return metrics[0].TryGetNumber(out var wx) ? wx : 0;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }
}
