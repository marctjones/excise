using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>The rules of a form's field tree (ISO 32000-2 §12.7.4), for everything that reads or changes a form.</summary>
internal static class FieldTree
{
    /// <summary>
    /// The boxes that show <paramref name="field"/>: itself, when it is a box or has no kids, and its kids
    /// without a name. A kid with a name is a field of its own (§12.7.4.2).
    /// </summary>
    internal static List<PdfDictionary> Boxes(Func<PdfObject, PdfObject?> resolve, PdfDictionary field)
    {
        var kids = Kids(resolve, field);
        var boxes = new List<PdfDictionary>();
        if (kids is not { Count: > 0 } || IsBox(field))
            boxes.Add(field);
        foreach (var item in kids ?? [])
        {
            if (resolve(item) is PdfDictionary kid && PartialName(resolve, kid) == null)
                boxes.Add(kid);
        }
        return boxes;
    }

    internal static bool IsBox(PdfDictionary dictionary) => dictionary.GetNameOrNull("Subtype") == "Widget";

    /// <summary>The field's own <c>/T</c>; null when it has none.</summary>
    internal static string? PartialName(Func<PdfObject, PdfObject?> resolve, PdfDictionary field) =>
        field.GetOptional("T") is { } name ? (resolve(name) as PdfString)?.Value : null;

    internal static PdfArray? Kids(Func<PdfObject, PdfObject?> resolve, PdfDictionary field) =>
        field.GetOptional("Kids") is { } kids ? resolve(kids) as PdfArray : null;
}
