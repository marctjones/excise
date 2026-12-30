using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects.Primitives;

namespace Excise.Redaction.HiddenContent;

/// <summary>
/// Which optional-content layers a clean keeps, and blanking the name of a
/// removed layer that the file still reaches.
/// </summary>
internal sealed class HiddenContentLayerKeeper(PdfDocument copy, IReadOnlySet<HiddenContentChoice> choices, HiddenLayers layers)
{
    internal HashSet<PdfDictionary> LayersToKeep()
    {
        var keep = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var entries = Layers().Concat(RedactionFeatureStripper.ReachableDictionaries(copy)
            .SelectMany(d => d.Values).Where(v => copy.Resolve(v) is PdfDictionary d && d.ResolveName(copy, "Type") == "OCMD"));
        foreach (var entry in entries.ToList())
            if (!IsChosenLayer(entry) && copy.Resolve(entry) is PdfDictionary layer)
                keep.UnionWith(layers.Groups(layer));
        return keep;
    }

    internal bool IsChosenLayer(PdfObject entry) => layers.Find(entry) is { } layer
        && choices.Contains(layer.Prints ? HiddenContentChoice.PrintOnlyLayers : HiddenContentChoice.HiddenLayers);

    /// <summary>
    /// The /Properties of a page can still name a layer that was removed, which keeps it in the file.
    /// It stays, since content that could not be read may be on it, but without its name.
    /// </summary>
    internal void BlankUnreachableNames(HashSet<PdfDictionary> layersToKeep)
    {
        var defined = Layers().Select(copy.Resolve).ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var layer in RedactionFeatureStripper.ReachableDictionaries(copy))
            if (layer.ResolveName(copy, "Type") == "OCG" && !layersToKeep.Contains(layer) && !defined.Contains(layer))
                layer["Name"] = new PdfString("");
    }

    private IEnumerable<PdfObject> Layers() =>
        Entry(copy.Catalog, "OCProperties") is PdfDictionary properties && Entry(properties, "OCGs") is PdfArray groups ? groups : [];

    private PdfObject? Entry(PdfDictionary? dictionary, string key) =>
        dictionary?.GetOptional(key) is { } value ? copy.Resolve(value) : null;
}
