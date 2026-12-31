using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Removals;

/// <summary>
/// Hidden annotation appearances and the text those annotations still carry.
/// The stripper orders this with the other profile removals.
/// </summary>
internal static class RedactionHiddenAnnotationStrip
{
    internal static void Apply(
        PdfDocument document,
        RedactionOptions options,
        HashSet<PdfDictionary> removedAnnots,
        Action<string, int, string?> row)
    {
        row("hidden annotation appearance stream(s)", HiddenAnnotationRemover.RemoveHiddenAppearances(document), null);
        // #1799: the appearance is only one carrier. A Hidden/NoView annotation's
        // /Contents, /RC, /Subj and /T are invisible to the reviewer and readable
        // by every other tool, so the annotation goes with them.
        var (droppedAnnots, scrubbedAnnots) = HiddenAnnotationRemover.RemoveHiddenAnnotationText(
            document, options.KeepAttachments, removedAnnots);
        row("hidden annotation(s) removed", droppedAnnots,
            "Hidden or NoView flag set; markup annotations only");
        row("hidden widget/link annotation text carrier(s) scrubbed", scrubbedAnnots,
            "the annotation stays: a hidden form field is still a field");
    }
}
