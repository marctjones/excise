using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Carriers;

/// <summary>Term-scrubs JavaScript action source. Profile removal of scripts is a later, whole-feature pass.</summary>
internal static class JavaScriptCarrierScrubber
{
    /// <summary>
    /// #1151 — JavaScript actions carry text in their <c>/JS</c> source, a string or a stream, wherever an action
    /// can be. A word cut out of code can be read back from the rest, so by default the whole script goes and
    /// leaves an action that does nothing.
    /// </summary>
    internal static bool ScrubJavaScript(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        foreach (var action in RedactionObjectGraph.ReachableDictionaries(document))
        {
            var source = MarkupText.StringOrStream(document, action.GetOptional("JS"), out var unreadable);
            if (unreadable) scrub.Unexamined = "a script could not be decoded, so it was not examined and may still hold the term";
            if (!scrub.TryApply(source, out var scrubbed)) continue;
            action.SetString("JS", scrubbed);
            if (scrubbed.Length == 0) scrub.RecordWhole("a script");
            changed = true;
        }
        return changed;
    }
}
