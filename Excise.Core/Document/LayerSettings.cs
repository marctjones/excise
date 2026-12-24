using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Carries layers (optional content groups, ISO 32000-2 §8.11) along with copied pages. The pages bring the
/// group dictionaries themselves; which groups are hidden, locked or not printed is written only in the
/// catalog's <c>/OCProperties</c>, and without it a layer the original hides would show in the copy.
/// </summary>
/// <remarks>
/// Only the default configuration (<c>/D</c>) is carried. Alternative ones (<c>/Configs</c>) are left out,
/// since no page looks different without them.
/// </remarks>
internal static class LayerSettings
{
    /// <summary>
    /// Add the settings of every group that came with the copied pages to <paramref name="target"/>.
    /// <paramref name="cloned"/> says which object of <paramref name="source"/> became which one there.
    /// Groups the target already lists keep the settings they have, so calling it again changes nothing.
    /// </summary>
    public static void Copy(
        PdfDocument target, PdfDocument source, PdfObjectCloner cloner, Dictionary<(int, int), PdfReference> cloned)
    {
        if (ReferenceEquals(target, source)
            || Dictionary(source, source.Catalog.GetOptional("OCProperties")) is not { } sourceProperties)
            return;
        var sourceConfig = Dictionary(source, sourceProperties.GetOptional("D")) ?? new PdfDictionary();

        var isNew = Dictionary(target, target.Catalog.GetOptional("OCProperties")) == null;
        var listed = isNew
            ? []
            : References(target, Dictionary(target, target.Catalog.GetOptional("OCProperties"))!.GetOptional("OCGs")).ToHashSet();
        var groups = new Dictionary<PdfReference, PdfReference>();
        foreach (var group in Groups(source))
        {
            if (cloned.TryGetValue((group.ObjectNum, group.Generation), out var copy) && !listed.Contains(copy))
                groups[group] = copy;
        }
        if (groups.Count == 0)
            return;

        var properties = Child(target, target.Catalog, "OCProperties");
        var config = Child(target, properties, "D");
        if (isNew)
        {
            foreach (var key in new[] { "Name", "Creator", "Intent", "ListMode" })
            {
                if (sourceConfig.GetOptional(key) is { } value)
                    config[key] = cloner.CloneObject(source, value, cloned);
            }
        }

        var off = References(source, sourceConfig.GetOptional("OFF")).ToHashSet();
        var on = References(source, sourceConfig.GetOptional("ON")).ToHashSet();
        var restAreOff = sourceConfig.GetNameOrNull("BaseState") == "OFF";
        var targetRestAreOff = config.GetNameOrNull("BaseState") == "OFF";
        foreach (var (group, copy) in groups)
        {
            List(target, properties, "OCGs").Add(copy);
            // Named one by one, because the two files may treat the groups they do not name differently.
            if (off.Contains(group) || (restAreOff && !on.Contains(group)))
                List(target, config, "OFF").Add(copy);
            else if (targetRestAreOff)
                List(target, config, "ON").Add(copy);
        }

        // Where the target has no order it shows no list of layers, and a list of the new ones alone would mislead.
        if (isNew || config.GetOptional("Order") != null)
            Append("Order", Kept(source, sourceConfig.GetOptional("Order"), groups, depth: 0));
        Append("Locked", References(source, sourceConfig.GetOptional("Locked")).Where(groups.ContainsKey).Select(group => groups[group]));
        Append("RBGroups", Arrays(source, sourceConfig.GetOptional("RBGroups"))
            .Select(set => new PdfArray(References(source, set).Where(groups.ContainsKey).Select(group => (PdfObject)groups[group])))
            .Where(set => set.Count > 1));
        Append("AS", UsageRules());

        target.InvalidateDerivedState(PdfDocumentDerivedStateScope.OptionalContent);

        void Append(string key, IEnumerable<PdfObject> items)
        {
            foreach (var item in items.ToList())
                List(target, config, key).Add(item);
        }

        // When a group is shown on screen, in print or in an export.
        IEnumerable<PdfObject> UsageRules()
        {
            foreach (var item in Items(source, sourceConfig.GetOptional("AS")))
            {
                if (Dictionary(source, item) is not { } rule)
                    continue;
                var members = References(source, rule.GetOptional("OCGs")).Where(groups.ContainsKey).Select(group => (PdfObject)groups[group]).ToList();
                if (members.Count == 0)
                    continue;
                var copy = new PdfDictionary { ["OCGs"] = new PdfArray(members) };
                foreach (var key in new[] { "Event", "Category" })
                {
                    if (rule.GetOptional(key) is { } value)
                        copy[key] = cloner.CloneObject(source, value, cloned);
                }
                yield return copy;
            }
        }
    }

    /// <summary>Every group the document's layer settings name.</summary>
    public static IEnumerable<PdfReference> Groups(PdfDocument document)
    {
        if (Dictionary(document, document.Catalog.GetOptional("OCProperties")) is not { } properties)
            return [];
        var config = Dictionary(document, properties.GetOptional("D"));
        return References(document, properties.GetOptional("OCGs"))
            .Concat(References(document, config?.GetOptional("OFF")))
            .Concat(References(document, config?.GetOptional("ON")))
            .Distinct();
    }

    /// <summary>The part of an /Order list that names copied groups. A nested list may start with a title.</summary>
    private static List<PdfObject> Kept(PdfDocument source, PdfObject? list, Dictionary<PdfReference, PdfReference> groups, int depth)
    {
        var kept = new List<PdfObject>();
        // A list that contains itself would never end.
        if (depth > 32)
            return kept;
        PdfString? title = null;
        foreach (var item in Items(source, list))
        {
            if (item is PdfReference reference && groups.TryGetValue(reference, out var copy))
                kept.Add(copy);
            else if (source.Resolve(item) is PdfString text)
                title ??= text;
            else if (source.Resolve(item) is PdfArray nested && Kept(source, nested, groups, depth + 1) is { Count: > 0 } inner)
                kept.Add(new PdfArray(inner));
        }
        if (title != null && kept.Count > 0)
            kept.Insert(0, new PdfString(title.Bytes.ToArray()));
        return kept;
    }

    private static PdfDictionary? Dictionary(PdfDocument document, PdfObject? value) =>
        value == null ? null : document.Resolve(value) as PdfDictionary;

    private static IEnumerable<PdfObject> Items(PdfDocument document, PdfObject? value) =>
        value != null && document.Resolve(value) is PdfArray array ? array : [];

    private static IEnumerable<PdfReference> References(PdfDocument document, PdfObject? value) =>
        Items(document, value).OfType<PdfReference>();

    private static IEnumerable<PdfArray> Arrays(PdfDocument document, PdfObject? value) =>
        Items(document, value).Select(item => document.Resolve(item)).OfType<PdfArray>();

    private static PdfDictionary Child(PdfDocument target, PdfDictionary owner, string key)
    {
        if (Dictionary(target, owner.GetOptional(key)) is { } existing)
            return existing;
        var created = new PdfDictionary();
        owner[key] = created;
        return created;
    }

    private static PdfArray List(PdfDocument target, PdfDictionary owner, string key)
    {
        if (owner.GetOptional(key) is { } value && target.Resolve(value) is PdfArray existing)
            return existing;
        var created = new PdfArray();
        owner[key] = created;
        return created;
    }
}
