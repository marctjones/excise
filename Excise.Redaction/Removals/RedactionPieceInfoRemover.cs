using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Removals;

/// <summary>
/// Removes /PieceInfo private data and page thumbnails: neither can be term-scrubbed (#1586).
/// </summary>
internal static class RedactionPieceInfoRemover
{
    // ───────────────────────── /PieceInfo, /Thumb ─────────────────────────

    internal static int RemovePieceInfo(PdfDocument document, List<PdfDictionary> reachable)
    {
        var removed = 0;
        if (document.Catalog.Remove("PieceInfo")) removed++;
        foreach (var page in RedactionObjectGraph.SafePages(document))
            if (page.Dictionary.Remove("PieceInfo")) removed++;

        // A form XObject carries /PieceInfo too (§14.5 Table 95), and nothing
        // above reaches one.
        // ⚠️ The list predates the action strip above, so it can hold
        // dictionaries that are now unreachable. Removing /PieceInfo from one
        // of those is a no-op on the output, and re-walking to avoid it would
        // cost the walk this sharing exists to save.
        foreach (var dict in reachable)
            if (dict.ResolveName(document, "Subtype") == "Form" && dict.Remove("PieceInfo"))
                removed++;

        return removed;
    }

    internal static int RemoveThumbnails(PdfDocument document)
    {
        var removed = 0;
        foreach (var page in RedactionObjectGraph.SafePages(document))
            if (page.Dictionary.Remove("Thumb")) removed++;
        return removed;
    }
}
