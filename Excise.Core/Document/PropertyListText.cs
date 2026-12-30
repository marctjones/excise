using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>The text in a marked-content property list (§14.6.2).</summary>
internal static class PropertyListText
{
    /// <summary>
    /// The text a property list carries, by walking its entries rather than
    /// naming them (#1892): every string, under a key no spec names too, and
    /// one nested in a direct array or dictionary, each with the top-level key
    /// it sits under and a setter (empty drops it). A string may be indirect
    /// (#1155), and so may a container (#2659): <paramref name="follow"/> decides, or every one is read.
    /// Not one with a <c>/Type</c> or <c>/Subtype</c>, which is an object of its own that another pass owns.
    /// Not <c>/Lang</c>, a language tag (§14.9.2), and nothing of an
    /// optional-content group or membership dictionary (§8.11.3.2): its
    /// <c>/Name</c> is the <see cref="Excise.Core.Redaction.RedactionCarriers.OptionalContent"/>
    /// carrier's (#1862), which a caller may have switched off.
    /// </summary>
    internal static List<(string Key, string Value, Action<string> Set)> Entries(
        PdfDocument document, PdfDictionary props, Func<PdfReference, bool>? follow = null)
    {
        var found = new List<(string, string, Action<string>)>();
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance) { props };
        if (props.ResolveName(document, "Type") is "OCG" or "OCMD") return found;
        foreach (var key in props.Keys.Select(k => k.Value).Where(k => k != "Lang").ToList())
            Walk(key, props.GetOptional(key)!, Setter(props, key), 0);
        return found;

        void Walk(string key, PdfObject value, Action<string> set, int depth)
        {
            if (depth > 32) return;
            if (value is PdfReference reference)
            {
                var target = document.Resolve(reference);
                if (target is PdfArray || (target is PdfDictionary own and not PdfStream
                                           && own.GetOptional("Type") == null && own.GetOptional("Subtype") == null))
                {
                    if (follow?.Invoke(reference) == false) return;
                    value = target;
                }
            }
            if (value is PdfArray or PdfDictionary && !visited.Add(value)) return;
            switch (value)
            {
                case PdfArray array:
                    for (var i = 0; i < array.Count; i++)
                    {
                        var at = i;
                        Walk(key, array[i], r => { array[at] = new PdfString(r); Touch(key); }, depth + 1);
                    }
                    break;
                case PdfDictionary dict:
                    // Links back to a structure element or a page are not its content.
                    foreach (var k in dict.Keys.Select(n => n.Value).Where(n => n is not ("P" or "Parent" or "Pg")).ToList())
                        Walk(key, dict.GetOptional(k)!, r => { Setter(dict, k)(r); Touch(key); }, depth + 1);
                    break;
                default:
                    if (document.Resolve(value) is PdfString s) found.Add((key, s.Value, set));
                    break;
            }
        }

        static Action<string> Setter(PdfDictionary dict, string key) => r =>
        {
            if (r.Length == 0) dict.Remove(key);
            else dict[key] = new PdfString(r);
        };

        // A nested edit leaves the list itself pristine, and the object store may re-parse a pristine object.
        void Touch(string key) => props[key] = props.GetOptional(key)!;
    }
}
