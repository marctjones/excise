using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>The rules of a form's field tree (ISO 32000-2 §12.7.4), for everything that reads or changes a form.</summary>
internal static class FieldTree
{
    /// <summary>How far up a value is inherited: deeper than any real form, and it keeps a hostile one from taking forever.</summary>
    private const int MaxInheritance = 64;

    /// <summary>
    /// The value of <paramref name="key"/> for a field or box: its own, or the one of the nearest field above
    /// it that has one, resolved. Null when none has it; <c>/DA</c> and <c>/Q</c> can still be on the form.
    /// </summary>
    internal static PdfObject? Inherited(Func<PdfObject, PdfObject?> resolve, PdfDictionary field, string key)
    {
        PdfDictionary? at = field;
        for (var depth = 0; at != null && depth < MaxInheritance; depth++)
        {
            if (at.GetOptional(key) is { } entry && resolve(entry) is { } value and not PdfNull)
                return value;
            at = at.GetOptional("Parent") is { } parent ? resolve(parent) as PdfDictionary : null;
        }
        return null;
    }

    /// <summary>The field's <c>/FT</c> without the slash, its own or inherited; null when there is none.</summary>
    internal static string? TypeOf(Func<PdfObject, PdfObject?> resolve, PdfDictionary field) =>
        (Inherited(resolve, field, "FT") as PdfName)?.Value;

    /// <summary>The field's <c>/Ff</c>, its own or inherited; 0 when there is none.</summary>
    internal static int FlagsOf(Func<PdfObject, PdfObject?> resolve, PdfDictionary field) =>
        Inherited(resolve, field, "Ff") is { } flags && flags.TryGetNumber(out var number) ? (int)number : 0;

    /// <summary>The field or box and every field above it, nearest first, each once.</summary>
    internal static IEnumerable<PdfDictionary> SelfAndAbove(Func<PdfObject, PdfObject?> resolve, PdfDictionary field)
    {
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        for (PdfDictionary? at = field; at != null && seen.Add(at);
             at = at.GetOptional("Parent") is { } parent ? resolve(parent) as PdfDictionary : null)
            yield return at;
    }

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
