using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Removals;

/// <summary>
/// Re-anchors an embedded file whose only route was a removed action or annotation,
/// when the caller asked to keep attachments.
/// </summary>
internal static class RedactionAttachmentAnchor
{
    /// <summary>
    /// Every <c>/EF</c>-bearing file specification reachable from
    /// <paramref name="action"/> — a <c>/GoToE</c> <c>/T</c> target, a
    /// <c>/Launch</c> or <c>/ImportData</c> <c>/F</c>, or a <c>/D</c>
    /// destination that names one.
    /// </summary>
    internal static IEnumerable<PdfObject> FileSpecsUnder(PdfDocument document, PdfDictionary action)
    {
        var found = new List<PdfObject>();
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        void Walk(PdfObject? value, int depth)
        {
            if (depth > 16 || value == null) return;
            var resolved = RedactionObjectGraph.Resolve(document, value);
            if (!visited.Add(resolved)) return;
            switch (resolved)
            {
                case PdfDictionary dict:
                    if (dict.GetOptional("EF") != null) { found.Add(value); return; }
                    foreach (var (_, inner) in dict) Walk(inner, depth + 1);
                    break;
                case PdfArray array:
                    foreach (var item in array) Walk(item, depth + 1);
                    break;
            }
        }
        Walk(action, 0);
        return found;
    }

    /// <summary>
    /// Append <paramref name="specs"/> to the catalog <c>/AF</c> array so the
    /// files stay reachable, skipping any that already are.
    /// </summary>
    internal static int ReanchorOrphanedFiles(PdfDocument document, List<PdfObject> specs)
    {
        if (specs.Count == 0) return 0;

        var af = RedactionObjectGraph.Resolve(document, document.Catalog.GetOptional("AF") ?? PdfNull.Instance) as PdfArray;
        var existing = new HashSet<object>(ReferenceEqualityComparer.Instance);
        if (af != null)
            foreach (var item in af) existing.Add(RedactionObjectGraph.Resolve(document, item));

        var added = 0;
        var target = af ?? new PdfArray();
        foreach (var spec in specs)
        {
            if (!existing.Add(RedactionObjectGraph.Resolve(document, spec))) continue;
            target.Add(spec);
            added++;
        }
        if (added > 0 && af == null) document.Catalog["AF"] = target;
        return added;
    }
}
