using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Where in this document a link or an outline item leads (ISO 32000-2 §12.3.2.2): a page, and the
/// place on it when the destination names one, in the units of that page (y up).
/// </summary>
internal readonly record struct PdfDestination(int PageNumber, double? Left, double? Top)
{
    /// <summary>Read an explicit destination; null when <paramref name="destination"/> names no page here.</summary>
    internal static PdfDestination? Read(PdfDocument doc, PdfObject? destination)
    {
        if (destination is not PdfArray { Count: > 0 } array || !doc.TryGetPageNumber(array[0], out var page))
            return null;

        // Table 149. A null or missing number means "unchanged", and /Fit and /FitB name no place.
        return (array.Count > 1 ? doc.Resolve(array[1]) as PdfName : null)?.Value switch
        {
            "XYZ" => new PdfDestination(page, Number(2), Number(3)),
            "FitH" or "FitBH" => new PdfDestination(page, null, Number(2)),
            "FitV" or "FitBV" => new PdfDestination(page, Number(2), null),
            "FitR" => new PdfDestination(page, Number(2), Number(5)),
            _ => new PdfDestination(page, null, null),
        };

        double? Number(int index) =>
            index < array.Count && doc.Resolve(array[index]).TryGetNumber(out var number) && double.IsFinite(number)
                ? number
                : null;
    }
}
