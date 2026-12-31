using Excise.Content.Layers;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Removals;

/// <summary>
/// Content in optional-content layers that are off. The stripper orders this
/// with the other profile removals, and only when hidden layers are in scope.
/// </summary>
internal static class RedactionHiddenLayerStrip
{
    internal static bool Apply(
        PdfDocument document,
        HashSet<int> dropped,
        Dictionary<int, CarrierResult> unreadableForms,
        ICollection<CarrierResult> refusals,
        Func<PdfObject, bool>? isLayerToRemove,
        IReadOnlySet<PdfDictionary>? layersToKeep,
        Action<string, int, string?> row)
    {
        var (spans, groups) = HiddenOptionalContentRemover.RemoveHiddenOptionalContent(document, dropped, unreadableForms, refusals,
            isLayerToRemove ?? (oc => !OptionalContentVisibility.IsVisibleByDefault(document, oc)), layersToKeep);
        row("hidden optional-content span(s)", spans,
            "content in layers that are OFF in the default configuration");
        row("hidden optional-content group(s)", groups, null);
        return spans + groups > 0;
    }
}
