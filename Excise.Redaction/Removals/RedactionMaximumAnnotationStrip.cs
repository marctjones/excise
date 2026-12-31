using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Removals;

/// <summary>
/// Maximum removal of link and markup annotations. The stripper orders this
/// with the other profile removals.
/// </summary>
internal static class RedactionMaximumAnnotationStrip
{
    internal static bool Apply(
        PdfDocument document,
        RedactionOptions options,
        HashSet<PdfDictionary> removedAnnots,
        Action<string, int, string?> row)
    {
        var (links, markup, reanchoredFromAnnots) = MaximumInteractiveRemover.RemoveAnnotations(
            document, options.RemoveLinkAnnotations, options.RemoveMarkupAnnotations,
            options.KeepAttachments, removedAnnots);
        row("link annotation(s)", links, null);
        row("comment/markup annotation(s)", markup, null);
        row("embedded file(s) re-anchored at document level", reanchoredFromAnnots,
            "their FileAttachment/Sound/Movie annotation was removed and KeepAttachments "
            + "was requested");
        return reanchoredFromAnnots > 0;
    }
}
