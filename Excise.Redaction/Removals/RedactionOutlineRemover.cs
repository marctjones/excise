using Excise.Core.Document;

namespace Excise.Redaction.Removals;

/// <summary>The Maximum profile's outline removal. The stripper orders this with the other profile removals.</summary>
internal static class RedactionOutlineRemover
{
    internal static int RemoveBookmarks(PdfDocument document)
    {
        if (document.Catalog.GetOptional("Outlines") == null) return 0;
        document.Catalog.Remove("Outlines");
        return 1;
    }
}
