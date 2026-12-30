using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>The rules of a form's field tree (ISO 32000-2 §12.7.4), for everything that reads or changes a form.</summary>
internal static class FieldTree
{
    /// <summary>A field, or a box of one, where the walk found it.</summary>
    internal sealed class Node(PdfDictionary field, string? partialName, Node? above, PdfObject entry, PdfArray? list, int? listOwner)
    {
        public PdfDictionary Field { get; } = field;

        /// <summary>The node's own <c>/T</c>; null when it has none.</summary>
        public string? PartialName { get; } = partialName;

        /// <summary>
        /// The names down to here joined by periods (§12.7.4.2); a node without one adds nothing. It stops
        /// growing below 64 levels, or a chain of thousands of fields would need gigabytes.
        /// </summary>
        public string FullName { get; } = above == null ? partialName ?? ""
            : partialName == null || above.Depth >= MaxInheritance ? above.FullName
            : above.FullName.Length == 0 ? partialName : above.FullName + "." + partialName;

        public PdfDictionary? Parent => above?.Field;

        /// <summary>Set by a caller that is done with everything below the node.</summary>
        public bool SkipKids { get; set; }

        private int Depth { get; } = above == null ? 0 : above.Depth + 1;

        /// <summary>The list that names the field, with the object number the list is written in.</summary>
        public PdfArray? List { get; } = list;
        public int? ListOwner { get; } = listOwner;

        /// <summary>The field as the list has it.</summary>
        public PdfObject Entry { get; } = entry;

        public void Deconstruct(out PdfDictionary field, out string fullName, out PdfDictionary? parent) =>
            (field, fullName, parent) = (Field, FullName, Parent);
    }

    /// <summary>
    /// Every field and box of the form's tree, a parent before its kids, each once, at any depth. A caller
    /// may write to a node it was given, also to its <c>/Kids</c>: they are read after it.
    /// </summary>
    internal static IEnumerable<Node> Walk(PdfDocument document) => Walk(document.Resolve, FormEntry(document, "Fields"));

    /// <summary>As <see cref="Walk(PdfDocument)"/>, below <paramref name="starts"/>: fields or lists of them.</summary>
    internal static IEnumerable<Node> Walk(Func<PdfObject, PdfObject?> resolve, params IEnumerable<PdfObject?> starts) =>
        Visit(resolve, starts, owner: null).Where(v => v.Field != null).Select(v => v.Field!);

    /// <summary>
    /// The lists of the tree under these entries of the form, each with the object number it is written in
    /// and the field whose <c>/Kids</c> it is.
    /// </summary>
    internal static IEnumerable<(PdfArray Items, int? Owner, PdfDictionary? Field)> Lists(PdfDocument document, params string[] keys) =>
        Visit(document.Resolve, keys.Select(key => FormEntry(document, key)), FormOwner(document))
            .Where(v => v.List != null).Select(v => (v.List!, v.Owner, v.Above?.Field));

    /// <summary>
    /// As <see cref="Walk(PdfDocument)"/>, with <see cref="Node.ListOwner"/> known also for lists that are no
    /// objects of their own.
    /// </summary>
    internal static IEnumerable<Node> WalkWithOwners(PdfDocument document, Func<PdfObject, PdfObject?> resolve) =>
        Visit(resolve, [FormEntry(document, "Fields", resolve)], FormOwner(document)).Where(v => v.Field != null).Select(v => v.Field!);

    /// <summary>An entry of the form as the file has it; null without a form or the entry.</summary>
    internal static PdfObject? FormEntry(PdfDocument document, string key, Func<PdfObject, PdfObject?>? resolve = null) =>
        document.Catalog.GetOptional("AcroForm") is { } form
            ? ((resolve ?? document.Resolve)(form) as PdfDictionary)?.GetOptional(key) : null;

    /// <summary>The object the form dictionary is written in: its own, or the catalog.</summary>
    private static int? FormOwner(PdfDocument document) =>
        (document.Catalog.GetOptional("AcroForm") as PdfReference ?? document.Trailer.GetReferenceOrNull("Root"))?.ObjectNum;

    private static IEnumerable<(Node? Field, PdfArray? List, int? Owner, Node? Above)> Visit(
        Func<PdfObject, PdfObject?> resolve, IEnumerable<PdfObject?> starts, int? owner)
    {
        var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(PdfObject Entry, PdfArray? List, int? Owner, Node? Above)>();
        foreach (var start in starts.Reverse())
        {
            if (start != null)
                pending.Push((start, null, owner, null));
        }

        while (pending.TryPop(out var next))
        {
            var target = resolve(next.Entry);
            var writtenIn = next.Entry is PdfReference reference ? reference.ObjectNum : next.Owner;
            switch (target)
            {
                // Damaged files put a list inside a list.
                case PdfArray list when seen.Add(list):
                    yield return (null, list, writtenIn, next.Above);
                    for (var i = list.Count - 1; i >= 0; i--)
                        pending.Push((list[i], list, writtenIn, next.Above));
                    break;
                case PdfDictionary field when seen.Add(field):
                    var node = new Node(field, PartialName(resolve, field), next.Above, next.Entry, next.List, next.Owner);
                    yield return (node, null, writtenIn, next.Above);
                    if (!node.SkipKids && field.GetOptional("Kids") is { } kids)
                        pending.Push((kids, null, writtenIn, node));
                    break;
            }
        }
    }

    /// <summary>
    /// Every field and box that <paramref name="starts"/> lead to, up as well as down, each once: also the
    /// ones no form lists, as on a page taken from another file.
    /// </summary>
    internal static IEnumerable<PdfDictionary> Connected(Func<PdfObject, PdfObject?> resolve, IEnumerable<PdfObject> starts)
    {
        var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>(starts);
        while (pending.TryPop(out var entry))
        {
            var target = resolve(entry);
            if (target is not (PdfArray or PdfDictionary) || !seen.Add(target))
                continue;
            if (target is PdfArray list)
            {
                foreach (var item in list)
                    pending.Push(item);
                continue;
            }
            var field = (PdfDictionary)target;
            yield return field;
            if (field.GetOptional("Parent") is { } parent)
                pending.Push(parent);
            if (field.GetOptional("Kids") is { } kids)
                pending.Push(kids);
        }
    }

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
        if (kids is not { Count: > 0 } || IsBox(resolve, field))
            boxes.Add(field);
        foreach (var item in kids ?? [])
        {
            if (resolve(item) is PdfDictionary kid && PartialName(resolve, kid) == null)
                boxes.Add(kid);
        }
        return boxes;
    }

    internal static bool IsBox(Func<PdfObject, PdfObject?> resolve, PdfDictionary dictionary) =>
        dictionary.ResolveName(resolve, "Subtype") == "Widget";

    /// <summary>The field's own <c>/T</c>; null when it has none.</summary>
    internal static string? PartialName(Func<PdfObject, PdfObject?> resolve, PdfDictionary field) =>
        field.GetOptional("T") is { } name ? (resolve(name) as PdfString)?.Value : null;

    internal static PdfArray? Kids(Func<PdfObject, PdfObject?> resolve, PdfDictionary field) =>
        field.GetOptional("Kids") is { } kids ? resolve(kids) as PdfArray : null;
}
