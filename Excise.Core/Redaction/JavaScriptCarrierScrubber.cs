using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>Term-scrubs JavaScript action source. Profile removal of scripts is a later, whole-feature pass.</summary>
internal static class JavaScriptCarrierScrubber
{
    /// <summary>
    /// #1151 — JavaScript actions carry text in their <c>/JS</c> source. A
    /// document-level <c>/Names/JavaScript</c> name tree, plus <c>/OpenAction</c>
    /// and catalog <c>/AA</c>, can restate a redacted string; cut it out (the
    /// source is plain text, unlike an embedded binary).
    /// </summary>
    internal static bool ScrubJavaScript(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        // #2647: arrays too, since one can hold itself. Each node is then read once, so the walk ends
        // without a limit that could stop it before the last script.
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<PdfObject>();

        var names = document.Resolve(document.Catalog?.GetOptional("Names") ?? PdfNull.Instance) as PdfDictionary;
        if (names != null) stack.Push(names.GetOptional("JavaScript") ?? PdfNull.Instance);
        if (document.Catalog?.GetOptional("OpenAction") is { } oa) stack.Push(oa);
        if (document.Catalog?.GetOptional("AA") is { } aa) stack.Push(aa);

        while (stack.Count > 0)
        {
            var obj = document.Resolve(stack.Pop());
            if (obj is PdfDictionary node)
            {
                if (!visited.Add(node)) continue;
                if (document.Resolve(node.GetOptional("JS") ?? PdfNull.Instance) is PdfString js
                    && scrub.TryApply(js.Value, out var scrubbedJs))
                {
                    node.SetString("JS", scrubbedJs);
                    changed = true;
                }
                // Name-tree nodes (/Names, /Kids) and action chains (/Next).
                foreach (var key in new[] { "Names", "Kids", "Next" })
                    if (node.GetOptional(key) is { } sub) stack.Push(sub);
            }
            else if (obj is PdfArray a && visited.Add(a))
            {
                foreach (var e in a) stack.Push(e);
            }
        }
        return changed;
    }
}
