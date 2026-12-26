using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>Masks name-tree keys that hold a term and rewrites destination references (#1852).</summary>
internal static class NameTreeKeyCarrierScrubber
{
    /// <summary>
    /// #1852 — a name-tree key (§7.9.6) is text, and some producers name a
    /// destination after its heading. Every tree under the catalog's /Names is
    /// walked, and the legacy /Dests dictionary, whose keys are names;
    /// /EmbeddedFiles keys belong to <see cref="ScrubEmbeddedFiles"/>, which
    /// removes the attachment. A key is masked as an outline title is and made
    /// unique again, and the tree is rewritten as one sorted leaf, so no key is
    /// out of order and no /Limits repeats the old key. Renaming keeps every
    /// value: a script, template or named page is not lost with its key.
    /// </summary>
    /// <remarks>
    /// A destination is found by name, so each /Dest, /OpenAction and GoTo /D in
    /// the object graph that names a renamed one is renamed with it (never a
    /// GoToR or GoToE /D, which names a destination in another file). What the
    /// graph does not hold cannot be rewritten: another file's GoToR, a URL's
    /// #nameddest= fragment, a script that names the destination. Both profiles
    /// remove scripts and GoToR actions.
    /// </remarks>
    internal static bool ScrubNameTreeKeys(PdfDocument document, CarrierScrub scrub)
    {
        var names = document.Resolve(document.Catalog.GetOptional("Names") ?? PdfNull.Instance) as PdfDictionary;
        var legacy = document.Resolve(document.Catalog.GetOptional("Dests") ?? PdfNull.Instance) as PdfDictionary;
        var destTree = document.Resolve(names?.GetOptional("Dests") ?? PdfNull.Instance) as PdfDictionary;

        // One map for both destination stores: a /Dest name is resolved against either.
        var destTaken = KeyTexts(document, destTree);
        destTaken.UnionWith(legacy?.Keys.Select(k => k.Value) ?? []);
        var destRenames = new Dictionary<string, string>(StringComparer.Ordinal);

        var changed = false;
        foreach (var (tree, value) in names ?? new PdfDictionary())
        {
            if (tree.Value == "EmbeddedFiles" || document.Resolve(value) is not PdfDictionary root) continue;
            var isDests = tree.Value == "Dests";
            changed |= RenameTreeKeys(document, root, scrub,
                isDests ? destTaken : KeyTexts(document, root),
                isDests ? destRenames : new Dictionary<string, string>(StringComparer.Ordinal));
        }

        foreach (var key in legacy?.Keys ?? [])
        {
            if (MaskKey(scrub, key.Value, destTaken, destRenames) is not { } masked) continue;
            var target = legacy!.GetOptional(key.Value)!;
            legacy.Remove(key.Value);
            legacy.Set(masked, target);
            changed = true;
        }

        return RenameDestinationReferences(document, scrub, destTaken, destRenames) | changed;
    }

    internal static HashSet<string> KeyTexts(PdfDocument document, PdfDictionary? root) =>
        PdfNameTree.Enumerate(document, root).Select(p => document.Resolve(p.Key)).OfType<PdfString>()
            .Select(k => k.Value).ToHashSet(StringComparer.Ordinal);

    internal static bool RenameTreeKeys(
        PdfDocument document, PdfDictionary root, CarrierScrub scrub, HashSet<string> taken, Dictionary<string, string> renames)
    {
        var pairs = new List<(PdfObject Key, PdfObject Value)>();
        var renamed = false;
        foreach (var (key, value) in PdfNameTree.Enumerate(document, root))
        {
            var masked = document.Resolve(key) is PdfString text ? MaskKey(scrub, text.Value, taken, renames) : null;
            pairs.Add((masked is null ? key : new PdfString(masked), value));
            renamed |= masked != null;
        }
        // A /Limits bound repeats a key; a stale one can hold a key that is gone.
        var staleBound = PdfNameTree.Nodes(document, root).Any(node =>
            document.Resolve(node.GetOptional("Limits") ?? PdfNull.Instance) is PdfArray limits
            && limits.Any(bound => document.Resolve(bound) is PdfString b && scrub.TryApply(b.Value, out _)));
        if (!renamed && !staleBound) return false;
        PdfNameTree.Rewrite(document, root, pairs);
        return true;
    }

    /// <summary>The masked, still unique replacement for a key that holds a term; null when it holds none.</summary>
    internal static string? MaskKey(
        CarrierScrub scrub, string key, HashSet<string> taken, Dictionary<string, string> renames)
    {
        if (renames.TryGetValue(key, out var done)) return done;
        if (!scrub.TryApply(key, out var masked)) return null;
        var stem = masked.Length == 0 ? "[redacted]" : masked;
        var unique = stem;
        for (var n = 2; !taken.Add(unique); n++) unique = $"{stem} {n}";
        return renames[key] = unique;
    }

    /// <summary>
    /// A reference takes its destination's new name. One that names no destination
    /// is masked as a key would be (#1862): it resolves to nothing, and it still
    /// carries the term.
    /// </summary>
    internal static bool RenameDestinationReferences(
        PdfDocument document, CarrierScrub scrub, HashSet<string> taken, Dictionary<string, string> renames)
    {
        var changed = false;
        foreach (var dict in Excise.Core.Redaction.RedactionFeatureStripper.ReachableDictionaries(document))
            foreach (var slot in dict.GetNameOrNull("S") == "GoTo" ? GoToSlots : DestinationSlots)
            {
                switch (document.Resolve(dict.GetOptional(slot) ?? PdfNull.Instance))
                {
                    case PdfString name when MaskKey(scrub, name.Value, taken, renames) is { } renamed:
                        dict.Set(slot, new PdfString(renamed));
                        changed = true;
                        break;
                    case PdfName name when MaskKey(scrub, name.Value, taken, renames) is { } renamed:
                        dict.Set(slot, new PdfName(renamed));
                        changed = true;
                        break;
                }
            }
        return changed;
    }

    internal static readonly string[] DestinationSlots = { "Dest", "OpenAction" };
    internal static readonly string[] GoToSlots = { "Dest", "OpenAction", "D" };
}
